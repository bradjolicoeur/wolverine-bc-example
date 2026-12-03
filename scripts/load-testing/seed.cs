#:project ../../src/CoreBanking.DemoFixtures/CoreBanking.DemoFixtures.csproj
#:property PublishAot=false

// Explicit local-only synthetic deposit fixture preparation; never starts load.
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using CoreBanking.DemoFixtures;

#if !SEED_TESTS
return await SeedProgram.MainAsync(args);
#endif

internal static class SeedProgram
{
    const string Version = "loadtest-seed-v1";
    const string LegacyVersion = "dframe-seed-v1";
    static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    static readonly Dictionary<string, int> Ports = new() { ["party"] = 18085, ["products"] = 18086, ["accounts"] = 18081, ["finance"] = 18082 };
    static readonly HashSet<string> EligibilityErrors = [
        "An eligible onboarded party is required to open an account.",
        "An eligible published product version matching the requested currency and business date is required."
    ];

    internal static string SourceRoot() => RootFromSource();
    static string RootFromSource([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../.."));
    static DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,
        TimeZoneInfo.FindSystemTimeZoneById("America/New_York")).DateTime);
    internal static JsonObject Config(string tenant, string set, int count, string date, int timeout)
    {
        if (tenant is not ("demobank" or "harborcu")) throw new SeedException("Only demobank and harborcu are supported.");
        if (!Regex.IsMatch(set, @"\A[a-z0-9][a-z0-9-]{0,31}\z")) throw new SeedException("Seed set must be 1–32 lowercase ASCII letters, digits or hyphens.");
        if (count is < 1 or > 100) throw new SeedException("Account count must be 1–100.");
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) || parsed == DateOnly.MinValue || parsed > Today())
            throw new SeedException("Business date must be yyyy-MM-dd, non-default and not in the future.");
        if (timeout is < 1 or > 600) throw new SeedException("Wait timeout must be 1–600 seconds per stage.");
        return new JsonObject { ["version"] = Version, ["tenantId"] = tenant, ["seedSet"] = set, ["accounts"] = count, ["businessDate"] = date, ["currency"] = "USD", ["openingAmount"] = 100 };
    }

    public static async Task<int> MainAsync(string[] args)
    {
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.WriteLine("Usage: dotnet run --file scripts/load-testing/seed.cs -- TENANT [--accounts 1..100] [--seed-set NAME] [--business-date yyyy-MM-dd] [--wait-timeout 1..600] [--token-file PATH]");
            return 0;
        }
        try
        {
            if ((!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) ||
                RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64))
                throw new SeedException("This workflow requires x64 or arm64 Linux or macOS Unix file permissions and locks.");
            if (args.Length == 0) throw new SeedException("A tenant is required.");
            var tenant = args[0]; var set = "default"; var count = 4; var timeout = 120; string? date = null;
            var tokens = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".corebanking-load-tests", "tokens.json");
            for (var i = 1; i < args.Length; i++)
            {
                if (i + 1 >= args.Length) throw new SeedException("Option requires a value.");
                var value = args[++i];
                switch (args[i - 1])
                {
                    case "--accounts": if (!int.TryParse(value, out count)) throw new SeedException("Account count must be 1–100."); break;
                    case "--seed-set": set = value; break;
                    case "--business-date": date = value; break;
                    case "--wait-timeout": if (!int.TryParse(value, out timeout)) throw new SeedException("Wait timeout must be 1–600 seconds per stage."); break;
                    case "--token-file": tokens = value; break;
                    default: throw new SeedException("Unknown option.");
                }
            }
            Config(tenant, set, count, date ?? Today().ToString("yyyy-MM-dd"), timeout);
            var root = SourceRoot();
            var path = Path.Combine(root, "artifacts", "load-tests", $"seed-{tenant}-{set}.json");
            using var seedLock = UnixFiles.Lock(path);
            if (date is null && File.Exists(path)) date = StrictJson(UnixFiles.ReadManifest(path))?["config"]?["businessDate"]?.GetValue<string>() ?? throw new SeedException("Invalid manifest; retain it and select a new --seed-set.");
            var config = Config(tenant, set, count, date ?? Today().ToString("yyyy-MM-dd"), timeout);
            TokenReader.Read(tokens, tenant, root);
            var manifest = new Manifest(path, config);
            using var http = new LocalHttp(tokens, tenant, root);
            var ready = await new Seeder(http, manifest, timeout).Run();
            Console.WriteLine("Synthetic fixtures ready (preparation only; no load started).");
            foreach (var item in ready) Console.WriteLine($"{item.Key}={item.Value}");
            Console.WriteLine($"manifest={path}");
            return 0;
        }
        catch (SeedException ex) { Console.WriteLine($"Seed preparation failed: {ex.Message}"); return 1; }
        catch (Exception) { Console.WriteLine("Seed preparation failed: Local token, manifest or API evidence validation failed; verify private tokens, API readiness and the saved seed definition."); return 1; }
    }

    static JsonNode? StrictJson(byte[] bytes)
    {
        using var doc = JsonDocument.Parse(bytes);
        static void Check(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Object)
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var p in e.EnumerateObject()) { if (!names.Add(p.Name)) throw new JsonException(); Check(p.Value); }
            }
            else if (e.ValueKind == JsonValueKind.Array) foreach (var item in e.EnumerateArray()) Check(item);
        }
        Check(doc.RootElement);
        return JsonNode.Parse(bytes);
    }
    static bool Equal(JsonNode? a, JsonNode? b)
    {
        if (a is JsonObject ao && b is JsonObject bo)
            return ao.Count == bo.Count && ao.All(p => bo.ContainsKey(p.Key) && Equal(p.Value, bo[p.Key]));
        if (a is JsonArray aa && b is JsonArray ba)
            return aa.Count == ba.Count && aa.Zip(ba).All(p => Equal(p.First, p.Second));
        if (a is JsonValue && b is JsonValue && decimal.TryParse(a.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
            && decimal.TryParse(b.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var y)) return x == y;
        return JsonNode.DeepEquals(a, b);
    }
    internal static string StableId(string tenant, string key, bool account = false)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{tenant}\n{key}"))[..16];
        if (account) { bytes[7] = (byte)((bytes[7] & 15) | 0x50); bytes[8] = (byte)((bytes[8] & 63) | 0x80); }
        return new Guid(bytes).ToString();
    }
    static string? S(JsonNode? node, string key) => node?[key]?.GetValue<string>();
    static long N(JsonNode? node, string key) => node?[key] is null ? 0 : long.Parse(node[key]!.ToJsonString(), CultureInfo.InvariantCulture);
    static bool B(JsonNode? node, string key, bool value) => node?[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b == value;

    internal sealed class SeedException(string message) : Exception(message);

    internal static class UnixFiles
    {
        [DllImport("libc", SetLastError = true)] static extern int open(string path, int flags, int mode);
        [DllImport("libc", SetLastError = true)] static extern int flock(int fd, int operation);
        [DllImport("libc", SetLastError = true)] static extern int fstat(int fd, IntPtr stat);
        [DllImport("libc", SetLastError = true)] static extern int fsync(int fd);
        static int NoFollow => OperatingSystem.IsMacOS() ? 0x100 : 0x20000;
        static int NonBlock => OperatingSystem.IsMacOS() ? 4 : 0x800;
        static int DirectoryFlag => OperatingSystem.IsMacOS() ? 0x100000 : 0x10000;
        static FileStream Open(string path, int flags, int mode, FileAccess access)
        {
            var fd = open(path, flags | NoFollow | NonBlock, mode);
            if (fd < 0) throw new IOException($"Unable to open private file (errno {Marshal.GetLastPInvokeError()}).");
            return new FileStream(new SafeFileHandle((IntPtr)fd, true), access);
        }
        static (uint mode, uint uid) Stat(FileStream stream)
        {
            var buffer = Marshal.AllocHGlobal(512);
            try
            {
                if (fstat(stream.SafeFileHandle.DangerousGetHandle().ToInt32(), buffer) != 0) throw new IOException("Unable to inspect file.");
                if (OperatingSystem.IsMacOS()) return ((uint)(ushort)Marshal.ReadInt16(buffer, 4), (uint)Marshal.ReadInt32(buffer, 16));
                return RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                    ? ((uint)Marshal.ReadInt32(buffer, 16), (uint)Marshal.ReadInt32(buffer, 24))
                    : ((uint)Marshal.ReadInt32(buffer, 24), (uint)Marshal.ReadInt32(buffer, 28));
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        public static void SafePath(string path)
        {
            var current = Path.GetFullPath(path);
            while (current is not null)
            {
                if (new FileInfo(current).LinkTarget is not null || new DirectoryInfo(current).LinkTarget is not null)
                    throw new SeedException("Paths must not contain symlinks.");
                current = Path.GetDirectoryName(current);
            }
        }
        public static byte[] ReadManifest(string path)
        {
            SafePath(path);
            using var file = Open(path, 0, 0, FileAccess.Read);
            if ((Stat(file).mode & 0xf000) != 0x8000 || file.Length > 2_000_000) throw new SeedException("Invalid manifest; retain it and select a new --seed-set.");
            using var output = new MemoryStream(); file.CopyTo(output);
            if (output.Length > 2_000_000) throw new SeedException("Invalid manifest; retain it and select a new --seed-set.");
            return output.ToArray();
        }
        public static FileStream Lock(string path)
        {
            SafePath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            SafePath(path);
            var lockPath = Path.ChangeExtension(path, ".lock");
            FileStream stream;
            if (!File.Exists(lockPath))
            {
                try { stream = CreatePrivate(lockPath, FileAccess.ReadWrite); }
                catch (IOException) { stream = Open(lockPath, 2, 0, FileAccess.ReadWrite); }
            }
            else stream = Open(lockPath, 2, 0, FileAccess.ReadWrite);
            if (flock(stream.SafeFileHandle.DangerousGetHandle().ToInt32(), 2 | 4) != 0) { stream.Dispose(); throw new SeedException("This seed set is already running; wait for its owner."); }
            return stream;
        }
        static FileStream CreatePrivate(string path, FileAccess access)
        {
            if (OperatingSystem.IsWindows()) throw new SeedException("This workflow requires Unix file permissions.");
            return new(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = access, Share = FileShare.ReadWrite,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            });
        }
        public static void Save(string path, byte[] bytes)
        {
            SafePath(path);
            var scratch = Path.Combine(Path.GetDirectoryName(path)!, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.pending");
            try
            {
                using (var file = CreatePrivate(scratch, FileAccess.Write)) { file.Write(bytes); file.Flush(true); }
                SafePath(path);
                File.Move(scratch, path, true);
                using var dir = Open(Path.GetDirectoryName(path)!, DirectoryFlag, 0, FileAccess.Read);
                if (fsync(dir.SafeFileHandle.DangerousGetHandle().ToInt32()) != 0) throw new IOException("Unable to sync manifest directory.");
            }
            finally { File.Delete(scratch); }
        }
    }

    internal static class TokenReader
    {
        public static Dictionary<string, string> Read(string path, string tenant, string root)
        {
            try { return LoadTestTokenFiles.Read(path, tenant, root); }
            catch (InvalidOperationException error) { throw new SeedException(error.Message); }
            catch (Exception) { throw new SeedException("Invalid local token file; refresh tokens."); }
        }
    }

    internal sealed class Manifest
    {
        readonly string path;
        public JsonObject Data { get; }
        public JsonObject Config { get; }
        public JsonObject Commands => (JsonObject)Data["commands"]!;
        public Manifest(string path, JsonObject config)
        {
            this.path = path; UnixFiles.SafePath(path);
            if (File.Exists(path))
            {
                try
                {
                    Data = StrictJson(UnixFiles.ReadManifest(path)) as JsonObject ?? throw new JsonException();
                    var existingConfig = Data["config"] as JsonObject;
                    var legacyConfig = config.DeepClone().AsObject();
                    legacyConfig["version"] = LegacyVersion;
                    if (!(Equal(existingConfig, config) || Equal(existingConfig, legacyConfig)) ||
                        Data["commands"] is not JsonObject commands ||
                        commands.Any(c => c.Value is not JsonObject o || o["request"] is not JsonObject || o.ContainsKey("done") && (o["done"] is not JsonValue v || !v.TryGetValue<bool>(out _))))
                        throw new SeedException("Manifest definition differs; retain it and select a new --seed-set.");
                    Config = existingConfig!.DeepClone().AsObject();
                }
                catch (JsonException) { throw new SeedException("Invalid manifest; retain it and select a new --seed-set."); }
            }
            else
            {
                Config = config;
                Data = new JsonObject { ["config"] = config.DeepClone(), ["commands"] = new JsonObject() };
            }
        }
        public void Save() => UnixFiles.Save(path, Encoding.UTF8.GetBytes(Data.ToJsonString(Pretty) + "\n"));
    }

    internal interface IHttp
    {
        Task<(int status, JsonNode? body)> Request(string service, string role, string method, string path, JsonNode? body = null, string? key = null, double budget = 5);
    }
    internal sealed class LocalHttp : IHttp, IDisposable
    {
        readonly string tokenPath, tenant, root;
        readonly HttpClient client = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };
        public LocalHttp(string tokenPath, string tenant, string root) { this.tokenPath = tokenPath; this.tenant = tenant; this.root = root; }
        public async Task<(int status, JsonNode? body)> Request(string service, string role, string method, string path, JsonNode? body = null, string? key = null, double budget = 5)
        {
            if (!Ports.TryGetValue(service, out var port) || method is not ("GET" or "POST") || !path.StartsWith('/') || path.StartsWith("//") || path.IndexOfAny(['\r', '\n', '#', '\\']) >= 0)
                throw new SeedException("Refusing a non-allowlisted local request.");
            var tokens = TokenReader.Read(tokenPath, tenant, root);
            using var request = new HttpRequestMessage(new HttpMethod(method), $"http://127.0.0.1:{port}{path}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens[role]);
            if (key is not null) request.Headers.Add("Idempotency-Key", key);
            if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Min(5, budget)));
            try
            {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
                var status = (int)response.StatusCode;
                if (status is 401 or 403) throw new SeedException($"{service}: credentials denied ({status}); refresh the selected tenant's tokens.");
                await using var stream = await response.Content.ReadAsStreamAsync(cancel.Token);
                using var buffer = new MemoryStream(); var chunk = new byte[8192]; int n;
                while ((n = await stream.ReadAsync(chunk, cancel.Token)) > 0) { if (buffer.Length + n > 2_000_000) throw new SeedException("Local API response exceeded the evidence size limit."); buffer.Write(chunk, 0, n); }
                try { return (status, buffer.Length == 0 ? new JsonObject() : StrictJson(buffer.ToArray())); }
                catch (JsonException) { throw new SeedException($"{service}: invalid API evidence; outcome may be unknown. Preserve the manifest."); }
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
            { throw new SeedException($"{service}: HTTP outcome unknown; preserve the manifest and resume the SAME seed set. Non-idempotent terms will require committed read evidence."); }
        }
        public void Dispose() => client.Dispose();
    }

    internal sealed class Seeder
    {
        readonly IHttp http;
        readonly Manifest state;
        readonly int timeout, count;
        readonly string tenant, date, prefix, basePath, partyId, productId, name, document, maskedDocument, code;
        readonly string[] accountIds;
        readonly JsonNode terms;
        string Key(string value) => $"{prefix}:{value}";
        public Seeder(IHttp http, Manifest state, int timeout)
        {
            this.http = http; this.state = state; this.timeout = timeout;
            tenant = S(state.Config, "tenantId")!; date = S(state.Config, "businessDate")!;
            count = state.Config["accounts"]!.GetValue<int>();
            prefix = $"{S(state.Config, "version")}:{tenant}:{S(state.Config, "seedSet")}";
            basePath = $"/api/tenants/{tenant}";
            partyId = StableId(tenant, Key("party")); productId = StableId(tenant, Key("product"));
            accountIds = Enumerable.Range(0, count).Select(i => StableId(tenant, Key($"account-{i}"), true)).ToArray();
            name = $"{(S(state.Config, "version") == LegacyVersion ? "SYNTHETIC DFrame" : "SYNTHETIC LOADTEST")} {S(state.Config, "seedSet")}";
            document = $"DEMO-APPROVE-{prefix}";
            maskedDocument = "DEMO-****" + new string(document.Where(char.IsAsciiLetterOrDigit).ToArray())[^4..].ToUpperInvariant();
            code = "LT-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prefix)))[..16];
            terms = new JsonObject { ["effectiveFrom"] = date, ["currency"] = "USD", ["annualInterestRate"] = 0.05m,
                ["feeRules"] = new JsonArray(), ["dayCountConvention"] = "Actual365", ["roundingPolicy"] = "ToEven" };
        }
        async Task<JsonNode?> Get(string service, string path, string role = "Operations", double budget = 5)
        {
            var (status, body) = await http.Request(service, role, "GET", path, budget: budget);
            if (status == 404) return null;
            if (status != 200) throw new SeedException($"{service}: evidence GET returned {status}; no success fallback.");
            return body;
        }
        async Task<JsonNode?> Wait(string stage, Func<double, Task<JsonNode?>> read, Func<JsonNode?, bool> condition)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < timeout)
            {
                var result = await read(Math.Min(5, timeout - clock.Elapsed.TotalSeconds));
                if (condition(result)) return result;
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(.25, Math.Max(0, timeout - clock.Elapsed.TotalSeconds))));
            }
            throw new SeedException($"{stage}: timed out waiting for authoritative delivery/projection evidence; preserve the manifest.");
        }
        async Task Post(string command, string service, string path, string role, JsonNode body, string? identityField = null, string? identity = null, bool keyed = true, bool eligibility = false, bool reconciled = false)
        {
            var key = keyed ? Key(command) : null;
            var proposed = new JsonObject { ["service"] = service, ["path"] = path, ["role"] = role, ["body"] = body.DeepClone(), ["key"] = key };
            var prior = state.Commands[command] as JsonObject;
            if (prior is not null && !Equal(prior["request"], proposed)) throw new SeedException($"{command}: immutable command differs; select a new --seed-set.");
            if (reconciled)
            {
                if (prior is null) throw new SeedException($"{command}: committed change has no manifest provenance.");
                prior["done"] = true; state.Save(); return;
            }
            if (B(prior, "done", true)) return;
            if (prior is not null && !keyed && command == "terms") throw new SeedException("terms: previous non-idempotent outcome is unresolved and no committed version exists. Do not retry; reconcile Products or explicitly select a new --seed-set.");
            state.Commands[command] = new JsonObject { ["request"] = proposed };
            state.Save();
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < timeout)
            {
                var (status, result) = await http.Request(service, role, "POST", path, body, key, Math.Min(5, timeout - clock.Elapsed.TotalSeconds));
                if (status == (command == "publish" ? 200 : 201))
                {
                    if (identityField is not null && S(result, identityField) != identity) throw new SeedException($"{command}: unexpected accepted identity; preserve the manifest and reconcile.");
                    state.Commands[command]!["done"] = true; state.Save(); return;
                }
                if (!(eligibility && status == 400 && result is JsonObject && EligibilityErrors.Contains(S(result, "error") ?? "")))
                    throw new SeedException($"{command}: POST returned {status}; stop and reconcile (409 may mean conflict/reference exhaustion).");
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(.25, Math.Max(0, timeout - clock.Elapsed.TotalSeconds))));
            }
            throw new SeedException($"{command}: Accounts eligibility delivery timed out; preserve the manifest.");
        }
        void CheckProduct(JsonNode? product)
        {
            if (product is not JsonObject || S(product, "id") != productId || S(product, "name") != name || !B(product, "retired", false) ||
                S(product, "productType") != "Checking" || S(product, "friendlyCode") != code || product["versions"] is not JsonArray versions)
                throw new SeedException("Live product differs from this synthetic seed definition.");
            if (versions.Count > 0 && (versions.Count != 1 || N(versions[0], "version") != 1 || !Equal(versions[0]?["terms"], terms)))
                throw new SeedException("Live product terms differ; select a new --seed-set.");
        }
        void CheckAccount(JsonNode? account, string id)
        {
            var expectedTerms = (JsonObject)terms.DeepClone(); expectedTerms["productId"] = productId; expectedTerms["productVersion"] = 1;
            if (account is not JsonObject || S(account, "id") != id || !Equal(account["openingAmount"], JsonValue.Create(100)) ||
                S(account, "currency") != "USD" || S(account, "status") != "Open" || S(account, "businessDate") != date || !Equal(account["terms"], expectedTerms))
                throw new SeedException("Live account is not this seed's open USD account with matching immutable terms/date.");
        }
        async Task CheckExisting()
        {
            var resources = new List<(string name, string service, string path, string role)>
            {
                ("party", "party", $"{basePath}/parties/{partyId}/summary", "Teller"),
                ("product", "products", $"{basePath}/products/{productId}", "Operations")
            };
            resources.AddRange(accountIds.Select((id, i) => ($"account-{i}", "accounts", $"/api/accounts/{id}", "Teller")));
            foreach (var (command, service, path, role) in resources)
            {
                var value = await Get(service, path, role); var prior = state.Commands[command];
                if (B(prior, "done", true) && value is null) throw new SeedException($"{command}: recorded fixture is missing (reset/stale manifest). Never silently recreate it; restore the owned topology or select a new --seed-set.");
                if (value is null) continue;
                if (prior is null) throw new SeedException($"{command}: live fixture exists without manifest provenance; select a new --seed-set.");
                if (command == "party")
                {
                    if (S(value, "partyId") != partyId || S(value, "displayName") != name || S(value, "syntheticDocumentReference") != maskedDocument || S(value, "eligibility") is not ("Pending" or "Eligible"))
                        throw new SeedException("Live Party provenance/eligibility differs from the seed definition.");
                }
                else if (command == "product") CheckProduct(value);
                else CheckAccount(value, accountIds[int.Parse(command["account-".Length..], CultureInfo.InvariantCulture)]);
            }
        }
        public async Task<JsonObject> Run()
        {
            state.Data.Remove("ready"); state.Save();
            await Get("party", $"{basePath}/parties/{partyId}/onboarding", "Teller");
            await Get("products", $"{basePath}/products/{productId}");
            await Get("accounts", $"/api/accounts/{accountIds[0]}", "Teller");
            var environment = await Get("finance", $"/api/dev/tenants/{tenant}/portal-history/preflight");
            if (S(environment, "environment") != "Development" || S(environment, "tenantId") != tenant)
                throw new SeedException("Finance's read-only Development preflight must confirm the selected local tenant before writes.");
            await CheckExisting();
            var partyPath = $"{basePath}/parties/{partyId}";
            await Post("party", "party", $"{basePath}/parties", "Teller", new JsonObject { ["syntheticName"] = name, ["syntheticDocument"] = document }, "partyId", partyId);
            await Wait("Party eligibility", b => Get("party", partyPath + "/onboarding", "Teller", b), v =>
            {
                if (S(v, "state") == "Ineligible") throw new SeedException("Party screening rejected this synthetic fixture.");
                return S(v, "partyId") == partyId && S(v, "state") == "Eligible" && S(v, "reasonCode") == "SYNTHETIC_APPROVED" && N(v, "lastUpdatedVersion") > 0 && N(v, "lastUpdatedPosition") > 0;
            });
            var productPath = $"{basePath}/products/{productId}";
            await Post("product", "products", $"{basePath}/products", "Operations", new JsonObject { ["name"] = name, ["productType"] = "Checking", ["friendlyCode"] = code }, "productId", productId);
            var product = await Get("products", productPath); CheckProduct(product);
            var versions = (JsonArray)product!["versions"]!;
            if (versions.Count == 0)
            {
                if (B(state.Commands["terms"], "done", true)) throw new SeedException("Recorded product terms disappeared; stale/reset manifest.");
                await Post("terms", "products", productPath + "/versions", "Operations", terms, "productId", productId, keyed: false);
                product = await Get("products", productPath); CheckProduct(product); versions = (JsonArray)product!["versions"]!;
            }
            if (versions.Count != 1) throw new SeedException("Products did not commit exactly one terms version.");
            await Post("terms", "products", productPath + "/versions", "Operations", terms, keyed: false, reconciled: true);
            if (!B(versions[0], "published", true) && !B(versions[0], "published", false))
                throw new SeedException("Products returned invalid publication evidence; preserve the manifest.");
            if (!B(versions[0], "published", true))
            {
                if (B(state.Commands["publish"], "done", true)) throw new SeedException("Recorded publication disappeared; stale/reset manifest.");
                await Post("publish", "products", productPath + "/versions/1/publish", "Operations", new JsonObject(), "productId", productId, keyed: false);
            }
            else await Post("publish", "products", productPath + "/versions/1/publish", "Operations", new JsonObject(), keyed: false, reconciled: true);
            await Wait("Products catalog", b => Get("products", $"{basePath}/products?asOf={date}", budget: b),
                rows => rows is JsonArray a && a.Any(r => S(r, "productId") == productId && N(r, "productVersion") == 1 && B(r, "published", true) && B(r, "retired", false) && Equal(r?["terms"], terms)));
            for (var i = 0; i < count; i++)
            {
                var id = accountIds[i];
                await Post($"account-{i}", "accounts", "/api/accounts", "Teller",
                    new JsonObject { ["openingAmount"] = 100, ["currency"] = "USD", ["partyId"] = partyId, ["productId"] = productId, ["productVersion"] = 1, ["asOf"] = date }, "id", id, eligibility: true);
                CheckAccount(await Get("accounts", $"/api/accounts/{id}", "Teller"), id);
                await AccountReady(id);
            }
            var ready = new JsonObject { ["tenantId"] = tenant, ["businessDate"] = date, ["accountIds"] = string.Join(",", accountIds) };
            state.Data["ready"] = ready; state.Save(); return ready;
        }
        async Task AccountReady(string id)
        {
            bool BeforeDate(JsonNode? node) => string.CompareOrdinal(S(node, "businessDate") ?? "9999", date) <= 0;
            await Wait("Accounts opening transaction", b => Get("accounts", $"/api/accounts/{id}/transactions", "Teller", b),
                v => S(v, "accountId") == id && N(v, "projectionPosition") > 0 && N(v, "streamVersion") >= 2 &&
                    v?["transactions"] is JsonArray a && a.All(BeforeDate) && a.Count(t => S(t, "sourceEventId") == id && S(t, "transactionId") == id &&
                    S(t, "transactionType") == "Opening" && S(t, "currency") == "USD" && Equal(t?["amount"], JsonValue.Create(100)) && S(t, "businessDate") == date) == 1);
            await Wait("Accounts balance projection", b => Get("accounts", $"/api/accounts/{id}/balance", "Teller", b),
                v => S(v, "accountId") == id && S(v, "currency") == "USD" && S(v, "status") == "Open" && Equal(v?["heldAmount"], JsonValue.Create(0)) &&
                    N(v, "projectionPosition") > 0 && N(v, "streamVersion") >= 2 && v?["lifecycleEvents"] is JsonArray a && a.All(BeforeDate));
            await Wait("Accounts directory/product label", b => Get("accounts", $"{basePath}/parties/{partyId}/accounts?pageSize=100", "Teller", b),
                v => v?["items"] is JsonArray a && a.Any(row => S(row, "accountId") == id && S(row, "partyId") == partyId && S(row, "productId") == productId &&
                    N(row, "productVersion") == 1 && S(row, "currency") == "USD" && S(row, "status") == "Open" && S(row, "referenceStatus") == "Assigned" &&
                    S(row?["product"], "labelStatus") == "Available" && S(row?["product"], "name") == name && S(row?["product"], "productType") == "Checking" && S(row?["product"], "friendlyCode") == code));
            await Wait("Finance opening journal", b => Get("finance", $"/diagnostics/tenants/{tenant}/journals/{id}", budget: b),
                v => S(v, "id") == id && S(v, "accountId") == id && S(v, "currency") == "USD" && v?["lines"] is JsonArray a && a.Count == 2 &&
                    a.Count(l => S(l, "account") == "deposit-liability" && Equal(l?["amount"], JsonValue.Create(-100))) == 1 &&
                    a.Count(l => S(l, "account") == "synthetic-cash" && Equal(l?["amount"], JsonValue.Create(100))) == 1);
        }
    }
}
