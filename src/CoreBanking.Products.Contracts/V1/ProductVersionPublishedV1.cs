using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Products.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.ProductVersionPublishedV1")]
public sealed record ProductVersionPublishedV1(
    string TenantId,
    Guid CorrelationId,
    Guid ProductId,
    int ProductVersion,
    DateOnly EffectiveFrom,
    string Currency,
    decimal AnnualInterestRate,
    string DayCountConvention) : IIntegrationMessageV1
{
    public ProductFeeRuleV1[] FeeRules { get; init; } = [];
    public string RoundingPolicy { get; init; } = "ToEven";
    public int ContractVersion { get; init; } = 1;
}
