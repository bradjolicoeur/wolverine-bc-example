using System.Text.Json.Serialization;
using CoreBanking.Accounts.Contracts.V1;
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
    int ContractVersion = 1)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PartyId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateOnly? BusinessDate { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AccountProductTermsSnapshotV1? Terms { get; init; }

}
