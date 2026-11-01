using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Marten;
using Wolverine;

namespace CoreBanking.Accounts.Api.Features;

internal enum AccountLifecycleOperation
{
    Freeze,
    Unfreeze,
    MarkDormant,
    Reactivate,
    Close
}

internal enum AccountLifecycleFailure
{
    None,
    AccountNotFound,
    InvalidIdempotencyKey,
    IdempotencyConflict,
    InvalidTransition,
    NonzeroBalance,
    ActiveHolds
}

internal sealed record AccountLifecycleIdempotencyRecord(string Id, string RequestDigest);

internal sealed record AccountLifecycleCommandOutcome(
    AccountLifecycleFailure Failure,
    bool Duplicate = false);

internal static class AccountLifecycleCommand
{
    public static async Task<AccountLifecycleCommandOutcome> Execute(
        Guid accountId,
        AccountLifecycleOperation operation,
        string reasonCode,
        DateOnly businessDate,
        HttpContext http,
        IDocumentSession session,
        IMessageContext messages,
        CancellationToken cancellationToken)
    {
        var idempotencyKeys = http.Request.Headers["Idempotency-Key"];
        if (idempotencyKeys.Count != 1 || !ValidKey(idempotencyKeys[0]))
            return Failed(AccountLifecycleFailure.InvalidIdempotencyKey);
        var operationKey = idempotencyKeys[0]!;
        var tenantId = messages.TenantId;
        if (string.IsNullOrWhiteSpace(tenantId) || session.TenantId != tenantId)
            throw new InvalidOperationException("The account lifecycle tenant context is missing or inconsistent.");

        var idempotencyId = Digest(string.Concat(tenantId, "\n", operation, "\n", operationKey));
        var requestDigest = Digest(string.Join('\n',
            accountId.ToString("D"),
            reasonCode,
            businessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        var prior = await session.LoadAsync<AccountLifecycleIdempotencyRecord>(idempotencyId, cancellationToken);
        if (prior is not null)
            return prior.RequestDigest == requestDigest
                ? new AccountLifecycleCommandOutcome(AccountLifecycleFailure.None, true)
                : Failed(AccountLifecycleFailure.IdempotencyConflict);

        var eventStream = await session.Events.FetchForWriting<DepositAccount>(accountId, cancellationToken);
        var account = eventStream.Aggregate;
        var preconditionFailure = EvaluatePreconditions(operation, account);
        if (preconditionFailure != AccountLifecycleFailure.None)
            return Failed(preconditionFailure);

        var actor = http.User.Identity?.Name;
        var subject = http.User.FindFirst("sub")?.Value;
        var issuer = http.User.FindFirst("iss")?.Value;
        if (string.IsNullOrWhiteSpace(actor) || string.IsNullOrWhiteSpace(subject) ||
            string.IsNullOrWhiteSpace(issuer))
            throw new InvalidOperationException("Authenticated account lifecycle audit context is incomplete.");

        session.LastModifiedBy = actor;
        var correlationId = Guid.TryParse(messages.CorrelationId, out var parsedCorrelation)
            ? parsedCorrelation
            : Guid.NewGuid();
        session.CorrelationId = correlationId.ToString("D");
        session.CausationId = operationKey;
        session.SetHeader("actor_kind", "human");
        session.SetHeader("actor", actor);
        session.SetHeader("actor_id", subject);
        session.SetHeader("issuer", issuer);
        session.SetHeader("tenant_id", tenantId);
        session.SetHeader("publisher", "CoreBanking.Accounts.Api");
        session.Insert(new AccountLifecycleIdempotencyRecord(idempotencyId, requestDigest));

        var occurredAt = DateTimeOffset.UtcNow;
        switch (operation)
        {
            case AccountLifecycleOperation.Freeze:
                eventStream.AppendOne(new AccountFrozen(operationKey, reasonCode, businessDate, occurredAt));
                break;
            case AccountLifecycleOperation.Unfreeze:
                eventStream.AppendOne(new AccountUnfrozen(operationKey, reasonCode, businessDate, occurredAt));
                break;
            case AccountLifecycleOperation.MarkDormant:
                eventStream.AppendOne(new AccountMarkedDormant(operationKey, reasonCode, businessDate, occurredAt));
                break;
            case AccountLifecycleOperation.Reactivate:
                eventStream.AppendOne(new AccountReactivated(operationKey, reasonCode, businessDate, occurredAt));
                break;
            case AccountLifecycleOperation.Close:
                eventStream.AppendOne(new AccountClosed(operationKey, reasonCode, businessDate, occurredAt));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(operation), operation, "Unsupported account lifecycle operation.");
        }

        var nextState = operation switch
        {
            AccountLifecycleOperation.Freeze => "Frozen",
            AccountLifecycleOperation.Unfreeze or AccountLifecycleOperation.Reactivate => "Open",
            AccountLifecycleOperation.MarkDormant => "Dormant",
            AccountLifecycleOperation.Close => "Closed",
            _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "Unsupported account lifecycle operation.")
        };
        var sourceEventId = StableGuid(string.Concat(tenantId, "\n", operationKey));
        await messages.PublishAsync(new AccountLifecycleChangedV1(
            tenantId, correlationId, accountId, sourceEventId, nextState, businessDate,
            occurredAt, eventStream.CurrentVersion + 1), new DeliveryOptions
        {
            TenantId = tenantId,
            Headers =
            {
                ["actor_kind"] = "human",
                ["actor"] = actor!,
                ["actor_id"] = subject!,
                ["issuer"] = issuer!,
                ["tenant_id"] = tenantId,
                ["publisher"] = "CoreBanking.Accounts.Api",
                ["source_event_id"] = sourceEventId.ToString("D")
            }
        });

        return new AccountLifecycleCommandOutcome(AccountLifecycleFailure.None);
    }

    public static IResult FailureResult(AccountLifecycleCommandOutcome outcome) => outcome.Failure switch
    {
        AccountLifecycleFailure.AccountNotFound => Results.NotFound(new { error = "Account was not found." }),
        AccountLifecycleFailure.InvalidIdempotencyKey => Results.BadRequest(new { error = "Exactly one Idempotency-Key containing 1–128 printable ASCII characters is required." }),
        AccountLifecycleFailure.IdempotencyConflict => Results.Conflict(new { error = "Idempotency-Key was already used for a different lifecycle request." }),
        AccountLifecycleFailure.InvalidTransition => Results.Conflict(new { error = "The requested lifecycle transition is not permitted from the current account state." }),
        AccountLifecycleFailure.ActiveHolds => Results.Conflict(new { error = "An account with active holds cannot be closed." }),
        AccountLifecycleFailure.NonzeroBalance => Results.Conflict(new { error = "An account must have a zero balance before it can be closed." }),
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome.Failure, "Unsupported account lifecycle failure.")
    };

    internal static AccountLifecycleFailure EvaluatePreconditions(
        AccountLifecycleOperation operation,
        DepositAccount? account)
    {
        if (account is null)
            return AccountLifecycleFailure.AccountNotFound;
        if (!AllowedTransition(operation, account.Status))
            return AccountLifecycleFailure.InvalidTransition;
        if (operation == AccountLifecycleOperation.Close && account.HeldAmount != 0)
            return AccountLifecycleFailure.ActiveHolds;
        if (operation == AccountLifecycleOperation.Close && account.CurrentBalance != 0)
            return AccountLifecycleFailure.NonzeroBalance;
        return AccountLifecycleFailure.None;
    }

    private static bool AllowedTransition(AccountLifecycleOperation operation, string status) => operation switch
    {
        AccountLifecycleOperation.Freeze => status is "Open" or "Dormant",
        AccountLifecycleOperation.Unfreeze => status == "Frozen",
        AccountLifecycleOperation.MarkDormant => status == "Open",
        AccountLifecycleOperation.Reactivate => status == "Dormant",
        AccountLifecycleOperation.Close => status is "Open" or "Frozen" or "Dormant",
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "Unsupported account lifecycle operation.")
    };

    private static bool ValidKey(string? key) =>
        key is { Length: >= 1 and <= 128 } &&
        key.All(character => character is >= '!' and <= '~');

    private static string Digest(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static Guid StableGuid(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value))[..16];
        bytes[7] = (byte)((bytes[7] & 0x0f) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);
        return new Guid(bytes);
    }

    private static AccountLifecycleCommandOutcome Failed(AccountLifecycleFailure failure) => new(failure);
}

internal static class AccountLifecycleValidation
{
    public static IResult? Validate(Guid accountId, string? reasonCode, DateOnly businessDate)
    {
        var errors = new Dictionary<string, string[]>();
        if (accountId == Guid.Empty)
            errors["accountId"] = ["AccountId must be a non-empty GUID."];
        if (reasonCode is not { Length: >= 1 and <= 64 } ||
            reasonCode.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-')))
            errors[nameof(reasonCode)] = ["ReasonCode must contain 1–64 ASCII letters, digits, periods, underscores, or hyphens."];
        if (businessDate == default)
            errors[nameof(businessDate)] = ["A non-default business date is required."];
        return errors.Count == 0 ? null : Results.ValidationProblem(errors);
    }
}
