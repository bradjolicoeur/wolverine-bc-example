using CoreBanking.Accounts.Contracts;
using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.Finance.Service;
using CoreBanking.ServiceDefaults;
using Wolverine;
using Xunit;

namespace CoreBanking.Tests;

public sealed class FinanceInvariantTests
{
    [Theory]
    [InlineData(100, -100, true)]
    [InlineData(100, -99, false)]
    public void JournalRequiresBalancedLines(decimal debit, decimal credit, bool balanced)
    {
        var journal = new GLJournalTransaction();
        var posted = SyntheticTestData.JournalPosted("finance-balance", debit, credit);

        if (balanced)
        {
            journal.Apply(posted);
            Assert.Equal(0m, journal.Lines.Sum(line => line.Amount));
        }
        else
        {
            Assert.Throws<InvalidOperationException>(() => journal.Apply(posted));
            Assert.Empty(journal.Lines);
        }
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("tenant")]
    [InlineData("issuer")]
    [InlineData("publisher")]
    [InlineData("actor")]
    [InlineData("actor_id")]
    [InlineData("actor_kind")]
    [InlineData("authenticated_service_id")]
    public void FinanceValidatesEnvelopeAuditAndCanonicalTenant(string mutation)
    {
        var message = SyntheticTestData.OpenedAccount("finance-envelope");
        var envelope = new Envelope(message)
        {
            TenantId = SyntheticTestData.DemoBankTenant,
            UserName = "teller1",
            Source = "CoreBanking.Accounts.Api"
        };
        envelope.Headers["tenant_id"] = SyntheticTestData.DemoBankTenant;
        envelope.Headers["issuer"] = SyntheticTestData.DemoIssuer;
        envelope.Headers["actor"] = "teller1";
        envelope.Headers["actor_id"] = "synthetic-subject";
        envelope.Headers["actor_kind"] = "human";
        envelope.Headers["authenticated_service_id"] = "accounts-service";
        envelope.Headers["publisher"] = "CoreBanking.Accounts.Api";

        if (mutation == "valid")
        {
            Assert.Empty(AccountOpenedHandler.ContextValidationFailures(
                message, envelope, new BankTenantRegistry(SyntheticTestData.DemoIssuer)));
            AccountOpenedHandler.ValidateContext(message, envelope, new BankTenantRegistry(SyntheticTestData.DemoIssuer));
            return;
        }

        if (mutation == "tenant")
            envelope.TenantId = "other-bank";
        else
            envelope.Headers[mutation] = mutation == "actor_id" ? "" : "untrusted";

        Assert.NotEmpty(AccountOpenedHandler.ContextValidationFailures(
            message, envelope, new BankTenantRegistry(SyntheticTestData.DemoIssuer)));
        Assert.Throws<InvalidOperationException>(() =>
            AccountOpenedHandler.ValidateContext(message, envelope, new BankTenantRegistry(SyntheticTestData.DemoIssuer)));
    }

    [Fact]
    public void AccountTransactionValidationReportsSafeFailureCodes()
    {
        var sourceEventId = Guid.NewGuid();
        var message = new AccountTransactionPostedV1(
            SyntheticTestData.DemoBankTenant,
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            1,
            sourceEventId,
            sourceEventId,
            "synthetic-diagnostic",
            SyntheticTestData.BusinessDate,
            10m,
            "USD",
            "Deposit")
        {
            SourceEventTimestamp = SyntheticTestData.EventTime,
            SourceStreamVersion = 2
        };
        var envelope = new Envelope(message)
        {
            TenantId = SyntheticTestData.DemoBankTenant,
            UserName = "teller1",
            Source = "CoreBanking.Accounts.Api"
        };
        envelope.Headers["tenant_id"] = SyntheticTestData.DemoBankTenant;
        envelope.Headers["issuer"] = SyntheticTestData.DemoIssuer;
        envelope.Headers["actor"] = "unexpected-actor";
        envelope.Headers["actor_id"] = "synthetic-subject";
        envelope.Headers["source_event_id"] = sourceEventId.ToString("D");
        envelope.Headers["actor_kind"] = "human";
        envelope.Headers["authenticated_service_id"] = "accounts-service";
        envelope.Headers["publisher"] = "CoreBanking.Accounts.Api";

        var failures = AccountTransactionPostedHandler.ContextValidationFailures(
            message, envelope, new BankTenantRegistry(SyntheticTestData.DemoIssuer));

        Assert.Equal(new[] { "actor-user-name" }, failures);
        Assert.DoesNotContain("unexpected-actor", string.Join(", ", failures), StringComparison.Ordinal);
    }
}
