using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class GeneralLedgerTests(AspireFixture fixture)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AccountTransactionsCreateBalancedJournalsOnceAndHoldsDoNotPost()
    {
        var identity = new IdentityProbe(fixture);
        var teller = await identity.TokenAsync("demobank", "teller");
        var ops = await identity.TokenAsync("demobank", "ops");
        var accountId = await identity.OpenAsync("demobank", teller,
            new { openingAmount = 100m, currency = "USD" });
        await using var durability = new DurabilityProbe(fixture);
        await durability.StartCaptureAsync();

        var date = ProductProbe.BusinessDate;
        using var deposit = await PostAccountAsync(teller, $"/api/accounts/{accountId}/deposits",
            new { amount = 25m, currency = "USD", businessDate = date }, $"gl-deposit-{Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.OK, deposit.StatusCode);
        var depositId = await TransactionIdAsync(deposit);

        using var withdrawal = await PostAccountAsync(teller, $"/api/accounts/{accountId}/withdrawals",
            new { amount = 10m, currency = "USD", businessDate = date }, $"gl-withdrawal-{Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.OK, withdrawal.StatusCode);
        var withdrawalId = await TransactionIdAsync(withdrawal);

        var holdId = Guid.NewGuid();
        using var hold = await PostAccountAsync(teller, $"/api/accounts/{accountId}/holds",
            new { holdId, amount = 20m, currency = "USD", businessDate = date }, $"gl-hold-{Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.OK, hold.StatusCode);
        var holdTransactionId = await TransactionIdAsync(hold);

        using var release = await PostAccountAsync(teller,
            $"/api/accounts/{accountId}/holds/{holdId}/release",
            new { currency = "USD", businessDate = date }, $"gl-release-{Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.OK, release.StatusCode);
        var releaseTransactionId = await TransactionIdAsync(release);

        var captured = await durability.CaptureAllAsync("accounts-demobank");
        var transactionMessages = captured
            .Where(message => message is JsonObject obj &&
                              obj["properties"]?["type"]?.GetValue<string>() ==
                              "CoreBanking.Contracts.V1.AccountTransactionPostedV1")
            .ToArray();
        Assert.Equal(4, transactionMessages.Length);

        var observedSourceIds = new HashSet<Guid>();
        foreach (var capturedMessage in transactionMessages)
        {
            var message = capturedMessage as JsonObject
                ?? throw new InvalidOperationException("Captured transaction message is not a JSON object.");
            using var payload = JsonDocument.Parse(
                message["payload"]?.GetValue<string>()
                ?? throw new InvalidOperationException("Captured transaction message has no payload."));
            var sourceEventId = Property(payload.RootElement, "sourceEventId").GetGuid();
            observedSourceIds.Add(sourceEventId);

            var replayId = await BrokerPublisher.PublishAsync(
                fixture, message, routingKey: "finance.account-transactions");
            await durability.WaitForHandledAsync(replayId);
        }

        Assert.Equal(4, observedSourceIds.Count);
        Assert.Contains(depositId, observedSourceIds);
        Assert.Contains(withdrawalId, observedSourceIds);
        Assert.Contains(holdTransactionId, observedSourceIds);
        Assert.Contains(releaseTransactionId, observedSourceIds);
        await durability.WaitForJournalAsync("demobank", depositId);
        await durability.WaitForJournalAsync("demobank", withdrawalId);

        Assert.Equal(1, await durability.CountAsync("finance-demobank", "mt_events", depositId));
        Assert.Equal(1, await durability.CountAsync("finance-demobank", "mt_events", withdrawalId));
        Assert.Equal(0, await durability.CountAsync("finance-demobank", "mt_events", holdTransactionId));
        Assert.Equal(0, await durability.CountAsync("finance-demobank", "mt_events", releaseTransactionId));

        await AssertJournalAsync(identity, ops, "demobank", depositId,
            ("synthetic-cash", 25m), ("deposit-liability", -25m));
        await AssertJournalAsync(identity, ops, "demobank", withdrawalId,
            ("synthetic-cash", -10m), ("deposit-liability", 10m));
    }

    [Fact]
    public async Task TrialBalanceSeparatesTenantAndCurrencyAndReportsProjectionFreshness()
    {
        var identity = new IdentityProbe(fixture);
        var demoTeller = await identity.TokenAsync("demobank", "teller");
        var demoAuditor = await identity.TokenAsync("demobank", "auditor");
        var harborTeller = await identity.TokenAsync("harborcu", "teller");
        var harborAuditor = await identity.TokenAsync("harborcu", "auditor");
        await using var durability = new DurabilityProbe(fixture);

        using var demoBaseline = await CurrentTrialBalanceAsync(identity, "demobank", demoAuditor);
        using var harborBaseline = await CurrentTrialBalanceAsync(identity, "harborcu", harborAuditor);
        AssertBaseline(demoBaseline.RootElement);
        AssertBaseline(harborBaseline.RootElement);

        var demoUsd = await OpenWithCurrencyAsync(identity, "demobank", demoTeller, 100m, "USD");
        var demoEur = await OpenWithCurrencyAsync(identity, "demobank", demoTeller, 50m, "EUR");
        var harborCad = await OpenWithCurrencyAsync(identity, "harborcu", harborTeller, 30m, "CAD");

        using var demoUsdDeposit = await PostAccountAsync(demoTeller, $"/api/accounts/{demoUsd}/deposits",
            new { amount = 10m, currency = "USD", businessDate = ProductProbe.BusinessDate },
            $"gl-trial-usd-{Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.OK, demoUsdDeposit.StatusCode);
        var demoUsdTransaction = await TransactionIdAsync(demoUsdDeposit);

        using var demoEurDeposit = await PostAccountAsync(demoTeller, $"/api/accounts/{demoEur}/deposits",
            new { amount = 5m, currency = "EUR", businessDate = ProductProbe.BusinessDate },
            $"gl-trial-eur-{Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.OK, demoEurDeposit.StatusCode);
        var demoEurTransaction = await TransactionIdAsync(demoEurDeposit);

        using var harborCadDeposit = await PostAccountAsync(harborTeller, $"/api/accounts/{harborCad}/deposits",
            new { amount = 7m, currency = "CAD", businessDate = ProductProbe.BusinessDate },
            $"gl-trial-cad-{Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.OK, harborCadDeposit.StatusCode);
        var harborCadTransaction = await TransactionIdAsync(harborCadDeposit);

        await durability.WaitForJournalAsync("demobank", demoUsdTransaction);
        await durability.WaitForJournalAsync("demobank", demoEurTransaction);
        await durability.WaitForJournalAsync("harborcu", harborCadTransaction);

        using var demoCurrent = await CurrentTrialBalanceAsync(identity, "demobank", demoAuditor);
        using var harborCurrent = await CurrentTrialBalanceAsync(identity, "harborcu", harborAuditor);

        Assert.Equal("demobank", Property(demoCurrent.RootElement, "tenantId").GetString());
        Assert.Equal("harborcu", Property(harborCurrent.RootElement, "tenantId").GetString());
        AssertFresh(demoCurrent.RootElement);
        AssertFresh(harborCurrent.RootElement);

        AssertBalanceDelta(demoBaseline.RootElement, demoCurrent.RootElement, "USD", 110m);
        AssertBalanceDelta(demoBaseline.RootElement, demoCurrent.RootElement, "EUR", 55m);
        AssertBalanceDelta(harborBaseline.RootElement, harborCurrent.RootElement, "CAD", 37m);
        AssertUnchangedOutsideCurrencies(demoBaseline.RootElement, demoCurrent.RootElement, "USD", "EUR");
        AssertUnchangedOutsideCurrencies(harborBaseline.RootElement, harborCurrent.RootElement, "CAD");
    }

    private async Task<Guid> OpenWithCurrencyAsync(
        IdentityProbe identity, string tenant, string tellerToken, decimal openingAmount, string currency)
    {
        var partyId = Guid.NewGuid();
        var parties = new PartyProbe(fixture);
        await parties.EnsureEligibleAsync(tenant, tellerToken, partyId);
        await parties.WaitForAccountEligibilityAsync(tenant, partyId, eligible: true);
        await using var products = new ProductProbe(fixture);
        var product = await products.EnsurePublishedAsync(tenant, currency);
        using var response = await identity.SendAsync(
            HttpMethod.Post, $"/api/tenants/{tenant}/accounts", tellerToken,
            ProductProbe.AddSelection(new { openingAmount, currency, partyId }, product));
        await IdentityProbe.AssertStatusAsync(HttpStatusCode.Created, response);
        using var json = await response.Content.ReadFromJsonAsync<JsonDocument>(Cancellation);
        var accountId = Property(json!.RootElement, "id").GetGuid();
        await using var durability = new DurabilityProbe(fixture);
        await durability.WaitForJournalAsync(tenant, accountId);
        return accountId;
    }

    private async Task<HttpResponseMessage> PostAccountAsync(
        string token, string path, object body, string idempotencyKey)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return await fixture.Accounts.SendAsync(request, Cancellation);
    }

    private static async Task<Guid> TransactionIdAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancellation));
        return Property(json.RootElement, "transactionId").GetGuid();
    }

    private static async Task AssertJournalAsync(
        IdentityProbe identity,
        string opsToken,
        string tenant,
        Guid sourceEventId,
        (string Account, decimal Amount) first,
        (string Account, decimal Amount) second)
    {
        using var response = await identity.SendFinanceAsync(
            HttpMethod.Get, $"/diagnostics/tenants/{tenant}/journals/{sourceEventId:D}", opsToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var journal = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);

        Assert.Equal(sourceEventId, Property(journal.RootElement, "id").GetGuid());
        var lines = Property(journal.RootElement, "lines").EnumerateArray().ToArray();
        Assert.Equal(2, lines.Length);
        Assert.Equal(0m, lines.Sum(line => Property(line, "amount").GetDecimal()));
        Assert.Equal(first.Account, Property(lines[0], "account").GetString());
        Assert.Equal(first.Amount, Property(lines[0], "amount").GetDecimal());
        Assert.Equal(second.Account, Property(lines[1], "account").GetString());
        Assert.Equal(second.Amount, Property(lines[1], "amount").GetDecimal());
    }

    private static async Task<JsonDocument> CurrentTrialBalanceAsync(
        IdentityProbe identity, string tenant, string auditorToken)
    {
        JsonDocument? result = null;
        string? lastObservation = null;
        try
        {
            await DurabilityProbe.UntilAsync(async () =>
            {
                using var response = await identity.SendFinanceAsync(
                    HttpMethod.Get, "/api/finance/trial-balance", auditorToken);
                await IdentityProbe.AssertStatusAsync(HttpStatusCode.OK, response);

                var body = await response.Content.ReadAsStringAsync(Cancellation);
                using var json = JsonDocument.Parse(body);
                lastObservation = $"Tenant: {Property(json.RootElement, "tenantId").GetString()}; " +
                                  $"projection position: {Property(json.RootElement, "projectionPosition").GetInt64()}; " +
                                  $"event-store position: {Property(json.RootElement, "eventStorePosition").GetInt64()}; " +
                                  $"projection target position: {Property(json.RootElement, "projectionTargetPosition").GetInt64()}; " +
                                  $"isCurrent: {Property(json.RootElement, "isCurrent").GetBoolean()}.";
                if (Property(json.RootElement, "tenantId").GetString() != tenant ||
                    !Property(json.RootElement, "isCurrent").GetBoolean())
                    return false;

                result?.Dispose();
                result = JsonDocument.Parse(body);
                return true;
            }, $"Current {tenant} trial balance");
        }
        catch (TimeoutException exception)
        {
            var progress = await identity.ScalarAsync($"finance-{tenant}",
                "select coalesce(jsonb_agg(to_jsonb(p)), '[]'::jsonb)::text from mt_event_progression p");
            throw new TimeoutException(
                $"{exception.Message} Last response: {lastObservation} Projection progress: {progress}", exception);
        }
        return result!;
    }

    private static void AssertFresh(JsonElement balance)
    {
        var projectionPosition = Property(balance, "projectionPosition").GetInt64();
        var eventStorePosition = Property(balance, "eventStorePosition").GetInt64();
        var projectionTargetPosition = Property(balance, "projectionTargetPosition").GetInt64();
        Assert.True(projectionPosition >= projectionTargetPosition);
        Assert.True(eventStorePosition > 0);
        Assert.True(Property(balance, "isCurrent").GetBoolean());
        Assert.Equal(JsonValueKind.String, Property(balance, "lastProjectionProgressUpdatedAt").ValueKind);
        Assert.True(Property(balance, "projectionProgressUpdateAgeSeconds").GetDouble() >= 0);
        Assert.Equal(JsonValueKind.String, Property(balance, "lastJournalProjectedAt").ValueKind);
    }

    private static void AssertBaseline(JsonElement balance)
    {
        Assert.True(Property(balance, "isCurrent").GetBoolean());
        Assert.True(Property(balance, "projectionPosition").GetInt64() >=
                    Property(balance, "projectionTargetPosition").GetInt64());
        if (Property(balance, "eventStorePosition").GetInt64() != 0) return;

        Assert.Empty(Property(balance, "lines").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, Property(balance, "lastJournalProjectedAt").ValueKind);
    }

    private static void AssertBalanceDelta(
        JsonElement baseline, JsonElement current, string currency, decimal expectedCash)
    {
        var before = Balances(baseline);
        var after = Balances(current);
        Assert.Equal(expectedCash, after.GetValueOrDefault((currency, "synthetic-cash")) -
                                   before.GetValueOrDefault((currency, "synthetic-cash")));
        Assert.Equal(-expectedCash, after.GetValueOrDefault((currency, "deposit-liability")) -
                                    before.GetValueOrDefault((currency, "deposit-liability")));
    }

    private static void AssertUnchangedOutsideCurrencies(JsonElement baseline, JsonElement current, params string[] changedCurrencies)
    {
        var before = Balances(baseline);
        var after = Balances(current);
        foreach (var key in before.Keys.Union(after.Keys).Where(key => !changedCurrencies.Contains(key.Currency)))
            Assert.Equal(before.GetValueOrDefault(key), after.GetValueOrDefault(key));
    }

    private static Dictionary<(string Currency, string Account), decimal> Balances(JsonElement response) =>
        Property(response, "lines").EnumerateArray().ToDictionary(
            line => (Property(line, "currency").GetString()!, Property(line, "account").GetString()!),
            line => Property(line, "balance").GetDecimal());

    private static JsonElement Property(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return property.Value;
        throw new InvalidOperationException($"Response is missing '{name}'.");
    }

}
