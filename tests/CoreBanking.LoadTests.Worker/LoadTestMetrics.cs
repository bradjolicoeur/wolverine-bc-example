using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace CoreBanking.LoadTests.Worker;

public sealed class LoadTestMetrics
{
    private static readonly Meter Meter = new("CoreBanking.LoadTests");
    private static readonly Counter<long> Operations = Meter.CreateCounter<long>("loadtest.operations", "1");
    private static readonly Counter<long> HttpAttempts = Meter.CreateCounter<long>("loadtest.http.attempts", "1");
    private static readonly Counter<long> AdmissionRetries = Meter.CreateCounter<long>("loadtest.admission.retries", "1");
    private static readonly Counter<long> Failures = Meter.CreateCounter<long>("loadtest.operation.failures", "1");
    private static readonly Counter<long> DeadlineExceededCounter = Meter.CreateCounter<long>("loadtest.deadline.exceeded", "1");
    private static readonly Counter<long> Cancelled = Meter.CreateCounter<long>("loadtest.cancelled", "1");
    private static readonly Counter<long> ObserverRequests = Meter.CreateCounter<long>("loadtest.observer.requests", "1");
    private static readonly Counter<long> ObserverErrors = Meter.CreateCounter<long>("loadtest.observer.errors", "1");
    private static readonly Histogram<double> HttpDuration = Meter.CreateHistogram<double>("loadtest.http.duration", "s");
    private static readonly Histogram<double> BusinessDurationHistogram = Meter.CreateHistogram<double>("loadtest.business.duration", "s");
    private static readonly Histogram<double> ObserverDuration = Meter.CreateHistogram<double>("loadtest.observer.duration", "s");
    private readonly ConcurrentDictionary<string, long> _outstandingOperations = new(StringComparer.Ordinal);
    private static long _activeClients;
    private static long _activeObservers;
    private static long _lastObserverSuccessTimestamp;

    public LoadTestMetrics()
    {
        Meter.CreateObservableGauge("loadtest.client.active", () => Interlocked.Read(ref _activeClients));
        Meter.CreateObservableGauge("loadtest.observer.pending", () => Interlocked.Read(ref _activeObservers));
        Meter.CreateObservableGauge("loadtest.outstanding", () => _outstandingOperations.Count);
        Meter.CreateObservableGauge("loadtest.outstanding.oldest.age", OldestOutstandingAge, "s");
        Meter.CreateObservableGauge("loadtest.observer.last.success.age", LastObserverSuccessAge, "s");
    }

    public void Operation(string workflow, string tenant, string stage, int workerSlot) =>
        Operations.Add(1, Tags(workflow, tenant, workerSlot, stage: stage));

    public void HttpAttempt(string workflow, string tenant, int workerSlot, string outcome, double seconds) =>
        RecordDuration(HttpAttempts, HttpDuration, workflow, tenant, workerSlot, outcome, seconds);

    public void AdmissionRetry(string workflow, string tenant, int workerSlot, string outcome) =>
        AdmissionRetries.Add(1, Tags(workflow, tenant, workerSlot, outcome: outcome));

    public void ObserverRequest(string workflow, string tenant, int workerSlot, double seconds, bool failed)
    {
        var tags = Tags(workflow, tenant, workerSlot);
        ObserverRequests.Add(1, tags);
        ObserverDuration.Record(seconds, tags);
        if (failed)
            ObserverErrors.Add(1, tags);
        else
            Interlocked.Exchange(ref _lastObserverSuccessTimestamp, System.Diagnostics.Stopwatch.GetTimestamp());
    }

    public void BusinessDuration(string workflow, string tenant, int workerSlot, string stage, double seconds) =>
        BusinessDurationHistogram.Record(seconds, Tags(workflow, tenant, workerSlot, stage: stage));

    public void Failure(string workflow, string tenant, int workerSlot, string stage, string outcome) =>
        Failures.Add(1, Tags(workflow, tenant, workerSlot, stage, outcome));

    public void DeadlineExceeded(string workflow, string tenant, int workerSlot, string stage)
    {
        var tags = Tags(workflow, tenant, workerSlot, stage: stage);
        DeadlineExceededCounter.Add(1, tags);
    }

    public void Cancel(string workflow, string tenant, int workerSlot, string stage)
    {
        var tags = Tags(workflow, tenant, workerSlot, stage: stage);
        Cancelled.Add(1, tags);
    }

    public void Duplicate(string workflow, string tenant, int workerSlot) =>
        Duplicates.Add(1, Tags(workflow, tenant, workerSlot));

    public void ClientStarted() => Interlocked.Increment(ref _activeClients);
    public void ClientFinished() => Interlocked.Decrement(ref _activeClients);
    public void ObserverStarted() => Interlocked.Increment(ref _activeObservers);
    public void ObserverFinished() => Interlocked.Decrement(ref _activeObservers);

    public void AddOutstanding(string operationId)
    {
        if (_outstandingOperations.Count >= LoadTestingOptions.MaximumOutstanding ||
            !_outstandingOperations.TryAdd(operationId, System.Diagnostics.Stopwatch.GetTimestamp()))
            throw new InvalidOperationException("The bounded outstanding-operation ledger is full.");
    }

    public void CompleteOutstanding(string operationId) => _outstandingOperations.TryRemove(operationId, out _);
    public void EnsureNoOutstanding()
    {
        if (_outstandingOperations.Count != 0)
            throw new InvalidOperationException("An earlier cancelled or unresolved run still has outstanding work; reconcile its ledger before starting another run.");
    }

    private static void RecordDuration(
        Counter<long> counter, Histogram<double> histogram,
        string workflow, string tenant, int workerSlot, string outcome, double seconds)
    {
        var tags = Tags(workflow, tenant, workerSlot, outcome: outcome);
        counter.Add(1, tags);
        histogram.Record(seconds, tags);
    }

    private static TagList Tags(
        string workflow, string tenant, int workerSlot, string? stage = null, string? outcome = null)
    {
        var tags = new TagList
        {
            { "workflow", workflow },
            { "tenant", tenant },
            { "profile", LoadTestingOptions.Profile },
            { "worker_slot", workerSlot.ToString(System.Globalization.CultureInfo.InvariantCulture) }
        };
        if (stage is not null)
            tags.Add("stage", stage);
        if (outcome is not null)
            tags.Add("outcome", outcome);
        return tags;
    }

    private long OldestOutstandingAge()
    {
        var oldest = _outstandingOperations.Values.DefaultIfEmpty(0).Min();
        return oldest == 0 ? 0 : (long)Stopwatch.GetElapsedTime(oldest).TotalSeconds;
    }

    private static double LastObserverSuccessAge()
    {
        var last = Interlocked.Read(ref _lastObserverSuccessTimestamp);
        return last == 0 ? double.NaN : Stopwatch.GetElapsedTime(last).TotalSeconds;
    }

    private static readonly Counter<long> Duplicates = Meter.CreateCounter<long>("loadtest.duplicates", "1");
}
