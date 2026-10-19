using System.Net;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class HttpIdempotencyTests(AspireFixture fixture)
{
    [Fact]
    public async Task SameKeyAndBodyReplaysOriginalResponseWithOneAccountStreamAndOneFinanceJournal()
    {
        await using var probe = new DurabilityProbe(fixture);
        var token = await DemoIdentity.Load().GetAccessTokenAsync(fixture.Keycloak, "teller1");
        var key = Guid.NewGuid().ToString("N");
        var accountsBefore = (long)(await probe.ScalarAsync("accounts-demobank", "select count(*) from mt_streams"))!;
        var first = await probe.OpenAsync(token, key);
        Assert.Equal(HttpStatusCode.Created, first.Status);
        Assert.NotNull(first.Id);
        var repeated = await probe.OpenAsync(token, key);
        Assert.Equal(HttpStatusCode.Created, repeated.Status);
        Assert.Equal(first.Id, repeated.Id);
        Assert.Equal(first.Body, repeated.Body);
        Assert.Equal(accountsBefore + 1, await probe.ScalarAsync("accounts-demobank", "select count(*) from mt_streams"));
        await probe.WaitForJournalAsync("demobank", first.Id.Value);
        Assert.Equal(1, await probe.CountAsync("accounts-demobank", "mt_streams", first.Id.Value));
        Assert.Equal(1, await probe.CountAsync("accounts-demobank", "mt_events", first.Id.Value));
        Assert.Equal(1, await probe.CountAsync("finance-demobank", "mt_streams", first.Id.Value));
        Assert.Equal(1, await probe.CountAsync("finance-demobank", "mt_events", first.Id.Value));
    }

    [Fact]
    public async Task SameKeyWithDifferentBodyConflictsWithoutAnyBusinessWrites()
    {
        await using var probe = new DurabilityProbe(fixture);
        var token = await DemoIdentity.Load().GetAccessTokenAsync(fixture.Keycloak, "teller1");
        var key = Guid.NewGuid().ToString("N");
        var first = await probe.OpenAsync(token, key);
        Assert.Equal(HttpStatusCode.Created, first.Status);
        Assert.NotNull(first.Id);
        await probe.WaitForJournalAsync("demobank", first.Id.Value);
        var accountsBefore = await probe.ScalarAsync("accounts-demobank", "select count(*) from mt_events");
        var financeBefore = await probe.ScalarAsync("finance-demobank", "select count(*) from mt_events");
        var conflict = await probe.OpenAsync(token, key, 24m);
        Assert.Equal(HttpStatusCode.Conflict, conflict.Status);
        Assert.Equal(accountsBefore, await probe.ScalarAsync("accounts-demobank", "select count(*) from mt_events"));
        Assert.Equal(financeBefore, await probe.ScalarAsync("finance-demobank", "select count(*) from mt_events"));
        var replay = await probe.OpenAsync(token, key);
        Assert.Equal(HttpStatusCode.Created, replay.Status);
        Assert.Equal(first.Body, replay.Body);
    }

    [Fact]
    public async Task SameIdempotencyKeyIsIndependentForEachAuthenticatedTenant()
    {
        await using var probe = new DurabilityProbe(fixture);
        var key = Guid.NewGuid().ToString("N");
        var demoToken = await DemoIdentity.Load().GetAccessTokenAsync(fixture.Keycloak, "teller1");
        var harborToken = await DemoIdentity.Load("harborcu").GetAccessTokenAsync(fixture.Keycloak, "teller2");
        var demo = await probe.OpenAsync(demoToken, key, 25m);
        var harbor = await probe.OpenAsync(harborToken, key, 26m);
        Assert.Equal(HttpStatusCode.Created, demo.Status);
        Assert.Equal(HttpStatusCode.Created, harbor.Status);
        Assert.NotNull(demo.Id);
        Assert.NotNull(harbor.Id);
        Assert.NotEqual(demo.Id, harbor.Id);
        foreach (var (tenant, token, opened, otherId, amount) in new[]
        {
            ("demobank", demoToken, demo, harbor.Id.Value, 25m),
            ("harborcu", harborToken, harbor, demo.Id.Value, 26m)
        })
        {
            var repeated = await probe.OpenAsync(token, key, amount);
            Assert.Equal(HttpStatusCode.Created, repeated.Status);
            Assert.Equal(opened.Body, repeated.Body);
            await probe.WaitForJournalAsync(tenant, opened.Id!.Value);
            foreach (var context in new[] { "accounts", "finance" })
            {
                Assert.Equal(1, await probe.CountAsync($"{context}-{tenant}", "mt_events", opened.Id.Value));
                Assert.Equal(0, await probe.CountAsync($"{context}-{tenant}", "mt_events", otherId));
            }
        }
    }
}
