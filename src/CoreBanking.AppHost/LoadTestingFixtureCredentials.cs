using System.Text.Json;

namespace CoreBanking.AppHost;

public static class LoadTestingFixtureCredentials
{
    public static string ReadPassword(string root, string tenant, string role)
    {
        ValidateIdentity(tenant, role);
        try
        {
            // Same disposable realm-import source used by scripts/demo/portal_history.py.
            return ParsePassword(File.ReadAllText(Path.Combine(root, "realms", $"{tenant}-realm.json")), tenant, role);
        }
        catch (Exception)
        {
            throw new InvalidOperationException("Load-test fixture credential unavailable; check the selected local realm import or configure the loadtest password secret parameters.");
        }
    }

    public static string ParsePassword(string json, string tenant, string role)
    {
        ValidateIdentity(tenant, role);
        try
        {
            using var document = JsonDocument.Parse(json);
            var realm = document.RootElement;
            if (realm.GetProperty("realm").GetString() != tenant || !realm.GetProperty("enabled").GetBoolean())
                throw new InvalidOperationException();
            var username = $"{role}{(tenant == "demobank" ? 1 : 2)}";
            var user = realm.GetProperty("users").EnumerateArray()
                .Single(x => x.GetProperty("username").GetString() == username);
            if (!user.GetProperty("enabled").GetBoolean() ||
                !user.GetProperty("realmRoles").EnumerateArray().Any(x => x.GetString() == role))
                throw new InvalidOperationException();
            var credential = user.GetProperty("credentials").EnumerateArray()
                .Single(x => x.GetProperty("type").GetString() == "password");
            var password = credential.GetProperty("value").GetString();
            if (string.IsNullOrWhiteSpace(password) ||
                (credential.TryGetProperty("temporary", out var temporary) && temporary.GetBoolean()))
                throw new InvalidOperationException();
            return password;
        }
        catch (Exception)
        {
            throw new InvalidOperationException("Load-test fixture must contain an enabled provisioned identity with a non-temporary password.");
        }
    }

    static void ValidateIdentity(string tenant, string role)
    {
        if (tenant is not ("demobank" or "harborcu") || role is not ("teller" or "ops"))
            throw new InvalidOperationException("Load-test credentials require a provisioned local tenant and staff role.");
    }
}
