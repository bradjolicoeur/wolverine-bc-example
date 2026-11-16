using System.Text.Json;
using CoreBanking.Accounts.Contracts;
using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Wolverine;
using Wolverine.Persistence.Durability;
using Wolverine.Tracking;
using Xunit;

namespace CoreBanking.Tests;

public sealed partial class FinanceJournalRecoveryTests
{
    [Fact]
    public async Task AccountOpenedIsTrackedThroughTheFinanceHandlerAndPersisted()
    {
        await using var harness = await FinanceTestHarness.StartAsync(fixture, accountOpenedScenario: true);
        var message = NewAccountOpened();
        var correlationId = Guid.NewGuid().ToString("D");

        var tracked = await harness.SendAccountOpenedAsync(message, correlationId);

        AssertAccountOpenedMatches(message, tracked.Sent.SingleMessage<AccountOpened>());
        AssertAccountOpenedMatches(message, tracked.Received.SingleMessage<AccountOpened>());
        AssertAccountOpenedMatches(message, tracked.MessageSucceeded.SingleMessage<AccountOpened>());
        var persisted = Assert.Single(await harness.JournalEventsForAsync(message.TenantId, message.AccountId));
        Assert.Equal(message.AccountId, persisted.Data.SourceEventId);
        Assert.Equal(message.AccountId, persisted.Data.AccountId);
        Assert.Equal(2, persisted.Data.Lines.Length);
        Assert.Equal(0m, persisted.Data.Lines.Sum(line => line.Amount));
    }

    [Fact]
    public async Task DuplicateSourceEventWithDistinctTrackedDeliveriesPersistsOneFinanceJournal()
    {
        await using var harness = await FinanceTestHarness.StartAsync(fixture, accountOpenedScenario: true);
        var message = NewAccountOpened();
        var redelivery = message with
        {
            OpenedAt = message.OpenedAt.AddMinutes(1),
            OpeningAmount = message.OpeningAmount + 0.00m,
            Terms = message.Terms! with
            {
                AnnualInterestRate = message.Terms.AnnualInterestRate + 0.0000m
            }
        };
        var firstCorrelationId = Guid.NewGuid().ToString("D");
        var secondCorrelationId = Guid.NewGuid().ToString("D");

        var first = await harness.SendAccountOpenedAsync(message, firstCorrelationId);
        var original = Assert.Single(await harness.JournalEventsForAsync(message.TenantId, message.AccountId));
        var second = await harness.SendAccountOpenedAsync(redelivery, secondCorrelationId);
        var afterDuplicate = Assert.Single(await harness.JournalEventsForAsync(message.TenantId, message.AccountId));

        AssertAccountOpenedMatches(message, first.Sent.SingleMessage<AccountOpened>());
        AssertAccountOpenedMatches(message, first.Received.SingleMessage<AccountOpened>());
        AssertAccountOpenedMatches(redelivery, second.Sent.SingleMessage<AccountOpened>());
        AssertAccountOpenedMatches(redelivery, second.Received.SingleMessage<AccountOpened>());
        AssertAccountOpenedMatches(message, first.MessageSucceeded.SingleMessage<AccountOpened>());
        AssertAccountOpenedMatches(redelivery, second.MessageSucceeded.SingleMessage<AccountOpened>());
        Assert.NotEqual(firstCorrelationId, secondCorrelationId);
        Assert.NotEqual(
            first.Received.SingleEnvelope<AccountOpened>().Id,
            second.Received.SingleEnvelope<AccountOpened>().Id);
        Assert.Equal(original.Id, afterDuplicate.Id);
        Assert.True(JsonSerializer.Serialize(original.Data) == JsonSerializer.Serialize(afterDuplicate.Data),
            "The duplicate changed the persisted journal event.");
        Assert.Single(await harness.StreamEventsForAsync(message.TenantId, message.AccountId));
    }

    [Fact]
    public async Task ReusingAccountOpenedIdentityForDifferentOpeningFactsMovesEnvelopeToErrorQueue()
    {
        await using var harness = await FinanceTestHarness.StartAsync(fixture, accountOpenedScenario: true);
        var message = NewAccountOpened();
        await harness.SendAccountOpenedAsync(message, Guid.NewGuid().ToString("D"));
        var original = Assert.Single(await harness.JournalEventsForAsync(message.TenantId, message.AccountId));

        var conflicting = message with { OpeningAmount = message.OpeningAmount + 1m };
        var rejected = await harness.SendAccountOpenedAsync(
            conflicting, Guid.NewGuid().ToString("D"), expectFailure: true);
        var rejectedEnvelope = rejected.MovedToErrorQueue.SingleEnvelope<AccountOpened>();

        AssertAccountOpenedMatches(conflicting, rejected.MovedToErrorQueue.SingleMessage<AccountOpened>());
        Assert.Equal(typeof(SourceEventConflictException).FullName,
            await harness.DeadLetterExceptionTypeAsync(message.TenantId, rejectedEnvelope.Id));
        var afterConflict = Assert.Single(await harness.JournalEventsForAsync(message.TenantId, message.AccountId));
        Assert.Equal(original.Id, afterConflict.Id);
        Assert.Equal(JsonSerializer.Serialize(original.Data), JsonSerializer.Serialize(afterConflict.Data));
        Assert.Single(await harness.StreamEventsForAsync(message.TenantId, message.AccountId));
    }

    [Fact]
    public async Task ReusingAccountOpenedIdentityForDifferentTermsMovesEnvelopeToErrorQueue()
    {
        await using var harness = await FinanceTestHarness.StartAsync(fixture, accountOpenedScenario: true);
        var message = NewAccountOpened();
        await harness.SendAccountOpenedAsync(message, Guid.NewGuid().ToString("D"));
        var original = Assert.Single(await harness.JournalEventsForAsync(message.TenantId, message.AccountId));
        var conflicting = message with
        {
            Terms = message.Terms! with { AnnualInterestRate = message.Terms.AnnualInterestRate + 0.01m }
        };

        var rejected = await harness.SendAccountOpenedAsync(
            conflicting, Guid.NewGuid().ToString("D"), expectFailure: true);
        var rejectedEnvelope = rejected.MovedToErrorQueue.SingleEnvelope<AccountOpened>();

        Assert.Equal(typeof(SourceEventConflictException).FullName,
            await harness.DeadLetterExceptionTypeAsync(message.TenantId, rejectedEnvelope.Id));
        var afterConflict = Assert.Single(await harness.JournalEventsForAsync(message.TenantId, message.AccountId));
        Assert.Equal(original.Id, afterConflict.Id);
        Assert.Equal(JsonSerializer.Serialize(original.Data), JsonSerializer.Serialize(afterConflict.Data));
        Assert.Single(await harness.StreamEventsForAsync(message.TenantId, message.AccountId));
    }

    [Fact]
    public async Task DuplicateAccountTransactionSourceEventWithDifferentTimestampsPersistsOneFinanceJournal()
    {
        await using var harness = await FinanceTestHarness.StartAsync(fixture, accountOpenedScenario: true);
        var message = NewAccountTransaction();
        var first = await harness.SendAccountTransactionAsync(message, Guid.NewGuid().ToString("D"));
        var original = Assert.Single(await harness.JournalEventsForAsync(message.TenantId, message.SourceEventId));
        var redelivery = message with
        {
            CorrelationId = Guid.NewGuid(),
            SourceEventTimestamp = message.SourceEventTimestamp!.Value.AddMinutes(1)
        };
        var second = await harness.SendAccountTransactionAsync(redelivery, Guid.NewGuid().ToString("D"));
        var afterDuplicate = Assert.Single(await harness.JournalEventsForAsync(message.TenantId, message.SourceEventId));

        Assert.NotEqual(first.Received.SingleEnvelope<AccountTransactionPostedV1>().Id,
            second.Received.SingleEnvelope<AccountTransactionPostedV1>().Id);
        Assert.Equal(original.Id, afterDuplicate.Id);
        Assert.Equal(JsonSerializer.Serialize(original.Data), JsonSerializer.Serialize(afterDuplicate.Data));
        Assert.Single(await harness.StreamEventsForAsync(message.TenantId, message.SourceEventId));
    }

    [Fact]
    public async Task ReusingAccountTransactionSourceEventForDifferentAmountMovesEnvelopeToErrorQueue()
    {
        await using var harness = await FinanceTestHarness.StartAsync(fixture, accountOpenedScenario: true);
        var message = NewAccountTransaction();
        await harness.SendAccountTransactionAsync(message, Guid.NewGuid().ToString("D"));
        var original = Assert.Single(await harness.JournalEventsForAsync(message.TenantId, message.SourceEventId));

        var rejected = await harness.SendAccountTransactionAsync(
            message with { Amount = message.Amount + 1m },
            Guid.NewGuid().ToString("D"), expectFailure: true);
        var rejectedEnvelope = rejected.MovedToErrorQueue.SingleEnvelope<AccountTransactionPostedV1>();

        Assert.Equal(typeof(SourceEventConflictException).FullName,
            await harness.DeadLetterExceptionTypeAsync(message.TenantId, rejectedEnvelope.Id));
        var afterConflict = Assert.Single(await harness.JournalEventsForAsync(message.TenantId, message.SourceEventId));
        Assert.Equal(original.Id, afterConflict.Id);
        Assert.Equal(JsonSerializer.Serialize(original.Data), JsonSerializer.Serialize(afterConflict.Data));
        Assert.Single(await harness.StreamEventsForAsync(message.TenantId, message.SourceEventId));
    }

    [Fact]
    public async Task TrackedDurableAccountOpenedRetriesTransientPersistenceFailureThenCommitsOnce()
    {
        var message = NewAccountOpened();
        await using (var harness = await FinanceTestHarness.StartAsync(fixture, accountOpenedScenario: true))
        {
            await using var failure = new FinanceStorageFailure(
                fixture, message.AccountId, failures: 2, schema: harness.Schema);
            await failure.InstallAsync();

            var tracked = await harness.SendAccountOpenedAsync(message, Guid.NewGuid().ToString("D"));
            var sent = tracked.Sent.SingleEnvelope<AccountOpened>();
            var received = tracked.Received.SingleEnvelope<AccountOpened>();

            Assert.Equal(sent.Id, received.Id);
            AssertAccountOpenedMatches(message, tracked.MessageSucceeded.SingleMessage<AccountOpened>());
            Assert.Equal(3, await failure.AttemptsAsync());
            await harness.WaitForHandledAsync(message.TenantId, received.Id);

            var persisted = Assert.Single(await harness.JournalEventsForAsync(message.TenantId, message.AccountId));
            Assert.Equal(message.AccountId, persisted.Data.SourceEventId);
            Assert.Equal(2, persisted.Data.Lines.Length);
            Assert.Equal(0m, persisted.Data.Lines.Sum(line => line.Amount));
            Assert.Single(await harness.StreamEventsForAsync(message.TenantId, message.AccountId));
        }

        await new IdentityProbe(fixture).AssertFinanceHttpRecoveredAsync(message.TenantId);
    }

    [Fact]
    public async Task TrackedDurableAccountOpenedReplaysExhaustedErrorAfterRepairAndPersistsOnce()
    {
        await using var harness = await FinanceTestHarness.StartAsync(fixture, accountOpenedScenario: true);
        var message = NewAccountOpened();
        var correlationId = Guid.NewGuid().ToString("D");
        await using var failure = new FinanceStorageFailure(
            fixture, message.AccountId, failures: int.MaxValue, schema: harness.Schema);
        await failure.InstallAsync();

        var failed = await harness.SendAccountOpenedAsync(message, correlationId, expectFailure: true);
        var failedEnvelope = failed.MovedToErrorQueue.SingleEnvelope<AccountOpened>();
        AssertAccountOpenedMatches(message, failed.MovedToErrorQueue.SingleMessage<AccountOpened>());
        Assert.Equal(failed.Sent.SingleEnvelope<AccountOpened>().Id, failedEnvelope.Id);
        Assert.Equal(4L, await failure.AttemptsAsync());
        Assert.Empty(await harness.JournalEventsForAsync(message.TenantId, message.AccountId));

        var storedDeadLetter = Assert.IsType<DeadLetterEnvelope>(
            await harness.DeadLetterForAsync(message.TenantId, failedEnvelope.Id));
        Assert.Equal(failedEnvelope.Id, storedDeadLetter.Id);
        AssertSameEnvelopeBody(failedEnvelope, storedDeadLetter.Envelope,
            "The durable error queue changed the original serialized message body.");
        AssertSameEnvelopeHeaders(failedEnvelope, storedDeadLetter.Envelope,
            "The durable error queue changed the original message headers.");
        Assert.True(correlationId == storedDeadLetter.Envelope.CorrelationId,
            "The durable error queue changed the original correlation id.");
        Assert.True(message.TenantId == storedDeadLetter.Envelope.TenantId,
            "The durable error queue changed the original tenant id.");
        Assert.True("teller1" == storedDeadLetter.Envelope.UserName,
            "The durable error queue changed the original user name.");

        await failure.RepairAsync();
        var replay = await harness.ReplayAccountOpenedAndWaitAsync(message.TenantId, failedEnvelope.Id);
        var replayedEnvelope = replay.Received.SingleEnvelope<AccountOpened>();
        Assert.Equal(failedEnvelope.Id, replayedEnvelope.Id);
        AssertSameEnvelopeBody(failedEnvelope, replayedEnvelope,
            "The replay changed the original serialized message body.");
        AssertSameEnvelopeHeaders(failedEnvelope, replayedEnvelope,
            "The replay changed the original message headers.");
        AssertAccountOpenedMatches(message, replay.Received.SingleMessage<AccountOpened>());
        AssertAccountOpenedMatches(message, replay.ExecutionFinished.SingleMessage<AccountOpened>());
        await harness.WaitForHandledAsync(message.TenantId, failedEnvelope.Id);
        Assert.Null(await harness.DeadLetterForAsync(message.TenantId, failedEnvelope.Id));

        var persisted = Assert.Single(await harness.JournalEventsForAsync(message.TenantId, message.AccountId));
        Assert.Equal(message.AccountId, persisted.Data.SourceEventId);
        Assert.Equal(2, persisted.Data.Lines.Length);
        Assert.Equal(0m, persisted.Data.Lines.Sum(line => line.Amount));
        Assert.Single(await harness.StreamEventsForAsync(message.TenantId, message.AccountId));
        await new IdentityProbe(fixture).AssertFinanceHttpRecoveredAsync(message.TenantId);
    }

    private static AccountOpened NewAccountOpened()
    {
        var businessDate = new DateOnly(2026, 10, 31);
        var accountId = Guid.NewGuid();
        return new AccountOpened(accountId, BankTenantRegistry.DemoBank, 100m, "USD",
            new DateTimeOffset(2026, 10, 31, 12, 0, 0, TimeSpan.Zero))
        {
            PartyId = Guid.NewGuid().ToString("D"),
            BusinessDate = businessDate,
            Terms = new AccountProductTermsSnapshotV1(Guid.NewGuid(), 1, businessDate,
                "USD", 0.01m, [], "Actual365", "ToEven")
        };
    }

    private static AccountTransactionPostedV1 NewAccountTransaction()
    {
        var sourceEventId = Guid.NewGuid();
        return new AccountTransactionPostedV1(
            BankTenantRegistry.DemoBank, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1,
            sourceEventId, sourceEventId, $"synthetic-operation-{sourceEventId:N}",
            new DateOnly(2026, 10, 31), 23m, "USD", "Deposit")
        {
            SourceEventTimestamp = new DateTimeOffset(2026, 10, 31, 12, 0, 0, TimeSpan.Zero),
            SourceStreamVersion = 2
        };
    }

    private static void AssertAccountOpenedMatches(AccountOpened expected, AccountOpened actual)
    {
        Assert.Equal(expected.AccountId, actual.AccountId);
        Assert.Equal(expected.TenantId, actual.TenantId);
        Assert.Equal(expected.OpeningAmount, actual.OpeningAmount);
        Assert.Equal(expected.Currency, actual.Currency);
        Assert.Equal(expected.OpenedAt, actual.OpenedAt);
        Assert.Equal(expected.ContractVersion, actual.ContractVersion);
        Assert.Equal(expected.PartyId, actual.PartyId);
        Assert.Equal(expected.BusinessDate, actual.BusinessDate);
        Assert.Equal(expected.Terms?.ProductId, actual.Terms?.ProductId);
        Assert.Equal(expected.Terms?.ProductVersion, actual.Terms?.ProductVersion);
        Assert.Equal(expected.Terms?.EffectiveFrom, actual.Terms?.EffectiveFrom);
        Assert.Equal(expected.Terms?.Currency, actual.Terms?.Currency);
        Assert.Equal(expected.Terms?.AnnualInterestRate, actual.Terms?.AnnualInterestRate);
        Assert.Equal(expected.Terms?.DayCountConvention, actual.Terms?.DayCountConvention);
        Assert.Equal(expected.Terms?.RoundingPolicy, actual.Terms?.RoundingPolicy);
        Assert.Equal(expected.Terms?.FeeRules.Length, actual.Terms?.FeeRules.Length);
    }

    private static void AssertSameEnvelopeBody(Envelope expected, Envelope actual, string failureMessage)
    {
        var expectedBody = expected.Data ?? [];
        var actualBody = actual.Data ?? [];
        Assert.True(expectedBody.Length > 0 && actualBody.Length > 0, failureMessage);
        Assert.True(
            System.Security.Cryptography.SHA256.HashData(expectedBody)
                .AsSpan().SequenceEqual(System.Security.Cryptography.SHA256.HashData(actualBody)),
            failureMessage);
    }

    private static void AssertSameEnvelopeHeaders(Envelope expected, Envelope actual, string failureMessage) =>
        Assert.True(
            expected.Headers.OrderBy(pair => pair.Key)
                .SequenceEqual(actual.Headers.OrderBy(pair => pair.Key)),
            failureMessage);
}
