using System.Text.Json;
using CoreBanking.ServiceDefaults;

namespace CoreBanking.Products.Service.Identity;

public sealed class BankRealmReadiness(BankTenantRegistry tenants, IHttpClientFactory clients) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var client = clients.CreateClient("bank-realm-discovery");
        foreach (var bank in tenants.All)
        {
            using var response = await client.GetAsync($"{bank.Issuer}/.well-known/openid-configuration", cancellationToken);
            response.EnsureSuccessStatusCode();
            using var discovery = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken),
                cancellationToken: cancellationToken);
            if (discovery.RootElement.GetProperty("issuer").GetString() != bank.Issuer)
                throw new InvalidOperationException($"Discovery issuer does not match provisioned bank {bank.TenantId}.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
