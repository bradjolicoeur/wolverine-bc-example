using System.Net;
using System.Text;
using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using System.Globalization;

namespace CoreBanking.Portal;

public sealed record OnboardPartyRequest(string SyntheticName, string SyntheticDocument, Guid? PartyId);
public sealed record DraftProductRequest(string Name);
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
        HttpContext context,
        string tenantId,
        HttpMethod method,
        string allowlistedPath,
        string? json,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (!IsAllowlisted(method, allowlistedPath, tenantId))
            return Results.NotFound();

        var accessToken = await context.GetTokenAsync("access_token");
        var expiresAt = await context.GetTokenAsync("expires_at");
        if (string.IsNullOrWhiteSpace(accessToken) || !IsAccessTokenCurrent(expiresAt))
            return Results.Problem(
                title: "Signed-in session has expired",
                detail: "Sign in again; no downstream request was sent.",
                statusCode: StatusCodes.Status401Unauthorized);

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
        var accessToken = await context.GetTokenAsync("access_token");
        var expiresAt = await context.GetTokenAsync("expires_at");
        return !string.IsNullOrWhiteSpace(accessToken) && IsAccessTokenCurrent(expiresAt);
    }

    private static bool IsAccessTokenCurrent(string? expiresAt) =>
        DateTimeOffset.TryParse(expiresAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var expiry) &&
        expiry > DateTimeOffset.UtcNow.AddSeconds(15);

    public static bool IsAllowlisted(HttpMethod method, string path, string tenantId)
    {
        if (tenantId is not (BankTenantRegistry.DemoBank or BankTenantRegistry.HarborCreditUnion))
            return false;
        if (method == HttpMethod.Post && path == $"/api/tenants/{tenantId}/parties") return true;
        if (method == HttpMethod.Get && Guid.TryParseExact(ExtractId(path, $"/api/tenants/{tenantId}/parties/", "/onboarding"), "D", out _))
            return true;
        if (method == HttpMethod.Post && path == $"/api/tenants/{tenantId}/products") return true;
        if (method == HttpMethod.Get &&
            Guid.TryParseExact(ExtractId(path, $"/api/tenants/{tenantId}/products/", ""), "D", out _))
            return true;
        if (method == HttpMethod.Get && path.StartsWith($"/api/tenants/{tenantId}/products?asOf=", StringComparison.Ordinal) &&
            DateOnly.TryParseExact(path[($"/api/tenants/{tenantId}/products?asOf=").Length..], "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
            return true;

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (method == HttpMethod.Post && path == "/api/accounts") return true;
        if (segments.Length == 3 && segments[0] == "api" && segments[1] == "accounts" &&
            Guid.TryParseExact(segments[2], "D", out _))
            return method == HttpMethod.Get;
        if (segments.Length == 4 && segments[0] == "api" && segments[1] == "accounts" &&
            Guid.TryParseExact(segments[2], "D", out _) &&
            segments[3] is "balance" or "transactions")
            return method == HttpMethod.Get;
        if (segments.Length == 4 && segments[0] == "api" && segments[1] == "accounts" &&
            Guid.TryParseExact(segments[2], "D", out _) && segments[3] == "deposits")
            return method == HttpMethod.Post;
        if (method == HttpMethod.Get && path == "/api/finance/trial-balance") return true;
        if (segments.Length == 6 && segments[0] == "api" && segments[1] == "finance" &&
            segments[2] == "accounts" && Guid.TryParseExact(segments[3], "D", out _) &&
            segments[4] == "statements" && Guid.TryParseExact(segments[5], "D", out _))
            return method == HttpMethod.Get;
        if (segments.Length == 6 &&
            segments[0] == "api" && segments[1] == "tenants" && segments[2] == tenantId &&
            segments[3] == "products" && Guid.TryParseExact(segments[4], "D", out _) &&
            segments[5] == "versions")
            return method == HttpMethod.Post;

        return method == HttpMethod.Post && segments.Length == 8 &&
            segments[0] == "api" && segments[1] == "tenants" && segments[2] == tenantId &&
            segments[3] == "products" && Guid.TryParseExact(segments[4], "D", out _) &&
            segments[5] == "versions" && int.TryParse(segments[6], out _) && segments[7] == "publish";
    }

    private static string? ExtractId(string path, string prefix, string suffix) =>
        path.StartsWith(prefix, StringComparison.Ordinal) && path.EndsWith(suffix, StringComparison.Ordinal)
            ? path[prefix.Length..^suffix.Length]
            : null;
}
