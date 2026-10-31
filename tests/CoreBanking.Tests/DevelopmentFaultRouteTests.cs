using Aspire.Hosting;
using Aspire.Hosting.Testing;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class DevelopmentFaultRouteTests(AspireFixture fixture)
{
    [Fact]
    public async Task DevelopmentFaultRoutesRemainOffWithoutExplicitOptIn()
    {
        using var accruals = fixture.Application.CreateHttpClient("accruals-service");

        using var financeResponse = await fixture.Finance.GetAsync(
            "/api/dev/faults/eod", TestContext.Current.CancellationToken);
        using var accrualsResponse = await accruals.GetAsync(
            "/api/dev/faults/accruals/daily", TestContext.Current.CancellationToken);

        Assert.Equal(System.Net.HttpStatusCode.NotFound, financeResponse.StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, accrualsResponse.StatusCode);
    }
}
