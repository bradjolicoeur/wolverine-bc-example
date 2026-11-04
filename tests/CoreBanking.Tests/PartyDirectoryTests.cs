using Alba;
using CoreBanking.Party.Api.Domain;
using CoreBanking.Party.Api.Features;
using CoreBanking.Party.Api.Persistence;
using Marten;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
using PartyAggregate = CoreBanking.Party.Api.Domain.Party;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class PartyDirectoryTests(AspireFixture fixture, PartyProductProductionHttpFixture contexts)
    : IClassFixture<PartyProductProductionHttpFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;
    private readonly IdentityProbe _identity = new(fixture);

    [Fact]
    public async Task StaffSearchUsesPreferredLegalAndSyntheticNamesWithEligibilityBeforeCountAndPaging()
    {
        var firstId = Guid.Parse("00000000-0000-0000-0000-000000000101");
        var secondId = Guid.Parse("00000000-0000-0000-0000-000000000102");
        var pendingId = Guid.Parse("00000000-0000-0000-0000-000000000103");
        var ineligibleId = Guid.Parse("00000000-0000-0000-0000-000000000104");
        var profile = new PartyProfileData("person", "Renée   Example Legal", "Duplicate Display",
            "Renee Trading", [new ProfileAddress("residential", "private street", "Portland", "US")],
            [new ProfileContact("email", "private@example.invalid")]);

        await SeedEntryAsync("demobank", firstId, profile, "Eligible", "DEMO-1234");
        await SeedEntryAsync("demobank", secondId, profile with { Addresses = null }, "Eligible", null);
        await SeedEntryAsync("demobank", pendingId, profile, "Pending", "DEMO-1111");
        await SeedEntryAsync("demobank", ineligibleId, profile, "Ineligible", "DEMO-2222");

        var ops = await _identity.TokenAsync("demobank", "ops");
        var accented = await GetAsync(contexts.Party,
            "/api/tenants/demobank/parties?query=REN%C3%89E&eligibility=eligible&page=1&pageSize=1", ops, 200);
        var page = await accented.ReadAsJsonAsync<PartyDirectoryPage<PartyDirectoryItem>>();
        Assert.Equal(2, page!.TotalItems);
        Assert.Single(page.Items);
        Assert.Equal(firstId, page.Items[0].PartyId);
        Assert.True(page.HasNextPage);
        Assert.Equal("Duplicate Display", page.Items[0].DisplayName);
        Assert.Equal("DEMO-****1234", page.Items[0].SyntheticDocumentReference);
        Assert.Equal("••1234", page.Items[0].MaskedReference);
        Assert.Equal("Portland", page.Items[0].Locality!.City);
        Assert.Equal("Eligible", page.Items[0].Eligibility);

        var defaults = await GetAsync(contexts.Party,
            "/api/tenants/demobank/parties?query=renee", ops, 200);
        Assert.Equal(2, (await defaults.ReadAsJsonAsync<PartyDirectoryPage<PartyDirectoryItem>>())!.TotalItems);

        var unaccented = await GetAsync(contexts.Party,
            "/api/tenants/demobank/parties?query=renee&eligibility=all&page=1&pageSize=100", ops, 200);
        var all = await unaccented.ReadAsJsonAsync<PartyDirectoryPage<PartyDirectoryItem>>();
        Assert.Equal(4, all!.TotalItems);
        Assert.Equal(new[] { firstId, secondId, pendingId, ineligibleId }, all.Items.Select(item => item.PartyId));
        Assert.Null(all.Items[1].Locality);
        Assert.Null(all.Items[1].SyntheticDocumentReference);
        Assert.Null(all.Items[1].MaskedReference);

        var preferredName = await GetAsync(contexts.Party,
            "/api/tenants/demobank/parties?query=duplicate&eligibility=eligible", ops, 200);
        Assert.Equal(2, (await preferredName.ReadAsJsonAsync<PartyDirectoryPage<PartyDirectoryItem>>())!.TotalItems);
        var wildcard = await GetAsync(contexts.Party,
            "/api/tenants/demobank/parties?query=%25_&eligibility=all", ops, 200);
        Assert.Equal(0, (await wildcard.ReadAsJsonAsync<PartyDirectoryPage<PartyDirectoryItem>>())!.TotalItems);
        var maximumLength = await GetAsync(contexts.Party,
            "/api/tenants/demobank/parties?query=" + new string('x', 120), ops, 200);
        Assert.Equal(0, (await maximumLength.ReadAsJsonAsync<PartyDirectoryPage<PartyDirectoryItem>>())!.TotalItems);

        var responseText = await unaccented.ReadAsTextAsync();
        Assert.DoesNotContain("private@example.invalid", responseText, StringComparison.Ordinal);
        Assert.DoesNotContain("private street", responseText, StringComparison.Ordinal);
        Assert.DoesNotContain("taxIdentifiers", responseText, StringComparison.OrdinalIgnoreCase);

        var summary = await GetAsync(contexts.Party,
            $"/api/tenants/demobank/parties/{firstId:D}/summary", ops, 200);
        var summaryBody = await summary.ReadAsJsonAsync<PartySummaryResponse>();
        Assert.Equal(firstId, summaryBody!.PartyId);
        Assert.Equal("transactional", summaryBody.Freshness.Kind);
        await SendAsync(contexts.Party, "GET", $"/api/tenants/demobank/parties/{firstId:D}/profile", ops, 403);

        var customer = await _identity.TokenAsync("demobank", "customer");
        await GetAsync(contexts.Party,
            "/api/tenants/demobank/parties?query=renee", customer, 403);
        await GetAsync(contexts.Party,
            $"/api/tenants/demobank/parties/{firstId:D}/summary", customer, 403);

        var otherBankOps = await _identity.TokenAsync("harborcu", "ops");
        var isolated = await GetAsync(contexts.Party,
            "/api/tenants/harborcu/parties?query=renee&eligibility=all", otherBankOps, 200);
        Assert.Empty((await isolated.ReadAsJsonAsync<PartyDirectoryPage<PartyDirectoryItem>>())!.Items);
        await GetAsync(contexts.Party,
            $"/api/tenants/harborcu/parties/{firstId:D}/summary", otherBankOps, 404);

        foreach (var invalidQuery in new[]
                 {
                     "?query=r", "?query=%20renee", "?query=" + new string('x', 121),
                     "?query=renee&eligibility=unknown", "?query=renee&unknown=1",
                     "?query=renee&page=0", "?query=renee&pageSize=101",
                     "?query=renee&page=", "?query=renee&eligibility=",
                     "?query=renee&page=1&page=2", "?query=renee&page=2147483647&pageSize=100"
                 })
            await GetAsync(contexts.Party, "/api/tenants/demobank/parties" + invalidQuery, ops, 400);
    }

    [Fact]
    public async Task ProfileAndKycConcurrentUpdatesRemainIndependentAndKycRetryIsIdempotent()
    {
        var partyId = Guid.NewGuid();
        var caseId = Guid.NewGuid();
        var name = "SYNTHETIC APPROVE directory concurrency";
        var document = $"DEMO-APPROVE-{partyId:N}";
        using (var session = contexts.Party.DocumentStore().LightweightSession("demobank"))
        {
            var now = DateTimeOffset.UtcNow;
            session.Events.StartStream<PartyAggregate>(partyId, new PartyRegistered(caseId, now));
            session.Events.StartStream<OnboardingCase>(caseId, new OnboardingStarted(partyId, name, document, now));
            session.Store(PartyDirectoryMaterializer.Create(partyId, null, name, document, "Pending", null));
            await session.SaveChangesAsync(Cancellation);
        }

        var teller = await _identity.TokenAsync("demobank", "teller");
        var profile = new PartyProfileData("person", "SYNTHETIC Legal Concurrency Name", "Preferred Concurrency Name",
            Addresses: [new ProfileAddress("residential", "not returned", "Portland", "US")]);
        var profileUpdate = SendAsync(contexts.Party, "PUT",
            $"/api/tenants/demobank/parties/{partyId:D}/profile", teller, 200,
            new UpdatePartyProfileRequest(profile));
        var kyc = SendAsync(contexts.Party, "POST",
            $"/api/tenants/demobank/parties/{partyId:D}/kyc", teller, 202);
        await Task.WhenAll(profileUpdate, kyc);

        await DurabilityProbe.UntilAsync(async () =>
        {
            var summary = await GetAsync(contexts.Party,
                $"/api/tenants/demobank/parties/{partyId:D}/summary", teller, 200);
            var item = await summary.ReadAsJsonAsync<PartySummaryResponse>();
            return item?.Eligibility == "Eligible" && item.DisplayName == "Preferred Concurrency Name";
        }, "Concurrent Party profile and KYC directory updates");

        await SendAsync(contexts.Party, "POST", $"/api/tenants/demobank/parties/{partyId:D}/kyc", teller, 202);
        await DurabilityProbe.UntilAsync(async () =>
        {
            using var query = contexts.Party.DocumentStore().QuerySession("demobank");
            var party = await query.Events.AggregateStreamAsync<PartyAggregate>(partyId, token: Cancellation);
            return party?.State == "Eligible" && party.Version == 2;
        }, "Idempotent KYC replay without duplicate Party screening event");
    }

    [Fact]
    public async Task RegistrationRetryAndDirectoryBackfillPreserveTheCurrentProfile()
    {
        var partyId = Guid.NewGuid();
        var name = $"SYNTHETIC APPROVE backfill {partyId:N}";
        var document = $"DEMO-APPROVE-{partyId:N}";
        var initial = new PartyProfileData("person", "SYNTHETIC Initial Legal Name", "Initial Preferred Name");
        var request = new RegisterPartyRequest(name, document, partyId, initial);
        var teller = await _identity.TokenAsync("demobank", "teller");
        var key = $"party-directory-{partyId:N}";

        var registered = await SendAsync(contexts.Party, "POST", "/api/tenants/demobank/parties", teller,
            201, request, key);
        var first = await registered.ReadAsJsonAsync<RegisterPartyResponse>();
        Assert.NotNull(first);

        var replacement = new PartyProfileData("person", "SYNTHETIC Current Legal Name", "Current Preferred Name",
            Addresses: [new ProfileAddress("residential", "private street", "Vancouver", "CA")]);
        await SendAsync(contexts.Party, "PUT", $"/api/tenants/demobank/parties/{partyId:D}/profile", teller,
            200, new UpdatePartyProfileRequest(replacement));

        var replay = await SendAsync(contexts.Party, "POST", "/api/tenants/demobank/parties", teller,
            201, request, key);
        var repeated = await replay.ReadAsJsonAsync<RegisterPartyResponse>();
        Assert.Equal(first!.OnboardingCaseId, repeated!.OnboardingCaseId);
        Assert.Equal(first.PartyId, repeated.PartyId);
        await SendAsync(contexts.Party, "POST", $"/api/tenants/demobank/parties/{partyId:D}/kyc", teller, 202);

        await DurabilityProbe.UntilAsync(async () =>
        {
            var summary = await GetAsync(contexts.Party,
                $"/api/tenants/demobank/parties/{partyId:D}/summary", teller, 200);
            return (await summary.ReadAsJsonAsync<PartySummaryResponse>())?.Eligibility == "Eligible";
        }, "Registration's KYC decision before Party directory backfill");

        using (var session = contexts.Party.DocumentStore().LightweightSession("demobank"))
        {
            session.Delete<PartyDirectoryEntry>(partyId);
            await session.SaveChangesAsync(Cancellation);
        }

        var backfill = contexts.Party.Services.GetServices<IHostedService>()
            .OfType<PartyDirectoryBackfillService>().Single();
        await backfill.StartAsync(Cancellation);

        var rebuilt = await GetAsync(contexts.Party,
            $"/api/tenants/demobank/parties/{partyId:D}/summary", teller, 200);
        var entry = await rebuilt.ReadAsJsonAsync<PartySummaryResponse>();
        Assert.Equal("Current Preferred Name", entry!.DisplayName);
        Assert.Equal("Vancouver", entry.Locality!.City);
        Assert.Equal("CA", entry.Locality.Country);
        Assert.Equal("Eligible", entry.Eligibility);
        using var verify = contexts.Party.DocumentStore().QuerySession("demobank");
        var storedProfile = (await verify.LoadAsync<PartyProfile>(partyId, Cancellation))!.Profile;
        Assert.Equal(replacement.LegalName, storedProfile.LegalName);
        Assert.Equal(replacement.PreferredName, storedProfile.PreferredName);
        Assert.Equal("Vancouver", Assert.Single(storedProfile.Addresses!).City);
    }

    private async Task SeedEntryAsync(string tenant, Guid partyId, PartyProfileData profile,
        string eligibility, string? document)
    {
        using var session = contexts.Party.DocumentStore().LightweightSession(tenant);
        session.Store(PartyDirectoryMaterializer.Create(partyId, profile,
            $"SYNTHETIC directory {partyId:N}", document, eligibility,
            eligibility == "Pending" ? null : DateTimeOffset.UnixEpoch));
        await session.SaveChangesAsync(Cancellation);
    }

    private static Task<IScenarioResult> GetAsync(IAlbaHost host, string path, string token, int status) =>
        SendAsync(host, "GET", path, token, status);

    private static Task<IScenarioResult> SendAsync(IAlbaHost host, string method, string path, string token,
        int status, object? body = null, string? idempotencyKey = null) => host.Scenario(scenario =>
    {
        scenario.WithRequestHeader("Authorization", $"Bearer {token}");
        if (idempotencyKey is not null) scenario.WithRequestHeader("Idempotency-Key", idempotencyKey);
        if (method == "GET") scenario.Get.Url(path);
        else if (method == "PUT") scenario.Put.Json(body!).ToUrl(path);
        else if (body is null) scenario.Post.Url(path);
        else scenario.Post.Json(body).ToUrl(path);
        scenario.StatusCodeShouldBe(status);
    });
}
