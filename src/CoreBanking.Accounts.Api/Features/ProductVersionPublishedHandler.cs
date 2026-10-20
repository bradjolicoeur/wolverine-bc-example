using System.Text.Json;
using CoreBanking.Accounts.Api.Messaging;
using CoreBanking.Products.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Marten;
using Wolverine;

namespace CoreBanking.Accounts.Api.Features;

public static class ProductVersionPublishedHandler
{
    public static async Task Handle(ProductVersionPublishedV1 message, Envelope envelope, IDocumentSession session, BankTenantRegistry tenants)
    {
        ProductCatalogContext.ValidateTerms(message);
        ProductCatalogContext.Validate(message.TenantId, message.ProductId, message.ContractVersion, message.CorrelationId,
            envelope, tenants, $"{message.ProductId:D}/{message.ProductVersion}");
        if (session.TenantId != message.TenantId) throw new InvalidOperationException("Product session tenant mismatch.");
        var product = await session.LoadAsync<AvailableProduct>(message.ProductId) ?? new AvailableProduct { Id = message.ProductId };
        var terms = new AccountProductTerms(message.ProductId, message.ProductVersion, message.EffectiveFrom, message.Currency,
            message.AnnualInterestRate, message.FeeRules, message.DayCountConvention, message.RoundingPolicy);
        var prior = product.Versions.SingleOrDefault(v => v.ProductVersion == message.ProductVersion);
        if (prior is not null)
        {
            if (JsonSerializer.Serialize(prior.Terms) != JsonSerializer.Serialize(terms))
                throw new InvalidOperationException("Published product terms are immutable.");
            return;
        }
        if (product.Versions.Any(v => v.ProductVersion < message.ProductVersion && v.Terms.EffectiveFrom >= message.EffectiveFrom ||
                                      v.ProductVersion > message.ProductVersion && v.Terms.EffectiveFrom <= message.EffectiveFrom))
            throw new InvalidOperationException("Product effective dates must strictly increase.");
        product.Versions.Add(new AvailableProductVersion(message.ProductVersion, terms));
        session.Store(product);
    }
}
