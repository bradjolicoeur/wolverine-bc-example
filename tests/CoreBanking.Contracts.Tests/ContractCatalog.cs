using System.Reflection;
using CoreBanking.Accounts.Contracts;
using CoreBanking.Accruals.Contracts.V1;
using CoreBanking.Finance.Contracts;
using CoreBanking.Party.Contracts.V1;
using CoreBanking.Products.Contracts.V1;

namespace CoreBanking.Contracts.Tests;

public static class ContractCatalog
{
    public static readonly IReadOnlyDictionary<string, Assembly> Assemblies = new Dictionary<string, Assembly>
    {
        ["Party"] = typeof(PartyEligibleV1).Assembly,
        ["Products"] = typeof(ProductVersionPublishedV1).Assembly,
        ["Accounts"] = typeof(AccountOpened).Assembly,
        ["Accruals"] = typeof(InterestAccruedV1).Assembly,
        ["Finance"] = typeof(EndOfDayRunRequested).Assembly
    };

    // This ledger is intentional: changing ownership requires an explicit architectural test change.
    public static IEnumerable<object[]> Messages =>
    [
        new object[] { "Party", "StartOnboardingV1", false },
        new object[] { "Party", "PartyEligibleV1", true },
        new object[] { "Party", "PartyIneligibleV1", true },
        new object[] { "Products", "PublishProductVersionV1", false },
        new object[] { "Products", "ProductVersionPublishedV1", true },
        new object[] { "Products", "ProductDisplayMetadataPublishedV1", true },
        new object[] { "Products", "ProductRetiredV1", true },
        new object[] { "Accounts", "AccountOpened", true },
        new object[] { "Accounts", "OpenDepositAccountV1", false },
        new object[] { "Accounts", "PostAccountTransactionV1", false },
        new object[] { "Accounts", "PostAccountAccrualV1", false },
        new object[] { "Accounts", "CapitalizeInterestV1", false },
        new object[] { "Accounts", "AccountAccrualPostedV1", true },
        new object[] { "Accounts", "AccountFrozenV1", true },
        new object[] { "Accounts", "AccountLifecycleChangedV1", true },
        new object[] { "Accounts", "AccountTransactionPostedV1", true },
        new object[] { "Accounts", "AccrualRequestedV1", true },
        new object[] { "Accounts", "AccrualBasisChangedV1", true },
        new object[] { "Accruals", "RunDailyAccrualV1", false },
        new object[] { "Accruals", "InterestAccruedV1", true },
        new object[] { "Accruals", "FeeAssessedV1", true },
        new object[] { "Accruals", "DailyAccrualCompletedV1", true },
        new object[] { "Accruals", "PeriodCapitalizationCompletedV1", true },
        new object[] { "Finance", "CloseAccountingPeriodV1", false },
        new object[] { "Finance", "IssueStatementV1", false },
        new object[] { "Finance", "ReissueStatementV1", false },
        new object[] { "Finance", "AccountingPeriodClosedV1", true },
        new object[] { "Finance", "StatementAvailableV1", true },
        new object[] { "Finance", "EndOfDayRunRequested", false }
    ];

    public static IEnumerable<object[]> CompatibilityMessages => Messages.Select(row => row[..2]);

    public static Type Find(string owner, string name) => Assemblies[owner].GetExportedTypes().Single(type => type.Name == name);
}
