using System.Globalization;
using DFrame;

namespace CoreBanking.LoadTests.Worker;

[Workload("Deposit to Finance (closed full journey)")]
public sealed class DepositToFinanceWorkload(
    LoadTestScenarioRunner runner,
    string tenantId,
    string accountIds,
    string amount,
    string businessDate) : Workload
{
    private string _tenantId = string.Empty;
    private Guid[] _accountIds = [];
    private decimal _amount;
    private DateOnly _businessDate;

    public override Task SetupAsync(WorkloadContext context)
    {
        LoadTestingOptions.ValidateRequest(context.CommandMode.ToString(), context.TotalRequestCount, context.Concurrency);
        _tenantId = LoadTestingOptions.RequireTenant(tenantId);
        runner.EnsureCanStartRun(_tenantId);
        _accountIds = ParseAccountIds(accountIds);
        if (!decimal.TryParse(amount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _amount) ||
            _amount <= 0 || _amount > 1_000m || decimal.Round(_amount, 2) != _amount)
            throw new InvalidOperationException("Amount must be between 0.01 and 1,000.00 with at most two decimals.");
        if (!DateOnly.TryParseExact(businessDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _businessDate))
            throw new InvalidOperationException("businessDate must use the ISO yyyy-MM-dd format.");
        return Task.CompletedTask;
    }

    public override Task ExecuteAsync(WorkloadContext context)
    {
        return runner.RunDepositAsync(
            _tenantId, _accountIds, _amount, _businessDate,
            context.ExecutionId.ToString(), context.CancellationToken);
    }

    private static Guid[] ParseAccountIds(string value)
    {
        var ids = value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(id => Guid.TryParse(id, out var parsed)
                ? parsed
                : throw new InvalidOperationException("accountIds must be comma-separated GUIDs."))
            .ToArray();
        if (ids.Length is < 1 or > LoadTestingOptions.MaximumAccountPoolSize ||
            ids.Any(id => id == Guid.Empty) || ids.Distinct().Count() != ids.Length)
            throw new InvalidOperationException("accountIds must contain 1–32 unique, non-empty fixture IDs.");
        return ids;
    }
}

[Workload("EOD audit job (closed persistence journey)")]
public sealed class EodAuditJobWorkload(
    LoadTestScenarioRunner runner,
    string tenantId) : Workload
{
    private string _tenantId = string.Empty;

    public override Task SetupAsync(WorkloadContext context)
    {
        LoadTestingOptions.ValidateRequest(context.CommandMode.ToString(), context.TotalRequestCount, context.Concurrency);
        _tenantId = LoadTestingOptions.RequireTenant(tenantId);
        runner.EnsureCanStartRun(_tenantId);
        return Task.CompletedTask;
    }

    public override Task ExecuteAsync(WorkloadContext context) =>
        runner.RunEndOfDayAsync(_tenantId, context.ExecutionId.ToString(), context.CancellationToken);
}
