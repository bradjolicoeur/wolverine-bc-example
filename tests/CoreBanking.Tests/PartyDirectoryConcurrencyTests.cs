using System.Reflection;
using System.Runtime.ExceptionServices;
using CoreBanking.Party.Api.Domain;
using CoreBanking.Party.Api.Features;
using CoreBanking.Party.Api.Persistence;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wolverine;
using Xunit;
using PartyAggregate = CoreBanking.Party.Api.Domain.Party;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class PartyDirectoryConcurrencyTests(PartyProductProductionHttpFixture contexts)
    : IClassFixture<PartyProductProductionHttpFixture>
{
    private const string Tenant = "demobank";
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;
    private IDocumentStore Store => contexts.Party.DocumentStore();
    private static PartyProfileData InitialProfile => new("person", "SYNTHETIC Initial Legal Name",
        "Initial Directory Name", Addresses: [new("residential", "private street", "Portland", "US")]);
    private static PartyProfileData ReplacementProfile => new("person", "SYNTHETIC Replacement Legal Name",
        "Replacement Directory Name", Addresses: [new("residential", "private street", "Vancouver", "CA")]);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProfileRetriesWhenKycCommitsAfterItsPartyRead(bool missingDirectory)
    {
        var (partyId, caseId) = await SeedAsync(missingDirectory);
        var race = new ReadRace(typeof(PartyAggregate), partyId, () => CompleteKycAsync(caseId));
        var result = await ReplaceProfileAsync(ReadRaceProxy.Wrap(Store, race), partyId);

        Assert.Equal(200, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.True(race.Fired);
        Assert.Equal(1, race.Conflicts);
        await AssertDirectoryAsync(partyId, "Eligible", ReplacementProfile);
        using var verify = Store.QuerySession(Tenant);
        var party = await verify.Events.AggregateStreamAsync<PartyAggregate>(partyId, token: Cancellation);
        var onboarding = await verify.Events.AggregateStreamAsync<OnboardingCase>(caseId, token: Cancellation);
        Assert.Equal("Eligible", party!.State);
        Assert.True(onboarding!.Completed);
        await CompleteKycAsync(caseId);
        await AssertDirectoryAsync(partyId, "Eligible", ReplacementProfile);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KycRetriesWhenProfileCommitsAfterItsProfileRead(bool missingDirectory)
    {
        var (partyId, caseId) = await SeedAsync(missingDirectory);
        var race = new KycSaveRace(partyId, async () =>
        {
            var result = await ReplaceProfileAsync(Store, partyId);
            Assert.Equal(200, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
            await AssertDirectoryAsync(partyId, "Pending", ReplacementProfile);
            using var verify = Store.QuerySession(Tenant);
            Assert.False((await verify.Events.AggregateStreamAsync<OnboardingCase>(caseId, token: Cancellation))!.Completed);
            Assert.Single(await verify.Events.FetchStreamAsync(partyId, token: Cancellation));
            Assert.Single(await verify.Events.FetchStreamAsync(caseId, token: Cancellation));
        });
        ((StoreOptions)Store.Options).Listeners.Add(race);
        try
        {
            using var scope = contexts.Party.Services.CreateScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            await bus.InvokeAsync(new RunSyntheticKyc(caseId), new DeliveryOptions { TenantId = Tenant }, Cancellation);
            Assert.Equal(2, race.Sessions.Count);
            Assert.NotSame(race.Sessions[0], race.Sessions[1]);
            // A replay uses the same production handler and must not append another decision.
            await bus.InvokeAsync(new RunSyntheticKyc(caseId), new DeliveryOptions { TenantId = Tenant }, Cancellation);
        }
        finally
        {
            ((StoreOptions)Store.Options).Listeners.Remove(race);
        }
        await AssertDirectoryAsync(partyId, "Eligible", ReplacementProfile);
        using var final = Store.QuerySession(Tenant);
        var partyEvents = await final.Events.FetchStreamAsync(partyId, token: Cancellation);
        var caseEvents = await final.Events.FetchStreamAsync(caseId, token: Cancellation);
        Assert.Equal(2, partyEvents.Count);
        Assert.Single(partyEvents.Select(envelope => envelope.Data).OfType<PartyScreened>());
        Assert.Equal(2, caseEvents.Count);
        Assert.Single(caseEvents.Select(envelope => envelope.Data).OfType<SyntheticKycCompleted>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BackfillRetriesWhenLiveProfileCommitsAfterItsProfileRead(bool missingDirectory)
    {
        var (partyId, _) = await SeedAsync(missingDirectory, staleDirectory: true);
        var race = new ReadRace(typeof(PartyProfile), partyId, async () =>
        {
            var result = await ReplaceProfileAsync(Store, partyId);
            Assert.Equal(200, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        });
        var backfill = new PartyDirectoryBackfillService(ReadRaceProxy.Wrap(Store, race),
            contexts.Party.Services.GetRequiredService<BankTenantRegistry>(),
            NullLogger<PartyDirectoryBackfillService>.Instance);

        await backfill.StartAsync(Cancellation);

        Assert.True(race.Fired);
        Assert.Equal(1, race.Conflicts);
        await AssertDirectoryAsync(partyId, "Pending", ReplacementProfile);
        await backfill.StartAsync(Cancellation);
        await AssertDirectoryAsync(partyId, "Pending", ReplacementProfile);
    }

    private async Task<(Guid PartyId, Guid CaseId)> SeedAsync(bool missingDirectory, bool staleDirectory = false)
    {
        var partyId = Guid.NewGuid();
        var caseId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var name = $"SYNTHETIC APPROVE directory race {partyId:N}";
        var document = $"DEMO-APPROVE-{partyId:N}";
        using var session = Store.LightweightSession(Tenant);
        session.Events.StartStream<PartyAggregate>(partyId, new PartyRegistered(caseId, now));
        session.Events.StartStream<OnboardingCase>(caseId, new OnboardingStarted(partyId, name, document, now));
        session.Store(new PartyProfile { Id = partyId, Profile = InitialProfile });
        if (!missingDirectory)
            session.Store(PartyDirectoryMaterializer.Create(partyId, staleDirectory ? null : InitialProfile, name, document, "Pending", null));
        await session.SaveChangesAsync(Cancellation);
        return (partyId, caseId);
    }

    private static Task<IResult> ReplaceProfileAsync(IDocumentStore store, Guid partyId) =>
        UpdatePartyProfileEndpoint.Put(partyId, new UpdatePartyProfileRequest(ReplacementProfile),
            store, DirectoryMessageContext.Create(), new DefaultHttpContext(), Cancellation);

    private async Task CompleteKycAsync(Guid caseId, IDocumentStore? store = null)
    {
        using var session = (store ?? Store).LightweightSession(Tenant);
        var stream = await session.Events.FetchForWriting<OnboardingCase>(caseId, Cancellation);
        var messages = DirectoryMessageContext.Create();
        var events = await RunSyntheticKycHandler.Handle(new RunSyntheticKyc(caseId), stream.Aggregate!, session, messages);
        if (stream.Aggregate!.Completed)
        {
            Assert.Empty(events);
            Assert.Empty(((DirectoryMessageContext)(object)messages).Published);
        }
        stream.AppendMany(events);
        await session.SaveChangesAsync(Cancellation);
    }

    private async Task AssertDirectoryAsync(Guid partyId, string eligibility, PartyProfileData profile)
    {
        using var verify = Store.QuerySession(Tenant);
        var entry = await verify.LoadAsync<PartyDirectoryEntry>(partyId, Cancellation);
        Assert.NotNull(entry);
        Assert.Equal(eligibility, entry.Eligibility);
        Assert.Equal(profile.PreferredName, entry.DisplayName);
        Assert.Equal(PartyDirectoryMaterializer.NormalizeName(profile.LegalName), entry.LegalNameNormalized);
        Assert.Equal(new PartyDirectoryLocality(profile.Addresses![0].City, profile.Addresses[0].Country), entry.Locality);
        Assert.NotNull(entry.SyntheticDocumentReference);
        Assert.Equal(eligibility == "Eligible", entry.EligibilityDecisionAt is not null);
        var stored = await verify.LoadAsync<PartyProfile>(partyId, Cancellation);
        Assert.Equal(profile.LegalName, stored!.Profile.LegalName);
        Assert.Equal(profile.PreferredName, stored.Profile.PreferredName);
        Assert.Equal(profile.Addresses[0], Assert.Single(stored.Profile.Addresses!));
    }

    // The competing profile transaction commits after all KYC reads, but before its save.
    // InvokeAsync must recover through the production policy, not a test-side retry loop.
    private sealed class KycSaveRace(Guid partyId, Func<Task> commit) : DocumentSessionListenerBase
    {
        public List<IDocumentSession> Sessions { get; } = [];

        public override async Task BeforeSaveChangesAsync(IDocumentSession session, CancellationToken token)
        {
            if (!session.PendingChanges.Streams().Any(stream => stream.Id == partyId)) return;
            Sessions.Add(session);
            if (Sessions.Count == 1) await commit();
        }
    }

    public sealed class ReadRace(Type sourceType, Guid partyId, Func<Task> commit)
    {
        public bool Fired { get; private set; }
        public int Conflicts { get; private set; }

        public bool IsSourceRead(MethodInfo method, object?[]? args) =>
            !Fired && method.IsGenericMethod && method.GetGenericArguments()[0] == sourceType &&
            method.Name is "LoadAsync" or "AggregateStreamAsync" && args is { Length: > 0 } &&
            args[0] is Guid id && id == partyId;

        public async Task<T> AfterSourceReadAsync<T>(Task<T> read)
        {
            var value = await read;
            Fired = true;
            await commit();
            return value;
        }

        public async Task ObserveSaveAsync(Task save)
        {
            try { await save; }
            catch (Exception exception) when (exception is JasperFx.ConcurrencyException or JasperFx.DocumentAlreadyExistsException)
            {
                Conflicts++;
                throw;
            }
        }
    }

    // Wrap real Marten sessions: the competing transaction commits after the source result has
    // been captured, before the caller resumes. No sleeps, production hooks, or mocked database.
    public class ReadRaceProxy : DispatchProxy
    {
        private object _target = null!;
        private ReadRace _race = null!;

        public static T Wrap<T>(T target, ReadRace race) where T : class => (T)Wrap(typeof(T), target, race);

        private static object Wrap(Type type, object target, ReadRace race)
        {
            var proxy = Create(type, typeof(ReadRaceProxy));
            var state = (ReadRaceProxy)proxy;
            state._target = target;
            state._race = race;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var method = targetMethod!;
            object? result;
            try { result = method.Invoke(_target, args); }
            catch (TargetInvocationException exception) when (exception.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
                throw;
            }
            if (method.Name is "LightweightSession" or "get_Events")
                return Wrap(method.ReturnType, result!, _race);
            if (_race.IsSourceRead(method, args))
                return typeof(ReadRace).GetMethod(nameof(ReadRace.AfterSourceReadAsync))!
                    .MakeGenericMethod(method.ReturnType.GetGenericArguments()[0]).Invoke(_race, [result]);
            if (method.Name == "SaveChangesAsync") return _race.ObserveSaveAsync((Task)result!);
            return result;
        }
    }

    public class DirectoryMessageContext : DispatchProxy
    {
        public List<object> Published { get; } = [];
        public static IMessageContext Create() => Create<IMessageContext, DirectoryMessageContext>();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            "get_TenantId" => Tenant,
            "get_CorrelationId" => null,
            "get_Envelope" => null,
            "PublishAsync" => Publish(args!),
            _ => throw new NotSupportedException($"Unexpected message-context call: {targetMethod?.Name}")
        };

        private ValueTask Publish(object?[] args)
        {
            Published.Add(args[0]!);
            return ValueTask.CompletedTask;
        }
    }
}
