using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text;
using System.Diagnostics.Metrics;
using CoreBanking.LoadTests.Worker;
using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using Xunit;

namespace CoreBanking.Tests;

public sealed class LoadTestingTests
{
    [Fact]
    public void LoadTargetAndRequestGuardsRejectExternalAndUnboundedRuns()
    {
        Assert.Throws<InvalidOperationException>(() =>
            LoadTestingOptions.RequireLocalTarget("https://example.test:18081", 18081, "Accounts"));
        Assert.Throws<InvalidOperationException>(() =>
            LoadTestingOptions.RequireLocalTarget("http://localhost:18081/path", 18081, "Accounts"));
        Assert.Throws<InvalidOperationException>(() =>
            LoadTestingOptions.ValidateRequest("Duration", 100, 1));
        Assert.Throws<InvalidOperationException>(() =>
            LoadTestingOptions.ValidateRequest("Request", LoadTestingOptions.MaximumRequests + 1L, 1));
        Assert.Throws<InvalidOperationException>(() =>
            LoadTestingOptions.ValidateRequest("Request", 1, LoadTestingOptions.MaximumConcurrency + 1));
        Assert.Throws<InvalidOperationException>(() => LoadTestingOptions.RequireTenant("unknown-bank"));
    }

    [Fact]
    public void WorkerCannotStartWhenLoadTestingIsDisabledOrOutsideDevelopment()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["LoadTesting:Enabled"] = "false"
            })
            .Build();

        Assert.Throws<InvalidOperationException>(() =>
            LoadTestingOptions.FromConfiguration(configuration, "Development"));
        Assert.Throws<InvalidOperationException>(() =>
            LoadTestingOptions.FromConfiguration(configuration, "Production"));
    }

    [Fact]
    public async Task DepositCompletesOnlyAfterMatchingFinanceJournalAndAccountProjectionAreVisible()
    {
        var accountId = Guid.NewGuid();
        var transactionId = Guid.NewGuid();
        var accounts = CreateClient((request, _) =>
        {
            if (request.Method == HttpMethod.Post)
                return Json(HttpStatusCode.OK, new { transactionId });
            return Json(HttpStatusCode.OK, new
            {
                accountId,
                transactions = new[] { new { transactionId } }
            });
        }, "http://localhost:18081");
        var finance = CreateClient((_, _) => Json(HttpStatusCode.OK, new
        {
            id = transactionId,
            accountId,
            lines = new[]
            {
                new { account = "synthetic-cash", amount = 5m },
                new { account = "deposit-liability", amount = -5m }
            }
        }), "http://localhost:18082");
        var ledger = new MemoryLedger();
        using var clients = new LoadTestClients(accounts, finance);
        var runner = new LoadTestScenarioRunner(Options(), clients, new LoadTestMetrics(), ledger, TokenSource());

        await runner.RunDepositAsync(
            "demobank", [accountId], 5m, new DateOnly(2026, 11, 16), Guid.NewGuid().ToString(), CancellationToken.None);

        Assert.Contains(ledger.Records, record => record.Stage == "accepted" && record.EntityId == transactionId.ToString("D"));
        Assert.Contains(ledger.Records, record => record.Stage == "business_committed");
        Assert.Contains(ledger.Records, record => record.Stage == "read_visible");
        Assert.DoesNotContain(ledger.Records, record => record.Stage is "missing" or "cancelled");
        runner.EnsureCanStartRun("demobank");
    }

    [Fact]
    public async Task EodRetriesUncertainAdmissionWithSameKeyAndRequiresExactJobRead()
    {
        var jobId = Guid.NewGuid();
        var keys = new ConcurrentQueue<string>();
        var postAttempts = 0;
        var jobReads = 0;
        var finance = CreateClient((request, token) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                keys.Enqueue(request.Headers.GetValues("Idempotency-Key").Single());
                if (Interlocked.Increment(ref postAttempts) == 1)
                    throw new TaskCanceledException("synthetic transport uncertainty");
                return Json(HttpStatusCode.Accepted, new
                {
                    jobId,
                    tenantId = "demobank",
                    accepted = true
                });
            }

            if (Interlocked.Increment(ref jobReads) == 1)
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            return Json(HttpStatusCode.OK, new { jobId, tenantId = "demobank" });
        }, "http://localhost:18082");
        var ledger = new MemoryLedger();
        using var clients = new LoadTestClients(CreateClient((_, _) => new HttpResponseMessage(HttpStatusCode.NotFound),
            "http://localhost:18081"), finance);
        var runner = new LoadTestScenarioRunner(Options(), clients, new LoadTestMetrics(), ledger, TokenSource());

        await runner.RunEndOfDayAsync("demobank", Guid.NewGuid().ToString(), CancellationToken.None);

        Assert.Equal(2, postAttempts);
        Assert.Equal(2, keys.Count);
        Assert.Equal(keys.First(), keys.Last());
        Assert.True(jobReads >= 2);
        Assert.Contains(ledger.Records, record => record.Stage == "audit_persisted" && record.EntityId == jobId.ToString("D"));
        Assert.DoesNotContain(ledger.Records, record => record.Stage is "missing" or "cancelled");
        runner.EnsureCanStartRun("demobank");
    }

    [Theory]
    [InlineData(false, HttpStatusCode.Conflict)]
    [InlineData(true, HttpStatusCode.Conflict)]
    [InlineData(false, HttpStatusCode.InternalServerError)]
    [InlineData(true, HttpStatusCode.InternalServerError)]
    public async Task AdmissionRetriesBackOffWithStableKeyAndBodyUntilBusinessCompletion(bool eod, HttpStatusCode retryStatus)
    {
        var accountId = Guid.NewGuid();
        var id = Guid.NewGuid();
        var attempts = new List<(string Key, string Body, long Timestamp)>();
        var measurements = new ConcurrentQueue<(string Name, string? Outcome)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == "CoreBanking.LoadTests")
                meterListener.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
            measurements.Enqueue((instrument.Name, tags.ToArray().FirstOrDefault(tag => tag.Key == "outcome").Value?.ToString())));
        listener.Start();
        var client = CreateClient(async (request, token) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                attempts.Add((request.Headers.GetValues("Idempotency-Key").Single(),
                    await request.Content!.ReadAsStringAsync(token), System.Diagnostics.Stopwatch.GetTimestamp()));
                if (attempts.Count < 4)
                    return new HttpResponseMessage(retryStatus);
                return Json(eod ? HttpStatusCode.Accepted : HttpStatusCode.OK,
                    new { transactionId = id, jobId = id, tenantId = "demobank", accepted = true });
            }
            return Json(HttpStatusCode.OK, new
            {
                id, jobId = id, tenantId = "demobank", accountId,
                transactions = new[] { new { transactionId = id } },
                lines = new[] { new { account = "synthetic-cash", amount = 5m }, new { account = "deposit-liability", amount = -5m } }
            });
        }, "http://localhost:18081");
        using var clients = new LoadTestClients(client, client);
        var ledger = new MemoryLedger();
        var runner = new LoadTestScenarioRunner(Options(), clients, new LoadTestMetrics(), ledger, TokenSource());

        if (eod)
            await runner.RunEndOfDayAsync("demobank", "retry-success", TestContext.Current.CancellationToken);
        else
            await runner.RunDepositAsync("demobank", [accountId], 5m, new DateOnly(2026, 11, 16), "retry-success", TestContext.Current.CancellationToken);

        Assert.Equal(4, attempts.Count);
        Assert.Single(attempts.Select(attempt => attempt.Key).Distinct());
        Assert.Single(attempts.Select(attempt => attempt.Body).Distinct());
        var minimumDelays = new[] { 50, 150, 400 };
        for (var index = 1; index < attempts.Count; index++)
            Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(attempts[index - 1].Timestamp, attempts[index].Timestamp)
                >= TimeSpan.FromMilliseconds(minimumDelays[index - 1] - 2));
        var outcome = retryStatus == HttpStatusCode.Conflict ? "conflict" : "missing";
        Assert.Contains(measurements, item => item == ("loadtest.http.attempts", outcome));
        Assert.Equal(3, measurements.Count(item => item == ("loadtest.admission.retries", outcome)));
        Assert.Contains(ledger.Records, record => record.Stage == (eod ? "audit_persisted" : "read_visible"));
        runner.EnsureCanStartRun("demobank");
    }

    [Theory]
    [InlineData(false, HttpStatusCode.Conflict)]
    [InlineData(true, HttpStatusCode.Conflict)]
    [InlineData(false, HttpStatusCode.InternalServerError)]
    [InlineData(true, HttpStatusCode.ServiceUnavailable)]
    public async Task ExhaustedAdmissionRetainsStatusAndOnlyServerErrorsRemainUnresolved(bool eod, HttpStatusCode status)
    {
        var calls = 0;
        var client = CreateClient((_, _) =>
        {
            calls++;
            return new HttpResponseMessage(status);
        }, "http://localhost:18081");
        using var clients = new LoadTestClients(client, client);
        var ledger = new MemoryLedger();
        var runner = new LoadTestScenarioRunner(Options() with { MaxAdmissionAttempts = 3 },
            clients, new LoadTestMetrics(), ledger, TokenSource());

        var exception = await Assert.ThrowsAnyAsync<Exception>(() => Run(runner, eod, TestContext.Current.CancellationToken));

        var conflict = status == HttpStatusCode.Conflict;
        var outcome = conflict ? "rejected" : "missing";
        Assert.Equal(3, calls);
        Assert.Contains($"HTTP {(int)status}", exception.Message);
        Assert.Contains($"outcome={outcome}", exception.Message);
        Assert.Single(ledger.Records, record => record.Stage == outcome &&
            record.DetailCode == $"http_{(int)status}_{(conflict ? "conflict" : "missing")}");
        if (conflict)
            runner.EnsureCanStartRun("demobank");
        else
            Assert.Throws<InvalidOperationException>(() => runner.EnsureCanStartRun("demobank"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationDuringAdmissionBackoffStopsBeforeAnotherPost(bool eod)
    {
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        var client = CreateClient((_, _) =>
        {
            calls++;
            cancellation.Cancel();
            return new HttpResponseMessage(HttpStatusCode.Conflict);
        }, "http://localhost:18081");
        using var clients = new LoadTestClients(client, client);
        var ledger = new MemoryLedger();
        var runner = new LoadTestScenarioRunner(Options(), clients, new LoadTestMetrics(), ledger, TokenSource());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(runner, eod, cancellation.Token));

        Assert.Equal(1, calls);
        Assert.Single(ledger.Records, record => record.Stage == "cancelled");
    }

    [Theory]
    [InlineData(8, AccountSelectionMode.Partitioned)]
    [InlineData(6, AccountSelectionMode.Partitioned)]
    [InlineData(2, AccountSelectionMode.Partitioned)]
    [InlineData(8, AccountSelectionMode.Shared)]
    public async Task DepositAccountSelectionPartitionsBySlotWithSmallPoolFallback(int poolSize, AccountSelectionMode selection)
    {
        var accountIds = Enumerable.Range(0, poolSize).Select(_ => Guid.NewGuid()).ToArray();
        var selectedByWorker = new List<Guid[]>();
        for (var slot = 1; slot <= 4; slot++)
        {
            var selected = new List<Guid>();
            var client = CreateClient((request, _) =>
            {
                selected.Add(Guid.Parse(request.RequestUri!.Segments[3].Trim('/')));
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }, "http://localhost:18081");
            using var clients = new LoadTestClients(client, client);
            var options = Options() with { WorkerSlot = slot, WorkerCount = 4, AccountSelection = selection };
            var runner = new LoadTestScenarioRunner(options, clients, new LoadTestMetrics(), new MemoryLedger(), TokenSource());
            var expected = selection == AccountSelectionMode.Shared
                ? accountIds
                : accountIds.Where((_, index) => index % 4 == slot - 1).ToArray();
            if (expected.Length == 0)
                expected = [accountIds[(slot - 1) % poolSize]];
            for (var index = 0; index < expected.Length * 2; index++)
                await Assert.ThrowsAnyAsync<Exception>(() => runner.RunDepositAsync("demobank", accountIds,
                    5m, new DateOnly(2026, 11, 16), "partition", TestContext.Current.CancellationToken));
            Assert.Equal(expected.Concat(expected), selected);
            selectedByWorker.Add(selected.Distinct().ToArray());
            runner.EnsureCanStartRun("demobank");
        }
        if (selection == AccountSelectionMode.Partitioned && poolSize >= 4)
            Assert.Equal(poolSize, selectedByWorker.SelectMany(ids => ids).Distinct().Count());
    }

    [Theory]
    [InlineData("LoadTesting:WorkerCount", "0")]
    [InlineData("LoadTesting:WorkerCount", "5")]
    [InlineData("LoadTesting:WorkerSlot", "2")]
    [InlineData("LoadTesting:AccountSelection", "Random")]
    [InlineData("LoadTesting:MaxAdmissionAttempts", "0")]
    [InlineData("LoadTesting:MaxAdmissionAttempts", "9")]
    public void InvalidAdmissionAndPartitionConfigurationIsRejected(string key, string value)
    {
        var values = new Dictionary<string, string?>
        {
            ["LoadTesting:Enabled"] = "true",
            ["LoadTesting:AccountsBaseAddress"] = "http://localhost:18081",
            ["LoadTesting:FinanceBaseAddress"] = "http://localhost:18082",
            ["LoadTesting:OtlpEndpoint"] = "http://localhost:14317",
            ["LoadTesting:WorkerSlot"] = "1",
            ["LoadTesting:ArtifactDirectory"] = Path.Combine(RepositoryRoot(), "artifacts", "load-tests")
        };
        var defaults = LoadTestingOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), "Development");
        Assert.Equal(AccountSelectionMode.Partitioned, defaults.AccountSelection);
        Assert.Equal(4, defaults.MaxAdmissionAttempts);
        values[key] = value;
        Assert.Throws<InvalidOperationException>(() => LoadTestingOptions.FromConfiguration(
            new ConfigurationBuilder().AddInMemoryCollection(values).Build(), "Development"));
    }

    [Fact]
    public async Task EodAcceptedResponseAloneDoesNotCountAsCompletedWhenJobNeverAppears()
    {
        var jobId = Guid.NewGuid();
        var finance = CreateClient((request, _) => request.Method == HttpMethod.Post
            ? Json(HttpStatusCode.Accepted, new { jobId, tenantId = "demobank", accepted = true })
            : new HttpResponseMessage(HttpStatusCode.NotFound), "http://localhost:18082");
        var ledger = new MemoryLedger();
        using var clients = new LoadTestClients(CreateClient((_, _) => new HttpResponseMessage(HttpStatusCode.NotFound),
            "http://localhost:18081"), finance);
        var runner = new LoadTestScenarioRunner(Options(observerTimeout: TimeSpan.FromMilliseconds(30)),
            clients, new LoadTestMetrics(), ledger, TokenSource());

        await Assert.ThrowsAsync<TimeoutException>(() =>
            runner.RunEndOfDayAsync("demobank", Guid.NewGuid().ToString(), CancellationToken.None));

        Assert.Contains(ledger.Records, record => record.Stage == "accepted");
        Assert.Contains(ledger.Records, record => record.Stage == "missing");
        Assert.DoesNotContain(ledger.Records, record => record.Stage == "audit_persisted");
        Assert.Throws<InvalidOperationException>(() => runner.EnsureCanStartRun("demobank"));
    }

    [Fact]
    public async Task CancelledAdmissionIsRecordedAsCancelledRatherThanSuccess()
    {
        var finance = CreateClient(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        }, "http://localhost:18082");
        var ledger = new MemoryLedger();
        using var clients = new LoadTestClients(CreateClient((_, _) => new HttpResponseMessage(HttpStatusCode.NotFound),
            "http://localhost:18081"), finance);
        var runner = new LoadTestScenarioRunner(Options(), clients, new LoadTestMetrics(), ledger, TokenSource());
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.RunEndOfDayAsync("demobank", Guid.NewGuid().ToString(), cancellation.Token));

        Assert.Contains(ledger.Records, record => record.Stage == "cancelled");
        Assert.DoesNotContain(ledger.Records, record => record.Stage == "audit_persisted");
        Assert.Throws<InvalidOperationException>(() => runner.EnsureCanStartRun("demobank"));
    }

    [Theory]
    [InlineData(false, "malformed")]
    [InlineData(true, "malformed")]
    [InlineData(false, "empty")]
    [InlineData(true, "empty")]
    [InlineData(false, "interrupted")]
    [InlineData(true, "interrupted")]
    [InlineData(false, "stalled")]
    [InlineData(true, "stalled")]
    [InlineData(false, "transport")]
    [InlineData(true, "transport")]
    public async Task UnreadableSuccessOrTransportFailureIsBoundedUnresolvedAndTerminal(bool eod, string failure)
    {
        var calls = 0;
        var handler = CreateClient((_, _) =>
        {
            calls++;
            if (failure == "transport")
                throw new HttpRequestException("synthetic transport failure");
            return new HttpResponseMessage(eod ? HttpStatusCode.Accepted : HttpStatusCode.OK)
            {
                Content = failure is "malformed" or "empty"
                    ? new StringContent(failure == "malformed" ? "{broken" : "{}", Encoding.UTF8, "application/json")
                    : new FailingBody(failure == "stalled")
            };
        }, "http://localhost:18081");
        using var clients = new LoadTestClients(handler, handler);
        var ledger = new MemoryLedger();
        var runner = new LoadTestScenarioRunner(Options(requestTimeout: TimeSpan.FromMilliseconds(40)),
            clients, new LoadTestMetrics(), ledger, TokenSource());

        await Assert.ThrowsAnyAsync<Exception>(() => Run(runner, eod, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken));

        Assert.InRange(calls, 1, 4);
        Assert.Single(ledger.Records, record => record.Stage is "missing" or "timeout" or "transport_error");
        Assert.DoesNotContain(ledger.Records, record => record.Stage is "rejected" or "read_visible" or "audit_persisted");
        Assert.Throws<InvalidOperationException>(() => runner.EnsureCanStartRun("demobank"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task RejectionAfterUncertainAttemptRemainsUnresolved(bool eod, bool firstWasServerError)
    {
        var keys = new List<string>();
        var calls = 0;
        var client = CreateClient((request, _) =>
        {
            keys.Add(request.Headers.GetValues("Idempotency-Key").Single());
            if (++calls == 1)
            {
                if (firstWasServerError)
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError);
                throw new HttpRequestException("synthetic uncertainty");
            }
            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        }, "http://localhost:18081");
        using var clients = new LoadTestClients(client, client);
        var ledger = new MemoryLedger();
        var runner = new LoadTestScenarioRunner(Options(), clients, new LoadTestMetrics(), ledger, TokenSource());

        await Assert.ThrowsAnyAsync<Exception>(() => Run(runner, eod, TestContext.Current.CancellationToken));

        Assert.Equal(2, calls);
        Assert.Equal(keys[0], keys[1]);
        Assert.Single(ledger.Records, record => record.Stage == "missing");
        Assert.DoesNotContain(ledger.Records, record => record.Stage == "rejected");
        Assert.Throws<InvalidOperationException>(() => runner.EnsureCanStartRun("demobank"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstDefiniteRejectionDoesNotBecomeOutstanding(bool eod)
    {
        var client = CreateClient((_, _) => new HttpResponseMessage(HttpStatusCode.Forbidden), "http://localhost:18081");
        using var clients = new LoadTestClients(client, client);
        var ledger = new MemoryLedger();
        var runner = new LoadTestScenarioRunner(Options(), clients, new LoadTestMetrics(), ledger, TokenSource());

        await Assert.ThrowsAnyAsync<Exception>(() => Run(runner, eod, TestContext.Current.CancellationToken));

        Assert.Single(ledger.Records, record => record.Stage == "rejected");
        runner.EnsureCanStartRun("demobank");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ObserverBodyDeadlineRetainsOutstandingWork(bool eod)
    {
        var jobId = Guid.NewGuid();
        var client = CreateClient((request, _) => request.Method == HttpMethod.Post
            ? Json(eod ? HttpStatusCode.Accepted : HttpStatusCode.OK,
                new { jobId, transactionId = jobId, tenantId = "demobank", accepted = true })
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new FailingBody(stall: true) },
            "http://localhost:18081");
        using var clients = new LoadTestClients(client, client);
        var ledger = new MemoryLedger();
        var runner = new LoadTestScenarioRunner(Options(requestTimeout: TimeSpan.FromMilliseconds(40)),
            clients, new LoadTestMetrics(), ledger, TokenSource());

        await Assert.ThrowsAsync<TimeoutException>(() => Run(runner, eod, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken));

        Assert.Single(ledger.Records, record => record.Stage == "accepted");
        Assert.Single(ledger.Records, record => record.Stage == "missing");
        Assert.Throws<InvalidOperationException>(() => runner.EnsureCanStartRun("demobank"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationDuringSuccessBodyIsTerminalAndUnresolved(bool eod)
    {
        var client = CreateClient((_, _) => new HttpResponseMessage(eod ? HttpStatusCode.Accepted : HttpStatusCode.OK)
            { Content = new FailingBody(stall: true) }, "http://localhost:18081");
        using var clients = new LoadTestClients(client, client);
        var ledger = new MemoryLedger();
        var runner = new LoadTestScenarioRunner(Options(), clients, new LoadTestMetrics(), ledger, TokenSource());
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(runner, eod, cancellation.Token));

        Assert.Single(ledger.Records, record => record.Stage == "cancelled");
        Assert.Throws<InvalidOperationException>(() => runner.EnsureCanStartRun("demobank"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationAfterAcceptanceRetainsOutstandingWork(bool eod)
    {
        var id = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        var client = CreateClient((request, _) =>
        {
            if (request.Method == HttpMethod.Post)
                return Json(eod ? HttpStatusCode.Accepted : HttpStatusCode.OK,
                    new { jobId = id, transactionId = id, tenantId = "demobank", accepted = true });
            cancellation.Cancel();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new FailingBody(stall: true) };
        }, "http://localhost:18081");
        using var clients = new LoadTestClients(client, client);
        var ledger = new MemoryLedger();
        var runner = new LoadTestScenarioRunner(Options(), clients, new LoadTestMetrics(), ledger, TokenSource());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(runner, eod, cancellation.Token));

        Assert.Single(ledger.Records, record => record.Stage == "accepted");
        Assert.Single(ledger.Records, record => record.Stage == "cancelled");
        Assert.DoesNotContain(ledger.Records, record => record.Stage is "read_visible" or "audit_persisted");
        Assert.Throws<InvalidOperationException>(() => runner.EnsureCanStartRun("demobank"));
    }

    [Theory]
    [InlineData("teller-tenant")]
    [InlineData("ops-tenant")]
    [InlineData("issuer")]
    [InlineData("ops-issuer")]
    [InlineData("expired")]
    [InlineData("ops-expired")]
    public async Task InvalidTokenSnapshotPreventsAnyPost(string failure)
    {
        var calls = 0;
        var client = CreateClient((_, _) =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.OK);
        }, "http://localhost:18081");
        using var clients = new LoadTestClients(client, client);
        var teller = Jwt(failure == "teller-tenant" ? "harborcu" : "demobank",
            issuer: failure == "issuer" ? "https://unprovisioned.test" : null,
            expired: failure == "expired");
        var ops = Jwt(failure == "ops-tenant" ? "harborcu" : "demobank",
            issuer: failure == "ops-issuer" ? "https://unprovisioned.test" : null,
            expired: failure == "ops-expired");
        var runner = new LoadTestScenarioRunner(Options(), clients, new LoadTestMetrics(),
            new MemoryLedger(), new StaticTokens(new LoadTestTokens(teller, ops)));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(runner, false, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(runner, true, TestContext.Current.CancellationToken));

        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task PrivateTokenFileCanBeAbsentAtStartupThenReloadedWithoutRestart()
    {
        if (OperatingSystem.IsWindows()) return;
        var directory = Path.Combine(RepositoryRoot(), "artifacts", "load-tests", $"token-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var path = Path.Combine(directory, "synthetic-tokens.json");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["LoadTesting:Enabled"] = "true",
            ["LoadTesting:AccountsBaseAddress"] = "http://localhost:18081",
            ["LoadTesting:FinanceBaseAddress"] = "http://localhost:18082",
            ["LoadTesting:OtlpEndpoint"] = "http://localhost:14317",
            ["LoadTesting:WorkerSlot"] = "1",
            ["LoadTesting:ArtifactDirectory"] = directory,
            ["LoadTesting:TokenFilePath"] = path
        }).Build();
        var options = LoadTestingOptions.FromConfiguration(configuration, "Development");
        var source = new LoadTestTokenSource(options);
        try
        {
            Assert.Throws<InvalidOperationException>(() => source.Read());
            var first = new LoadTestTokens(Jwt("demobank"), Jwt("demobank"));
            await WriteSyntheticTokens(path, first);
            Assert.Equal(first, source.Read());
            var authorizations = new List<string?>();
            var client = CreateClient((request, _) =>
            {
                authorizations.Add(request.Headers.Authorization?.Parameter);
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }, "http://localhost:18081");
            using var clients = new LoadTestClients(client, client);
            var runner = new LoadTestScenarioRunner(options, clients, new LoadTestMetrics(), new MemoryLedger(), source);
            await Assert.ThrowsAnyAsync<Exception>(() => Run(runner, true, TestContext.Current.CancellationToken));
            var second = new LoadTestTokens(Jwt("harborcu"), Jwt("harborcu"));
            await WriteSyntheticTokens(path, second);
            Assert.Equal(second, source.Read());
            source.Read().Validate("harborcu");
            Assert.Throws<InvalidOperationException>(() => source.Read().Validate("demobank"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Run(runner, true, TestContext.Current.CancellationToken));
            Assert.Single(authorizations);
            await Assert.ThrowsAnyAsync<Exception>(() =>
                runner.RunEndOfDayAsync("harborcu", "synthetic-execution", TestContext.Current.CancellationToken));
            Assert.Equal(new[] { first.Operations, second.Operations }, authorizations);
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);
            Assert.Throws<InvalidOperationException>(() => source.Read());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ServiceDefaultsStartsWithAspireOtlpAndOptionalParallelMetricExporter(bool enabled)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["LoadTesting:Enabled"] = enabled.ToString(),
            ["LoadTesting:OtlpEndpoint"] = "http://localhost:14317",
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://127.0.0.1:24317",
            ["urls"] = "http://127.0.0.1:0"
        });
        builder.AddServiceDefaults();
        await using var app = builder.Build();
        app.MapDefaultEndpoints();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var http = new HttpClient();
        using var response = await http.GetAsync(app.Urls.Single() + "/alive", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(app.Services.GetRequiredService<MeterProvider>());
        Assert.Equal(enabled, app.Services.GetService<LoadTestProcessMetrics>() is not null);
        await app.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void ActualOutstandingMeasurementsMatchWorkerWideDashboardQueries()
    {
        var samples = new List<(long Value, string[] Labels)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == "CoreBanking.LoadTests" && instrument.Name == "loadtest.outstanding")
            {
                Assert.Null(instrument.Unit);
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<int>((_, value, tags, _) =>
            samples.Add((value, tags.ToArray().Select(tag => tag.Key).ToArray())));
        listener.Start();
        var metrics = new LoadTestMetrics();
        metrics.AddOutstanding("synthetic-operation");
        listener.RecordObservableInstruments();
        Assert.Contains(samples, sample => sample.Value == 1 && sample.Labels.Length == 0);
        using var dashboard = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(),
            "infra/load-testing/grafana/dashboards/core-banking-load-tests.json")));
        var queries = dashboard.RootElement.GetProperty("panels").EnumerateArray()
            .SelectMany(panel => panel.GetProperty("targets").EnumerateArray())
            .Select(target => target.GetProperty("expr").GetString()!)
            .Where(query => query.Contains("loadtest_outstanding")).ToArray();
        Assert.Contains("sum(loadtest_outstanding)", queries);
        Assert.Contains("max(loadtest_outstanding_oldest_age_seconds)", queries);
        Assert.All(queries, query => Assert.DoesNotContain("{", query));
    }

    private static Task Run(LoadTestScenarioRunner runner, bool eod, CancellationToken token) =>
        eod ? runner.RunEndOfDayAsync("demobank", "synthetic-execution", token) :
            runner.RunDepositAsync("demobank", [Guid.NewGuid()], 5m, new DateOnly(2026, 11, 16), "synthetic-execution", token);

    private static string Jwt(string tenant, string? issuer = null, bool expired = false) =>
        "eyJhbGciOiJub25lIn0." + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new
        {
            iss = issuer ?? BankTenantRegistry.DevelopmentBanks.Single(bank => bank.TenantId == tenant).Issuer,
            tenant_id = tenant,
            exp = DateTimeOffset.UtcNow.AddMinutes(expired ? -10 : 10).ToUnixTimeSeconds()
        })).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".synthetic-not-a-signature";

    private static ILoadTestTokenSource TokenSource() =>
        new StaticTokens(new LoadTestTokens(Jwt("demobank"), Jwt("demobank")));

    private sealed class StaticTokens(LoadTestTokens tokens) : ILoadTestTokenSource
    {
        public LoadTestTokens Read() => tokens;
    }

    private static async Task WriteSyntheticTokens(string path, LoadTestTokens tokens)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        await using var file = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Create, Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        });
        await JsonSerializer.SerializeAsync(file, tokens);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "CoreBanking.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private sealed class FailingBody(bool stall) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            if (stall)
                await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new IOException("synthetic interrupted response body");
        }
    }

    private static LoadTestingOptions Options(TimeSpan? observerTimeout = null, TimeSpan? requestTimeout = null) =>
        new(new Uri("http://localhost:18081"), new Uri("http://localhost:18082"),
            new Uri("http://localhost:14317"), "/unused/synthetic-tokens.json", "unused",
            1, requestTimeout ?? TimeSpan.FromSeconds(1), observerTimeout ?? TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(5));

    private static HttpClient CreateClient(
        Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> handler,
        string baseAddress) =>
        CreateClient((request, token) => Task.FromResult(handler(request, token)), baseAddress);

    private static HttpClient CreateClient(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler,
        string baseAddress) =>
        new(new DelegateHandler(handler))
        {
            BaseAddress = new Uri(baseAddress),
            Timeout = Timeout.InfiniteTimeSpan
        };

    private static HttpResponseMessage Json<T>(HttpStatusCode status, T value) =>
        new(status) { Content = JsonContent.Create(value) };

    private sealed class DelegateHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    private sealed class MemoryLedger : ILoadTestLedger
    {
        private readonly ConcurrentQueue<LoadTestLedgerRecord> _records = new();
        public IReadOnlyCollection<LoadTestLedgerRecord> Records => _records.ToArray();
        public Task WriteAsync(LoadTestLedgerRecord record)
        {
            _records.Enqueue(record);
            return Task.CompletedTask;
        }
    }
}
