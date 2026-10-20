using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Party.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.PartyIneligibleV1")]
public sealed record PartyIneligibleV1(
    string TenantId,
    Guid CorrelationId,
    Guid PartyId,
    DateTimeOffset IneligibleAt,
    string ReasonCode) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
}
