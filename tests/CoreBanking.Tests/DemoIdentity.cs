using System.Net.Http.Json;
using System.Text.Json;

namespace CoreBanking.Tests;

internal sealed class DemoIdentity
{
    private readonly JsonDocument _realm;

    private DemoIdentity(JsonDocument realm)
    {
        _realm = realm;
    }

    public static DemoIdentity Load(string realm = "demobank")
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"{realm}-realm.json");
        return new DemoIdentity(JsonDocument.Parse(File.ReadAllText(path)));
    }

    public string Realm => _realm.RootElement.GetProperty("realm").GetString()!;

    public async Task<string> GetAccessTokenAsync(HttpClient keycloak, string username, string clientId = "core-banking-api")
    {
        var user = _realm.RootElement.GetProperty("users").EnumerateArray()
            .Single(candidate => candidate.GetProperty("username").GetString() == username);
        var password = user.GetProperty("credentials").EnumerateArray()
            .Single(credential => credential.GetProperty("type").GetString() == "password")
            .GetProperty("value").GetString()!;
        var client = _realm.RootElement.GetProperty("clients").EnumerateArray()
            .Single(candidate => candidate.GetProperty("clientId").GetString() == clientId);

        using var response = await keycloak.PostAsync(
            $"/realms/{Realm}/protocol/openid-connect/token",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "password",
                ["client_id"] = client.GetProperty("clientId").GetString()!,
                ["username"] = username,
                ["password"] = password
            }));
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Keycloak token request for fixture user '{username}' failed with {(int)response.StatusCode}.");
        }

        using var payload = await response.Content.ReadFromJsonAsync<JsonDocument>()
            ?? throw new InvalidOperationException("Keycloak returned an empty token response.");
        return payload.RootElement.GetProperty("access_token").GetString()!;
    }

    public async Task<string> GetServiceTokenAsync(HttpClient keycloak, string clientId)
    {
        var client = _realm.RootElement.GetProperty("clients").EnumerateArray()
            .Single(candidate => candidate.GetProperty("clientId").GetString() == clientId);
        using var response = await keycloak.PostAsync(
            $"/realms/{Realm}/protocol/openid-connect/token",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = clientId,
                ["client_secret"] = client.GetProperty("secret").GetString()!,
                ["scope"] = "openid"
            }), Xunit.TestContext.Current.CancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Keycloak service token request for fixture client '{clientId}' failed with {(int)response.StatusCode}.");
        using var payload = await response.Content.ReadFromJsonAsync<JsonDocument>(Xunit.TestContext.Current.CancellationToken)
            ?? throw new InvalidOperationException("Keycloak returned an empty service token response.");
        return payload.RootElement.GetProperty("access_token").GetString()!;
    }
}
