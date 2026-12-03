using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using Xunit;
using static SeedProgram;

public sealed class LoadTestingSeedTests : IDisposable
{
    readonly string directory = Path.Combine("artifacts", "load-tests", "seed-tests-" + Guid.NewGuid().ToString("N"));
    string Pathname => Path.GetFullPath(Path.Combine(directory, "manifest.json"));
    readonly JsonObject config = Config("demobank", "tests", 2, "2026-01-02", 1);
    readonly FakeApi api = new();

    Seeder Runner() => new(api, new Manifest(Pathname, config), 1);
    public LoadTestingSeedTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, true);

    [Fact]
    public void ValidationAndStableIdentifiers()
    {
        Assert.True(File.Exists(Path.Combine(SourceRoot(), "scripts/load-testing/seed.cs")));
        Assert.Equal("51197ba2-d973-f51f-392a-e360c76accc1", StableId("demobank", "loadtest-seed-v1:demobank:tests:party"));
        Assert.Equal("6fecfc3a-f412-5434-9b2e-742619bef242", StableId("demobank", "loadtest-seed-v1:demobank:tests:account-0", true));
        Assert.Throws<SeedException>(() => Config("other", "tests", 1, "2026-01-02", 1));
        Assert.Throws<SeedException>(() => Config("demobank", "../bad", 1, "2026-01-02", 1));
        Assert.Equal(100, Config("demobank", "tests", 100, "2026-01-02", 1)["accounts"]!.GetValue<int>());
        Assert.Throws<SeedException>(() => Config("demobank", "tests", 101, "2026-01-02", 1));
        Assert.Throws<SeedException>(() => Config("demobank", "tests", 1, "0001-01-01", 1));
        Assert.Throws<SeedException>(() => Config("demobank", "tests", 1, "2026-01-02", 601));
    }

    [Fact]
    public async Task MultiStageRunAndRerunPreserveProvenance()
    {
        var ready = await Runner().Run();
        Assert.Equal(2, api.Accounts.Count);
        Assert.Equal("demobank", ready["tenantId"]!.GetValue<string>());
        var posts = api.Posts;
        await Runner().Run();
        Assert.Equal(posts, api.Posts);
        var saved = JsonNode.Parse(File.ReadAllText(Pathname))!;
        Assert.NotNull(saved["ready"]);
        Assert.Null(saved["commands"]!["terms"]!["request"]!["key"]);
    }

    [Theory]
    [InlineData("/api/accounts", true, true)]
    [InlineData("/versions", true, true)]
    [InlineData("/versions", false, false)]
    [InlineData("/publish", true, true)]
    public async Task AmbiguousWritesResumeOnlyWithSafeEvidence(string route, bool commit, bool resume)
    {
        api.FailRoute = route; api.CommitFailure = commit;
        await Assert.ThrowsAsync<SeedException>(() => Runner().Run());
        Assert.Null(JsonNode.Parse(File.ReadAllText(Pathname))!["ready"]);
        if (resume) await Runner().Run();
        else Assert.Contains("non-idempotent outcome is unresolved", (await Assert.ThrowsAsync<SeedException>(() => Runner().Run())).Message);
        Assert.Equal(1, api.TermPosts);
    }

    [Fact]
    public async Task ResetAndChangedDefinitionStopBeforeWrites()
    {
        await Runner().Run();
        api.Accounts.Clear();
        var posts = api.Posts;
        Assert.Contains("reset/stale", (await Assert.ThrowsAsync<SeedException>(() => Runner().Run())).Message);
        Assert.Equal(posts, api.Posts);
        Assert.Throws<SeedException>(() => new Manifest(Pathname, Config("demobank", "tests", 3, "2026-01-02", 1)));
    }

    [Fact]
    public async Task ProjectionTimeoutAndApiFailureAreNotSuccess()
    {
        api.BlockJournal = true;
        Assert.Contains("timed out", (await Assert.ThrowsAsync<SeedException>(() => Runner().Run())).Message);
        Assert.Null(JsonNode.Parse(File.ReadAllText(Pathname))!["ready"]);
        api.BlockJournal = false;
        await Runner().Run();
        api.Denied = true;
        var posts = api.Posts;
        Assert.Contains("500", (await Assert.ThrowsAsync<SeedException>(() => Runner().Run())).Message);
        Assert.Equal(posts, api.Posts);
    }

    [Fact]
    public async Task OnlyKnownEligibilityRejectionsRetry()
    {
        api.EligibilityFailures = 2;
        await Runner().Run();
        Assert.Equal(4, api.AccountPosts);
        Assert.Equal(2, api.Accounts.Count);
    }

    [Fact]
    public async Task UnexpectedAccountRejectionIsTerminal()
    {
        api.AccountStatus = 400;
        Assert.Contains("400", (await Assert.ThrowsAsync<SeedException>(() => Runner().Run())).Message);
        Assert.Equal(1, api.AccountPosts);
        Assert.Empty(api.Accounts);
    }

    [Theory]
    [InlineData("party")]
    [InlineData("products")]
    [InlineData("accounts")]
    [InlineData("finance")]
    public async Task ServicePreflightFailureNeverWrites(string service)
    {
        api.DeniedService = service;
        Assert.Contains("500", (await Assert.ThrowsAsync<SeedException>(() => Runner().Run())).Message);
        Assert.Equal(0, api.Posts);
    }

    [Fact]
    public async Task ChangedTermsIntentCannotBeReconciled()
    {
        await Runner().Run();
        var saved = JsonNode.Parse(File.ReadAllText(Pathname))!;
        saved["commands"]!["terms"]!["request"]!["body"]!["annualInterestRate"] = 0.06m;
        File.WriteAllText(Pathname, saved.ToJsonString());
        var posts = api.Posts;
        Assert.Contains("immutable command differs", (await Assert.ThrowsAsync<SeedException>(() => Runner().Run())).Message);
        Assert.Equal(posts, api.Posts);
    }

    [Fact]
    public async Task TokenPathMismatchPreventsHttpAndLocksExcludeConcurrentRuns()
    {
        using var first = UnixFiles.Lock(Pathname);
        Assert.Throws<SeedException>(() => UnixFiles.Lock(Pathname));
        using var http = new LocalHttp(Pathname, "demobank", Path.GetFullPath(directory));
        await Assert.ThrowsAsync<SeedException>(() => http.Request("accounts", "Teller", "POST", "/api/accounts", new JsonObject()));
    }

    [Fact]
    public async Task PrivateTokenPairIsValidatedBeforeAnyHttp()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file permissions are required.");
            return;
        }
        var privateDir = Path.Combine(directory, "private");
        Directory.CreateDirectory(privateDir);
        File.SetUnixFileMode(privateDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var tokenPath = Path.GetFullPath(Path.Combine(privateDir, "tokens.json"));
        string Token(string tenant, string role, long expiry) =>
            "header." + Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {
                iss = $"http://localhost:18080/realms/{tenant}", tenant_id = tenant, aud = "core-banking-api",
                sub = "synthetic", exp = expiry, roles = new[] { role }
            }))).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".signature";
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        void Write(string operations)
        {
            File.WriteAllText(tokenPath, JsonSerializer.Serialize(new { Teller = Token("demobank", "teller", now + 600), Operations = operations }));
            File.SetUnixFileMode(tokenPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        var root = Path.GetFullPath(Path.Combine(directory, "other-repository"));
        Write(Token("demobank", "ops", now + 600));
        Assert.Equal(2, TokenReader.Read(tokenPath, "demobank", root).Count);
        foreach (var invalid in new[] { Token("harborcu", "ops", now + 600), Token("demobank", "ops", now - 1), Token("demobank", "customer", now + 600) })
        {
            Write(invalid);
            using var http = new LocalHttp(tokenPath, "demobank", root);
            var error = await Assert.ThrowsAsync<SeedException>(() => http.Request("accounts", "Teller", "POST", "/api/accounts", new JsonObject()));
            Assert.Contains("Operations token", error.Message);
        }
        Write(Token("demobank", "ops", now + 600));
        File.SetUnixFileMode(tokenPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        Assert.Throws<SeedException>(() => TokenReader.Read(tokenPath, "demobank", root));
        File.SetUnixFileMode(tokenPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var link = Path.Combine(privateDir, "link.json");
        File.CreateSymbolicLink(link, tokenPath);
        Assert.Throws<SeedException>(() => TokenReader.Read(Path.GetFullPath(link), "demobank", root));
        File.WriteAllText(tokenPath, "{\"Teller\":\"duplicate\",\"Teller\":\"duplicate\",\"Operations\":\"duplicate\"}");
        Assert.Throws<SeedException>(() => TokenReader.Read(tokenPath, "demobank", root));
    }

    [Fact]
    public void ManifestSymlinkIsRejected()
    {
        var target = Path.Combine(directory, "target.json");
        File.WriteAllText(target, "{}");
        File.CreateSymbolicLink(Pathname, Path.GetFullPath(target));
        Assert.Throws<SeedException>(() => new Manifest(Pathname, config));
        Assert.Throws<SeedException>(() => UnixFiles.Lock(Pathname));
    }

    sealed class FakeApi : IHttp
    {
        public int Posts, TermPosts, AccountPosts, EligibilityFailures, AccountStatus;
        public string? FailRoute;
        public string? DeniedService;
        public bool CommitFailure, BlockJournal, Denied;
        JsonObject? party, product;
        public readonly Dictionary<string, JsonNode> Accounts = new();
        readonly Dictionary<string, JsonNode> receipts = new();
        static JsonNode J(object value) => JsonSerializer.SerializeToNode(value)!;
        static string Str(JsonNode? n, string key) => n![key]!.GetValue<string>();
        static JsonNode Copy(JsonNode n) => n.DeepClone();

        public Task<(int status, JsonNode? body)> Request(string service, string role, string method, string path, JsonNode? body = null, string? key = null, double budget = 5)
        {
            if (Denied || service == DeniedService) return Task.FromResult<(int, JsonNode?)>((500, new JsonObject()));
            bool fail = method == "POST" && FailRoute is not null && path.EndsWith(FailRoute, StringComparison.Ordinal);
            if (fail) { FailRoute = null; if (!CommitFailure) { Posts++; if (path.EndsWith("/versions")) TermPosts++; throw new SeedException("Injected ambiguous write failure."); } }
            var result = Dispatch(service, role, method, path, body, key);
            if (fail) throw new SeedException("Injected ambiguous write failure.");
            return Task.FromResult(result);
        }
        (int, JsonNode?) Dispatch(string service, string role, string method, string path, JsonNode? body, string? key)
        {
            if (method == "POST")
            {
                Posts++;
                if (key is not null && receipts.TryGetValue(key, out var receipt)) return (201, Copy(receipt));
                JsonNode result;
                if (service == "party")
                {
                    Assert.Equal("Teller", role);
                    var id = StableId("demobank", key!);
                    var doc = Str(body, "syntheticDocument");
                    party = (JsonObject)J(new { partyId = id, displayName = Str(body, "syntheticName"), syntheticDocumentReference = "DEMO-****" + new string(doc.Where(char.IsAsciiLetterOrDigit).ToArray())[^4..].ToUpperInvariant(), eligibility = "Eligible" });
                    result = J(new { partyId = id });
                }
                else if (service == "products" && path.EndsWith("/products"))
                {
                    var id = StableId("demobank", key!);
                    product = (JsonObject)Copy(body!); product["id"] = id; product["retired"] = false; product["versions"] = new JsonArray();
                    result = J(new { productId = id });
                }
                else if (service == "products" && path.EndsWith("/versions"))
                {
                    TermPosts++;
                    ((JsonArray)product!["versions"]!).Add(new JsonObject { ["version"] = 1, ["terms"] = Copy(body!), ["published"] = false });
                    result = J(new { productId = Str(product, "id") });
                }
                else if (service == "products" && path.EndsWith("/publish"))
                {
                    product!["versions"]![0]!["published"] = true;
                    return (200, J(new { productId = Str(product, "id") }));
                }
                else if (service == "accounts")
                {
                    AccountPosts++;
                    if (AccountStatus != 0) return (AccountStatus, J(new { error = "Unexpected rejection." }));
                    if (EligibilityFailures > 0) { EligibilityFailures--; return (400, J(new { error = "An eligible onboarded party is required to open an account." })); }
                    var id = StableId("demobank", key!, true);
                    var terms = (JsonObject)Copy(product!["versions"]![0]!["terms"]!);
                    terms["productId"] = Str(product, "id"); terms["productVersion"] = 1;
                    var created = new JsonObject { ["id"] = id, ["openingAmount"] = 100, ["currency"] = "USD", ["status"] = "Open", ["businessDate"] = Str(body, "asOf"), ["terms"] = terms };
                    Accounts[id] = created;
                    result = J(new { id });
                }
                else throw new Exception("Unexpected write.");
                if (key is not null) receipts[key] = Copy(result);
                return (201, result);
            }
            if (service == "finance" && path.EndsWith("/preflight")) return (200, J(new { environment = "Development", tenantId = "demobank" }));
            if (service == "party")
            {
                if (party is null) return (404, null);
                if (path.EndsWith("/summary")) return (200, Copy(party));
                return (200, J(new { partyId = Str(party, "partyId"), state = "Eligible", reasonCode = "SYNTHETIC_APPROVED", lastUpdatedVersion = 2, lastUpdatedPosition = 3 }));
            }
            if (service == "products")
            {
                if (product is null) return (404, null);
                if (path.Contains("?asOf=")) return (200, new JsonArray(new JsonObject { ["productId"] = Str(product, "id"), ["productVersion"] = 1, ["published"] = true, ["retired"] = false, ["terms"] = Copy(product["versions"]![0]!["terms"]!) }));
                return (200, Copy(product));
            }
            if (service == "accounts" && path.Contains("/parties/"))
            {
                var items = new JsonArray();
                foreach (var id in Accounts.Keys)
                    items.Add(J(new { accountId = id, partyId = Str(party, "partyId"), productId = Str(product, "id"), productVersion = 1, currency = "USD", status = "Open", referenceStatus = "Assigned", product = new { labelStatus = "Available", name = Str(product, "name"), productType = "Checking", friendlyCode = Str(product, "friendlyCode") } }));
                return (200, new JsonObject { ["items"] = items });
            }
            var parts = path.Split('/');
            var accountId = service == "accounts" ? parts[3] : parts[^1];
            if (!Accounts.TryGetValue(accountId, out var account)) return (404, null);
            if (service == "finance")
                return BlockJournal ? (404, null) : (200, J(new { id = accountId, accountId, currency = "USD", lines = new[] { new { account = "synthetic-cash", amount = 100 }, new { account = "deposit-liability", amount = -100 } } }));
            if (path.EndsWith("/transactions")) return (200, J(new { accountId, streamVersion = 2, projectionPosition = 8, transactions = new[] { new { transactionId = accountId, sourceEventId = accountId, transactionType = "Opening", amount = 100, currency = "USD", businessDate = Str(account, "businessDate") } } }));
            if (path.EndsWith("/balance")) return (200, J(new { accountId, currency = "USD", status = "Open", heldAmount = 0, streamVersion = 2, projectionPosition = 8, lifecycleEvents = Array.Empty<object>() }));
            return (200, Copy(account));
        }
    }
}
