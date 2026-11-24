using System.Globalization;
using System.Text.Json;
using CoreBanking.DemoFixtures;

namespace CoreBanking.LoadTests.Controller;

internal sealed record LoadTestLaunchSettings(
    string Tenant, string RepositoryRoot, string TokenFilePath, string SeedSet, int WorkerCount)
{
    public SeedInputs ReadSeed()
    {
        var path = Path.Combine(RepositoryRoot, "artifacts", "load-tests", $"seed-{Tenant}-{SeedSet}.json");
        using var file = File.OpenRead(path);
        var buffer = new byte[2_000_001];
        var length = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (length == buffer.Length) throw new InvalidDataException();
        using var json = LoadTestTokenFiles.StrictJson(buffer.AsMemory(0, length));
        var config = json.RootElement.GetProperty("config");
        var ready = json.RootElement.GetProperty("ready");
        var date = ready.GetProperty("businessDate").GetString();
        var accounts = ready.GetProperty("accountIds").GetString()!.Split(',');
        if (config.GetProperty("version").GetString() != "dframe-seed-v1" ||
            config.GetProperty("tenantId").GetString() != Tenant ||
            config.GetProperty("seedSet").GetString() != SeedSet ||
            config.GetProperty("businessDate").GetString() != date ||
            ready.GetProperty("tenantId").GetString() != Tenant ||
            !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ||
            day == default || day > DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,
                TimeZoneInfo.FindSystemTimeZoneById("America/New_York")).DateTime) ||
            accounts.Length is < 1 or > 32 || accounts.Length != config.GetProperty("accounts").GetInt32())
            throw new InvalidDataException();
        var ids = accounts.Select(account => Guid.ParseExact(account, "D")).ToArray();
        if (ids.Any(id => id == Guid.Empty) || ids.Distinct().Count() != ids.Length)
            throw new InvalidDataException();
        return new(date!, string.Join(",", ids));
    }
}

internal sealed record SeedInputs(string BusinessDate, string AccountIds);
internal sealed record LaunchRequest(string Ticket, string Workload, string Requests, string Concurrency, string Workers, string Amount);
internal sealed record BoundedRun(string Workload, int Requests, int Concurrency, int Workers, KeyValuePair<string, string?>[] Parameters);
internal sealed record LaunchResult(int StatusCode, string Message);

internal interface ILoadTestDispatch
{
    bool IsRunning { get; }
    int ConnectedWorkers { get; }
    bool HasWorkload(string name);
    bool Start(BoundedRun run);
}

internal sealed class LoadTestLauncher(LoadTestLaunchSettings settings, ILoadTestDispatch dispatcher,
    HttpClient identityClient, Func<string, string?> environment)
{
    internal const int MinimumTokenLifetimeSeconds = 120;
    internal const string Deposit = "Deposit to Finance (closed full journey)";
    internal const string Eod = "EOD audit job (closed persistence journey)";
    private readonly SemaphoreSlim launchLock = new(1, 1);
    private string ticket = NewTicket();
    public string Ticket => Volatile.Read(ref ticket);

    public async Task<LaunchResult> StartAsync(LaunchRequest input, CancellationToken cancellationToken)
    {
        if (!launchLock.Wait(0)) return new(409, "Another launch is checking credentials. No additional run started.");
        try
        {
            if (input.Ticket != Ticket)
                return new(409, "This form is stale or already submitted. Use the new form to start another run.");
            if (dispatcher.IsRunning) return new(409, "A DFrame run is already active.");
            var workload = input.Workload switch { "deposit" => Deposit, "eod" => Eod, _ => null };
            if (workload is null ||
                !TryBound(input.Requests, 10_000, out var requests) ||
                !TryBound(input.Concurrency, 32, out var concurrency) ||
                !TryBound(input.Workers, settings.WorkerCount, out var workers))
                return new(400, $"Select a workload, 1–10,000 requests, concurrency 1–32, and 1–{settings.WorkerCount} workers.");
            if (dispatcher.ConnectedWorkers < workers || !dispatcher.HasWorkload(workload))
                return new(409, "Requested DFrame workers are not ready. Check that loadtest-seed succeeded and the workers connected.");

            var parameters = new List<KeyValuePair<string, string?>> { new("tenantId", settings.Tenant) };
            if (workload == Deposit)
            {
                if (!decimal.TryParse(input.Amount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) ||
                    amount is < 0.01m or > 1_000m || decimal.Round(amount, 2) != amount)
                    return new(400, "Deposit amount must be 0.01–1,000.00 with at most two decimal places.");
                SeedInputs seed;
                try { seed = settings.ReadSeed(); }
                catch (Exception)
                {
                    return new(409, "The current deposit seed manifest is missing or invalid. Check loadtest-seed in Aspire.");
                }
                parameters.Add(new("accountIds", seed.AccountIds));
                parameters.Add(new("amount", amount.ToString("0.00", CultureInfo.InvariantCulture)));
                parameters.Add(new("businessDate", seed.BusinessDate));
            }

            try
            {
                if (!HasReadyTokens())
                {
                    await LoadTestTokenAcquisition.RefreshAsync(identityClient, settings.TokenFilePath, settings.Tenant,
                        settings.RepositoryRoot, LoadTestTokenAcquisition.LocalIdentities(settings.Tenant, environment),
                        MinimumTokenLifetimeSeconds, cancellationToken: cancellationToken);
                    if (!HasReadyTokens()) return TokenFailure();
                }
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                return TokenFailure(); // Never return exception text or identity-provider content.
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (dispatcher.IsRunning || dispatcher.ConnectedWorkers < workers || !dispatcher.HasWorkload(workload))
                return new(409, "DFrame availability changed during preflight. This launch was not dispatched.");

            // Invalidate all forms issued before this dispatch, including retries after a very short run.
            Volatile.Write(ref ticket, NewTicket());
            try
            {
                return dispatcher.Start(new(workload, requests, concurrency, workers, [.. parameters]))
                    ? new(200, "Run dispatched. Open DFrame to watch results.")
                    : new(409, "DFrame did not accept the start. Check its workers and active run.");
            }
            catch (Exception)
            {
                return new(503, "DFrame reported an error during dispatch. Check its current run before retrying.");
            }
        }
        finally { launchLock.Release(); }
    }

    private bool HasReadyTokens()
    {
        try
        {
            LoadTestTokenFiles.Read(settings.TokenFilePath, settings.Tenant, settings.RepositoryRoot, MinimumTokenLifetimeSeconds);
            return true;
        }
        catch (Exception) { return false; }
    }

    private static LaunchResult TokenFailure() => new(503,
        $"Token preflight failed. No run started. Verify Keycloak is healthy, both local credentials are configured, " +
        $"and the private token file is usable. Both tokens must have more than {MinimumTokenLifetimeSeconds} seconds remaining.");

    private static string NewTicket() => Guid.NewGuid().ToString("N");
    private static bool TryBound(string input, int max, out int value) =>
        int.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= 1 && value <= max;
}
