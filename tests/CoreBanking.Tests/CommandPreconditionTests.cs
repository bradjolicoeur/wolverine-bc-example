using System.Security.Claims;
using CoreBanking.Accounts.Api;
using CoreBanking.Accounts.Api.Features;
using CoreBanking.Products.Contracts.V1;
using CoreBanking.Products.Service.Domain;
using CoreBanking.Products.Service.Features;
using Xunit;
using DomainProductTerms = CoreBanking.Products.Service.Domain.ProductTerms;

namespace CoreBanking.Tests;

public sealed class AccountCommandPreconditionTests
{
    [Fact]
    public void TransactionPreconditionsEnforceLoadedAccountStateAndAvailableBalance()
    {
        var account = OpenAccount(100m);
        var holdId = SyntheticTestData.IdFor("account-command-preconditions/active-hold");
        account.Apply(new AccountFundsHoldPlaced(
            SyntheticTestData.IdFor("account-command-preconditions/hold-transaction"),
            SyntheticTestData.IdFor("account-command-preconditions/hold-source"),
            "synthetic-hold",
            holdId,
            30m,
            "USD",
            SyntheticTestData.BusinessDate,
            SyntheticTestData.EventTime));
        var before = Snapshot(account);

        Assert.Equal(
            AccountTransactionFailure.None,
            AccountTransactionCommand.EvaluatePreconditions(
                AccountTransactionOperation.Withdrawal, account, 70m, "USD", null));
        Assert.Equal(
            AccountTransactionFailure.None,
            AccountTransactionCommand.EvaluatePreconditions(
                AccountTransactionOperation.PlaceHold, account, 70m, "USD",
                SyntheticTestData.IdFor("account-command-preconditions/new-hold")));
        Assert.Equal(
            AccountTransactionFailure.InsufficientFunds,
            AccountTransactionCommand.EvaluatePreconditions(
                AccountTransactionOperation.Withdrawal, account, 70.01m, "USD", null));
        Assert.Equal(
            AccountTransactionFailure.InsufficientFunds,
            AccountTransactionCommand.EvaluatePreconditions(
                AccountTransactionOperation.PlaceHold, account, 70.01m, "USD",
                SyntheticTestData.IdFor("account-command-preconditions/excess-hold")));

        AssertUnchanged(before, account);
    }

    [Fact]
    public void TransactionPreconditionsRejectInvalidAccountCurrencyStateHoldAndTermsWithoutMutation()
    {
        var account = OpenAccount(100m);
        var holdId = SyntheticTestData.IdFor("account-command-preconditions/reused-hold");
        account.Apply(new AccountFundsHoldPlaced(
            SyntheticTestData.IdFor("account-command-preconditions/reused-hold-transaction"),
            SyntheticTestData.IdFor("account-command-preconditions/reused-hold-source"),
            "synthetic-hold",
            holdId,
            20m,
            "USD",
            SyntheticTestData.BusinessDate,
            SyntheticTestData.EventTime));
        var before = Snapshot(account);

        Assert.Equal(
            AccountTransactionFailure.AccountNotFound,
            AccountTransactionCommand.EvaluatePreconditions(
                AccountTransactionOperation.Deposit, null, 1m, "USD", null));
        Assert.Equal(
            AccountTransactionFailure.CurrencyMismatch,
            AccountTransactionCommand.EvaluatePreconditions(
                AccountTransactionOperation.Deposit, account, 1m, "CAD", null));
        Assert.Equal(
            AccountTransactionFailure.HoldAlreadyExists,
            AccountTransactionCommand.EvaluatePreconditions(
                AccountTransactionOperation.PlaceHold, account, 1m, "USD", holdId));
        Assert.Equal(
            AccountTransactionFailure.HoldNotFound,
            AccountTransactionCommand.EvaluatePreconditions(
                AccountTransactionOperation.ReleaseHold, account, null, "USD",
                SyntheticTestData.IdFor("account-command-preconditions/missing-hold")));
        AssertUnchanged(before, account);

        var frozen = OpenAccount(100m);
        frozen.Apply(new AccountFrozen(
            "synthetic-freeze", "synthetic-review", SyntheticTestData.BusinessDate, SyntheticTestData.EventTime));
        var frozenBefore = Snapshot(frozen);
        Assert.Equal(
            AccountTransactionFailure.AccountState,
            AccountTransactionCommand.EvaluatePreconditions(
                AccountTransactionOperation.Withdrawal, frozen, 1m, "USD", null));
        AssertUnchanged(frozenBefore, frozen);

        var closed = OpenAccount(0m);
        closed.Apply(new AccountClosed(
            "synthetic-close", "synthetic-request", SyntheticTestData.BusinessDate, SyntheticTestData.EventTime));
        var closedBefore = Snapshot(closed);
        Assert.Equal(
            AccountTransactionFailure.AccountState,
            AccountTransactionCommand.EvaluatePreconditions(
                AccountTransactionOperation.Deposit, closed, 1m, "USD", null));
        AssertUnchanged(closedBefore, closed);

        account.Terms = null;
        var missingTermsBefore = Snapshot(account);
        Assert.Equal(
            AccountTransactionFailure.ProductTermsUnavailable,
            AccountTransactionCommand.EvaluatePreconditions(
                AccountTransactionOperation.Deposit, account, 1m, "USD", null));
        AssertUnchanged(missingTermsBefore, account);
    }

    [Fact]
    public void LifecyclePreconditionsEnforceTransitionsAndCloseBoundariesWithoutMutation()
    {
        Assert.Equal(
            AccountLifecycleFailure.AccountNotFound,
            AccountLifecycleCommand.EvaluatePreconditions(AccountLifecycleOperation.Close, null));

        var open = OpenAccount(0m);
        var openBefore = Snapshot(open);
        Assert.Equal(
            AccountLifecycleFailure.InvalidTransition,
            AccountLifecycleCommand.EvaluatePreconditions(AccountLifecycleOperation.Unfreeze, open));
        Assert.Equal(
            AccountLifecycleFailure.None,
            AccountLifecycleCommand.EvaluatePreconditions(AccountLifecycleOperation.Freeze, open));
        Assert.Equal(
            AccountLifecycleFailure.None,
            AccountLifecycleCommand.EvaluatePreconditions(AccountLifecycleOperation.Close, open));
        AssertUnchanged(openBefore, open);

        var held = OpenAccount(1m);
        held.Apply(new AccountFundsHoldPlaced(
            SyntheticTestData.IdFor("account-command-preconditions/close-hold-transaction"),
            SyntheticTestData.IdFor("account-command-preconditions/close-hold-source"),
            "synthetic-close-hold",
            SyntheticTestData.IdFor("account-command-preconditions/close-hold"),
            1m,
            "USD",
            SyntheticTestData.BusinessDate,
            SyntheticTestData.EventTime));
        var heldBefore = Snapshot(held);
        Assert.Equal(
            AccountLifecycleFailure.ActiveHolds,
            AccountLifecycleCommand.EvaluatePreconditions(AccountLifecycleOperation.Close, held));
        AssertUnchanged(heldBefore, held);

        var funded = OpenAccount(1m);
        var fundedBefore = Snapshot(funded);
        Assert.Equal(
            AccountLifecycleFailure.NonzeroBalance,
            AccountLifecycleCommand.EvaluatePreconditions(AccountLifecycleOperation.Close, funded));
        AssertUnchanged(fundedBefore, funded);

        var dormant = OpenAccount(0m);
        dormant.Apply(new AccountMarkedDormant(
            "synthetic-dormant", "synthetic-inactive", SyntheticTestData.BusinessDate, SyntheticTestData.EventTime));
        var dormantBefore = Snapshot(dormant);
        Assert.Equal(
            AccountLifecycleFailure.None,
            AccountLifecycleCommand.EvaluatePreconditions(AccountLifecycleOperation.Close, dormant));
        AssertUnchanged(dormantBefore, dormant);
    }

    private static DepositAccount OpenAccount(decimal openingAmount)
    {
        var account = new DepositAccount
        {
            Id = SyntheticTestData.IdFor($"account-command-preconditions/account/{openingAmount}"),
        };
        account.Apply(new AccountOpened(
            openingAmount,
            "USD",
            SyntheticTestData.EventTime,
            SyntheticTestData.IdFor("account-command-preconditions/party").ToString("D"),
            new AccountProductTerms(
                SyntheticTestData.IdFor("account-command-preconditions/product"),
                1,
                SyntheticTestData.BusinessDate,
                "USD",
                0.02m,
                [],
                "Actual365",
                "ToEven"),
            SyntheticTestData.BusinessDate));
        return account;
    }

    private static AccountSnapshot Snapshot(DepositAccount account) =>
        new(account.Status, account.CurrentBalance, account.HeldAmount, account.Terms,
            account.LatestBusinessDate, account.Holds.OrderBy(pair => pair.Key).ToArray());

    private static void AssertUnchanged(AccountSnapshot expected, DepositAccount account)
    {
        var actual = Snapshot(account);
        Assert.Equal(expected.Status, actual.Status);
        Assert.Equal(expected.CurrentBalance, actual.CurrentBalance);
        Assert.Equal(expected.HeldAmount, actual.HeldAmount);
        Assert.Equal(expected.Terms, actual.Terms);
        Assert.Equal(expected.LatestBusinessDate, actual.LatestBusinessDate);
        Assert.Equal(expected.Holds, actual.Holds);
    }

    private sealed record AccountSnapshot(
        string Status,
        decimal CurrentBalance,
        decimal HeldAmount,
        AccountProductTerms? Terms,
        DateOnly? LatestBusinessDate,
        KeyValuePair<Guid, decimal>[] Holds);
}

public sealed class ProductCommandPreconditionTests
{
    [Fact]
    public void PublishPreconditionsAllowNewestUnpublishedVersionAndRepeatPublishedVersion()
    {
        var product = ProductWithVersions(publishedVersions: [1]);
        var before = Snapshot(product);

        var nextVersion = PublishProductVersionHandler.EvaluatePreconditions(
            product, product.Id, 2);
        Assert.Null(nextVersion.CompletedResult);
        Assert.Equal(2, nextVersion.Version?.Version);

        var repeat = PublishProductVersionHandler.EvaluatePreconditions(
            product, product.Id, 1);
        Assert.Null(repeat.Version);
        Assert.Equal(200, repeat.CompletedResult?.Status);
        Assert.Equal(product.Id, repeat.CompletedResult?.ProductId);
        Assert.Equal(1, repeat.CompletedResult?.ProductVersion);

        AssertUnchanged(before, product);
    }

    [Fact]
    public void PublishPreconditionsRejectMissingRetiredAndOutOfOrderVersionsWithoutMutation()
    {
        var product = ProductWithVersions(publishedVersions: [2]);
        var before = Snapshot(product);

        var missingProduct = PublishProductVersionHandler.EvaluatePreconditions(
            null, product.Id, 1);
        Assert.Equal(404, missingProduct.CompletedResult?.Status);
        Assert.Equal("Product version not found.", missingProduct.CompletedResult?.Error);

        var missingVersion = PublishProductVersionHandler.EvaluatePreconditions(
            product, product.Id, 3);
        Assert.Equal(404, missingVersion.CompletedResult?.Status);
        Assert.Equal("Product version not found.", missingVersion.CompletedResult?.Error);

        var olderVersion = PublishProductVersionHandler.EvaluatePreconditions(
            product, product.Id, 1);
        Assert.Equal(409, olderVersion.CompletedResult?.Status);
        Assert.Equal("Cannot publish an older version after a later one.", olderVersion.CompletedResult?.Error);
        AssertUnchanged(before, product);

        product.Apply(new ProductRetired(SyntheticTestData.EventTime));
        var retiredBefore = Snapshot(product);
        var retired = PublishProductVersionHandler.EvaluatePreconditions(
            product, product.Id, 2);
        Assert.Equal(409, retired.CompletedResult?.Status);
        Assert.Equal("Product is retired.", retired.CompletedResult?.Error);
        AssertUnchanged(retiredBefore, product);
    }

    private static DepositProduct ProductWithVersions(int[] publishedVersions)
    {
        var productId = SyntheticTestData.IdFor("product-command-preconditions/product");
        var firstDate = SyntheticTestData.BusinessDate.AddDays(-1);
        var product = new DepositProduct { Id = productId, Name = "SYNTHETIC product" };
        product.Apply(new ProductDrafted(product.Name));
        product.Apply(new ProductTermsDefined(1, Terms(firstDate)));
        product.Apply(new ProductTermsDefined(2, Terms(firstDate.AddDays(1))));
        foreach (var version in publishedVersions)
            product.Apply(new ProductVersionPublished(version, SyntheticTestData.EventTime));
        return product;
    }

    private static DomainProductTerms Terms(DateOnly effectiveFrom) =>
        new(effectiveFrom, "USD", 0.02m, [new ProductFeeRuleV1("monthly", 1.25m)],
            "Actual365", "ToEven");

    private static ProductSnapshot Snapshot(DepositProduct product) =>
        new(product.Name, product.Retired,
            product.Versions.Select(version => (version.Version, version.Published, version.Terms)).ToArray());

    private static void AssertUnchanged(ProductSnapshot expected, DepositProduct product)
    {
        var actual = Snapshot(product);
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.Retired, actual.Retired);
        Assert.Equal(expected.Versions, actual.Versions);
    }

    private sealed record ProductSnapshot(
        string Name,
        bool Retired,
        (int Version, bool Published, DomainProductTerms Terms)[] Versions);
}

public sealed class AccountReadAccessInvariantTests
{
    [Fact]
    public void CustomerReadRequiresMatchingPartyAndNonCustomerReadDoesNotUseOwnershipGuard()
    {
        var partyId = SyntheticTestData.IdFor("account-read-access/customer-party").ToString("D");
        var account = new DepositAccount { PartyId = partyId };
        var customer = Principal("customer", partyId);

        Assert.True(AccountReadAccess.OwnedWhenCustomer(customer, account));
        Assert.False(AccountReadAccess.OwnedWhenCustomer(Principal("customer", "other-party"), account));
        Assert.False(AccountReadAccess.OwnedWhenCustomer(Principal("customer", null), account));
        Assert.False(AccountReadAccess.OwnedWhenCustomer(customer, new DepositAccount()));
        Assert.True(AccountReadAccess.OwnedWhenCustomer(Principal("teller", null), new DepositAccount()));
    }

    private static ClaimsPrincipal Principal(string role, string? partyId)
    {
        var claims = new List<Claim> { new(ClaimTypes.Role, role) };
        if (partyId is not null)
            claims.Add(new Claim("party_id", partyId));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "synthetic-test"));
    }
}
