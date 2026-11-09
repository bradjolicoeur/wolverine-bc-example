using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class PartyProfileTests(AspireFixture fixture)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("123-45-6789", "US-SSN-****6789")]
    [InlineData("1", "US-SSN-****")]
    public async Task OrdinaryCustomerDetailsRegisterAndReplaceWithoutDemoMarkers(string taxValue, string maskedTax)
    {
        var token = await new IdentityProbe(fixture).TokenAsync("demobank", "teller");
        await using var parties = new PartyProbe(fixture);
        var id = Guid.NewGuid();
        var profile = Profile();
        profile["legalName"] = "Ada O'Connor";
        profile["preferredName"] = "Ada";
        profile["contacts"] = JsonSerializer.SerializeToNode(new[] {
            new { type = "email", value = "ada@customer.invalid" },
            new { type = "phone", value = "+1 (202) 555-0123" } });
        profile["taxIdentifiers"]![0]!["value"] = taxValue;
        using var registered = await parties.SendAsync(HttpMethod.Post, "/api/tenants/demobank/parties",
            token, new { partyId = id, syntheticName = "Ada O'Connor", syntheticDocument = "REF-001", profile });
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        using var status = await parties.WaitForStatusAsync("demobank", id, token,
            value => value.GetProperty("state").GetString() == "Ineligible");
        using var read = await parties.SendAsync(HttpMethod.Get, Path("demobank", id), token);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var body = JsonNode.Parse(await read.Content.ReadAsStringAsync(Cancellation))!;
        Assert.Equal("Ada O'Connor", body["legalName"]!.GetValue<string>());
        Assert.Equal(maskedTax, body["taxIdentifiers"]![0]!["maskedValue"]!.GetValue<string>());
        Assert.Null(body["taxIdentifiers"]![0]!["value"]);
        profile["legalName"] = "Ada Example";
        using var replaced = await parties.SendAsync(HttpMethod.Put, Path("demobank", id), token, new { profile });
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        var updated = JsonNode.Parse(await replaced.Content.ReadAsStringAsync(Cancellation))!;
        Assert.Equal("Ada Example", updated["legalName"]!.GetValue<string>());
        Assert.Equal(maskedTax, updated["taxIdentifiers"]![0]!["maskedValue"]!.GetValue<string>());
        foreach (var failure in new[] { "legalName", "invalidEmail", "invalidPhone", "maskedTax", "taxKind" })
        {
            var invalid = InvalidProfile(failure);
            var rejectedId = Guid.NewGuid();
            using var rejected = await parties.SendAsync(HttpMethod.Post, "/api/tenants/demobank/parties",
                token, new { partyId = rejectedId, syntheticName = "Ada", syntheticDocument = "REF-002", profile = invalid });
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            using var absent = await parties.SendAsync(HttpMethod.Get, Path("demobank", rejectedId), token);
            Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
            using var rejectedUpdate = await parties.SendAsync(HttpMethod.Put, Path("demobank", id), token, new { profile = invalid });
            Assert.Equal(HttpStatusCode.BadRequest, rejectedUpdate.StatusCode);
        }
        using var unchanged = await parties.SendAsync(HttpMethod.Get, Path("demobank", id), token);
        Assert.Equal(updated.ToJsonString(), JsonNode.Parse(await unchanged.Content.ReadAsStringAsync(Cancellation))!.ToJsonString());
    }

    [Theory]
    [InlineData("demobank", "person", "US", "SSN")]
    [InlineData("harborcu", "person", "CA", "SIN")]
    [InlineData("demobank", "person", "GB", "NINO")]
    [InlineData("harborcu", "organization", "US", "EIN")]
    [InlineData("demobank", "organization", "CA", "BN")]
    [InlineData("harborcu", "organization", "GB", "UTR")]
    public async Task ProfileRegistrationAndReplacementStayPrivateAndLeaveEligibilityUnchanged(
        string tenant, string kind, string country, string taxType)
    {
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync(tenant, "teller");
        await using var parties = new PartyProbe(fixture);
        await parties.StartCaptureAsync();
        var id = Guid.NewGuid();
        var profile = Profile(kind, country, taxType);
        var rawTax = profile["taxIdentifiers"]![0]!["value"]!.GetValue<string>();
        using var registered = await parties.SendAsync(HttpMethod.Post, $"/api/tenants/{tenant}/parties",
            token, Registration(id, profile));
        await IdentityProbe.AssertStatusAsync(HttpStatusCode.Created, registered);
        using var registration = await registered.Content.ReadFromJsonAsync<JsonDocument>(Cancellation);
        Assert.False(registration!.RootElement.TryGetProperty("profile", out _));
        var caseId = registration.RootElement.GetProperty("onboardingCaseId").GetGuid();
        using var status = await parties.WaitForStatusAsync(tenant, id, token,
            value => value.GetProperty("state").GetString() == "Eligible");
        var originalStatus = status.RootElement.GetRawText();
        await parties.WaitForAccountEligibilityAsync(tenant, id, true);

        using var read = await parties.SendAsync(HttpMethod.Get, Path(tenant, id), token);
        await IdentityProbe.AssertStatusAsync(HttpStatusCode.OK, read);
        var original = JsonNode.Parse(await read.Content.ReadAsStringAsync(Cancellation))!;
        Assert.Equal(id.ToString(), original["partyId"]!.GetValue<string>());
        Assert.Equal(kind, original["kind"]!.GetValue<string>());
        Assert.Equal(profile["legalName"]!.GetValue<string>(), original["legalName"]!.GetValue<string>());
        Assert.Equal(profile["addresses"]!.ToJsonString(), original["addresses"]!.ToJsonString());
        Assert.Equal(profile["contacts"]!.ToJsonString(), original["contacts"]!.ToJsonString());
        Assert.Equal($"SYNTH-{country}-{taxType}-****EF12",
            original["taxIdentifiers"]![0]!["maskedValue"]!.GetValue<string>());
        Assert.Null(original["taxIdentifiers"]![0]!["value"]);
        Assert.DoesNotContain(rawTax, original.ToJsonString(), StringComparison.Ordinal);
        var stored = await StoredProfile(tenant, id);
        Assert.Contains(rawTax, stored, StringComparison.Ordinal);

        var events = await EventRows(tenant, id, caseId);
        var envelope = (await parties.CaptureAsync()).ToJsonString();
        foreach (var marker in new[] { rawTax, "SYNTHETIC PROFILE", "profile@example.com", "SYNTH-PHONE-ABCDEFGH", "42 Fiction Avenue" })
        {
            Assert.DoesNotContain(marker, events, StringComparison.Ordinal);
            Assert.DoesNotContain(marker, envelope, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("taxIdentifiers", events, StringComparison.OrdinalIgnoreCase);
        using var captured = JsonDocument.Parse(JsonNode.Parse(envelope)!["payload"]!.GetValue<string>());
        Assert.Equal(new[] { "contractversion", "correlationid", "eligibleat", "partyid", "tenantid" },
            captured.RootElement.EnumerateObject().Select(p => p.Name.ToLowerInvariant()).Order().ToArray());
        Assert.Equal(id, captured.RootElement.EnumerateObject()
            .Single(p => p.Name.Equals("partyId", StringComparison.OrdinalIgnoreCase)).Value.GetGuid());

        profile["legalName"] = "SYNTHETIC PROFILE replaced";
        profile["contacts"] = new JsonArray();
        using var updated = await parties.SendAsync(HttpMethod.Put, Path(tenant, id), token, new { profile });
        await IdentityProbe.AssertStatusAsync(HttpStatusCode.OK, updated);
        var updateBody = await updated.Content.ReadAsStringAsync(Cancellation);
        Assert.DoesNotContain(rawTax, updateBody, StringComparison.Ordinal);
        using var reread = await parties.SendAsync(HttpMethod.Get, Path(tenant, id), token);
        Assert.Equal(updateBody, await reread.Content.ReadAsStringAsync(Cancellation));
        Assert.Contains("SYNTHETIC PROFILE replaced", await StoredProfile(tenant, id), StringComparison.Ordinal);
        Assert.Equal(events, await EventRows(tenant, id, caseId));
        using var after = await parties.SendAsync(HttpMethod.Get,
            $"/api/tenants/{tenant}/parties/{id}/onboarding", token);
        Assert.Equal(originalStatus, await after.Content.ReadAsStringAsync(Cancellation));
    }

    [Fact]
    public async Task MinimalRegistrationRemainsValidAndCanAcquireProfileLater()
    {
        var token = await new IdentityProbe(fixture).TokenAsync("demobank", "teller");
        await using var parties = new PartyProbe(fixture);
        var id = Guid.NewGuid();
        await parties.RegisterAsync("demobank", token, id);
        using var absent = await parties.SendAsync(HttpMethod.Get, Path("demobank", id), token);
        Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
        using var put = await parties.SendAsync(HttpMethod.Put, Path("demobank", id), token,
            new { profile = Profile() });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        using var read = await parties.SendAsync(HttpMethod.Get, Path("demobank", id), token);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        using var replaced = await parties.SendAsync(HttpMethod.Put, Path("demobank", id), token,
            new { profile = new { kind = "person", legalName = "SYNTHETIC minimal profile" } });
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        using var minimal = await replaced.Content.ReadFromJsonAsync<JsonDocument>(Cancellation);
        foreach (var field in new[] { "addresses", "contacts", "taxIdentifiers" })
            Assert.Empty(minimal!.RootElement.GetProperty(field).EnumerateArray());
    }

    [Fact]
    public async Task MinimalRegistrationRetainsPreProfileIdempotencyDigest()
    {
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync("demobank", "teller");
        var id = Guid.NewGuid();
        var key = Guid.NewGuid().ToString("N");
        var legacyRequest = new
        {
            SyntheticName = "SYNTHETIC APPROVE legacy digest",
            SyntheticDocument = $"DEMO-APPROVE-{id:N}",
            PartyId = (Guid?)id
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/tenants/demobank/parties")
        {
            Content = JsonContent.Create(legacyRequest)
        };
        request.Headers.Authorization = new("Bearer", token);
        request.Headers.Add("Idempotency-Key", key);
        using var response = await fixture.Party.SendAsync(request, Cancellation);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var storedDigest = await identity.ScalarAsync("party-demobank", """
            select coalesce(data->>'RequestDigest', data->>'requestDigest')
            from mt_doc_partyregistrationidempotency
            where coalesce(data->>'PartyId', data->>'partyId') = @id::text
            """, id);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(legacyRequest)))), storedDigest);
    }

    [Fact]
    public async Task MissingOrNullProfileReplacementDoesNotClearStoredData()
    {
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync("demobank", "teller");
        await using var parties = new PartyProbe(fixture);
        var id = Guid.NewGuid();
        await parties.RegisterAsync("demobank", token, id);
        using var initial = await parties.SendAsync(HttpMethod.Put, Path("demobank", id), token, new { profile = Profile() });
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
        var original = await StoredProfile("demobank", id);
        foreach (var body in new object[] { new { }, new { profile = (object?)null } })
        {
            using var invalid = await parties.SendAsync(HttpMethod.Put, Path("demobank", id), token, body);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.Equal(original, await StoredProfile("demobank", id));
        }
    }

    [Fact]
    public async Task SamePartyIdHasIndependentProfilesInEachBank()
    {
        var identity = new IdentityProbe(fixture);
        var id = Guid.NewGuid();
        await using var parties = new PartyProbe(fixture);
        foreach (var tenant in new[] { "demobank", "harborcu" })
        {
            var token = await identity.TokenAsync(tenant, "teller");
            var profile = Profile();
            profile["legalName"] = $"SYNTHETIC {tenant} profile";
            using var registered = await parties.SendAsync(HttpMethod.Post, $"/api/tenants/{tenant}/parties",
                token, Registration(id, profile));
            Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        }
        foreach (var tenant in new[] { "demobank", "harborcu" })
        {
            var token = await identity.TokenAsync(tenant, "teller");
            using var read = await parties.SendAsync(HttpMethod.Get, Path(tenant, id), token);
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            using var content = await read.Content.ReadFromJsonAsync<JsonDocument>(Cancellation);
            Assert.Equal($"SYNTHETIC {tenant} profile", content!.RootElement.GetProperty("legalName").GetString());
        }
    }

    [Theory]
    [InlineData("kind")]
    [InlineData("legalName")]
    [InlineData("longName")]
    [InlineData("controlCharacter")]
    [InlineData("personTradingName")]
    [InlineData("organizationPreferredName")]
    [InlineData("addressType")]
    [InlineData("addressCountry")]
    [InlineData("addressCity")]
    [InlineData("nullAddress")]
    [InlineData("tooManyAddresses")]
    [InlineData("contactType")]
    [InlineData("invalidEmail")]
    [InlineData("invalidPhone")]
    [InlineData("nullContact")]
    [InlineData("invalidTax")]
    [InlineData("maskedTax")]
    [InlineData("taxCountry")]
    [InlineData("taxKind")]
    [InlineData("duplicateTax")]
    [InlineData("nullTax")]
    public async Task InvalidProfilesNeverWriteOrEchoRejectedValues(string failure)
    {
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync("demobank", "teller");
        await using var parties = new PartyProbe(fixture);
        var existingId = Guid.NewGuid();
        await parties.RegisterAsync("demobank", token, existingId);
        using var settled = await parties.WaitForStatusAsync("demobank", existingId, token,
            value => value.GetProperty("state").GetString() == "Eligible");
        using var initial = await parties.SendAsync(HttpMethod.Put, Path("demobank", existingId), token,
            new { profile = Profile() });
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
        var original = await StoredProfile("demobank", existingId);
        var invalid = InvalidProfile(failure);
        var newId = Guid.NewGuid();
        await identity.AssertDeniedWithoutWritesAsync(async () =>
        {
            using var register = await parties.SendAsync(HttpMethod.Post, "/api/tenants/demobank/parties",
                token, Registration(newId, invalid));
            Assert.Equal(HttpStatusCode.BadRequest, register.StatusCode);
            using var update = await parties.SendAsync(HttpMethod.Put, Path("demobank", existingId), token, new { profile = invalid });
            Assert.Equal(HttpStatusCode.BadRequest, update.StatusCode);
            Assert.DoesNotContain("123-45-6789", await update.Content.ReadAsStringAsync(Cancellation), StringComparison.Ordinal);
        });
        Assert.Equal(original, await StoredProfile("demobank", existingId));
        Assert.Null(await identity.ScalarAsync("party-demobank", "select data::text from mt_doc_partyprofile where id=@id", newId));
    }

    [Theory]
    [InlineData("teller", true, true)]
    [InlineData("customer-service", true, true)]
    [InlineData("auditor", true, false)]
    [InlineData("ops", false, false)]
    [InlineData("customer", false, false)]
    public async Task ProfilesEnforceStaffRoleMatrixWithoutWritesOnDenial(string role, bool canRead, bool canWrite)
    {
        var identity = new IdentityProbe(fixture);
        var teller = await identity.TokenAsync("demobank", "teller");
        var token = await identity.TokenAsync("demobank", role);
        await using var parties = new PartyProbe(fixture);
        var id = Guid.NewGuid();
        await parties.RegisterAsync("demobank", teller, id);
        using var initial = await parties.SendAsync(HttpMethod.Put, Path("demobank", id), teller, new { profile = Profile() });
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
        using var read = await parties.SendAsync(HttpMethod.Get, Path("demobank", id), token);
        Assert.Equal(canRead ? HttpStatusCode.OK : HttpStatusCode.Forbidden, read.StatusCode);
        var original = await StoredProfile("demobank", id);
        using var put = await parties.SendAsync(HttpMethod.Put, Path("demobank", id), token,
            new { profile = Profile("organization", "US", "EIN") });
        Assert.Equal(canWrite ? HttpStatusCode.OK : HttpStatusCode.Forbidden, put.StatusCode);
        if (!canWrite) Assert.Equal(original, await StoredProfile("demobank", id));
    }

    [Theory]
    [InlineData("demobank", "11111111-1111-1111-1111-111111111111")]
    [InlineData("harborcu", "22222222-2222-2222-2222-222222222222")]
    public async Task CustomersReadOnlyTheirOwnPartyInTheirOwnBank(string tenant, string ownerId)
    {
        var identity = new IdentityProbe(fixture);
        var teller = await identity.TokenAsync(tenant, "teller");
        var customer = await identity.TokenAsync(tenant, "customer");
        var otherTenant = tenant == "demobank" ? "harborcu" : "demobank";
        var otherTeller = await identity.TokenAsync(otherTenant, "teller");
        await using var parties = new PartyProbe(fixture);
        var id = Guid.Parse(ownerId);
        await parties.RegisterAsync(tenant, teller, id);
        using var saved = await parties.SendAsync(HttpMethod.Put, Path(tenant, id), teller, new { profile = Profile() });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var original = await StoredProfile(tenant, id);
        using var own = await parties.SendAsync(HttpMethod.Get, Path(tenant, id), customer);
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        using var foreign = await parties.SendAsync(HttpMethod.Get, Path(tenant, Guid.NewGuid()), customer);
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        using var crossRoute = await parties.SendAsync(HttpMethod.Get, Path(otherTenant, id), customer);
        Assert.Equal(HttpStatusCode.Forbidden, crossRoute.StatusCode);
        using var absent = await parties.SendAsync(HttpMethod.Get, Path(otherTenant, id), otherTeller);
        Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
        using var crossRead = await parties.SendAsync(HttpMethod.Get, Path(tenant, id), otherTeller);
        Assert.Equal(HttpStatusCode.Forbidden, crossRead.StatusCode);
        using var crossPut = await parties.SendAsync(HttpMethod.Put, Path(tenant, id), otherTeller, new { profile = Profile() });
        Assert.Equal(HttpStatusCode.Forbidden, crossPut.StatusCode);
        using var ownPut = await parties.SendAsync(HttpMethod.Put, Path(tenant, id), customer, new { profile = Profile() });
        Assert.Equal(HttpStatusCode.Forbidden, ownPut.StatusCode);
        using var missingPut = await parties.SendAsync(HttpMethod.Put, Path(tenant, Guid.NewGuid()), teller, new { profile = Profile() });
        Assert.Equal(HttpStatusCode.NotFound, missingPut.StatusCode);
        using var anonymous = await fixture.Party.GetAsync(Path(tenant, id), Cancellation);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(original, await StoredProfile(tenant, id));
    }

    [Fact]
    public async Task RegistrationIdempotencyIncludesProfileAndNeverOverwritesLaterEdits()
    {
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync("demobank", "teller");
        await using var parties = new PartyProbe(fixture);
        var id = Guid.NewGuid();
        var body = Registration(id, Profile());
        var key = Guid.NewGuid().ToString("N");
        async Task<HttpResponseMessage> Register(object value)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/tenants/demobank/parties")
            {
                Content = JsonContent.Create(value)
            };
            request.Headers.Authorization = new("Bearer", token);
            request.Headers.Add("Idempotency-Key", key);
            return await fixture.Party.SendAsync(request, Cancellation);
        }
        using var first = await Register(body);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var response = await first.Content.ReadAsStringAsync(Cancellation);
        using var put = await parties.SendAsync(HttpMethod.Put, Path("demobank", id), token,
            new { profile = Profile("organization", "US", "EIN") });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var stored = await StoredProfile("demobank", id);
        using var replay = await Register(body);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(response, await replay.Content.ReadAsStringAsync(Cancellation));
        using var conflict = await Register(Registration(id, Profile("organization", "US", "EIN")));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal(stored, await StoredProfile("demobank", id));
    }

    private static string Path(string tenant, Guid id) => $"/api/tenants/{tenant}/parties/{id}/profile";
    private static object Registration(Guid id, JsonObject profile) => new
    {
        partyId = id, syntheticName = "SYNTHETIC APPROVE onboarding fixture",
        syntheticDocument = $"DEMO-APPROVE-{id:N}", profile
    };

    private static JsonObject Profile(string kind = "person", string country = "US", string taxType = "SSN") =>
        JsonSerializer.SerializeToNode(new
        {
            kind, legalName = "SYNTHETIC PROFILE legal name",
            preferredName = kind == "person" ? "Synthetic preferred" : null,
            tradingName = kind == "organization" ? "Synthetic trading" : null,
            addresses = new[] { new { type = "mailing", line1 = "42 Fiction Avenue", city = "Example City",
                country, region = "Example Region", postalCode = "DEMO", line2 = "Suite 2" } },
            contacts = new[] { new { type = "email", value = "profile@example.com" },
                new { type = "phone", value = "SYNTH-PHONE-ABCDEFGH" } },
            taxIdentifiers = new[] { new { type = taxType, country, value = $"SYNTH-{country}-{taxType}-ABCDEF12" } }
        })!.AsObject();

    private static JsonObject InvalidProfile(string failure)
    {
        var profile = Profile();
        switch (failure)
        {
            case "kind": profile["kind"] = "alien"; break;
            case "legalName": profile["legalName"] = " "; break;
            case "longName": profile["legalName"] = "SYNTHETIC " + new string('x', 201); break;
            case "controlCharacter": profile["legalName"] = "SYNTHETIC \nprivate"; break;
            case "personTradingName": profile["tradingName"] = "Synthetic trading"; break;
            case "organizationPreferredName": profile["kind"] = "organization"; break;
            case "addressType": profile["addresses"]![0]!["type"] = "unknown"; break;
            case "addressCountry": profile["addresses"]![0]!["country"] = "USA"; break;
            case "addressCity": profile["addresses"]![0]!["city"] = ""; break;
            case "nullAddress": profile["addresses"] = new JsonArray((JsonNode?)null); break;
            case "tooManyAddresses": profile["addresses"] = new JsonArray(Enumerable.Range(0, 11)
                .Select(_ => Profile()["addresses"]![0]!.DeepClone()).ToArray()); break;
            case "contactType": profile["contacts"]![0]!["type"] = "unknown"; break;
            case "invalidEmail": profile["contacts"]![0]!["value"] = "not-an-email"; break;
            case "invalidPhone": profile["contacts"]![1]!["value"] = "not-a-phone"; break;
            case "nullContact": profile["contacts"] = new JsonArray((JsonNode?)null); break;
            case "invalidTax": profile["taxIdentifiers"]![0]!["value"] = ""; break;
            case "maskedTax": profile["taxIdentifiers"]![0]!["value"] = "SYNTH-US-SSN-****EF12"; break;
            case "taxCountry": profile["taxIdentifiers"]![0]!["country"] = "CA"; break;
            case "taxKind": profile["taxIdentifiers"]![0]!["type"] = "EIN"; break;
            case "duplicateTax": profile["taxIdentifiers"]!.AsArray().Add(profile["taxIdentifiers"]![0]!.DeepClone()); break;
            case "nullTax": profile["taxIdentifiers"] = new JsonArray((JsonNode?)null); break;
            default: throw new ArgumentOutOfRangeException(nameof(failure));
        }
        return profile;
    }

    private async Task<string> StoredProfile(string tenant, Guid id) =>
        (string)(await new IdentityProbe(fixture).ScalarAsync($"party-{tenant}",
            "select data::text from mt_doc_partyprofile where id=@id", id))!;

    private async Task<string> EventRows(string tenant, Guid partyId, Guid caseId)
    {
        var probe = new IdentityProbe(fixture);
        return (string)(await probe.ScalarAsync($"party-{tenant}",
            "select json_agg(row_to_json(e) order by seq_id)::text from mt_events e where stream_id=@id", partyId))! +
            (string)(await probe.ScalarAsync($"party-{tenant}",
                "select json_agg(row_to_json(e) order by seq_id)::text from mt_events e where stream_id=@id", caseId))!;
    }
}
