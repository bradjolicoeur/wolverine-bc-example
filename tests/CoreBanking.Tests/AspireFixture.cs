using Aspire.Hosting;
using Aspire.Hosting.Testing;
using Xunit;

namespace CoreBanking.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AspireCollection : ICollectionFixture<AspireFixture>
{
    public const string Name = "Aspire integration";
}

public sealed class AspireFixture : IAsyncLifetime
{
    private DistributedApplication? _application;

    public HttpClient Accounts { get; private set; } = null!;
    public HttpClient Products { get; private set; } = null!;
    public HttpClient Party { get; private set; } = null!;
    public HttpClient Finance { get; private set; } = null!;
    public HttpClient Keycloak { get; private set; } = null!;
    public HttpClient CritterWatch { get; private set; } = null!;
    public DistributedApplication Application => _application!;

    public async ValueTask InitializeAsync()
    {
        var appHost = await DistributedApplicationTestingBuilder.CreateAsync<Projects.CoreBanking_AppHost>(["DcpPublisher:RandomizePorts=false"]);
        _application = await appHost.BuildAsync();
        await _application.StartAsync();
        Accounts = _application.CreateHttpClient("accounts-api");
        Products = _application.CreateHttpClient("products-service");
        Party = _application.CreateHttpClient("party-api");
        Finance = _application.CreateHttpClient("finance-service");
        Keycloak = _application.CreateHttpClient("keycloak");
        CritterWatch = _application.CreateHttpClient("critterwatch-console");
        await WaitForHttpAsync(Accounts, "/health");
        await WaitForHttpAsync(Products, "/health");
        await WaitForHttpAsync(Party, "/health");
        await WaitForHttpAsync(Finance, "/health");
        await WaitForHttpAsync(Keycloak, "/realms/demobank/.well-known/openid-configuration");
        await WaitForHttpAsync(CritterWatch, "/");
    }

    public async ValueTask DisposeAsync()
    {
        Accounts?.Dispose();
        Products?.Dispose();
        Party?.Dispose();
        Finance?.Dispose();
        Keycloak?.Dispose();
        CritterWatch?.Dispose();
        if (_application is not null)
        {
            await _application.DisposeAsync();
        }
    }

    public ValueTask<string?> GetConnectionStringAsync(string resourceName) =>
        _application!.GetConnectionStringAsync(resourceName);

    private static async Task WaitForHttpAsync(HttpClient client, string path)
    {
        var deadline = DateTimeOffset.UtcNow.AddMinutes(3);
        Exception? lastFailure = null;

        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                using var response = await client.GetAsync(path);
                if (response.IsSuccessStatusCode)
                {
                    return;
                }

                lastFailure = new HttpRequestException($"Endpoint returned {(int)response.StatusCode}.");
            }
            catch (HttpRequestException exception)
            {
                lastFailure = exception;
            }

            await Task.Delay(TimeSpan.FromSeconds(2));
        }

        throw new TimeoutException($"Timed out waiting for {client.BaseAddress}{path}.", lastFailure);
    }
}
