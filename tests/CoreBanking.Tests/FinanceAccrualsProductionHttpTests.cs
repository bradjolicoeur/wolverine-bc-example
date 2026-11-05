using Alba;
using CoreBanking.Accruals.Contracts.V1;
using CoreBanking.Accruals.Service.Features;
using CoreBanking.Finance.Contracts.V1;
using CoreBanking.Finance.Service.Features;
using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wolverine;
using Wolverine.Tracking;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class FinanceAccrualsProductionHttpTests(
    AspireFixture fixture,
    FinanceAccrualsProductionHttpFixture contexts) : IClassFixture<FinanceAccrualsProductionHttpFixture>
{
    private IdentityProbe Identity => new(fixture);

    [Fact]
    public async Task ProductionHostsStartReadyAndExposeOnlyTheirDefinedFinanceAndAccrualRoutes()
    {
        Assert.Contains(contexts.Finance.Services.GetServices<IHostedService>(),
            service => service.GetType().Name == "ResourceSetupHostService");
        Assert.Contains(contexts.Finance.Services.GetServices<IHostedService>(),
            service => service.GetType().Name == "MartenActivator");
        Assert.Contains(contexts.Accruals.Services.GetServices<IHostedService>(),
            service => service.GetType().Name == "BankRealmReadiness");
        await GetAsync(contexts.Finance, "/health", null, 200);
        await GetAsync(contexts.Accruals, "/health", null, 200);

        var financeRoutes = Routes(contexts.Finance);
        foreach (var route in new[]
        {
            "/api/finance/trial-balance",
            "/api/finance/periods/{periodId:guid}",
            "/api/finance/periods/{periodId:guid}/readiness",
            "/api/finance/accounts/{accountId:guid}/statements",
            "/api/finance/accounts/{accountId:guid}/statements/{statementId:guid}",
            "/api/finance/periods/close",
            "/api/finance/statements",
            "/api/finance/statements/reissue"
        })
            Assert.Contains(route, financeRoutes);
        var accrualRoutes = Routes(contexts.Accruals);
        Assert.Contains("/api/tenants/{tenantId}/accruals/daily", accrualRoutes);
        Assert.Contains("/api/tenants/{tenantId}/accruals/accounts/{accountId:guid}/input-status", accrualRoutes);
        Assert.Contains("/api/dev/tenants/{tenantId}/accruals/month-end", accrualRoutes);
        Assert.DoesNotContain("/api/tenants/{tenantId}/accruals/month-end", accrualRoutes);
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task FinanceReadRoutesReturnPersistedBankScopedProjectionPeriodAndStatementState(string tenant)
    {
        var auditor = await Identity.TokenAsync(tenant, "auditor");
        var otherTenant = OtherBank(tenant);
        var otherAuditor = await Identity.TokenAsync(otherTenant, "auditor");

        await contexts.AssertNoWritesAsync(async () =>
        {
            var balance = await GetAsync(contexts.Finance, "/api/finance/trial-balance", auditor, 200);
            var trialBalance = await balance.ReadAsJsonAsync<GetTrialBalanceResponse>();
            Assert.NotNull(trialBalance);
            Assert.Equal(tenant, trialBalance.TenantId);
            Assert.True(trialBalance.IsCurrent);
            Assert.True(trialBalance.ProjectionPosition >= trialBalance.ProjectionTargetPosition);
            Assert.Contains(trialBalance.Lines, line =>
                line.Currency == FinanceAccrualsProductionHttpFixture.Currency(tenant) &&
                line.Account == "synthetic-cash" && line.Balance == 73m);
            Assert.Equal(tenant, balance.Context.User.FindFirst(BankTenantRegistry.CanonicalTenantClaim)?.Value);

            var periodPath = $"/api/finance/periods/{FinanceAccrualsProductionHttpFixture.PeriodId(tenant):D}";
            var period = await GetAsync(contexts.Finance, periodPath, auditor, 200);
            var closed = await period.ReadAsJsonAsync<GetAccountingPeriodResponse>();
            Assert.NotNull(closed);
            Assert.Equal(tenant, closed.TenantId);
            Assert.Equal(FinanceAccrualsProductionHttpFixture.PeriodId(tenant), closed.PeriodId);
            Assert.Equal(FinanceAccrualsProductionHttpFixture.PeriodStart, closed.PeriodStart);
            Assert.Equal(FinanceAccrualsProductionHttpFixture.PeriodEnd, closed.PeriodEnd);
            Assert.True(closed.EventWatermark > 0);
            Assert.True(closed.TrialBalanceWatermark > 0);

            var accountId = FinanceAccrualsProductionHttpFixture.AccountId(tenant);
            var statementId = FinanceAccrualsProductionHttpFixture.StatementId(tenant);
            var statement = await GetAsync(contexts.Finance,
                $"/api/finance/accounts/{accountId:D}/statements/{statementId:D}", auditor, 200);
            var issued = await statement.ReadAsJsonAsync<GetStatementResponse>();
            Assert.NotNull(issued);
            Assert.Equal(tenant, issued.TenantId);
            Assert.Equal(accountId, issued.AccountId);
            Assert.Equal(statementId, issued.StatementId);
            Assert.Equal(1, issued.CurrentRevision);
            Assert.True(issued.IsFresh);
            Assert.True(issued.StatementProjectionPosition >= issued.ProjectionTargetPosition);
            Assert.Equal(-73m, Assert.Single(Assert.Single(issued.Revisions).Lines).Amount);

            await GetAsync(contexts.Finance,
                $"/api/finance/accounts/{Guid.NewGuid():D}/statements/{statementId:D}", auditor, 404);
            await GetAsync(contexts.Finance,
                $"/api/finance/periods/{FinanceAccrualsProductionHttpFixture.PeriodId(otherTenant):D}", auditor, 404);
            await GetAsync(contexts.Finance,
                $"/api/finance/periods/{FinanceAccrualsProductionHttpFixture.PeriodId(tenant):D}", otherAuditor, 404);
            await GetAsync(contexts.Finance,
                $"/api/finance/accounts/{accountId:D}/statements/{statementId:D}", otherAuditor, 404);
            await GetAsync(contexts.Finance,
                $"/api/finance/periods/{Guid.NewGuid():D}", auditor, 404);
        });
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task FinancePoliciesAndValidationRejectBeforeWritingWhileControlCommandsAreOnlyQueued(string tenant)
    {
        var auditor = await Identity.TokenAsync(tenant, "auditor");
        var teller = await Identity.TokenAsync(tenant, "teller");
        var ops = await Identity.TokenAsync(tenant, "ops");
        var otherTenant = OtherBank(tenant);
        var periodId = SyntheticTestData.IdFor($"e9-production-http/{tenant}/queued-period");
        var statementId = SyntheticTestData.IdFor($"e9-production-http/{tenant}/queued-statement");
        var accountId = FinanceAccrualsProductionHttpFixture.AccountId(tenant);
        var productId = FinanceAccrualsProductionHttpFixture.ProductId(tenant);
        var close = new CloseAccountingPeriodV1(
            tenant, Guid.NewGuid(), periodId,
            FinanceAccrualsProductionHttpFixture.PeriodStart, FinanceAccrualsProductionHttpFixture.PeriodEnd);
        var issue = new IssueStatementV1(
            tenant, Guid.NewGuid(), statementId, accountId, productId, 1,
            FinanceAccrualsProductionHttpFixture.PeriodStart, FinanceAccrualsProductionHttpFixture.PeriodEnd);

        await contexts.AssertNoWritesAsync(async () =>
        {
            await GetAsync(contexts.Finance, "/api/finance/trial-balance", null, 401);
            await GetAsync(contexts.Finance, "/api/finance/trial-balance", teller, 403);
            await PostAsync(contexts.Finance, "/api/finance/periods/close", close, null, 401);
            await PostAsync(contexts.Finance, "/api/finance/periods/close", close, auditor, 403);
            await PostAsync(contexts.Finance, "/api/finance/statements", issue, teller, 403);
            await PostAsync(contexts.Finance, "/api/finance/periods/close",
                close with { TenantId = otherTenant }, ops, 403);
            await PostAsync(contexts.Finance, "/api/finance/statements",
                issue with { TenantId = otherTenant }, ops, 403);
            await PostAsync(contexts.Finance, "/api/finance/periods/close",
                close with { PeriodEnd = close.PeriodEnd.AddDays(-1) }, ops, 400);
            await PostAsync(contexts.Finance, "/api/finance/statements",
                issue with { PeriodEnd = issue.PeriodStart.AddDays(-1) }, ops, 400);
        });

        var (trackedClose, closeResult) = await TrackedPostAsync(contexts.Finance,
            "/api/finance/periods/close", close, ops);
        Assert.Equal(202, closeResult.Context.Response.StatusCode);
        var acceptedClose = await closeResult.ReadAsJsonAsync<CloseAccountingPeriodResponse>();
        Assert.NotNull(acceptedClose);
        Assert.Equal(periodId, acceptedClose.PeriodId);
        Assert.Equal("queued", acceptedClose.Status);
        AssertFinanceActor(trackedClose.Sent.SingleEnvelope<CloseAccountingPeriodV1>(), tenant, ops);

        var (trackedIssue, issueResult) = await TrackedPostAsync(contexts.Finance,
            "/api/finance/statements", issue, ops);
        Assert.Equal(202, issueResult.Context.Response.StatusCode);
        var acceptedIssue = await issueResult.ReadAsJsonAsync<IssueStatementResponse>();
        Assert.NotNull(acceptedIssue);
        Assert.Equal(statementId, acceptedIssue.StatementId);
        Assert.Equal("queued", acceptedIssue.Status);
        AssertFinanceActor(trackedIssue.Sent.SingleEnvelope<IssueStatementV1>(), tenant, ops);

        await GetAsync(contexts.Finance, $"/api/finance/periods/{periodId:D}", await Identity.TokenAsync(tenant, "auditor"), 404);
        await GetAsync(contexts.Finance,
            $"/api/finance/accounts/{accountId:D}/statements/{statementId:D}",
            await Identity.TokenAsync(tenant, "auditor"), 404);
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task AccrualDailyAndDevelopmentMonthEndTriggersValidateTenantRoleAndQueueAuditedCommands(string tenant)
    {
        var ops = await Identity.TokenAsync(tenant, "ops");
        var teller = await Identity.TokenAsync(tenant, "teller");
        var otherTenant = OtherBank(tenant);
        var dailyDate = tenant == "demobank" ? new DateOnly(2026, 10, 29) : new DateOnly(2026, 10, 30);
        var dailyKey = $"{tenant}:{dailyDate:yyyy-MM-dd}:Daily:calc-v1";
        var daily = new RunDailyAccrualRequest(dailyDate, "America/New_York", dailyKey);
        var monthEnd = new TriggerMonthEndCapitalizationRequest(FinanceAccrualsProductionHttpFixture.PeriodEnd);
        var dailyRoute = $"/api/tenants/{tenant}/accruals/daily";
        var monthEndRoute = $"/api/dev/tenants/{tenant}/accruals/month-end";

        await contexts.AssertNoWritesAsync(async () =>
        {
            await PostAsync(contexts.Accruals, dailyRoute, daily, null, 401);
            await PostAsync(contexts.Accruals, dailyRoute, daily, teller, 403);
            await PostAsync(contexts.Accruals, $"/api/tenants/{otherTenant}/accruals/daily", daily, ops, 403);
            await PostAsync(contexts.Accruals, dailyRoute,
                daily with { RunKey = "invalid-run-key" }, ops, 400);
            await PostAsync(contexts.Accruals, monthEndRoute, monthEnd, null, 401);
            await PostAsync(contexts.Accruals, monthEndRoute, monthEnd, teller, 403);
            await PostAsync(contexts.Accruals,
                $"/api/dev/tenants/{otherTenant}/accruals/month-end", monthEnd, ops, 403);
            await PostAsync(contexts.Accruals, monthEndRoute,
                monthEnd with { BusinessDate = monthEnd.BusinessDate.AddDays(-1) }, ops, 400);
        });

        var (trackedDaily, dailyResult) = await TrackedPostAsync(contexts.Accruals, dailyRoute, daily, ops);
        Assert.Equal(202, dailyResult.Context.Response.StatusCode);
        var dailyAccepted = await dailyResult.ReadAsJsonAsync<RunDailyAccrualResponse>();
        Assert.NotNull(dailyAccepted);
        Assert.Equal(dailyKey, dailyAccepted.RunKey);
        Assert.Equal("queued", dailyAccepted.Status);
        var dailyMessage = trackedDaily.Sent.SingleMessage<StartDailyAccrual>();
        Assert.Equal(tenant, dailyMessage.TenantId);
        Assert.Equal(dailyDate, dailyMessage.BusinessDate);
        Assert.Equal(dailyKey, dailyMessage.RunKey);
        var dailyEnvelope = trackedDaily.Sent.SingleEnvelope<StartDailyAccrual>();
        AssertAccrualActor(dailyEnvelope, tenant, ops);

        var (trackedMonthEnd, monthEndResult) = await TrackedPostAsync(
            contexts.Accruals, monthEndRoute, monthEnd, ops);
        Assert.Equal(202, monthEndResult.Context.Response.StatusCode);
        var monthEndAccepted = await monthEndResult.ReadAsJsonAsync<TriggerMonthEndCapitalizationResponse>();
        Assert.NotNull(monthEndAccepted);
        var expectedRunKey = PeriodCapitalizationIdentity.RootRunKey(
            tenant, FinanceAccrualsProductionHttpFixture.PeriodEnd, PeriodCapitalizationIdentity.CalculationVersion);
        Assert.Equal(expectedRunKey, monthEndAccepted.RunKey);
        Assert.Equal(PeriodCapitalizationIdentity.PeriodId(expectedRunKey), monthEndAccepted.PeriodId);
        Assert.Equal("queued", monthEndAccepted.Status);
        var monthEndMessage = trackedMonthEnd.Sent.SingleMessage<RunPeriodCapitalization>();
        Assert.Equal(tenant, monthEndMessage.TenantId);
        Assert.Equal(FinanceAccrualsProductionHttpFixture.PeriodEnd, monthEndMessage.BusinessDate);
        Assert.Equal(expectedRunKey, monthEndMessage.RunKey);
        var monthEndEnvelope = trackedMonthEnd.Sent.SingleEnvelope<RunPeriodCapitalization>();
        AssertAccrualActor(monthEndEnvelope, tenant, ops);
    }

    private static string?[] Routes(IAlbaHost host) => host.Services.GetRequiredService<EndpointDataSource>()
        .Endpoints.OfType<RouteEndpoint>().Select(endpoint => endpoint.RoutePattern.RawText).ToArray();

    private static async Task<IScenarioResult> GetAsync(
        IAlbaHost host, string path, string? token, int status) =>
        await host.Scenario(scenario =>
        {
            if (token is not null) scenario.WithRequestHeader("Authorization", $"Bearer {token}");
            scenario.Get.Url(path);
            scenario.StatusCodeShouldBe(status);
        });

    private static async Task<IScenarioResult> PostAsync(
        IAlbaHost host, string path, object body, string? token, int status) =>
        await host.Scenario(scenario =>
        {
            if (token is not null) scenario.WithRequestHeader("Authorization", $"Bearer {token}");
            scenario.WithRequestHeader("Idempotency-Key", ProcessTestKey.For(body));
            scenario.Post.Json(body).ToUrl(path);
            scenario.StatusCodeShouldBe(status);
        });

    private static async Task<(ITrackedSession Tracked, IScenarioResult Result)> TrackedPostAsync(
        IAlbaHost host, string path, object body, string token)
    {
        IScenarioResult result = null!;
        async Task Send() => result = await PostAsync(host, path, body, token, 202);
        var tracked = await host.TrackActivity()
            .Timeout(TimeSpan.FromSeconds(30))
            .ExecuteAndWaitAsync(_ => Send());
        return (tracked, result);
    }

    private static void AssertFinanceActor(Envelope envelope, string tenant, string token)
    {
        using var claims = IdentityProbe.Claims(token);
        var subject = claims.RootElement.GetProperty("sub").GetString();
        var issuer = claims.RootElement.GetProperty("iss").GetString();
        var actor = claims.RootElement.GetProperty("preferred_username").GetString();
        Assert.Equal(tenant, envelope.TenantId);
        Assert.Equal(tenant, envelope.Headers["tenant_id"]);
        Assert.Equal("human", envelope.Headers["actor_kind"]);
        Assert.Equal(actor, envelope.Headers["actor"]);
        Assert.Equal(subject, envelope.Headers["actor_id"]);
        Assert.Equal(issuer, envelope.Headers["issuer"]);
        Assert.Equal("CoreBanking.Finance.Service", envelope.Headers["publisher"]);
    }

    private static void AssertAccrualActor(Envelope envelope, string tenant, string token)
    {
        using var claims = IdentityProbe.Claims(token);
        Assert.Equal(tenant, envelope.TenantId);
        Assert.Equal(tenant, envelope.Headers["tenant_id"]);
        Assert.Equal("service", envelope.Headers["actor_kind"]);
        Assert.Equal("CoreBanking.Accruals.Service", envelope.Headers["actor"]);
        Assert.Equal("accruals-service", envelope.Headers["actor_id"]);
        Assert.Equal("rabbitmq", envelope.Headers["issuer"]);
        Assert.Equal("CoreBanking.Accruals.Service", envelope.Headers["publisher"]);
        Assert.Equal(claims.RootElement.GetProperty("preferred_username").GetString(),
            envelope.Headers["initiator_actor"]);
        Assert.Equal(claims.RootElement.GetProperty("sub").GetString(),
            envelope.Headers["initiator_actor_id"]);
        Assert.Equal(claims.RootElement.GetProperty("iss").GetString(),
            envelope.Headers["initiator_issuer"]);
    }

    private static string OtherBank(string tenant) => tenant == "demobank" ? "harborcu" : "demobank";
}
