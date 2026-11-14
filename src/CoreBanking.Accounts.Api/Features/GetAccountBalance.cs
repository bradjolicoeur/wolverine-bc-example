using System.Globalization;
using System.Security.Claims;
using CoreBanking.Accounts.Api.Persistence;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine.Http;

namespace CoreBanking.Accounts.Api.Features;

public sealed record GetAccountBalanceResponse(
    Guid AccountId,
    string Currency,
    string Status,
    decimal CurrentBalance,
    decimal HeldAmount,
    decimal AvailableBalance,
    long StreamVersion,
    long ProjectionPosition,
    IReadOnlyList<AccountLifecycleReadModelEvent> LifecycleEvents);

public sealed record GetAccountBalanceAtRecordedTimeResponse(
    Guid AccountId,
    string Currency,
    string Status,
    decimal CurrentBalance,
    decimal HeldAmount,
    decimal AvailableBalance,
    DateTimeOffset AsOfEventTimestamp,
    DateTimeOffset? LastIncludedEventTimestamp,
    long EventWatermark,
    DateTimeOffset? LastIncludedOccurredAt,
    DateOnly? LastIncludedBusinessDate,
    IReadOnlyList<AccountLifecycleReadModelEvent> LifecycleEvents);

public static class GetAccountBalanceEndpoint
{
    [WolverineGet("/api/accounts/{accountId}/balance")]
    [Authorize(Policy = BankAuthentication.Policies.AccountRead)]
    public static async Task<IResult> Get(
        Guid accountId,
        IQuerySession session,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        if (http.Request.Query.TryGetValue("asOfTimestamp", out var rawTimestamp))
            return await GetRecordedBalance(
                accountId, rawTimestamp.ToString(), session, http.User, cancellationToken);

        var balance = await session.LoadAsync<AccountBalanceReadModel>(accountId, cancellationToken);
        if (balance is null || !AccountReadAccess.OwnedWhenCustomer(http.User, balance.PartyId))
            return Results.NotFound();
        return Results.Ok(new GetAccountBalanceResponse(
            balance.Id,
            balance.Currency,
            balance.Status,
            balance.CurrentBalance,
            balance.HeldAmount,
            balance.AvailableBalance,
            balance.StreamVersion,
            balance.ProjectionPosition,
            balance.LifecycleEvents));
    }

    private static async Task<IResult> GetRecordedBalance(
        Guid accountId,
        string? asOfTimestamp,
        IQuerySession session,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        if (!TryParseTimestamp(asOfTimestamp, out var boundary))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["asOfTimestamp"] = ["A valid ISO-8601 timestamp with an explicit UTC offset is required."]
            });

        var events = await session.Events.FetchStreamAsync(accountId, token: cancellationToken);
        var account = new DepositAccount { Id = accountId };
        long watermark = 0;
        DateTimeOffset? lastIncludedTimestamp = null;
        DateTimeOffset? lastIncludedOccurredAt = null;
        DateOnly? lastIncludedBusinessDate = null;
        var lifecycleEvents = new List<AccountLifecycleReadModelEvent>();

        foreach (var @event in events.Where(item => item.Timestamp <= boundary).OrderBy(item => item.Version))
        {
            ApplyEvent(account, @event.Data);
            watermark = @event.Sequence;
            lastIncludedTimestamp = @event.Timestamp;
            (lastIncludedOccurredAt, lastIncludedBusinessDate) = EventBusinessTime(@event.Data);
            if (CreateLifecycleReadModelEvent(@event) is { } lifecycleEvent)
                lifecycleEvents.Add(lifecycleEvent);
        }

        if (watermark == 0 || account.PartyId is null ||
            !AccountReadAccess.OwnedWhenCustomer(user, account.PartyId))
            return Results.NotFound();

        return Results.Ok(new GetAccountBalanceAtRecordedTimeResponse(
            accountId,
            account.Currency,
            account.Status,
            account.CurrentBalance,
            account.HeldAmount,
            account.AvailableBalance,
            boundary,
            lastIncludedTimestamp,
            watermark,
            lastIncludedOccurredAt,
            lastIncludedBusinessDate,
            lifecycleEvents));
    }

    private static bool TryParseTimestamp(string? value, out DateTimeOffset timestamp)
    {
        timestamp = default;
        return !string.IsNullOrWhiteSpace(value) && DateTimeOffset.TryParseExact(
            value,
            [
                "yyyy-MM-dd'T'HH:mm:sszzz",
                "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz",
                "yyyy-MM-dd'T'HH:mm:ss'Z'",
                "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"
            ],
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,
            out timestamp);
    }

    private static void ApplyEvent(DepositAccount account, object? data)
    {
        switch (data)
        {
            case AccountOpened opened:
                account.Apply(opened);
                break;
            case AccountDisplayReferenceAssigned assigned:
                account.Apply(assigned);
                break;
            case AccountDepositPosted deposit:
                account.Apply(deposit);
                break;
            case AccountWithdrawalPosted withdrawal:
                account.Apply(withdrawal);
                break;
            case AccountFundsHoldPlaced hold:
                account.Apply(hold);
                break;
            case AccountFundsHoldReleased release:
                account.Apply(release);
                break;
            case AccountAccrualPosted accrual:
                account.Apply(accrual);
                break;
            case AccountFrozen frozen:
                account.Apply(frozen);
                break;
            case AccountUnfrozen unfrozen:
                account.Apply(unfrozen);
                break;
            case AccountMarkedDormant dormant:
                account.Apply(dormant);
                break;
            case AccountReactivated reactivated:
                account.Apply(reactivated);
                break;
            case AccountClosed closed:
                account.Apply(closed);
                break;
            default:
                throw new InvalidOperationException(
                    $"Account stream contains an unsupported event type: {data?.GetType().FullName ?? "<null>"}.");
        }
    }

    private static (DateTimeOffset? OccurredAt, DateOnly? BusinessDate) EventBusinessTime(object? data) => data switch
    {
        AccountOpened opened => (opened.OpenedAt, opened.BusinessDate),
        AccountDepositPosted posted => (posted.PostedAt, posted.BusinessDate),
        AccountWithdrawalPosted posted => (posted.PostedAt, posted.BusinessDate),
        AccountFundsHoldPlaced placed => (placed.PlacedAt, placed.BusinessDate),
        AccountFundsHoldReleased released => (released.ReleasedAt, released.BusinessDate),
        AccountFrozen frozen => (frozen.OccurredAt, frozen.BusinessDate),
        AccountUnfrozen unfrozen => (unfrozen.OccurredAt, unfrozen.BusinessDate),
        AccountMarkedDormant dormant => (dormant.OccurredAt, dormant.BusinessDate),
        AccountReactivated reactivated => (reactivated.OccurredAt, reactivated.BusinessDate),
        AccountClosed closed => (closed.OccurredAt, closed.BusinessDate),
        _ => (null, null)
    };

    private static AccountLifecycleReadModelEvent? CreateLifecycleReadModelEvent(JasperFx.Events.IEvent @event)
    {
        (string State, string ReasonCode, DateOnly BusinessDate, DateTimeOffset OccurredAt)? lifecycle = @event.Data switch
        {
            AccountFrozen frozen => ("Frozen", frozen.ReasonCode, frozen.BusinessDate, frozen.OccurredAt),
            AccountUnfrozen unfrozen => ("Open", unfrozen.ReasonCode, unfrozen.BusinessDate, unfrozen.OccurredAt),
            AccountMarkedDormant dormant => ("Dormant", dormant.ReasonCode, dormant.BusinessDate, dormant.OccurredAt),
            AccountReactivated reactivated => ("Open", reactivated.ReasonCode, reactivated.BusinessDate, reactivated.OccurredAt),
            AccountClosed closed => ("Closed", closed.ReasonCode, closed.BusinessDate, closed.OccurredAt),
            _ => null
        };
        return lifecycle is null
            ? null
            : new AccountLifecycleReadModelEvent(
                lifecycle.Value.State, lifecycle.Value.ReasonCode, lifecycle.Value.BusinessDate,
                lifecycle.Value.OccurredAt, @event.Timestamp, @event.Version, @event.Sequence);
    }
}
