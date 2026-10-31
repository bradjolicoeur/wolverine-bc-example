using System.Text.Json;
using CoreBanking.Accounts.Contracts;
using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Wolverine;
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

        Assert.Equal(message, tracked.Sent.SingleMessage<AccountOpened>());
        Assert.Equal(message, tracked.Received.SingleMessage<AccountOpened>());
        Assert.Equal(message, tracked.MessageSucceeded.SingleMessage<AccountOpened>());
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
        var firstCorrelationId = Guid.NewGuid().ToString("D");
        var secondCorrelationId = Guid.NewGuid().ToString("D");

        var first = await harness.SendAccountOpenedAsync(message, firstCorrelationId);
        var original = Assert.Single(await harness.JournalEventsForAsync(message.TenantId, message.AccountId));
        var second = await harness.SendAccountOpenedAsync(message, secondCorrelationId);
        var afterDuplicate = Assert.Single(await harness.JournalEventsForAsync(message.TenantId, message.AccountId));

        Assert.Equal(message, first.Sent.SingleMessage<AccountOpened>());
        Assert.Equal(message, first.Received.SingleMessage<AccountOpened>());
        Assert.Equal(message, second.Sent.SingleMessage<AccountOpened>());
        Assert.Equal(message, second.Received.SingleMessage<AccountOpened>());
        Assert.Equal(message, first.MessageSucceeded.SingleMessage<AccountOpened>());
        Assert.Equal(message, second.MessageSucceeded.SingleMessage<AccountOpened>());
        Assert.NotEqual(firstCorrelationId, secondCorrelationId);
        Assert.NotEqual(
            first.Received.SingleEnvelope<AccountOpened>().Id,
            second.Received.SingleEnvelope<AccountOpened>().Id);
        Assert.Equal(original.Id, afterDuplicate.Id);
        Assert.Equal(JsonSerializer.Serialize(original.Data), JsonSerializer.Serialize(afterDuplicate.Data));
        Assert.Single(await harness.StreamEventsForAsync(message.TenantId, message.AccountId));
    }

    private static AccountOpened NewAccountOpened()
    {
        var businessDate = DateOnly.FromDateTime(DateTime.UtcNow);
        var accountId = Guid.NewGuid();
        return new AccountOpened(accountId, BankTenantRegistry.DemoBank, 100m, "USD", DateTimeOffset.UtcNow)
        {
            PartyId = Guid.NewGuid().ToString("D"),
            BusinessDate = businessDate,
            Terms = new AccountProductTermsSnapshotV1(Guid.NewGuid(), 1, businessDate,
                "USD", 0.01m, [], "Actual365", "ToEven")
        };
    }
}
