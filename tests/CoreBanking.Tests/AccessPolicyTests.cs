using System.Net;
using System.Net.Http.Headers;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class AccessPolicyTests(AspireFixture fixture)
{
    [Theory]
    [InlineData("demobank", "customer")]
    [InlineData("demobank", "teller")]
    [InlineData("demobank", "customer-service")]
    [InlineData("demobank", "ops")]
    [InlineData("demobank", "auditor")]
    [InlineData("harborcu", "customer")]
    [InlineData("harborcu", "teller")]
    [InlineData("harborcu", "customer-service")]
    [InlineData("harborcu", "ops")]
    [InlineData("harborcu", "auditor")]
    public async Task BankRolesEnforceOwnershipReadOnlyLimitsAndCrossBankDenial(string tenant, string role)
    {
        var probe = new IdentityProbe(fixture);
        var teller = await probe.TokenAsync(tenant, "teller");
        var customer = await probe.TokenAsync(tenant, "customer");
        using var claims = IdentityProbe.Claims(customer);
        var party = claims.RootElement.GetProperty("party_id").GetString();
        Assert.False(string.IsNullOrWhiteSpace(party));
        var own = await probe.OpenAsync(tenant, teller, new { openingAmount = 19m, currency = "USD", partyId = party });
        var otherCustomer = await probe.OpenAsync(tenant, teller,
            new { openingAmount = 23m, currency = "USD", partyId = $"{tenant}-another-customer" });
        var token = role == "customer" ? customer : await probe.TokenAsync(tenant, role);
        var otherBank = tenant == "demobank" ? "harborcu" : "demobank";

        await probe.AssertDeniedWithoutWritesAsync(async () =>
        {
            foreach (var prefix in new[] { "/api/accounts", $"/api/tenants/{tenant}/accounts" })
            {
                using var ownResponse = await probe.SendAsync(HttpMethod.Get, $"{prefix}/{own}", token);
                Assert.Equal(HttpStatusCode.OK, ownResponse.StatusCode);
                using var otherResponse = await probe.SendAsync(HttpMethod.Get, $"{prefix}/{otherCustomer}", token);
                Assert.Equal(role == "customer" ? HttpStatusCode.NotFound : HttpStatusCode.OK, otherResponse.StatusCode);
                if (role == "customer")
                    Assert.DoesNotContain(otherCustomer.ToString(),
                        await otherResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            }
            using var crossRead = await probe.SendAsync(HttpMethod.Get,
                $"/api/tenants/{otherBank}/accounts/{own}", token);
            Assert.Equal(HttpStatusCode.Forbidden, crossRead.StatusCode);
            using var crossWrite = await probe.SendAsync(HttpMethod.Post,
                $"/api/tenants/{otherBank}/accounts", token, new { openingAmount = 9m, currency = "USD" });
            Assert.Equal(HttpStatusCode.Forbidden, crossWrite.StatusCode);

            if (role != "teller")
                foreach (var path in new[] { "/api/accounts", $"/api/tenants/{tenant}/accounts" })
                {
                    using var write = await probe.SendAsync(HttpMethod.Post, path, token,
                        new { openingAmount = 9m, currency = "USD", partyId = party });
                    Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
                }
            using var crossEod = await probe.SendFinanceAsync(HttpMethod.Post, "/api/ops/eod", token, new { tenantId = otherBank });
            await IdentityProbe.AssertStatusAsync(HttpStatusCode.Forbidden, crossEod);
            if (role != "ops")
            {
                using var eod = await probe.SendFinanceAsync(HttpMethod.Post, "/api/ops/eod", token, new { tenantId = tenant });
                Assert.Equal(HttpStatusCode.Forbidden, eod.StatusCode);
            }
            using var diagnostic = new HttpRequestMessage(HttpMethod.Get,
                $"/diagnostics/tenants/{tenant}/journals/{own}");
            diagnostic.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var diagnosticResponse = await fixture.Finance.SendAsync(diagnostic, TestContext.Current.CancellationToken);
            Assert.Equal(role == "ops" ? HttpStatusCode.OK : HttpStatusCode.Forbidden, diagnosticResponse.StatusCode);
        });

        if (role == "teller")
        {
            var id = await probe.OpenAsync(tenant, token);
            Assert.NotEqual(Guid.Empty, id);
            Assert.Equal(1L, (long)(await probe.ScalarAsync($"accounts-{tenant}",
                "select count(*) from mt_events where stream_id = @id", id))!);
        }
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task AnonymousDiagnosticsAndOpsOperationsAreDeniedWithoutWrites(string tenant)
    {
        var probe = new IdentityProbe(fixture);
        var teller = await probe.TokenAsync(tenant, "teller");
        var accountId = await probe.OpenAsync(tenant, teller);
        await probe.AssertDeniedWithoutWritesAsync(async () =>
        {
            using var diagnostic = await fixture.Finance.GetAsync(
                $"/diagnostics/tenants/{tenant}/journals/{accountId}", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, diagnostic.StatusCode);
            using var body = System.Net.Http.Json.JsonContent.Create(new { tenantId = tenant });
            using var eod = await fixture.Finance.PostAsync("/api/ops/eod", body, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, eod.StatusCode);
            using var read = await fixture.Finance.GetAsync($"/api/ops/eod/{Guid.NewGuid()}", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);
        });
    }
}
