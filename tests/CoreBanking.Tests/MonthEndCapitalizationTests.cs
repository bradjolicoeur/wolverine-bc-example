using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CoreBanking.Accruals.Contracts;
using CoreBanking.Accruals.Contracts.V1;
using CoreBanking.Finance.Contracts.V1;
using Aspire.Hosting.Testing;
using Npgsql;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class MonthEndCapitalizationTests(AspireFixture fixture)
{
    private const string Tenant = "demobank";
    private const string NewYork = "America/New_York";
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MonthEndTriggerCapitalizesAccountsPublishesSharedCurrencyReceiptsAndClosesFinancePeriod()
    {
        var identity = new IdentityProbe(fixture);
        var ops = await identity.TokenAsync(Tenant, "ops");
        var teller = await identity.TokenAsync(Tenant, "teller");
        var auditor = await identity.TokenAsync(Tenant, "auditor");
        using var accruals = fixture.Application.CreateHttpClient("accruals-service");
        await using var products = new ProductProbe(fixture);

        var businessDate = IsolatedMonthEnd(await ReadOpeningAccountsAsync());
        var currencies = new[] { "USD", "CAD", "EUR" };
        var accountIds = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var productIds = new Dictionary<string, Guid>(StringComparer.Ordinal);

        foreach (var currency in currencies)
        {
            var product = await products.CreatePublishedAsync(Tenant, ops, businessDate,
                new ProductTerms(currency, 0.365m, [], "Actual365", "ToEven"));
            productIds.Add(currency, product.ProductId);
            accountIds.Add(currency, await OpenAccountAsync(identity, teller, product, currency, businessDate));
        }

        var periodOpenings = (await ReadOpeningAccountsAsync())
            .Where(opening => opening.BusinessDate <= businessDate)
            .ToArray();
        await WaitForAccrualSnapshotsAsync(periodOpenings.Select(opening => opening.AccountId));
        var expectedDailyProducts = periodOpenings
            .Select(opening => (opening.ProductId, opening.ProductVersion, opening.Currency))
            .Distinct()
            .ToArray();
        await RequestDailyAsync(accruals, ops, businessDate);

        JsonElement[] dailyReceipts = [];
        await DurabilityProbe.UntilAsync(async () =>
        {
            dailyReceipts = await ReadDocumentsAsync("finance-demobank", "mt_doc_dailyaccrualcompletionreceipt");
            return expectedDailyProducts.All(product => dailyReceipts.Any(receipt =>
                Get(receipt, "businessDate").GetString() == businessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) &&
                Get(receipt, "currency").GetString() == product.Currency &&
                Get(receipt, "productId").GetGuid() == product.ProductId &&
                Get(receipt, "productVersion").GetInt32() == product.ProductVersion));
        }, "Finance persisted daily accrual receipts for every product opened by period end");

        var financeJournalCounts = new Dictionary<Guid, long>();
        foreach (var currency in currencies)
        {
            var dailyReceipt = Assert.Single(dailyReceipts, receipt =>
                Get(receipt, "businessDate").GetString() == businessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) &&
                Get(receipt, "currency").GetString() == currency &&
                Get(receipt, "productId").GetGuid() == productIds[currency]);
            Assert.Equal(1, Get(dailyReceipt, "accountsProcessed").GetInt32());
            Assert.True(Get(dailyReceipt, "totalInterest").GetDecimal() > 0m);
            await WaitForAccountTransactionAsync(identity, teller, accountIds[currency],
                "InterestAccrued", businessDate);

            var accrued = Assert.Single(await ReadEventsAsync("accounts-demobank", accountIds[currency]),
                item => EventType(item, "AccountAccrualPosted") &&
                        Get(EventData(item), "accrualType").GetString() == "InterestAccrued" &&
                        DateOnly.Parse(Get(EventData(item), "businessDate").GetString()!) == businessDate);
            var sourceEventId = Get(EventData(accrued), "sourceEventId").GetGuid();
            await DurabilityProbe.UntilAsync(async () =>
                await EventCountAsync("finance-demobank", sourceEventId) == 1,
                $"Finance posted one daily interest journal for {currency}");
            var journal = Assert.Single(await ReadEventsAsync("finance-demobank", sourceEventId),
                item => EventType(item, "GLJournalPosted"));
            var journalData = EventData(journal);
            Assert.Equal(accountIds[currency], Get(journalData, "accountId").GetGuid());
            Assert.Equal(sourceEventId, Get(journalData, "sourceEventId").GetGuid());
            Assert.Equal(currency, Get(journalData, "currency").GetString());
            Assert.Equal("InterestAccruedV1", Get(journalData, "sourceFactType").GetString());
            Assert.Equal(businessDate, DateOnly.Parse(Get(journalData, "businessDate").GetString()!));
            var lines = Get(journalData, "lines").EnumerateArray().ToArray();
            Assert.Equal(2, lines.Length);
            Assert.Equal(0m, lines.Sum(line => Get(line, "amount").GetDecimal()));
            var interest = Get(EventData(accrued), "amount").GetDecimal();
            Assert.Equal(interest, Get(Assert.Single(lines,
                line => Get(line, "account").GetString() == "interest-expense"), "amount").GetDecimal());
            Assert.Equal(-interest, Get(Assert.Single(lines,
                line => Get(line, "account").GetString() == "deposit-liability"), "amount").GetDecimal());
            financeJournalCounts.Add(sourceEventId, 1);
        }

        using (var unauthenticated = new HttpRequestMessage(HttpMethod.Post,
                   $"/api/dev/tenants/{Tenant}/accruals/month-end")
               {
                   Content = JsonContent.Create(new { businessDate })
               })
        using (var rejected = await accruals.SendAsync(unauthenticated, Cancellation))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        }

        var futureMonthEnd = FutureMonthEnd();
        using (var invalidDate = await SendTriggerAsync(accruals, Tenant, ops, futureMonthEnd))
            Assert.Equal(HttpStatusCode.BadRequest, invalidDate.StatusCode);

        var rootRunKey = PeriodCapitalizationIdentity.RootRunKey(
            Tenant, businessDate, PeriodCapitalizationIdentity.CalculationVersion);
        var periodId = PeriodCapitalizationIdentity.PeriodId(rootRunKey);
        var correlationId = AccrualIdentity.StableGuid(rootRunKey);
        using (var accepted = await SendTriggerAsync(accruals, Tenant, ops, businessDate))
        {
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            using var response = await JsonDocument.ParseAsync(
                await accepted.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
            Assert.Equal(periodId, Get(response.RootElement, "periodId").GetGuid());
            Assert.Equal(rootRunKey, Get(response.RootElement, "runKey").GetString());
            Assert.Equal(businessDate, DateOnly.Parse(Get(response.RootElement, "businessDate").GetString()!));
            Assert.Equal("queued", Get(response.RootElement, "status").GetString());
        }

        JsonElement[] batchEvents = [];
        await DurabilityProbe.UntilAsync(async () =>
        {
            batchEvents = await ReadEventsAsync("accruals-demobank", periodId);
            var requests = CountEvents(batchEvents, "CapitalizationRequested");
            return requests > 0 && CountEvents(batchEvents, "CapitalizationApplied") == requests &&
                   CountEvents(batchEvents, "PeriodCapitalizationCompletionPublished") == 1;
        }, "Accruals received every account capitalization acknowledgement and published completion");

        var requested = batchEvents.Where(item => EventType(item, "CapitalizationRequested")).ToArray();
        foreach (var accountId in accountIds.Values)
            Assert.Contains(requested, item => Get(EventData(item), "accountId").GetGuid() == accountId);
        foreach (var currency in currencies)
        {
            var request = Assert.Single(requested, item =>
                Get(EventData(item), "currency").GetString() == currency &&
                Get(EventData(item), "accountId").GetGuid() == accountIds[currency]);
            Assert.Equal(accountIds[currency], Get(EventData(request), "accountId").GetGuid());
            Assert.Equal(businessDate, DateOnly.Parse(Get(EventData(request), "businessDate").GetString()!));
            Assert.True(Get(EventData(request), "amount").GetDecimal() > 0m);
            await WaitForAccountTransactionAsync(identity, teller, accountIds[currency],
                "InterestCapitalized", businessDate);
        }

        var capitalizationReceipts = await WaitForCapitalizationReceiptsAsync("finance-demobank", periodId);
        Assert.Equal(currencies.Length, capitalizationReceipts.Length);
        foreach (var currency in currencies)
        {
            var receipt = Assert.Single(capitalizationReceipts, item =>
                Get(item, "currency").GetString() == currency);
            Assert.Equal(periodId, Get(receipt, "periodId").GetGuid());
            Assert.Equal(correlationId, Get(receipt, "correlationId").GetGuid());
            Assert.Equal(businessDate, DateOnly.Parse(Get(receipt, "businessDate").GetString()!));
            Assert.Equal(PeriodCapitalizationIdentity.CurrencyRunKey(rootRunKey, currency),
                Get(receipt, "runKey").GetString());
            Assert.Equal(PeriodCapitalizationIdentity.CalculationVersion,
                Get(receipt, "calculationVersion").GetInt32());
            var currencyRequests = requested.Where(item =>
                Get(EventData(item), "currency").GetString() == currency).ToArray();
            Assert.Equal(currencyRequests.Length, Get(receipt, "accountsCapitalized").GetInt32());
            Assert.Equal(currencyRequests.Sum(item => Get(EventData(item), "amount").GetDecimal()),
                Get(receipt, "totalCapitalized").GetDecimal());

            var accountEvent = Assert.Single(await ReadEventsAsync("accounts-demobank", accountIds[currency]),
                item => EventType(item, "AccountAccrualPosted") &&
                        Get(EventData(item), "accrualType").GetString() == "InterestCapitalized");
            var targetRequest = Assert.Single(requested, item =>
                Get(EventData(item), "accountId").GetGuid() == accountIds[currency]);
            Assert.Equal(Get(EventData(targetRequest), "amount").GetDecimal(),
                Get(EventData(accountEvent), "amount").GetDecimal());

            var recordedAt = DateTimeOffset.Parse(Get(accountEvent, "timestamp").GetString()!,
                CultureInfo.InvariantCulture);
            using var replay = await identity.SendAsync(
                HttpMethod.Get,
                $"/api/accounts/{accountIds[currency]}/balance?asOfTimestamp={Uri.EscapeDataString(recordedAt.ToString("O"))}",
                teller);
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            using var replayBody = await JsonDocument.ParseAsync(
                await replay.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
            Assert.Equal(10_000m + Get(EventData(accountEvent), "amount").GetDecimal(),
                Get(replayBody.RootElement, "currentBalance").GetDecimal());
        }

        var batchEventCount = await EventCountAsync("accruals-demobank", periodId);
        var accountEventCounts = new Dictionary<Guid, long>();
        foreach (var request in requested)
        {
            var accountId = Get(EventData(request), "accountId").GetGuid();
            var sourceEventId = Get(EventData(request), "sourceEventId").GetGuid();
            accountEventCounts[accountId] = await EventCountAsync("accounts-demobank", accountId);
            Assert.Single(await ReadEventsAsync("accounts-demobank", accountId), item =>
                EventType(item, "AccountAccrualPosted") &&
                Get(EventData(item), "sourceEventId").GetGuid() == sourceEventId &&
                Get(EventData(item), "accrualType").GetString() == "InterestCapitalized");
        }

        var handledBeforeReplay = await ReadCapitalizationEnvelopesAsync();
        var replayAdmissionKey = $"{rootRunKey}:workflow-replay:{Guid.NewGuid():N}";
        using (var replay = await SendTriggerAsync(accruals, Tenant, ops, businessDate, replayAdmissionKey))
        {
            Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
            using var response = await replay.Content.ReadFromJsonAsync<JsonDocument>(Cancellation);
            Assert.Equal(periodId, Get(response!.RootElement, "periodId").GetGuid());
            Assert.Equal(rootRunKey, Get(response.RootElement, "runKey").GetString());
        }
        await WaitForReplayHandledAsync(handledBeforeReplay);

        Assert.Equal(batchEventCount, await EventCountAsync("accruals-demobank", periodId));
        Assert.Equal(currencies.Length,
            (await ReadCapitalizationReceiptsAsync("finance-demobank", periodId)).Length);
        foreach (var (accountId, count) in accountEventCounts)
            Assert.Equal(count, await EventCountAsync("accounts-demobank", accountId));
        foreach (var (sourceEventId, count) in financeJournalCounts)
            Assert.Equal(count, await EventCountAsync("finance-demobank", sourceEventId));
        foreach (var accountId in accountIds.Values)
            await WaitForAccountTransactionAsync(identity, teller, accountId,
                "InterestCapitalized", businessDate);

        using var freshTrialBalance = await WaitForFreshTrialBalanceAsync(identity, auditor);
        Assert.True(Get(freshTrialBalance.RootElement, "isCurrent").GetBoolean());
        Assert.True(Get(freshTrialBalance.RootElement, "projectionPosition").GetInt64() >=
                    Get(freshTrialBalance.RootElement, "projectionTargetPosition").GetInt64());

        using var close = await identity.SendFinanceAsync(HttpMethod.Post, "/api/finance/periods/close", ops,
            new CloseAccountingPeriodV1(Tenant, Guid.NewGuid(), periodId, businessDate, businessDate));
        Assert.Equal(HttpStatusCode.Accepted, close.StatusCode);

        JsonDocument? closed = null;
        try
        {
            await DurabilityProbe.UntilAsync(async () =>
            {
                using var response = await identity.SendFinanceAsync(
                    HttpMethod.Get, $"/api/finance/periods/{periodId:D}", auditor);
                if (response.StatusCode != HttpStatusCode.OK) return false;
                closed?.Dispose();
                closed = await response.Content.ReadFromJsonAsync<JsonDocument>(Cancellation);
                return closed is not null;
            }, "Finance closed the period after consuming daily and capitalization completion receipts");
        }
        catch (TimeoutException exception)
        {
            var closeRejections = await identity.ScalarAsync("finance-demobank", """
                select coalesce(jsonb_agg(exception_message), '[]'::jsonb)::text
                from wolverine_dead_letters
                where exception_type = 'System.InvalidOperationException'
                  and exception_message like 'Accounting period cannot close%'
                """);
            throw new TimeoutException(
                $"{exception.Message} Finance close rejection reasons: {closeRejections}", exception);
        }
        using (closed)
        {
            Assert.Equal(Tenant, Get(closed!.RootElement, "tenantId").GetString());
            Assert.Equal(businessDate, DateOnly.Parse(Get(closed.RootElement, "periodStart").GetString()!));
            Assert.Equal(businessDate, DateOnly.Parse(Get(closed.RootElement, "periodEnd").GetString()!));
            Assert.True(Get(closed.RootElement, "eventWatermark").GetInt64() > 0);
            Assert.True(Get(closed.RootElement, "trialBalanceWatermark").GetInt64() > 0);
        }

        using var balanceResponse = await identity.SendFinanceAsync(
            HttpMethod.Get, "/api/finance/trial-balance", auditor);
        Assert.Equal(HttpStatusCode.OK, balanceResponse.StatusCode);
        using var balance = await JsonDocument.ParseAsync(
            await balanceResponse.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
        Assert.Equal(Tenant, Get(balance.RootElement, "tenantId").GetString());
        Assert.True(Get(balance.RootElement, "isCurrent").GetBoolean());
        Assert.True(Get(balance.RootElement, "projectionPosition").GetInt64() >=
                    Get(balance.RootElement, "projectionTargetPosition").GetInt64());
        Assert.All(Get(balance.RootElement, "lines").EnumerateArray()
                .GroupBy(line => Get(line, "currency").GetString()),
            group => Assert.Equal(0m, group.Sum(line => Get(line, "balance").GetDecimal())));

        await AssertEmptyCurrencyCompletionsAsync(identity);
    }

    private async Task<OpeningAccount[]> ReadOpeningAccountsAsync()
    {
        await using var connection = new NpgsqlConnection(await fixture.GetConnectionStringAsync("finance-demobank"));
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand("""
            select distinct stream_id, data::text
            from mt_events
            where coalesce(data->>'sourceFactType', data->>'SourceFactType') = 'AccountOpened'
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(Cancellation);
        var openings = new List<OpeningAccount>();
        while (await reader.ReadAsync(Cancellation))
        {
            using var data = JsonDocument.Parse(reader.GetString(1));
            var value = data.RootElement;
            if (!TryGet(value, "productId", out var productId) || productId.ValueKind == JsonValueKind.Null ||
                !TryGet(value, "productVersion", out var productVersion) ||
                productVersion.ValueKind == JsonValueKind.Null)
                continue;

            var product = productId.GetGuid();
            var version = productVersion.GetInt32();
            if (product == Guid.Empty || version <= 0) continue;
            openings.Add(new OpeningAccount(
                reader.GetGuid(0), product, version, Get(value, "currency").GetString()!,
                DateOnly.Parse(Get(value, "businessDate").GetString()!)));
        }

        return openings.ToArray();
    }

    private async Task<JsonDocument> WaitForFreshTrialBalanceAsync(IdentityProbe identity, string auditor)
    {
        JsonDocument? result = null;
        await DurabilityProbe.UntilAsync(async () =>
        {
            using var response = await identity.SendFinanceAsync(
                HttpMethod.Get, "/api/finance/trial-balance", auditor);
            if (response.StatusCode != HttpStatusCode.OK) return false;
            result?.Dispose();
            result = await response.Content.ReadFromJsonAsync<JsonDocument>(Cancellation);
            return result is not null && Get(result.RootElement, "isCurrent").GetBoolean() &&
                   Get(result.RootElement, "projectionPosition").GetInt64() >=
                   Get(result.RootElement, "projectionTargetPosition").GetInt64();
        }, "Finance trial balance reaches the event-store position before period close");
        return result!;
    }

    private async Task AssertEmptyCurrencyCompletionsAsync(IdentityProbe identity)
    {
        var operations = await identity.TokenAsync("harborcu", "ops");
        using var accruals = fixture.Application.CreateHttpClient("accruals-service");
        var today = BankBusinessToday();
        var year = today.Year - 10;
        var month = today.Month;
        var emptyDate = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
        var rootRunKey = PeriodCapitalizationIdentity.RootRunKey(
            "harborcu", emptyDate, PeriodCapitalizationIdentity.CalculationVersion);
        var periodId = PeriodCapitalizationIdentity.PeriodId(rootRunKey);
        using var accepted = await SendTriggerAsync(accruals, "harborcu", operations, emptyDate);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);

        var receipts = await WaitForCapitalizationReceiptsAsync("finance-harborcu", periodId);
        Assert.Equal(3, receipts.Length);
        foreach (var currency in new[] { "USD", "CAD", "EUR" })
        {
            var receipt = Assert.Single(receipts, item => Get(item, "currency").GetString() == currency);
            Assert.Equal(periodId, Get(receipt, "periodId").GetGuid());
            Assert.Equal(emptyDate, DateOnly.Parse(Get(receipt, "businessDate").GetString()!));
            Assert.Equal(0, Get(receipt, "accountsCapitalized").GetInt32());
            Assert.Equal(0m, Get(receipt, "totalCapitalized").GetDecimal());
            Assert.Equal(PeriodCapitalizationIdentity.CurrencyRunKey(rootRunKey, currency),
                Get(receipt, "runKey").GetString());
        }
    }

    private async Task<Guid> OpenAccountAsync(
        IdentityProbe identity, string teller, ProductSelection product, string currency, DateOnly businessDate)
    {
        var partyId = Guid.NewGuid();
        await using var party = new PartyProbe(fixture);
        await party.EnsureEligibleAsync(Tenant, teller, partyId);
        await party.WaitForAccountEligibilityAsync(Tenant, partyId, eligible: true);

        var requestBody = ProductProbe.AddSelection(
            PartyProbe.AddPartyId(new { openingAmount = 10_000m, currency }, partyId),
            product,
            businessDate);
        using var response = await identity.SendAsync(
            HttpMethod.Post, $"/api/tenants/{Tenant}/accounts", teller, requestBody);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var parsed = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
        var accountId = Get(parsed.RootElement, "id").GetGuid();
        await using var durability = new DurabilityProbe(fixture);
        await durability.WaitForJournalAsync(Tenant, accountId);
        return accountId;
    }

    private async Task WaitForAccrualSnapshotsAsync(IEnumerable<Guid> accountIds)
    {
        var ids = accountIds.ToArray();
        await DurabilityProbe.UntilAsync(async () =>
        {
            await using var connection = new NpgsqlConnection(await fixture.GetConnectionStringAsync("accruals-demobank"));
            await connection.OpenAsync(Cancellation);
            await using var tables = new NpgsqlCommand("""
                select table_name
                from information_schema.columns
                where table_schema = 'public' and table_name like 'mt_doc_%'
                  and table_name ilike '%accrualaccount%' and column_name = 'id'
                """, connection);
            await using var reader = await tables.ExecuteReaderAsync(Cancellation);
            var tableNames = new List<string>();
            while (await reader.ReadAsync(Cancellation))
                tableNames.Add(reader.GetString(0));
            await reader.CloseAsync();

            var found = new HashSet<Guid>();
            foreach (var tableName in tableNames)
            {
                var table = new NpgsqlCommandBuilder().QuoteIdentifier(tableName);
                foreach (var accountId in ids)
                {
                    await using var count = new NpgsqlCommand($"select count(*) from {table} where id = @id", connection);
                    count.Parameters.AddWithValue("id", accountId);
                    if ((long)(await count.ExecuteScalarAsync(Cancellation))! > 0)
                        found.Add(accountId);
                }
            }
            return ids.All(found.Contains);
        }, "Accruals received every synthetic account opening snapshot");
    }

    private static async Task RequestDailyAsync(HttpClient accruals, string token, DateOnly businessDate)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/tenants/{Tenant}/accruals/daily")
        {
            Content = JsonContent.Create(new
            {
                businessDate,
                timeZoneId = NewYork,
                runKey = $"{Tenant}:{businessDate:yyyy-MM-dd}:Daily:calc-v1",
                calculationVersion = 1
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("Idempotency-Key", $"{Tenant}:{businessDate:yyyy-MM-dd}:Daily:calc-v1");
        using var response = await accruals.SendAsync(request, Cancellation);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    }

    private static async Task<HttpResponseMessage> SendTriggerAsync(
        HttpClient accruals, string tenant, string token, DateOnly businessDate, string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"/api/dev/tenants/{tenant}/accruals/month-end")
        {
            Content = JsonContent.Create(new { businessDate })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("Idempotency-Key",
            idempotencyKey ?? $"{tenant}:{businessDate:yyyy-MM-dd}:MonthEnd:calc-v1");
        return await accruals.SendAsync(request, Cancellation);
    }

    private async Task<JsonElement[]> WaitForCapitalizationReceiptsAsync(string resource, Guid periodId)
    {
        JsonElement[] receipts = [];
        await DurabilityProbe.UntilAsync(async () =>
        {
            receipts = await ReadCapitalizationReceiptsAsync(resource, periodId);
            return receipts.Length == 3;
        }, $"Finance persisted all three production capitalization receipts for {periodId:D}");
        return receipts;
    }

    private async Task<JsonElement[]> ReadCapitalizationReceiptsAsync(string resource, Guid periodId)
    {
        var all = await ReadDocumentsAsync(resource, "mt_doc_periodcapitalizationcompletionreceipt");
        return all.Where(item => Get(item, "periodId").GetGuid() == periodId).ToArray();
    }

    private async Task<JsonElement[]> ReadDocumentsAsync(string resource, string table)
    {
        await using var connection = new NpgsqlConnection(await fixture.GetConnectionStringAsync(resource));
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(
            $"select coalesce(jsonb_agg(data), '[]'::jsonb)::text from {new NpgsqlCommandBuilder().QuoteIdentifier(table)}",
            connection);
        var json = (string)(await command.ExecuteScalarAsync(Cancellation))!;
        using var document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateArray().Select(item => item.Clone()).ToArray();
    }

    private async Task<JsonElement[]> ReadEventsAsync(string resource, Guid streamId)
    {
        var json = (string)(await ScalarAsync(resource, """
            select coalesce(jsonb_agg(jsonb_build_object(
                'type', type, 'data', data, 'timestamp', timestamp) order by seq_id), '[]'::jsonb)::text
            from mt_events where stream_id = @id
            """, streamId))!;
        using var document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateArray().Select(item => item.Clone()).ToArray();
    }

    private async Task<long> EventCountAsync(string resource, Guid streamId) =>
        (long)(await ScalarAsync(resource, "select count(*) from mt_events where stream_id = @id", streamId))!;

    private async Task<JsonElement[]> ReadCapitalizationEnvelopesAsync()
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
                where message_type like '%RunPeriodCapitalization%'
                   or message_type like '%DispatchCapitalizationBatch%'
                """, connection);
            using var document = JsonDocument.Parse((string)(await command.ExecuteScalarAsync(Cancellation))!);
            envelopes.AddRange(document.RootElement.EnumerateArray().Select(item => item.Clone()));
        }

        return envelopes.ToArray();
    }

    private async Task WaitForReplayHandledAsync(JsonElement[] beforeReplay)
    {
        var previousIds = beforeReplay.Select(item => Get(item, "id").GetGuid()).ToHashSet();
        await DurabilityProbe.UntilAsync(async () =>
        {
            var replayEnvelopes = (await ReadCapitalizationEnvelopesAsync())
                .Where(item => !previousIds.Contains(Get(item, "id").GetGuid())).ToArray();
            var roots = replayEnvelopes.Where(item =>
                Get(item, "messageType").GetString()!.Contains("RunPeriodCapitalization", StringComparison.Ordinal))
                .ToArray();
            if (roots.Length != 1 || Get(roots[0], "status").GetString() != "Handled") return false;

            var dispatches = replayEnvelopes.Where(item =>
                Get(item, "messageType").GetString()!.Contains("DispatchCapitalizationBatch", StringComparison.Ordinal))
                .ToArray();
            return dispatches.Length == 1 && Get(dispatches[0], "status").GetString() == "Handled";
        }, "The fresh capitalization replay root and its dispatch have durable Handled acknowledgements");
    }

    private async Task WaitForAccountTransactionAsync(
        IdentityProbe identity, string teller, Guid accountId, string transactionType, DateOnly businessDate)
    {
        JsonElement[] transactions = [];
        await DurabilityProbe.UntilAsync(async () =>
        {
            using var response = await identity.SendAsync(
                HttpMethod.Get, $"/api/accounts/{accountId:D}/transactions", teller);
            if (response.StatusCode != HttpStatusCode.OK) return false;
            using var document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
            transactions = Get(document.RootElement, "transactions").EnumerateArray()
                .Select(item => item.Clone()).ToArray();
            return transactions.Any(item =>
                Get(item, "transactionType").GetString() == transactionType &&
                DateOnly.Parse(Get(item, "businessDate").GetString()!) == businessDate);
        }, $"Account {accountId:D} projected {transactionType} on {businessDate:yyyy-MM-dd}");

        var transaction = Assert.Single(transactions, item =>
            Get(item, "transactionType").GetString() == transactionType &&
            DateOnly.Parse(Get(item, "businessDate").GetString()!) == businessDate);
        Assert.True(Get(transaction, "amount").GetDecimal() > 0m);
    }

    private async Task<object?> ScalarAsync(string resource, string sql, Guid id)
    {
        await using var connection = new NpgsqlConnection(await fixture.GetConnectionStringAsync(resource));
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteScalarAsync(Cancellation);
    }

    private static int CountEvents(IEnumerable<JsonElement> events, string type) =>
        events.Count(item => EventType(item, type));

    private static bool EventType(JsonElement item, string type) =>
        Get(item, "type").GetString()?.Replace("_", "", StringComparison.Ordinal)
            .Contains(type, StringComparison.OrdinalIgnoreCase) == true;

    private static JsonElement EventData(JsonElement item) => Get(item, "data");

    private static JsonElement Get(JsonElement element, string name) =>
        element.EnumerateObject().First(property =>
            property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;

    private static bool TryGet(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            value = property.Value;
            return true;
        }

        value = default;
        return false;
    }

    private static DateOnly LastCompletedMonthEnd()
    {
        var today = BankBusinessToday();
        var firstOfThisMonth = new DateOnly(today.Year, today.Month, 1);
        return firstOfThisMonth.AddDays(-1);
    }

    private static DateOnly IsolatedMonthEnd(OpeningAccount[] existingOpenings)
    {
        var latestMonthEnd = LastCompletedMonthEnd();
        if (existingOpenings.Length == 0) return latestMonthEnd;

        var earliestOpeningDate = existingOpenings.Min(opening => opening.BusinessDate);
        if (latestMonthEnd < earliestOpeningDate) return latestMonthEnd;
        return new DateOnly(earliestOpeningDate.Year, earliestOpeningDate.Month, 1).AddDays(-1);
    }

    private sealed record OpeningAccount(
        Guid AccountId, Guid ProductId, int ProductVersion, string Currency, DateOnly BusinessDate);

    private static DateOnly BankBusinessToday() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,
            TimeZoneInfo.FindSystemTimeZoneById(NewYork)).DateTime);

    private static DateOnly FutureMonthEnd()
    {
        var today = BankBusinessToday();
        var endOfThisMonth = new DateOnly(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month));
        if (endOfThisMonth > today) return endOfThisMonth;
        var nextMonth = new DateOnly(today.Year, today.Month, 1).AddMonths(1);
        return new DateOnly(nextMonth.Year, nextMonth.Month, DateTime.DaysInMonth(nextMonth.Year, nextMonth.Month));
    }
}
