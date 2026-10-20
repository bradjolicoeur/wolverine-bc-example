using System.Net;
using System.Text.Json;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class PartyOnboardingTests(AspireFixture fixture)
{
    [Theory]
    [InlineData("demobank", true, "Eligible", "SYNTHETIC_APPROVED", "PartyEligibleV1")]
    [InlineData("demobank", false, "Ineligible", "SYNTHETIC_REJECTED", "PartyIneligibleV1")]
    [InlineData("harborcu", true, "Eligible", "SYNTHETIC_APPROVED", "PartyEligibleV1")]
    [InlineData("harborcu", false, "Ineligible", "SYNTHETIC_REJECTED", "PartyIneligibleV1")]
    public async Task RegistrationProjectsDeterministicDecisionAndPublishesNoSyntheticEvidence(
        string tenant, bool approve, string expectedState, string expectedReason, string expectedMessage)
    {
        await using var parties = new PartyProbe(fixture);
        await parties.StartCaptureAsync();
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync(tenant, "teller");
        var partyId = Guid.NewGuid();
        var syntheticName = approve ? "SYNTHETIC APPROVE tester" : "SYNTHETIC REJECT tester";
        var syntheticDocument = $"DEMO-{(approve ? "APPROVE" : "REJECT")}-{partyId:N}";

        var caseId = await parties.RegisterAsync(tenant, token, partyId, approve);
        Assert.NotEqual(Guid.Empty, caseId);
        using var status = await parties.WaitForStatusAsync(tenant, partyId, token,
            value => value.GetProperty("state").GetString() == expectedState);
        var result = status.RootElement;
        Assert.Equal(partyId, result.GetProperty("partyId").GetGuid());
        Assert.Equal(caseId, result.GetProperty("onboardingCaseId").GetGuid());
        Assert.Equal(expectedReason, result.GetProperty("reasonCode").GetString());
        Assert.True(result.GetProperty("lastUpdatedVersion").GetInt64() >= 2);
        Assert.True(result.GetProperty("lastUpdatedPosition").GetInt64() > 0);

        var persistedEvents = await parties.ReadPartyEventsAsync(tenant, partyId);
        Assert.Contains(persistedEvents, row => row.Contains("partyregistered", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(persistedEvents, row => row.Contains("partyscreened", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(persistedEvents, row => row.Contains(expectedReason, StringComparison.Ordinal));
        using var screenedEvent = JsonDocument.Parse(persistedEvents.Single(row =>
            row.Contains("partyscreened", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(screenedEvent.RootElement.GetProperty("version").GetInt64(),
            result.GetProperty("lastUpdatedVersion").GetInt64());
        Assert.Equal(screenedEvent.RootElement.GetProperty("seq_id").GetInt64(),
            result.GetProperty("lastUpdatedPosition").GetInt64());

        var wire = await parties.CaptureAsync();
        var envelope = wire.ToJsonString();
        Assert.Contains(expectedMessage, envelope, StringComparison.Ordinal);
        Assert.Contains(partyId.ToString(), envelope, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(syntheticName, envelope, StringComparison.Ordinal);
        Assert.DoesNotContain(syntheticDocument, envelope, StringComparison.Ordinal);
        var payload = wire["payload"]?.GetValue<string>()
            ?? throw new InvalidOperationException("Captured Party message had no payload.");
        using var payloadDocument = JsonDocument.Parse(payload);
        AssertNoEvidenceFields(payloadDocument.RootElement);
        if (!approve) Assert.Contains(expectedReason, payload, StringComparison.Ordinal);

        await parties.WaitForAccountEligibilityAsync(tenant, partyId, approve);
    }

    [Theory]
    [InlineData("teller", true, true)]
    [InlineData("customer-service", true, true)]
    [InlineData("auditor", false, true)]
    [InlineData("customer", false, false)]
    [InlineData("ops", false, false)]
    public async Task PartyEndpointsEnforceTenantRoleMatrixAndAuditorReadOnly(
        string role, bool canWrite, bool canRead)
    {
        var identity = new IdentityProbe(fixture);
        var setupToken = await identity.TokenAsync("demobank", "teller");
        var targetId = Guid.NewGuid();
        await new PartyProbe(fixture).RegisterAsync("demobank", setupToken, targetId);
        using (var projected = await new PartyProbe(fixture).WaitForStatusAsync("demobank", targetId, setupToken,
                   status => status.GetProperty("state").GetString() == "Eligible"))
        {
            Assert.Equal(targetId, projected.RootElement.GetProperty("partyId").GetGuid());
        }

        var token = await identity.TokenAsync("demobank", role);
        var newPartyId = Guid.NewGuid();
        if (canWrite)
        {
            using var register = await new PartyProbe(fixture).SendAsync(HttpMethod.Post,
                "/api/tenants/demobank/parties", token, new
                {
                    partyId = newPartyId,
                    syntheticName = "SYNTHETIC APPROVE role-matrix",
                    syntheticDocument = $"DEMO-APPROVE-{newPartyId:N}"
                });
            Assert.Equal(HttpStatusCode.Created, register.StatusCode);
        }
        else
        {
            await identity.AssertDeniedWithoutWritesAsync(async () =>
            {
                using var register = await new PartyProbe(fixture).SendAsync(HttpMethod.Post,
                    "/api/tenants/demobank/parties", token, new
                    {
                        partyId = newPartyId,
                        syntheticName = "SYNTHETIC APPROVE role-matrix",
                        syntheticDocument = $"DEMO-APPROVE-{newPartyId:N}"
                    });
                Assert.Equal(HttpStatusCode.Forbidden, register.StatusCode);
            });
        }

        using (var read = await new PartyProbe(fixture).SendAsync(HttpMethod.Get,
                   $"/api/tenants/demobank/parties/{targetId}/onboarding", token))
        {
            Assert.Equal(canRead ? HttpStatusCode.OK : HttpStatusCode.Forbidden, read.StatusCode);
            if (canRead)
            {
                using var content = await JsonDocument.ParseAsync(
                    await read.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken),
                    cancellationToken: TestContext.Current.CancellationToken);
                Assert.Equal(targetId, content.RootElement.GetProperty("partyId").GetGuid());
                Assert.Equal("Eligible", content.RootElement.GetProperty("state").GetString());
            }
        }

        if (canWrite)
        {
            using var rerun = await new PartyProbe(fixture).SendAsync(HttpMethod.Post,
                $"/api/tenants/demobank/parties/{targetId}/kyc", token);
            Assert.Equal(HttpStatusCode.Accepted, rerun.StatusCode);
        }
        else
        {
            await identity.AssertDeniedWithoutWritesAsync(async () =>
            {
                using var rerun = await new PartyProbe(fixture).SendAsync(HttpMethod.Post,
                    $"/api/tenants/demobank/parties/{targetId}/kyc", token);
                Assert.Equal(HttpStatusCode.Forbidden, rerun.StatusCode);
            });
        }
    }

    [Fact]
    public async Task SamePartyIdInOtherTenantIsNotVisibleAndCrossBankRoutesAreDenied()
    {
        var identity = new IdentityProbe(fixture);
        var demoToken = await identity.TokenAsync("demobank", "teller");
        var harborToken = await identity.TokenAsync("harborcu", "teller");
        var partyId = Guid.NewGuid();
        await new PartyProbe(fixture).RegisterAsync("demobank", demoToken, partyId);
        using (var projected = await new PartyProbe(fixture).WaitForStatusAsync("demobank", partyId, demoToken,
                   status => status.GetProperty("state").GetString() == "Eligible"))
            Assert.Equal(partyId, projected.RootElement.GetProperty("partyId").GetGuid());

        await identity.AssertDeniedWithoutWritesAsync(async () =>
        {
            using var absent = await new PartyProbe(fixture).SendAsync(HttpMethod.Get,
                $"/api/tenants/harborcu/parties/{partyId}/onboarding", harborToken);
            Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
            var body = await absent.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.DoesNotContain(partyId.ToString(), body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SYNTHETIC", body, StringComparison.Ordinal);

            using var crossRead = await new PartyProbe(fixture).SendAsync(HttpMethod.Get,
                $"/api/tenants/harborcu/parties/{partyId}/onboarding", demoToken);
            Assert.Equal(HttpStatusCode.Forbidden, crossRead.StatusCode);
            using var crossRegister = await new PartyProbe(fixture).SendAsync(HttpMethod.Post,
                "/api/tenants/harborcu/parties", demoToken, new
                {
                    partyId = Guid.NewGuid(),
                    syntheticName = "SYNTHETIC APPROVE cross-bank",
                    syntheticDocument = $"DEMO-APPROVE-{Guid.NewGuid():N}"
                });
            Assert.Equal(HttpStatusCode.Forbidden, crossRegister.StatusCode);
        });
    }

    [Fact]
    public async Task OnlySameTenantEligiblePartyCanOpenAnAccount()
    {
        var identity = new IdentityProbe(fixture);
        var demoTeller = await identity.TokenAsync("demobank", "teller");
        var harborTeller = await identity.TokenAsync("harborcu", "teller");
        await using var parties = new PartyProbe(fixture);
        var ineligibleId = Guid.NewGuid();
        await parties.RegisterAsync("demobank", demoTeller, ineligibleId, approve: false);
        using (var rejected = await parties.WaitForStatusAsync("demobank", ineligibleId, demoTeller,
                   status => status.GetProperty("state").GetString() == "Ineligible"))
            Assert.Equal("SYNTHETIC_REJECTED", rejected.RootElement.GetProperty("reasonCode").GetString());
        await parties.WaitForAccountEligibilityAsync("demobank", ineligibleId, eligible: false);

        var foreignEligibleId = Guid.NewGuid();
        await parties.RegisterAsync("demobank", demoTeller, foreignEligibleId);
        using (var approved = await parties.WaitForStatusAsync("demobank", foreignEligibleId, demoTeller,
                   status => status.GetProperty("state").GetString() == "Eligible"))
            Assert.Equal("SYNTHETIC_APPROVED", approved.RootElement.GetProperty("reasonCode").GetString());
        await parties.WaitForAccountEligibilityAsync("demobank", foreignEligibleId, eligible: true);

        var unknownId = Guid.NewGuid();
        var products = new ProductProbe(fixture);
        var demoProduct = await products.EnsurePublishedAsync("demobank");
        var harborProduct = await products.EnsurePublishedAsync("harborcu");
        object Body(Guid? partyId, ProductSelection product) => ProductProbe.AddSelection(
            partyId is null
                ? new { openingAmount = 5m, currency = "USD" }
                : new { openingAmount = 5m, currency = "USD", partyId = partyId.Value.ToString("D") }, product);
        await identity.AssertDeniedWithoutWritesAsync(async () =>
        {
            using var missing = await identity.SendAsync(HttpMethod.Post,
                "/api/tenants/demobank/accounts", demoTeller, Body(null, demoProduct));
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
            using var unknown = await identity.SendAsync(HttpMethod.Post,
                "/api/tenants/demobank/accounts", demoTeller, Body(unknownId, demoProduct));
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
            using var rejected = await identity.SendAsync(HttpMethod.Post,
                "/api/tenants/demobank/accounts", demoTeller, Body(ineligibleId, demoProduct));
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            using var foreign = await identity.SendAsync(HttpMethod.Post,
                "/api/tenants/harborcu/accounts", harborTeller, Body(foreignEligibleId, harborProduct));
            Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);
        });

        var eligibleId = Guid.NewGuid();
        await parties.RegisterAsync("demobank", demoTeller, eligibleId);
        using (var projected = await parties.WaitForStatusAsync("demobank", eligibleId, demoTeller,
                   status => status.GetProperty("state").GetString() == "Eligible"))
            Assert.Equal(eligibleId, projected.RootElement.GetProperty("partyId").GetGuid());
        await parties.WaitForAccountEligibilityAsync("demobank", eligibleId, eligible: true);
        var accountId = await identity.OpenAsync("demobank", demoTeller,
            new { openingAmount = 5m, currency = "USD", partyId = eligibleId.ToString("D") });
        Assert.NotEqual(Guid.Empty, accountId);
        await using var durability = new DurabilityProbe(fixture);
        await durability.WaitForJournalAsync("demobank", accountId);
        var accountEvent = await identity.ScalarAsync("accounts-demobank",
            "select data::text from mt_events where stream_id = @id", accountId) as string;
        Assert.NotNull(accountEvent);
        using var account = JsonDocument.Parse(accountEvent);
        Assert.Equal(eligibleId.ToString("D"), GetPropertyIgnoreCase(account.RootElement, "partyId").GetString());
    }

    [Fact]
    public async Task PartyRegistrationIdempotencyReplaysSameBodyAndRejectsChangedOrInvalidKeys()
    {
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync("demobank", "teller");
        var key = Guid.NewGuid().ToString("N");
        var name = "SYNTHETIC APPROVE idempotency";
        var document = $"DEMO-APPROVE-{Guid.NewGuid():N}";
        var requestBody = new { syntheticName = name, syntheticDocument = document };
        using var first = await SendRegistrationWithKeyAsync(token, key, requestBody);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var originalBody = await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var original = JsonDocument.Parse(originalBody);
        var partyId = original.RootElement.GetProperty("partyId").GetGuid();
        var caseId = original.RootElement.GetProperty("onboardingCaseId").GetGuid();

        using var replay = await SendRegistrationWithKeyAsync(token, key, requestBody);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(originalBody, await replay.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        using var completed = await new PartyProbe(fixture).WaitForStatusAsync("demobank", partyId, token,
            value => value.GetProperty("state").GetString() == "Eligible");
        Assert.Equal(caseId, completed.RootElement.GetProperty("onboardingCaseId").GetGuid());
        await identity.AssertDeniedWithoutWritesAsync(async () =>
        {
            using var conflict = await SendRegistrationWithKeyAsync(token, key, new
            {
                syntheticName = "SYNTHETIC REJECT idempotency",
                syntheticDocument = $"DEMO-REJECT-{Guid.NewGuid():N}"
            });
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            using var invalidKey = await SendRegistrationWithKeyAsync(token, new string('x', 129), requestBody);
            Assert.Equal(HttpStatusCode.BadRequest, invalidKey.StatusCode);
        });

        var events = await new PartyProbe(fixture).ReadPartyEventsAsync("demobank", partyId);
        Assert.Equal(2, events.Length);
        using var status = await new PartyProbe(fixture).WaitForStatusAsync("demobank", partyId, token,
            value => value.GetProperty("state").GetString() == "Eligible");
        Assert.Equal(caseId, status.RootElement.GetProperty("onboardingCaseId").GetGuid());
    }

    private async Task<HttpResponseMessage> SendRegistrationWithKeyAsync(string token, string key, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/tenants/demobank/parties")
        {
            Content = System.Net.Http.Json.JsonContent.Create(body)
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("Idempotency-Key", key);
        return await fixture.Party.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("demobank", "customer1", "11111111-1111-1111-1111-111111111111")]
    [InlineData("harborcu", "customer2", "22222222-2222-2222-2222-222222222222")]
    public async Task CustomerTokenPartyClaimMatchesSyntheticPartyFixture(string tenant, string username, string expectedPartyId)
    {
        var token = await DemoIdentity.Load(tenant).GetAccessTokenAsync(fixture.Keycloak, username);
        using var claims = IdentityProbe.Claims(token);
        Assert.Equal(expectedPartyId, claims.RootElement.GetProperty("party_id").GetString());
    }

    private static JsonElement GetPropertyIgnoreCase(JsonElement element, string name) =>
        element.EnumerateObject().Single(property =>
            property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;

    private static void AssertNoEvidenceFields(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                Assert.DoesNotContain(property.Name.ToLowerInvariant(),
                    new[] { "name", "displayname", "fullname", "syntheticname", "document", "documentnumber", "syntheticdocument", "evidence", "identitydata" });
                AssertNoEvidenceFields(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray()) AssertNoEvidenceFields(child);
        }
    }
}
