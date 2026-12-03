using System.Net;
using System.Text.Encodings.Web;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Features;

namespace CoreBanking.LoadTests.Controller;

internal sealed class LoadTestLaunchPage : IStartupFilter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (context, proceed) =>
        {
            var request = context.Request;
            if (request.Path.Value is "/internal/claim" or "/internal/complete")
            {
                await HandleK6Control(context);
                return;
            }
            if (request.Path != "/launch")
            {
                await proceed(context);
                return;
            }

            if (context.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address) ||
                request.Host.Host is not ("localhost" or "127.0.0.1" or "[::1]" or "::1") ||
                (request.Host.Port ?? 80) != context.Connection.LocalPort || !HttpProtocol.IsHttp11(request.Protocol))
            {
                context.Response.StatusCode = 403;
                return;
            }

            var services = context.RequestServices;
            var antiforgery = services.GetRequiredService<IAntiforgery>();
            var launcher = services.GetRequiredService<LoadTestLauncher>();
            var settings = services.GetRequiredService<LoadTestLaunchSettings>();
            var dispatcher = services.GetRequiredService<ILoadTestDispatch>();
            LaunchResult? result = null;
            if (HttpMethods.IsPost(request.Method))
            {
                var origin = $"{request.Scheme}://{request.Host}";
                if (!string.Equals(request.Headers.Origin, origin, StringComparison.OrdinalIgnoreCase) ||
                    request.Headers["Sec-Fetch-Site"] == "cross-site")
                {
                    context.Response.StatusCode = 403;
                    return;
                }
                if (request.ContentLength is not (>= 1 and <= 4096) ||
                    !string.Equals(request.ContentType, "application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
                {
                    context.Response.StatusCode = 400;
                    return;
                }
                context.Features.Set<IFormFeature>(new FormFeature(request, new FormOptions
                {
                    ValueCountLimit = 12, KeyLengthLimit = 64, ValueLengthLimit = 1024
                }));
                try
                {
                    await antiforgery.ValidateRequestAsync(context);
                    var form = await request.ReadFormAsync(context.RequestAborted);
                    result = await launcher.StartAsync(new(form["ticket"].ToString(), form["workload"].ToString(),
                        form["requests"].ToString(), form["concurrency"].ToString(), form["amount"].ToString()),
                        context.RequestAborted);
                }
                catch (AntiforgeryValidationException)
                {
                    result = new(400, "The launch form could not be verified. Reload the page and try again.");
                }
                catch (InvalidDataException)
                {
                    result = new(400, "Invalid launch form. Reload the page and try again.");
                }
            }
            else if (!HttpMethods.IsGet(request.Method))
            {
                context.Response.StatusCode = 405;
                context.Response.Headers.Allow = "GET, POST";
                return;
            }

            await Render(context, antiforgery.GetAndStoreTokens(context), settings, dispatcher, launcher.Ticket, result);
        });
        next(app);
    };

    private static async Task HandleK6Control(HttpContext context)
    {
        var request = context.Request;
        var settings = context.RequestServices.GetRequiredService<LoadTestLaunchSettings>();
        var dispatcher = context.RequestServices.GetRequiredService<ILoadTestDispatch>();
        if (!Authorized(request, settings.ControlKey))
        {
            context.Response.StatusCode = 404;
            return;
        }

        if (request.Path == "/internal/claim" && HttpMethods.IsPost(request.Method))
        {
            context.Response.Headers.CacheControl = "no-store";
            try
            {
                var work = dispatcher.Claim();
                if (work is null)
                {
                    context.Response.StatusCode = StatusCodes.Status204NoContent;
                    return;
                }
                context.Response.ContentType = "application/json";
                await JsonSerializer.SerializeAsync(context.Response.Body, work, JsonOptions,
                    request.HttpContext.RequestAborted);
            }
            catch (Exception)
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsync("Local token preflight failed; no operation was dispatched.",
                    request.HttpContext.RequestAborted);
            }
            return;
        }

        if (request.Path == "/internal/complete" && HttpMethods.IsPost(request.Method))
        {
            if (request.ContentLength is not (>= 1 and <= 8192) ||
                !string.Equals(request.ContentType, "application/json", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            K6Completion? completion;
            try
            {
                completion = await request.ReadFromJsonAsync<K6Completion>(cancellationToken: request.HttpContext.RequestAborted);
            }
            catch (JsonException)
            {
                completion = null;
            }
            if (completion is null || !ValidCompletion(completion))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            context.Response.StatusCode = dispatcher.Complete(completion)
                ? StatusCodes.Status202Accepted
                : StatusCodes.Status409Conflict;
            return;
        }

        context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
        context.Response.Headers.Allow = "POST";
    }

    private static bool Authorized(HttpRequest request, string key)
    {
        var supplied = request.Headers["X-K6-Control-Key"].ToString();
        if (supplied.Length is < 32 or > 128 || supplied.Length != key.Length) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), Encoding.UTF8.GetBytes(key));
    }

    private static bool ValidCompletion(K6Completion completion) =>
        Guid.TryParseExact(completion.ExecutionId, "N", out _) &&
        Guid.TryParseExact(completion.OperationId, "N", out _) &&
        completion.Workload is "deposit" or "eod" &&
        completion.Tenant is "demobank" or "harborcu" &&
        completion.IdempotencyKey.StartsWith("load-v1:k6:", StringComparison.Ordinal) &&
        completion.IdempotencyKey.Length <= 80 &&
        (completion.EntityId is null || completion.EntityId.Length <= 64) &&
        (completion.AccountId is null || completion.AccountId.Length <= 64) &&
        (completion.DetailCode is null || completion.DetailCode.Length <= 64) &&
        completion.Stages is { Length: <= 5 } &&
        completion.Stages.All(stage => stage.Name is "submitted" or "accepted" or "business_committed" or
            "read_visible" or "audit_persisted" or "rejected" or "missing" or "cancelled");

    private static Task Render(HttpContext context, AntiforgeryTokenSet csrf, LoadTestLaunchSettings settings,
        ILoadTestDispatch dispatcher, string ticket, LaunchResult? result)
    {
        var html = HtmlEncoder.Default;
        var notice = result is null ? "" : $"<p role=\"status\"><strong>{html.Encode(result.Message)}</strong></p>";
        var progress = dispatcher.Progress;
        var runStatus = dispatcher.IsRunning
            ? $"{progress.Completed}/{progress.Requested} operations completed; {progress.Failed} failed"
            : progress.Requested == 0 ? "Idle" :
                $"Last run: {progress.Completed}/{progress.Requested} operations completed; {progress.Failed} failed";
        context.Response.StatusCode = result?.StatusCode ?? 200;
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Append("Content-Security-Policy",
            "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'");
        context.Response.Headers.Append("Referrer-Policy", "same-origin");
        return context.Response.WriteAsync($$"""
            <!doctype html>
            <html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Core Banking k6 load tests</title>
            <style>
              body { font: 1rem system-ui; max-width: 46rem; margin: 3rem auto; padding: 0 1rem; color-scheme: light dark; }
              label { display: block; margin: 1rem 0; } input, select, button { font: inherit; }
            </style>
            <main>
              <h1>Core Banking k6 load tests</h1>
              <p>Bounded closed-loop run · {{html.Encode(settings.Tenant)}} · {{(dispatcher.ConnectedWorkers == 1 ? "k6 runner ready" : "k6 runner waiting")}} · {{html.Encode(runStatus)}}</p>
              {{notice}}
              <form action="/launch" method="post">
                <input type="hidden" name="{{html.Encode(csrf.FormFieldName)}}" value="{{html.Encode(csrf.RequestToken!)}}">
                <input type="hidden" name="ticket" value="{{html.Encode(ticket)}}">
                <label>Workload <select name="workload"><option value="deposit">Deposit to Finance</option><option value="eod">EOD audit job</option></select></label>
                <label>Total requests <input name="requests" type="number" min="1" max="10000" value="10" required></label>
                <label>Concurrency <input name="concurrency" type="number" min="1" max="32" value="1" required></label>
                <label>Deposit amount (USD, ignored for EOD) <input name="amount" type="number" min="0.01" max="1000" step="0.01" value="1.00"></label>
                <p>Deposits use the account pool and business date prepared by this Aspire launch.</p>
                <button type="submit">Start bounded run</button>
              </form>
              <p><a href="http://localhost:5665">Observe in K6 dashboard</a> · <a href="/launch">Reload launcher status</a></p>
            </main></html>
            """, context.RequestAborted);
    }
}
