using CoreBanking.AppHost;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CoreBanking.Tests;

public sealed class LoadTestingPreparationTests
{
    static readonly string Root = Path.GetFullPath("preparation-test-root");
    static readonly string PrivateTokens = Path.GetFullPath("private-test-user/tokens.json");

    static LoadTestingPreparationOptions Options(params (string Key, string? Value)[] values) =>
        LoadTestingPreparationOptions.FromConfiguration(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["LoadTesting:TokenFilePath"] = PrivateTokens })
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>("LoadTesting:" + v.Key, v.Value)))
            .Build(), Root);

    [Fact]
    public void DefaultsUseAProfileSizedPoolAndSmokeProfile()
    {
        var options = Options();
        var nextLaunch = Options();
        Assert.Equal("demobank", options.Tenant);
        Assert.Equal(4, options.Accounts);
        Assert.Equal("deposit", options.Workload);
        Assert.Equal("smoke", options.Profile);
        Assert.Equal("1.25", options.Amount);
        Assert.Matches(@"\Alaunch-[a-f0-9]{24}\z", options.SeedSet);
        Assert.NotEqual(options.SeedSet, nextLaunch.SeedSet);
        Assert.Equal(120, options.WaitTimeout);
        Assert.Null(options.BusinessDate);
        Assert.Equal(options.SeedArguments(), options.SeedArguments());
        Assert.Contains(options.SeedSet, options.SeedArguments());
        Assert.DoesNotContain("--business-date", options.SeedArguments());
    }

    [Fact]
    public void CommandsShareThePrivateTokenFileAndSelectedDefinitionWithoutSecrets()
    {
        var options = Options(("Tenant", "harborcu"), ("SeedAccounts", "3"), ("SeedSet", "local02"),
            ("BusinessDate", "2026-01-02"), ("SeedWaitTimeoutSeconds", "12"),
            ("TellerPassword", "never-an-argument"), ("OperationsPassword", "also-never-an-argument"));
        Assert.Equal("local02", options.SeedSet);
        Assert.Matches(@"\A[a-z0-9][a-z0-9-]{0,31}\z", options.SeedSet);
        Assert.Equal("local02", Options(("SeedSet", "local02")).SeedSet);
        Assert.Equal(new[] { "run", "--file", "scripts/load-testing/refresh_tokens.cs", "--", "harborcu", "--non-interactive",
            "--token-file", PrivateTokens, "--minimum-lifetime-seconds", "5" }, options.RefreshArguments());
        Assert.Equal(960, LoadTestingPreparationOptions.MinimumRunTokenLifetimeSeconds);
        Assert.Equal(900, LoadTestingPreparationOptions.SteppedDurationSeconds);
        Assert.Equal(new[] { "run", "--file", "scripts/load-testing/seed.cs", "--", "harborcu",
            "--accounts", "3", "--seed-set", "local02", "--wait-timeout", "12", "--token-file", PrivateTokens,
            "--business-date", "2026-01-02" }, options.SeedArguments());
    }

    [Theory]
    [InlineData("Tenant", "unknown")]
    [InlineData("Tenant", "")]
    [InlineData("SeedAccounts", "0")]
    [InlineData("SeedAccounts", "101")]
    [InlineData("SeedAccounts", "oops")]
    [InlineData("Workload", "unknown")]
    [InlineData("Profile", "long")]
    [InlineData("Amount", "0")]
    [InlineData("Amount", "1.001")]
    [InlineData("Amount", "1001")]
    [InlineData("SeedWaitTimeoutSeconds", "0")]
    [InlineData("SeedWaitTimeoutSeconds", "601")]
    [InlineData("SeedWaitTimeoutSeconds", "invalid")]
    [InlineData("SeedSet", "")]
    [InlineData("SeedSet", "../default")]
    [InlineData("SeedSet", "Uppercase")]
    [InlineData("SeedSet", "abcdefghijklmnopqrstuvwxyz0123456")]
    [InlineData("BusinessDate", "0001-01-01")]
    [InlineData("BusinessDate", "9999-12-31")]
    [InlineData("BusinessDate", "2026-02-30")]
    [InlineData("BusinessDate", "2026-1-2")]
    [InlineData("TokenFilePath", "relative.json")]
    public void InvalidConfigurationFailsBeforeStartingPreparation(string key, string value)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Options((key, value)));
        Assert.Contains("LoadTesting:", error.Message);
    }

    [Fact]
    public void RepoTokenPathsAreRejectedButSiblingPrivatePathsAreAllowed()
    {
        Assert.Throws<InvalidOperationException>(() => Options(("TokenFilePath", Path.Combine(Root, "artifacts/tokens.json"))));
        var sibling = Root + "-private/tokens.json";
        Assert.Equal(sibling, Options(("TokenFilePath", sibling)).TokenFilePath);
    }

    [Fact]
    public void SteppedDepositRequiresOneAccountPerPeakVu()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Options(("Profile", "stepped"), ("Workload", "deposit"), ("SeedAccounts", "99")));
        Assert.Contains("SeedAccounts=100", error.Message);
        Assert.Equal(99, Options(("Profile", "stepped"), ("Workload", "eod"), ("SeedAccounts", "99")).Accounts);
        Assert.Equal(100, Options(("Profile", "stepped")).Accounts);
    }

    [Theory]
    [InlineData("demobank", "teller", "teller1")]
    [InlineData("harborcu", "ops", "ops2")]
    public void DisposableFixtureCredentialsAreReadWithoutIntroducingAnotherPasswordSource(string tenant, string role, string username)
    {
        var fixture = System.Text.Json.JsonSerializer.Serialize(new
        {
            realm = tenant, enabled = true,
            users = new[] { new { username, enabled = true, realmRoles = new[] { role },
                credentials = new[] { new { type = "password", value = "synthetic-only-password", temporary = false } } } }
        });
        Assert.Equal("synthetic-only-password", LoadTestingFixtureCredentials.ParsePassword(fixture, tenant, role));
        var error = Assert.Throws<InvalidOperationException>(() =>
            LoadTestingFixtureCredentials.ParsePassword(fixture.Replace("\"temporary\":false", "\"temporary\":true"), tenant, role));
        Assert.DoesNotContain("synthetic-only-password", error.ToString());
        Assert.Throws<InvalidOperationException>(() => LoadTestingFixtureCredentials.ParsePassword(fixture, "foreign", role));
        Assert.Throws<InvalidOperationException>(() => LoadTestingFixtureCredentials.ParsePassword(fixture, tenant, "customer"));
        Assert.Throws<InvalidOperationException>(() =>
            LoadTestingFixtureCredentials.ParsePassword(fixture.Replace("\"enabled\":true", "\"enabled\":false"), tenant, role));
    }
}
