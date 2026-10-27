using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Finance.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.ReissueStatementV1")]
public sealed record ReissueStatementV1(
    string TenantId,
    Guid CorrelationId,
    Guid StatementId,
    string Reason) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
}
