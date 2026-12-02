using CoreBanking.ServiceDefaults;
using Wolverine;

namespace CoreBanking.Accounts.Api.Messaging;

public static class AccountAccrualCommandContext
{
    public static void Validate(
        string tenantId,
        Guid correlationId,
        Guid accountId,
        Guid productId,
        int productVersion,
        string operationKey,
        Guid sourceEventId,
        string runKey,
        DateOnly businessDate,
        string accrualType,
        decimal amount,
        string currency,
        decimal basisBalance,
        string dayCountConvention,
        string roundingPolicy,
        int calculationVersion,
        string? feeCode,
        Envelope envelope,
        BankTenantRegistry tenants)
    {
        var headers = envelope.Headers;
        if (string.IsNullOrWhiteSpace(tenantId) || correlationId == Guid.Empty ||
            accountId == Guid.Empty || productId == Guid.Empty || productVersion <= 0 ||
            string.IsNullOrWhiteSpace(operationKey) || operationKey.Length > 200 ||
            sourceEventId == Guid.Empty || string.IsNullOrWhiteSpace(runKey) ||
            businessDate == default || amount < 0 || decimal.Round(amount, 2) != amount ||
            basisBalance < 0 ||
            currency is not ("USD" or "CAD" or "EUR") ||
            accrualType is not ("InterestAccrued" or "FeeAssessed" or "InterestCapitalized") ||
            accrualType == "FeeAssessed" && string.IsNullOrWhiteSpace(feeCode) ||
            accrualType != "FeeAssessed" && feeCode is not null ||
            dayCountConvention is not ("Actual365" or "Actual360") ||
            roundingPolicy is not ("ToEven" or "AwayFromZero") ||
            calculationVersion <= 0 || envelope.TenantId != tenantId ||
            tenants.FindByTenant(tenantId) is null ||
            !headers.TryGetValue("tenant_id", out var envelopeTenant) || envelopeTenant != tenantId ||
            !headers.TryGetValue("publisher", out var publisher) || publisher != "CoreBanking.Accruals.Service" ||
            envelope.Source != publisher ||
            !headers.TryGetValue("authenticated_service_id", out var serviceId) || serviceId != "accruals-service" ||
            headers.ContainsKey("service_token") ||
            !headers.TryGetValue("actor_kind", out var actorKind) || actorKind != "service" ||
            !headers.TryGetValue("actor", out var actor) || actor != "CoreBanking.Accruals.Service" ||
            !headers.TryGetValue("actor_id", out var actorId) || actorId != "accruals-service" ||
            !headers.TryGetValue("issuer", out var issuer) || issuer != "rabbitmq" ||
            !headers.TryGetValue("source_event_id", out var headerSource) || headerSource != sourceEventId.ToString("D"))
            throw new InvalidOperationException("Untrusted Accruals command tenant, publisher or service provenance.");
    }
}
