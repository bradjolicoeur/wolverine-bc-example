using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.Features;

namespace CoreBanking.Portal;

public static class PortalReadRoutes
{
    private static readonly HashSet<string> PartyListQueryKeys = new(StringComparer.Ordinal)
        { "query", "eligibility", "page", "pageSize" };
    private static readonly HashSet<string> ProductCatalogQueryKeys = new(StringComparer.Ordinal)
        { "status", "query", "page", "pageSize" };
    private static readonly HashSet<string> PagingQueryKeys = new(StringComparer.Ordinal)
        { "page", "pageSize" };
    private static readonly HashSet<string> AccrualEvidenceQueryKeys = new(StringComparer.Ordinal)
        { "businessDate", "sourceEventIds" };
    private static readonly HashSet<string> PeriodReadinessQueryKeys = new(StringComparer.Ordinal)
        { "periodStart", "periodEnd" };

    public static bool TryBuildPartyListQuery(HttpRequest request, out string query)
    {
        query = "";
        if (!TryReadQuery(request, PartyListQueryKeys, out var values) ||
            !values.TryGetValue("query", out var name) || name.Length is < 2 or > 120 ||
            name != name.Trim())
            return false;

        var eligibility = values.GetValueOrDefault("eligibility", "eligible");
        if (eligibility is not ("eligible" or "pending" or "ineligible" or "all") ||
            !TryPage(values, out var page, out var pageSize))
            return false;

        query = Join(
            ("query", name),
            ("eligibility", eligibility),
            ("page", page.ToString(CultureInfo.InvariantCulture)),
            ("pageSize", pageSize.ToString(CultureInfo.InvariantCulture)));
        return true;
    }

    public static bool HasNoQuery(HttpRequest request) => !request.QueryString.HasValue;

    public static bool TryBuildAccountDirectoryQuery(HttpRequest request, out string query) =>
        TryBuildPagingQuery(request, out query);

    public static bool TryBuildStatementCollectionQuery(HttpRequest request, out string query) =>
        TryBuildPagingQuery(request, out query);

    public static bool TryBuildProductCatalogQuery(HttpRequest request, out string query)
    {
        query = "";
        if (!TryReadQuery(request, ProductCatalogQueryKeys, out var values)) return false;

        var status = values.GetValueOrDefault("status", "all");
        if (status is not ("all" or "draft" or "published" or "retired") ||
            !TryPage(values, out var page, out var pageSize))
            return false;

        var parameters = new List<(string Key, string Value)> { ("status", status) };
        if (values.TryGetValue("query", out var text))
        {
            text = text.Trim();
            if (text.Length is < 2 or > 120) return false;
            parameters.Add(("query", text));
        }

        parameters.Add(("page", page.ToString(CultureInfo.InvariantCulture)));
        parameters.Add(("pageSize", pageSize.ToString(CultureInfo.InvariantCulture)));
        query = Join(parameters.ToArray());
        return true;
    }

    public static bool TryBuildAccrualInputEvidenceQuery(HttpRequest request, out string query)
    {
        query = "";
        if (!TryReadQuery(request, AccrualEvidenceQueryKeys, out var values) ||
            !values.TryGetValue("businessDate", out var dateText) ||
            !DateOnly.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date) ||
            date == default)
            return false;

        var sourceText = values.GetValueOrDefault("sourceEventIds", "");
        if (sourceText.Length > 3699) return false;
        var sourceIds = new List<Guid>();
        if (sourceText.Length > 0)
        {
            foreach (var value in sourceText.Split(','))
            {
                if (!Guid.TryParseExact(value, "D", out var id) || id == Guid.Empty)
                    return false;
                sourceIds.Add(id);
            }
        }

        if (sourceIds.Count > 100 || sourceIds.Distinct().Count() != sourceIds.Count) return false;
        var ids = string.Join(',', sourceIds.Select(id => id.ToString("D")));
        if (Uri.EscapeDataString(ids).Length > 3897) return false;

        query = Join(
            ("businessDate", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("sourceEventIds", ids));
        return true;
    }

    public static bool TryBuildPeriodReadinessQuery(HttpRequest request, out string query)
    {
        query = "";
        if (!TryReadQuery(request, PeriodReadinessQueryKeys, out var values) ||
            !values.TryGetValue("periodStart", out var startText) ||
            !values.TryGetValue("periodEnd", out var endText) ||
            !DateOnly.TryParseExact(startText, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var start) ||
            !DateOnly.TryParseExact(endText, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var end) ||
            end < start)
            return false;

        query = Join(
            ("periodStart", start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("periodEnd", end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        return true;
    }

    public static bool IsAllowlisted(string targetClient, HttpMethod method, string target, string tenantId,
        bool isDevelopment = false)
    {
        if (tenantId is not (CoreBanking.ServiceDefaults.BankTenantRegistry.DemoBank or
            CoreBanking.ServiceDefaults.BankTenantRegistry.HarborCreditUnion) ||
            !TrySplitTarget(target, out var path, out var rawQuery))
            return false;

        if (targetClient == "party-api")
        {
            if (method == HttpMethod.Post && path == $"/api/tenants/{tenantId}/parties" && rawQuery.Length == 0)
                return true;
            if (method == HttpMethod.Get &&
                GuidRoute(path, $"/api/tenants/{tenantId}/parties/", "/onboarding") && rawQuery.Length == 0)
                return true;
            if (method == HttpMethod.Get &&
                path == $"/api/tenants/{tenantId}/parties" &&
                IsQueryShape(rawQuery, PartyListQueryKeys, PartyQueryValid))
                return true;
            return method == HttpMethod.Get &&
                GuidRoute(path, $"/api/tenants/{tenantId}/parties/", "/summary") &&
                rawQuery.Length == 0;
        }

        if (targetClient == "accounts-api")
        {
            if (method == HttpMethod.Get && path == $"/api/tenants/{tenantId}/accounts")
                return IsQueryShape(rawQuery, PagingQueryKeys, PagingQueryValid);
            if (method == HttpMethod.Post && path == "/api/accounts" && rawQuery.Length == 0) return true;
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 3 && segments[0] == "api" && segments[1] == "accounts" &&
                Guid.TryParseExact(segments[2], "D", out _) && rawQuery.Length == 0)
                return method == HttpMethod.Get;
            if (segments.Length == 4 && segments[0] == "api" && segments[1] == "accounts" &&
                Guid.TryParseExact(segments[2], "D", out _) &&
                segments[3] is "balance" or "transactions" && rawQuery.Length == 0)
                return method == HttpMethod.Get;
            if (segments.Length == 4 && segments[0] == "api" && segments[1] == "accounts" &&
                Guid.TryParseExact(segments[2], "D", out var writeId) && writeId != Guid.Empty &&
                segments[3] is "deposits" or "withdrawals" &&
                rawQuery.Length == 0)
                return method == HttpMethod.Post;
            if (method == HttpMethod.Get &&
                segments.Length == 6 && segments[0] == "api" && segments[1] == "tenants" &&
                segments[2] == tenantId && segments[3] == "parties" &&
                Guid.TryParseExact(segments[4], "D", out var partyId) && partyId != Guid.Empty &&
                segments[5] == "accounts")
                return IsQueryShape(rawQuery, PagingQueryKeys, PagingQueryValid);
            return false;
        }

        if (targetClient == "products-api")
        {
            if (method == HttpMethod.Post && path == $"/api/tenants/{tenantId}/products" && rawQuery.Length == 0)
                return true;
            if (method == HttpMethod.Get && path == $"/api/tenants/{tenantId}/products/catalog")
                return IsQueryShape(rawQuery, ProductCatalogQueryKeys, ProductCatalogQueryValid);
            if (method == HttpMethod.Get && path == $"/api/tenants/{tenantId}/products")
                return IsQueryShape(rawQuery, new HashSet<string>(StringComparer.Ordinal) { "asOf" }, AsOfQueryValid);
            if (method == HttpMethod.Get &&
                GuidRoute(path, $"/api/tenants/{tenantId}/products/", "") && rawQuery.Length == 0)
                return true;

            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 6 && segments[0] == "api" && segments[1] == "tenants" &&
                segments[2] == tenantId && segments[3] == "products" &&
                Guid.TryParseExact(segments[4], "D", out _) && segments[5] == "versions" &&
                rawQuery.Length == 0)
                return method == HttpMethod.Post;
            return method == HttpMethod.Post && segments.Length == 8 &&
                segments[0] == "api" && segments[1] == "tenants" && segments[2] == tenantId &&
                segments[3] == "products" && Guid.TryParseExact(segments[4], "D", out _) &&
                segments[5] == "versions" && int.TryParse(segments[6], NumberStyles.None,
                    CultureInfo.InvariantCulture, out var version) && version > 0 &&
                segments[7] == "publish" && rawQuery.Length == 0;
        }

        if (targetClient == "finance-api")
        {
            if (rawQuery.Length == 0 &&
                ((method == HttpMethod.Post && path is "/api/ops/eod" or "/api/finance/periods/close" or "/api/finance/statements") ||
                 (method == HttpMethod.Get && GuidRoute(path, "/api/ops/eod/", "")))) return true;
            if (method == HttpMethod.Get && path == "/api/finance/trial-balance" && rawQuery.Length == 0)
                return true;
            if (method == HttpMethod.Get &&
                GuidRoute(path, "/api/finance/accounts/", "/statements") &&
                IsQueryShape(rawQuery, PagingQueryKeys, PagingQueryValid))
                return true;
            var financeSegments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (method == HttpMethod.Get && rawQuery.Length == 0 &&
                financeSegments.Length == 6 && financeSegments[0] == "api" &&
                financeSegments[1] == "finance" && financeSegments[2] == "accounts" &&
                Guid.TryParseExact(financeSegments[3], "D", out var accountId) && accountId != Guid.Empty &&
                financeSegments[4] == "statements" &&
                Guid.TryParseExact(financeSegments[5], "D", out var statementId) && statementId != Guid.Empty)
                return true;
            if (method == HttpMethod.Get &&
                GuidRoute(path, "/api/finance/periods/", "/readiness"))
                return IsQueryShape(rawQuery, PeriodReadinessQueryKeys, PeriodReadinessQueryValid);
            return method == HttpMethod.Get &&
                GuidRoute(path, "/api/finance/periods/", "") && rawQuery.Length == 0;
        }

        if (targetClient == "accruals-api" && method == HttpMethod.Post && rawQuery.Length == 0)
            return path == $"/api/tenants/{tenantId}/accruals/daily" ||
                (isDevelopment && path == $"/api/dev/tenants/{tenantId}/accruals/month-end");

        return targetClient == "accruals-api" && method == HttpMethod.Get &&
            GuidRoute(path, $"/api/tenants/{tenantId}/accruals/accounts/", "/input-status") &&
            IsQueryShape(rawQuery, AccrualEvidenceQueryKeys, AccrualInputQueryValid);
    }

    public static async Task<IResult> ForwardAccountBrowseAsync(
        HttpClient accountsClient, HttpClient partyClient, HttpContext context,
        string tenantId, string query, CancellationToken cancellationToken)
    {
        var path = $"/api/tenants/{tenantId}/accounts?{query}";
        if (!IsAllowlisted("accounts-api", HttpMethod.Get, path, tenantId)) return Results.NotFound();
        var token = await PortalHttp.ReadCurrentAccessTokenAsync(context);
        if (token is null) return PortalHttp.ExpiredSessionResult();
        var (response, error) = await SendAsync(accountsClient, HttpMethod.Get, path, token, cancellationToken);
        if (error is not null) return error;
        if (response is null) return UpstreamDataProblem(context, "Accounts response was unavailable.");
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode) return CopyResponse(context, response, body);
            try
            {
                var page = JsonNode.Parse(body) as JsonObject;
                if (page?["items"] is not JsonArray items || items.Count > 100)
                    return UpstreamDataProblem(context, "Accounts browse page was invalid.");
                var summaries = new Dictionary<Guid, JsonObject>();
                foreach (var item in items)
                {
                    if (item is not JsonObject row || row["account"] is not JsonObject account)
                        return UpstreamDataProblem(context, "Accounts browse row was invalid.");
                    if (account["partyId"] is null) continue;
                    if (!TryGetString(account, "partyId", out var partyText) ||
                        !Guid.TryParseExact(partyText, "D", out var partyId) || partyId == Guid.Empty)
                        return UpstreamDataProblem(context, "Accounts Party identity was invalid.");
                    if (!summaries.TryGetValue(partyId, out var summary))
                    {
                        var partyPath = $"/api/tenants/{tenantId}/parties/{partyId:D}/summary";
                        var (partyResponse, partyError) = await SendAsync(
                            partyClient, HttpMethod.Get, partyPath, token, cancellationToken);
                        if (partyError is not null) return partyError;
                        if (partyResponse is null) return UpstreamDataProblem(context, "Party summary was unavailable.");
                        using (partyResponse)
                        {
                            var partyBody = await partyResponse.Content.ReadAsStringAsync(cancellationToken);
                            if (!partyResponse.IsSuccessStatusCode) return CopyResponse(context, partyResponse, partyBody);
                            summary = JsonNode.Parse(partyBody) as JsonObject;
                            if (summary is null || !TryGetString(summary, "partyId", out var actual) ||
                                !Guid.TryParseExact(actual, "D", out var actualId) || actualId != partyId ||
                                !TryGetString(summary, "displayName", out var name) || string.IsNullOrWhiteSpace(name))
                                return UpstreamDataProblem(context, "Party summary identity was invalid.");
                            summaries.Add(partyId, summary);
                        }
                    }
                    row["party"] = summary.DeepClone();
                }
                context.Response.Headers.CacheControl = "no-store";
                return Results.Content(page.ToJsonString(PortalJson.Options), "application/json");
            }
            catch (JsonException)
            {
                return UpstreamDataProblem(context, "Accounts or Party response was invalid.");
            }
        }
    }

    public static async Task<IResult> ForwardAccountsByPartyAsync(
        HttpClient accountsClient,
        HttpClient partyClient,
        HttpContext context,
        string tenantId,
        Guid partyId,
        string accountQuery,
        CancellationToken cancellationToken)
    {
        if (partyId == Guid.Empty) return Results.BadRequest(new { error = "A non-empty partyId is required." });
        var partyPath = $"/api/tenants/{tenantId}/parties/{partyId:D}/summary";
        var accountsPath = $"/api/tenants/{tenantId}/parties/{partyId:D}/accounts?{accountQuery}";
        if (!IsAllowlisted("party-api", HttpMethod.Get, partyPath, tenantId) ||
            !IsAllowlisted("accounts-api", HttpMethod.Get, accountsPath, tenantId))
            return Results.NotFound();

        var accessToken = await PortalHttp.ReadCurrentAccessTokenAsync(context);
        if (accessToken is null) return PortalHttp.ExpiredSessionResult();

        var (summaryResponse, summaryError) = await SendAsync(
            partyClient, HttpMethod.Get, partyPath, accessToken, cancellationToken);
        if (summaryError is not null) return summaryError;
        if (summaryResponse is null) return UpstreamDataProblem(context, "Party summary response was unavailable.");
        using (summaryResponse)
        {
            var summaryBody = await summaryResponse.Content.ReadAsStringAsync(cancellationToken);
            if (!summaryResponse.IsSuccessStatusCode)
                return CopyResponse(context, summaryResponse, summaryBody);

            JsonObject summary;
            try
            {
                summary = JsonNode.Parse(summaryBody) as JsonObject
                    ?? throw new JsonException("Party summary was not a JSON object.");
            }
            catch (JsonException)
            {
                return UpstreamDataProblem(context, "Party summary response was invalid.");
            }

            if (!TryGetString(summary, "partyId", out var actualPartyId) ||
                !Guid.TryParseExact(actualPartyId, "D", out var parsedPartyId) ||
                parsedPartyId != partyId ||
                !TryGetString(summary, "displayName", out var displayName) ||
                string.IsNullOrWhiteSpace(displayName))
                return UpstreamDataProblem(context, "Party summary did not contain the requested minimal Party identity.");

            var (accountsResponse, accountsError) = await SendAsync(
                accountsClient, HttpMethod.Get, accountsPath, accessToken, cancellationToken);
            if (accountsError is not null) return accountsError;
            if (accountsResponse is null) return UpstreamDataProblem(context, "Accounts directory response was unavailable.");
            using (accountsResponse)
            {
                var accountBody = await accountsResponse.Content.ReadAsStringAsync(cancellationToken);
                if (!accountsResponse.IsSuccessStatusCode)
                    return CopyResponse(context, accountsResponse, accountBody);

                JsonObject accountPage;
                try
                {
                    accountPage = JsonNode.Parse(accountBody) as JsonObject
                        ?? throw new JsonException("Accounts response was not a JSON object.");
                }
                catch (JsonException)
                {
                    return UpstreamDataProblem(context, "Accounts directory response was invalid.");
                }

                accountPage["party"] = summary;
                context.Response.Headers.CacheControl = "no-store";
                return Results.Content(accountPage.ToJsonString(PortalJson.Options), "application/json",
                    statusCode: StatusCodes.Status200OK);
            }
        }
    }

    private static async Task<(HttpResponseMessage? Response, IResult? Error)> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string accessToken,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        try
        {
            return (await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken), null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, Results.Problem(
                title: "Downstream outcome unknown",
                detail: "The read timed out. Refresh after the service is available.",
                statusCode: StatusCodes.Status504GatewayTimeout));
        }
        catch (HttpRequestException)
        {
            return (null, Results.Problem(
                title: "Downstream service unavailable",
                detail: "The read could not be completed. Refresh after the service is available.",
                statusCode: StatusCodes.Status502BadGateway));
        }
    }

    private static IResult CopyResponse(HttpContext context, HttpResponseMessage response, string body)
    {
        context.Response.Headers.CacheControl = "no-store";
        var contentType = response.Content.Headers.ContentType?.MediaType;
        var safeContentType = contentType is "application/json" or "application/problem+json"
            ? contentType
            : "application/json";
        return Results.Content(body, safeContentType, statusCode: (int)response.StatusCode);
    }

    private static IResult UpstreamDataProblem(HttpContext context, string detail)
    {
        context.Response.Headers.CacheControl = "no-store";
        return Results.Problem(
            title: "Downstream response could not be composed",
            detail: detail,
            statusCode: StatusCodes.Status502BadGateway);
    }

    private static bool TryGetString(JsonObject value, string key, out string text)
    {
        text = "";
        return value[key] is JsonValue jsonValue && jsonValue.TryGetValue(out text!);
    }

    private static bool TryBuildPagingQuery(HttpRequest request, out string query)
    {
        query = "";
        if (!TryReadQuery(request, PagingQueryKeys, out var values) ||
            !TryPage(values, out var page, out var pageSize))
            return false;
        query = Join(
            ("page", page.ToString(CultureInfo.InvariantCulture)),
            ("pageSize", pageSize.ToString(CultureInfo.InvariantCulture)));
        return true;
    }

    private static bool TryReadQuery(HttpRequest request, HashSet<string> allowedKeys,
        out Dictionary<string, string> values)
    {
        var rawTarget = request.HttpContext.Features.Get<IHttpRequestFeature>()?.RawTarget;
        var queryStart = rawTarget?.IndexOf('?') ?? -1;
        var rawQuery = queryStart >= 0
            ? rawTarget![queryStart..]
            : request.QueryString.Value ?? "";
        return TryParseQuery(rawQuery, allowedKeys, out values);
    }

    private static bool TryParseQuery(string rawQuery, HashSet<string> allowedKeys,
        out Dictionary<string, string> values)
    {
        values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (rawQuery.Length == 0) return true;
        if (rawQuery[0] != '?') return false;

        foreach (var part in rawQuery[1..].Split('&'))
        {
            if (part.Length == 0) return false;
            var separator = part.IndexOf('=');
            if (separator <= 0 || part.IndexOf('=', separator + 1) >= 0) return false;
            var key = part[..separator];
            var rawValue = part[(separator + 1)..];
            if (key.Contains('%') || key.Contains('+') || !allowedKeys.Contains(key) ||
                !HasValidEscapes(rawValue) || HasEncodedDelimiter(rawValue, key == "sourceEventIds"))
                return false;

            var value = WebUtility.UrlDecode(rawValue);
            if (ContainsDoubleEncodedDelimiter(value) || !values.TryAdd(key, value)) return false;
        }

        return true;
    }

    private static bool HasValidEscapes(string value)
    {
        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] != '%') continue;
            if (index + 2 >= value.Length || !Uri.IsHexDigit(value[index + 1]) || !Uri.IsHexDigit(value[index + 2]))
                return false;
            index += 2;
        }

        return true;
    }

    private static bool HasEncodedDelimiter(string value, bool allowComma) =>
        WebUtility.UrlDecode(value).ContainsAny("&=?#/\\;") ||
        (!allowComma && value.Contains("%2c", StringComparison.OrdinalIgnoreCase));

    private static bool ContainsDoubleEncodedDelimiter(string value) =>
        value.Contains("%26", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("%3d", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("%23", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("%3f", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("%2f", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("%5c", StringComparison.OrdinalIgnoreCase);

    private static bool TryPage(IReadOnlyDictionary<string, string> values, out int page, out int pageSize)
    {
        page = 1;
        pageSize = 20;
        if (values.TryGetValue("page", out var pageText) &&
            !int.TryParse(pageText, NumberStyles.None, CultureInfo.InvariantCulture, out page))
            return false;
        if (values.TryGetValue("pageSize", out var pageSizeText) &&
            !int.TryParse(pageSizeText, NumberStyles.None, CultureInfo.InvariantCulture, out pageSize))
            return false;
        return page >= 1 && pageSize is >= 1 and <= 100 && (long)(page - 1) * pageSize <= int.MaxValue;
    }

    private static bool IsQueryShape(string rawQuery, HashSet<string> keys, Func<Dictionary<string, string>, bool> validator) =>
        TryParseQuery(rawQuery.Length == 0 ? "" : $"?{rawQuery}", keys, out var values) && validator(values);

    private static bool PartyQueryValid(Dictionary<string, string> values) =>
        values.TryGetValue("query", out var name) && name.Length is >= 2 and <= 120 && name == name.Trim() &&
        values.GetValueOrDefault("eligibility", "eligible") is "eligible" or "pending" or "ineligible" or "all" &&
        TryPage(values, out _, out _);

    private static bool ProductCatalogQueryValid(Dictionary<string, string> values)
    {
        if (values.GetValueOrDefault("status", "all") is not ("all" or "draft" or "published" or "retired") ||
            !TryPage(values, out _, out _))
            return false;
        return !values.TryGetValue("query", out var text) || text.Trim().Length is >= 2 and <= 120;
    }

    private static bool PagingQueryValid(Dictionary<string, string> values) => TryPage(values, out _, out _);

    private static bool AsOfQueryValid(Dictionary<string, string> values) =>
        values.Count == 1 && values.TryGetValue("asOf", out var date) &&
        DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static bool AccrualInputQueryValid(Dictionary<string, string> values)
    {
        if (!values.TryGetValue("businessDate", out var dateText) ||
            !DateOnly.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
            date == default ||
            values.GetValueOrDefault("sourceEventIds", "").Length > 3699)
            return false;
        var csv = values.GetValueOrDefault("sourceEventIds", "");
        if (Uri.EscapeDataString(csv).Length > 3897) return false;
        if (csv.Length == 0) return true;
        var ids = csv.Split(',');
        return ids.Length <= 100 && ids.All(text => Guid.TryParseExact(text, "D", out var id) && id != Guid.Empty) &&
            ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() == ids.Length;
    }

    private static bool PeriodReadinessQueryValid(Dictionary<string, string> values) =>
        values.Count == 2 && values.TryGetValue("periodStart", out var startText) &&
        values.TryGetValue("periodEnd", out var endText) &&
        DateOnly.TryParseExact(startText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) &&
        DateOnly.TryParseExact(endText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end) &&
        end >= start;

    private static bool TrySplitTarget(string target, out string path, out string rawQuery)
    {
        path = "";
        rawQuery = "";
        if (string.IsNullOrEmpty(target) || !target.StartsWith("/", StringComparison.Ordinal) ||
            target.StartsWith("//", StringComparison.Ordinal) ||
            target.Any(char.IsControl) || target.Contains('\\') || target.Contains('#'))
            return false;

        var queryStart = target.IndexOf('?');
        path = queryStart < 0 ? target : target[..queryStart];
        rawQuery = queryStart < 0 ? "" : target[(queryStart + 1)..];
        return path.Length > 0 && !path.Contains('%') && !path.Contains("//", StringComparison.Ordinal) &&
            !path.Split('/').Any(segment => segment is "." or "..");
    }

    private static bool GuidRoute(string path, string prefix, string suffix)
    {
        if (!path.StartsWith(prefix, StringComparison.Ordinal) ||
            !path.EndsWith(suffix, StringComparison.Ordinal))
            return false;
        var id = path[prefix.Length..^suffix.Length];
        return Guid.TryParseExact(id, "D", out var parsed) && parsed != Guid.Empty;
    }

    private static string Join(params (string Key, string Value)[] parameters) =>
        string.Join('&', parameters.Select(item => $"{item.Key}={Uri.EscapeDataString(item.Value)}"));
}

internal static class PortalStringExtensions
{
    public static bool ContainsAny(this string value, string characters) =>
        value.Any(characters.Contains);
}
