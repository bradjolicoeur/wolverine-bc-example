using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CoreBanking.DemoFixtures;
using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;

namespace CoreBanking.Party.Api.Features;

public sealed record RegisterPartyRequest(string SyntheticName, string SyntheticDocument, Guid? PartyId = null);

public static class RegisterPartyEndpoint
{
    public static IResult Before(RegisterPartyRequest request) =>
        request.PartyId == Guid.Empty || !SyntheticKycRules.IsSynthetic(request.SyntheticName, request.SyntheticDocument)
            ? Results.BadRequest(new { error = "Only SYNTHETIC names and DEMO- documents, with a non-empty optional partyId, are accepted." })
            : WolverineContinue.Result();

    [WolverinePost("/api/tenants/{tenantId}/parties")]
    [Authorize(Policy = BankAuthentication.Policies.PartyWrite)]
    public static async Task<IResult> Post(RegisterPartyRequest request, HttpContext http, IMessageContext messages)
    {
        var keys = http.Request.Headers["Idempotency-Key"];
        var key = keys.Count == 0 ? null : keys[0];
        if (keys.Count > 1 || key is not null && (key.Length is < 1 or > 128 || key.Any(character => character is < '!' or > '~')))
            return Results.BadRequest(new { error = "Idempotency-Key must contain 1–128 printable ASCII characters." });
        var digest = key is null ? null : Digest(JsonSerializer.Serialize(request));
        var partyId = request.PartyId ?? (key is null ? Guid.NewGuid() : new Guid(
            SHA256.HashData(Encoding.UTF8.GetBytes($"{messages.TenantId}\n{key}"))[..16]));
        var outcome = await messages.InvokeAsync<RegisterPartyResponse>(
            new RegisterParty(partyId, request.SyntheticName, request.SyntheticDocument, key is null ? null : Digest(key), digest),
            AuditDelivery(http, messages.TenantId!));
        if (outcome.IdempotencyConflict) return Results.Conflict(new { error = "Idempotency-Key was already used for a different request." });
        return outcome.AlreadyExists ? Results.Conflict(new { error = "Party is already registered." }) :
            Results.Created($"/api/tenants/{messages.TenantId}/parties/{outcome.PartyId}/onboarding", outcome);
    }

    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal static DeliveryOptions AuditDelivery(HttpContext http, string tenantId)
    {
        var delivery = new DeliveryOptions { TenantId = tenantId };
        foreach (var header in AuditHeaders(http, tenantId)) delivery.Headers[header.Key] = header.Value;
        return delivery;
    }

    internal static Dictionary<string, string?> AuditHeaders(HttpContext http, string tenantId) => new()
    {
        ["actor_kind"] = "human", ["actor"] = http.User.Identity!.Name!,
        ["actor_id"] = http.User.FindFirst("sub")!.Value, ["issuer"] = http.User.FindFirst("iss")!.Value,
        ["tenant_id"] = tenantId, ["publisher"] = "CoreBanking.Party.Api"
    };
}
