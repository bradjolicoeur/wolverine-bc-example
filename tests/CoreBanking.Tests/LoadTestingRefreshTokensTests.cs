using System.Diagnostics;
using System.Net;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CoreBanking.DemoFixtures;
using CoreBanking.LoadTests.Controller;
using Xunit;

namespace CoreBanking.Tests;

[UnsupportedOSPlatform("windows")]
public sealed class LoadTestingRefreshTokensTests : IDisposable
{
    readonly string directory = Path.GetFullPath(Path.Combine("artifacts", "load-tests", "refresh-tests-" + Guid.NewGuid().ToString("N")));
    string Root => Path.Combine(directory, "repository");
    string TokenPath => Path.Combine(directory, "private", "tokens.json");
    readonly Dictionary<string, string?> secrets = new()
    {
        ["LOADTEST_TELLER_PASSWORD"] = "synthetic-private-teller-password",
        ["LOADTEST_OPERATIONS_PASSWORD"] = "synthetic-private-ops-password"
    };
    readonly Prompt prompt = new();
    readonly StringWriter output = new();
    readonly FakeIdentityProvider identity = new();

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        identity.Dispose();
        output.Dispose();
    }

    Task<int> Run(string tenant = "demobank", bool noninteractive = true, string? path = null, TimeSpan? timeout = null)
    {
        var args = new List<string> { tenant, "--token-file", path ?? TokenPath };
        if (noninteractive) args.Add("--non-interactive");
        return RefreshTokensProgram.RunAsync(args.ToArray(), Root, identity.Client,
            key => secrets.GetValueOrDefault(key), prompt, output, timeout);
    }

    internal static string Token(string tenant = "demobank", string role = "teller", Action<JsonObject>? change = null)
    {
        var claims = new JsonObject
        {
            ["iss"] = $"http://localhost:18080/realms/{tenant}", ["tenant_id"] = tenant,
            ["aud"] = "core-banking-api", ["sub"] = "synthetic-subject",
            ["exp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 600, ["roles"] = new JsonArray(role)
        };
        change?.Invoke(claims);
        return Encode(claims.ToJsonString());
    }

    static string Encode(string json) =>
        "synthetic." + Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".signature";
    static Dictionary<string, string> Pair() => new() { ["Teller"] = Token(), ["Operations"] = Token(role: "ops") };

    [Theory]
    [InlineData(null, 0)]
    [InlineData("expired-teller", 2)]
    [InlineData("near-expiry-operations", 2)]
    public async Task LauncherChecksBothTokensAndDispatchesOnlyAfterAUsablePair(string? stale, int expectedRequests)
    {
        LoadTestTokenFiles.Write(TokenPath, Pair(), "demobank", Root);
        var pair = Pair();
        if (stale == "expired-teller")
            pair["Teller"] = Token(change: c => c["exp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 10);
        if (stale == "near-expiry-operations")
            pair["Operations"] = Token(role: "ops", change: c => c["exp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30);
        File.WriteAllText(TokenPath, JsonSerializer.Serialize(pair));
        var dispatcher = new FakeDispatcher
        {
            OnStart = () => LoadTestTokenFiles.Read(TokenPath, "demobank", Root, LoadTestLauncher.MinimumTokenLifetimeSeconds)
        };
        var launcher = Launcher(dispatcher);
        var form = EodForm(launcher);
        var result = await launcher.StartAsync(form, TestContext.Current.CancellationToken);

        Assert.Equal(200, result.StatusCode);
        Assert.Equal(expectedRequests, identity.Requests.Count);
        var run = Assert.Single(dispatcher.Runs);
        Assert.Equal("EOD audit job (closed persistence journey)", run.Workload);
        Assert.Equal("demobank", run.Tenant);
        Assert.Null(run.AccountIds);
        Assert.NotNull(dispatcher.TokensAtDispatch);
        Assert.Equal(expectedRequests == 0 ? pair.Values.ToArray() : identity.Tokens.ToArray(), dispatcher.TokensAtDispatch.Values.ToArray());
        Assert.Equal(409, (await launcher.StartAsync(form, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Single(dispatcher.Runs);
    }

    [Theory]
    [InlineData("denied")]
    [InlineData("short-expiry")]
    public async Task FailedRefreshBlocksDispatchAndPreservesPreviousPair(string failure)
    {
        var old = Pair();
        old["Operations"] = Token(role: "ops", change: c => c["exp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30);
        LoadTestTokenFiles.Write(TokenPath, old, "demobank", Root);
        var before = File.ReadAllBytes(TokenPath);
        identity.Failure = failure;
        var dispatcher = new FakeDispatcher();
        var launcher = Launcher(dispatcher);
        var result = await launcher.StartAsync(EodForm(launcher), TestContext.Current.CancellationToken);

        Assert.Equal(503, result.StatusCode);
        Assert.Contains("Token preflight failed. No run started.", result.Message);
        Assert.DoesNotContain("private-response-value", result.Message);
        Assert.Equal(2, identity.Requests.Count);
        Assert.Empty(dispatcher.Runs);
        Assert.Equal(before, File.ReadAllBytes(TokenPath));
    }

    [Fact]
    public async Task ConcurrentSubmitDuringRefreshDoesNotDispatchOrRefreshTwice()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        identity.BeforeFirstResponse = async cancellationToken =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(cancellationToken);
        };
        var dispatcher = new FakeDispatcher();
        var launcher = Launcher(dispatcher);
        var form = EodForm(launcher);
        var ct = TestContext.Current.CancellationToken;
        var first = launcher.StartAsync(form, ct);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.Equal(409, (await launcher.StartAsync(form, ct)).StatusCode);
            Assert.Empty(dispatcher.Runs);
        }
        finally { release.TrySetResult(); }
        Assert.Equal(200, (await first).StatusCode);
        Assert.Equal(2, identity.Requests.Count);
        Assert.Single(dispatcher.Runs);
    }

    [Fact]
    public async Task DepositUsesValidatedCurrentSeedAndBoundsBeforeTokenPreflight()
    {
        var dispatcher = new FakeDispatcher();
        var launcher = Launcher(dispatcher);
        var form = EodForm(launcher) with { Workload = "deposit", Requests = "400", Concurrency = "3", Amount = "1.25" };
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(400, (await launcher.StartAsync(form with { Requests = "10001" }, ct)).StatusCode);
        Assert.Equal(400, (await launcher.StartAsync(form with { Amount = "1.234" }, ct)).StatusCode);
        Assert.Equal(409, (await launcher.StartAsync(form, ct)).StatusCode);
        Assert.Empty(identity.Requests);
        Assert.Empty(dispatcher.Runs);

        var directory = Path.Combine(Root, "artifacts", "load-tests");
        Directory.CreateDirectory(directory);
        var accountId = Guid.NewGuid().ToString();
        File.WriteAllText(Path.Combine(directory, "seed-demobank-test.json"), $$$"""
            {"config":{"version":"dframe-seed-v1","tenantId":"demobank","seedSet":"test","businessDate":"2024-01-15","accounts":1},
            "ready":{"tenantId":"demobank","businessDate":"2024-01-15","accountIds":"{{{accountId}}}"}}
            """);
        Assert.Equal(200, (await launcher.StartAsync(form, ct)).StatusCode);
        var run = Assert.Single(dispatcher.Runs);
        Assert.Equal((400, 3), (run.Requests, run.Concurrency));
        Assert.Equal("demobank", run.Tenant);
        Assert.Equal("1.25", run.Amount);
        Assert.Equal("2024-01-15", run.BusinessDate);
        Assert.Equal(accountId, run.AccountIds);
    }

    LoadTestLauncher Launcher(FakeDispatcher dispatcher) =>
        new(new("demobank", Root, TokenPath, "test", new string('A', 64)),
            dispatcher, identity.Client, key => secrets.GetValueOrDefault(key));

    static LaunchRequest EodForm(LoadTestLauncher launcher) => new(launcher.Ticket, "eod", "20", "2", "");

    sealed class FakeDispatcher : ILoadTestDispatch
    {
        public bool IsRunning => false;
        public int ConnectedWorkers => 1;
        public LoadTestProgress Progress => new(null, null, 0, 0, 0);
        public bool HasWorkload(string name) => true;
        public List<BoundedRun> Runs { get; } = [];
        public Func<Dictionary<string, string>>? OnStart { get; init; }
        public Dictionary<string, string>? TokensAtDispatch { get; private set; }
        public bool Start(BoundedRun run)
        {
            Runs.Add(run);
            TokensAtDispatch = OnStart?.Invoke();
            return true;
        }
        public K6WorkItem? Claim() => null;
        public bool Complete(K6Completion completion) => false;
    }

    [Theory]
    [InlineData("demobank", "teller1", "ops1")]
    [InlineData("harborcu", "teller2", "ops2")]
    public async Task NoninteractiveRefreshUsesProvisionedUsersAndAtomicallyWritesPrivateValidatedPair(string tenant, string teller, string ops)
    {
        Assert.Equal(0, await Run(tenant));
        Assert.Empty(prompt.Reads);
        Assert.Equal(new[] { teller, ops }, identity.Requests.Select(x => x.Fields["username"]));
        Assert.Equal(new[] { secrets["LOADTEST_TELLER_PASSWORD"], secrets["LOADTEST_OPERATIONS_PASSWORD"] },
            identity.Requests.Select(x => x.Fields["password"]));
        Assert.All(identity.Requests, request =>
        {
            Assert.Equal($"http://localhost:18080/realms/{tenant}/protocol/openid-connect/token", request.Url);
            Assert.Equal("password", request.Fields["grant_type"]);
            Assert.Equal("core-banking-api", request.Fields["client_id"]);
        });
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(TokenPath));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(Path.GetDirectoryName(TokenPath)!));
        Assert.Equal(2, LoadTestTokenFiles.Read(TokenPath, tenant, Root).Count);
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(TokenPath)!));
        AssertNoSecrets();
    }

    [Theory]
    [InlineData("LOADTEST_TELLER_PASSWORD", null)]
    [InlineData("LOADTEST_OPERATIONS_PASSWORD", null)]
    [InlineData("LOADTEST_TELLER_PASSWORD", "")]
    [InlineData("LOADTEST_OPERATIONS_PASSWORD", " \t")]
    public async Task MissingOrBlankSecretFailsWithoutPromptNetworkOrFilesystemWrites(string key, string? value)
    {
        secrets[key] = value;
        Assert.Equal(1, await Run());
        Assert.Contains(key, output.ToString());
        Assert.Empty(prompt.Reads);
        Assert.Empty(identity.Requests);
        Assert.False(Directory.Exists(directory));
        AssertNoSecrets();
    }

    [Fact]
    public async Task ManualModePromptsForBothIdentitiesAndDoesNotUseEnvironmentPasswords()
    {
        Assert.Equal(0, await Run(noninteractive: false));
        Assert.Equal(new[] { "demobank/teller", "demobank/operations" }, prompt.Reads);
        Assert.Equal(new[] { "manual-teller", "manual-operations" }, identity.Requests.Select(x => x.Fields["username"]));
        Assert.All(identity.Requests, request => Assert.Equal("manual-private-password", request.Fields["password"]));
        AssertNoSecrets();
        Assert.DoesNotContain("manual-private-password", output.ToString());
    }

    [Theory]
    [InlineData("foreign")]
    [InlineData("../demobank")]
    public async Task UnsupportedTenantIsRejectedBeforeCredentialsOrRequests(string tenant)
    {
        Assert.Equal(1, await Run(tenant, noninteractive: false));
        Assert.Empty(prompt.Reads);
        Assert.Empty(identity.Requests);
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public async Task RelativeAndRepositoryPathsAreRejectedBeforePromptOrNetwork()
    {
        foreach (var path in new[] { "relative.json", Path.Combine(Root, "artifacts", "tokens.json") })
        {
            Assert.Equal(1, await Run(noninteractive: false, path: path));
            Assert.Empty(prompt.Reads);
            Assert.Empty(identity.Requests);
        }
        Assert.False(Directory.Exists(directory));
    }

    [Theory]
    [InlineData("denied")]
    [InlineData("invalid-token")]
    [InlineData("malformed-response")]
    [InlineData("oversized-response")]
    [InlineData("transport")]
    public async Task FailedSecondAcquisitionPreservesExistingSnapshotAndNeverEchoesSensitiveResponse(string failure)
    {
        LoadTestTokenFiles.Write(TokenPath, Pair(), "demobank", Root);
        var before = File.ReadAllBytes(TokenPath);
        identity.Failure = failure;
        Assert.Equal(1, await Run());
        Assert.Equal(before, File.ReadAllBytes(TokenPath));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(TokenPath)!));
        AssertNoSecrets();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeadlineIncludesResponseBodyAndHeaderWait(bool stallBody)
    {
        identity.Failure = stallBody ? "stall-body" : "stall-headers";
        var clock = Stopwatch.StartNew();
        Assert.Equal(1, await Run(timeout: TimeSpan.FromMilliseconds(40)));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3));
        Assert.False(File.Exists(TokenPath));
        AssertNoSecrets();
    }

    [Theory]
    [InlineData("tenant")]
    [InlineData("issuer")]
    [InlineData("expiry")]
    [InlineData("not-before")]
    [InlineData("audience")]
    [InlineData("role")]
    [InlineData("customer")]
    [InlineData("subject")]
    [InlineData("duplicate")]
    [InlineData("decimal-expiry")]
    [InlineData("malformed")]
    public void JwtValidationRejectsInvalidClaimsWithoutEchoingClaimsOrToken(string failure)
    {
        var pair = Pair();
        pair["Teller"] = failure switch
        {
            "tenant" => Token("harborcu"),
            "issuer" => Token(change: c => c["iss"] = "private-response-value"),
            "expiry" => Token(change: c => c["exp"] = 1),
            "not-before" => Token(change: c => c["nbf"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 600),
            "audience" => Token(change: c => c["aud"] = "private-response-value"),
            "role" => Token(role: "auditor"),
            "customer" => Token(change: c => c["roles"] = new JsonArray("teller", "customer")),
            "subject" => Token(change: c => c.Remove("sub")),
            "duplicate" => Encode("{\"iss\":\"private-response-value\",\"iss\":\"duplicate\"}"),
            "decimal-expiry" => Token(change: c => c["exp"] = 1.5),
            _ => "private-response-value"
        };
        var error = Assert.Throws<InvalidOperationException>(() => LoadTestTokenFiles.Validate(pair, "demobank"));
        Assert.Contains("Teller token", error.Message);
        Assert.DoesNotContain("private-response-value", error.ToString());
        Assert.DoesNotContain(pair["Teller"], error.ToString());
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public void BothRolesAndDuplicateTokenFilePropertiesAreValidated()
    {
        var pair = Pair();
        pair["Teller"] = Token(change: c => c["aud"] = new JsonArray("other", "core-banking-api"));
        LoadTestTokenFiles.Validate(pair, "demobank");
        pair["Operations"] = Token(role: "auditor");
        Assert.Throws<InvalidOperationException>(() => LoadTestTokenFiles.Validate(pair, "demobank"));
        LoadTestTokenFiles.Write(TokenPath, Pair(), "demobank", Root);
        File.WriteAllText(TokenPath, "{\"Teller\":\"first\",\"Teller\":\"duplicate\"}");
        Assert.Throws<JsonException>(() => LoadTestTokenFiles.Read(TokenPath, "demobank", Root));
    }

    [Fact]
    public async Task SharedDirectoryAndSymlinkAncestorsAreRejectedBeforePromptOrRequest()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(TokenPath)!);
        File.SetUnixFileMode(Path.GetDirectoryName(TokenPath)!,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherRead);
        Assert.Equal(1, await Run(noninteractive: false));
        Assert.Empty(prompt.Reads);
        File.SetUnixFileMode(Path.GetDirectoryName(TokenPath)!,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var alias = Path.Combine(directory, "alias");
        Directory.CreateSymbolicLink(alias, Path.GetDirectoryName(TokenPath)!);
        Assert.Equal(1, await Run(path: Path.Combine(alias, "nested", "tokens.json")));
        Assert.Empty(identity.Requests);
        Assert.False(Directory.Exists(Path.Combine(alias, "nested")));
    }

    [Fact]
    public void PrivateReaderRejectsSharedOversizedAndSymlinkSourcesAndReloadsAtomicReplacements()
    {
        LoadTestTokenFiles.Write(TokenPath, Pair(), "demobank", Root);
        var original = LoadTestTokenFiles.Read(TokenPath, "demobank", Root);
        var replacement = Pair();
        replacement["Teller"] = Token(change: c => c["sub"] = "replacement-subject");
        LoadTestTokenFiles.Write(TokenPath, replacement, "demobank", Root);
        Assert.NotEqual(original["Teller"], LoadTestTokenFiles.Read(TokenPath, "demobank", Root)["Teller"]);
        File.SetUnixFileMode(TokenPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);
        Assert.Throws<InvalidOperationException>(() => LoadTestTokenFiles.Read(TokenPath, "demobank", Root));
        File.SetUnixFileMode(TokenPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.WriteAllText(TokenPath, new string('x', 40001));
        Assert.Throws<InvalidOperationException>(() => LoadTestTokenFiles.Read(TokenPath, "demobank", Root));
        var alias = Path.Combine(Path.GetDirectoryName(TokenPath)!, "alias.json");
        File.CreateSymbolicLink(alias, TokenPath);
        Assert.Throws<InvalidOperationException>(() => LoadTestTokenFiles.Read(alias, "demobank", Root));
    }

    [Theory]
    [InlineData("--password", "private-argument")]
    [InlineData("--token-file", null)]
    [InlineData("--non-interactive", "--non-interactive")]
    public async Task CredentialArgumentsUnknownAndIncompleteOptionsFailWithoutEcho(string option, string? value)
    {
        string[] args = value is null ? ["demobank", option] : ["demobank", option, value];
        Assert.Equal(1, await RefreshTokensProgram.RunAsync(args, Root, identity.Client,
            key => secrets.GetValueOrDefault(key), prompt, output));
        Assert.Empty(identity.Requests);
        Assert.Empty(prompt.Reads);
        Assert.DoesNotContain("private-argument", output.ToString());
    }

    void AssertNoSecrets()
    {
        foreach (var secret in secrets.Values.Where(x => !string.IsNullOrWhiteSpace(x)))
            Assert.DoesNotContain(secret!, output.ToString());
        Assert.DoesNotContain("private-response-value", output.ToString());
        foreach (var token in identity.Tokens) Assert.DoesNotContain(token, output.ToString());
    }

    sealed class Prompt : RefreshTokensProgram.IPrompt
    {
        public List<string> Reads { get; } = [];
        public (string Username, string Password) Read(string tenant, string role)
        {
            Reads.Add($"{tenant}/{role}");
            return ($"manual-{role}", "manual-private-password");
        }
    }

    sealed class FakeIdentityProvider : HttpMessageHandler
    {
        public string? Failure { get; set; }
        public Func<CancellationToken, Task>? BeforeFirstResponse { get; set; }
        public List<(string Url, Dictionary<string, string> Fields)> Requests { get; } = [];
        public List<string> Tokens { get; } = [];
        public HttpClient Client { get; }
        public FakeIdentityProvider() => Client = new HttpClient(this, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var form = await request.Content!.ReadAsStringAsync(cancellationToken);
            var fields = form.Split('&').Select(x => x.Split('=', 2)).ToDictionary(
                x => WebUtility.UrlDecode(x[0]), x => WebUtility.UrlDecode(x[1]));
            Requests.Add((request.RequestUri!.ToString(), fields));
            if (Requests.Count == 1 && BeforeFirstResponse is not null) await BeforeFirstResponse(cancellationToken);
            if (Failure == "stall-headers") await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            if (Failure == "stall-body")
                return new(HttpStatusCode.OK) { Content = new StreamContent(new StalledStream()) };
            if (Requests.Count == 2)
            {
                if (Failure == "transport") throw new HttpRequestException("private-response-value");
                if (Failure == "denied") return new(HttpStatusCode.Unauthorized) { Content = new StringContent("private-response-value") };
                if (Failure == "malformed-response") return new(HttpStatusCode.OK) { Content = new StringContent("private-response-value") };
                if (Failure == "oversized-response") return new(HttpStatusCode.OK) { Content = new StringContent(new string('x', 40001)) };
            }
            var tenant = request.RequestUri.Segments[2].TrimEnd('/');
            var token = Requests.Count == 2 && Failure == "invalid-token"
                ? "private-response-value"
                : Token(tenant, Requests.Count == 1 ? "teller" : "ops", c =>
                {
                    if (Requests.Count == 2 && Failure == "short-expiry")
                        c["exp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30;
                });
            Tokens.Add(token);
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { access_token = token })) };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Client.Dispose();
            base.Dispose(disposing);
        }
    }

    sealed class StalledStream : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }
}
