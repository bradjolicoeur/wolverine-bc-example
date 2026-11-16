using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class AccountTransactionTests(AspireFixture fixture)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DisplayReferenceAdvancesBalanceWatermarkWithoutAddingTransactionAndCanBeReplayed()
    {
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync("demobank", "teller");
        var accountId = await identity.OpenAsync("demobank", token, new { openingAmount = 100m, currency = "USD" });

        using var balance = await WaitForBalanceAsync(token, accountId, expectedStreamVersion: 2);
        Assert.Equal(2, Property(balance.RootElement, "streamVersion").GetInt64());
        Assert.Equal(100m, Property(balance.RootElement, "currentBalance").GetDecimal());
        using var transactions = await WaitForTransactionsAsync(token, accountId, expectedCount: 1);
        var opening = Assert.Single(Property(transactions.RootElement, "transactions").EnumerateArray());
        Assert.Equal("Opening", Property(opening, "transactionType").GetString());

        await using var probe = new DurabilityProbe(fixture);
        var referenceTimestamp = await probe.ScalarAsync("accounts-demobank", """
            select timestamp::text from mt_events where stream_id = @id and version = 2
            """, accountId) as string;
        Assert.False(string.IsNullOrWhiteSpace(referenceTimestamp));

        var referenceRecordedAt = DateTimeOffset.Parse(
            referenceTimestamp!, System.Globalization.CultureInfo.InvariantCulture);
        using var replay = await GetAsync(token,
            $"/api/accounts/{accountId}/balance?asOfTimestamp={Uri.EscapeDataString(referenceRecordedAt.ToString("O"))}");
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        using var replayed = await JsonDocument.ParseAsync(
            await replay.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
        Assert.Equal(100m, Property(replayed.RootElement, "currentBalance").GetDecimal());
        Assert.Equal("Open", Property(replayed.RootElement, "status").GetString());
    }

    [Fact]
    public async Task DepositWithdrawalHoldAndReleaseAppendFactsAndExposeBalanceWatermark()
    {
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync("demobank", "teller");
        var accountId = await identity.OpenAsync("demobank", token, new { openingAmount = 100m, currency = "USD" });
        await using var broker = new DurabilityProbe(fixture);
        await broker.StartCaptureAsync();

        var businessDate = ProductProbe.BusinessDate;
        const string sharedKey = "lifecycle-operation";
        using var deposit = await PostAsync(token, $"/api/accounts/{accountId}/deposits",
            new { amount = 50m, currency = "USD", businessDate }, $"{sharedKey}-deposit");
        Assert.Equal(HttpStatusCode.OK, deposit.StatusCode);
        using var withdrawal = await PostAsync(token, $"/api/accounts/{accountId}/withdrawals",
            new { amount = 20m, currency = "USD", businessDate }, $"{sharedKey}-withdrawal");
        Assert.Equal(HttpStatusCode.OK, withdrawal.StatusCode);
        var holdId = Guid.NewGuid();
        using var hold = await PostAsync(token, $"/api/accounts/{accountId}/holds",
            new { holdId, amount = 40m, currency = "USD", businessDate }, $"{sharedKey}-hold");
        Assert.Equal(HttpStatusCode.OK, hold.StatusCode);
        using (var heldBalance = await WaitForBalanceAsync(token, accountId, expectedStreamVersion: 5))
        {
            Assert.Equal(40m, Property(heldBalance.RootElement, "heldAmount").GetDecimal());
            Assert.Equal(90m, Property(heldBalance.RootElement, "availableBalance").GetDecimal());
        }
        using var released = await PostAsync(token, $"/api/accounts/{accountId}/holds/{holdId}/release",
            new { currency = "USD", businessDate }, $"{sharedKey}-release");
        Assert.Equal(HttpStatusCode.OK, released.StatusCode);

        using var balance = await WaitForBalanceAsync(token, accountId, expectedStreamVersion: 6);
        Assert.Equal(130m, Property(balance.RootElement, "currentBalance").GetDecimal());
        Assert.Equal(0m, Property(balance.RootElement, "heldAmount").GetDecimal());
        Assert.Equal(130m, Property(balance.RootElement, "availableBalance").GetDecimal());
        Assert.True(Property(balance.RootElement, "streamVersion").GetInt64() >= 6);
        Assert.True(Property(balance.RootElement, "projectionPosition").GetInt64() > 0);

        using var transactions = await WaitForTransactionsAsync(token, accountId, expectedCount: 5);
        var rows = Property(transactions.RootElement, "transactions").EnumerateArray().ToArray();
        Assert.Equal(
            new string?[] { "Opening", "Deposit", "Withdrawal", "HoldPlaced", "HoldReleased" },
            rows.Select(row => Property(row, "transactionType").GetString()).ToArray());
        Assert.Equal(new[] { 100m, 50m, 20m, 40m, 40m },
            rows.Select(row => Property(row, "amount").GetDecimal()).ToArray());
        Assert.All(rows, row =>
        {
            Assert.Equal("USD", Property(row, "currency").GetString());
            Assert.True(Property(row, "sourceEventId").GetGuid() != Guid.Empty);
            Assert.True(Property(row, "streamVersion").GetInt64() > 0);
            Assert.True(Property(row, "projectionPosition").GetInt64() > 0);
        });
        Assert.Equal(holdId, Property(rows[3], "holdId").GetGuid());
        Assert.Equal(holdId, Property(rows[4], "holdId").GetGuid());
        Assert.Equal(Property(transactions.RootElement, "projectionPosition").GetInt64(),
            Property(rows[^1], "projectionPosition").GetInt64());

        var captured = await broker.CaptureAllAsync("accounts-demobank");
        Assert.Equal(4, captured.Count);
        var expectedTypes = new[] { "Deposit", "Withdrawal", "HoldPlaced", "HoldReleased" };
        var expectedKeys = new[] { $"{sharedKey}-deposit", $"{sharedKey}-withdrawal", $"{sharedKey}-hold", $"{sharedKey}-release" };
        var expectedAmounts = new[] { 50m, 20m, 40m, 40m };
        for (var index = 0; index < captured.Count; index++)
        {
            var message = captured[index]!.AsObject();
            var payload = JsonDocument.Parse(message["payload"]!.GetValue<string>());
            using (payload)
            {
                var root = payload.RootElement;
                var sourceEventId = Property(root, "sourceEventId").GetGuid();
                Assert.NotEqual(Guid.Empty, sourceEventId);
                Assert.Equal("demobank", Property(root, "tenantId").GetString());
                Assert.Equal(accountId, Property(root, "accountId").GetGuid());
                Assert.Equal(expectedTypes[index], Property(root, "transactionType").GetString());
                Assert.Equal(expectedKeys[index], Property(root, "operationKey").GetString());
                Assert.Equal(businessDate, DateOnly.Parse(Property(root, "businessDate").GetString()!));
                Assert.Equal(expectedAmounts[index], Property(root, "amount").GetDecimal());
                Assert.Equal("USD", Property(root, "currency").GetString());
                var headers = message["properties"]!["headers"]!.AsObject();
                Assert.Equal(sourceEventId.ToString("D"), headers["source_event_id"]!.GetValue<string>());
            }
        }
    }

    [Fact]
    public async Task IdempotencyReplaysWithinPurposeButSeparatesOperationPurposeAndTenant()
    {
        var identity = new IdentityProbe(fixture);
        var demoToken = await identity.TokenAsync("demobank", "teller");
        var harborToken = await identity.TokenAsync("harborcu", "teller");
        var demoAccount = await identity.OpenAsync("demobank", demoToken, new { openingAmount = 100m, currency = "USD" });
        var harborAccount = await identity.OpenAsync("harborcu", harborToken, new { openingAmount = 100m, currency = "USD" });
        var date = ProductProbe.BusinessDate;

        using var firstDeposit = await PostAsync(demoToken, $"/api/accounts/{demoAccount}/deposits",
            new { amount = 10m, currency = "USD", businessDate = date }, "same-caller-key");
        using var replayedDeposit = await PostAsync(demoToken, $"/api/accounts/{demoAccount}/deposits",
            new { amount = 10m, currency = "USD", businessDate = date }, "same-caller-key");
        Assert.Equal(HttpStatusCode.OK, firstDeposit.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replayedDeposit.StatusCode);
        Assert.Equal(await TransactionIdAsync(firstDeposit), await TransactionIdAsync(replayedDeposit));

        using var withdrawalWithSameKey = await PostAsync(demoToken, $"/api/accounts/{demoAccount}/withdrawals",
            new { amount = 10m, currency = "USD", businessDate = date }, "same-caller-key");
        Assert.Equal(HttpStatusCode.OK, withdrawalWithSameKey.StatusCode);
        Assert.NotEqual(await TransactionIdAsync(firstDeposit), await TransactionIdAsync(withdrawalWithSameKey));

        using var harborDeposit = await PostAsync(harborToken, $"/api/accounts/{harborAccount}/deposits",
            new { amount = 10m, currency = "USD", businessDate = date }, "same-caller-key");
        Assert.Equal(HttpStatusCode.OK, harborDeposit.StatusCode);
        Assert.NotEqual(await TransactionIdAsync(firstDeposit), await TransactionIdAsync(harborDeposit));

        await using var probe = new DurabilityProbe(fixture);
        Assert.Equal(4, await probe.CountAsync("accounts-demobank", "mt_events", demoAccount));
        Assert.Equal(3, await probe.CountAsync("accounts-harborcu", "mt_events", harborAccount));
        using var demoTransactions = await WaitForTransactionsAsync(demoToken, demoAccount, expectedCount: 3);
        Assert.Equal(
            new string?[] { "Opening", "Deposit", "Withdrawal" },
            Property(demoTransactions.RootElement, "transactions").EnumerateArray()
                .Select(row => Property(row, "transactionType").GetString()).ToArray());

        using var changedRequest = await PostAsync(demoToken, $"/api/accounts/{demoAccount}/deposits",
            new { amount = 11m, currency = "USD", businessDate = date }, "same-caller-key");
        Assert.Equal(HttpStatusCode.Conflict, changedRequest.StatusCode);
        Assert.Equal(4, await probe.CountAsync("accounts-demobank", "mt_events", demoAccount));
    }

    [Fact]
    public async Task RejectsExcessPrecisionCurrencyMismatchAndTransactionsBeyondAvailableFunds()
    {
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync("demobank", "teller");
        var accountId = await identity.OpenAsync("demobank", token, new { openingAmount = 100m, currency = "USD" });
        var date = ProductProbe.BusinessDate;

        using var invalidPrecision = await PostAsync(token, $"/api/accounts/{accountId}/deposits",
            new { amount = 1.001m, currency = "USD", businessDate = date }, "precision-check");
        Assert.Equal(HttpStatusCode.BadRequest, invalidPrecision.StatusCode);

        using var unsupportedCurrency = await PostAsync(token, $"/api/accounts/{accountId}/deposits",
            new { amount = 1m, currency = "AUD", businessDate = date }, "unsupported-currency");
        Assert.Equal(HttpStatusCode.BadRequest, unsupportedCurrency.StatusCode);

        using var mismatchedCurrency = await PostAsync(token, $"/api/accounts/{accountId}/deposits",
            new { amount = 1m, currency = "EUR", businessDate = date }, "currency-mismatch");
        Assert.Equal(HttpStatusCode.BadRequest, mismatchedCurrency.StatusCode);

        using var excessiveWithdrawal = await PostAsync(token, $"/api/accounts/{accountId}/withdrawals",
            new { amount = 100.01m, currency = "USD", businessDate = date }, "excess-withdrawal");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, excessiveWithdrawal.StatusCode);

        var holdId = Guid.NewGuid();
        using var excessiveHold = await PostAsync(token, $"/api/accounts/{accountId}/holds",
            new { holdId, amount = 100.01m, currency = "USD", businessDate = date }, "excess-hold");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, excessiveHold.StatusCode);

        await using var probe = new DurabilityProbe(fixture);
        Assert.Equal(2, await probe.CountAsync("accounts-demobank", "mt_events", accountId));
        using var balance = await WaitForBalanceAsync(token, accountId, expectedStreamVersion: 2);
        Assert.Equal(100m, Property(balance.RootElement, "currentBalance").GetDecimal());
        Assert.Equal(100m, Property(balance.RootElement, "availableBalance").GetDecimal());
    }

    [Fact]
    public async Task FrozenDormantAndClosedAccountsRejectWithdrawalsAndNewHolds()
    {
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync("demobank", "teller");
        var date = ProductProbe.BusinessDate;
        var frozenAccount = await identity.OpenAsync("demobank", token, new { openingAmount = 100m, currency = "USD" });
        var dormantAccount = await identity.OpenAsync("demobank", token, new { openingAmount = 100m, currency = "USD" });
        var closedAccount = await identity.OpenAsync("demobank", token, new { openingAmount = 100m, currency = "USD" });

        using var freeze = await PostAsync(token, $"/api/accounts/{frozenAccount}/freeze",
            new { reasonCode = "customer-request", businessDate = date }, "freeze-account");
        Assert.Equal(HttpStatusCode.NoContent, freeze.StatusCode);
        using var dormant = await PostAsync(token, $"/api/accounts/{dormantAccount}/dormancy",
            new { reasonCode = "inactive", businessDate = date }, "mark-dormant");
        Assert.Equal(HttpStatusCode.NoContent, dormant.StatusCode);

        using var settleClosedAccount = await PostAsync(token, $"/api/accounts/{closedAccount}/withdrawals",
            new { amount = 100m, currency = "USD", businessDate = date }, "zero-balance-before-close");
        Assert.Equal(HttpStatusCode.OK, settleClosedAccount.StatusCode);
        using var close = await PostAsync(token, $"/api/accounts/{closedAccount}/close",
            new { reasonCode = "customer-request", businessDate = date }, "close-account");
        Assert.Equal(HttpStatusCode.NoContent, close.StatusCode);

        foreach (var accountId in new[] { frozenAccount, dormantAccount, closedAccount })
        {
            using var withdrawal = await PostAsync(token, $"/api/accounts/{accountId}/withdrawals",
                new { amount = 1m, currency = "USD", businessDate = date }, $"blocked-withdrawal-{accountId:N}");
            Assert.Equal(HttpStatusCode.Conflict, withdrawal.StatusCode);
            using var hold = await PostAsync(token, $"/api/accounts/{accountId}/holds",
                new { holdId = Guid.NewGuid(), amount = 1m, currency = "USD", businessDate = date },
                $"blocked-hold-{accountId:N}");
            Assert.Equal(HttpStatusCode.Conflict, hold.StatusCode);
        }
    }

    [Fact]
    public async Task LifecycleTransitionsAppendFactsAndInvalidTransitionsDoNotChangeState()
    {
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync("demobank", "teller");
        var accountId = await identity.OpenAsync("demobank", token, new { openingAmount = 100m, currency = "USD" });
        var date = ProductProbe.BusinessDate;

        using var invalidUnfreeze = await PostAsync(token, $"/api/accounts/{accountId}/unfreeze",
            new { reasonCode = "not-frozen", businessDate = date }, "invalid-unfreeze");
        Assert.Equal(HttpStatusCode.Conflict, invalidUnfreeze.StatusCode);

        using var freeze = await PostAsync(token, $"/api/accounts/{accountId}/freeze",
            new { reasonCode = "review", businessDate = date }, "state-freeze");
        Assert.Equal(HttpStatusCode.NoContent, freeze.StatusCode);
        using var invalidDormancy = await PostAsync(token, $"/api/accounts/{accountId}/dormancy",
            new { reasonCode = "wrong-state", businessDate = date }, "invalid-dormancy");
        Assert.Equal(HttpStatusCode.Conflict, invalidDormancy.StatusCode);

        using var unfreeze = await PostAsync(token, $"/api/accounts/{accountId}/unfreeze",
            new { reasonCode = "review-complete", businessDate = date }, "state-unfreeze");
        Assert.Equal(HttpStatusCode.NoContent, unfreeze.StatusCode);
        using var dormant = await PostAsync(token, $"/api/accounts/{accountId}/dormancy",
            new { reasonCode = "inactive", businessDate = date }, "state-dormant");
        Assert.Equal(HttpStatusCode.NoContent, dormant.StatusCode);
        using var reactivate = await PostAsync(token, $"/api/accounts/{accountId}/reactivate",
            new { reasonCode = "customer-contact", businessDate = date }, "state-reactivate");
        Assert.Equal(HttpStatusCode.NoContent, reactivate.StatusCode);

        using var balance = await WaitForBalanceAsync(token, accountId, expectedStreamVersion: 6);
        Assert.Equal("Open", Property(balance.RootElement, "status").GetString());
        var lifecycleEvents = Property(balance.RootElement, "lifecycleEvents").EnumerateArray().ToArray();
        Assert.Equal(
            new string?[] { "Frozen", "Open", "Dormant", "Open" },
            lifecycleEvents.Select(item => Property(item, "state").GetString()).ToArray());
        Assert.Equal(
            new string?[] { "review", "review-complete", "inactive", "customer-contact" },
            lifecycleEvents.Select(item => Property(item, "reasonCode").GetString()).ToArray());
        Assert.All(lifecycleEvents, item =>
        {
            Assert.Equal(date, DateOnly.Parse(Property(item, "businessDate").GetString()!));
            Assert.True(Property(item, "recordedAt").GetDateTimeOffset() > DateTimeOffset.MinValue);
            Assert.True(Property(item, "projectionPosition").GetInt64() > 0);
        });
        var frozenRecordedAt = Property(lifecycleEvents[0], "recordedAt").GetDateTimeOffset();
        using var frozenReplay = await GetAsync(token,
            $"/api/accounts/{accountId}/balance?asOfTimestamp={Uri.EscapeDataString(frozenRecordedAt.ToString("O"))}");
        Assert.Equal(HttpStatusCode.OK, frozenReplay.StatusCode);
        using var frozenJson = await JsonDocument.ParseAsync(
            await frozenReplay.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
        Assert.Equal("Frozen", Property(frozenJson.RootElement, "status").GetString());
        Assert.Equal(new string?[] { "Frozen" },
            Property(frozenJson.RootElement, "lifecycleEvents").EnumerateArray()
                .Select(item => Property(item, "state").GetString()).ToArray());
    }

    [Fact]
    public async Task CannotCloseAccountWithAnActiveHoldOrNonzeroBalance()
    {
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync("demobank", "teller");
        var accountId = await identity.OpenAsync("demobank", token, new { openingAmount = 50m, currency = "USD" });
        var date = ProductProbe.BusinessDate;
        var holdId = Guid.NewGuid();
        using var hold = await PostAsync(token, $"/api/accounts/{accountId}/holds",
            new { holdId, amount = 10m, currency = "USD", businessDate = date }, "close-guard-hold");
        Assert.Equal(HttpStatusCode.OK, hold.StatusCode);

        using var heldClose = await PostAsync(token, $"/api/accounts/{accountId}/close",
            new { reasonCode = "customer-request", businessDate = date }, "close-with-hold");
        Assert.Equal(HttpStatusCode.Conflict, heldClose.StatusCode);

        using var release = await PostAsync(token, $"/api/accounts/{accountId}/holds/{holdId}/release",
            new { currency = "USD", businessDate = date }, "close-guard-release");
        Assert.Equal(HttpStatusCode.OK, release.StatusCode);
        using var nonzeroClose = await PostAsync(token, $"/api/accounts/{accountId}/close",
            new { reasonCode = "customer-request", businessDate = date }, "close-with-balance");
        Assert.Equal(HttpStatusCode.Conflict, nonzeroClose.StatusCode);

        using var withdraw = await PostAsync(token, $"/api/accounts/{accountId}/withdrawals",
            new { amount = 50m, currency = "USD", businessDate = date }, "zero-before-close");
        Assert.Equal(HttpStatusCode.OK, withdraw.StatusCode);
        using var close = await PostAsync(token, $"/api/accounts/{accountId}/close",
            new { reasonCode = "customer-request", businessDate = date }, "close-zero-balance");
        Assert.Equal(HttpStatusCode.NoContent, close.StatusCode);

        using var balance = await WaitForBalanceAsync(token, accountId, expectedStreamVersion: 6);
        Assert.Equal("Closed", Property(balance.RootElement, "status").GetString());
        Assert.Equal(0m, Property(balance.RootElement, "currentBalance").GetDecimal());
        Assert.Equal(0m, Property(balance.RootElement, "heldAmount").GetDecimal());
        Assert.Equal("Closed", Property(Property(balance.RootElement, "lifecycleEvents").EnumerateArray().Last(), "state").GetString());
    }

    [Fact]
    public async Task RecordedTimestampReplayUsesEventTimeRatherThanBusinessDateAndRejectsInvalidTimestamps()
    {
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync("demobank", "teller");
        var accountId = await identity.OpenAsync("demobank", token, new { openingAmount = 100m, currency = "USD" });
        await using var probe = new DurabilityProbe(fixture);
        var openingTimestampText = await probe.ScalarAsync(
            "accounts-demobank",
            "select timestamp::text from mt_events where stream_id = @id and version = 1",
            accountId) as string;
        Assert.False(string.IsNullOrWhiteSpace(openingTimestampText));
        var openingTimestamp = DateTimeOffset.Parse(openingTimestampText!);
        var beforeDepositBoundary = DateTimeOffset.UtcNow;
        Assert.True(beforeDepositBoundary > openingTimestamp);
        var historicalBusinessDate = ProductProbe.BusinessDate.AddDays(-30);
        using var deposit = await PostAsync(token, $"/api/accounts/{accountId}/deposits",
            new { amount = 25m, currency = "USD", businessDate = historicalBusinessDate }, "backdated-deposit");
        Assert.Equal(HttpStatusCode.OK, deposit.StatusCode);

        using var beforeDeposit = await GetAsync(token,
            $"/api/accounts/{accountId}/balance?asOfTimestamp={Uri.EscapeDataString(beforeDepositBoundary.ToString("O"))}");
        Assert.Equal(HttpStatusCode.OK, beforeDeposit.StatusCode);
        using var beforeJson = await JsonDocument.ParseAsync(
            await beforeDeposit.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
        Assert.Equal(100m, Property(beforeJson.RootElement, "currentBalance").GetDecimal());
        Assert.Equal(beforeDepositBoundary, Property(beforeJson.RootElement, "asOfEventTimestamp").GetDateTimeOffset());
        Assert.NotEqual(historicalBusinessDate.ToString("yyyy-MM-dd"),
            Property(beforeJson.RootElement, "lastIncludedBusinessDate").GetString());

        var afterDepositBoundary = DateTimeOffset.UtcNow.AddMinutes(1);
        using var afterDeposit = await GetAsync(token,
            $"/api/accounts/{accountId}/balance?asOfTimestamp={Uri.EscapeDataString(afterDepositBoundary.ToString("O"))}");
        Assert.Equal(HttpStatusCode.OK, afterDeposit.StatusCode);
        using var afterJson = await JsonDocument.ParseAsync(
            await afterDeposit.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
        Assert.Equal(125m, Property(afterJson.RootElement, "currentBalance").GetDecimal());
        Assert.Equal(afterDepositBoundary, Property(afterJson.RootElement, "asOfEventTimestamp").GetDateTimeOffset());
        Assert.Equal(historicalBusinessDate.ToString("yyyy-MM-dd"),
            Property(afterJson.RootElement, "lastIncludedBusinessDate").GetString());
        Assert.True(Property(afterJson.RootElement, "eventWatermark").GetInt64() >
                    Property(beforeJson.RootElement, "eventWatermark").GetInt64());
        var lastIncludedRecordedAt = Property(afterJson.RootElement, "lastIncludedEventTimestamp").GetDateTimeOffset();
        var lastIncludedOccurredAt = Property(afterJson.RootElement, "lastIncludedOccurredAt").GetDateTimeOffset();
        Assert.True(lastIncludedRecordedAt > openingTimestamp);
        Assert.NotEqual(historicalBusinessDate, DateOnly.FromDateTime(lastIncludedOccurredAt.UtcDateTime));

        using var invalidTimestamp = await GetAsync(token,
            $"/api/accounts/{accountId}/balance?asOfTimestamp=not-a-timestamp");
        Assert.Equal(HttpStatusCode.BadRequest, invalidTimestamp.StatusCode);
        using var missingOffset = await GetAsync(token,
            $"/api/accounts/{accountId}/balance?asOfTimestamp=2026-10-20T12%3A00%3A00");
        Assert.Equal(HttpStatusCode.BadRequest, missingOffset.StatusCode);
    }

    [Fact]
    public async Task BackdatedPostingAndCompensationPreserveEarlierRecordedBalanceBoundaries()
    {
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync("demobank", "teller");
        var accountId = await identity.OpenAsync("demobank", token, new { openingAmount = 100m, currency = "USD" });
        await using var probe = new DurabilityProbe(fixture);
        var openingBoundary = await RecordedTimestampAsync(1);
        using var original = await ReadRecordedBalanceAsync(token, accountId, openingBoundary);
        Assert.Equal(100m, Property(original.RootElement, "currentBalance").GetDecimal());

        var businessDate = ProductProbe.BusinessDate.AddDays(-30);
        using var latePosting = await PostAsync(token, $"/api/accounts/{accountId}/deposits",
            new { amount = 25m, currency = "USD", businessDate }, $"late-posting-{accountId:N}");
        Assert.Equal(HttpStatusCode.OK, latePosting.StatusCode);
        var postingBoundary = await RecordedTimestampAsync(3);
        Assert.True(postingBoundary > openingBoundary);
        using var afterFirstPosting = await ReadRecordedBalanceAsync(token, accountId, postingBoundary);
        Assert.Equal(125m, Property(afterFirstPosting.RootElement, "currentBalance").GetDecimal());
        Assert.Equal(businessDate.ToString("yyyy-MM-dd"),
            Property(afterFirstPosting.RootElement, "lastIncludedBusinessDate").GetString());

        using var compensation = await PostAsync(token, $"/api/accounts/{accountId}/withdrawals",
            new { amount = 25m, currency = "USD", businessDate }, $"compensating-posting-{accountId:N}");
        Assert.Equal(HttpStatusCode.OK, compensation.StatusCode);
        var correctionBoundary = await RecordedTimestampAsync(4);
        Assert.True(correctionBoundary > postingBoundary);
        using var afterCorrection = await ReadRecordedBalanceAsync(token, accountId, correctionBoundary);
        Assert.Equal(100m, Property(afterCorrection.RootElement, "currentBalance").GetDecimal());
        Assert.Equal(businessDate.ToString("yyyy-MM-dd"),
            Property(afterCorrection.RootElement, "lastIncludedBusinessDate").GetString());
        Assert.True(Property(afterFirstPosting.RootElement, "eventWatermark").GetInt64() >
                    Property(original.RootElement, "eventWatermark").GetInt64());
        Assert.True(Property(afterCorrection.RootElement, "eventWatermark").GetInt64() >
                    Property(afterFirstPosting.RootElement, "eventWatermark").GetInt64());

        using var originalAfterCorrection = await ReadRecordedBalanceAsync(token, accountId, openingBoundary);
        using var firstPostingAfterCorrection = await ReadRecordedBalanceAsync(token, accountId, postingBoundary);
        Assert.Equal(original.RootElement.GetRawText(), originalAfterCorrection.RootElement.GetRawText());
        Assert.Equal(afterFirstPosting.RootElement.GetRawText(), firstPostingAfterCorrection.RootElement.GetRawText());
        Assert.Equal(4, await probe.CountAsync("accounts-demobank", "mt_events", accountId));

        async Task<DateTimeOffset> RecordedTimestampAsync(int version)
        {
            var timestamp = await probe.ScalarAsync("accounts-demobank",
                $"select timestamp::text from mt_events where stream_id = @id and version = {version}",
                accountId) as string;
            Assert.False(string.IsNullOrWhiteSpace(timestamp));
            return DateTimeOffset.Parse(timestamp!, System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    [Fact]
    public async Task EquivalentUtcAndNonzeroOffsetBoundariesReturnIdenticalRecordedStateAndWatermark()
    {
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync("demobank", "teller");
        var accountId = await identity.OpenAsync("demobank", token, new { openingAmount = 100m, currency = "USD" });
        using var freeze = await PostAsync(token, $"/api/accounts/{accountId}/freeze",
            new { reasonCode = "offset-replay", businessDate = ProductProbe.BusinessDate }, $"offset-freeze-{accountId:N}");
        Assert.Equal(HttpStatusCode.NoContent, freeze.StatusCode);

        var utcBoundary = DateTimeOffset.UtcNow;
        var offsetBoundary = utcBoundary.ToOffset(TimeSpan.FromMinutes(330));
        Assert.NotEqual(utcBoundary.ToString("O"), offsetBoundary.ToString("O"));
        using var utc = await ReadRecordedBalanceAsync(token, accountId, utcBoundary);
        using var offset = await ReadRecordedBalanceAsync(token, accountId, offsetBoundary);
        Assert.Equal(utcBoundary, Property(utc.RootElement, "asOfEventTimestamp").GetDateTimeOffset());
        Assert.Equal(utcBoundary, Property(offset.RootElement, "asOfEventTimestamp").GetDateTimeOffset());
        Assert.Equal("Frozen", Property(utc.RootElement, "status").GetString());
        Assert.True(Property(utc.RootElement, "eventWatermark").GetInt64() > 0);
        foreach (var property in utc.RootElement.EnumerateObject())
        {
            if (property.Name == "asOfEventTimestamp") continue;
            Assert.Equal(property.Value.GetRawText(), offset.RootElement.GetProperty(property.Name).GetRawText());
        }
    }

    [Fact]
    public async Task RejectedRequestSnapshotWaitsForAccountProjectionAndIgnoresReferenceAllocatorStream()
    {
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync("demobank", "teller");
        var accountId = await identity.OpenAsync("demobank", token, new { openingAmount = 100m, currency = "USD" });
        using var freeze = await PostAsync(token, $"/api/accounts/{accountId}/freeze",
            new { reasonCode = "snapshot-regression", businessDate = ProductProbe.BusinessDate },
            $"snapshot-freeze-{accountId:N}");
        Assert.Equal(HttpStatusCode.NoContent, freeze.StatusCode);

        await identity.AssertDeniedWithoutWritesAsync(async () =>
        {
            Assert.Equal(3L, await identity.ScalarAsync("accounts-demobank",
                "select (data->>'StreamVersion')::bigint from mt_doc_accountbalancereadmodel where id = @id", accountId));
            Assert.Equal("Frozen", await identity.ScalarAsync("accounts-demobank",
                "select data->>'Status' from mt_doc_accountbalancereadmodel where id = @id", accountId));
            using var rejected = await PostAsync("", $"/api/accounts/{accountId}/deposits",
                new { amount = 25m, currency = "USD", businessDate = ProductProbe.BusinessDate },
                $"snapshot-rejected-{accountId:N}");
            Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        });
    }

    private async Task<JsonDocument> ReadRecordedBalanceAsync(string token, Guid accountId, DateTimeOffset boundary)
    {
        using var response = await GetAsync(token,
            $"/api/accounts/{accountId}/balance?asOfTimestamp={Uri.EscapeDataString(boundary.ToString("O"))}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
    }

    private async Task<HttpResponseMessage> PostAsync(string token, string path, object body, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("Idempotency-Key", key);
        return await fixture.Accounts.SendAsync(request, Cancellation);
    }

    private async Task<JsonDocument> WaitForBalanceAsync(string token, Guid accountId, long expectedStreamVersion)
    {
        await DurabilityProbe.UntilAsync(async () =>
        {
            using var response = await GetAsync(token, $"/api/accounts/{accountId}/balance");
            if (response.StatusCode != HttpStatusCode.OK) return false;
            using var json = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
            return Property(json.RootElement, "streamVersion").GetInt64() >= expectedStreamVersion;
        }, $"Accounts balance projection for stream version {expectedStreamVersion}");
        using var final = await GetAsync(token, $"/api/accounts/{accountId}/balance");
        Assert.Equal(HttpStatusCode.OK, final.StatusCode);
        return await JsonDocument.ParseAsync(await final.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
    }

    private async Task<JsonDocument> WaitForTransactionsAsync(string token, Guid accountId, int expectedCount)
    {
        await DurabilityProbe.UntilAsync(async () =>
        {
            using var response = await GetAsync(token, $"/api/accounts/{accountId}/transactions");
            if (response.StatusCode != HttpStatusCode.OK) return false;
            using var json = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
            return Property(json.RootElement, "transactions").GetArrayLength() >= expectedCount;
        }, $"Accounts transaction projection with {expectedCount} facts");
        using var final = await GetAsync(token, $"/api/accounts/{accountId}/transactions");
        Assert.Equal(HttpStatusCode.OK, final.StatusCode);
        return await JsonDocument.ParseAsync(await final.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
    }

    private async Task<HttpResponseMessage> GetAsync(string token, string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await fixture.Accounts.SendAsync(request, Cancellation);
    }

    private static async Task<Guid> TransactionIdAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancellation));
        return Property(json.RootElement, "transactionId").GetGuid();
    }

    private static JsonElement Property(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
                if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return property.Value;

            foreach (var property in element.EnumerateObject())
            {
                if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                {
                    try { return Property(property.Value, name); }
                    catch (InvalidOperationException) { }
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray())
            {
                try { return Property(item, name); }
                catch (InvalidOperationException) { }
            }
        throw new InvalidOperationException($"No {name} property found.");
    }
}
