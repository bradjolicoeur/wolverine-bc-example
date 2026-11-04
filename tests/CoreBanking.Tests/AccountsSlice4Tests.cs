extern alias AccountsApi;

using Alba;
using CoreBanking.Accounts.Api;
using CoreBanking.Accounts.Api.Features;
using CoreBanking.Accounts.Api.Identity;
using CoreBanking.Accounts.Api.Persistence;
using CoreBanking.Products.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Wolverine;
using Xunit;
using AccountsProgram = AccountsApi::Program;

namespace CoreBanking.Tests;

[CollectionDefinition("AccountsSlice4", DisableParallelization = true)]
public sealed class AccountsSlice4Collection : ICollectionFixture<AspireFixture>;

[Collection("AccountsSlice4")]
public sealed class AccountsSlice4Tests(AspireFixture fixture, AccountProductionHttpFixture accounts)
    : IClassFixture<AccountProductionHttpFixture>
{
    private const string Tenant = "demobank";
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;
    private IDocumentStore Store => accounts.Host.DocumentStore();

    [Fact]
    public async Task ConcurrentAccountReferenceAllocationsAreUniqueAndTenantLocal()
    {
        const int count = 16;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = 0;
        var work = Enumerable.Range(0, count).Select(async _ =>
        {
            using var session = Store.LightweightSession(Tenant);
            if (Interlocked.Increment(ref ready) == count) start.SetResult();
            await start.Task.WaitAsync(Cancellation);
            var accountId = Guid.NewGuid();
            var (reference, _) = await AccountReferenceAllocator.AllocateAsync(session, accountId, Cancellation);
            Assert.NotNull(reference);
            session.Events.StartStream<DepositAccount>(accountId,
                AccountProductionHttpTests.Opened(Tenant, accounts.OwnerPartyIds[Tenant]),
                new AccountDisplayReferenceAssigned(reference));
            await session.SaveChangesAsync(Cancellation);
            return reference!;
        }).ToArray();

        var references = await Task.WhenAll(work);
        Assert.Equal(count, references.Distinct(StringComparer.Ordinal).Count());
        Assert.All(references, reference => Assert.Matches("^[0-9]{4}$", reference));

        var sameAccountId = Guid.NewGuid();
        foreach (var tenant in new[] { "demobank", "harborcu" })
        {
            using var session = Store.LightweightSession(tenant);
            session.Insert(new AccountReferenceReservation("9000", sameAccountId));
            await session.SaveChangesAsync(Cancellation);
        }
        foreach (var tenant in new[] { "demobank", "harborcu" })
        {
            using var read = Store.QuerySession(tenant);
            Assert.Equal(sameAccountId, (await read.LoadAsync<AccountReferenceReservation>("9000", Cancellation))!.AccountId);
        }
    }

    [Fact]
    public async Task ParallelReconciliationInitializesAnEmptyAllocatorWithoutDuplicateReferences()
    {
        using var empty = DocumentStore.For(options =>
        {
            options.DatabaseSchemaName = $"slice4_allocator_{Guid.NewGuid():N}";
            MartenConfiguration.Configure(options, accounts.Host.Services.GetRequiredService<TenantDatabaseRegistry>());
        });
        try
        {
            await empty.Storage.ApplyAllConfiguredChangesToDatabaseAsync();
            var partyId = Guid.NewGuid().ToString("D");
            var accountIds = new[] { Guid.NewGuid(), Guid.NewGuid() };
            using (var seed = empty.LightweightSession(Tenant))
            {
                foreach (var accountId in accountIds)
                    seed.Events.StartStream<DepositAccount>(accountId, AccountProductionHttpTests.Opened(Tenant, partyId));
                await seed.SaveChangesAsync(Cancellation);
            }

            var listener = new SimultaneousSaveListener();
            var listeners = ((StoreOptions)empty.Options).Listeners;
            listeners.Add(listener);
            try
            {
                var service = new AccountReferenceBackfillService(empty,
                    accounts.Host.Services.GetRequiredService<BankTenantRegistry>(),
                    accounts.Host.Services.GetRequiredService<ILogger<AccountReferenceBackfillService>>());
                await Task.WhenAll(
                    service.ReconcileTenantAsync(Tenant, Cancellation),
                    service.ReconcileTenantAsync(Tenant, Cancellation));
            }
            finally
            {
                listeners.Remove(listener);
            }

            Assert.True(listener.InitializationsObserved >= 2,
                "Both reconciliation transactions must observe the missing allocator before either commits.");
            using var verify = empty.QuerySession(Tenant);
            var allocatorEvents = await verify.Events.FetchStreamAsync(AccountReferenceAllocator.StreamId, token: Cancellation);
            Assert.Equal(accountIds.Length + 1, allocatorEvents.Count);
            var sequence = await verify.Events.AggregateStreamAsync<AccountReferenceSequence>(
                AccountReferenceAllocator.StreamId, token: Cancellation);
            Assert.Equal(accountIds.Length, sequence!.LastIssued);
            var reservations = await verify.Query<AccountReferenceReservation>().ToListAsync(Cancellation);
            Assert.Equal(accountIds.Length, reservations.Count);
            Assert.Equal(accountIds.Length, reservations.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count());
            Assert.Equal(accountIds.Length, reservations.Select(x => x.AccountId).Distinct().Count());
            var references = new List<string>();
            foreach (var accountId in accountIds)
            {
                var account = await verify.Events.AggregateStreamAsync<DepositAccount>(accountId, token: Cancellation);
                Assert.NotNull(account);
                Assert.NotNull(account.AccountReference);
                references.Add(account.AccountReference);
            }
            Assert.Equal(accountIds.Length, references.Distinct(StringComparer.Ordinal).Count());
        }
        finally
        {
            await empty.Advanced.Clean.CompletelyRemoveAllAsync();
        }
    }

    [Fact]
    public async Task ConcurrentAccountOpeningsAndIdempotentReplayReturnOneStableReference()
    {
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync(Tenant, "teller");
        var partyId = Guid.Parse(accounts.OwnerPartyIds[Tenant]);
        var productId = Guid.NewGuid();
        var terms = new AccountProductTerms(productId, 1, SyntheticTestData.BusinessDate, "USD", 0.02m,
            [], "Actual365", "ToEven");
        using (var setup = Store.LightweightSession(Tenant))
        {
            setup.Store(new EligibleParty(partyId, true, DateTimeOffset.UtcNow));
            setup.Store(new AvailableProduct { Id = productId, Versions = [new AvailableProductVersion(1, terms)] });
            await setup.SaveChangesAsync(Cancellation);
        }

        const int count = 8;
        var ready = 0;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var opens = Enumerable.Range(0, count).Select(async index =>
        {
            var key = $"slice4-open-{Guid.NewGuid():N}";
            if (Interlocked.Increment(ref ready) == count) start.SetResult();
            await start.Task.WaitAsync(Cancellation);
            var result = await PostOpenAsync(token, key, new OpenTenantAccountRequest(10m, "USD",
                partyId.ToString("D"), productId, 1, SyntheticTestData.BusinessDate));
            Assert.Equal(201, result.Context.Response.StatusCode);
            return (Key: key, Response: (await result.ReadAsJsonAsync<OpenTenantAccountResponse>())!);
        }).ToArray();
        var created = await Task.WhenAll(opens);
        var references = created.Select(x => x.Response.AccountReference).ToArray();
        Assert.Equal(count, references.Distinct(StringComparer.Ordinal).Count());
        Assert.All(references, reference => Assert.Matches("^••[0-9]{4}$", reference!));

        var replay = await PostOpenAsync(token, created[0].Key,
            new OpenTenantAccountRequest(10m, "USD", partyId.ToString("D"), productId, 1, SyntheticTestData.BusinessDate));
        Assert.Equal(201, replay.Context.Response.StatusCode);
        var replayed = (await replay.ReadAsJsonAsync<OpenTenantAccountResponse>())!;
        Assert.Equal(created[0].Response, replayed);

        var duplicateKey = $"slice4-concurrent-idempotency-{Guid.NewGuid():N}";
        var duplicateResults = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => PostOpenAsync(token, duplicateKey,
            new OpenTenantAccountRequest(10m, "USD", partyId.ToString("D"), productId, 1, SyntheticTestData.BusinessDate))));
        foreach (var duplicateResult in duplicateResults)
            Assert.True(duplicateResult.Context.Response.StatusCode == 201,
                $"Concurrent same-key opening returned HTTP {duplicateResult.Context.Response.StatusCode}: {await duplicateResult.ReadAsTextAsync()}");
        var duplicateResponses = await Task.WhenAll(duplicateResults.Select(result => result.ReadAsJsonAsync<OpenTenantAccountResponse>()));
        Assert.Equal(duplicateResponses[0], duplicateResponses[1]);
        using (var duplicateRead = Store.QuerySession(Tenant))
        {
            var duplicateEvents = await duplicateRead.Events.FetchStreamAsync(duplicateResponses[0]!.Id, token: Cancellation);
            Assert.Equal(2, duplicateEvents.Count);
        }

        var changed = await PostOpenAsync(token, created[0].Key,
            new OpenTenantAccountRequest(11m, "USD", partyId.ToString("D"), productId, 1, SyntheticTestData.BusinessDate));
        Assert.Equal(409, changed.Context.Response.StatusCode);

        using var verify = Store.QuerySession(Tenant);
        foreach (var account in created)
        {
            var stream = await verify.Events.FetchStreamAsync(account.Response.Id, token: Cancellation);
            Assert.Equal(2, stream.Count);
            Assert.Single(stream.Select(x => x.Data).OfType<AccountDisplayReferenceAssigned>());
        }
    }

    [Fact]
    public async Task RestoreReconcilesReservationsAndBackfillIsOrderedRestartableAndReplaySafe()
    {
        var backfill = accounts.Host.Services.GetRequiredService<AccountReferenceBackfillService>();
        await backfill.ReconcileTenantAsync(Tenant, Cancellation);
        var partyId = Guid.NewGuid();
        var assignedId = Guid.NewGuid();
        var earlyLegacyId = Guid.NewGuid();
        var lateLegacyId = Guid.NewGuid();
        var highWater = await CurrentHighWaterAsync(Tenant);
        Assert.True(highWater <= AccountReferenceAllocator.Maximum - 4);
        var assignedReference = (highWater + 4).ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
        await SeedAccountAsync(assignedId, partyId, assignedReference, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        await SeedAccountAsync(earlyLegacyId, partyId, null, new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero));
        await SeedAccountAsync(lateLegacyId, partyId, null, new DateTimeOffset(2026, 1, 3, 0, 0, 0, TimeSpan.Zero));

        await backfill.ReconcileTenantAsync(Tenant, Cancellation);
        var early = await ReferenceAsync(earlyLegacyId);
        var late = await ReferenceAsync(lateLegacyId);
        Assert.True(early == (highWater + 5).ToString("D4", System.Globalization.CultureInfo.InvariantCulture),
            $"Expected backfill to continue after assigned reference {assignedReference}; got {early}.");
        Assert.True(late == (highWater + 6).ToString("D4", System.Globalization.CultureInfo.InvariantCulture),
            $"Expected later opening to receive the next reference; got {late}.");
        Assert.Equal(assignedReference, await ReferenceAsync(assignedId));

        var eventCounts = await EventCountsAsync(assignedId, earlyLegacyId, lateLegacyId);
        await backfill.ReconcileTenantAsync(Tenant, Cancellation);
        Assert.Equal(eventCounts, await EventCountsAsync(assignedId, earlyLegacyId, lateLegacyId));
        Assert.Equal(early, await ReferenceAsync(earlyLegacyId));
        Assert.Equal(late, await ReferenceAsync(lateLegacyId));

        using (var write = Store.LightweightSession(Tenant))
        {
            var stream = await write.Events.FetchForWriting<DepositAccount>(earlyLegacyId, Cancellation);
            stream.AppendOne(new AccountClosed("close-reference-test", "synthetic", SyntheticTestData.BusinessDate, DateTimeOffset.UtcNow));
            await write.SaveChangesAsync(Cancellation);
        }
        using (var daemon = await Store.BuildProjectionDaemonAsync(Tenant))
            await daemon.RebuildProjectionAsync<AccountDirectoryProjection>(Cancellation);
        using var verify = Store.QuerySession(Tenant);
        var directory = await verify.LoadAsync<AccountDirectoryEntry>(earlyLegacyId, Cancellation);
        Assert.NotNull(directory);
        Assert.Equal(early, directory.AccountReference);
        Assert.Equal("Closed", directory.Status);
        var aggregate = await verify.Events.AggregateStreamAsync<DepositAccount>(earlyLegacyId, token: Cancellation);
        Assert.Equal(10m, aggregate!.CurrentBalance);
    }

    [Fact]
    public async Task ReconciliationRepairsLegacyDirectoryFromFullHistoryAndKeepsConcurrentChanges()
    {
        var backfill = accounts.Host.Services.GetRequiredService<AccountReferenceBackfillService>();
        var partyId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        const int productVersion = 4;
        var firstId = Guid.NewGuid();
        var concurrentId = Guid.NewGuid();
        var firstOpenedAt = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero);
        var concurrentOpenedAt = new DateTimeOffset(2026, 1, 3, 0, 0, 0, TimeSpan.Zero);
        var firstTerms = new AccountProductTerms(productId, productVersion, new DateOnly(2026, 1, 1), "CAD", 0.02m,
            [], "Actual365", "ToEven");
        var concurrentTerms = new AccountProductTerms(productId, productVersion, new DateOnly(2026, 1, 1), "EUR", 0.03m,
            [], "Actual365", "ToEven");

        await SeedLegacyAccountAsync(firstId, partyId, "CAD", firstTerms, firstOpenedAt,
            new AccountClosed("legacy-close", "synthetic", SyntheticTestData.BusinessDate, firstOpenedAt.AddDays(1)));
        await SeedLegacyAccountAsync(concurrentId, partyId, "EUR", concurrentTerms, concurrentOpenedAt);
        using (var removeDirectory = Store.LightweightSession(Tenant))
        {
            removeDirectory.Delete<AccountDirectoryEntry>(firstId);
            removeDirectory.Delete<AccountDirectoryEntry>(concurrentId);
            await removeDirectory.SaveChangesAsync(Cancellation);
        }
        using (var verifyMissing = Store.QuerySession(Tenant))
        {
            Assert.Null(await verifyMissing.LoadAsync<AccountDirectoryEntry>(firstId, Cancellation));
            Assert.Null(await verifyMissing.LoadAsync<AccountDirectoryEntry>(concurrentId, Cancellation));
        }

        var concurrentChange = new ConcurrentBackfillChange(Store, firstId, concurrentId);
        var listeners = ((StoreOptions)Store.Options).Listeners;
        listeners.Add(concurrentChange);
        try
        {
            await backfill.ReconcileTenantAsync(Tenant, Cancellation);
        }
        finally
        {
            listeners.Remove(concurrentChange);
        }

        Assert.True(concurrentChange.Fired, "The lifecycle update must commit while backfill is assigning the earlier account.");
        using var verify = Store.QuerySession(Tenant);
        var firstEntry = await verify.LoadAsync<AccountDirectoryEntry>(firstId, Cancellation);
        Assert.NotNull(firstEntry);
        Assert.Equal(partyId, firstEntry.PartyId);
        Assert.Equal("CAD", firstEntry.Currency);
        Assert.Equal(productId, firstEntry.ProductId);
        Assert.Equal(productVersion, firstEntry.ProductVersion);
        Assert.Equal("Closed", firstEntry.Status);
        Assert.Matches("^[0-9]{4}$", firstEntry.AccountReference!);

        var concurrentEntry = await verify.LoadAsync<AccountDirectoryEntry>(concurrentId, Cancellation);
        Assert.NotNull(concurrentEntry);
        Assert.Equal(partyId, concurrentEntry.PartyId);
        Assert.Equal("EUR", concurrentEntry.Currency);
        Assert.Equal(productId, concurrentEntry.ProductId);
        Assert.Equal(productVersion, concurrentEntry.ProductVersion);
        Assert.Equal("Closed", concurrentEntry.Status);
        Assert.Matches("^[0-9]{4}$", concurrentEntry.AccountReference!);
        Assert.NotEqual(firstEntry.AccountReference, concurrentEntry.AccountReference);

        var eventCounts = await EventCountsAsync(firstId, concurrentId);
        await backfill.ReconcileTenantAsync(Tenant, Cancellation);
        Assert.Equal(eventCounts, await EventCountsAsync(firstId, concurrentId));
        Assert.Single((await verify.Events.FetchStreamAsync(firstId, token: Cancellation))
            .Select(x => x.Data).OfType<AccountDisplayReferenceAssigned>());
        Assert.Single((await verify.Events.FetchStreamAsync(concurrentId, token: Cancellation))
            .Select(x => x.Data).OfType<AccountDisplayReferenceAssigned>());
        Assert.Equal(10m, (await verify.Events.AggregateStreamAsync<DepositAccount>(concurrentId, token: Cancellation))!.CurrentBalance);
    }

    [Fact]
    public async Task ExhaustedTenantReturnsClearConflictWithoutOpeningAnAccount()
    {
        const string tenant = "harborcu";
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync(tenant, "teller");
        var partyId = Guid.Parse(accounts.OwnerPartyIds[tenant]);
        var productId = Guid.NewGuid();
        var terms = new AccountProductTerms(productId, 1, SyntheticTestData.BusinessDate, "CAD", 0.02m,
            [], "Actual365", "ToEven");
        using (var setup = Store.LightweightSession(tenant))
        {
            setup.Store(new EligibleParty(partyId, true, DateTimeOffset.UtcNow));
            setup.Store(new AvailableProduct { Id = productId, Versions = [new AvailableProductVersion(1, terms)] });
            var allocator = await setup.Events.FetchForWriting<AccountReferenceSequence>(AccountReferenceAllocator.StreamId, Cancellation);
            allocator.AppendOne(new AccountReferenceSequenceAdvanced(AccountReferenceAllocator.Maximum));
            var state = await setup.LoadAsync<AccountReferenceAllocatorState>(AccountReferenceAllocator.DocumentId, Cancellation);
            state ??= new AccountReferenceAllocatorState();
            state.LastIssued = AccountReferenceAllocator.Maximum;
            setup.Store(state);
            await setup.SaveChangesAsync(Cancellation);
        }
        using var before = Store.QuerySession(tenant);
        var accountsBefore = await before.Events.QueryAllRawEvents().CountAsync(Cancellation);
        var reservationsBefore = await before.Query<AccountReferenceReservation>().CountAsync(Cancellation);
        var response = await PostOpenAsync(token, $"exhausted-{Guid.NewGuid():N}",
            new OpenTenantAccountRequest(10m, "CAD", partyId.ToString("D"), productId, 1, SyntheticTestData.BusinessDate), tenant);
        Assert.Equal(409, response.Context.Response.StatusCode);
        Assert.Contains("9,999", await response.ReadAsTextAsync(), StringComparison.Ordinal);
        using var after = Store.QuerySession(tenant);
        Assert.Equal(accountsBefore, await after.Events.QueryAllRawEvents().CountAsync(Cancellation));
        Assert.Equal(reservationsBefore, await after.Query<AccountReferenceReservation>().CountAsync(Cancellation));
    }

    [Fact]
    public async Task DirectoryIsReadableOnCommitAndMetadataIsLocalPendingOrderedAndIdempotent()
    {
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync(Tenant, "teller");
        var owner = Guid.Parse(accounts.OwnerPartyIds[Tenant]);
        var productId = Guid.NewGuid();
        const int productVersion = 1;
        var accountId = Guid.NewGuid();
        await SeedAccountAsync(accountId, owner, null,
            DateTimeOffset.UtcNow, productId, productVersion, assignReference: true);

        var pending = await ReadPartyAccountsAsync(Tenant, owner, token);
        var row = Assert.Single(pending.Items.Where(x => x.AccountId == accountId));
        Assert.Equal("Pending", row.Product.LabelStatus);
        Assert.Equal("Assigned", row.ReferenceStatus);
        Assert.Matches("^••[0-9]{4}$", row.AccountReference!);
        Assert.Equal("transactional", pending.Freshness.Kind);

        await HandleMetadataAsync(Metadata(productId, productVersion, 2, "Everyday Checking", "Checking", "EVERYDAY-CHK"));
        await HandleMetadataAsync(Metadata(productId, productVersion, 1, "Old Label", "Savings", "OLD-CODE"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => HandleMetadataAsync(
            Metadata(productId, productVersion, 2, "Conflicting Label", "Checking", "EVERYDAY-CHK")));
        var publishedBeforeAccount = Guid.NewGuid();
        await HandleMetadataAsync(Metadata(publishedBeforeAccount, 1, 1, "Before Account", "Savings", "BEFORE-ACCT"));
        var accountAfterMetadata = Guid.NewGuid();
        await SeedAccountAsync(accountAfterMetadata, owner, null, DateTimeOffset.UtcNow, publishedBeforeAccount, 1,
            assignReference: true);

        var page = await ReadPartyAccountsAsync(Tenant, owner, token);
        var available = Assert.Single(page.Items.Where(x => x.AccountId == accountId));
        Assert.Equal("Everyday Checking", available.Product.Name);
        Assert.Equal("Checking", available.Product.ProductType);
        Assert.Equal("EVERYDAY-CHK", available.Product.FriendlyCode);
        Assert.Equal(2, available.Product.MetadataRevision);
        var earlyLabel = Assert.Single(page.Items.Where(x => x.AccountId == accountAfterMetadata));
        Assert.Equal("Before Account", earlyLabel.Product.Name);

        var incomplete = Guid.NewGuid();
        await SeedAccountAsync(incomplete, null, null, DateTimeOffset.UtcNow);
        var afterIncomplete = await ReadPartyAccountsAsync(Tenant, owner, token);
        Assert.DoesNotContain(afterIncomplete.Items, x => x.AccountId == incomplete);
        foreach (var tenant in new[] { "demobank", "harborcu" })
        {
            var noAccounts = await ReadPartyAccountsAsync(tenant, Guid.NewGuid(), await identity.TokenAsync(tenant, "teller"));
            Assert.Empty(noAccounts.Items);
            Assert.Equal(0, noAccounts.TotalItems);
        }

        using var verify = Store.QuerySession(Tenant);
        var events = await verify.Events.FetchStreamAsync(accountId, token: Cancellation);
        Assert.Equal(2, events.Count);
        Assert.Single(events.Select(x => x.Data).OfType<AccountOpened>());
        Assert.Single(events.Select(x => x.Data).OfType<AccountDisplayReferenceAssigned>());
        var account = await verify.Events.AggregateStreamAsync<DepositAccount>(accountId, token: Cancellation);
        Assert.Equal(10m, account!.CurrentBalance);
    }

    [Fact]
    public void ReferenceCeilingFailsClearlyBeforeIssuingAnotherValue()
    {
        Assert.Null(AccountReferenceAllocator.NextReference(AccountReferenceAllocator.Maximum));
        Assert.Equal("9999", AccountReferenceAllocator.NextReference(AccountReferenceAllocator.Maximum - 1));
        Assert.Contains("9,999", new AccountReferenceExhaustedException().Message, StringComparison.Ordinal);
    }

    private async Task SeedLegacyAccountAsync(Guid accountId, Guid partyId, string currency, AccountProductTerms terms,
        DateTimeOffset openedAt, params object[] additionalEvents)
    {
        using var session = Store.LightweightSession(Tenant);
        var events = new object[additionalEvents.Length + 1];
        events[0] = new AccountOpened(10m, currency, openedAt, partyId.ToString("D"), terms, SyntheticTestData.BusinessDate);
        Array.Copy(additionalEvents, 0, events, 1, additionalEvents.Length);
        session.Events.StartStream<DepositAccount>(accountId, events);
        await session.SaveChangesAsync(Cancellation);
    }

    private sealed class SimultaneousSaveListener : Marten.DocumentSessionListenerBase
    {
        private readonly TaskCompletionSource _bothReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _observed;
        public int InitializationsObserved => Volatile.Read(ref _observed);

        public override async Task BeforeSaveChangesAsync(IDocumentSession session, CancellationToken token)
        {
            var observed = Interlocked.Increment(ref _observed);
            if (observed <= 2)
            {
                if (observed == 2) _bothReady.TrySetResult();
                await _bothReady.Task.WaitAsync(token);
            }
        }
    }

    private sealed class ConcurrentBackfillChange(IDocumentStore store, Guid triggerAccountId, Guid changedAccountId)
        : Marten.DocumentSessionListenerBase
    {
        private int _fired;
        public bool Fired => Volatile.Read(ref _fired) != 0;

        public override async Task BeforeSaveChangesAsync(IDocumentSession session, CancellationToken token)
        {
            if (Fired || !session.PendingChanges.Streams().Any(stream => stream.Id == triggerAccountId) ||
                Interlocked.CompareExchange(ref _fired, 1, 0) != 0) return;

            using var concurrent = store.LightweightSession(Tenant);
            var stream = await concurrent.Events.FetchForWriting<DepositAccount>(changedAccountId, token);
            stream.AppendOne(new AccountClosed("concurrent-backfill-close", "synthetic", SyntheticTestData.BusinessDate,
                SyntheticTestData.EventTime.AddDays(1)));
            await concurrent.SaveChangesAsync(token);
        }
    }

    private async Task SeedAccountAsync(Guid accountId, Guid? partyId, string? reference, DateTimeOffset openedAt,
        Guid? productId = null, int? productVersion = null, bool assignReference = false)
    {
        var tenant = Tenant;
        using var session = Store.LightweightSession(tenant);
        var terms = productId is null || productVersion is null ? null : new AccountProductTerms(productId.Value,
            productVersion.Value, SyntheticTestData.BusinessDate, "USD", 0.02m, [], "Actual365", "ToEven");
        if (reference is null && assignReference)
            (reference, _) = await AccountReferenceAllocator.AllocateAsync(session, accountId, Cancellation);
        object[] events = reference is null
            ? [new AccountOpened(10m, "USD", openedAt, partyId?.ToString("D"), terms, SyntheticTestData.BusinessDate)]
            : [new AccountOpened(10m, "USD", openedAt, partyId?.ToString("D"), terms, SyntheticTestData.BusinessDate),
                new AccountDisplayReferenceAssigned(reference)];
        session.Events.StartStream<DepositAccount>(accountId, events);
        await session.SaveChangesAsync(Cancellation);
    }

    private async Task<int> CurrentHighWaterAsync(string tenant)
    {
        using var session = Store.QuerySession(tenant);
        var state = await session.LoadAsync<AccountReferenceAllocatorState>(AccountReferenceAllocator.DocumentId, Cancellation);
        var sequence = await session.Events.AggregateStreamAsync<AccountReferenceSequence>(AccountReferenceAllocator.StreamId, token: Cancellation);
        var reservations = await session.Query<AccountReferenceReservation>().ToListAsync(Cancellation);
        var assigned = reservations.Select(x => AccountReferenceAllocator.Parse(x.Id)).DefaultIfEmpty(0).Max();
        return Math.Max(Math.Max(state?.LastIssued ?? 0, sequence?.LastIssued ?? 0), assigned);
    }

    private async Task<string?> ReferenceAsync(Guid accountId)
    {
        using var session = Store.QuerySession(Tenant);
        var aggregate = await session.Events.AggregateStreamAsync<DepositAccount>(accountId, token: Cancellation);
        return aggregate?.AccountReference;
    }

    private async Task<Dictionary<Guid, int>> EventCountsAsync(params Guid[] ids)
    {
        using var session = Store.QuerySession(Tenant);
        var result = new Dictionary<Guid, int>();
        foreach (var id in ids) result.Add(id, (await session.Events.FetchStreamAsync(id, token: Cancellation)).Count);
        return result;
    }

    private async Task<IScenarioResult> PostOpenAsync(string token, string key, OpenTenantAccountRequest request,
        string? tenantId = null) =>
        await accounts.Host.Scenario(scenario =>
        {
            scenario.Post.Json(request).ToUrl($"/api/tenants/{tenantId ?? Tenant}/accounts");
            scenario.WithRequestHeader("Authorization", $"Bearer {token}");
            scenario.WithRequestHeader("Idempotency-Key", key);
            scenario.IgnoreStatusCode();
        });

    private async Task<AccountDirectoryPage<AccountDirectoryItem>> ReadPartyAccountsAsync(string tenant,
        Guid partyId, string token)
    {
        var result = await accounts.Host.Scenario(scenario =>
        {
            scenario.Get.Url($"/api/tenants/{tenant}/parties/{partyId:D}/accounts?page=1&pageSize=100");
            scenario.WithRequestHeader("Authorization", $"Bearer {token}");
            scenario.IgnoreStatusCode();
        });
        Assert.True(result.Context.Response.StatusCode == 200,
            $"Accounts-by-Party returned HTTP {result.Context.Response.StatusCode} for {tenant}: {await result.ReadAsTextAsync()}");
        return (await result.ReadAsJsonAsync<AccountDirectoryPage<AccountDirectoryItem>>())!;
    }

    private async Task HandleMetadataAsync(ProductDisplayMetadataPublishedV1 message)
    {
        var envelope = new Envelope(message)
        {
            TenantId = Tenant,
            UserName = "synthetic-products-operator",
            Source = "CoreBanking.Products.Service"
        };
        envelope.Headers["tenant_id"] = Tenant;
        envelope.Headers["issuer"] = SyntheticTestData.DemoIssuer;
        envelope.Headers["actor"] = envelope.UserName;
        envelope.Headers["actor_id"] = "synthetic-subject";
        envelope.Headers["actor_kind"] = "human";
        envelope.Headers["authenticated_service_id"] = "products-service";
        envelope.Headers["publisher"] = envelope.Source;
        envelope.Headers["source_event_id"] = $"{message.ProductId:D}/{message.ProductVersion}";
        using var session = Store.LightweightSession(Tenant);
        await ProductDisplayMetadataHandler.Handle(message, envelope, session,
            accounts.Host.Services.GetRequiredService<BankTenantRegistry>(), Cancellation);
        await session.SaveChangesAsync(Cancellation);
    }

    private static ProductDisplayMetadataPublishedV1 Metadata(Guid productId, int version, int revision,
        string name, string productType, string code) => new(Tenant, Guid.NewGuid(), productId, version,
        name, productType, code, revision);
}
