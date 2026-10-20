using CoreBanking.Products.Contracts.V1;

namespace CoreBanking.Accounts.Api;

public sealed record AccountProductTerms(Guid ProductId, int ProductVersion, DateOnly EffectiveFrom, string Currency,
    decimal AnnualInterestRate, ProductFeeRuleV1[] FeeRules, string DayCountConvention, string RoundingPolicy);

public sealed record AvailableProductVersion(int ProductVersion, AccountProductTerms Terms);

public sealed class AvailableProduct
{
    public Guid Id { get; set; }
    public bool Retired { get; set; }
    public List<AvailableProductVersion> Versions { get; set; } = [];
}
