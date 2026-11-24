using System.Net;

namespace CoreBanking.DemoFixtures;

public static class LoadTestTokenAcquisition
{
    public static HttpClient CreateClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseProxy = false
    }) { Timeout = Timeout.InfiniteTimeSpan };

    public static Func<string, (string Username, string Password)> LocalIdentities(
        string tenant, Func<string, string?> environment)
    {
        LoadTestTokenFiles.RequireTenant(tenant);
        var identities = new Dictionary<string, (string, string)>();
        foreach (var role in new[] { "teller", "operations" })
        {
            var variable = $"LOADTEST_{role.ToUpperInvariant()}_PASSWORD";
            var password = environment(variable);
            if (string.IsNullOrWhiteSpace(password))
                throw new InvalidOperationException($"Noninteractive refresh requires {variable}; configure the AppHost secret parameter.");
            identities[role] = ($"{(role == "operations" ? "ops" : role)}{(tenant == "demobank" ? 1 : 2)}", password);
        }
        return role => identities[role];
    }

    public static async Task RefreshAsync(HttpClient http, string path, string tenant, string root,
        Func<string, (string Username, string Password)> identity, int minimumLifetimeSeconds = 5,
        TimeSpan? requestTimeout = null, CancellationToken cancellationToken = default)
    {
        LoadTestTokenFiles.RequireTenant(tenant);
        LoadTestTokenFiles.PrepareDirectory(path, root);
        var tokens = new Dictionary<string, string>();
        foreach (var (role, name) in new[] { ("teller", "Teller"), ("operations", "Operations") })
        {
            var (username, password) = identity(role);
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
                throw new InvalidOperationException("Both username and password are required.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(requestTimeout ?? TimeSpan.FromSeconds(10));
            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"http://localhost:18080/realms/{tenant}/protocol/openid-connect/token")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "password", ["client_id"] = "core-banking-api",
                    ["username"] = username, ["password"] = password
                })
            };
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.StatusCode != HttpStatusCode.OK)
                throw new InvalidOperationException("Token request failed; verify the local realm and credentials.");
            await using var body = await response.Content.ReadAsStreamAsync(deadline.Token);
            var bytes = new byte[40001];
            var count = await body.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, deadline.Token);
            if (count > 40000) throw new InvalidOperationException("The local identity provider returned an invalid token response.");
            using var json = LoadTestTokenFiles.StrictJson(bytes.AsMemory(0, count));
            var token = json.RootElement.GetProperty("access_token").GetString();
            if (string.IsNullOrEmpty(token))
                throw new InvalidOperationException("The local identity provider did not return an access token.");
            tokens[name] = token;
        }
        cancellationToken.ThrowIfCancellationRequested();
        LoadTestTokenFiles.Write(path, tokens, tenant, root, minimumLifetimeSeconds);
    }
}
