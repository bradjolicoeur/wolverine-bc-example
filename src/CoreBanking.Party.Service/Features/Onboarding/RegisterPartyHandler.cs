using CoreBanking.DemoFixtures;
using CoreBanking.Party.Api.Domain;
using CoreBanking.Party.Api.Persistence;
using CoreBanking.ServiceDefaults;
using Marten;
using Wolverine;

namespace CoreBanking.Party.Api.Features;

public sealed record RegisterParty(Guid PartyId, string SyntheticName, string SyntheticDocument,
    string? IdempotencyId = null, string? RequestDigest = null);

internal sealed record PartyRegistrationIdempotency(string Id, string RequestDigest, Guid PartyId, Guid OnboardingCaseId);
public sealed record RegisterPartyResponse(Guid PartyId, Guid OnboardingCaseId, bool AlreadyExists = false, bool IdempotencyConflict = false);

public static class RegisterPartyHandler
{
    public static async Task<RegisterPartyResponse> Handle(RegisterParty command, IDocumentSession session,
        IMessageContext messages, CancellationToken cancellationToken)
        => await Register(command, session, messages, cancellationToken);

    // HTTP profile data never becomes a Wolverine message or durable envelope.
    internal static async Task<RegisterPartyResponse> Register(RegisterParty command, IDocumentSession session,
        IMessageContext messages, CancellationToken cancellationToken, PartyProfileData? profile = null,
        DeliveryOptions? delivery = null)
    {
        if (command.PartyId == Guid.Empty || !SyntheticKycRules.IsValidInput(command.SyntheticName, command.SyntheticDocument))
            throw new ArgumentException("A non-empty party id and valid name and document reference are required.");
        if (command.IdempotencyId is not null)
        {
            var prior = await session.LoadAsync<PartyRegistrationIdempotency>(command.IdempotencyId, cancellationToken);
            if (prior is not null)
                return prior.RequestDigest == command.RequestDigest
                    ? new(prior.PartyId, prior.OnboardingCaseId)
                    : new(command.PartyId, Guid.Empty, IdempotencyConflict: true);
        }
        var existing = await session.Events.AggregateStreamAsync<Domain.Party>(command.PartyId, token: cancellationToken);
        if (existing is not null) return new(command.PartyId, existing.OnboardingCaseId, true);
        PartyAudit.Apply(session, messages);
        var caseId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        session.Events.StartStream<Domain.Party>(command.PartyId, new PartyRegistered(caseId, now));
        session.Events.StartStream<OnboardingCase>(caseId,
            new OnboardingStarted(command.PartyId, command.SyntheticName, command.SyntheticDocument, now));
        if (profile is not null)
            session.Store(new PartyProfile { Id = command.PartyId, Profile = profile });
        session.Store(PartyDirectoryMaterializer.Create(command.PartyId, profile, command.SyntheticName,
            command.SyntheticDocument, "Pending", null));
        if (command.IdempotencyId is not null)
            session.Store(new PartyRegistrationIdempotency(command.IdempotencyId, command.RequestDigest!, command.PartyId, caseId));
        await messages.PublishAsync(new RunSyntheticKyc(caseId), delivery ?? new DeliveryOptions { TenantId = session.TenantId });
        return new(command.PartyId, caseId);
    }
}

internal static class PartyAudit
{
    public static void Apply(IDocumentSession session, IMessageContext messages)
    {
        session.LastModifiedBy = messages.Envelope?.UserName;
        session.CorrelationId = messages.CorrelationId;
        session.CausationId = messages.Envelope?.Id.ToString();
        foreach (var header in messages.Envelope?.Headers ?? [])
            if (header.Key is "actor_kind" or "actor" or "actor_id" or "issuer" or "tenant_id")
                session.SetHeader(header.Key, header.Value!);
        session.SetHeader("publisher", "CoreBanking.Party.Api");
    }
}
