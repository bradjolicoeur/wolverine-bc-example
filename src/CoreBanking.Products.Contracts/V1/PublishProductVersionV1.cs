using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Products.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.PublishProductVersionV1")]
public sealed record PublishProductVersionV1(
    string TenantId,
    Guid CorrelationId,
    Guid ProductId,
    int ProductVersion,
    DateOnly EffectiveFrom,
    string Currency,
    decimal AnnualInterestRate,
    string DayCountConvention) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
}
