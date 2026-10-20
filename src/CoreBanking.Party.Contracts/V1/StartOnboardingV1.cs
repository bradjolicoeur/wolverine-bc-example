using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Party.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.StartOnboardingV1")]
public sealed record StartOnboardingV1(
    string TenantId,
    Guid CorrelationId,
    Guid PartyId,
    string PartyKind,
    string DisplayName) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
}
