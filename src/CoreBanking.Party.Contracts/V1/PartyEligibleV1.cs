using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Party.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.PartyEligibleV1")]
public sealed record PartyEligibleV1(
    string TenantId,
    Guid CorrelationId,
    Guid PartyId,
    DateTimeOffset EligibleAt) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
}
