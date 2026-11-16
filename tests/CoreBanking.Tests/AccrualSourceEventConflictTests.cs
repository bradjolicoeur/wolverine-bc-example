using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.Accruals.Service;
using CoreBanking.Accruals.Service.Features;
using CoreBanking.ServiceDefaults;
using Microsoft.Extensions.DependencyInjection;
using Marten;
using Wolverine;
using Xunit;

namespace CoreBanking.Tests;

public sealed class AccrualSourceEventConflictTests(FinanceSlice5Fixture fixture)
    : IClassFixture<FinanceSlice5Fixture>
{
    [Fact]
    public async Task TransactionRedeliveryIsNoOpButConflictingSourceEventIsRejected()
    {
        var tenant = BankTenantRegistry.DemoBank;
        var accountId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var sourceEventId = Guid.NewGuid();
        var businessDate = new DateOnly(2026, 10, 31);
        var terms = new AccountProductTermsSnapshotV1(
            productId, 1, businessDate, "USD", 0.02m, [], "Actual365", "ToEven");
        var store = fixture.Accruals.DocumentStore();
        var tenants = fixture.Accruals.Services.GetRequiredService<BankTenantRegistry>();
        var message = new AccountTransactionPostedV1(
            tenant, Guid.NewGuid(), accountId, productId, 1, sourceEventId, sourceEventId,
            "synthetic-transaction-operation", businessDate, 23m, "USD", "Deposit")
        {
            SourceEventTimestamp = SyntheticTestData.EventTime,
            SourceStreamVersion = 2
        };

        await using (var seed = store.LightweightSession(tenant))
        {
            seed.Store(new AccrualAccountSnapshot
            {
                Id = accountId,
                TenantId = tenant,
                Currency = "USD",
                OpeningBusinessDate = businessDate.AddDays(-1),
                Terms = terms
            });
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await RecordAsync(store, tenants, message);
        await RecordAsync(store, tenants, message with
        {
            CorrelationId = Guid.NewGuid(),
            SourceEventTimestamp = message.SourceEventTimestamp!.Value.AddMinutes(1)
        });

        await using (var read = store.QuerySession(tenant))
        {
            var snapshot = await read.LoadAsync<AccrualAccountSnapshot>(
                accountId, TestContext.Current.CancellationToken);
            Assert.Single(snapshot!.Transactions);
            Assert.Equal(23m, snapshot.Transactions[0].Amount);
        }

        var conflict = message with { Amount = 24m };
        var exception = await Assert.ThrowsAsync<SourceEventConflictException>(
            () => RecordAsync(store, tenants, conflict));
        Assert.Equal(sourceEventId, exception.SourceEventId);

        await using var verify = store.QuerySession(tenant);
        var unchanged = await verify.LoadAsync<AccrualAccountSnapshot>(
            accountId, TestContext.Current.CancellationToken);
        Assert.Single(unchanged!.Transactions);
        Assert.Equal(23m, unchanged.Transactions[0].Amount);
    }

    private static async Task RecordAsync(
        IDocumentStore store,
        BankTenantRegistry tenants,
        AccountTransactionPostedV1 message)
    {
        var envelope = new Envelope(message)
        {
            TenantId = message.TenantId,
            UserName = "teller1",
            Source = "CoreBanking.Accounts.Api"
        };
        envelope.Headers["tenant_id"] = message.TenantId;
        envelope.Headers["issuer"] = SyntheticTestData.DemoIssuer;
        envelope.Headers["actor"] = "teller1";
        envelope.Headers["actor_id"] = "synthetic-subject";
        envelope.Headers["actor_kind"] = "human";
        envelope.Headers["authenticated_service_id"] = "accounts-service";
        envelope.Headers["publisher"] = "CoreBanking.Accounts.Api";
        envelope.Headers["source_event_id"] = message.SourceEventId.ToString("D");

        await using var session = store.LightweightSession(message.TenantId);
        await RecordAccountTransactionHandler.Handle(
            message, envelope, session, tenants, TestContext.Current.CancellationToken);
        await session.SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}
