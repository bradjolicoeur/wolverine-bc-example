using CoreBanking.ServiceDefaults;

namespace CoreBanking.Accruals.Service.Identity;

public sealed class BankRealmReadiness(
    IHttpClientFactory clients,
    BankTenantRegistry tenants,
    ILogger<BankRealmReadiness> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var client = clients.CreateClient();
        foreach (var tenant in tenants.All)
        {
            var ready = false;
            while (!stoppingToken.IsCancellationRequested && !ready)
            {
                try
                {
                    using var response = await client.GetAsync(
                        $"{tenant.Issuer}/.well-known/openid-configuration", stoppingToken);
                    ready = response.IsSuccessStatusCode;
                }
                catch (HttpRequestException) { }
                if (!ready) await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
            if (ready) logger.LogInformation("Bank realm {Realm} is ready for accruals", tenant.Realm);
        }
    }
}
