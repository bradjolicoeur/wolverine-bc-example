using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Accruals.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.FeeAssessedV1")]
public sealed record FeeAssessedV1(
    string TenantId,
    Guid CorrelationId,
    Guid AccrualRunId,
    Guid AccountId,
    Guid ProductId,
    int ProductVersion,
    Guid SourceEventId,
    DateOnly BusinessDate,
    decimal Amount,
    string Currency,
    string FeeCode) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
    public string RunKey { get; init; } = string.Empty;
    public decimal BasisBalance { get; init; }
    public string DayCountConvention { get; init; } = "Actual365";
    public string RoundingPolicy { get; init; } = "ToEven";
    public int CalculationVersion { get; init; } = 1;
    public DateTimeOffset? SourceEventTimestamp { get; init; }
    public long? SourceStreamVersion { get; init; }
}
