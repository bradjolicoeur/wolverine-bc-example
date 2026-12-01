using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Http;
using Wolverine.Marten;
using Wolverine;
using Wolverine.Runtime;
using System.Data;
using Marten.Services;

namespace CoreBanking.Processes;

/// <summary>
/// The durable receipt for an accepted operation, used to replay the original response
/// when the same caller retries with the same idempotency key.
/// </summary>
public sealed record ProcessAdmissionReceipt(
    string Id, string TenantId, string ActorId, string Issuer, string Operation,
    string Key, string RequestDigest, string AcceptedJson);

public static class ProcessAdmission
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static bool TryReadKey(HttpRequest request, out string key)
    {
        var keys = request.Headers["Idempotency-Key"];
        key = keys.Count == 1 ? keys[0] ?? "" : "";
        // Require one visible-ASCII, non-space key so it is unambiguous and bounded for storage.
        return key.Length is >= 1 and <= 128 && key.All(c => c is >= '!' and <= '~');
    }

    public static async Task<IResult> ExecuteAsync<T>(
        HttpContext http, BankTenantRegistry tenants, string tenant, string operation,
        object semantics, IDocumentStore store, IWolverineRuntime runtime,
        Func<IMartenOutbox, Task<T>> publish, CancellationToken token)
    {
        var subject = http.User.FindFirst("sub")?.Value;
        var issuer = http.User.FindFirst("iss")?.Value;
        if (tenants.ResolveTenant(http.User) != tenant || !tenants.IsKnown(tenant, issuer) ||
            string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(http.User.Identity?.Name))
            return Results.Forbid();
        if (!TryReadKey(http.Request, out var key))
            return Results.BadRequest(new { error = "Exactly one Idempotency-Key of 1–128 printable non-space ASCII characters is required." });

        // The identity scopes a key to tenant, authenticated actor/issuer, and operation.
        // The digest separately fingerprints semantic request facts for replay comparison.
        var identity = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { tenant, subject, issuer, operation, key }, Json));
        var id = Convert.ToHexString(identity);
        var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(semantics, Json)));
        await using var session = store.LightweightSession(new SessionOptions
        { TenantId = tenant, IsolationLevel = IsolationLevel.ReadCommitted });
        // The receipt and published outbox messages share this transaction; do not acknowledge
        // admission unless both are persisted successfully.
        await session.BeginTransactionAsync(token);
        // Serialize requests with the same scoped identity before reading the receipt.
        // The transaction-scoped PostgreSQL lock releases on commit/rollback: a contender
        // then sees the winner's committed receipt under READ COMMITTED, or proceeds if it rolled back.
        await session.QueryAsync<bool>("select true from pg_advisory_xact_lock(?)", token,
            BinaryPrimitives.ReadInt64BigEndian(identity));
        var prior = await session.LoadAsync<ProcessAdmissionReceipt>(id, token);
        if (prior is not null)
            // Matching semantics replay the original accepted response; changed semantics conflict.
            return prior.RequestDigest == digest
                ? Results.Content(prior.AcceptedJson, "application/json", statusCode: 202)
                : Results.Conflict(new { error = "Idempotency-Key was already accepted with different semantic facts." });

        var outbox = new MartenOutbox(runtime, session);
        var accepted = await publish(outbox);
        var json = JsonSerializer.Serialize(accepted, Json);
        session.Insert(new ProcessAdmissionReceipt(id, tenant, subject!, issuer!, operation, key, digest, json));
        // Save the receipt and outbox work atomically before returning the accepted response.
        await session.SaveChangesAsync(token);
        return Results.Content(json, "application/json", statusCode: 202);
    }
}
