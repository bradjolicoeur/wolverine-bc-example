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

        var identity = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { tenant, subject, issuer, operation, key }, Json));
        var id = Convert.ToHexString(identity);
        var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(semantics, Json)));
        await using var session = store.LightweightSession(new SessionOptions
        { TenantId = tenant, IsolationLevel = IsolationLevel.ReadCommitted });
        await session.BeginTransactionAsync(token);
        // Database-local, transaction-scoped serialization precedes the read. A losing
        // first writer sees the committed receipt under READ COMMITTED, or wins on rollback.
        await session.QueryAsync<bool>("select true from pg_advisory_xact_lock(?)", token,
            BinaryPrimitives.ReadInt64BigEndian(identity));
        var prior = await session.LoadAsync<ProcessAdmissionReceipt>(id, token);
        if (prior is not null)
            return prior.RequestDigest == digest
                ? Results.Content(prior.AcceptedJson, "application/json", statusCode: 202)
                : Results.Conflict(new { error = "Idempotency-Key was already accepted with different semantic facts." });

        var outbox = new MartenOutbox(runtime, session);
        var accepted = await publish(outbox);
        var json = JsonSerializer.Serialize(accepted, Json);
        session.Insert(new ProcessAdmissionReceipt(id, tenant, subject!, issuer!, operation, key, digest, json));
        await session.SaveChangesAsync(token);
        return Results.Content(json, "application/json", statusCode: 202);
    }
}
