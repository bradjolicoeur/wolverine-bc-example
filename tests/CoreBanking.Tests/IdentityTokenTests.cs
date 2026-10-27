using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class IdentityTokenTests(AspireFixture fixture)
{
    [Theory]
    [InlineData("demobank", "unknown-issuer")]
    [InlineData("demobank", "wrong-audience")]
    [InlineData("demobank", "expired")]
    [InlineData("demobank", "claim-tenant-mismatch")]
    [InlineData("harborcu", "unknown-issuer")]
    [InlineData("harborcu", "wrong-audience")]
    [InlineData("harborcu", "expired")]
    [InlineData("harborcu", "claim-tenant-mismatch")]
    public async Task InvalidTokenCannotReadOrWriteEitherBank(string tenant, string failure)
    {
        var probe = new IdentityProbe(fixture);
        var token = failure switch
        {
            "unknown-issuer" => UnknownIssuerToken(tenant),
            "wrong-audience" => await probe.TokenAsync(tenant, "teller", "core-banking-wrong-audience"),
            "expired" => await probe.TokenAsync(tenant, "teller", "core-banking-short-lived"),
            _ => await probe.TokenAsync(tenant, "teller", "core-banking-mismatched")
        };
        using var claims = IdentityProbe.Claims(token);
        if (failure != "unknown-issuer")
            Assert.Equal($"http://localhost:18080/realms/{tenant}", claims.RootElement.GetProperty("iss").GetString());
        if (failure == "wrong-audience")
        {
            var audience = claims.RootElement.GetProperty("aud");
            Assert.False(audience.ValueKind == System.Text.Json.JsonValueKind.Array
                ? audience.EnumerateArray().Any(value => value.GetString() == "core-banking-api")
                : audience.GetString() == "core-banking-api");
        }
        if (failure == "claim-tenant-mismatch")
            Assert.NotEqual(tenant, claims.RootElement.GetProperty("tenant_id").GetString());
        if (failure == "expired")
        {
            var expiry = DateTimeOffset.FromUnixTimeSeconds(claims.RootElement.GetProperty("exp").GetInt64());
            Assert.True(expiry - DateTimeOffset.UtcNow < TimeSpan.FromSeconds(5),
                "The signed expiry fixture must use a short token lifetime, not a long-running sleep.");
            var delay = expiry.AddSeconds(1) - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, TestContext.Current.CancellationToken);
            Assert.True(DateTimeOffset.UtcNow > expiry);
        }
        await probe.AssertDeniedWithoutWritesAsync(async () =>
        {
            foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post })
            {
                var path = $"/api/tenants/{tenant}/accounts" + (method == HttpMethod.Get ? $"/{Guid.NewGuid()}" : "");
                using var response = await probe.SendAsync(method, path, token,
                    method == HttpMethod.Post ? new { openingAmount = 11m, currency = "USD" } : null);
                Assert.Equal(failure == "claim-tenant-mismatch" ? HttpStatusCode.Forbidden : HttpStatusCode.Unauthorized,
                    response.StatusCode);
            }
        });
    }

    [Theory]
    [InlineData("demobank", "harborcu")]
    [InlineData("harborcu", "demobank")]
    public async Task ValidRealmTokenCannotUseOtherBanksReadOrWriteRoutes(string tenant, string other)
    {
        var probe = new IdentityProbe(fixture);
        var token = await probe.TokenAsync(tenant, "teller");
        await probe.AssertDeniedWithoutWritesAsync(async () =>
        {
            using var ownBank = await probe.SendAsync(HttpMethod.Get,
                $"/api/tenants/{tenant}/accounts/{Guid.NewGuid()}", token);
            Assert.Equal(HttpStatusCode.NotFound, ownBank.StatusCode);

            using var read = await probe.SendAsync(HttpMethod.Get, $"/api/tenants/{other}/accounts/{Guid.NewGuid()}", token);
            Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
            using var write = await probe.SendAsync(HttpMethod.Post, $"/api/tenants/{other}/accounts", token,
                new { openingAmount = 11m, currency = "USD" });
            Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        });
    }

    private static string UnknownIssuerToken(string tenant)
    {
        using var rsa = RSA.Create(2048);
        var token = new JwtSecurityToken(
            issuer: $"http://localhost:18080/realms/unregistered-{tenant}", audience: "core-banking-api",
            claims: [new Claim("sub", "synthetic-untrusted-subject"), new Claim("tenant_id", tenant), new Claim("roles", "teller")],
            notBefore: DateTime.UtcNow.AddMinutes(-1), expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(new RsaSecurityKey(rsa), SecurityAlgorithms.RsaSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
