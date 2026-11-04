using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CoreBanking.Accounts.Contracts.V1;
using JasperFx.Events;
using CoreBanking.ServiceDefaults;
using Marten;
using Marten.Linq;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;
using Wolverine.Marten;

namespace CoreBanking.Accounts.Api.Features;

public record OpenAccountRequest(decimal OpeningAmount = 0, string Currency = "USD", string? PartyId = null, Guid? ProductId = null, int? ProductVersion = null, DateOnly? AsOf = null);
public record OpenAccountResponse(Guid Id, string? AccountReference = null);

internal sealed record AccountOpenIdempotencyRecord(string Id, string RequestDigest, Guid AccountId);

internal sealed record AccountOpenOutcome(Guid AccountId, IStartStream? Stream, string? AccountReference = null, bool Conflict = false, bool InvalidKey = false, bool IneligibleParty = false, bool IneligibleProduct = false, bool ReferenceExhausted = false);

public static class OpenAccountEndpoint
{
    internal static string? FormatReference(string? reference) => reference is null ? null : $"••{reference}";

    public static IResult Before(OpenAccountRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.OpeningAmount < 0 || decimal.Round(request.OpeningAmount, 2) != request.OpeningAmount)
            errors[nameof(request.OpeningAmount)] = ["Opening amount must be non-negative with at most two decimal places."];
        if (request.Currency is null || request.Currency.Length != 3 ||
            request.Currency.Any(character => character is < 'A' or > 'Z'))
            errors[nameof(request.Currency)] = ["Currency must be a three-letter uppercase code."];
        else if (request.Currency is not ("USD" or "CAD" or "EUR"))
            errors[nameof(request.Currency)] = ["Supported currencies are USD, CAD and EUR."];
        if (!Guid.TryParse(request.PartyId, out var partyId) || partyId == Guid.Empty)
            errors[nameof(request.PartyId)] = ["PartyId must be a non-empty GUID for an eligible onboarded party."];
        if (request.ProductId is null || request.ProductId == Guid.Empty || request.ProductVersion is <= 0 || request.AsOf is null || request.AsOf == default(DateOnly))
            errors["Product"] = ["A productId, positive optional productVersion and explicit asOf business date are required."];
        if (errors.Count > 0) return Results.ValidationProblem(errors);
        return WolverineContinue.Result();
    }

    [WolverinePost("/api/accounts")]
    [Authorize(Policy = BankAuthentication.Policies.Teller)]
    public static async Task<(IResult, IStartStream?)> Post(
        OpenAccountRequest request, HttpContext http, IDocumentSession session, IMessageContext messages, CancellationToken cancellationToken)
    {
        var outcome = await OpenAccountCommand.Execute(request, http, session, messages, http.RequestAborted);
        if (outcome.IneligibleProduct) return (Results.BadRequest(new { error = "An eligible published product version matching the requested currency and business date is required." }), null);
        if (outcome.IneligibleParty) return (Results.BadRequest(new { error = "An eligible onboarded party is required to open an account." }), null);
        if (outcome.ReferenceExhausted) return (Results.Conflict(new { error = "Account display reference allocation is exhausted: each tenant can issue at most 9,999 unique references." }), null);
        if (outcome.InvalidKey) return (Results.BadRequest(new { error = "Idempotency-Key must contain 1–128 printable ASCII characters." }), null);
        if (outcome.Conflict) return (Results.Conflict(new { error = "Idempotency-Key was already used for a different request." }), null);
        return (Results.Created($"/api/accounts/{outcome.AccountId}", new OpenAccountResponse(outcome.AccountId, FormatReference(outcome.AccountReference))), outcome.Stream);
    }
}

internal static class OpenAccountCommand
{
    public static async Task<AccountOpenOutcome> Execute(
        OpenAccountRequest request, HttpContext http, IDocumentSession session, IMessageContext messages, CancellationToken cancellationToken)
    {
        var keys = http.Request.Headers["Idempotency-Key"];
        if (keys.Count > 1) return new AccountOpenOutcome(Guid.Empty, null, InvalidKey: true);
        var key = keys.Count == 0 ? null : keys[0];
        if (key is not null && (key.Length is < 1 or > 128 || key.Any(character => character is < '!' or > '~')))
            return new AccountOpenOutcome(Guid.Empty, null, InvalidKey: true);

        var requestDigest = Digest(string.Concat(
            request.OpeningAmount.ToString("G29", CultureInfo.InvariantCulture), "\n", request.Currency, "\n", request.PartyId ?? string.Empty, "\n", request.ProductId?.ToString("D"), "\n", request.ProductVersion?.ToString(CultureInfo.InvariantCulture), "\n", request.AsOf?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        if (key is not null)
        {
            var idempotencyId = Digest(key);
            var prior = await session.LoadAsync<AccountOpenIdempotencyRecord>(idempotencyId);
            if (prior is not null)
            {
                if (prior.RequestDigest != requestDigest) return new AccountOpenOutcome(Guid.Empty, null, Conflict: true);
                var reservation = (await session.Query<AccountReferenceReservation>()
                    .Where(x => x.AccountId == prior.AccountId).ToListAsync()).SingleOrDefault();
                return new AccountOpenOutcome(prior.AccountId, null, reservation?.Id);
            }
        }

        if (!Guid.TryParse(request.PartyId, out var partyId) || partyId == Guid.Empty ||
            await session.LoadAsync<EligibleParty>(partyId) is not { IsEligible: true })
            return new AccountOpenOutcome(Guid.Empty, null, IneligibleParty: true);

        var product = request.ProductId is { } productId ? await session.LoadAsync<AvailableProduct>(productId) : null;
        var selected = product?.Versions.Where(v => v.Terms.EffectiveFrom <= request.AsOf)
            .OrderByDescending(v => v.ProductVersion).FirstOrDefault();
        if (product is null || product.Retired || selected is null || selected.Terms.Currency != request.Currency ||
            request.ProductVersion is { } requestedVersion && requestedVersion != selected.ProductVersion)
            return new AccountOpenOutcome(Guid.Empty, null, IneligibleProduct: true);
        var terms = selected.Terms with { FeeRules = selected.Terms.FeeRules.ToArray() };

        var tenantId = messages.TenantId!;
        var id = key is null ? Guid.NewGuid() : StableAccountId(tenantId, key);
        IEventStream<AccountReferenceSequence>? allocator = null;
        if (key is not null)
        {
            allocator = await session.Events.FetchForExclusiveWriting<AccountReferenceSequence>(
                AccountReferenceAllocator.StreamId, cancellationToken);
            var committedReceipt = await session.LoadAsync<AccountOpenIdempotencyRecord>(Digest(key), cancellationToken);
            if (committedReceipt is not null)
            {
                if (committedReceipt.RequestDigest != requestDigest)
                    return new AccountOpenOutcome(Guid.Empty, null, Conflict: true);
                var committedReservation = (await session.Query<AccountReferenceReservation>()
                    .Where(x => x.AccountId == committedReceipt.AccountId).ToListAsync(cancellationToken)).SingleOrDefault();
                return new AccountOpenOutcome(committedReceipt.AccountId, null, committedReservation?.Id);
            }
        }
        var (accountReference, _) = allocator is null
            ? await AccountReferenceAllocator.AllocateAsync(session, id, cancellationToken)
            : await AccountReferenceAllocator.AllocateAsync(session, id, allocator, cancellationToken);
        if (accountReference is null) return new AccountOpenOutcome(Guid.Empty, null, ReferenceExhausted: true);
        var openedAt = DateTimeOffset.UtcNow;
        var actor = http.User.Identity!.Name!;
        var issuer = http.User.FindFirst("iss")!.Value;
        var subject = http.User.FindFirst("sub")!.Value;
        var audit = new AuditContext(
            new AuditActor("human", subject, issuer), tenantId, messages.CorrelationId ?? http.TraceIdentifier, http.TraceIdentifier);
        session.LastModifiedBy = actor;
        session.CorrelationId = audit.CorrelationId;
        session.CausationId = audit.CausationId;
        session.SetHeader("actor_kind", audit.Actor.Kind);
        session.SetHeader("actor", actor);
        session.SetHeader("actor_id", subject);
        session.SetHeader("issuer", issuer);
        session.SetHeader("tenant_id", tenantId);
        session.SetHeader("publisher", "CoreBanking.Accounts.Api");
        if (key is not null)
            session.Store(new AccountOpenIdempotencyRecord(Digest(key), requestDigest, id));

        var termsSnapshot = new AccountProductTermsSnapshotV1(
            terms.ProductId,
            terms.ProductVersion,
            terms.EffectiveFrom,
            terms.Currency,
            terms.AnnualInterestRate,
            terms.FeeRules.Select(fee => new AccountProductFeeRuleV1(fee.Code, fee.Amount)).ToArray(),
            terms.DayCountConvention,
            terms.RoundingPolicy);
        await messages.PublishAsync(new Contracts.AccountOpened(
            id, tenantId, request.OpeningAmount, request.Currency, openedAt)
        {
            PartyId = partyId.ToString("D"),
            BusinessDate = request.AsOf,
            Terms = termsSnapshot
        },
            new DeliveryOptions
            {
                TenantId = tenantId,
                Headers =
                {
                    ["actor_kind"] = "human",
                    ["actor"] = actor,
                    ["actor_id"] = subject,
                    ["issuer"] = issuer,
                    ["tenant_id"] = tenantId,
                    ["publisher"] = "CoreBanking.Accounts.Api",
                    ["source_event_id"] = id.ToString("D")
                }
            });

        return new AccountOpenOutcome(id, MartenOps.StartStream<DepositAccount>(id,
            new AccountOpened(request.OpeningAmount, request.Currency, openedAt, partyId.ToString("D"), terms, request.AsOf),
            new AccountDisplayReferenceAssigned(accountReference)), accountReference);
    }

    private static Guid StableAccountId(string tenantId, string key)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(tenantId, "\n", key)))[..16];
        bytes[7] = (byte)((bytes[7] & 0x0f) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);
        return new Guid(bytes);
    }

    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
