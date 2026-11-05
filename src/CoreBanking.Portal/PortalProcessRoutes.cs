using System.Text.Json;
using CoreBanking.Finance.Contracts.V1;
using CoreBanking.Processes;
using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Antiforgery;

namespace CoreBanking.Portal;

public sealed record PortalEodRequest(Guid? CorrelationId = null);
public sealed record PortalDailyRequest(DateOnly BusinessDate, string? TimeZoneId = null,
    string? RunKey = null, int? CalculationVersion = null, Guid? CorrelationId = null);
public sealed record PortalMonthEndRequest(DateOnly BusinessDate, Guid? CorrelationId = null);
public sealed record PortalCloseRequest(Guid PeriodId, DateOnly PeriodStart, DateOnly PeriodEnd, Guid CorrelationId);
public sealed record PortalIssueRequest(Guid StatementId, Guid AccountId, Guid ProductId, int ProductVersion,
    DateOnly PeriodStart, DateOnly PeriodEnd, Guid CorrelationId);

public static class PortalProcessRoutes
{
    private static readonly JsonSerializerOptions Json = new(PortalJson.Options)
    { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    public static void MapProcessRoutes(this RouteGroupBuilder bff, BankTenantRegistry tenants, IHostEnvironment environment)
    {
        foreach (var operation in new[] { "deposits", "withdrawals" })
            MapWrite<PostDepositRequest>(bff, $"/accounts/{{accountId:guid}}/{operation}", "teller",
                ["amount", "currency", "businessDate"], [], (request, http, tenant) =>
                {
                    var id = Guid.Parse(http.Request.RouteValues["accountId"]!.ToString()!);
                    return id == Guid.Empty ? null :
                        ("accounts-api", $"/api/accounts/{id:D}/{operation}", (object)request);
                }, tenants);

        MapWrite<PortalEodRequest>(bff, "/ops/eod", "ops", [], ["correlationId"],
            (request, _, tenant) => request.CorrelationId == Guid.Empty ? null :
                ("finance-api", "/api/ops/eod", new { tenantId = tenant, request.CorrelationId }), tenants);

        bff.MapGet("/ops/eod/{jobId:guid}", async (Guid jobId, HttpContext http, IHttpClientFactory clients,
            CancellationToken token) =>
        {
            if (jobId == Guid.Empty || !PortalReadRoutes.HasNoQuery(http.Request))
                return Results.BadRequest(new { error = "A non-empty jobId and no query overrides are allowed." });
            var tenant = PortalIdentity.RequireTenant(http.User, tenants);
            return await PortalHttp.ForwardAsync(clients.CreateClient("finance-api"), "finance-api", http,
                tenant, HttpMethod.Get, $"/api/ops/eod/{jobId:D}", null, null, token);
        }).RequireAuthorization(policy => policy.RequireRole("ops"));

        MapWrite<PortalDailyRequest>(bff, "/accruals/daily", "ops", ["businessDate"],
            ["timeZoneId", "runKey", "calculationVersion", "correlationId"], (request, _, tenant) =>
            {
                var runKey = $"{tenant}:{request.BusinessDate:yyyy-MM-dd}:Daily:calc-v1";
                if (request.BusinessDate == default || request.CorrelationId == Guid.Empty ||
                    request.TimeZoneId is not (null or "America/New_York") ||
                    request.CalculationVersion is not (null or 1) ||
                    (request.RunKey is not null && request.RunKey != runKey)) return null;
                return ("accruals-api", $"/api/tenants/{tenant}/accruals/daily",
                    new
                    {
                        request.BusinessDate,
                        timeZoneId = "America/New_York",
                        runKey,
                        calculationVersion = 1,
                        request.CorrelationId
                    });
            }, tenants);

        if (environment.IsDevelopment())
            MapWrite<PortalMonthEndRequest>(bff, "/dev/accruals/month-end", "ops", ["businessDate"],
                ["correlationId"], (request, _, tenant) =>
                {
                    var now = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,
                        TimeZoneInfo.FindSystemTimeZoneById("America/New_York")).DateTime);
                    if (request.BusinessDate == default || request.BusinessDate > now ||
                        request.BusinessDate.Day != DateTime.DaysInMonth(request.BusinessDate.Year, request.BusinessDate.Month) ||
                        request.CorrelationId == Guid.Empty) return null;
                    return ("accruals-api", $"/api/dev/tenants/{tenant}/accruals/month-end", (object)request);
                }, tenants);

        MapWrite<PortalCloseRequest>(bff, "/finance/periods/close", "ops",
            ["periodId", "periodStart", "periodEnd", "correlationId"], [], (request, _, tenant) =>
            request.PeriodId == Guid.Empty || request.CorrelationId == Guid.Empty ||
            request.PeriodStart == default || request.PeriodEnd < request.PeriodStart ||
            request.PeriodEnd.Day != DateTime.DaysInMonth(request.PeriodEnd.Year, request.PeriodEnd.Month) ? null :
                ("finance-api", "/api/finance/periods/close",
                    new CloseAccountingPeriodV1(tenant, request.CorrelationId, request.PeriodId,
                        request.PeriodStart, request.PeriodEnd)), tenants);

        MapWrite<PortalIssueRequest>(bff, "/finance/statements", "ops",
            ["statementId", "accountId", "productId", "productVersion", "periodStart", "periodEnd", "correlationId"],
            [], (request, _, tenant) =>
            request.StatementId == Guid.Empty || request.AccountId == Guid.Empty || request.ProductId == Guid.Empty ||
            request.ProductVersion <= 0 || request.CorrelationId == Guid.Empty ||
            request.PeriodStart == default || request.PeriodEnd < request.PeriodStart ? null :
                ("finance-api", "/api/finance/statements",
                    new IssueStatementV1(tenant, request.CorrelationId, request.StatementId, request.AccountId,
                        request.ProductId, request.ProductVersion, request.PeriodStart, request.PeriodEnd)), tenants);
    }

    private static void MapWrite<T>(RouteGroupBuilder bff, string route, string role, string[] required, string[] optional,
        Func<T, HttpContext, string, (string Client, string Path, object Body)?> build, BankTenantRegistry tenants)
    {
        bff.MapPost(route, async (HttpContext http, IAntiforgery csrf, IHttpClientFactory clients, CancellationToken token) =>
        {
            var csrfError = await PortalHttp.ValidateCsrf(http, csrf);
            if (csrfError is not null) return csrfError;
            var key = PortalHttp.ReadIdempotencyKey(http.Request);
            if (key.Invalid || key.Value is null || !PortalReadRoutes.HasNoQuery(http.Request))
                return Results.BadRequest(new { error = "One stable Idempotency-Key and no query overrides are required." });
            T? request;
            if (typeof(T) == typeof(PortalEodRequest) &&
                (http.Request.ContentLength == 0 ||
                 http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>()?.CanHaveBody == false))
                request = (T)(object)new PortalEodRequest();
            else
            {
                if (!await ProcessHttp.ValidateBodyAsync(http.Request, required, optional, token))
                    return Results.BadRequest(new { error = "A precise JSON object is required; unknown, duplicate, missing or null fields are not allowed." });
                try { request = await JsonSerializer.DeserializeAsync<T>(http.Request.Body, PortalJson.Options, token); }
                catch (JsonException) { return Results.BadRequest(new { error = "Invalid typed process payload." }); }
            }
            if (request is null) return Results.BadRequest();
            var tenant = PortalIdentity.RequireTenant(http.User, tenants);
            var target = build(request, http, tenant);
            if (target is null) return Results.BadRequest(new { error = "Invalid identities, dates or canonical process facts." });
            var (client, path, body) = target.Value;
            return await PortalHttp.ForwardAsync(clients.CreateClient(client), client, http, tenant, HttpMethod.Post,
                path, JsonSerializer.Serialize(body, Json), key.Value, token);
        }).RequireAuthorization(policy => policy.RequireRole(role));
    }
}
