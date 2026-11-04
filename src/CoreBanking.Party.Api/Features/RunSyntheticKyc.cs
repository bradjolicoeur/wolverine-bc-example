using CoreBanking.DemoFixtures;
using CoreBanking.Party.Api.Domain;
using CoreBanking.Party.Api.Persistence;
using CoreBanking.Party.Contracts.V1;
using Marten;
using Wolverine;
using Wolverine.Marten;

namespace CoreBanking.Party.Api.Features;

public sealed record RunSyntheticKyc(Guid OnboardingCaseId);

public static class RunSyntheticKycHandler
{
    public static async Task<Events> Handle(RunSyntheticKyc command, [WriteAggregate] OnboardingCase onboardingCase,
        IDocumentSession session, IMessageContext messages)
    {
        if (onboardingCase.Completed) return [];
        PartyAudit.Apply(session, messages);
        var decision = SyntheticKycRules.Evaluate(onboardingCase.SyntheticName, onboardingCase.SyntheticDocument);
        var now = DateTimeOffset.UtcNow;
        var screened = new PartyScreened(decision.Approved, decision.ReasonCode, now);
        // Capture the directory version before reading the state used to rebuild it.
        var directory = await session.LoadAsync<PartyDirectoryEntry>(onboardingCase.PartyId);
        var party = await session.Events.AggregateStreamAsync<Domain.Party>(onboardingCase.PartyId);
        if (party is null) throw new InvalidOperationException("The onboarding case has no Party stream.");
        party.Apply(screened);

        var profile = await session.LoadAsync<PartyProfile>(onboardingCase.PartyId);
        var entry = PartyDirectoryMaterializer.Create(onboardingCase.PartyId, profile?.Profile,
            directory?.SyntheticName ?? onboardingCase.SyntheticName,
            directory is null ? onboardingCase.SyntheticDocument : null,
            party.State, party.EligibilityDecisionAt, directory);
        if (directory is null) session.Insert(entry);
        else if (PartyDirectoryMaterializer.Reconcile(directory, entry)) session.Store(entry);

        session.Events.Append(onboardingCase.PartyId, screened);
        var correlationId = Guid.TryParse(messages.CorrelationId, out var parsed) ? parsed : Guid.NewGuid();
        var delivery = new DeliveryOptions
        {
            TenantId = session.TenantId,
            Headers = { ["publisher"] = "CoreBanking.Party.Api", ["source_event_id"] = onboardingCase.Id.ToString("D") }
        };
        if (decision.Approved)
            await messages.PublishAsync(new PartyEligibleV1(session.TenantId, correlationId, onboardingCase.PartyId, now), delivery);
        else
            await messages.PublishAsync(new PartyIneligibleV1(session.TenantId, correlationId, onboardingCase.PartyId, now, decision.ReasonCode), delivery);
        return [new SyntheticKycCompleted(onboardingCase.PartyId, decision.Approved, decision.ReasonCode, now)];
    }
}
