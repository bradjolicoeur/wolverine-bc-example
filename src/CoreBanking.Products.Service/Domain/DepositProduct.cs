using CoreBanking.Products.Contracts.V1;

namespace CoreBanking.Products.Service.Domain;

public sealed record ProductTerms(DateOnly EffectiveFrom, string Currency, [property: System.Text.Json.Serialization.JsonRequired] decimal AnnualInterestRate,
    ProductFeeRuleV1[] FeeRules, string DayCountConvention, string RoundingPolicy)
{
    public bool IsValid() => EffectiveFrom != default && Currency is "USD" or "CAD" or "EUR" &&
        AnnualInterestRate is >= 0 and <= 1 && DayCountConvention is "Actual365" or "Actual360" &&
        RoundingPolicy is "ToEven" or "AwayFromZero" && FeeRules is not null && FeeRules.Length <= 100 &&
        FeeRules.All(fee => fee is not null && !string.IsNullOrWhiteSpace(fee.Code) && fee.Code.Length <= 64 &&
            fee.Amount >= 0 && decimal.Round(fee.Amount, 2) == fee.Amount) &&
        FeeRules.Select(fee => fee.Code).Distinct(StringComparer.Ordinal).Count() == FeeRules.Length;
}

public sealed record ProductDrafted(string Name);
public sealed record ProductTermsDefined(int ProductVersion, ProductTerms Terms);
public sealed record ProductVersionPublished(int ProductVersion, DateTimeOffset PublishedAt);
public sealed record ProductRetired(DateTimeOffset RetiredAt);

public sealed class ProductVersion
{
    public int Version { get; set; }
    public ProductTerms Terms { get; set; } = null!;
    public bool Published { get; set; }
}

public sealed class DepositProduct
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public bool Retired { get; set; }
    public List<ProductVersion> Versions { get; set; } = [];
    public void Apply(ProductDrafted e) => Name = e.Name;
    public void Apply(ProductTermsDefined e) => Versions.Add(new ProductVersion { Version = e.ProductVersion, Terms = e.Terms });
    public void Apply(ProductVersionPublished e) => Versions.Single(v => v.Version == e.ProductVersion).Published = true;
    public void Apply(ProductRetired e) => Retired = true;
}
