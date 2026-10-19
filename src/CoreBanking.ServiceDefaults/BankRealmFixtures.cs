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
            foreach (var clientId in new[] { "core-banking-api", bank.ServiceClientId })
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
                    (clientId == bank.ServiceClientId && !client.GetProperty("serviceAccountsEnabled").GetBoolean()))
                    throw new InvalidOperationException($"Realm client is not provisioned for bank {bank.TenantId}.");
            }
        }
    }
}
