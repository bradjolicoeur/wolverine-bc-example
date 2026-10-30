using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using CoreBanking.Accruals.Contracts;
using CoreBanking.Accruals.Contracts.V1;
using CoreBanking.Finance.Contracts.V1;
using Npgsql;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class FinancePeriodStatementTests(AspireFixture fixture)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PeriodCloseWaitsForDailyAndCapitalizationReceiptsAndFreshTrialBalance()
    {
        var identity = new IdentityProbe(fixture);
        var ops = await identity.TokenAsync("demobank", "ops");
        var auditor = await identity.TokenAsync("demobank", "auditor");
        var account = await identity.OpenAsync("demobank", await identity.TokenAsync("demobank", "teller"),
            new { openingAmount = 40m, currency = "USD" });
        var (start, end, periodId) = await UnusedMonthEndPeriodAsync(identity, auditor);
        var products = await OpeningProductsAsync(identity, end);

        await AssertCloseRejectedAsync(identity, ops, periodId, start, end, products.Count == 0
            ? "empty-batch completion for every supported currency"
            : "daily accrual completion for every opened product and currency");
        await AssertPeriodNotFoundAsync(identity, auditor, periodId);

        await PublishDailyReceiptsAsync(products, end);

        var invalidReceiptId = await PublishInvalidCapitalizationReceiptAsync(periodId, end);
        await WaitForRejectedCapitalizationReceiptAsync(identity, invalidReceiptId);
        await AssertCloseRejectedAsync(identity, ops, periodId, start, end,
            "month-end capitalization completion for every expected currency");
        await AssertPeriodNotFoundAsync(identity, auditor, periodId);

        using var freshTrialBalance = await WaitForFreshTrialBalanceAsync(identity, auditor);
        AssertFreshTrialBalance(freshTrialBalance.RootElement);

        await PublishCapitalizationReceiptsAsync(periodId, end, ExpectedCapitalizationCurrencies(products));
        await QueueCloseAsync(identity, ops, periodId, start, end);
        using var closed = await WaitForPeriodAsync(identity, auditor, periodId);

        Assert.Equal("demobank", Get(closed.RootElement, "tenantId").GetString());
        Assert.Equal(start, DateOnly.Parse(Get(closed.RootElement, "periodStart").GetString()!));
        Assert.Equal(end, DateOnly.Parse(Get(closed.RootElement, "periodEnd").GetString()!));
        var eventWatermark = Get(closed.RootElement, "eventWatermark").GetInt64();
        var trialBalanceWatermark = Get(closed.RootElement, "trialBalanceWatermark").GetInt64();
        Assert.True(eventWatermark > 0);
        Assert.True(trialBalanceWatermark >= eventWatermark);

        var harborAuditor = await identity.TokenAsync("harborcu", "auditor");
        using var hiddenPeriod = await identity.SendFinanceAsync(
            HttpMethod.Get, $"/api/finance/periods/{periodId:D}", harborAuditor);
        Assert.Equal(HttpStatusCode.NotFound, hiddenPeriod.StatusCode);
    }

    [Fact]
    public async Task StatementIssueReplayAndCorrectionAppendImmutableFreshRevisionsPerTenant()
    {
        var identity = new IdentityProbe(fixture);
        var ops = await identity.TokenAsync("demobank", "ops");
        var teller = await identity.TokenAsync("demobank", "teller");
        var auditor = await identity.TokenAsync("demobank", "auditor");
        var harborAuditor = await identity.TokenAsync("harborcu", "auditor");
        var account = await identity.OpenAsync("demobank", teller,
            new { openingAmount = 65m, currency = "USD" });
        var (productId, productVersion, _) = await OpeningProductAsync(identity, account);
        var (start, end, periodId) = await UnusedMonthEndPeriodAsync(identity, auditor);

        var products = await OpeningProductsAsync(identity, end);
        await PublishDailyReceiptsAsync(products, end);
        await PublishCapitalizationReceiptsAsync(periodId, end, ExpectedCapitalizationCurrencies(products));
        using var freshTrialBalance = await WaitForFreshTrialBalanceAsync(identity, auditor);
        AssertFreshTrialBalance(freshTrialBalance.RootElement);
        await QueueCloseAsync(identity, ops, periodId, start, end);
        using var closed = await WaitForPeriodAsync(identity, auditor, periodId);
        Assert.True(Get(closed.RootElement, "trialBalanceWatermark").GetInt64() >=
                    Get(closed.RootElement, "eventWatermark").GetInt64());

        var statementId = Guid.NewGuid();
        var issue = new IssueStatementV1(
            "demobank", Guid.NewGuid(), statementId, account, productId, productVersion, start, end);
        using var accepted = await identity.SendFinanceAsync(HttpMethod.Post, "/api/finance/statements", ops, issue);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        using var first = await WaitForStatementAsync(identity, auditor, account, statementId, revisionCount: 1);

        var firstRevision = Get(first.RootElement, "revisions").EnumerateArray().Single();
        var firstIssuedAt = Get(firstRevision, "issuedAt").GetDateTimeOffset();
        Assert.Null(Get(firstRevision, "replacesRevision").ValueKind == JsonValueKind.Null
            ? null
            : Get(firstRevision, "replacesRevision").GetInt32());
        Assert.Equal(JsonValueKind.Null, Get(firstRevision, "correctionReason").ValueKind);
        AssertRevisionWatermarks(first.RootElement, firstRevision);

        using var replayed = await identity.SendFinanceAsync(HttpMethod.Post, "/api/finance/statements", ops, issue);
        Assert.Equal(HttpStatusCode.Accepted, replayed.StatusCode);
        using var afterReplay = await WaitForStatementAsync(identity, auditor, account, statementId, revisionCount: 1);
        var replayedRevision = Get(afterReplay.RootElement, "revisions").EnumerateArray().Single();
        Assert.Equal(firstIssuedAt, Get(replayedRevision, "issuedAt").GetDateTimeOffset());

        var lateSourceId = Guid.NewGuid();
        var lateFact = new InterestAccruedV1(
            "demobank", Guid.NewGuid(), Guid.NewGuid(), account, productId, productVersion,
            lateSourceId, end, 1.25m, "USD")
        {
            RunKey = $"test:late:{lateSourceId:D}",
            BasisBalance = 65m
        };
        await PublishAccrualReceiptAsync(
            "CoreBanking.Contracts.V1.InterestAccruedV1", lateFact, lateFact.CorrelationId);
        using var freshAfterLateFact = await WaitForFreshTrialBalanceAsync(identity, auditor);
        using var unchangedPeriod = await WaitForPeriodAsync(identity, auditor, periodId);
        Assert.Equal(closed.RootElement.GetRawText(), unchangedPeriod.RootElement.GetRawText());
        using var unchangedStatement = await WaitForStatementAsync(
            identity, auditor, account, statementId, revisionCount: 1);
        Assert.Equal(firstRevision.GetRawText(),
            Get(unchangedStatement.RootElement, "revisions").EnumerateArray().Single().GetRawText());

        const string correctionReason = "Corrected statement after reconciliation";
        using var reissue = await identity.SendFinanceAsync(HttpMethod.Post, "/api/finance/statements/reissue", ops,
            new ReissueStatementV1("demobank", Guid.NewGuid(), statementId, correctionReason));
        Assert.Equal(HttpStatusCode.Accepted, reissue.StatusCode);
        using var corrected = await WaitForStatementAsync(identity, auditor, account, statementId, revisionCount: 2);

        var revisions = Get(corrected.RootElement, "revisions").EnumerateArray().ToArray();
        Assert.Equal(firstIssuedAt, Get(revisions[0], "issuedAt").GetDateTimeOffset());
        Assert.Equal(2, Get(corrected.RootElement, "currentRevision").GetInt32());
        Assert.Equal(2, Get(revisions[1], "revision").GetInt32());
        Assert.Equal(1, Get(revisions[1], "replacesRevision").GetInt32());
        Assert.Equal(correctionReason, Get(revisions[1], "correctionReason").GetString());
        AssertRevisionWatermarks(corrected.RootElement, revisions[1]);
        Assert.Equal(firstRevision.GetRawText(), revisions[0].GetRawText());
        var lateLine = Assert.Single(Get(revisions[1], "lines").EnumerateArray(),
            line => Get(line, "sourceEventId").GetGuid() == lateSourceId);
        Assert.Equal(end, DateOnly.Parse(Get(lateLine, "businessDate").GetString()!));
        Assert.Equal(1.25m, Get(lateLine, "amount").GetDecimal());
        Assert.Equal("deposit-liability", Get(lateLine, "account").GetString());
        Assert.Equal("USD", Get(lateLine, "currency").GetString());
        Assert.True(Get(revisions[1], "eventWatermark").GetInt64() >
                    Get(revisions[0], "eventWatermark").GetInt64());
        Assert.True(Get(revisions[1], "projectionWatermark").GetInt64() >
                    Get(revisions[0], "projectionWatermark").GetInt64());

        using var hiddenStatement = await identity.SendFinanceAsync(
            HttpMethod.Get, $"/api/finance/accounts/{account:D}/statements/{statementId:D}", harborAuditor);
        Assert.Equal(HttpStatusCode.NotFound, hiddenStatement.StatusCode);
        using var hiddenPeriod = await identity.SendFinanceAsync(
            HttpMethod.Get, $"/api/finance/periods/{periodId:D}", harborAuditor);
        Assert.Equal(HttpStatusCode.NotFound, hiddenPeriod.StatusCode);
    }

    private static async Task QueueCloseAsync(
        IdentityProbe identity, string ops, Guid periodId, DateOnly start, DateOnly end)
    {
        using var response = await identity.SendFinanceAsync(HttpMethod.Post, "/api/finance/periods/close", ops,
            new CloseAccountingPeriodV1("demobank", Guid.NewGuid(), periodId, start, end));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    }

    private async Task<JsonDocument> WaitForPeriodAsync(IdentityProbe identity, string auditor, Guid periodId)
    {
        JsonDocument? result = null;
        string? lastResponse = null;
        try
        {
            await DurabilityProbe.UntilAsync(async () =>
            {
                using var response = await identity.SendFinanceAsync(
                    HttpMethod.Get, $"/api/finance/periods/{periodId:D}", auditor);
                var body = await response.Content.ReadAsStringAsync(Cancellation);
                lastResponse = $"{(int)response.StatusCode} {response.StatusCode}: {body}";
                if (response.StatusCode != HttpStatusCode.OK) return false;
                result?.Dispose();
                result = JsonDocument.Parse(body);
                return true;
            }, $"Closed accounting period {periodId} is readable");
        }
        catch (TimeoutException exception)
        {
            var deadLetters = await identity.ScalarAsync("finance-demobank", """
                select coalesce(jsonb_agg(jsonb_build_object(
                    'id', id, 'exceptionType', exception_type, 'exceptionMessage', exception_message)), '[]'::jsonb)::text
                from wolverine_dead_letters
                """);
            throw new TimeoutException(
                $"{exception.Message} Last response: {lastResponse}{Environment.NewLine}Finance dead letters: {deadLetters}",
                exception);
        }

        return result!;
    }

    private async Task<JsonDocument> WaitForStatementAsync(
        IdentityProbe identity, string auditor, Guid accountId, Guid statementId, int revisionCount)
    {
        JsonDocument? result = null;
        string? lastResponse = null;
        try
        {
            await DurabilityProbe.UntilAsync(async () =>
            {
                using var response = await identity.SendFinanceAsync(
                    HttpMethod.Get, $"/api/finance/accounts/{accountId:D}/statements/{statementId:D}", auditor);
                var body = await response.Content.ReadAsStringAsync(Cancellation);
                lastResponse = $"{(int)response.StatusCode} {response.StatusCode}: {body}";
                if (response.StatusCode != HttpStatusCode.OK) return false;
                result?.Dispose();
                result = JsonDocument.Parse(body);
                return Get(result.RootElement, "revisions").GetArrayLength() == revisionCount &&
                       Get(result.RootElement, "isFresh").GetBoolean();
            }, $"Statement {statementId} reaches revision {revisionCount} and a fresh projection");
        }
        catch (TimeoutException exception)
        {
            var deadLetters = await identity.ScalarAsync("finance-demobank", """
                select coalesce(jsonb_agg(jsonb_build_object(
                    'id', id, 'exceptionType', exception_type, 'exceptionMessage', exception_message)), '[]'::jsonb)::text
                from wolverine_dead_letters
                """);
            throw new TimeoutException(
                $"{exception.Message} Last response: {lastResponse}{Environment.NewLine}Finance dead letters: {deadLetters}",
                exception);
        }

        return result!;
    }

    private async Task<JsonDocument> WaitForFreshTrialBalanceAsync(IdentityProbe identity, string auditor)
    {
        JsonDocument? result = null;
        await DurabilityProbe.UntilAsync(async () =>
        {
            using var response = await identity.SendFinanceAsync(HttpMethod.Get, "/api/finance/trial-balance", auditor);
            if (response.StatusCode != HttpStatusCode.OK) return false;
            result?.Dispose();
            result = await response.Content.ReadFromJsonAsync<JsonDocument>(Cancellation);
            return result is not null && Get(result.RootElement, "isCurrent").GetBoolean();
        }, "Finance trial balance reaches the event-store position");
        return result!;
    }

    private static async Task AssertPeriodNotFoundAsync(IdentityProbe identity, string auditor, Guid periodId)
    {
        using var response = await identity.SendFinanceAsync(
            HttpMethod.Get, $"/api/finance/periods/{periodId:D}", auditor);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task<List<OpeningProduct>> OpeningProductsAsync(IdentityProbe identity, DateOnly periodEnd)
    {
        var json = await identity.ScalarAsync("finance-demobank",
            "select coalesce(jsonb_agg(data), '[]'::jsonb)::text from mt_events") as string
            ?? throw new InvalidOperationException("Could not read Finance opening journals.");
        using var events = JsonDocument.Parse(json);
        return events.RootElement.EnumerateArray()
            .Where(item => TryGet(item, "sourceFactType", out var sourceFactType) &&
                           string.Equals(sourceFactType.GetString(), "AccountOpened", StringComparison.Ordinal))
            .Select(item => new OpeningProduct(
                Get(item, "productId").GetGuid(),
                Get(item, "productVersion").GetInt32(),
                Get(item, "currency").GetString()!,
                DateOnly.Parse(Get(item, "businessDate").GetString()!)))
            .Where(product => product.BusinessDate <= periodEnd)
            .DistinctBy(product => (product.ProductId, product.ProductVersion, product.Currency))
            .ToList();
    }

    private async Task<(Guid ProductId, int Version, string Currency)> OpeningProductAsync(
        IdentityProbe identity, Guid accountId)
    {
        var row = await identity.ScalarAsync("finance-demobank",
            "select data::text from mt_events where stream_id = @id", accountId) as string
            ?? throw new InvalidOperationException($"No opening journal found for account {accountId}.");
        using var journal = JsonDocument.Parse(row);
        var data = journal.RootElement;
        return (Get(data, "productId").GetGuid(), Get(data, "productVersion").GetInt32(),
            Get(data, "currency").GetString()!);
    }

    private async Task PublishDailyReceiptsAsync(IReadOnlyCollection<OpeningProduct> products, DateOnly businessDate)
    {
        if (products.Count == 0)
        {
            foreach (var currency in SupportedCurrencies)
            {
                var runId = Guid.NewGuid();
                var empty = new DailyAccrualCompletedV1(
                    "demobank", Guid.NewGuid(), runId, Guid.Empty, 0, businessDate, 0, 0m, 0m, currency)
                {
                    RunKey = $"test:{runId:D}:empty:currency-{currency}",
                    CalculationVersion = 1
                };
                await PublishAccrualReceiptAsync(
                    "CoreBanking.Contracts.V1.DailyAccrualCompletedV1", empty, empty.CorrelationId);
            }
            return;
        }

        foreach (var product in products)
        {
            var runId = Guid.NewGuid();
            var message = new DailyAccrualCompletedV1(
                "demobank", Guid.NewGuid(), runId, product.ProductId, product.ProductVersion,
                businessDate, 1, 0m, 0m, product.Currency)
            {
                RunKey = $"test:{runId:D}:currency-{product.Currency}",
                CalculationVersion = 1
            };
            await PublishAccrualReceiptAsync(
                "CoreBanking.Contracts.V1.DailyAccrualCompletedV1", message, message.CorrelationId);
        }
    }

    private async Task PublishCapitalizationReceiptsAsync(
        Guid periodId, DateOnly businessDate, IEnumerable<string> currencies)
    {
        var rootRunKey = PeriodCapitalizationIdentity.RootRunKey(
            "demobank", businessDate, PeriodCapitalizationIdentity.CalculationVersion);
        Assert.Equal(PeriodCapitalizationIdentity.PeriodId(rootRunKey), periodId);
        var correlationId = AccrualIdentity.StableGuid(rootRunKey);
        foreach (var currency in currencies)
        {
            var message = PeriodCapitalizationIdentity.CreateCompletion(
                "demobank", correlationId, rootRunKey, businessDate, 0, 0m, currency,
                PeriodCapitalizationIdentity.CalculationVersion);
            await PublishAccrualReceiptAsync(
                "CoreBanking.Contracts.V1.PeriodCapitalizationCompletedV1", message, correlationId);
        }
    }

    private async Task<Guid> PublishInvalidCapitalizationReceiptAsync(Guid periodId, DateOnly businessDate)
    {
        var rootRunKey = PeriodCapitalizationIdentity.RootRunKey(
            "demobank", businessDate, PeriodCapitalizationIdentity.CalculationVersion);
        Assert.Equal(PeriodCapitalizationIdentity.PeriodId(rootRunKey), periodId);
        var correlationId = AccrualIdentity.StableGuid(rootRunKey);
        var invalidMessage = PeriodCapitalizationIdentity.CreateCompletion(
            "demobank", correlationId, rootRunKey, businessDate, 0, 0m, "USD",
            PeriodCapitalizationIdentity.CalculationVersion) with
        {
            PeriodId = AccrualIdentity.StableGuid($"{rootRunKey}:invalid-period")
        };
        return await QueueAccrualReceiptAsync(
            "CoreBanking.Contracts.V1.PeriodCapitalizationCompletedV1", invalidMessage, correlationId);
    }

    private static Guid CurrentMonthEndPeriodId(DateOnly businessDate) =>
        PeriodCapitalizationIdentity.PeriodId(PeriodCapitalizationIdentity.RootRunKey(
            "demobank", businessDate, PeriodCapitalizationIdentity.CalculationVersion));

    private static readonly string[] SupportedCurrencies = ["USD", "CAD", "EUR"];

    // Mirrors Finance close: a period before any opened product expects every supported currency.
    private static IEnumerable<string> ExpectedCapitalizationCurrencies(IReadOnlyCollection<OpeningProduct> products) =>
        products.Count == 0 ? SupportedCurrencies : products.Select(product => product.Currency).Distinct();

    private const string CloseDeadLettersSql = """
        select coalesce(jsonb_agg(jsonb_build_object(
            'id', id, 'exceptionType', exception_type, 'exceptionMessage', exception_message)), '[]'::jsonb)::text
        from wolverine_dead_letters
        where message_type like '%CloseAccountingPeriodV1'
          and position(convert_to(@id::text, 'UTF8') in body) > 0
        """;

    // The HTTP endpoint does not return the outbox envelope id, so the close envelope is the new
    // dead letter carrying this run's unique period id.
    private static async Task AssertCloseRejectedAsync(
        IdentityProbe identity, string ops, Guid periodId, DateOnly start, DateOnly end, string expectedReason)
    {
        var before = (await CloseDeadLettersAsync(identity, periodId)).Select(row => row.Id).ToHashSet();
        await QueueCloseAsync(identity, ops, periodId, start, end);

        CloseDeadLetter[] added = [];
        await DurabilityProbe.UntilAsync(async () =>
        {
            added = (await CloseDeadLettersAsync(identity, periodId))
                .Where(row => !before.Contains(row.Id)).ToArray();
            return added.Length > 0;
        }, $"Finance rejects the close envelope for period {periodId} ({expectedReason})");

        var rejected = Assert.Single(added);
        Assert.Equal(typeof(InvalidOperationException).FullName, rejected.ExceptionType);
        Assert.Contains($"Accounting period cannot close until E5 reports {expectedReason}",
            rejected.ExceptionMessage, StringComparison.Ordinal);
    }

    private static async Task<CloseDeadLetter[]> CloseDeadLettersAsync(IdentityProbe identity, Guid periodId)
    {
        var json = await identity.ScalarAsync("finance-demobank", CloseDeadLettersSql, periodId) as string ?? "[]";
        return JsonSerializer.Deserialize<CloseDeadLetter[]>(json, JsonOptions) ?? [];
    }

    private sealed record CloseDeadLetter(Guid Id, string? ExceptionType, string? ExceptionMessage);

    private async Task WaitForRejectedCapitalizationReceiptAsync(IdentityProbe identity, Guid messageId)
    {
        string? row = null;
        await using var durability = new DurabilityProbe(fixture);
        try
        {
            // The accrual mapper clears the tenant before quarantine, so Wolverine stores it in master storage.
            await DurabilityProbe.UntilAsync(async () =>
            {
                row = await identity.ScalarAsync("finance-master",
                    "select to_jsonb(e)::text from wolverine_dead_letters e where id = @id", messageId) as string;
                return row is not null;
            }, "Finance quarantines a contract-invalid period capitalization completion");
        }
        catch (TimeoutException exception)
        {
            throw new TimeoutException(
                $"{exception.Message}{Environment.NewLine}{await durability.DescribeDeliveryAsync(messageId)}",
                exception);
        }

        using var deadLetter = JsonDocument.Parse(row!);
        Assert.Equal(messageId, Get(deadLetter.RootElement, "id").GetGuid());
        Assert.Equal("CoreBanking.Finance.Service.Features.RejectedBankTenantException",
            Get(deadLetter.RootElement, "exception_type").GetString());
        Assert.Contains("Invalid period capitalization completion contract.",
            Get(deadLetter.RootElement, "exception_message").GetString());
        Assert.Equal(0L, await identity.ScalarAsync("finance-demobank",
            "select count(*) from wolverine_dead_letters where id = @id", messageId));
    }

    private async Task PublishAccrualReceiptAsync<T>(string type, T message, Guid correlationId)
    {
        var id = await QueueAccrualReceiptAsync(type, message, correlationId);
        await using var durability = new DurabilityProbe(fixture);
        await durability.WaitForHandledAsync(id);
    }

    private async Task<Guid> QueueAccrualReceiptAsync<T>(string type, T message, Guid correlationId)
    {
        var captured = new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["correlation_id"] = correlationId.ToString("D"),
                ["type"] = type,
                ["content_type"] = "application/json",
                ["app_id"] = "CoreBanking.Accruals.Service",
                ["headers"] = new JsonObject
                {
                    ["tenant-id"] = "demobank",
                    ["tenant_id"] = "demobank",
                    ["issuer"] = "rabbitmq",
                    ["actor_kind"] = "service",
                    ["actor"] = "CoreBanking.Accruals.Service",
                    ["actor_id"] = "accruals-service",
                    ["publisher"] = "CoreBanking.Accruals.Service",
                    ["source"] = "CoreBanking.Accruals.Service",
                    ["source_event_id"] = Guid.NewGuid().ToString("D")
                }
            },
            ["payload"] = JsonSerializer.Serialize(message, JsonOptions)
        };
        return await BrokerPublisher.PublishAsync(fixture, captured,
            "rabbitmq-accruals", "accruals-service", "finance.accruals", type);
    }

    private static void AssertFreshTrialBalance(JsonElement response)
    {
        Assert.Equal("demobank", Get(response, "tenantId").GetString());
        Assert.True(Get(response, "isCurrent").GetBoolean());
        Assert.True(Get(response, "projectionPosition").GetInt64() >=
                    Get(response, "projectionTargetPosition").GetInt64());
        Assert.NotEqual(JsonValueKind.Null, Get(response, "lastProjectionProgressUpdatedAt").ValueKind);
    }

    private static void AssertRevisionWatermarks(JsonElement statement, JsonElement revision)
    {
        Assert.True(Get(statement, "isFresh").GetBoolean());
        Assert.True(Get(statement, "statementProjectionPosition").GetInt64() >=
                    Get(statement, "projectionTargetPosition").GetInt64());
        Assert.True(Get(revision, "eventWatermark").GetInt64() <= Get(statement, "eventStorePosition").GetInt64());
        Assert.True(Get(revision, "projectionWatermark").GetInt64() <=
                    Get(statement, "statementProjectionWatermark").GetInt64());
        Assert.True(Get(revision, "projectionWatermark").GetInt64() >= Get(revision, "eventWatermark").GetInt64());
    }

    // Period identity derives from tenant and month-end date, so each run uses an untouched completed
    // historical month-end (1-20 years back) to stay repeatable against the shared Aspire stores.
    private static async Task<(DateOnly Start, DateOnly End, Guid PeriodId)> UnusedMonthEndPeriodAsync(
        IdentityProbe identity, string auditor)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var currentMonth = new DateOnly(today.Year, today.Month, 1);
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var month = currentMonth.AddMonths(-Random.Shared.Next(12, 241));
            var end = new DateOnly(month.Year, month.Month, DateTime.DaysInMonth(month.Year, month.Month));
            var periodId = CurrentMonthEndPeriodId(end);
            using var response = await identity.SendFinanceAsync(
                HttpMethod.Get, $"/api/finance/periods/{periodId:D}", auditor);
            if (response.StatusCode != HttpStatusCode.NotFound) continue;
            var date = end.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var priorReceipts = (long)(await identity.ScalarAsync("finance-demobank", $"""
                select (select count(*) from mt_doc_periodcapitalizationcompletionreceipt
                        where coalesce(data->>'PeriodId', data->>'periodId') = @id::text) +
                       (select count(*) from mt_doc_dailyaccrualcompletionreceipt
                        where coalesce(data->>'BusinessDate', data->>'businessDate') = '{date}')
                """, periodId))!;
            if (priorReceipts == 0) return (end, end, periodId);
        }
        throw new InvalidOperationException("Could not find an unused historical month-end accounting period for the test run.");
    }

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

    private sealed record OpeningProduct(Guid ProductId, int ProductVersion, string Currency, DateOnly BusinessDate);
}
