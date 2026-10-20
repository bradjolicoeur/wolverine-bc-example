using CoreBanking.Accounts.Contracts;
using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.Finance.Service;
using CoreBanking.ServiceDefaults;
using Wolverine;
using Xunit;

namespace CoreBanking.Tests;

public sealed class FinanceInvariantTests
{
    private const string Issuer = "http://localhost:18080/realms/demobank";

    [Theory]
    [InlineData(100, -100, true)]
    [InlineData(100, -99, false)]
    public void JournalRequiresBalancedLines(decimal debit, decimal credit, bool balanced)
    {
        var journal = new GLJournalTransaction();
        var posted = new GLJournalPosted(Guid.NewGuid(), "USD",
            [new("synthetic-cash", debit), new("deposit-liability", credit)], DateTimeOffset.UtcNow);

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
        var businessDate = DateOnly.FromDateTime(DateTime.UtcNow);
        var message = new AccountOpened(Guid.NewGuid(), "demobank", 100m, "USD", DateTimeOffset.UtcNow)
        {
            PartyId = Guid.NewGuid().ToString("D"),
            BusinessDate = businessDate,
            Terms = new AccountProductTermsSnapshotV1(Guid.NewGuid(), 1, businessDate,
                "USD", 0.01m, [], "Actual365", "ToEven")
        };
        var envelope = new Envelope(message)
        {
            TenantId = "demobank",
            UserName = "teller1",
            Source = "CoreBanking.Accounts.Api"
        };
        envelope.Headers["tenant_id"] = "demobank";
        envelope.Headers["issuer"] = Issuer;
        envelope.Headers["actor"] = "teller1";
        envelope.Headers["actor_id"] = "synthetic-subject";
        envelope.Headers["actor_kind"] = "human";
        envelope.Headers["authenticated_service_id"] = "accounts-service";
        envelope.Headers["publisher"] = "CoreBanking.Accounts.Api";

        if (mutation == "valid")
        {
            AccountOpenedHandler.ValidateContext(message, envelope, new BankTenantRegistry(Issuer));
            return;
        }

        if (mutation == "tenant")
            envelope.TenantId = "other-bank";
        else
            envelope.Headers[mutation] = mutation == "actor_id" ? "" : "untrusted";

        Assert.Throws<InvalidOperationException>(() =>
            AccountOpenedHandler.ValidateContext(message, envelope, new BankTenantRegistry(Issuer)));
    }
}
