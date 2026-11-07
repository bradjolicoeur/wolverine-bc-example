using System.Net;
using System.Text;
using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using System.Globalization;

namespace CoreBanking.Portal;

public sealed record OnboardPartyRequest(string SyntheticName, string SyntheticDocument, Guid? PartyId);
public sealed record DraftProductRequest(string Name, string? ProductType, string? FriendlyCode);
public sealed record OpenAccountRequest(
    decimal OpeningAmount,
    string Currency,
    string PartyId,
    Guid? ProductId,
    int? ProductVersion,
    DateOnly? AsOf);
public sealed record PostDepositRequest(decimal Amount, string Currency, DateOnly BusinessDate);
public sealed record ProductTermsRequest(
    DateOnly EffectiveFrom,
    string Currency,
    decimal AnnualInterestRate,
    CoreBanking.Products.Contracts.V1.ProductFeeRuleV1[] FeeRules,
    string DayCountConvention,
    string RoundingPolicy);

public static class PortalJson
{
    public static readonly System.Text.Json.JsonSerializerOptions Options =
        new(System.Text.Json.JsonSerializerDefaults.Web);
}

public static class PortalHttp
{
    public static async Task<IResult?> ValidateCsrf(HttpContext context, IAntiforgery antiforgery)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(context);
            return null;
        }
        catch (AntiforgeryValidationException)
        {
            return Results.Problem(
                title: "CSRF token missing or invalid",
                detail: "Refresh the signed-in session and submit again.",
                statusCode: StatusCodes.Status400BadRequest);
        }
    }

    public static (string? Value, bool Invalid) ReadIdempotencyKey(HttpRequest request)
    {
        var values = request.Headers["Idempotency-Key"];
        if (values.Count == 0) return (null, false);
        if (values.Count != 1) return (null, true);
        var value = values[0]!;
        return (value, value.Length is < 1 or > 128 ||
            value.Any(character => character is < '!' or > '~'));
    }

    public static async Task<IResult> ForwardAsync(
        HttpClient client,
        string targetClient,
        HttpContext context,
        string tenantId,
        HttpMethod method,
        string allowlistedPath,
        string? json,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var environment = context.RequestServices.GetRequiredService<IHostEnvironment>();
        if (!PortalReadRoutes.IsAllowlisted(targetClient, method, allowlistedPath, tenantId, environment.IsDevelopment()))
            return Results.NotFound();
        var tenants = context.RequestServices.GetRequiredService<BankTenantRegistry>();
        if (PortalIdentity.ResolveTenant(context.User, tenants) != tenantId) return Results.Forbid();

        var accessToken = await ReadCurrentAccessTokenAsync(context);
        if (accessToken is null) return ExpiredSessionResult();

        using var request = new HttpRequestMessage(method, allowlistedPath);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        if (idempotencyKey is not null) request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        if (json is not null)
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");

        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var contentType = response.Content.Headers.ContentType?.MediaType;
            var safeContentType = contentType is "application/json" or "application/problem+json"
                ? contentType
                : "application/json";
            context.Response.Headers.CacheControl = "no-store";
            return Results.Content(body, safeContentType, statusCode: (int)response.StatusCode);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Results.Problem(
                title: "Downstream outcome unknown",
                detail: "The request timed out. Do not create a new idempotency key or repeat this operation blindly.",
                statusCode: StatusCodes.Status504GatewayTimeout);
        }
        catch (HttpRequestException)
        {
            return Results.Problem(
                title: method == HttpMethod.Get ? "Downstream service unavailable" : "Downstream outcome unknown",
                detail: method == HttpMethod.Get
                    ? "The read could not be completed. Refresh after the service is available."
                    : "The request may have reached the service. Reconcile with returned IDs; do not retry with a changed body or new key.",
                statusCode: StatusCodes.Status502BadGateway);
        }
    }

    public static async Task<bool> HasValidAccessTokenAsync(HttpContext context)
    {
        return await ReadCurrentAccessTokenAsync(context) is not null;
    }

    internal static async Task<string?> ReadCurrentAccessTokenAsync(HttpContext context)
    {
        var accessToken = await context.GetTokenAsync("access_token");
        var expiresAt = await context.GetTokenAsync("expires_at");
        return !string.IsNullOrWhiteSpace(accessToken) && IsAccessTokenCurrent(expiresAt)
            ? accessToken
            : null;
    }

    internal static IResult ExpiredSessionResult() =>
        Results.Problem(
            title: "Signed-in session has expired",
            detail: "Sign in again; no downstream request was sent.",
            statusCode: StatusCodes.Status401Unauthorized);

    private static bool IsAccessTokenCurrent(string? expiresAt) =>
        DateTimeOffset.TryParse(expiresAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var expiry) &&
        expiry > DateTimeOffset.UtcNow.AddSeconds(15);

    public static bool IsAllowlisted(string targetClient, HttpMethod method, string path, string tenantId) =>
        PortalReadRoutes.IsAllowlisted(targetClient, method, path, tenantId);
}
