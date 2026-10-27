using CoreBanking.Accounts.Contracts;
using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Wolverine;

namespace CoreBanking.Accruals.Service.Messaging;

public static class AccountEventContext
{
    public static void Validate(AccountOpened message, Envelope envelope, BankTenantRegistry tenants)
    {
        var headers = envelope.Headers;
        var terms = message.Terms;
        if (message.ContractVersion != 1 || message.AccountId == Guid.Empty ||
            message.OpeningAmount < 0 || decimal.Round(message.OpeningAmount, 2) != message.OpeningAmount ||
            message.OpenedAt == default || message.BusinessDate is null ||
            terms is null || terms.ProductId == Guid.Empty || terms.ProductVersion <= 0 ||
            terms.EffectiveFrom > message.BusinessDate || terms.Currency != message.Currency ||
            terms.AnnualInterestRate is < 0 or > 1 ||
            terms.DayCountConvention is not ("Actual365" or "Actual360") ||
            terms.RoundingPolicy is not ("ToEven" or "AwayFromZero") ||
            terms.FeeRules is not { Length: <= 100 } ||
            terms.FeeRules.Any(fee => fee is null || string.IsNullOrWhiteSpace(fee.Code) ||
                fee.Code.Length > 64 || fee.Amount < 0 || decimal.Round(fee.Amount, 2) != fee.Amount) ||
            message.Currency is not ("USD" or "CAD" or "EUR") ||
            envelope.TenantId != message.TenantId ||
            !headers.TryGetValue("tenant_id", out var tenant) || tenant != message.TenantId ||
            !headers.TryGetValue("issuer", out var issuer) || !tenants.IsKnown(tenant, issuer) ||
            !headers.TryGetValue("actor", out var actor) || string.IsNullOrWhiteSpace(actor) ||
            actor != envelope.UserName ||
            !headers.TryGetValue("actor_id", out var subject) || string.IsNullOrWhiteSpace(subject) ||
            !headers.TryGetValue("actor_kind", out var actorKind) || actorKind != "human" ||
            !headers.TryGetValue("authenticated_service_id", out var serviceId) || serviceId != "accounts-service" ||
            headers.ContainsKey("service_token") ||
            !headers.TryGetValue("publisher", out var publisher) || publisher != "CoreBanking.Accounts.Api" ||
            envelope.Source != publisher ||
            headers.TryGetValue("source_event_id", out var sourceEventId) && sourceEventId != message.AccountId.ToString("D"))
            throw new InvalidOperationException("Untrusted Accounts opening event tenant, publisher or actor context.");
    }

    public static void Validate(AccountTransactionPostedV1 message, Envelope envelope, BankTenantRegistry tenants)
    {
        var headers = envelope.Headers;
        if (message.ContractVersion != 1 || message.AccountId == Guid.Empty ||
            message.ProductId == Guid.Empty || message.ProductVersion <= 0 ||
            message.SourceEventId == Guid.Empty || message.TransactionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(message.OperationKey) ||
            message.Amount < 0 || decimal.Round(message.Amount, 2) != message.Amount ||
            message.BusinessDate == default || message.Currency is not ("USD" or "CAD" or "EUR") ||
            message.TransactionType is not ("Deposit" or "Withdrawal" or "HoldPlaced" or "HoldReleased" or
                "InterestAccrued" or "FeeAssessed" or "InterestCapitalized") ||
            envelope.TenantId != message.TenantId ||
            !headers.TryGetValue("tenant_id", out var tenant) || tenant != message.TenantId ||
            !headers.TryGetValue("issuer", out var issuer) || !tenants.IsKnown(tenant, issuer) ||
            !headers.TryGetValue("actor", out var actor) || string.IsNullOrWhiteSpace(actor) ||
            !headers.TryGetValue("actor_id", out var subject) || string.IsNullOrWhiteSpace(subject) ||
            !headers.TryGetValue("actor_kind", out var actorKind) ||
            actorKind is not ("human" or "service") ||
            !headers.TryGetValue("authenticated_service_id", out var serviceId) || serviceId != "accounts-service" ||
            headers.ContainsKey("service_token") ||
            !headers.TryGetValue("publisher", out var publisher) || publisher != "CoreBanking.Accounts.Api" ||
            envelope.Source != publisher ||
            headers.TryGetValue("source_event_id", out var sourceEventId) &&
            sourceEventId != message.SourceEventId.ToString("D"))
            throw new InvalidOperationException("Untrusted Accounts transaction tenant, publisher or actor context.");
    }

    public static void Validate(AccountLifecycleChangedV1 message, Envelope envelope, BankTenantRegistry tenants)
    {
        var headers = envelope.Headers;
        if (message.ContractVersion != 1 || message.AccountId == Guid.Empty ||
            message.SourceEventId == Guid.Empty ||
            message.Status is not ("Open" or "Frozen" or "Dormant" or "Closed") ||
            message.BusinessDate == default || message.SourceEventTimestamp == default ||
            message.SourceStreamVersion is null or <= 0 ||
            message.CorrelationId == Guid.Empty || envelope.TenantId != message.TenantId ||
            !headers.TryGetValue("tenant_id", out var tenant) || tenant != message.TenantId ||
            !headers.TryGetValue("issuer", out var issuer) || !tenants.IsKnown(tenant, issuer) ||
            !headers.TryGetValue("actor", out var actor) || string.IsNullOrWhiteSpace(actor) ||
            actor != envelope.UserName ||
            !headers.TryGetValue("actor_id", out var subject) || string.IsNullOrWhiteSpace(subject) ||
            !headers.TryGetValue("actor_kind", out var actorKind) || actorKind != "human" ||
            !headers.TryGetValue("authenticated_service_id", out var serviceId) || serviceId != "accounts-service" ||
            headers.ContainsKey("service_token") ||
            !headers.TryGetValue("publisher", out var publisher) || publisher != "CoreBanking.Accounts.Api" ||
            envelope.Source != publisher ||
            !headers.TryGetValue("source_event_id", out var headerSource) ||
            headerSource != message.SourceEventId.ToString("D"))
            throw new InvalidOperationException("Untrusted Accounts lifecycle event tenant, publisher or actor context.");
    }

    public static void Validate(AccountAccrualPostedV1 message, Envelope envelope, BankTenantRegistry tenants)
    {
        var headers = envelope.Headers;
        if (message.ContractVersion != 1 || message.TenantId is null ||
            message.CorrelationId == Guid.Empty || message.AccountId == Guid.Empty ||
            message.ProductId == Guid.Empty || message.ProductVersion <= 0 ||
            message.SourceEventId == Guid.Empty || string.IsNullOrWhiteSpace(message.OperationKey) ||
            string.IsNullOrWhiteSpace(message.RunKey) || message.BusinessDate == default ||
            message.AccrualType is not ("InterestAccrued" or "FeeAssessed" or "InterestCapitalized") ||
            message.AccrualType == "FeeAssessed" && string.IsNullOrWhiteSpace(message.FeeCode) ||
            message.AccrualType != "FeeAssessed" && message.FeeCode is not null ||
            message.Amount < 0 || decimal.Round(message.Amount, 2) != message.Amount ||
            message.BasisBalance < 0 || message.Currency is not ("USD" or "CAD" or "EUR") ||
            message.DayCountConvention is not ("Actual365" or "Actual360") ||
            message.RoundingPolicy is not ("ToEven" or "AwayFromZero") ||
            message.CalculationVersion <= 0 || message.AccountEventTimestamp == default ||
            message.AccountEventStreamVersion is <= 0 ||
            envelope.TenantId != message.TenantId ||
            !headers.TryGetValue("tenant_id", out var tenant) || tenant != message.TenantId ||
            !headers.TryGetValue("authenticated_service_id", out var serviceId) || serviceId != "accounts-service" ||
            headers.ContainsKey("service_token") ||
            !headers.TryGetValue("actor_kind", out var actorKind) || actorKind != "service" ||
            !headers.TryGetValue("actor", out var actor) || actor != "CoreBanking.Accruals.Service" ||
            !headers.TryGetValue("actor_id", out var actorId) || actorId != "accruals-service" ||
            !headers.TryGetValue("issuer", out var issuer) || issuer != "rabbitmq" ||
            !headers.TryGetValue("publisher", out var publisher) || publisher != "CoreBanking.Accounts.Api" ||
            envelope.Source != publisher ||
            !headers.TryGetValue("source_event_id", out var headerSource) ||
            headerSource != message.SourceEventId.ToString("D") ||
            tenants.FindByTenant(tenant) is null)
            throw new InvalidOperationException("Untrusted Accounts accrual event tenant, publisher or service provenance.");
    }
}
