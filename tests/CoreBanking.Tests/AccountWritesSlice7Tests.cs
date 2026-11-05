using System.Text.Json;
using Alba;
using CoreBanking.Accounts.Api;
using Marten;
using Xunit;

namespace CoreBanking.Tests;

public sealed class AccountWritesSlice7Tests(ProcessSlice7Fixture fixture) : IClassFixture<ProcessSlice7Fixture>
{
    private static readonly DateOnly Date = new(2026, 10, 31);
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private async Task<Guid> OpenAsync(bool held = false)
    {
        var account = Guid.NewGuid();
        using var session = fixture.Accounts.DocumentStore().LightweightSession("demobank");
        session.Events.StartStream<DepositAccount>(account, new AccountOpened(100m, "USD", DateTimeOffset.UtcNow,
            Guid.NewGuid().ToString("D"), new AccountProductTerms(Guid.NewGuid(), 1, Date, "USD", 0.02m, [], "Actual365", "ToEven"), Date));
        if (held) session.Events.Append(account, new AccountFundsHoldPlaced(
            Guid.NewGuid(), Guid.NewGuid(), "synthetic-hold", Guid.NewGuid(), 90m, "USD", Date, DateTimeOffset.UtcNow));
        await session.SaveChangesAsync(Token);
        return account;
    }

    private async Task<JsonElement> WithdrawAsync(Guid account, decimal amount, string currency,
        string key, int status = 200, string role = "teller", string tenant = "demobank")
    {
        var response = await fixture.Accounts.Scenario(s =>
        {
            s.Post.Json(new { amount, currency, businessDate = Date }).ToUrl($"/api/accounts/{account:D}/withdrawals");
            s.WithRequestHeader("test-role", role); s.WithRequestHeader("test-tenant", tenant);
            s.WithRequestHeader("Idempotency-Key", key); s.StatusCodeShouldBe(status);
        });
        return status == 200 ? await response.ReadAsJsonAsync<JsonElement>() : default;
    }

    [Theory]
    [InlineData("teller", 200)]
    [InlineData("ops", 403)]
    [InlineData("auditor", 403)]
    [InlineData("customer-service", 403)]
    [InlineData("customer", 403)]
    [InlineData("accounts-service", 403)]
    [InlineData("finance-jobs", 403)]
    public async Task Actual_Accounts_withdrawal_role_matrix_is_unchanged(string role, int status)
    {
        var id = await OpenAsync();
        await WithdrawAsync(id, 1m, "USD", Guid.NewGuid().ToString("D"), status, role);
        await WithdrawAsync(id, 1m, "USD", Guid.NewGuid().ToString("D"), 404, "teller", "harborcu");
    }

    [Fact]
    public async Task Actual_Accounts_validation_holds_available_funds_and_exact_transaction_replay_remain_intact()
    {
        var id = await OpenAsync();
        var key = Guid.NewGuid().ToString("D");
        var original = await WithdrawAsync(id, 10m, "USD", key);
        var retry = await WithdrawAsync(id, 10m, "USD", key);
        Assert.Equal(original.GetRawText(), retry.GetRawText());
        await WithdrawAsync(id, 11m, "USD", key, 409);
        foreach (var amount in new[] { 0m, -1m, 1.001m })
            await WithdrawAsync(id, amount, "USD", Guid.NewGuid().ToString("D"), 400);
        await WithdrawAsync(id, 1m, "CAD", Guid.NewGuid().ToString("D"), 400);
        await WithdrawAsync(id, 91m, "USD", Guid.NewGuid().ToString("D"), 422);
        await WithdrawAsync(await OpenAsync(held: true), 11m, "USD", Guid.NewGuid().ToString("D"), 422);
        using var read = fixture.Accounts.DocumentStore().QuerySession("demobank");
        var stream = await read.Events.FetchStreamAsync(id, token: Token);
        Assert.Equal(2, stream.Count);
        Assert.Equal(original.GetProperty("transactionId").GetGuid(), Assert.IsType<AccountWithdrawalPosted>(stream[1].Data).TransactionId);
    }
}
