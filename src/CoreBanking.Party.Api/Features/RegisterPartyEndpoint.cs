using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CoreBanking.DemoFixtures;
using CoreBanking.Party.Api.Domain;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;

namespace CoreBanking.Party.Api.Features;

public sealed record RegisterPartyRequest(string SyntheticName, string SyntheticDocument, Guid? PartyId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PartyProfileData? Profile = null)
{
    public override string ToString() => nameof(RegisterPartyRequest);
}

public static class RegisterPartyEndpoint
{
    public static IResult Before(RegisterPartyRequest request)
    {
        if (request.PartyId == Guid.Empty || !SyntheticKycRules.IsValidInput(request.SyntheticName, request.SyntheticDocument))
            return Results.BadRequest(new { error = "A name and document reference of at most 128 characters, without control characters, and a non-empty optional partyId are required." });
        var errors = request.Profile is null ? [] : PartyProfileRules.Validate(request.Profile);
        return errors.Count == 0 ? WolverineContinue.Result() : Results.ValidationProblem(errors);
    }

    [WolverinePost("/api/tenants/{tenantId}/parties")]
    [Authorize(Policy = BankAuthentication.Policies.PartyWrite)]
    public static async Task<IResult> Post(RegisterPartyRequest request, HttpContext http, IMessageContext messages,
        IDocumentSession session, CancellationToken cancellationToken)
    {
        var keys = http.Request.Headers["Idempotency-Key"];
        var key = keys.Count == 0 ? null : keys[0];
        if (keys.Count > 1 || key is not null && (key.Length is < 1 or > 128 || key.Any(character => character is < '!' or > '~')))
            return Results.BadRequest(new { error = "Idempotency-Key must contain 1–128 printable ASCII characters." });
        var digest = key is null ? null : Digest(JsonSerializer.Serialize(request));
        var partyId = request.PartyId ?? (key is null ? Guid.NewGuid() : new Guid(
            SHA256.HashData(Encoding.UTF8.GetBytes($"{messages.TenantId}\n{key}"))[..16]));
        var outcome = await RegisterPartyHandler.Register(
            new RegisterParty(partyId, request.SyntheticName, request.SyntheticDocument, key is null ? null : Digest(key), digest),
            session, messages, cancellationToken, request.Profile, AuditDelivery(http, messages.TenantId!));
        session.LastModifiedBy = http.User.Identity!.Name!;
        session.CorrelationId = messages.CorrelationId ?? http.TraceIdentifier;
        session.CausationId = http.TraceIdentifier;
        foreach (var header in AuditHeaders(http, messages.TenantId!))
            session.SetHeader(header.Key, header.Value!);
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
