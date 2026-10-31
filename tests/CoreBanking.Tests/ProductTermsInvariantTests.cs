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
    public void RejectsFeeRulesOutsideTheProductTermsInvariant(string invalidCase)
    {
        var fees = invalidCase switch
        {
            "too-many-fees" => Enumerable.Range(0, 101)
                .Select(index => new ProductFeeRuleV1($"fee-{index}", 1m)).ToArray(),
            "overlong-fee-code" => [new ProductFeeRuleV1(new string('x', 65), 1m)],
            "sub-cent-fee" => [new ProductFeeRuleV1("fee", 0.001m)],
            "null-fee-rules" => null!,
            _ => throw new ArgumentOutOfRangeException(nameof(invalidCase))
        };

        Assert.False(Terms(fees).IsValid());
    }

    private static DomainProductTerms Terms(ProductFeeRuleV1[] fees) =>
        new(SyntheticTestData.BusinessDate, "USD", 0.025m, fees, "Actual365", "ToEven");
}
