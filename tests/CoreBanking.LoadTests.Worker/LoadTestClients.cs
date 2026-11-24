using System.Net;
using System.Net.Http.Headers;

namespace CoreBanking.LoadTests.Worker;

public sealed class LoadTestClients : IDisposable
{
    public HttpClient Accounts { get; }
    public HttpClient Finance { get; }

    public LoadTestClients(LoadTestingOptions options)
        : this(CreateClient(options.AccountsBaseAddress), CreateClient(options.FinanceBaseAddress))
    {
    }

    public LoadTestClients(HttpClient accounts, HttpClient finance)
    {
        Accounts = accounts;
        Finance = finance;
    }

    public void Dispose()
    {
        Accounts.Dispose();
        Finance.Dispose();
    }

    private static HttpClient CreateClient(Uri address)
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(3),
            MaxConnectionsPerServer = LoadTestingOptions.MaximumConcurrency * 2,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        })
        {
            BaseAddress = address,
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }
}
