using System.Text.Json;
using System.Net.Http.Json;
using Alba;
using CoreBanking.Finance.Contracts;
using CoreBanking.Finance.Contracts.V1;
using CoreBanking.Finance.Service;
using CoreBanking.Accruals.Service.Features;
using CoreBanking.Accruals.Contracts;
using CoreBanking.Accruals.Contracts.V1;
using CoreBanking.Processes;
using Marten;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wolverine;
using Wolverine.Marten;
using Xunit;

namespace CoreBanking.Tests;

public sealed class ProcessSlice7Tests(ProcessSlice7Fixture fixture) : IClassFixture<ProcessSlice7Fixture>
{
    private static readonly DateOnly Start = new(2026, 10, 1), End = new(2026, 10, 31);
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static string Eod(string tenant, Guid correlation) => JsonSerializer.Serialize(new { tenantId = tenant, correlationId = correlation });
    private static string Close(string tenant, Guid correlation, Guid id) => JsonSerializer.Serialize(
        new CloseAccountingPeriodV1(tenant, correlation, id, Start, End), new JsonSerializerOptions(JsonSerializerDefaults.Web));
    private static string Issue(string tenant, Guid correlation, Guid id) => JsonSerializer.Serialize(
        new IssueStatementV1(tenant, correlation, id, Guid.NewGuid(), Guid.NewGuid(), 1, Start, End), new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static async Task<JsonElement> Post(IAlbaHost host, string path, string body, string role = "ops",
        string tenant = "demobank", string? key = "stable", int status = 202, string? actor = null)
    {
        var response = await host.Scenario(s =>
        {
            s.Post.Text(body).ToUrl(path);
            s.ConfigureHttpContext(http => http.Request.ContentType = "application/json");
            s.WithRequestHeader("test-role", role); s.WithRequestHeader("test-tenant", tenant);
            if (actor is not null) s.WithRequestHeader("test-actor", actor);
            if (key is not null) s.WithRequestHeader("Idempotency-Key", key);
            s.StatusCodeShouldBe(status);
        });
        return status is 202 or 400 or 409 ? await response.ReadAsJsonAsync<JsonElement>() : default;
    }

    [Theory]
    [InlineData("ops", 202)]
    [InlineData("teller", 403)]
    [InlineData("auditor", 403)]
    [InlineData("customer-service", 403)]
    [InlineData("customer", 403)]
    [InlineData("accounts-service", 403)]
    [InlineData("finance-jobs", 403)]
    public async Task Direct_process_endpoints_enforce_all_roles_in_both_tenants(string role, int status)
    {
        foreach (var tenant in new[] { "demobank", "harborcu" })
        {
            var correlation = Guid.NewGuid(); var id = Guid.NewGuid();
            foreach (var (host, path, body) in Requests(tenant, correlation, id))
                await Post(host, path, body, role, tenant, Guid.NewGuid().ToString("D"), status);
            await fixture.Finance.Scenario(s =>
            {
                s.Get.Url($"/api/ops/eod/{Guid.NewGuid():D}");
                s.WithRequestHeader("test-role", role); s.WithRequestHeader("test-tenant", tenant);
                s.StatusCodeShouldBe(role == "ops" ? 404 : 403);
            });
        }
    }

    private (IAlbaHost Host, string Path, string Body)[] Requests(string tenant, Guid correlation, Guid id) =>
    [
        (fixture.Finance, "/api/ops/eod", Eod(tenant, correlation)),
        (fixture.Finance, "/api/finance/periods/close", Close(tenant, correlation, id)),
        (fixture.Finance, "/api/finance/statements", Issue(tenant, correlation, id)),
        (fixture.Accruals, $"/api/tenants/{tenant}/accruals/daily",
            JsonSerializer.Serialize(new { businessDate = End, timeZoneId = "America/New_York",
                runKey = $"{tenant}:{End:yyyy-MM-dd}:Daily:calc-v1", calculationVersion = 1, correlationId = correlation })),
        (fixture.Accruals, $"/api/dev/tenants/{tenant}/accruals/month-end",
            JsonSerializer.Serialize(new { businessDate = End, correlationId = correlation }))
    ];

    [Fact]
    public async Task Actual_HTTP_concurrent_first_admission_exact_replay_and_changed_correlation_conflict_publish_once()
    {
        foreach (var (host, path, body) in Requests("demobank", Guid.NewGuid(), Guid.NewGuid()))
        {
            var key = Guid.NewGuid().ToString("D");
            var accepted = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Post(host, path, body, key: key)));
            Assert.All(accepted, result => Assert.Equal(accepted[0].GetRawText(), result.GetRawText()));
            Assert.DoesNotContain("complete", accepted[0].GetRawText(), StringComparison.OrdinalIgnoreCase);
            var changed = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(body)!;
            changed["correlationId"] = JsonSerializer.SerializeToElement(Guid.NewGuid());
            await Post(host, path, JsonSerializer.Serialize(changed), key: key, status: 409);
            using var read = host.DocumentStore().QuerySession("demobank");
            var receipt = Assert.Single(await read.Query<ProcessAdmissionReceipt>().Where(r => r.Key == key).ToListAsync(Token));
            Assert.Equal(accepted[0].GetRawText(), receipt.AcceptedJson);
            var (context, fact) = path.Contains("accruals", StringComparison.Ordinal)
                ? ("accruals", JsonDocument.Parse(body).RootElement.GetProperty("correlationId").GetString()!)
                : ("finance", path == "/api/ops/eod" ? accepted[0].GetProperty("jobId").GetString()! :
                    JsonDocument.Parse(body).RootElement.GetProperty("correlationId").GetString()!);
            var type = path switch
            {
                "/api/ops/eod" => "EndOfDayRunRequested",
                "/api/finance/periods/close" => "CloseAccountingPeriodV1",
                "/api/finance/statements" => "IssueStatementV1",
                _ => path.EndsWith("daily", StringComparison.Ordinal) ? "StartDailyAccrual" : "RunPeriodCapitalization"
            };
            Assert.Equal(1, await fixture.PublicationCountAsync(context, "demobank", fact, type));
        }
    }

    [Fact]
    public async Task Tenant_actor_and_operation_scopes_are_independent_and_new_host_replays_original_Eod_job()
    {
        var key = Guid.NewGuid().ToString("D");
        var correlation = Guid.NewGuid();
        var body = Eod("demobank", correlation);
        var first = await Post(fixture.Finance, "/api/ops/eod", body, key: key);
        var job = first.GetProperty("jobId").GetGuid();
        var actor = await Post(fixture.Finance, "/api/ops/eod", body, key: key, actor: "another-ops");
        Assert.NotEqual(job, actor.GetProperty("jobId").GetGuid());
        var bank = await Post(fixture.Finance, "/api/ops/eod", Eod("harborcu", correlation), tenant: "harborcu", key: key);
        Assert.NotEqual(job, bank.GetProperty("jobId").GetGuid());
        await Post(fixture.Finance, "/api/finance/periods/close", Close("demobank", correlation, Guid.NewGuid()), key: key);
        await fixture.RestartFinanceAsync();
        var retry = await Post(fixture.Finance, "/api/ops/eod", body, key: key);
        Assert.Equal(first.GetRawText(), retry.GetRawText());
        Assert.Equal(1, await fixture.PublicationCountAsync("finance", "demobank", job.ToString("D")));
    }

    [Fact]
    public async Task All_processes_retain_accepted_semantic_ids_across_host_restarts_and_reject_changed_facts()
    {
        var submissions = new List<(string Path, string Body, string Key, string Accepted)>();
        foreach (var (host, path, body) in Requests("demobank", Guid.NewGuid(), Guid.NewGuid()))
        {
            var key = Guid.NewGuid().ToString("D");
            var accepted = await Post(host, path, body, key: key);
            submissions.Add((path, body, key, accepted.GetRawText()));
            if (path.EndsWith("month-end", StringComparison.Ordinal))
            {
                var root = PeriodCapitalizationIdentity.RootRunKey("demobank", End, PeriodCapitalizationIdentity.CalculationVersion);
                Assert.Equal(root, accepted.GetProperty("runKey").GetString());
                Assert.Equal(PeriodCapitalizationIdentity.PeriodId(root), accepted.GetProperty("periodId").GetGuid());
            }

            if (path == "/api/ops/eod") continue;
            var facts = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(body)!;
            if (path.EndsWith("daily", StringComparison.Ordinal))
            {
                facts["businessDate"] = JsonSerializer.SerializeToElement(End.AddDays(-1));
                facts["runKey"] = JsonSerializer.SerializeToElement($"demobank:{End.AddDays(-1):yyyy-MM-dd}:Daily:calc-v1");
            }
            else if (path.EndsWith("month-end", StringComparison.Ordinal))
                facts["businessDate"] = JsonSerializer.SerializeToElement(new DateOnly(2026, 9, 30));
            else
                facts[path.EndsWith("close", StringComparison.Ordinal) ? "periodId" : "statementId"] =
                    JsonSerializer.SerializeToElement(Guid.NewGuid());
            await Post(host, path, JsonSerializer.Serialize(facts), key: key, status: 409);
        }
        await fixture.RestartFinanceAsync();
        await fixture.RestartAccrualsAsync();
        foreach (var (path, body, key, accepted) in submissions)
        {
            var host = path.Contains("accruals", StringComparison.Ordinal) ? fixture.Accruals : fixture.Finance;
            Assert.Equal(accepted, (await Post(host, path, body, key: key)).GetRawText());
        }
    }

    [Fact]
    public async Task Every_operation_scopes_same_keys_to_tenant_and_authenticated_actor()
    {
        var key = Guid.NewGuid().ToString("D");
        foreach (var (host, path, body) in Requests("demobank", Guid.NewGuid(), Guid.NewGuid()))
        {
            await Post(host, path, body, key: key);
            await Post(host, path, body, key: key, actor: "separate-operator");
        }
        foreach (var (host, path, body) in Requests("harborcu", Guid.NewGuid(), Guid.NewGuid()))
            await Post(host, path, body, key: key, tenant: "harborcu");
        foreach (var (host, count) in new[] { (fixture.Finance, 6), (fixture.Accruals, 4) })
        {
            using var read = host.DocumentStore().QuerySession("demobank");
            Assert.Equal(count, await read.Query<ProcessAdmissionReceipt>().Where(r => r.Key == key).CountAsync(Token));
        }
        foreach (var (host, count) in new[] { (fixture.Finance, 3), (fixture.Accruals, 2) })
        {
            using var read = host.DocumentStore().QuerySession("harborcu");
            Assert.Equal(count, await read.Query<ProcessAdmissionReceipt>().Where(r => r.Key == key).CountAsync(Token));
        }
    }

    [Fact]
    public async Task Racing_different_semantic_bodies_under_one_key_admits_one_and_synchronously_conflicts_the_other()
    {
        using var client = fixture.Finance.Server.CreateClient();
        var key = Guid.NewGuid().ToString("D");
        var bodies = new[] { Eod("demobank", Guid.NewGuid()), Eod("demobank", Guid.NewGuid()) };
        async Task<HttpResponseMessage> Send(string body)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/ops/eod")
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
            };
            request.Headers.Add("test-role", "ops"); request.Headers.Add("Idempotency-Key", key);
            return await client.SendAsync(request, Token);
        }
        var results = await Task.WhenAll(bodies.Select(Send));
        try
        {
            Assert.Equal(new[] { 202, 409 }, results.Select(r => (int)r.StatusCode).Order().ToArray());
            var winner = Array.FindIndex(results, r => (int)r.StatusCode == 202);
            var accepted = await results[winner].Content.ReadFromJsonAsync<JsonElement>(Token);
            Assert.Equal(accepted.GetRawText(), (await Post(fixture.Finance, "/api/ops/eod", bodies[winner], key: key)).GetRawText());
            await Post(fixture.Finance, "/api/ops/eod", bodies[1 - winner], key: key, status: 409);
            Assert.Equal(1, await fixture.PublicationCountAsync("finance", "demobank", accepted.GetProperty("jobId").GetString()!));
        }
        finally { foreach (var result in results) result.Dispose(); }
    }

    [Fact]
    public async Task Failed_receipt_insert_rolls_back_outbox_and_fresh_retry_can_win()
    {
        var correlation = Guid.NewGuid(); var key = Guid.NewGuid().ToString("D");
        var body = Eod("demobank", correlation);
        await fixture.SqlAsync("finance", "demobank", $"""
            create function "{fixture.Schema}".slice7_fail_receipt() returns trigger language plpgsql as $$
            begin
                if NEW.data->>'Key' = '{key}' or NEW.data->>'key' = '{key}' then
                    raise exception 'synthetic slice7 receipt failure';
                end if;
                return NEW;
            end; $$;
            create trigger slice7_fail_receipt before insert on "{fixture.Schema}".mt_doc_processadmissionreceipt
                for each row execute function "{fixture.Schema}".slice7_fail_receipt();
            """);
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => Post(fixture.Finance, "/api/ops/eod", body, key: key));
            using var read = fixture.Finance.DocumentStore().QuerySession("demobank");
            Assert.Empty(await read.Query<ProcessAdmissionReceipt>().Where(r => r.Key == key).ToListAsync(Token));
            Assert.Equal(0, await fixture.PublicationCountAsync("finance", "demobank", correlation.ToString("D")));
        }
        finally
        {
            await fixture.SqlAsync("finance", "demobank", $"""
                drop trigger slice7_fail_receipt on "{fixture.Schema}".mt_doc_processadmissionreceipt;
                drop function "{fixture.Schema}".slice7_fail_receipt();
                """);
        }
        var accepted = await Post(fixture.Finance, "/api/ops/eod", body, key: key);
        Assert.Equal(1, await fixture.PublicationCountAsync("finance", "demobank", accepted.GetProperty("jobId").GetString()!));
    }

    [Fact]
    public async Task Direct_bad_keys_duplicate_json_identity_and_foreign_tenant_never_get_admitted()
    {
        foreach (var (host, path, body) in Requests("demobank", Guid.NewGuid(), Guid.NewGuid()))
        {
            foreach (var key in new string?[] { null, "", "one two", new string('a', 129), "é" })
                await Post(host, path, body, key: key, status: 400);
            await host.Scenario(s =>
            {
                s.Post.Text(body).ToUrl(path); s.ConfigureHttpContext(http => http.Request.ContentType = "application/json");
                s.WithRequestHeader("test-role", "ops");
                s.ConfigureHttpContext(http => http.Request.Headers.Append("Idempotency-Key", new Microsoft.Extensions.Primitives.StringValues(["one", "two"])));
                s.StatusCodeShouldBe(400);
            });
            await Post(host, path, body[..^1] + ",\"actor\":\"forged\"}", key: Guid.NewGuid().ToString("D"), status: 400);
            await Post(host, path, body, tenant: "harborcu", key: Guid.NewGuid().ToString("D"), status: 403);
        }
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task Actual_Accruals_nonDevelopment_host_has_no_month_end_route_or_flag_body_escape(string environment)
    {
        await using var host = await fixture.NonDevelopmentAccrualsAsync(environment);
        await host.Scenario(s =>
        {
            s.Post.Json(new { businessDate = End, development = true }).ToUrl("/api/dev/tenants/demobank/accruals/month-end");
            s.WithRequestHeader("test-role", "ops"); s.WithRequestHeader("Idempotency-Key", "stable");
            s.StatusCodeShouldBe(404);
        });
        var result = await TriggerMonthEndCapitalizationEndpoint.Post("demobank", new(End),
            new DefaultHttpContext(), host.Services.GetRequiredService<CoreBanking.ServiceDefaults.BankTenantRegistry>(),
            TimeProvider.System, host.Services.GetRequiredService<Microsoft.Extensions.Hosting.IHostEnvironment>(),
            null!, null!, Token);
        Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
    }

    [Fact]
    public async Task Eod_admission_then_actual_handler_and_HTTP_poll_only_record_a_start_not_pipeline_completion()
    {
        var accepted = await Post(fixture.Finance, "/api/ops/eod", Eod("demobank", Guid.NewGuid()), key: Guid.NewGuid().ToString("D"));
        var job = accepted.GetProperty("jobId").GetGuid();
        await fixture.Finance.Scenario(s =>
        {
            s.Get.Url($"/api/ops/eod/{job:D}"); s.WithRequestHeader("test-role", "ops"); s.StatusCodeShouldBe(404);
        });
        var requested = new EndOfDayRunRequested(job, "demobank", DateTimeOffset.UtcNow,
            "finance-jobs", "synthetic-service", "http://localhost:18080/realms/demobank",
            "synthetic-ops", "synthetic-ops", "http://localhost:18080/realms/demobank");
        var envelope = new Envelope(requested)
        {
            TenantId = "demobank",
            Source = "CoreBanking.Finance.Service",
            CorrelationId = Guid.NewGuid().ToString("D")
        };
        foreach (var (key, value) in new[]
        {
            ("authenticated_service_id", "finance-service"), ("actor_kind", "service"),
            ("service_actor_id", requested.ServiceActorId), ("service_subject_id", requested.ServiceSubjectId),
            ("service_issuer", requested.ServiceIssuer), ("tenant_id", "demobank"),
            ("initiator_actor", requested.InitiatorActor), ("initiator_actor_id", requested.InitiatorSubjectId),
            ("initiator_issuer", requested.InitiatorIssuer), ("publisher", "CoreBanking.Finance.Service"), ("causation_id", "synthetic-test")
        }) envelope.Headers[key] = value;
        using (var session = fixture.Finance.DocumentStore().LightweightSession("demobank"))
        {
            var start = await EndOfDayRunHandler.Handle(requested, envelope, session,
                fixture.Finance.Services.GetRequiredService<CoreBanking.ServiceDefaults.BankTenantRegistry>(),
                new CoreBanking.ServiceDefaults.DevelopmentFaultSwitch(false),
                Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, Token);
            Assert.NotNull(start); start.Execute(session);
            await session.SaveChangesAsync(Token);
        }
        var response = await fixture.Finance.Scenario(s =>
        {
            s.Get.Url($"/api/ops/eod/{job:D}"); s.WithRequestHeader("test-role", "ops"); s.StatusCodeShouldBeOk();
        });
        var observed = await response.ReadAsJsonAsync<JsonElement>();
        Assert.Equal(job, observed.GetProperty("jobId").GetGuid());
        Assert.False(observed.TryGetProperty("completed", out _));
        using var read = fixture.Finance.DocumentStore().QuerySession("demobank");
        Assert.IsType<EndOfDayRunStarted>(Assert.Single(await read.Events.FetchStreamAsync(job, token: Token)).Data);
    }
}
