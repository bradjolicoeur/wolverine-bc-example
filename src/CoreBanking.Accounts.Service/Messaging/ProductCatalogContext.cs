using CoreBanking.Products.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Wolverine;

namespace CoreBanking.Accounts.Api.Messaging;

public static class ProductCatalogContext
{
    public static void Validate(string tenantId, Guid productId, int contractVersion, Guid correlationId,
        Envelope envelope, BankTenantRegistry tenants, string sourceEventId)
    {
        var headers = envelope.Headers;
        if (contractVersion != 1 || productId == Guid.Empty || correlationId == Guid.Empty || envelope.TenantId != tenantId ||
            !headers.TryGetValue("tenant_id", out var tenant) || tenant != tenantId ||
            !headers.TryGetValue("issuer", out var issuer) || !tenants.IsKnown(tenant, issuer) ||
            !headers.TryGetValue("actor", out var actor) || string.IsNullOrWhiteSpace(actor) || actor != envelope.UserName ||
            !headers.TryGetValue("actor_id", out var subject) || string.IsNullOrWhiteSpace(subject) ||
            !headers.TryGetValue("actor_kind", out var kind) || kind != "human" ||
            !headers.TryGetValue("authenticated_service_id", out var service) || service != "products-service" ||
            headers.ContainsKey("service_token") ||
            !headers.TryGetValue("source_event_id", out var source) || source != sourceEventId ||
            !headers.TryGetValue("publisher", out var publisher) || publisher != "CoreBanking.Products.Service" || envelope.Source != publisher)
            throw new InvalidOperationException("Untrusted product catalog tenant, publisher or actor context.");
    }

    public static void ValidateDisplayMetadata(ProductDisplayMetadataPublishedV1 message)
    {
        if (message.ProductId == Guid.Empty || message.ProductVersion <= 0 || message.MetadataRevision < 0 ||
            string.IsNullOrWhiteSpace(message.Name) || message.Name.Length > 200 ||
            message.MetadataRevision > 0 && (message.ProductType is not ("Checking" or "Savings") ||
                message.FriendlyCode is not { Length: >= 2 and <= 20 } ||
                message.FriendlyCode.Any(c => c is not (>= 'A' and <= 'Z') and not (>= '0' and <= '9') and not '-')) ||
            message.MetadataRevision == 0 && (message.ProductType is not null || message.FriendlyCode is not null))
            throw new InvalidOperationException("Invalid product display metadata.");
    }

    public static void ValidateTerms(ProductVersionPublishedV1 message)
    {
        if (message.ProductVersion <= 0 || message.EffectiveFrom == default || message.Currency is not ("USD" or "CAD" or "EUR") ||
            message.AnnualInterestRate is < 0 or > 1 || message.DayCountConvention is not ("Actual365" or "Actual360") ||
            message.RoundingPolicy is not ("ToEven" or "AwayFromZero") || message.FeeRules is null || message.FeeRules.Length > 100 ||
            message.FeeRules.Any(f => f is null || string.IsNullOrWhiteSpace(f.Code) || f.Code.Length > 64 || f.Amount < 0 || decimal.Round(f.Amount, 2) != f.Amount) ||
            message.FeeRules.Select(f => f.Code).Distinct(StringComparer.Ordinal).Count() != message.FeeRules.Length)
            throw new InvalidOperationException("Invalid published product terms.");
    }
}
