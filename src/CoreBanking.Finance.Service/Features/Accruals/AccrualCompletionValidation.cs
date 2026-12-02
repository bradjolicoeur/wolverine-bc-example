using CoreBanking.Accruals.Contracts.V1;
using CoreBanking.Accruals.Contracts;
using CoreBanking.ServiceDefaults;
using Wolverine;

namespace CoreBanking.Finance.Service;

public static class AccrualCompletionValidation
{
    public static void Validate(DailyAccrualCompletedV1 message, Envelope envelope, BankTenantRegistry tenants)
    {
        ValidateEnvelope(envelope, message.TenantId, tenants);
        var emptyBatch = message.ProductId == Guid.Empty && message.ProductVersion == 0;
        var validEmptyBatch = emptyBatch && message.AccountsProcessed == 0 &&
                              message.TotalInterest == 0 && message.TotalFees == 0 &&
                              message.RunKey.EndsWith($":empty:currency-{message.Currency}", StringComparison.Ordinal);
        if (message.ContractVersion != 1 || message.AccrualRunId == Guid.Empty ||
            message.CorrelationId == Guid.Empty ||
            (!emptyBatch && (message.ProductId == Guid.Empty || message.ProductVersion <= 0)) ||
            emptyBatch && !validEmptyBatch ||
            message.BusinessDate == default || message.AccountsProcessed < 0 ||
            message.TotalInterest < 0 || decimal.Round(message.TotalInterest, 2) != message.TotalInterest ||
            message.TotalFees < 0 || decimal.Round(message.TotalFees, 2) != message.TotalFees ||
            message.Currency is not ("USD" or "CAD" or "EUR") ||
            string.IsNullOrWhiteSpace(message.RunKey) || message.CalculationVersion <= 0)
            throw new InvalidOperationException("Invalid daily accrual completion contract.");
    }

    public static void Validate(
        PeriodCapitalizationCompletedV1 message, Envelope envelope, BankTenantRegistry tenants)
    {
        ValidateEnvelope(envelope, message.TenantId, tenants);
        var rootRunKey = PeriodCapitalizationIdentity.RootRunKey(
            message.TenantId, message.BusinessDate, message.CalculationVersion);
        if (message.ContractVersion != 1 || message.PeriodId == Guid.Empty ||
            message.CorrelationId == Guid.Empty || message.BusinessDate == default ||
            message.BusinessDate.Day != DateTime.DaysInMonth(message.BusinessDate.Year, message.BusinessDate.Month) ||
            message.AccountsCapitalized < 0 || message.TotalCapitalized < 0 ||
            (message.AccountsCapitalized == 0) != (message.TotalCapitalized == 0) ||
            decimal.Round(message.TotalCapitalized, 2) != message.TotalCapitalized ||
            message.Currency is not ("USD" or "CAD" or "EUR") ||
            message.CalculationVersion != PeriodCapitalizationIdentity.CalculationVersion ||
            message.PeriodId != AccrualIdentity.StableGuid(rootRunKey) ||
            message.CorrelationId != AccrualIdentity.StableGuid(rootRunKey) ||
            message.RunKey != PeriodCapitalizationIdentity.CurrencyRunKey(rootRunKey, message.Currency))
            throw new InvalidOperationException("Invalid period capitalization completion contract.");
    }

    public static void ValidateContext(
        DailyAccrualCompletedV1 message, Envelope envelope, BankTenantRegistry tenants, IMessageContext context)
    {
        Validate(message, envelope, tenants);
        ValidateTenant(message.TenantId, envelope, context.TenantId);
    }

    public static void ValidateContext(
        PeriodCapitalizationCompletedV1 message, Envelope envelope, BankTenantRegistry tenants, IMessageContext context)
    {
        Validate(message, envelope, tenants);
        ValidateTenant(message.TenantId, envelope, context.TenantId);
    }

    private static void ValidateEnvelope(Envelope envelope, string tenantId, BankTenantRegistry tenants)
    {
        var headers = envelope.Headers;
        if (string.IsNullOrWhiteSpace(tenantId) ||
            envelope.TenantId != tenantId ||
            !headers.TryGetValue("tenant_id", out var tenant) || tenant != tenantId)
            throw new InvalidOperationException("Untrusted accrual completion tenant context.");

        if (!headers.TryGetValue("issuer", out var issuer) || issuer != "rabbitmq" ||
            tenants.FindByTenant(tenant) is null)
            throw new InvalidOperationException("Untrusted accrual completion tenant issuer.");

        if (!headers.TryGetValue("actor_kind", out var actorKind) || actorKind != "service" ||
            !headers.TryGetValue("actor", out var actor) || actor != "CoreBanking.Accruals.Service" ||
            !headers.TryGetValue("actor_id", out var actorId) || actorId != "accruals-service")
            throw new InvalidOperationException("Untrusted accrual completion actor context.");

        if (!headers.TryGetValue("authenticated_service_id", out var serviceId) || serviceId != "accruals-service" ||
            headers.ContainsKey("service_token"))
            throw new InvalidOperationException("Untrusted accrual completion authenticated service.");

        if (!headers.TryGetValue("publisher", out var publisher) || publisher != "CoreBanking.Accruals.Service")
            throw new InvalidOperationException("Untrusted accrual completion publisher.");

        if (envelope.Source != publisher)
            throw new InvalidOperationException("Accrual completion source does not match its publisher.");
    }

    private static void ValidateTenant(string tenantId, Envelope envelope, string? contextTenant)
    {
        if (envelope.TenantId != tenantId || contextTenant != tenantId)
            throw new InvalidOperationException("Finance message context tenant does not match the accrual completion.");
    }
}
