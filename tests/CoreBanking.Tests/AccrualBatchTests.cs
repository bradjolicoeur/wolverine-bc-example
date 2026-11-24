using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Aspire.Hosting.Testing;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace CoreBanking.Tests;

[Collection(DemoFaultAspireCollection.Name)]
public sealed class AccrualBatchTests(DemoFaultAspireFixture fixture)
{
    private static readonly DateOnly LeapDay = new(2024, 2, 29);
    private static readonly DateOnly DayAfterLeapDay = new(2024, 3, 1);
    private const string NewYork = "America/New_York";
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DailyRunsUseImmutableProductVersionsActualDayCountAndRoundingAndReplayOnce()
    {
        var identity = new IdentityProbe(fixture);
        var teller = await identity.TokenAsync("demobank", "teller");
        var ops = await identity.TokenAsync("demobank", "ops");
        await using var products = new ProductProbe(fixture);
        await using var durability = new DurabilityProbe(fixture);

        var versionedProductId = await products.CreateDraftAsync("demobank", ops);
        var version1 = await products.DefineVersionAsync("demobank", ops, versionedProductId, LeapDay,
            new ProductTerms("USD", 0.001825m, [], "Actual365", "ToEven"));
        await products.PublishAsync("demobank", ops, versionedProductId, version1);
        await products.WaitForCatalogContainsAsync("demobank", ops, LeapDay, versionedProductId, version1);
        await products.WaitForAvailableAsync("demobank", versionedProductId, version1);

        var version2 = await products.DefineVersionAsync("demobank", ops, versionedProductId, DayAfterLeapDay,
            new ProductTerms("USD", 0.001825m, [], "Actual365", "AwayFromZero"));
        await products.PublishAsync("demobank", ops, versionedProductId, version2);
        await products.WaitForCatalogContainsAsync("demobank", ops, DayAfterLeapDay, versionedProductId, version2);
        await products.WaitForAvailableAsync("demobank", versionedProductId, version2);

        var actual360Product = await products.CreatePublishedAsync("demobank", ops, LeapDay,
            new ProductTerms("USD", 0.00181m, [], "Actual360", "ToEven"));

        var actual365ToEvenAccount = await OpenAccountAsync(
            identity, teller, versionedProductId, version1, LeapDay);
        var actual365AwayAccount = await OpenAccountAsync(
            identity, teller, versionedProductId, version2, DayAfterLeapDay);
        var actual360Account = await OpenAccountAsync(
            identity, teller, actual360Product.ProductId, actual360Product.ProductVersion, LeapDay);

        await RequestDailyAsync("demobank", ops, LeapDay);

        var leapDayVersion1Key = ProductRunKey("demobank", LeapDay, versionedProductId, version1, "USD");
        var leapDayVersion1Events = await WaitForBatchPostedAsync(
            AccrualStreamId(leapDayVersion1Key), "accruals-demobank");
        var leapDayActual360Key = ProductRunKey(
            "demobank", LeapDay, actual360Product.ProductId, actual360Product.ProductVersion, "USD");
        var leapDayActual360Events = await WaitForBatchPostedAsync(
            AccrualStreamId(leapDayActual360Key), "accruals-demobank");

        var noInterestLeapResult = Assert.Single(EventsOfType(leapDayVersion1Events, "accrual_batch_completed"));
        Assert.Equal(0, Property(EventData(noInterestLeapResult), "resultCount").GetInt32());
        var actual360LeapResult = Assert.Single(EventsOfType(leapDayActual360Events, "accrual_calculated"));
        Assert.Equal("Actual360", Property(EventData(actual360LeapResult), "dayCountConvention").GetString());
        Assert.Equal("ToEven", Property(EventData(actual360LeapResult), "roundingPolicy").GetString());
        Assert.Equal(0.01m, Property(EventData(actual360LeapResult), "amount").GetDecimal());
        Assert.Equal(LeapDay, DateOnly.Parse(Property(EventData(actual360LeapResult), "businessDate").GetString()!));
        var actual360SourceEventId = Property(EventData(actual360LeapResult), "sourceEventId").GetGuid();

        await WaitForAccountTransactionAsync(teller, actual360Account, "InterestAccrued", LeapDay, 0.01m);
        await WaitForFinanceJournalAsync(actual360SourceEventId);

        await using var partialPostingFailure = new AccountsAccrualStorageFailure(
            fixture, actual365AwayAccount, failures: 2);
        await partialPostingFailure.InstallAsync();
        await RequestDailyAsync("demobank", ops, DayAfterLeapDay);

        var version1NextDayKey = ProductRunKey("demobank", DayAfterLeapDay, versionedProductId, version1, "USD");
        var version1NextDayEvents = await WaitForBatchPostedAsync(
            AccrualStreamId(version1NextDayKey), "accruals-demobank");
        var version2NextDayKey = ProductRunKey("demobank", DayAfterLeapDay, versionedProductId, version2, "USD");
        var version2NextDayEvents = await WaitForBatchPostedAsync(
            AccrualStreamId(version2NextDayKey), "accruals-demobank");
        Assert.Equal(3, await partialPostingFailure.AttemptsAsync());
        var actual360NextDayKey = ProductRunKey(
            "demobank", DayAfterLeapDay, actual360Product.ProductId, actual360Product.ProductVersion, "USD");
        var actual360NextDayEvents = await WaitForBatchPostedAsync(
            AccrualStreamId(actual360NextDayKey), "accruals-demobank");

        Assert.Equal(0, Property(EventData(
            Assert.Single(EventsOfType(version1NextDayEvents, "accrual_batch_completed"))), "resultCount").GetInt32());
        var selectedVersion = Assert.Single(EventsOfType(version2NextDayEvents, "accrual_calculated"));
        Assert.Equal(version2, Property(EventData(selectedVersion), "productVersion").GetInt32());
        Assert.Equal(actual365AwayAccount, Property(EventData(selectedVersion), "accountId").GetGuid());
        Assert.Equal("Actual365", Property(EventData(selectedVersion), "dayCountConvention").GetString());
        Assert.Equal("AwayFromZero", Property(EventData(selectedVersion), "roundingPolicy").GetString());
        Assert.Equal(0.01m, Property(EventData(selectedVersion), "amount").GetDecimal());
        Assert.Equal(DayAfterLeapDay,
            DateOnly.Parse(Property(EventData(selectedVersion), "businessDate").GetString()!));
        var version2SourceEventId = Property(EventData(selectedVersion), "sourceEventId").GetGuid();
        Assert.Single(EventsOfType(version2NextDayEvents, "accrual_posting_acknowledged"));
        Assert.Single(EventsOfType(version2NextDayEvents, "accrual_batch_posted"));

        var actual360NextDay = Assert.Single(EventsOfType(actual360NextDayEvents, "accrual_calculated"));
        Assert.Equal(actual360Account, Property(EventData(actual360NextDay), "accountId").GetGuid());
        Assert.Equal(0.01m, Property(EventData(actual360NextDay), "amount").GetDecimal());

        await AssertNoAccountTransactionAsync(teller, actual365ToEvenAccount, "InterestAccrued", LeapDay);
        await WaitForAccountTransactionAsync(teller, actual365AwayAccount, "InterestAccrued", DayAfterLeapDay, 0.01m);
        await WaitForAccountTransactionAsync(teller, actual360Account, "InterestAccrued", DayAfterLeapDay, 0.01m);
        await WaitForFinanceJournalAsync(version2SourceEventId);

        var beforeReplayVersion2 = await EventCountAsync("accruals-demobank", AccrualStreamId(version2NextDayKey));
        var beforeReplayAccount = await durability.CountAsync("accounts-demobank", "mt_events", actual365AwayAccount);
        var beforeReplayFinance = await durability.CountAsync("finance-demobank", "mt_events", version2SourceEventId);
        var handledBeforeReplay = await ReadDailyEnvelopesAsync();
        await RequestDailyAsync("demobank", ops, DayAfterLeapDay);

        await WaitForDailyReplayHandledAsync(handledBeforeReplay);
        Assert.Equal(beforeReplayVersion2,
            await EventCountAsync("accruals-demobank", AccrualStreamId(version2NextDayKey)));
        Assert.Equal(beforeReplayAccount,
            await durability.CountAsync("accounts-demobank", "mt_events", actual365AwayAccount));
        Assert.Equal(beforeReplayFinance,
            await durability.CountAsync("finance-demobank", "mt_events", version2SourceEventId));
    }

    [Fact]
    public async Task ConcurrentAccountAccrualAcknowledgementsRetryAndCompleteTheBatch()
    {
        const int accountCount = 8;
        const string tenant = "demobank";
        var identity = new IdentityProbe(fixture);
        var ops = await identity.TokenAsync(tenant, "ops");
        var teller = await identity.TokenAsync(tenant, "teller");
        await using var products = new ProductProbe(fixture);

        var product = await products.CreatePublishedAsync(tenant, ops, LeapDay,
            new ProductTerms("USD", 0.00365m, [], "Actual365", "AwayFromZero"));
        var accountIds = new List<Guid>(accountCount);
        for (var index = 0; index < accountCount; index++)
            accountIds.Add(await OpenAccountAsync(identity, teller, product.ProductId, product.ProductVersion, LeapDay));

        var deadLettersBefore = await AccountAccrualDeadLetterCountAsync();
        await RequestDailyAsync(tenant, ops, LeapDay);

        var runKey = ProductRunKey(tenant, LeapDay, product.ProductId, product.ProductVersion, "USD");
        var events = await WaitForBatchPostedAsync(AccrualStreamId(runKey), "accruals-demobank");
        var calculated = EventsOfType(events, "accrual_calculated").ToArray();
        var acknowledgements = EventsOfType(events, "accrual_posting_acknowledged").ToArray();

        Assert.Equal(accountCount, calculated.Length);
        Assert.Equal(accountCount, acknowledgements.Length);
        Assert.Equal(accountIds.Order(), calculated.Select(item =>
            Property(EventData(item), "accountId").GetGuid()).Order());
        Assert.Equal(accountIds.Order(), acknowledgements.Select(item =>
            Property(EventData(item), "accountId").GetGuid()).Order());
        Assert.Single(EventsOfType(events, "accrual_batch_posted"));
        Assert.Single(EventsOfType(events, "daily_accrual_completion_published"));
        Assert.Equal(deadLettersBefore, await AccountAccrualDeadLetterCountAsync());
    }

    [Fact]
    public async Task DevelopmentFaultDemoRetriesEodAndAccrualWithoutDuplicatingAccountOrLedgerEffects()
    {
        var identity = new IdentityProbe(fixture);
        var ops = await identity.TokenAsync("demobank", "ops");
        var auditor = await identity.TokenAsync("demobank", "auditor");
        var teller = await identity.TokenAsync("demobank", "teller");
        using var accruals = fixture.Application.CreateHttpClient("accruals-service");
        await using var products = new ProductProbe(fixture);
        await using var durability = new DurabilityProbe(fixture);

        var financeFaultsBefore = await ReadFaultCountAsync(fixture.Finance, "/api/dev/faults/eod", ops);
        await ArmFinanceFaultAsync(identity, ops);
        using var eodAccepted = await identity.SendFinanceAsync(
            HttpMethod.Post, "/api/ops/eod", ops, new { tenantId = "demobank" });
        Assert.Equal(HttpStatusCode.Accepted, eodAccepted.StatusCode);
        using var acceptedBody = await JsonDocument.ParseAsync(
            await eodAccepted.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
        var jobId = Property(acceptedBody.RootElement, "jobId").GetGuid();

        await DurabilityProbe.UntilAsync(async () =>
            await ReadFaultCountAsync(fixture.Finance, "/api/dev/faults/eod", ops) == financeFaultsBefore + 1,
            "Finance injected the armed EOD failure");
        await DurabilityProbe.UntilAsync(async () =>
            await EventCountAsync("finance-demobank", jobId) == 1,
            "EOD durable retry committed one run event");
        using (var read = await identity.SendFinanceAsync(HttpMethod.Get, $"/api/ops/eod/{jobId:D}", ops))
        {
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            using var run = await JsonDocument.ParseAsync(
                await read.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
            Assert.Equal(jobId, Property(run.RootElement, "jobId").GetGuid());
        }
        Assert.Single(EventsOfType(await ReadEventsAsync("finance-demobank", jobId), "end_of_day_run_started"));

        var product = await products.CreatePublishedAsync("demobank", ops, LeapDay,
            new ProductTerms("USD", 0.00365m, [], "Actual365", "AwayFromZero"));
        var accountId = await OpenAccountAsync(identity, teller, product.ProductId, product.ProductVersion, LeapDay);
        var accrualsFaultsBefore = await ReadFaultCountAsync(
            accruals, "/api/dev/faults/accruals/daily", ops);
        using (var arm = new HttpRequestMessage(HttpMethod.Post, "/api/dev/faults/accruals/daily")
        {
            Content = JsonContent.Create(new { businessDate = LeapDay })
        })
        {
            arm.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ops);
            using var response = await accruals.SendAsync(arm, Cancellation);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        }

        await RequestDailyAsync("demobank", ops, LeapDay);
        await DurabilityProbe.UntilAsync(async () =>
            await ReadFaultCountAsync(accruals, "/api/dev/faults/accruals/daily", ops) == accrualsFaultsBefore + 1,
            "Accruals injected the armed daily-run failure");

        var runKey = ProductRunKey("demobank", LeapDay, product.ProductId, product.ProductVersion, "USD");
        var batchEvents = await WaitForBatchPostedAsync(AccrualStreamId(runKey), "accruals-demobank");
        var calculation = Assert.Single(EventsOfType(batchEvents, "accrual_calculated"));
        Assert.Equal(accountId, Property(EventData(calculation), "accountId").GetGuid());
        Assert.Equal(0.01m, Property(EventData(calculation), "amount").GetDecimal());
        var sourceEventId = Property(EventData(calculation), "sourceEventId").GetGuid();

        await WaitForAccountTransactionAsync(teller, accountId, "InterestAccrued", LeapDay, 0.01m);
        await WaitForFinanceJournalAsync(sourceEventId);
        var accountEvents = await ReadEventsAsync("accounts-demobank", accountId);
        Assert.Single(EventsOfType(accountEvents, "account_accrual_posted"));
        Assert.Equal(1, await EventCountAsync("finance-demobank", sourceEventId));

        var beforeReplayBatch = await EventCountAsync("accruals-demobank", AccrualStreamId(runKey));
        var beforeReplayAccount = await EventCountAsync("accounts-demobank", accountId);
        var handledBeforeReplay = await ReadDailyEnvelopesAsync();
        await RequestDailyAsync("demobank", ops, LeapDay);
        await WaitForDailyReplayHandledAsync(handledBeforeReplay);
        Assert.Equal(beforeReplayBatch, await EventCountAsync("accruals-demobank", AccrualStreamId(runKey)));
        Assert.Equal(beforeReplayAccount, await EventCountAsync("accounts-demobank", accountId));
        Assert.Equal(1, await EventCountAsync("finance-demobank", sourceEventId));
        Assert.Equal(accrualsFaultsBefore + 1,
            await ReadFaultCountAsync(accruals, "/api/dev/faults/accruals/daily", ops));

        JsonDocument? currentBalance = null;
        await DurabilityProbe.UntilAsync(async () =>
        {
            using var response = await identity.SendFinanceAsync(
                HttpMethod.Get, "/api/finance/trial-balance", auditor);
            if (response.StatusCode != HttpStatusCode.OK) return false;
            var body = await response.Content.ReadAsStringAsync(Cancellation);
            using var parsed = JsonDocument.Parse(body);
            if (!Property(parsed.RootElement, "isCurrent").GetBoolean() ||
                Property(parsed.RootElement, "projectionPosition").GetInt64() <
                Property(parsed.RootElement, "projectionTargetPosition").GetInt64())
                return false;

            currentBalance?.Dispose();
            currentBalance = JsonDocument.Parse(body);
            return true;
        }, "Finance trial-balance projection caught up after retry");
        Assert.True(Property(currentBalance!.RootElement, "eventStorePosition").GetInt64() > 0);
        currentBalance.Dispose();
    }

    private async Task<Guid> OpenAccountAsync(
        IdentityProbe identity,
        string teller,
        Guid productId,
        int productVersion,
        DateOnly businessDate)
    {
        var partyId = Guid.NewGuid();
        await using var party = new PartyProbe(fixture);
        await party.EnsureEligibleAsync("demobank", teller, partyId);
        await party.WaitForAccountEligibilityAsync("demobank", partyId, eligible: true);

        var requestBody = ProductProbe.AddSelection(
            PartyProbe.AddPartyId(new { openingAmount = 1000m, currency = "USD" }, partyId),
            new ProductSelection(productId, productVersion, businessDate),
            businessDate);
        using var response = await identity.SendAsync(
            HttpMethod.Post, "/api/tenants/demobank/accounts", teller, requestBody);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var parsed = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
        var accountId = Property(parsed.RootElement, "id").GetGuid();
        await using var durability = new DurabilityProbe(fixture);
        await durability.WaitForJournalAsync("demobank", accountId);
        await DurabilityProbe.UntilAsync(
            () => AccrualSnapshotExistsAsync(accountId),
            $"Accrual service received opening snapshot for account {accountId:D}");
        return accountId;
    }

    private async Task RequestDailyAsync(string tenant, string opsToken, DateOnly businessDate)
    {
        using var accruals = fixture.Application.CreateHttpClient("accruals-service");
        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"/api/tenants/{tenant}/accruals/daily")
        {
            Content = JsonContent.Create(new
            {
                businessDate,
                timeZoneId = NewYork,
                runKey = $"{tenant}:{businessDate:yyyy-MM-dd}:Daily:calc-v1",
                calculationVersion = 1
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", opsToken);
        // Exercise the workflow's stable business key, not the HTTP admission receipt cache.
        request.Headers.Add("Idempotency-Key", $"{tenant}:{businessDate:yyyy-MM-dd}:Daily:calc-v1:{Guid.NewGuid():N}");
        using var response = await accruals.SendAsync(request, Cancellation);
        var responseBody = await response.Content.ReadAsStringAsync(Cancellation);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted,
            $"Daily accrual request returned {(int)response.StatusCode} ({response.StatusCode}): {responseBody}");
    }

    private async Task<JsonElement[]> ReadDailyEnvelopesAsync()
    {
        var envelopes = new List<JsonElement>();
        foreach (var resource in new[] { "accruals-master", "accruals-demobank" })
        {
            await using var connection = new NpgsqlConnection(await fixture.GetConnectionStringAsync(resource));
            await connection.OpenAsync(Cancellation);
            await using var command = new NpgsqlCommand("""
                select coalesce(jsonb_agg(jsonb_build_object(
                    'id', id, 'status', status, 'messageType', message_type)), '[]'::jsonb)::text
                from wolverine_incoming_envelopes
                where message_type like '%StartDailyAccrual%'
                   or message_type like '%RunDailyAccrualV1%'
                   or message_type like '%DispatchAccrualBatch%'
                """, connection);
            using var document = JsonDocument.Parse((string)(await command.ExecuteScalarAsync(Cancellation))!);
            envelopes.AddRange(document.RootElement.EnumerateArray().Select(item => item.Clone()));
        }
        return envelopes.ToArray();
    }

    private async Task WaitForDailyReplayHandledAsync(JsonElement[] beforeReplay)
    {
        var previousIds = beforeReplay.Select(item => Property(item, "id").GetGuid()).ToHashSet();
        await DurabilityProbe.UntilAsync(async () =>
        {
            var replay = (await ReadDailyEnvelopesAsync())
                .Where(item => !previousIds.Contains(Property(item, "id").GetGuid())).ToArray();
            var roots = replay.Where(item =>
                Property(item, "messageType").GetString()!.Contains("StartDailyAccrual", StringComparison.Ordinal))
                .ToArray();
            var runs = replay.Where(item =>
                Property(item, "messageType").GetString()!.Contains("RunDailyAccrualV1", StringComparison.Ordinal))
                .ToArray();
            var dispatches = replay.Where(item =>
                Property(item, "messageType").GetString()!.Contains("DispatchAccrualBatch", StringComparison.Ordinal))
                .ToArray();
            return roots.Length == 1 && runs.Length > 0 && dispatches.Length == runs.Length &&
                   replay.All(item => Property(item, "status").GetString() == "Handled");
        }, "The fresh daily replay root, product runs, and dispatches have durable Handled acknowledgements");
    }

    private static async Task<int> ReadFaultCountAsync(HttpClient client, string path, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request, Cancellation);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var state = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
        return Property(state.RootElement, "injectedCount").GetInt32();
    }

    private static async Task ArmFinanceFaultAsync(IdentityProbe identity, string opsToken)
    {
        using var response = await identity.SendFinanceAsync(HttpMethod.Post, "/api/dev/faults/eod", opsToken);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    }

    private async Task<JsonElement[]> WaitForBatchPostedAsync(Guid streamId, string resource)
    {
        JsonElement[]? events = null;
        try
        {
            await DurabilityProbe.UntilAsync(async () =>
            {
                events = await ReadEventsAsync(resource, streamId);
                return events.Any(item => EventType(item).Contains("accrual_batch_posted", StringComparison.Ordinal));
            }, $"Accrual batch {streamId:D} completed posting");
        }
        catch (TimeoutException)
        {
            var diagnostics = new List<string>();
            foreach (var database in new[] { "accruals-demobank", "accruals-master", "accounts-demobank" })
            {
                await using var connection = new NpgsqlConnection(await fixture.GetConnectionStringAsync(database));
                await connection.OpenAsync(Cancellation);
                await using var query = new NpgsqlCommand("""
                    select coalesce(jsonb_agg(d), '[]'::jsonb)::text from (
                        select message_type, exception_type, count(*) as count
                        from wolverine_dead_letters group by message_type, exception_type
                    ) d
                    """, connection);
                diagnostics.Add($"{database}: {await query.ExecuteScalarAsync(Cancellation)}");
            }
            var logger = fixture.Application.Services.GetRequiredService<ResourceLoggerService>();
            var model = fixture.Application.Services.GetRequiredService<DistributedApplicationModel>();
            var logLines = new List<string>();
            await foreach (var lines in logger.GetAllAsync(model.Resources.Single(item => item.Name == "accruals-service")))
                logLines.AddRange(lines.Select(line => line.Content).Where(line =>
                    line.Contains("Failed to process message CoreBanking.Contracts.V1.AccountAccrualPostedV1#", StringComparison.Ordinal)));
            diagnostics.Add($"Recent acknowledgement failures: {string.Join("; ", logLines.TakeLast(20))}");
            var types = (events ?? []).GroupBy(EventType).Select(group => $"{group.Key}={group.Count()}");
            throw new TimeoutException($"Batch {streamId} events: {string.Join(", ", types)}. Dead letters: {string.Join("; ", diagnostics)}");
        }
        return events!;
    }

    private async Task WaitForAccountTransactionAsync(
        string teller, Guid accountId, string type, DateOnly businessDate, decimal amount)
    {
        JsonElement[]? transactions = null;
        await DurabilityProbe.UntilAsync(async () =>
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get, $"/api/accounts/{accountId:D}/transactions");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", teller);
            using var response = await fixture.Accounts.SendAsync(request, Cancellation);
            if (response.StatusCode != HttpStatusCode.OK) return false;
            using var body = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
            transactions = Property(body.RootElement, "transactions").EnumerateArray()
                .Select(item => item.Clone()).ToArray();
            return transactions.Any(item =>
                Property(item, "transactionType").GetString() == type &&
                DateOnly.Parse(Property(item, "businessDate").GetString()!) == businessDate &&
                Property(item, "amount").GetDecimal() == amount);
        }, $"Account {accountId:D} projected {type} on {businessDate:yyyy-MM-dd}");

        using var authorized = new HttpRequestMessage(
            HttpMethod.Get, $"/api/accounts/{accountId:D}/transactions");
        authorized.Headers.Authorization = new AuthenticationHeaderValue("Bearer", teller);
        using var finalResponse = await fixture.Accounts.SendAsync(authorized, Cancellation);
        Assert.Equal(HttpStatusCode.OK, finalResponse.StatusCode);
        using var final = await JsonDocument.ParseAsync(
            await finalResponse.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
        Assert.Contains(Property(final.RootElement, "transactions").EnumerateArray(), item =>
            Property(item, "transactionType").GetString() == type &&
            DateOnly.Parse(Property(item, "businessDate").GetString()!) == businessDate &&
            Property(item, "amount").GetDecimal() == amount);
    }

    private async Task AssertNoAccountTransactionAsync(
        string teller, Guid accountId, string type, DateOnly businessDate)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"/api/accounts/{accountId:D}/transactions");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", teller);
        using var response = await fixture.Accounts.SendAsync(request, Cancellation);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
        Assert.DoesNotContain(Property(body.RootElement, "transactions").EnumerateArray(), item =>
            Property(item, "transactionType").GetString() == type &&
            DateOnly.Parse(Property(item, "businessDate").GetString()!) == businessDate);
    }

    private async Task WaitForFinanceJournalAsync(Guid sourceEventId)
    {
        await DurabilityProbe.UntilAsync(async () =>
            await EventCountAsync("finance-demobank", sourceEventId) > 0,
            $"Finance journal for accrual fact {sourceEventId:D}");
        var rows = await ReadEventsAsync("finance-demobank", sourceEventId);
        var journal = Assert.Single(rows,
            row => EventType(row).Contains("gl_journal_posted", StringComparison.Ordinal));
        Assert.Equal(0m, Property(EventData(journal), "lines").EnumerateArray()
            .Sum(line => Property(line, "amount").GetDecimal()));
    }

    private async Task<long> EventCountAsync(string resource, Guid streamId) =>
        (long)(await ScalarAsync(resource,
            "select count(*) from mt_events where stream_id = @id", streamId))!;

    private async Task<long> AccountAccrualDeadLetterCountAsync()
    {
        await using var connection = new NpgsqlConnection(
            await fixture.GetConnectionStringAsync("accruals-demobank"));
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(
            "select count(*) from wolverine_dead_letters where message_type = @messageType", connection);
        command.Parameters.AddWithValue("messageType", "CoreBanking.Contracts.V1.AccountAccrualPostedV1");
        return (long)(await command.ExecuteScalarAsync(Cancellation))!;
    }

    private async Task<JsonElement[]> ReadEventsAsync(string resource, Guid streamId)
    {
        var raw = await ScalarAsync(resource, """
            select coalesce(jsonb_agg(jsonb_build_object('type', type, 'data', data) order by seq_id), '[]'::jsonb)::text
            from mt_events where stream_id = @id
            """, streamId) as string;
        using var document = JsonDocument.Parse(raw ?? "[]");
        return document.RootElement.EnumerateArray().Select(item => item.Clone()).ToArray();
    }

    private async Task<object?> ScalarAsync(string resource, string sql, Guid id)
    {
        await using var connection = new NpgsqlConnection(await fixture.GetConnectionStringAsync(resource));
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteScalarAsync(Cancellation);
    }

    private async Task<bool> AccrualSnapshotExistsAsync(Guid accountId)
    {
        await using var connection = new NpgsqlConnection(
            await fixture.GetConnectionStringAsync("accruals-demobank"));
        await connection.OpenAsync(Cancellation);
        await using var tables = new NpgsqlCommand("""
            select table_name
            from information_schema.columns
            where table_schema = 'public'
              and table_name like 'mt_doc_%'
              and table_name ilike '%accrualaccount%'
              and column_name = 'id'
            """, connection);
        await using var reader = await tables.ExecuteReaderAsync(Cancellation);
        var names = new List<string>();
        while (await reader.ReadAsync(Cancellation))
            names.Add(reader.GetString(0));
        await reader.CloseAsync();

        foreach (var name in names)
        {
            var table = new NpgsqlCommandBuilder().QuoteIdentifier(name);
            await using var exists = new NpgsqlCommand(
                $"select count(*) from {table} where id = @id", connection);
            exists.Parameters.AddWithValue("id", accountId);
            if ((long)(await exists.ExecuteScalarAsync(Cancellation))! > 0)
                return true;
        }
        return false;
    }

    private static string ProductRunKey(string tenant, DateOnly date, Guid productId, int version, string currency) =>
        $"{tenant}:{date:yyyy-MM-dd}:Daily:calc-v1:product-{productId:D}:v{version}:currency-{currency}";

    private static Guid AccrualStreamId(string runKey)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(runKey))[..16];
        bytes[7] = (byte)((bytes[7] & 0x0f) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);
        return new Guid(bytes);
    }

    private static IEnumerable<JsonElement> EventsOfType(IEnumerable<JsonElement> events, string suffix) =>
        events.Where(item => EventType(item).Contains(suffix, StringComparison.Ordinal));

    private static string EventType(JsonElement item) => Property(item, "type").GetString() ?? string.Empty;

    private static JsonElement EventData(JsonElement item) => Property(item, "data");

    private sealed class AccountsAccrualStorageFailure(
        AspireFixture fixture, Guid accountId, int failures) : IAsyncDisposable
    {
        private readonly string _name = $"e5_fault_{Guid.NewGuid():N}";

        public async Task InstallAsync()
        {
            await ExecuteAsync($"""
                create sequence {_name};
                create function {_name}() returns trigger language plpgsql as $body$
                begin
                    if nextval('{_name}') <= {failures} then
                        raise exception 'E5 transient account accrual failure' using errcode = '40001';
                    end if;
                    return new;
                end;
                $body$;
                create trigger {_name} before insert on mt_events
                    for each row when (new.stream_id = '{accountId:D}'::uuid)
                    execute function {_name}();
                """);
        }

        public async Task<long> AttemptsAsync() =>
            (long)(await ExecuteAsync($"select last_value from {_name}"))!;

        private async Task<object?> ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(
                await fixture.GetConnectionStringAsync("accounts-demobank"));
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = new NpgsqlConnection(
                await fixture.GetConnectionStringAsync("accounts-demobank"));
            await connection.OpenAsync(CancellationToken.None);
            await using var command = new NpgsqlCommand($"""
                drop trigger if exists {_name} on mt_events;
                drop function if exists {_name}();
                drop sequence if exists {_name};
                """, connection);
            await command.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    private static JsonElement Property(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return property.Value;
        throw new InvalidOperationException($"Event or response is missing '{name}'.");
    }
}
