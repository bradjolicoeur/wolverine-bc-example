using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class PlatformSmokeTests(AspireFixture fixture)
{
    [Fact]
    public async Task KeycloakDiscoveryIssuerMatchesTheRealmIssuer()
    {
        using var response = await fixture.Keycloak.GetAsync("/realms/demobank/.well-known/openid-configuration", TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        using var discovery = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("http://localhost:18080/realms/demobank", discovery.RootElement.GetProperty("issuer").GetString());
    }

    [Fact]
    public async Task AccountsHealthIsReady()
    {
        using var response = await fixture.Accounts.GetAsync("/health", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task PingRequiresAuthenticationAndAcceptsSeededTeller()
    {
        using var anonymousResponse = await fixture.Accounts.GetAsync("/ping", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);

        var identity = DemoIdentity.Load();
        var token = await identity.GetAccessTokenAsync(fixture.Keycloak, "teller1");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/ping");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var authenticatedResponse = await fixture.Accounts.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, authenticatedResponse.StatusCode);

        var parts = token.Split('.');
        Assert.Equal(3, parts.Length);
        parts[2] = (parts[2][0] == 'A' ? "B" : "A") + parts[2][1..];
        using var tamperedRequest = new HttpRequestMessage(HttpMethod.Get, "/ping");
        tamperedRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", string.Join('.', parts));
        using var tamperedResponse = await fixture.Accounts.SendAsync(tamperedRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, tamperedResponse.StatusCode);
    }

    [Fact]
    public async Task CritterWatchConsoleRespondsWithoutCommercialLicense()
    {
        using var response = await fixture.CritterWatch.GetAsync("/", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
