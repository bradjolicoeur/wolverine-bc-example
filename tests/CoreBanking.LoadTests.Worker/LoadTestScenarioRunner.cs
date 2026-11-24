using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CoreBanking.LoadTests.Worker;

public sealed class LoadTestScenarioRunner(
    LoadTestingOptions options,
    LoadTestClients clients,
    LoadTestMetrics metrics,
    ILoadTestLedger ledger,
    ILoadTestTokenSource tokenSource)
{
    public const string ActivitySourceName = "CoreBanking.LoadTests";
    private static readonly ActivitySource Activities = new(ActivitySourceName);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public void EnsureCanStartRun(string tenant)
    {
        metrics.EnsureNoOutstanding();
        ReadTokens(LoadTestingOptions.RequireTenant(tenant));
    }

    private LoadTestTokens ReadTokens(string tenant)
    {
        var tokens = tokenSource.Read();
        tokens.Validate(tenant);
        return tokens;
    }

    public async Task RunDepositAsync(
        string tenantId, Guid[] accountIds, decimal amount, DateOnly businessDate,
        string executionId, CancellationToken cancellationToken)
    {
        tenantId = LoadTestingOptions.RequireTenant(tenantId);
        if (accountIds.Length is < 1 or > LoadTestingOptions.MaximumAccountPoolSize ||
            accountIds.Any(id => id == Guid.Empty) ||
            accountIds.Distinct().Count() != accountIds.Length)
            throw new InvalidOperationException("The deposit account pool must contain 1–32 unique, non-empty account IDs.");
        if (amount <= 0 || amount > 1_000m || decimal.Round(amount, 2) != amount || businessDate == default)
            throw new InvalidOperationException("Deposit amount must be positive, at most 1,000.00, and have a valid business date.");
        var tokens = ReadTokens(tenantId);

        var accountPool = options.AccountSelection == AccountSelectionMode.Shared
            ? accountIds
            : accountIds.Where((_, index) => index % options.WorkerCount == options.WorkerSlot - 1).ToArray();
        if (accountPool.Length == 0)
            accountPool = [accountIds[(options.WorkerSlot - 1) % accountIds.Length]];
        var accountId = accountPool[(int)((ulong)(Interlocked.Increment(ref _nextAccount) - 1) % (ulong)accountPool.Length)];
        var operationId = Guid.NewGuid().ToString("N");
        var idempotencyKey = $"load-v1:{options.WorkerSlot}:{Guid.NewGuid():N}";
        var startTimestamp = Stopwatch.GetTimestamp();
        var accepted = false;
        var outstanding = false;
        var tenant = tenantId;
        using var activity = StartActivity("deposit", tenant);
        await Record(executionId, operationId, "deposit", tenant, "submitted", idempotencyKey, null, accountId, null);
        metrics.Operation("deposit", tenant, "submitted", options.WorkerSlot);

        try
        {
            var receipt = await SendAdmissionAsync<DepositReceipt>(
                "deposit", tenant, () =>
                {
                    var request = new HttpRequestMessage(HttpMethod.Post, $"/api/accounts/{accountId:D}/deposits")
                    {
                        Content = JsonContent.Create(new
                        {
                            amount,
                            currency = "USD",
                            businessDate = businessDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
                        })
                    };
                    request.Headers.Add("Idempotency-Key", idempotencyKey);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.Teller);
                    return request;
                },
                HttpStatusCode.OK, clients.Accounts,
                value => value.TransactionId is not null && value.TransactionId != Guid.Empty, cancellationToken);

            var transactionId = receipt.TransactionId.GetValueOrDefault();
            accepted = true;
            metrics.AddOutstanding(operationId);
            outstanding = true;
            metrics.Operation("deposit", tenant, "accepted", options.WorkerSlot);
            await Record(executionId, operationId, "deposit", tenant, "accepted",
                idempotencyKey, transactionId.ToString("D"), accountId, null);

            var committedAt = 0L;
            using var observerDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            observerDeadline.CancelAfter(options.ObserverTimeout);
            try
            {
                while (true)
                {
                    var journal = await GetJournalAsync(tenant, transactionId, tokens.Operations, observerDeadline.Token);
                    var visible = await GetAccountTransactionAsync(tenant, accountId, transactionId, tokens.Teller, observerDeadline.Token);
                    if (journal is not null)
                    {
                        if (!ValidDepositJournal(journal, accountId, transactionId, amount))
                            throw new InvalidOperationException("Finance journal did not match the accepted deposit.");
                        if (committedAt == 0)
                        {
                            committedAt = Stopwatch.GetTimestamp();
                            metrics.Operation("deposit", tenant, "business_committed", options.WorkerSlot);
                            metrics.BusinessDuration("deposit", tenant, options.WorkerSlot, "business_committed",
                                Stopwatch.GetElapsedTime(startTimestamp, committedAt).TotalSeconds);
                            await Record(executionId, operationId, "deposit", tenant, "business_committed",
                                idempotencyKey, transactionId.ToString("D"), accountId, null);
                        }
                    }

                    if (visible > 1)
                    {
                        metrics.Duplicate("deposit", tenant, options.WorkerSlot);
                        throw new InvalidOperationException("The Accounts projection contains duplicate transaction IDs.");
                    }
                    if (journal is not null && visible == 1)
                    {
                        var completedAt = Stopwatch.GetTimestamp();
                        metrics.Operation("deposit", tenant, "read_visible", options.WorkerSlot);
                        metrics.BusinessDuration("deposit", tenant, options.WorkerSlot, "read_visible",
                            Stopwatch.GetElapsedTime(startTimestamp, completedAt).TotalSeconds);
                        await Record(executionId, operationId, "deposit", tenant, "read_visible",
                            idempotencyKey, transactionId.ToString("D"), accountId, null);
                        metrics.CompleteOutstanding(operationId);
                        outstanding = false;
                        return;
                    }

                    await Task.Delay(options.ObserverPollInterval, observerDeadline.Token);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("The deposit was accepted but did not reach Finance and Accounts visibility before the observation deadline.");
            }
        }
        catch (OperationCanceledException)
        {
            if (!outstanding)
            {
                AddUnresolved(operationId, ref outstanding);
            }
            metrics.Cancel("deposit", tenant, options.WorkerSlot, accepted ? "read_visible" : "admission");
            metrics.Failure("deposit", tenant, options.WorkerSlot, "terminal", "cancelled");
            await Record(executionId, operationId, "deposit", tenant, "cancelled",
                idempotencyKey, null, accountId, accepted ? "accepted_not_visible" : "admission_uncertain");
            throw;
        }
        catch (AdmissionException exception)
        {
            if (exception.Uncertain)
                AddUnresolved(operationId, ref outstanding);
            if (exception.Outcome == "timeout")
                metrics.DeadlineExceeded("deposit", tenant, options.WorkerSlot, "admission");
            metrics.Failure("deposit", tenant, options.WorkerSlot, "admission", exception.Outcome);
            await Record(executionId, operationId, "deposit", tenant, exception.Outcome,
                idempotencyKey, null, accountId, exception.DetailCode);
            throw;
        }
        catch (TimeoutException)
        {
            AddUnresolved(operationId, ref outstanding);
            metrics.DeadlineExceeded("deposit", tenant, options.WorkerSlot, accepted ? "read_visible" : "admission");
            metrics.Failure("deposit", tenant, options.WorkerSlot, accepted ? "read_visible" : "admission", "missing");
            await Record(executionId, operationId, "deposit", tenant, "missing",
                idempotencyKey, null, accountId, "deadline_exceeded");
            throw;
        }
        catch
        {
            AddUnresolved(operationId, ref outstanding);
            metrics.Failure("deposit", tenant, options.WorkerSlot, accepted ? "read_visible" : "admission", "missing");
            await Record(executionId, operationId, "deposit", tenant, "missing",
                idempotencyKey, null, accountId, accepted ? "observation_error" : "admission_uncertain");
            throw;
        }
    }

    public async Task RunEndOfDayAsync(
        string tenantId, string executionId, CancellationToken cancellationToken)
    {
        tenantId = LoadTestingOptions.RequireTenant(tenantId);
        var tokens = ReadTokens(tenantId);
        var operationId = Guid.NewGuid().ToString("N");
        var idempotencyKey = $"load-v1:{options.WorkerSlot}:{Guid.NewGuid():N}";
        var correlationId = Guid.NewGuid();
        var startTimestamp = Stopwatch.GetTimestamp();
        var accepted = false;
        var outstanding = false;
        var tenant = tenantId;
        using var activity = StartActivity("eod", tenant);
        await Record(executionId, operationId, "eod", tenant, "submitted", idempotencyKey, null, null, null);
        metrics.Operation("eod", tenant, "submitted", options.WorkerSlot);

        try
        {
            var receipt = await SendAdmissionAsync<EodReceipt>(
                "eod", tenant, () =>
                {
                    var request = new HttpRequestMessage(HttpMethod.Post, "/api/ops/eod")
                    {
                        Content = JsonContent.Create(new { tenantId = tenant, correlationId })
                    };
                    request.Headers.Add("Idempotency-Key", idempotencyKey);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.Operations);
                    return request;
                },
                HttpStatusCode.Accepted, clients.Finance,
                value => value.Accepted && value.JobId != Guid.Empty &&
                    string.Equals(value.TenantId, tenant, StringComparison.Ordinal), cancellationToken);

            accepted = true;
            metrics.AddOutstanding(operationId);
            outstanding = true;
            metrics.Operation("eod", tenant, "accepted", options.WorkerSlot);
            await Record(executionId, operationId, "eod", tenant, "accepted",
                idempotencyKey, receipt.JobId.ToString("D"), null, null);

            using var observerDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            observerDeadline.CancelAfter(options.ObserverTimeout);
            while (true)
            {
                var job = await GetEodJobAsync(tenant, receipt.JobId, tokens.Operations, observerDeadline.Token);
                if (job is not null)
                {
                    if (job.JobId != receipt.JobId || !string.Equals(job.TenantId, tenant, StringComparison.Ordinal))
                        throw new InvalidOperationException("The EOD observer returned a different job or tenant.");
                    var completedAt = Stopwatch.GetTimestamp();
                    metrics.Operation("eod", tenant, "audit_persisted", options.WorkerSlot);
                    metrics.BusinessDuration("eod", tenant, options.WorkerSlot, "audit_persisted",
                        Stopwatch.GetElapsedTime(startTimestamp, completedAt).TotalSeconds);
                    await Record(executionId, operationId, "eod", tenant, "audit_persisted",
                        idempotencyKey, receipt.JobId.ToString("D"), null, null);
                    metrics.CompleteOutstanding(operationId);
                    outstanding = false;
                    return;
                }

                await Task.Delay(options.ObserverPollInterval, observerDeadline.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            AddUnresolved(operationId, ref outstanding);
            metrics.DeadlineExceeded("eod", tenant, options.WorkerSlot, "audit_persisted");
            metrics.Failure("eod", tenant, options.WorkerSlot, "audit_persisted", "missing");
            await Record(executionId, operationId, "eod", tenant, "missing",
                idempotencyKey, null, null, "observer_deadline");
            throw new TimeoutException("The EOD request was accepted but its audit job did not become visible before the observation deadline.");
        }
        catch (OperationCanceledException)
        {
            if (!outstanding)
                AddUnresolved(operationId, ref outstanding);
            metrics.Cancel("eod", tenant, options.WorkerSlot, accepted ? "audit_persisted" : "admission");
            metrics.Failure("eod", tenant, options.WorkerSlot, "terminal", "cancelled");
            await Record(executionId, operationId, "eod", tenant, "cancelled",
                idempotencyKey, null, null, accepted ? "accepted_not_visible" : "admission_uncertain");
            throw;
        }
        catch (AdmissionException exception)
        {
            if (exception.Uncertain)
                AddUnresolved(operationId, ref outstanding);
            if (exception.Outcome == "timeout")
                metrics.DeadlineExceeded("eod", tenant, options.WorkerSlot, "admission");
            metrics.Failure("eod", tenant, options.WorkerSlot, "admission", exception.Outcome);
            await Record(executionId, operationId, "eod", tenant, exception.Outcome,
                idempotencyKey, null, null, exception.DetailCode);
            throw;
        }
        catch (TimeoutException)
        {
            AddUnresolved(operationId, ref outstanding);
            metrics.DeadlineExceeded("eod", tenant, options.WorkerSlot, accepted ? "audit_persisted" : "admission");
            metrics.Failure("eod", tenant, options.WorkerSlot, accepted ? "audit_persisted" : "admission", "missing");
            await Record(executionId, operationId, "eod", tenant, "missing",
                idempotencyKey, null, null, "deadline_exceeded");
            throw;
        }
        catch
        {
            AddUnresolved(operationId, ref outstanding);
            metrics.Failure("eod", tenant, options.WorkerSlot, accepted ? "audit_persisted" : "admission", "missing");
            await Record(executionId, operationId, "eod", tenant, "missing",
                idempotencyKey, null, null, accepted ? "observation_error" : "admission_uncertain");
            throw;
        }
    }

    private long _nextAccount;

    private async Task<TReceipt> SendAdmissionAsync<TReceipt>(
        string workflow, string tenant, Func<HttpRequestMessage> createRequest,
        HttpStatusCode expectedStatus, HttpClient client, Func<TReceipt, bool> validReceipt,
        CancellationToken cancellationToken)
    {
        var uncertain = false;
        for (var attempt = 1; attempt <= options.MaxAdmissionAttempts; attempt++)
        {
            var started = Stopwatch.GetTimestamp();
            HttpStatusCode? statusCode = null;
            string retryOutcome;
            using var request = createRequest();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(options.RequestTimeout);
            metrics.ClientStarted();
            try
            {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token);
                statusCode = response.StatusCode;
                if (response.StatusCode == expectedStatus)
                {
                    uncertain = true;
                    var receipt = await response.Content.ReadFromJsonAsync<TReceipt>(JsonOptions, timeout.Token);
                    if (receipt is null || !validReceipt(receipt))
                    {
                        metrics.HttpAttempt(workflow, tenant, options.WorkerSlot, "missing",
                            Stopwatch.GetElapsedTime(started).TotalSeconds);
                        throw new AdmissionException("missing", uncertain: true, statusCode);
                    }
                    metrics.HttpAttempt(workflow, tenant, options.WorkerSlot, "success",
                        Stopwatch.GetElapsedTime(started).TotalSeconds);
                    return receipt;
                }
                var conflict = response.StatusCode == HttpStatusCode.Conflict;
                uncertain |= response.IsSuccessStatusCode || (int)response.StatusCode >= 500;
                retryOutcome = conflict ? "conflict" : uncertain ? "missing" : "rejected";
                metrics.HttpAttempt(workflow, tenant, options.WorkerSlot, retryOutcome,
                    Stopwatch.GetElapsedTime(started).TotalSeconds);
                if ((!conflict && (int)response.StatusCode < 500) || attempt == options.MaxAdmissionAttempts)
                {
                    // A conflict is a verified non-commit; unlike a 5xx, it is safe to reconcile as rejected.
                    throw new AdmissionException(conflict ? "rejected" : uncertain ? "missing" : "rejected",
                        !conflict && uncertain, statusCode);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                metrics.HttpAttempt(workflow, tenant, options.WorkerSlot, "cancelled",
                    Stopwatch.GetElapsedTime(started).TotalSeconds);
                throw;
            }
            catch (OperationCanceledException)
            {
                uncertain = true;
                metrics.HttpAttempt(workflow, tenant, options.WorkerSlot, "timeout",
                    Stopwatch.GetElapsedTime(started).TotalSeconds);
                if (attempt == options.MaxAdmissionAttempts)
                    throw new AdmissionException("timeout", uncertain: true, statusCode);
                retryOutcome = "timeout";
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException)
            {
                uncertain = true;
                metrics.HttpAttempt(workflow, tenant, options.WorkerSlot, "transport_error",
                    Stopwatch.GetElapsedTime(started).TotalSeconds);
                if (attempt == options.MaxAdmissionAttempts)
                    throw new AdmissionException("transport_error", uncertain: true, statusCode ?? (exception as HttpRequestException)?.StatusCode);
                retryOutcome = "transport_error";
            }
            catch (JsonException)
            {
                metrics.HttpAttempt(workflow, tenant, options.WorkerSlot, "missing",
                    Stopwatch.GetElapsedTime(started).TotalSeconds);
                throw new AdmissionException("missing", uncertain: true, statusCode);
            }
            finally
            {
                metrics.ClientFinished();
            }

            var backoffMs = attempt switch { 1 => 50, 2 => 150, _ => 400 };
            await Task.Delay(TimeSpan.FromMilliseconds(backoffMs + Random.Shared.Next(backoffMs / 4 + 1)), cancellationToken);
            metrics.AdmissionRetry(workflow, tenant, options.WorkerSlot, retryOutcome);
        }

        throw new AdmissionException("missing", uncertain: true);
    }

    private async Task<JournalDto?> GetJournalAsync(
        string tenant, Guid transactionId, string bearerToken, CancellationToken cancellationToken)
    {
        using var response = await SendObserverAsync(
            "deposit", tenant, clients.Finance,
            $"/diagnostics/tenants/{tenant}/journals/{transactionId:D}", bearerToken, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        EnsureObserverStatus(response);
        var journal = await response.Content.ReadFromJsonAsync<JournalDto>(JsonOptions, cancellationToken);
        if (journal is null)
            throw new InvalidOperationException("Finance returned an empty journal response.");
        return journal;
    }

    private async Task<int> GetAccountTransactionAsync(
        string tenant, Guid accountId, Guid transactionId, string bearerToken, CancellationToken cancellationToken)
    {
        using var response = await SendObserverAsync(
            "deposit", tenant, clients.Accounts,
            $"/api/accounts/{accountId:D}/transactions", bearerToken, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return 0;
        EnsureObserverStatus(response);
        var data = await response.Content.ReadFromJsonAsync<AccountTransactionsDto>(JsonOptions, cancellationToken);
        if (data is null || data.AccountId != accountId)
            throw new InvalidOperationException("Accounts returned an invalid transaction projection.");
        return data.Transactions.Count(transaction => transaction.TransactionId == transactionId);
    }

    private async Task<EodJobDto?> GetEodJobAsync(
        string tenant, Guid jobId, string bearerToken, CancellationToken cancellationToken)
    {
        using var response = await SendObserverAsync(
            "eod", tenant, clients.Finance, $"/api/ops/eod/{jobId:D}", bearerToken, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        EnsureObserverStatus(response);
        return await response.Content.ReadFromJsonAsync<EodJobDto>(JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("Finance returned an empty EOD audit response.");
    }

    private async Task<HttpResponseMessage> SendObserverAsync(
        string workflow, string tenant, HttpClient client, string path, string bearerToken, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.RequestTimeout);
        metrics.ObserverStarted();
        try
        {
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token);
            var expected = response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound;
            metrics.ObserverRequest(workflow, tenant, options.WorkerSlot,
                Stopwatch.GetElapsedTime(started).TotalSeconds, !expected);
            return response;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            metrics.ObserverRequest(workflow, tenant, options.WorkerSlot,
                Stopwatch.GetElapsedTime(started).TotalSeconds, failed: true);
            throw new TimeoutException("A bounded completion-observer request timed out.");
        }
        catch (OperationCanceledException)
        {
            metrics.ObserverRequest(workflow, tenant, options.WorkerSlot,
                Stopwatch.GetElapsedTime(started).TotalSeconds, failed: true);
            throw;
        }
        catch (HttpRequestException)
        {
            metrics.ObserverRequest(workflow, tenant, options.WorkerSlot,
                Stopwatch.GetElapsedTime(started).TotalSeconds, failed: true);
            throw;
        }
        finally
        {
            metrics.ObserverFinished();
        }
    }

    private static bool ValidDepositJournal(JournalDto journal, Guid accountId, Guid transactionId, decimal amount) =>
        journal.Id == transactionId &&
        journal.AccountId == accountId &&
        journal.Lines.Count(line => line.Account == "synthetic-cash" && line.Amount == amount) == 1 &&
        journal.Lines.Count(line => line.Account == "deposit-liability" && line.Amount == -amount) == 1 &&
        journal.Lines.Sum(line => line.Amount) == 0;

    private static void EnsureObserverStatus(HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"Completion observer returned HTTP {(int)response.StatusCode}.");
    }

    private Activity? StartActivity(string workflow, string tenant)
    {
        var activity = Activities.StartActivity("loadtest.operation", ActivityKind.Internal);
        activity?.SetTag("workflow", workflow);
        activity?.SetTag("tenant", tenant);
        activity?.SetTag("profile", LoadTestingOptions.Profile);
        activity?.SetTag("worker_slot", options.WorkerSlot);
        return activity;
    }

    private void AddUnresolved(string operationId, ref bool outstanding)
    {
        if (!outstanding)
        {
            metrics.AddOutstanding(operationId);
            outstanding = true;
        }
    }

    private Task Record(
        string executionId, string operationId, string workflow, string tenant, string stage,
        string key, string? entityId, Guid? accountId, string? detailCode) =>
        ledger.WriteAsync(new LoadTestLedgerRecord(
            executionId, operationId, workflow, tenant, stage, key, entityId,
            accountId?.ToString("D"), detailCode, DateTimeOffset.UtcNow));

    private sealed record DepositReceipt([property: JsonPropertyName("transactionId")] Guid? TransactionId);
    private sealed record EodReceipt(
        [property: JsonPropertyName("jobId")] Guid JobId,
        [property: JsonPropertyName("tenantId")] string TenantId,
        [property: JsonPropertyName("accepted")] bool Accepted);
    private sealed record EodJobDto(
        [property: JsonPropertyName("jobId")] Guid JobId,
        [property: JsonPropertyName("tenantId")] string TenantId);
    private sealed record JournalDto(
        [property: JsonPropertyName("id")] Guid Id,
        [property: JsonPropertyName("accountId")] Guid AccountId,
        [property: JsonPropertyName("lines")] List<JournalLineDto> Lines);
    private sealed record JournalLineDto(
        [property: JsonPropertyName("account")] string Account,
        [property: JsonPropertyName("amount")] decimal Amount);
    private sealed record AccountTransactionsDto(
        [property: JsonPropertyName("accountId")] Guid AccountId,
        [property: JsonPropertyName("transactions")] List<AccountTransactionDto> Transactions);
    private sealed record AccountTransactionDto([property: JsonPropertyName("transactionId")] Guid TransactionId);

    private sealed class AdmissionException(string outcome, bool uncertain, HttpStatusCode? statusCode = null)
        : Exception($"The admission request did not produce a verified receipt: HTTP {(statusCode is { } status ? $"{(int)status} ({status})" : "unavailable")}; outcome={outcome}.")
    {
        public string Outcome { get; } = outcome;
        public bool Uncertain { get; } = uncertain;
        public string DetailCode { get; } = statusCode is { } status
            ? $"http_{(int)status}_{(status == HttpStatusCode.Conflict ? "conflict" : outcome)}"
            : outcome;
    }
}
