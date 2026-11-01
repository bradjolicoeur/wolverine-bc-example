using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Marten;
using Wolverine;

namespace CoreBanking.Accounts.Api.Features;

internal enum AccountTransactionOperation
{
    Deposit,
    Withdrawal,
    PlaceHold,
    ReleaseHold
}

internal enum AccountTransactionFailure
{
    None,
    AccountNotFound,
    InvalidIdempotencyKey,
    IdempotencyConflict,
    AccountState,
    CurrencyMismatch,
    InsufficientFunds,
    HoldNotFound,
    HoldAlreadyExists,
    ProductTermsUnavailable
}

internal sealed record AccountTransactionIdempotencyRecord(
    string Id,
    string RequestDigest,
    Guid TransactionId,
    Guid? HoldId);

internal sealed record AccountTransactionCommandOutcome(
    Guid TransactionId,
    Guid? HoldId,
    bool Duplicate,
    AccountTransactionFailure Failure = AccountTransactionFailure.None);

internal static class AccountTransactionCommand
{
    public static async Task<AccountTransactionCommandOutcome> Execute(
        Guid accountId,
        AccountTransactionOperation operation,
        decimal? amount,
        string currency,
        DateOnly businessDate,
        Guid? holdId,
        HttpContext http,
        IDocumentSession session,
        IMessageContext messages,
        CancellationToken cancellationToken)
    {
        var keys = http.Request.Headers["Idempotency-Key"];
        if (keys.Count != 1 || !ValidKey(keys[0]))
            return Failed(AccountTransactionFailure.InvalidIdempotencyKey);

        var key = keys[0]!;
        var tenantId = messages.TenantId;
        if (string.IsNullOrWhiteSpace(tenantId) || session.TenantId != tenantId)
            throw new InvalidOperationException("The account transaction tenant context is missing or inconsistent.");

        var idempotencyId = Digest(string.Concat(tenantId, "\n", operation, "\n", key));
        var requestDigest = Digest(string.Join('\n',
            accountId.ToString("D"),
            amount?.ToString("G29", CultureInfo.InvariantCulture) ?? string.Empty,
            currency,
            businessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            holdId?.ToString("D") ?? string.Empty));
        var prior = await session.LoadAsync<AccountTransactionIdempotencyRecord>(idempotencyId, cancellationToken);
        if (prior is not null)
            return prior.RequestDigest == requestDigest
                ? new AccountTransactionCommandOutcome(prior.TransactionId, prior.HoldId, true)
                : Failed(AccountTransactionFailure.IdempotencyConflict);

        var eventStream = await session.Events.FetchForWriting<DepositAccount>(accountId, cancellationToken);
        var account = eventStream.Aggregate;
        var preconditionFailure = EvaluatePreconditions(operation, account, amount, currency, holdId);
        if (preconditionFailure != AccountTransactionFailure.None)
            return Failed(preconditionFailure);
        var terms = account!.Terms!;

        var audit = RequireAuditContext(http, messages, tenantId);
        var transactionId = Guid.NewGuid();
        var sourceEventId = transactionId;
        var postedAt = DateTimeOffset.UtcNow;
        var effectiveAmount = operation == AccountTransactionOperation.ReleaseHold
            ? account.Holds[holdId!.Value]
            : amount!.Value;
        ApplyAudit(session, audit, sourceEventId);
        session.Insert(new AccountTransactionIdempotencyRecord(
            idempotencyId, requestDigest, transactionId, operation == AccountTransactionOperation.PlaceHold ? holdId : null));
        switch (operation)
        {
            case AccountTransactionOperation.Deposit:
                eventStream.AppendOne(new AccountDepositPosted(
                    transactionId, sourceEventId, key, effectiveAmount, currency, businessDate, postedAt));
                break;
            case AccountTransactionOperation.Withdrawal:
                eventStream.AppendOne(new AccountWithdrawalPosted(
                    transactionId, sourceEventId, key, effectiveAmount, currency, businessDate, postedAt));
                break;
            case AccountTransactionOperation.PlaceHold:
                eventStream.AppendOne(new AccountFundsHoldPlaced(
                    transactionId, sourceEventId, key, holdId!.Value, effectiveAmount, currency, businessDate, postedAt));
                break;
            case AccountTransactionOperation.ReleaseHold:
                eventStream.AppendOne(new AccountFundsHoldReleased(
                    transactionId, sourceEventId, key, holdId!.Value, effectiveAmount, currency, businessDate, postedAt));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(operation), operation, "Unsupported account transaction operation.");
        }

        await messages.PublishAsync(new AccountTransactionPostedV1(
            tenantId,
            audit.CorrelationId,
            accountId,
            terms.ProductId,
            terms.ProductVersion,
            transactionId,
            sourceEventId,
            key,
            businessDate,
            effectiveAmount,
            currency,
            TransactionType(operation))
        {
            SourceEventTimestamp = postedAt,
            SourceStreamVersion = eventStream.CurrentVersion + 1
        },
            new DeliveryOptions
            {
                TenantId = tenantId,
                Headers =
                {
                    ["actor_kind"] = "human",
                    ["actor"] = audit.Actor,
                    ["actor_id"] = audit.Subject,
                    ["issuer"] = audit.Issuer,
                    ["tenant_id"] = tenantId,
                    ["publisher"] = "CoreBanking.Accounts.Api",
                    ["source_event_id"] = sourceEventId.ToString("D")
                }
            });

        return new AccountTransactionCommandOutcome(
            transactionId,
            operation == AccountTransactionOperation.PlaceHold ? holdId : null,
            false);
    }

    public static IResult FailureResult(AccountTransactionCommandOutcome outcome) => outcome.Failure switch
    {
        AccountTransactionFailure.AccountNotFound => Results.NotFound(new { error = "Account was not found." }),
        AccountTransactionFailure.InvalidIdempotencyKey => Results.BadRequest(new { error = "Exactly one Idempotency-Key containing 1–128 printable ASCII characters is required." }),
        AccountTransactionFailure.IdempotencyConflict => Results.Conflict(new { error = "Idempotency-Key was already used for a different request." }),
        AccountTransactionFailure.AccountState => Results.Conflict(new { error = "The account lifecycle state does not permit this transaction." }),
        AccountTransactionFailure.CurrencyMismatch => Results.BadRequest(new { error = "Transaction currency must match the account currency." }),
        AccountTransactionFailure.InsufficientFunds => Results.UnprocessableEntity(new { error = "The transaction exceeds available funds." }),
        AccountTransactionFailure.HoldNotFound => Results.NotFound(new { error = "The active funds hold was not found." }),
        AccountTransactionFailure.HoldAlreadyExists => Results.Conflict(new { error = "The hold identifier is invalid or already active." }),
        AccountTransactionFailure.ProductTermsUnavailable => Results.Conflict(new { error = "The account product terms required for transaction provenance are unavailable." }),
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome.Failure, "Unsupported account transaction failure.")
    };

    internal static AccountTransactionFailure EvaluatePreconditions(
        AccountTransactionOperation operation,
        DepositAccount? account,
        decimal? amount,
        string currency,
        Guid? holdId)
    {
        if (account is null)
            return AccountTransactionFailure.AccountNotFound;
        if (!string.Equals(account.Currency, currency, StringComparison.Ordinal))
            return AccountTransactionFailure.CurrencyMismatch;

        if ((operation is AccountTransactionOperation.Withdrawal or AccountTransactionOperation.PlaceHold) &&
            !string.Equals(account.Status, "Open", StringComparison.Ordinal))
            return AccountTransactionFailure.AccountState;
        if (operation == AccountTransactionOperation.Deposit &&
            string.Equals(account.Status, "Closed", StringComparison.Ordinal))
            return AccountTransactionFailure.AccountState;

        if (operation == AccountTransactionOperation.Withdrawal && amount > account.AvailableBalance)
            return AccountTransactionFailure.InsufficientFunds;
        if (operation == AccountTransactionOperation.PlaceHold && amount > account.AvailableBalance)
            return AccountTransactionFailure.InsufficientFunds;
        if (operation == AccountTransactionOperation.PlaceHold &&
            (holdId is null || holdId == Guid.Empty || account.Holds.ContainsKey(holdId.Value)))
            return AccountTransactionFailure.HoldAlreadyExists;
        if (operation == AccountTransactionOperation.ReleaseHold &&
            (holdId is null || !account.Holds.TryGetValue(holdId.Value, out _)))
            return AccountTransactionFailure.HoldNotFound;
        var terms = account.Terms;
        if (terms is null || terms.ProductId == Guid.Empty || terms.ProductVersion <= 0)
            return AccountTransactionFailure.ProductTermsUnavailable;
        return AccountTransactionFailure.None;
    }

    private static (string Actor, string Subject, string Issuer, Guid CorrelationId) RequireAuditContext(
        HttpContext http, IMessageContext messages, string tenantId)
    {
        var actor = http.User.Identity?.Name;
        var subject = http.User.FindFirst("sub")?.Value;
        var issuer = http.User.FindFirst("iss")?.Value;
        if (string.IsNullOrWhiteSpace(actor) || string.IsNullOrWhiteSpace(subject) ||
            string.IsNullOrWhiteSpace(issuer) || messages.TenantId != tenantId)
            throw new InvalidOperationException("Authenticated account transaction audit context is incomplete.");
        var correlationId = Guid.TryParse(messages.CorrelationId, out var parsedCorrelationId)
            ? parsedCorrelationId
            : Guid.NewGuid();
        return (actor, subject, issuer, correlationId);
    }

    private static void ApplyAudit(
        IDocumentSession session,
        (string Actor, string Subject, string Issuer, Guid CorrelationId) audit,
        Guid sourceEventId)
    {
        session.LastModifiedBy = audit.Actor;
        session.CorrelationId = audit.CorrelationId.ToString("D");
        session.CausationId = sourceEventId.ToString("D");
        session.SetHeader("actor_kind", "human");
        session.SetHeader("actor", audit.Actor);
        session.SetHeader("actor_id", audit.Subject);
        session.SetHeader("issuer", audit.Issuer);
        session.SetHeader("tenant_id", session.TenantId);
        session.SetHeader("publisher", "CoreBanking.Accounts.Api");
        session.SetHeader("source_event_id", sourceEventId.ToString("D"));
    }

    private static string TransactionType(AccountTransactionOperation operation) => operation switch
    {
        AccountTransactionOperation.Deposit => "Deposit",
        AccountTransactionOperation.Withdrawal => "Withdrawal",
        AccountTransactionOperation.PlaceHold => "HoldPlaced",
        AccountTransactionOperation.ReleaseHold => "HoldReleased",
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "Unsupported account transaction operation.")
    };

    private static bool ValidKey(string? key) =>
        key is { Length: >= 1 and <= 128 } &&
        key.All(character => character is >= '!' and <= '~');

    private static AccountTransactionCommandOutcome Failed(AccountTransactionFailure failure) =>
        new(Guid.Empty, null, false, failure);

    private static string Digest(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}

internal static class AccountTransactionValidation
{
    public static IResult? Validate(decimal amount, string? currency, DateOnly businessDate)
    {
        var errors = new Dictionary<string, string[]>();
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
            errors[nameof(amount)] = ["Amount must be positive and have no more than two decimal places."];
        if (currency is null || currency.Length != 3 ||
            currency.Any(character => character is < 'A' or > 'Z') ||
            currency is not ("USD" or "CAD" or "EUR"))
            errors[nameof(currency)] = ["Currency must be one of the supported uppercase codes: USD, CAD or EUR."];
        if (businessDate == default)
            errors[nameof(businessDate)] = ["A non-default business date is required."];
        return errors.Count == 0 ? null : Results.ValidationProblem(errors);
    }

    public static IResult? ValidateCurrencyAndDate(string? currency, DateOnly businessDate)
    {
        var errors = new Dictionary<string, string[]>();
        if (currency is null || currency.Length != 3 ||
            currency.Any(character => character is < 'A' or > 'Z') ||
            currency is not ("USD" or "CAD" or "EUR"))
            errors[nameof(currency)] = ["Currency must be one of the supported uppercase codes: USD, CAD or EUR."];
        if (businessDate == default)
            errors[nameof(businessDate)] = ["A non-default business date is required."];
        return errors.Count == 0 ? null : Results.ValidationProblem(errors);
    }
}
