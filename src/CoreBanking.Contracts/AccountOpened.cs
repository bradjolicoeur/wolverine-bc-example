namespace CoreBanking.Contracts;

// Integration contract, not the Accounts event-store representation.
public record AccountOpened(
    Guid AccountId,
    string TenantId,
    decimal OpeningAmount,
    string Currency,
    DateTimeOffset OpenedAt,
    int ContractVersion = 1);
