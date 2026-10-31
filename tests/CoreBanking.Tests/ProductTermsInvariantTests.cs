using CoreBanking.Products.Contracts.V1;
using DomainProductTerms = CoreBanking.Products.Service.Domain.ProductTerms;
using Xunit;

namespace CoreBanking.Tests;

public sealed class ProductTermsInvariantTests
{
    [Fact]
    public void AcceptsMaximumFeeRuleCountAndCodeLength()
    {
        var fees = Enumerable.Range(0, 100)
            .Select(index => new ProductFeeRuleV1(index == 0 ? new string('x', 64) : $"fee-{index}", 1.23m))
            .ToArray();

        Assert.True(Terms(fees).IsValid());
    }

    [Theory]
    [InlineData("too-many-fees")]
    [InlineData("overlong-fee-code")]
    [InlineData("sub-cent-fee")]
    [InlineData("null-fee-rules")]
    [InlineData("duplicate-fee-code")]
    [InlineData("blank-fee-code")]
    [InlineData("negative-fee")]
    [InlineData("unsupported-currency")]
    [InlineData("rate-below-zero")]
    [InlineData("rate-above-one")]
    [InlineData("unsupported-day-count")]
    [InlineData("unsupported-rounding")]
    public void RejectsTermsOutsideTheProductTermsInvariant(string invalidCase)
    {
        var fees = invalidCase switch
        {
            "too-many-fees" => Enumerable.Range(0, 101)
                .Select(index => new ProductFeeRuleV1($"fee-{index}", 1m)).ToArray(),
            "overlong-fee-code" => [new ProductFeeRuleV1(new string('x', 65), 1m)],
            "sub-cent-fee" => [new ProductFeeRuleV1("fee", 0.001m)],
            "null-fee-rules" => null!,
            "duplicate-fee-code" => [new ProductFeeRuleV1("fee", 1m), new ProductFeeRuleV1("fee", 2m)],
            "blank-fee-code" => [new ProductFeeRuleV1(" ", 1m)],
            "negative-fee" => [new ProductFeeRuleV1("fee", -0.01m)],
            _ => []
        };

        var terms = Terms(fees);
        terms = invalidCase switch
        {
            "unsupported-currency" => terms with { Currency = "GBP" },
            "rate-below-zero" => terms with { AnnualInterestRate = -0.0001m },
            "rate-above-one" => terms with { AnnualInterestRate = 1.0001m },
            "unsupported-day-count" => terms with { DayCountConvention = "Thirty360" },
            "unsupported-rounding" => terms with { RoundingPolicy = "HalfUp" },
            _ => terms
        };

        Assert.False(terms.IsValid());
    }

    private static DomainProductTerms Terms(ProductFeeRuleV1[] fees) =>
        new(SyntheticTestData.BusinessDate, "USD", 0.025m, fees, "Actual365", "ToEven");
}
