using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;
using System.Globalization;

namespace CoreBanking.Accruals.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.PeriodCapitalizationCompletedV1")]
public sealed record PeriodCapitalizationCompletedV1(
    string TenantId,
    Guid CorrelationId,
    Guid PeriodId,
    DateOnly BusinessDate,
    int AccountsCapitalized,
    decimal TotalCapitalized,
    string Currency) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
    public string RunKey { get; init; } = string.Empty;
    public int CalculationVersion { get; init; } = 1;
}

public static class PeriodCapitalizationIdentity
{
    public const int CalculationVersion = 1;

    public static string RootRunKey(string tenantId, DateOnly businessDate, int calculationVersion) =>
        $"{tenantId}:{businessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}:MonthEnd:calc-v{calculationVersion}";

    public static string CurrencyRunKey(string rootRunKey, string currency) =>
        $"{rootRunKey}:currency-{currency}";

    public static Guid PeriodId(string rootRunKey) => AccrualIdentity.StableGuid(rootRunKey);

    public static PeriodCapitalizationCompletedV1 CreateCompletion(
        string tenantId,
        Guid correlationId,
        string rootRunKey,
        DateOnly businessDate,
        int accountsCapitalized,
        decimal totalCapitalized,
        string currency,
        int calculationVersion) =>
        new(tenantId, correlationId, PeriodId(rootRunKey), businessDate,
            accountsCapitalized, totalCapitalized, currency)
        {
            RunKey = CurrencyRunKey(rootRunKey, currency),
            CalculationVersion = calculationVersion
        };
}
