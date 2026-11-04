using System.Globalization;
using CoreBanking.ServiceDefaults;
using JasperFx.Events;
using Marten;
using Marten.Linq;
using Marten.Events.Aggregation;
using Marten.Events.Projections;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CoreBanking.Accounts.Api.Features;

public sealed record AccountDisplayReferenceAssigned(string Reference);
internal sealed record AccountReferenceSequenceAdvanced(int LastIssued);

internal sealed class AccountReferenceSequence
{
    public Guid Id { get; set; }
    public int LastIssued { get; set; }
    public void Apply(AccountReferenceSequenceAdvanced advanced) => LastIssued = advanced.LastIssued;
}

public sealed class AccountReferenceAllocatorState
{
    public string Id { get; set; } = AccountReferenceAllocator.DocumentId;
    public int LastIssued { get; set; }
}

public sealed record AccountReferenceReservation(string Id, Guid AccountId);

public sealed class AccountReferenceExhaustedException() : InvalidOperationException(
    "Account display reference allocation is exhausted: each tenant can issue at most 9,999 unique references.");

internal static class AccountReferenceAllocator
{
    public const int Maximum = 9_999;
    public const string DocumentId = "account-display-reference-allocator";
    public static readonly Guid StreamId = Guid.Parse("c901ba41-20a0-4b6a-9a7a-f005b081f333");

    public static string? NextReference(int lastIssued) => lastIssued >= Maximum
        ? null
        : (lastIssued + 1).ToString("D4", CultureInfo.InvariantCulture);

    public static string? Allocate(IDocumentSession session, Guid accountId, int lastIssued,
        IEventStream<AccountReferenceSequence> allocator)
    {
        var reference = NextReference(lastIssued);
        if (reference is null) return null;
        var next = Parse(reference);
        session.Insert(new AccountReferenceReservation(reference, accountId));
        session.Store(new AccountReferenceAllocatorState { LastIssued = next });
        allocator.AppendOne(new AccountReferenceSequenceAdvanced(next));
        return reference;
    }

    public static async Task<(string? Reference, int LastIssued)> AllocateAsync(IDocumentSession session,
        Guid accountId, CancellationToken cancellationToken)
    {
        var allocator = await session.Events.FetchForExclusiveWriting<AccountReferenceSequence>(StreamId, cancellationToken);
        return await AllocateAsync(session, accountId, allocator, cancellationToken);
    }

    public static async Task<(string? Reference, int LastIssued)> AllocateAsync(IDocumentSession session,
        Guid accountId, IEventStream<AccountReferenceSequence> allocator, CancellationToken cancellationToken)
    {
        var state = await session.LoadAsync<AccountReferenceAllocatorState>(DocumentId, cancellationToken);
        var lastIssued = Math.Max(allocator.Aggregate?.LastIssued ?? 0, state?.LastIssued ?? 0);
        var prior = await session.Query<AccountReferenceReservation>().Where(x => x.AccountId == accountId)
            .ToListAsync(cancellationToken);
        if (prior.Count > 1) throw new InvalidOperationException($"Account {accountId} has multiple display reference reservations.");
        if (prior.Count == 1)
        {
            var number = Parse(prior[0].Id);
            var highWater = Math.Max(lastIssued, number);
            if (highWater > lastIssued)
            {
                allocator.AppendOne(new AccountReferenceSequenceAdvanced(highWater));
                state ??= new AccountReferenceAllocatorState();
                state.LastIssued = highWater;
                session.Store(state);
            }
            return (prior[0].Id, highWater);
        }
        var reference = Allocate(session, accountId, lastIssued, allocator);
        return (reference, lastIssued);
    }

    public static int Parse(string reference) =>
        reference.Length == 4 && int.TryParse(reference, NumberStyles.None, CultureInfo.InvariantCulture, out var value) &&
        value is >= 1 and <= Maximum ? value : throw new InvalidOperationException("Stored account display reference is invalid.");
}

public sealed class AccountDirectoryEntry
{
    public Guid Id { get; set; }
    public Guid? PartyId { get; set; }
    public string? AccountReference { get; set; }
    public string Status { get; set; } = "Open";
    public string Currency { get; set; } = "USD";
    public Guid? ProductId { get; set; }
    public int? ProductVersion { get; set; }
}

public sealed class ProductVersionDisplay
{
    public string Id { get; set; } = "";
    public Guid ProductId { get; set; }
    public int ProductVersion { get; set; }
    public string Name { get; set; } = "";
    public string? ProductType { get; set; }
    public string? FriendlyCode { get; set; }
    public int MetadataRevision { get; set; }
}

public sealed class AccountDirectoryProjection : SingleStreamProjection<AccountDirectoryEntry, Guid>
{
    public AccountDirectoryEntry Create(IEvent<AccountOpened> opened) => new()
    {
        Id = opened.StreamId,
        PartyId = Guid.TryParse(opened.Data.PartyId, out var partyId) ? partyId : null,
        Currency = opened.Data.Currency,
        ProductId = opened.Data.Terms?.ProductId,
        ProductVersion = opened.Data.Terms?.ProductVersion
    };

    public void Apply(IEvent<AccountDisplayReferenceAssigned> assigned, AccountDirectoryEntry entry) =>
        entry.AccountReference = assigned.Data.Reference;
    public void Apply(IEvent<AccountFrozen> _, AccountDirectoryEntry entry) => entry.Status = "Frozen";
    public void Apply(IEvent<AccountUnfrozen> _, AccountDirectoryEntry entry) => entry.Status = "Open";
    public void Apply(IEvent<AccountMarkedDormant> _, AccountDirectoryEntry entry) => entry.Status = "Dormant";
    public void Apply(IEvent<AccountReactivated> _, AccountDirectoryEntry entry) => entry.Status = "Open";
    public void Apply(IEvent<AccountClosed> _, AccountDirectoryEntry entry) => entry.Status = "Closed";
}

public sealed class AccountReferenceBackfillService(
    IDocumentStore store,
    BankTenantRegistry tenants,
    ILogger<AccountReferenceBackfillService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var tenant in tenants.All)
            await ReconcileTenantAsync(tenant.TenantId, cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task ReconcileTenantAsync(string tenantId, CancellationToken cancellationToken)
    {
        IReadOnlyList<IEvent> events;
        using (var read = store.QuerySession(tenantId))
            events = await read.Events.QueryAllRawEvents().ToListAsync(cancellationToken);
        var openings = events.Where(x => x.Data is AccountOpened)
            .GroupBy(x => x.StreamId)
            .Select(group => group.OrderBy(x => x.Timestamp).First())
            .Select(envelope => new
            {
                Event = envelope,
                OpenedAt = ((AccountOpened)envelope.Data).OpenedAt is { } openedAt && openedAt != default
                    ? openedAt
                    : envelope.Timestamp
            })
            .OrderBy(x => x.OpenedAt).ThenBy(x => x.Event.StreamId)
            .Select(x => x.Event)
            .ToArray();
        var assigned = events.Where(x => x.Data is AccountDisplayReferenceAssigned)
            .GroupBy(x => x.StreamId)
            .ToDictionary(g => g.Key, g => g.Select(x => ((AccountDisplayReferenceAssigned)x.Data).Reference)
                .Distinct(StringComparer.Ordinal).ToArray());

        foreach (var pair in assigned)
        {
            if (pair.Value.Length != 1)
                throw new InvalidOperationException($"Account {pair.Key} has conflicting display reference assignments.");
            _ = AccountReferenceAllocator.Parse(pair.Value[0]);
        }
        var referenceOwners = events.Where(x => x.Data is AccountDisplayReferenceAssigned)
            .Select(x => (x.StreamId, Reference: ((AccountDisplayReferenceAssigned)x.Data).Reference))
            .GroupBy(x => x.Reference, StringComparer.Ordinal);
        if (referenceOwners.Any(group => group.Select(x => x.StreamId).Distinct().Count() > 1))
            throw new InvalidOperationException("Stored account display references are duplicated within the tenant.");

        await ReconcileReservationsAsync(tenantId, assigned, cancellationToken);
        var allocationExhausted = false;
        foreach (var opening in openings)
        {
            if (!assigned.ContainsKey(opening.StreamId) && !allocationExhausted)
            {
                try
                {
                    await AssignLegacyReferenceAsync(tenantId, opening.StreamId, cancellationToken);
                }
                catch (AccountReferenceExhaustedException)
                {
                    allocationExhausted = true;
                    logger.LogWarning("Account reference backfill stopped for tenant {TenantId}: the 9,999-reference ceiling was reached.", tenantId);
                }
            }

            await ReconcileDirectoryEntryAsync(tenantId, opening.StreamId, cancellationToken);
        }
        logger.LogInformation("Reconciled {Count} Accounts directory references for tenant {TenantId}", openings.Length, tenantId);
    }

    private async Task ReconcileReservationsAsync(string tenantId,
        IReadOnlyDictionary<Guid, string[]> assignments, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var session = store.LightweightSession(tenantId);
                var allocatorStream = await session.Events.FetchForExclusiveWriting<AccountReferenceSequence>(
                    AccountReferenceAllocator.StreamId, cancellationToken);
                var existing = await session.Query<AccountReferenceReservation>().ToListAsync(cancellationToken);
                var byReference = existing.ToDictionary(x => x.Id, StringComparer.Ordinal);
                var byAccount = existing.ToDictionary(x => x.AccountId);
                var highWater = Math.Max(allocatorStream.Aggregate?.LastIssued ?? 0,
                    (await session.LoadAsync<AccountReferenceAllocatorState>(AccountReferenceAllocator.DocumentId, cancellationToken))?.LastIssued ?? 0);

                foreach (var (accountId, values) in assignments)
                {
                    var reference = values[0];
                    var number = AccountReferenceAllocator.Parse(reference);
                    highWater = Math.Max(highWater, number);
                    if (byReference.TryGetValue(reference, out var reservation))
                    {
                        if (reservation.AccountId != accountId)
                            throw new InvalidOperationException($"Account reference {reference} is reserved for a different account in tenant {tenantId}.");
                        continue;
                    }
                    if (byAccount.TryGetValue(accountId, out reservation) && reservation.Id != reference)
                        throw new InvalidOperationException($"Account {accountId} has a reservation that conflicts with its assigned reference.");
                    session.Insert(new AccountReferenceReservation(reference, accountId));
                }

                foreach (var reservation in existing)
                    highWater = Math.Max(highWater, AccountReferenceAllocator.Parse(reservation.Id));
                var current = allocatorStream.Aggregate?.LastIssued ?? 0;
                if (allocatorStream.Aggregate is null || highWater > current)
                    allocatorStream.AppendOne(new AccountReferenceSequenceAdvanced(highWater));
                var state = await session.LoadAsync<AccountReferenceAllocatorState>(AccountReferenceAllocator.DocumentId, cancellationToken);
                if (state is null)
                {
                    if (highWater > 0) session.Insert(new AccountReferenceAllocatorState { LastIssued = highWater });
                }
                else if (highWater > state.LastIssued)
                {
                    state.LastIssued = highWater;
                    session.Store(state);
                }
                await session.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (Exception exception) when (IsRetryable(exception) && attempt < 4)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20 * (attempt + 1)), cancellationToken);
            }
        }
    }

    private async Task ReconcileDirectoryEntryAsync(string tenantId, Guid accountId, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var session = store.LightweightSession(tenantId);
                var accountStream = await session.Events.FetchForExclusiveWriting<DepositAccount>(accountId, cancellationToken);
                var account = accountStream.Aggregate;
                if (account is null) return;

                var entry = new AccountDirectoryEntry
                {
                    Id = accountId,
                    PartyId = Guid.TryParse(account.PartyId, out var partyId) ? partyId : null,
                    AccountReference = account.AccountReference,
                    Status = account.Status,
                    Currency = account.Currency,
                    ProductId = account.Terms?.ProductId,
                    ProductVersion = account.Terms?.ProductVersion
                };
                var existing = await session.LoadAsync<AccountDirectoryEntry>(accountId, cancellationToken);
                if (existing is not null && existing.PartyId == entry.PartyId &&
                    existing.AccountReference == entry.AccountReference && existing.Status == entry.Status &&
                    existing.Currency == entry.Currency && existing.ProductId == entry.ProductId &&
                    existing.ProductVersion == entry.ProductVersion)
                    return;

                session.Store(entry);
                await session.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (Exception exception) when (IsRetryable(exception) && attempt < 4)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20 * (attempt + 1)), cancellationToken);
            }
        }
    }

    private async Task AssignLegacyReferenceAsync(string tenantId, Guid accountId, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var session = store.LightweightSession(tenantId);
                var allocatorStream = await session.Events.FetchForExclusiveWriting<AccountReferenceSequence>(
                    AccountReferenceAllocator.StreamId, cancellationToken);
                var accountStream = await session.Events.FetchForExclusiveWriting<DepositAccount>(accountId, cancellationToken);
                if (accountStream.Aggregate is null || accountStream.Aggregate.AccountReference is not null) return;
                var state = await session.LoadAsync<AccountReferenceAllocatorState>(AccountReferenceAllocator.DocumentId, cancellationToken);
                var reservations = await session.Query<AccountReferenceReservation>().Where(x => x.AccountId == accountId)
                    .ToListAsync(cancellationToken);
                if (reservations.Count > 1) throw new InvalidOperationException($"Account {accountId} has multiple display reference reservations.");
                var lastIssued = Math.Max(allocatorStream.Aggregate?.LastIssued ?? 0, state?.LastIssued ?? 0);
                var reference = reservations.Count == 1
                    ? reservations[0].Id
                    : AccountReferenceAllocator.Allocate(session, accountId, lastIssued, allocatorStream);
                if (reference is null) throw new AccountReferenceExhaustedException();
                accountStream.AppendOne(new AccountDisplayReferenceAssigned(reference));
                await session.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (Exception exception) when (IsRetryable(exception) && attempt < 4)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20 * (attempt + 1)), cancellationToken);
            }
        }
    }

    private static bool IsRetryable(Exception exception) => exception switch
    {
        JasperFx.ConcurrencyException or JasperFx.DocumentAlreadyExistsException or
            Marten.Exceptions.ConcurrentUpdateException or Marten.Exceptions.ExistingStreamIdCollisionException => true,
        AggregateException aggregate => aggregate.Flatten().InnerExceptions.Count > 0 && aggregate.Flatten().InnerExceptions.All(IsRetryable),
        _ => false
    };
}
