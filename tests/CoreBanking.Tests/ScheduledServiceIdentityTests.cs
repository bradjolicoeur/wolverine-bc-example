using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class ScheduledServiceIdentityTests(AspireFixture fixture)
{
    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task ScheduledEodIsAcceptedAndAuditedAsServiceDistinctFromInitiatingUser(string tenant)
    {
        var probe = new IdentityProbe(fixture);
        var ops = await probe.TokenAsync(tenant, "ops");
        using var claims = IdentityProbe.Claims(ops);
        var subject = claims.RootElement.GetProperty("sub").GetString();
        var issuer = claims.RootElement.GetProperty("iss").GetString();
        var username = claims.RootElement.GetProperty("preferred_username").GetString();
        var serviceToken = await DemoIdentity.Load(tenant).GetServiceTokenAsync(fixture.Keycloak, "finance-jobs");
        using var serviceClaims = IdentityProbe.Claims(serviceToken);
        Assert.Equal("finance-jobs", serviceClaims.RootElement.GetProperty("azp").GetString());
        Assert.Equal(tenant, serviceClaims.RootElement.GetProperty("tenant_id").GetString());
        Assert.Equal(issuer, serviceClaims.RootElement.GetProperty("iss").GetString());
        Assert.NotEqual(subject, serviceClaims.RootElement.GetProperty("sub").GetString());

        using var accepted = await probe.SendFinanceAsync(HttpMethod.Post, "/api/ops/eod", ops, new { tenantId = tenant });
        await IdentityProbe.AssertStatusAsync(HttpStatusCode.Accepted, accepted);
        using var result = await accepted.Content.ReadFromJsonAsync<JsonDocument>(TestContext.Current.CancellationToken);
        var id = result!.RootElement.GetProperty("jobId").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal(tenant, result.RootElement.GetProperty("tenantId").GetString());
        Assert.True(result.RootElement.GetProperty("accepted").GetBoolean());

        string? row = null;
        await DurabilityProbe.UntilAsync(async () =>
        {
            row = await probe.ScalarAsync($"finance-{tenant}",
                "select to_jsonb(e)::text from mt_events e where stream_id = @id", id) as string;
            return row is not null;
        }, "Committed EOD service-originated audit event");
        using var stored = JsonDocument.Parse(row!);
        var audit = stored.RootElement;
        Assert.Equal("finance-jobs", audit.GetProperty("user_name").GetString());
        var headers = audit.GetProperty("headers");
        foreach (var (name, expected) in new[]
        {
            ("actor_kind", "service"), ("service_actor_id", "finance-jobs"),
            ("service_subject_id", serviceClaims.RootElement.GetProperty("sub").GetString()),
            ("service_issuer", issuer), ("tenant_id", tenant),
            ("initiator_actor", username), ("initiator_actor_id", subject), ("initiator_issuer", issuer)
        }) Assert.Equal(expected, headers.GetProperty(name).GetString());
        Assert.NotEqual(username, audit.GetProperty("user_name").GetString());
        Assert.False(string.IsNullOrWhiteSpace(audit.GetProperty("correlation_id").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(audit.GetProperty("causation_id").GetString()));
        Assert.False(row!.Contains(ops, StringComparison.Ordinal), "Human bearer credential leaked to EOD audit.");
        Assert.False(row.Contains(serviceToken, StringComparison.Ordinal), "Service bearer credential leaked to EOD audit.");
        Assert.False(System.Text.RegularExpressions.Regex.IsMatch(row,
            @"eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+"),
            "A bearer credential was persisted in the service audit.");
        Assert.Equal(1L, (long)(await probe.ScalarAsync($"finance-{tenant}",
            "select count(*) from mt_events where stream_id = @id", id))!);
        var other = tenant == "demobank" ? "harborcu" : "demobank";
        Assert.Equal(0L, (long)(await probe.ScalarAsync($"finance-{other}",
            "select count(*) from mt_events where stream_id = @id", id))!);
        foreach (var bank in new[] { tenant, other })
            Assert.Equal(0L, (long)(await probe.ScalarAsync($"accounts-{bank}",
                "select count(*) from mt_events where stream_id = @id", id))!);
        using var read = await probe.SendFinanceAsync(HttpMethod.Get, $"/api/ops/eod/{id}", ops);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);

        await probe.AssertDeniedWithoutWritesAsync(async () =>
        {
            var foreignOps = await probe.TokenAsync(other, "ops");
            using var foreignRead = await probe.SendFinanceAsync(HttpMethod.Get, $"/api/ops/eod/{id}", foreignOps);
            Assert.Equal(HttpStatusCode.NotFound, foreignRead.StatusCode);
            foreach (var role in new[] { "customer", "teller", "customer-service", "auditor" })
            {
                var token = await probe.TokenAsync(tenant, role);
                using var denied = await probe.SendFinanceAsync(HttpMethod.Get, $"/api/ops/eod/{id}", token);
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            }
        });
    }
}
