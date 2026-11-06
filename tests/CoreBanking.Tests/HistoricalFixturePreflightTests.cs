extern alias FinanceService;
extern alias AccrualsService;
using System.Text.Json;
using Alba;
using CoreBanking.Accruals.Service;
using CoreBanking.Finance.Service;
using Marten;
using Xunit;
using FinanceProgram = FinanceService::Program;
using AccrualsProgram = AccrualsService::Program;

namespace CoreBanking.Tests;

public sealed class HistoricalFixturePreflightTests(FinanceSlice5Fixture fixture) : IClassFixture<FinanceSlice5Fixture>
{
    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task Public_preflight_is_tenant_local_and_exposes_existing_locks_and_closes(string tenant)
    {
        var id = Guid.NewGuid();
        await using (var session = fixture.Accruals.DocumentStore().LightweightSession(tenant))
        {
            session.Insert(new AccrualDateRunLock(id.ToString("N"), id, new(2026, 10, 4), "Daily"));
            await session.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
        await using (var session = fixture.Store.LightweightSession(tenant))
        {
            session.Events.StartStream<AccountingPeriod>(id,
                new AccountingPeriodClosedEvent(tenant, id, new(2026, 10, 1), new(2026, 10, 31),
                    DateTimeOffset.UtcNow, 0, 0));
            await session.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
        var accruals = await Read(fixture.Accruals, tenant);
        Assert.Equal("Development", accruals.GetProperty("environment").GetString());
        Assert.Equal(tenant, accruals.GetProperty("tenantId").GetString());
        Assert.False(accruals.GetProperty("truncated").GetBoolean());
        Assert.Contains(accruals.GetProperty("locks").EnumerateArray(),
            item => item.GetProperty("batchId").GetGuid() == id);
        var finance = await Read(fixture.Host, tenant);
        Assert.Equal(tenant, finance.GetProperty("tenantId").GetString());
        Assert.Contains(finance.GetProperty("closes").EnumerateArray(),
            item => item.GetProperty("periodId").GetGuid() == id);
    }

    [Theory]
    [InlineData("teller")]
    [InlineData("auditor")]
    [InlineData("customer")]
    [InlineData("customer-service")]
    [InlineData("accounts-service")]
    [InlineData("finance-jobs")]
    public async Task Non_operations_roles_cannot_read_fixture_preflight(string role)
    {
        foreach (var host in new[] { fixture.Host, fixture.Accruals })
            await Read(host, "demobank", role: role, status: 403);
    }

    [Fact]
    public async Task Foreign_tenant_route_is_forbidden()
    {
        foreach (var host in new[] { fixture.Host, fixture.Accruals })
            await Read(host, "harborcu", claimTenant: "demobank", status: 403);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task No_preflight_route_is_registered_outside_Development(string environment)
    {
        await using var finance = await fixture.StartHostAsync<FinanceProgram>("finance", environment);
        await using var accruals = await fixture.StartHostAsync<AccrualsProgram>("accruals", environment);
        foreach (var host in new[] { finance, accruals })
            await Read(host, "demobank", status: 404);
    }

    private static async Task<JsonElement> Read(IAlbaHost host, string tenant, string role = "ops",
        string? claimTenant = null, int status = 200)
    {
        var result = await host.Scenario(s =>
        {
            s.Get.Url($"/api/dev/tenants/{tenant}/portal-history/preflight");
            s.WithRequestHeader("test-role", role);
            s.WithRequestHeader("test-tenant", claimTenant ?? tenant);
            s.StatusCodeShouldBe(status);
        });
        return status == 200 ? await result.ReadAsJsonAsync<JsonElement>() : default;
    }
}
