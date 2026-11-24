using System.Net;
using System.Text.Encodings.Web;
using DFrame;
using DFrame.Controller;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Features;

namespace CoreBanking.LoadTests.Controller;

internal sealed class DFrameDispatch(DFrameControllerExecutionEngine engine) : ILoadTestDispatch
{
    public bool IsRunning => engine.IsRunning;
    public int ConnectedWorkers => engine.CurrentConnectingCount;
    public bool HasWorkload(string name) => engine.WorkloadInfos.Any(workload => workload.Name == name);
    public bool Start(BoundedRun run) => engine.StartWorkerFlow(CommandMode.Request, run.Workload, run.Concurrency,
        run.Requests, run.Workers, run.Parameters);
}

// DFrame builds and runs the web host itself. This ASP.NET startup filter adds one route
// without replacing DFrame's Blazor, static asset or gRPC pipeline.
internal sealed class LoadTestLaunchPage : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (context, proceed) =>
        {
            var request = context.Request;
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
                        form["requests"].ToString(), form["concurrency"].ToString(), form["workers"].ToString(),
                        form["amount"].ToString()), context.RequestAborted);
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

    private static Task Render(HttpContext context, AntiforgeryTokenSet csrf, LoadTestLaunchSettings settings,
        ILoadTestDispatch dispatcher, string ticket, LaunchResult? result)
    {
        var html = HtmlEncoder.Default;
        var notice = result is null ? "" : $"<p role=\"status\"><strong>{html.Encode(result.Message)}</strong></p>";
        context.Response.StatusCode = result?.StatusCode ?? 200;
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Append("Content-Security-Policy",
            "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'");
        context.Response.Headers.Append("Referrer-Policy", "same-origin");
        return context.Response.WriteAsync($$"""
            <!doctype html>
            <html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Core Banking load tests</title>
            <style>
              body { font: 1rem system-ui; max-width: 46rem; margin: 3rem auto; padding: 0 1rem; color-scheme: light dark; }
              label { display: block; margin: 1rem 0; } input, select, button { font: inherit; }
            </style>
            <main>
              <h1>Core Banking load tests</h1>
              <p>Request mode · {{html.Encode(settings.Tenant)}} · {{dispatcher.ConnectedWorkers}} connected worker(s) · {{(dispatcher.IsRunning ? "Run active" : "Idle")}}</p>
              {{notice}}
              <form action="/launch" method="post">
                <input type="hidden" name="{{html.Encode(csrf.FormFieldName)}}" value="{{html.Encode(csrf.RequestToken!)}}">
                <input type="hidden" name="ticket" value="{{html.Encode(ticket)}}">
                <label>Workload <select name="workload"><option value="deposit">Deposit to Finance</option><option value="eod">EOD audit job</option></select></label>
                <label>Total requests <input name="requests" type="number" min="1" max="10000" value="10" required></label>
                <label>Concurrency per worker <input name="concurrency" type="number" min="1" max="32" value="1" required></label>
                <label>Worker limit <input name="workers" type="number" min="1" max="{{settings.WorkerCount}}" value="{{settings.WorkerCount}}" required></label>
                <label>Deposit amount (USD, ignored for EOD) <input name="amount" type="number" min="0.01" max="1000" step="0.01" value="1.00"></label>
                <p>Deposits use the account pool and business date prepared by this Aspire launch.</p>
                <button type="submit">Start bounded run</button>
              </form>
              <p><a href="/">Observe in DFrame</a> (do not use native Execute) · <a href="/launch">Reload launcher status</a></p>
            </main></html>
            """, context.RequestAborted);
    }
}
