using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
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
        var periodId = Guid.NewGuid();
        var (start, end) = CurrentMonthEndPeriod();

        var failedCount = await DeadLetterCountAsync(identity);
        await QueueCloseAsync(identity, ops, periodId, start, end);
        await WaitForDeadLetterIncreaseAsync(identity, failedCount);
        await AssertPeriodNotFoundAsync(identity, auditor, periodId);

        var products = await OpeningProductsAsync(identity, end);
        await PublishDailyReceiptsAsync(products, end);

        failedCount = await DeadLetterCountAsync(identity);
        await QueueCloseAsync(identity, ops, periodId, start, end);
        await WaitForDeadLetterIncreaseAsync(identity, failedCount);
        await AssertPeriodNotFoundAsync(identity, auditor, periodId);

        using var freshTrialBalance = await WaitForFreshTrialBalanceAsync(identity, auditor);
        AssertFreshTrialBalance(freshTrialBalance.RootElement);

        await PublishCapitalizationReceiptsAsync(periodId, products.Select(product => product.Currency).Distinct());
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
        var (start, end) = CurrentMonthEndPeriod();
        var periodId = Guid.NewGuid();

        await PublishDailyReceiptsAsync(await OpeningProductsAsync(identity, end), end);
        await PublishCapitalizationReceiptsAsync(periodId,
            (await OpeningProductsAsync(identity, end)).Select(product => product.Currency).Distinct());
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

    private async Task PublishDailyReceiptsAsync(IEnumerable<OpeningProduct> products, DateOnly businessDate)
    {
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

    private async Task PublishCapitalizationReceiptsAsync(Guid periodId, IEnumerable<string> currencies)
    {
        foreach (var currency in currencies)
        {
            var correlationId = Guid.NewGuid();
            var message = new PeriodCapitalizationCompletedV1(
                "demobank", correlationId, periodId, CurrentMonthEndPeriod().End, 0, 0m, currency)
            {
                RunKey = $"test:{periodId:D}:currency-{currency}",
                CalculationVersion = 1
            };
            await PublishAccrualReceiptAsync(
                "CoreBanking.Contracts.V1.PeriodCapitalizationCompletedV1", message, correlationId);
        }
    }

    private async Task PublishAccrualReceiptAsync<T>(string type, T message, Guid correlationId)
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
        var id = await BrokerPublisher.PublishAsync(fixture, captured,
            "rabbitmq-accruals", "accruals-service", "finance.accruals", type);
        await using var durability = new DurabilityProbe(fixture);
        await durability.WaitForHandledAsync(id);
    }

    private async Task<long> DeadLetterCountAsync(IdentityProbe identity) =>
        (long)(await identity.ScalarAsync("finance-demobank", "select count(*) from wolverine_dead_letters"))!;

    private async Task WaitForDeadLetterIncreaseAsync(IdentityProbe identity, long previousCount) =>
        await DurabilityProbe.UntilAsync(async () => await DeadLetterCountAsync(identity) > previousCount,
            "Finance rejects a period close before the required E5 completion receipts");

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

    private static (DateOnly Start, DateOnly End) CurrentMonthEndPeriod()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var end = new DateOnly(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month));
        return (end, end);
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
