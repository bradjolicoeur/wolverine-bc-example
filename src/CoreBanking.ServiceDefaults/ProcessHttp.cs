using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace CoreBanking.Processes;

public static class ProcessHttp
{
    public static async Task<bool> ValidateBodyAsync(HttpRequest request, string[] required, string[] optional,
        CancellationToken token, bool allowNullOptional = false)
    {
        if (!request.HasJsonContentType() || request.ContentLength > 16_384) return false;
        request.EnableBuffering(bufferThreshold: 16_384, bufferLimit: 16_384);
        try
        {
            using var document = await JsonDocument.ParseAsync(request.Body, cancellationToken: token);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return false;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
                if (!names.Add(property.Name) || (!required.Contains(property.Name) && !optional.Contains(property.Name)) ||
                    (property.Value.ValueKind == JsonValueKind.Null && !(allowNullOptional && optional.Contains(property.Name))))
                    return false;
            return required.All(names.Contains);
        }
        catch (Exception exception) when (exception is JsonException or IOException)
        {
            return false;
        }
        finally { request.Body.Position = 0; }
    }

    public static async Task ValidateServiceRequestAsync(HttpContext http, Func<Task> next,
        bool development, bool finance)
    {
        string[]? required = null;
        string[] optional = ["correlationId"];
        var path = http.Request.Path.Value ?? "";
        if (finance)
        {
            required = path switch
            {
                "/api/ops/eod" => ["tenantId"],
                "/api/finance/periods/close" => ["tenantId", "correlationId", "periodId", "periodStart", "periodEnd"],
                "/api/finance/statements" => ["tenantId", "correlationId", "statementId", "accountId", "productId",
                    "productVersion", "periodStart", "periodEnd"],
                _ => null
            };
            if (path != "/api/ops/eod") optional = ["contractVersion"];
        }
        else if (path.StartsWith("/api/tenants/", StringComparison.Ordinal) && path.EndsWith("/accruals/daily", StringComparison.Ordinal))
        {
            required = ["businessDate", "timeZoneId", "runKey"];
            optional = ["calculationVersion", "correlationId"];
        }
        else if (development && path.StartsWith("/api/dev/tenants/", StringComparison.Ordinal) &&
                 path.EndsWith("/accruals/month-end", StringComparison.Ordinal))
            required = ["businessDate"];

        if (http.Request.Method == "POST" && required is not null &&
            (http.Request.QueryString.HasValue ||
             !await ValidateBodyAsync(http.Request, required, optional, http.RequestAborted, allowNullOptional: true)))
        {
            await Results.BadRequest(new { error = "A precise typed request without query, identity or version overrides is required." })
                .ExecuteAsync(http);
            return;
        }
        await next();
    }
}
