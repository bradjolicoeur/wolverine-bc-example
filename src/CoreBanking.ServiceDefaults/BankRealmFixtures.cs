using System.Text.Json;

namespace CoreBanking.ServiceDefaults;

public static class BankRealmFixtures
{
    public static void Validate(string directory, BankTenantRegistry tenants)
    {
        foreach (var bank in tenants.All)
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, $"{bank.Realm}-realm.json")));
            var realm = document.RootElement;
            if (realm.GetProperty("realm").GetString() != bank.Realm || !realm.GetProperty("enabled").GetBoolean())
                throw new InvalidOperationException($"Realm fixture does not match provisioned bank {bank.TenantId}.");
            foreach (var clientId in new[] { "core-banking-api", bank.ServiceClientId, "accounts-service", "core-banking-browser", "core-banking-portal", "core-banking-short-lived" })
            {
                var client = realm.GetProperty("clients").EnumerateArray()
                    .Single(x => x.GetProperty("clientId").GetString() == clientId);
                var tenantMapper = client.GetProperty("protocolMappers").EnumerateArray()
                    .Single(x => x.GetProperty("name").GetString() == "bank-tenant");
                var audienceMapper = client.GetProperty("protocolMappers").EnumerateArray()
                    .Single(x => x.GetProperty("name").GetString() == "api-audience");
                if (!client.GetProperty("enabled").GetBoolean() ||
                    tenantMapper.GetProperty("config").GetProperty("claim.value").GetString() != bank.TenantId ||
                    audienceMapper.GetProperty("config").GetProperty("included.client.audience").GetString() != "core-banking-api" ||
                    ((clientId == bank.ServiceClientId || clientId == "accounts-service") &&
                     !client.GetProperty("serviceAccountsEnabled").GetBoolean()))
                    throw new InvalidOperationException($"Realm client is not provisioned for bank {bank.TenantId}.");
            }

            foreach (var role in new[] { "customer", "teller", "customer-service", "ops", "auditor" })
            {
                var user = realm.GetProperty("users").EnumerateArray().Single(x =>
                    !x.TryGetProperty("serviceAccountClientId", out _) &&
                    x.GetProperty("realmRoles").EnumerateArray().Any(value => value.GetString() == role));
                if (!user.GetProperty("enabled").GetBoolean() ||
                    (role == "customer" && string.IsNullOrWhiteSpace(user.GetProperty("attributes")
                        .GetProperty("party_id")[0].GetString())))
                    throw new InvalidOperationException($"Realm role {role} has no usable fixture for {bank.TenantId}.");
            }

            var opsUsername = bank.TenantId switch
            {
                BankTenantRegistry.DemoBank => "ops1",
                BankTenantRegistry.HarborCreditUnion => "ops2",
                _ => throw new InvalidOperationException($"No product manager fixture for {bank.TenantId}.")
            };
            var opsUser = realm.GetProperty("users").EnumerateArray()
                .Single(x => x.GetProperty("username").GetString() == opsUsername);
            if (!opsUser.GetProperty("enabled").GetBoolean() ||
                !opsUser.GetProperty("realmRoles").EnumerateArray().Any(value => value.GetString() == "ops"))
                throw new InvalidOperationException($"No enabled product-manager role fixture for {bank.TenantId}.");

            var (customerName, partyId) = bank.TenantId switch
            {
                BankTenantRegistry.DemoBank => ("customer1", "11111111-1111-1111-1111-111111111111"),
                BankTenantRegistry.HarborCreditUnion => ("customer2", "22222222-2222-2222-2222-222222222222"),
                _ => throw new InvalidOperationException($"No synthetic customer fixture for {bank.TenantId}.")
            };
            var customer = realm.GetProperty("users").EnumerateArray()
                .Single(x => x.GetProperty("username").GetString() == customerName);
            if (customer.GetProperty("attributes").GetProperty("party_id")[0].GetString() != partyId)
                throw new InvalidOperationException($"Customer ownership fixture does not match synthetic Party id for {bank.TenantId}.");

            var browser = realm.GetProperty("clients").EnumerateArray()
                .Single(x => x.GetProperty("clientId").GetString() == "core-banking-browser");
            if (!browser.GetProperty("publicClient").GetBoolean() ||
                !browser.GetProperty("standardFlowEnabled").GetBoolean() ||
                browser.GetProperty("directAccessGrantsEnabled").GetBoolean() ||
                browser.GetProperty("attributes").GetProperty("pkce.code.challenge.method").GetString() != "S256")
                throw new InvalidOperationException($"Browser fixture must require authorization code with PKCE for {bank.TenantId}.");

            var portal = realm.GetProperty("clients").EnumerateArray()
                .Single(x => x.GetProperty("clientId").GetString() == "core-banking-portal");
            var callback = $"http://localhost:18088/signin-oidc/{bank.Realm}";
            var logoutCallback = $"http://localhost:18088/signout-callback/{bank.Realm}";
            var portalTenantMapper = portal.GetProperty("protocolMappers").EnumerateArray()
                .Single(x => x.GetProperty("name").GetString() == "bank-tenant");
            var portalRolesMapper = portal.GetProperty("protocolMappers").EnumerateArray()
                .Single(x => x.GetProperty("name").GetString() == "bank-roles");
            if (!portal.GetProperty("publicClient").GetBoolean() ||
                !portal.GetProperty("standardFlowEnabled").GetBoolean() ||
                portal.GetProperty("directAccessGrantsEnabled").GetBoolean() ||
                portal.GetProperty("attributes").GetProperty("pkce.code.challenge.method").GetString() != "S256" ||
                !portal.GetProperty("redirectUris").EnumerateArray().Any(uri => uri.GetString() == callback) ||
                portal.GetProperty("attributes").GetProperty("post.logout.redirect.uris").GetString() != logoutCallback ||
                portalTenantMapper.GetProperty("config").GetProperty("claim.value").GetString() != bank.TenantId ||
                portalTenantMapper.GetProperty("config").GetProperty("id.token.claim").GetString() != "true" ||
                portalRolesMapper.GetProperty("config").GetProperty("id.token.claim").GetString() != "true")
                throw new InvalidOperationException($"Portal fixture is not configured for validated staff OIDC and callbacks for {bank.TenantId}.");
        }
    }
}
