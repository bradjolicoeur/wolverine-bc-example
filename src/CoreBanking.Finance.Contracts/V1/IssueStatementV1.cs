using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Finance.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.IssueStatementV1")]
public sealed record IssueStatementV1(
    string TenantId,
    Guid CorrelationId,
    Guid StatementId,
    Guid AccountId,
    Guid ProductId,
    int ProductVersion,
    DateOnly PeriodStart,
    DateOnly PeriodEnd) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
}
