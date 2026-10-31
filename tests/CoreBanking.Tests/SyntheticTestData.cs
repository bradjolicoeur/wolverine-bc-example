using System.Security.Cryptography;
using System.Text;
using CoreBanking.Accounts.Contracts;
using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.Finance.Service;

namespace CoreBanking.Tests;

internal static class SyntheticTestData
{
    public const string DemoBankTenant = "demobank";
    public const string HarborCreditUnionTenant = "harborcu";
    public const string DemoIssuer = "http://localhost:18080/realms/demobank";
    public static readonly DateOnly BusinessDate = new(2026, 10, 31);
    public static readonly DateTimeOffset EventTime = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);

    public static bool IsApprovedRealm(string realm) =>
        realm is DemoBankTenant or HarborCreditUnionTenant;

    public static string RealmFixturePath(string realm)
    {
        if (!IsApprovedRealm(realm))
            throw new ArgumentOutOfRangeException(nameof(realm), "Only the synthetic bank realm fixtures are allowed.");

        return Path.Combine(AppContext.BaseDirectory, $"{realm}-realm.json");
    }

    public static Guid IdFor(string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"CoreBanking.Tests/{purpose}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    public static Guid NewEntityId() => Guid.NewGuid();

    public static string NewUniqueResourceName(string label)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        return $"synthetic-{label}-{Guid.NewGuid():N}";
    }

    public static string PartyName(Guid partyId, bool approved) =>
        $"SYNTHETIC {(approved ? "APPROVE" : "REJECT")} {partyId:N}";

    public static string PartyDocument(Guid partyId, bool approved) =>
        $"DEMO-{(approved ? "APPROVE" : "REJECT")}-{partyId:N}";

    public static AccountOpened OpenedAccount(string purpose)
    {
        var effectiveDate = BusinessDate;
        return new AccountOpened(
            IdFor($"{purpose}/account"),
            DemoBankTenant,
            100m,
            "USD",
            EventTime)
        {
            PartyId = IdFor($"{purpose}/party").ToString("D"),
            BusinessDate = effectiveDate,
            Terms = new AccountProductTermsSnapshotV1(
                IdFor($"{purpose}/product"),
                1,
                effectiveDate,
                "USD",
                0.01m,
                [],
                "Actual365",
                "ToEven")
        };
    }

    public static GLJournalPosted JournalPosted(
        string purpose,
        decimal debit,
        decimal credit) =>
        new(
            IdFor($"{purpose}/account"),
            "USD",
            [new("synthetic-cash", debit), new("deposit-liability", credit)],
            EventTime,
            ProductId: IdFor($"{purpose}/product"),
            ProductVersion: 1,
            BusinessDate: BusinessDate,
            SourceEventId: IdFor($"{purpose}/source-event"),
            TransactionId: IdFor($"{purpose}/transaction"),
            SourceFactType: "SyntheticTestPosting",
            OperationKey: "synthetic-test-posting",
            SourceEventTimestamp: EventTime.AddMinutes(-1),
            SourceStreamVersion: 1);
}
