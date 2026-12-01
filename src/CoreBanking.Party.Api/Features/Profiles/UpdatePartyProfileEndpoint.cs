using CoreBanking.Party.Api.Domain;
using CoreBanking.Party.Api.Persistence;
using CoreBanking.ServiceDefaults;
using Marten;
using Marten.Exceptions;
using Wolverine;
using Microsoft.AspNetCore.Authorization;
using Wolverine.Http;

namespace CoreBanking.Party.Api.Features;

public sealed record UpdatePartyProfileRequest(PartyProfileData? Profile)
{
    public override string ToString() => nameof(UpdatePartyProfileRequest);
}

public static class UpdatePartyProfileEndpoint
{
    public static IResult Before(UpdatePartyProfileRequest request)
    {
        var errors = request.Profile is null
            ? new Dictionary<string, string[]> { ["profile"] = ["A complete profile is required."] }
            : PartyProfileRules.Validate(request.Profile);
        return errors.Count == 0 ? WolverineContinue.Result() : Results.ValidationProblem(errors);
    }

    [WolverinePut("/api/tenants/{tenantId}/parties/{partyId}/profile")]
    [Authorize(Policy = BankAuthentication.Policies.PartyWrite)]
    public static async Task<IResult> Put(Guid partyId, UpdatePartyProfileRequest request,
        IDocumentStore store, IMessageContext messages, HttpContext http, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            using var session = store.LightweightSession(messages.TenantId!);
            // Capture the directory version before reading the state used to rebuild it.
            var current = await session.LoadAsync<PartyDirectoryEntry>(partyId, cancellationToken);
            var party = await session.Events.AggregateStreamAsync<Domain.Party>(partyId, token: cancellationToken);
            if (party is null) return Results.NotFound();

            var document = await session.LoadAsync<PartyProfile>(partyId, cancellationToken)
                ?? new PartyProfile { Id = partyId };
            document.Profile = request.Profile!;
            var onboardingCase = current is null
                ? await session.Events.AggregateStreamAsync<OnboardingCase>(party.OnboardingCaseId, token: cancellationToken)
                : null;
            if (current is null && onboardingCase is null) return Results.NotFound();

            var entry = PartyDirectoryMaterializer.Create(partyId, request.Profile!,
                current?.SyntheticName ?? onboardingCase!.SyntheticName,
                current is null ? onboardingCase!.SyntheticDocument : null,
                party.State, party.EligibilityDecisionAt, current);
            var updateDirectory = current is null || PartyDirectoryMaterializer.Reconcile(current, entry);

            session.Store(document);
            if (current is null) session.Insert(entry);
            else if (updateDirectory) session.Store(entry);
            PartyAudit.Apply(session, messages);
            session.LastModifiedBy = http.User.Identity?.Name;
            session.CorrelationId = messages.CorrelationId ?? http.TraceIdentifier;

            try
            {
                await session.SaveChangesAsync(cancellationToken);
                return Results.Ok(GetPartyProfileResponse.From(document));
            }
            catch (Exception exception) when (IsConcurrencyConflict(exception))
            {
                if (attempt == 3) return Results.Conflict(new { error = "Party profile changed concurrently; retry the request." });
                await Task.Delay(TimeSpan.FromMilliseconds(10 * (attempt + 1)), cancellationToken);
            }
        }

        throw new InvalidOperationException($"Could not update Party profile {partyId} after concurrency retries.");
    }

    private static bool IsConcurrencyConflict(Exception exception) => exception switch
    {
        JasperFx.ConcurrencyException or ConcurrentUpdateException or JasperFx.DocumentAlreadyExistsException => true,
        AggregateException aggregate => aggregate.Flatten().InnerExceptions.All(IsConcurrencyConflict),
        _ => false
    };
}
