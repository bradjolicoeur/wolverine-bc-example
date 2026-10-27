using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Accounts.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.CapitalizeInterestV1")]
public sealed record CapitalizeInterestV1(
    string TenantId,
    Guid CorrelationId,
    Guid AccountId,
    Guid ProductId,
    int ProductVersion,
    Guid SourceEventId,
    DateOnly BusinessDate,
    decimal Amount,
    string Currency) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
    public string OperationKey { get; init; } = string.Empty;
    public string RunKey { get; init; } = string.Empty;
    public Guid CapitalizationBatchId { get; init; }
    public int CalculationVersion { get; init; } = 1;
    public decimal BasisBalance { get; init; }
    public string DayCountConvention { get; init; } = "Actual365";
    public string RoundingPolicy { get; init; } = "ToEven";
    public DateTimeOffset? SourceEventTimestamp { get; init; }
    public long? SourceStreamVersion { get; init; }
}
