using System.Globalization;
using System.Text.Json;
using CoreBanking.DemoFixtures;

namespace CoreBanking.LoadTests.Controller;

internal sealed record LoadTestLaunchSettings(
    string Tenant, string RepositoryRoot, string TokenFilePath, string SeedSet, string ControlKey)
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
        if (config.GetProperty("version").GetString() is not ("dframe-seed-v1" or "loadtest-seed-v1") ||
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
internal sealed record LaunchRequest(string Ticket, string Workload, string Requests, string Concurrency, string Amount);
internal sealed record BoundedRun(
    string ExecutionId, string Workload, int Requests, int Concurrency, string Tenant,
    string? AccountIds, string? Amount, string? BusinessDate);
internal sealed record LaunchResult(int StatusCode, string Message);
internal sealed record LoadTestProgress(string? ExecutionId, string? Workload, int Requested, int Completed, int Failed);
internal sealed record K6WorkItem(
    string ExecutionId, string OperationId, string Workload, string Tenant,
    string IdempotencyKey, string? AccountId, string? Amount, string? BusinessDate,
    string TellerToken, string OperationsToken);
internal sealed record K6Stage(string Name, string? EntityId, string? AccountId, string? DetailCode);
internal sealed record K6Completion(
    string ExecutionId, string OperationId, string Workload, string Tenant,
    string IdempotencyKey, string? EntityId, string? AccountId, bool Succeeded,
    string? DetailCode, K6Stage[] Stages);

internal interface ILoadTestDispatch
{
    bool IsRunning { get; }
    int ConnectedWorkers { get; }
    LoadTestProgress Progress { get; }
    bool HasWorkload(string name);
    bool Start(BoundedRun run);
    K6WorkItem? Claim();
    bool Complete(K6Completion completion);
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
            if (dispatcher.IsRunning) return new(409, "A k6 run is already active.");
            var workload = input.Workload switch { "deposit" => Deposit, "eod" => Eod, _ => null };
            if (workload is null ||
                !TryBound(input.Requests, 10_000, out var requests) ||
                !TryBound(input.Concurrency, 32, out var concurrency))
                return new(400, "Select a workload, 1–10,000 requests, and concurrency 1–32.");
            if (dispatcher.ConnectedWorkers < 1 || !dispatcher.HasWorkload(workload))
                return new(409, "The k6 runner is not ready. Check that loadtest-seed succeeded and loadtest-k6 is healthy.");

            string? accountIds = null;
            string? amountValue = null;
            string? businessDate = null;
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
                accountIds = seed.AccountIds;
                amountValue = amount.ToString("0.00", CultureInfo.InvariantCulture);
                businessDate = seed.BusinessDate;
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
            if (dispatcher.IsRunning || dispatcher.ConnectedWorkers < 1 || !dispatcher.HasWorkload(workload))
                return new(409, "k6 availability changed during preflight. This launch was not dispatched.");

            // Invalidate all forms issued before this dispatch, including retries after a very short run.
            Volatile.Write(ref ticket, NewTicket());
            try
            {
                var run = new BoundedRun(Guid.NewGuid().ToString("N"), workload, requests, concurrency,
                    settings.Tenant, accountIds, amountValue, businessDate);
                return dispatcher.Start(run)
                    ? new(200, "Run dispatched to k6. Open the K6 dashboard to watch results.")
                    : new(409, "k6 did not accept the start. Check its runner and active run.");
            }
            catch (Exception)
            {
                return new(503, "k6 reported an error during dispatch. Check its current run before retrying.");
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

internal sealed class K6Dispatch(Func<Dictionary<string, string>> readTokens) : ILoadTestDispatch
{
    private static readonly TimeSpan WorkerStaleAfter = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan OperationLease = TimeSpan.FromMinutes(2);
    private readonly object sync = new();
    private BoundedRun? run;
    private int issued;
    private int completed;
    private int failed;
    private int inFlight;
    private DateTimeOffset lastHeartbeat;
    private readonly Dictionary<string, (DateTimeOffset ClaimedAt, K6WorkItem? Work)> activeOperations = [];
    private LoadTestProgress lastProgress = new(null, null, 0, 0, 0);

    public bool IsRunning
    {
        get { lock (sync) { ExpireRun(); return run is not null; } }
    }

    public int ConnectedWorkers
    {
        get { lock (sync) return DateTimeOffset.UtcNow - lastHeartbeat <= WorkerStaleAfter ? 1 : 0; }
    }

    public LoadTestProgress Progress
    {
        get
        {
            lock (sync)
            {
                ExpireRun();
                return lastProgress with { Completed = completed, Failed = failed };
            }
        }
    }

    public bool HasWorkload(string name) => name is LoadTestLauncher.Deposit or LoadTestLauncher.Eod;

    public bool Start(BoundedRun next)
    {
        lock (sync)
        {
            ExpireRun();
            if (run is not null || ConnectedWorkers == 0 || !HasWorkload(next.Workload)) return false;
            run = next;
            issued = completed = failed = inFlight = 0;
            activeOperations.Clear();
            lastProgress = new(next.ExecutionId, next.Workload, next.Requests, 0, 0);
            return true;
        }
    }

    public K6WorkItem? Claim()
    {
        BoundedRun current;
        string operationId;
        string? accountId = null;
        string? amount = null;
        string? businessDate = null;
        lock (sync)
        {
            lastHeartbeat = DateTimeOffset.UtcNow;
            ExpireRun();
            if (run is null || issued >= run.Requests || inFlight >= run.Concurrency) return null;
            current = run;
            operationId = Guid.NewGuid().ToString("N");
            if (current.Workload == LoadTestLauncher.Deposit)
            {
                var accounts = current.AccountIds!.Split(',');
                accountId = accounts[issued % accounts.Length];
                amount = current.Amount;
                businessDate = current.BusinessDate;
            }
            issued++;
            inFlight++;
            activeOperations.Add(operationId, (DateTimeOffset.UtcNow, null));
        }

        try
        {
            var tokens = readTokens();
            var work = new K6WorkItem(current.ExecutionId, operationId,
                current.Workload == LoadTestLauncher.Deposit ? "deposit" : "eod", current.Tenant,
                $"load-v1:k6:{Guid.NewGuid():N}", accountId, amount, businessDate,
                tokens["Teller"], tokens["Operations"]);
            lock (sync) activeOperations[operationId] = (DateTimeOffset.UtcNow, work);
            return work;
        }
        catch
        {
            lock (sync)
            {
                activeOperations.Remove(operationId);
                inFlight--;
                var unissued = current.Requests - issued;
                completed += unissued + 1;
                failed++;
                failed += unissued;
                issued += unissued;
                FinishIfDrained();
            }
            throw;
        }
    }

    public bool Complete(K6Completion completion)
    {
        lock (sync)
        {
            if (run is null || completion.ExecutionId != run.ExecutionId ||
                !activeOperations.TryGetValue(completion.OperationId, out var operation) ||
                operation.Work is null || completion.Workload != operation.Work.Workload ||
                completion.Tenant != operation.Work.Tenant ||
                completion.IdempotencyKey != operation.Work.IdempotencyKey)
                return false;
            activeOperations.Remove(completion.OperationId);
            inFlight--;
            completed++;
            if (!completion.Succeeded) failed++;
            FinishIfDrained();
            return true;
        }
    }

    private void ExpireRun()
    {
        var expired = activeOperations.Where(pair => DateTimeOffset.UtcNow - pair.Value.ClaimedAt > OperationLease)
            .Select(pair => pair.Key).ToArray();
        foreach (var operationId in expired)
        {
            activeOperations.Remove(operationId);
            inFlight--;
            completed++;
            failed++;
        }
        if (run is not null && inFlight == 0 && issued >= run.Requests)
            run = null;
        if (run is null && lastProgress.Requested > 0)
            lastProgress = lastProgress with { Completed = completed, Failed = failed };
    }

    private void FinishIfDrained()
    {
        if (run is not null && inFlight == 0 && issued >= run.Requests)
            run = null;
        if (run is null && lastProgress.Requested > 0)
            lastProgress = lastProgress with { Completed = completed, Failed = failed };
    }
}
