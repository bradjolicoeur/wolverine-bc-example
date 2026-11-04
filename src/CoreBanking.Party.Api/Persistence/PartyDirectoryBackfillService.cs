using CoreBanking.Party.Api.Domain;
using PartyAggregate = CoreBanking.Party.Api.Domain.Party;
using Marten;
using Marten.Exceptions;
using Marten.Linq;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CoreBanking.Party.Api.Persistence;

public sealed class PartyDirectoryBackfillService(
    IDocumentStore store,
    CoreBanking.ServiceDefaults.BankTenantRegistry tenants,
    ILogger<PartyDirectoryBackfillService> logger) : IHostedService
{
    private const string OnboardingStartedEventType = "onboarding_started";

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var tenant in tenants.All)
        {
            using var read = store.QuerySession(tenant.TenantId);
            var events = await read.Events.QueryAllRawEvents()
                .Where(envelope => envelope.EventTypeName == OnboardingStartedEventType)
                .ToListAsync(cancellationToken);
            var starts = events.Select(envelope => envelope.Data).OfType<OnboardingStarted>();
            var parties = starts.GroupBy(start => start.PartyId).Select(group => group.First()).ToArray();
            foreach (var start in parties)
                await ReconcilePartyAsync(tenant.TenantId, start, cancellationToken);
            logger.LogInformation("Reconciled {Count} Party directory entries for tenant {TenantId}",
                parties.Length, tenant.TenantId);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static bool IsConcurrencyConflict(Exception exception) => exception switch
    {
        JasperFx.ConcurrencyException or ConcurrentUpdateException or JasperFx.DocumentAlreadyExistsException => true,
        AggregateException aggregate => aggregate.Flatten().InnerExceptions.All(IsConcurrencyConflict),
        _ => false
    };

    private async Task ReconcilePartyAsync(string tenantId, OnboardingStarted start, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            using var session = store.LightweightSession(tenantId);
            // Capture the directory version before reading the state used to rebuild it.
            var current = await session.LoadAsync<PartyDirectoryEntry>(start.PartyId, cancellationToken);
            var party = await session.Events.AggregateStreamAsync<PartyAggregate>(start.PartyId, token: cancellationToken);
            if (party is null) return;

            var profile = await session.LoadAsync<PartyProfile>(start.PartyId, cancellationToken);
            var candidate = PartyDirectoryMaterializer.Create(start.PartyId, profile?.Profile, start.SyntheticName,
                start.SyntheticDocument, party.State, party.EligibilityDecisionAt, current);

            if (current is null)
            {
                session.Insert(candidate);
            }
            else if (!PartyDirectoryMaterializer.Reconcile(current, candidate))
            {
                return;
            }
            else
            {
                session.Store(candidate);
            }

            try
            {
                await session.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (Exception exception) when (IsConcurrencyConflict(exception) && attempt < 3)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(10 * (attempt + 1)), cancellationToken);
            }
        }

        throw new InvalidOperationException($"Could not reconcile Party directory entry {start.PartyId} in tenant {tenantId} after concurrency retries.");
    }
}
