using CoreBanking.Products.Contracts.V1;
using DomainProductTerms = CoreBanking.Products.Service.Domain.ProductTerms;
using CoreBanking.Products.Service.Domain;
using Xunit;

namespace CoreBanking.Tests;

public sealed class ProductDomainInvariantTests
{
    [Fact]
    public void AppendsVersionFactsAndAppliesPublicationAndRetirementState()
    {
        var productId = SyntheticTestData.IdFor("product-domain/product");
        var firstEffectiveDate = new DateOnly(2024, 2, 29);
        var secondEffectiveDate = firstEffectiveDate.AddDays(1);
        var firstTerms = Terms(firstEffectiveDate, 0.02m, "ToEven");
        var secondTerms = Terms(secondEffectiveDate, 0.03m, "AwayFromZero");
        var product = new DepositProduct { Id = productId };

        product.Apply(new ProductDrafted("SYNTHETIC product"));
        product.Apply(new ProductTermsDefined(1, firstTerms));
        product.Apply(new ProductTermsDefined(2, secondTerms));
        product.Apply(new ProductVersionPublished(
            1, SyntheticTestData.EventTime));

        Assert.Equal(productId, product.Id);
        Assert.Equal("SYNTHETIC product", product.Name);
        Assert.Collection(
            product.Versions,
            version =>
            {
                Assert.Equal(1, version.Version);
                Assert.Equal(firstEffectiveDate, version.Terms.EffectiveFrom);
                Assert.Equal(0.02m, version.Terms.AnnualInterestRate);
                Assert.True(version.Published);
            },
            version =>
            {
                Assert.Equal(2, version.Version);
                Assert.Equal(secondEffectiveDate, version.Terms.EffectiveFrom);
                Assert.Equal(0.03m, version.Terms.AnnualInterestRate);
                Assert.False(version.Published);
            });

        product.Apply(new ProductVersionPublished(
            2, SyntheticTestData.EventTime.AddMinutes(1)));
        product.Apply(new ProductRetired(SyntheticTestData.EventTime.AddMinutes(2)));

        Assert.True(product.Retired);
        Assert.All(product.Versions, version => Assert.True(version.Published));
        Assert.Equal("AwayFromZero", product.Versions[1].Terms.RoundingPolicy);
    }

    private static DomainProductTerms Terms(DateOnly effectiveFrom, decimal annualRate, string roundingPolicy) =>
        new(effectiveFrom, "USD", annualRate, [new ProductFeeRuleV1("monthly", 1.25m)],
            "Actual365", roundingPolicy);
}
