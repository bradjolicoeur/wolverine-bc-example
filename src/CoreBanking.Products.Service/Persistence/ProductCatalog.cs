using CoreBanking.Products.Service.Domain;

namespace CoreBanking.Products.Service.Persistence;

public sealed record ProductVersionDocument(string Id, Guid ProductId, string Name, int ProductVersion,
    ProductTerms Terms, bool Published, bool Retired);

public static class ProductCatalog
{
    public static string VersionId(Guid productId, int version) => $"{productId:D}/{version}";
}
