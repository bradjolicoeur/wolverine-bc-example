using Wolverine.Attributes;

namespace CoreBanking.Accounts.Contracts;

// Integration contract, not the Accounts event-store representation.
[MessageIdentity("CoreBanking.Contracts.AccountOpened")]
public record AccountOpened(
    Guid AccountId,
    string TenantId,
    decimal OpeningAmount,
    string Currency,
    DateTimeOffset OpenedAt,
    int ContractVersion = 1);
