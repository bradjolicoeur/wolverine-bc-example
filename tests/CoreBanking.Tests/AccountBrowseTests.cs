using Alba;
using CoreBanking.Accounts.Api;
using CoreBanking.Accounts.Api.Features;
using CoreBanking.Accounts.Api.Persistence;
using Marten;
using Xunit;

namespace CoreBanking.Tests;

public sealed class AccountBrowseTests(ProcessSlice7Fixture fixture) : IClassFixture<ProcessSlice7Fixture>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BrowserPagesNewAccountsWithLocalProductLabelsAndObservedBalancesWithoutMixingBanks()
    {
        var productId = Guid.NewGuid();
        var partyId = Guid.NewGuid();
        var ids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray();
        var date = new DateOnly(2026, 11, 1);
        foreach (var tenant in new[] { "demobank", "harborcu" })
        {
            using var seed = fixture.Accounts.DocumentStore().LightweightSession(tenant);
            seed.Store(new ProductVersionDisplay
            {
                Id = $"{productId:D}/1", Name = $"SYNTHETIC {tenant}", ProductType = "Savings",
                FriendlyCode = "SAVE", MetadataRevision = 1
            });
            for (var index = 0; index < ids.Length; index++)
            {
                seed.Events.StartStream<DepositAccount>(ids[index], new AccountOpened(
                    10m, "USD", DateTimeOffset.UtcNow, partyId.ToString("D"),
                    new AccountProductTerms(productId, 1, date, "USD", 0.02m, [], "Actual365", "ToEven"), date),
                    new AccountDisplayReferenceAssigned($"{index + 1:D4}"));
                if (index == 2) continue;
                seed.Store(new AccountBalanceReadModel
                {
                    Id = ids[index], PartyId = partyId.ToString("D"), Currency = "USD",
                    CurrentBalance = tenant == "demobank" ? 25m + index : 70m + index,
                    Status = "Frozen", StreamVersion = 3, ProjectionPosition = 12
                });
            }
            await seed.SaveChangesAsync(Token);
        }

        foreach (var tenant in new[] { "demobank", "harborcu" })
        foreach (var role in new[] { "teller", "customer-service", "ops", "auditor" })
        {
            var first = await ReadAsync(tenant, role, 1);
            Assert.Equal(3, first.TotalItems);
            Assert.True(first.HasNextPage);
            Assert.Equal(2, first.Items.Count);
            Assert.Equal("async", first.Freshness.Kind);
            Assert.Equal(ids.Take(2), first.Items.Select(x => x.Account.AccountId));
            Assert.All(first.Items, row =>
            {
                Assert.Equal($"SYNTHETIC {tenant}", row.Account.Product.Name);
                Assert.Equal(partyId, row.Account.PartyId);
                Assert.NotNull(row.Balance);
                Assert.Equal("Frozen", row.Balance.Status);
                Assert.Equal(3, row.Balance.StreamVersion);
            });
            Assert.Equal(tenant == "demobank" ? 25m : 70m, first.Items[0].Balance!.CurrentBalance);
            var second = await ReadAsync(tenant, role, 2);
            Assert.False(second.HasNextPage);
            var pending = Assert.Single(second.Items);
            Assert.Equal(ids[2], pending.Account.AccountId);
            Assert.Null(pending.Balance);
            Assert.Empty((await ReadAsync(tenant, role, 3)).Items);
        }

        var directory = await fixture.Accounts.Scenario(s =>
        {
            s.WithRequestHeader("test-role", "auditor");
            s.Get.Url($"/api/tenants/demobank/parties/{partyId:D}/accounts?page=2&pageSize=2");
            s.StatusCodeShouldBe(200);
        });
        var existingPage = (await directory.ReadAsJsonAsync<AccountDirectoryPage<AccountDirectoryItem>>())!;
        Assert.Equal(3, existingPage.TotalItems);
        Assert.Equal(ids[2], Assert.Single(existingPage.Items).AccountId);
        await fixture.Accounts.Scenario(s =>
        {
            s.WithRequestHeader("test-role", "auditor");
            s.Get.Url($"/api/tenants/demobank/parties/{Guid.NewGuid():D}/accounts");
            s.StatusCodeShouldBe(200);
            s.ContentShouldContain("\"totalItems\":0");
        });
    }

    private async Task<AccountBrowsePage> ReadAsync(string tenant, string role, int page)
    {
        var result = await fixture.Accounts.Scenario(s =>
        {
            s.WithRequestHeader("test-role", role);
            s.WithRequestHeader("test-tenant", tenant);
            s.Get.Url($"/api/tenants/{tenant}/accounts?page={page}&pageSize=2");
            s.StatusCodeShouldBe(200);
        });
        return (await result.ReadAsJsonAsync<AccountBrowsePage>())!;
    }
}
