using System.Diagnostics;
using System.Runtime.Versioning;
using Xunit;

namespace CoreBanking.Tests;

[UnsupportedOSPlatform("windows")]
public sealed class LoadTestingFileRuntimeTests
{
    [Theory]
    [InlineData("refresh_tokens.cs", "REFRESH_TESTS", RefreshProbe)]
    [InlineData("seed.cs", "SEED_TESTS", SeedProbe)]
    public async Task FileApplicationRoundTripsJsonWithItsOwnRuntimeDefaults(
        string script, string symbol, string probe)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var root = SeedProgram.SourceRoot();
        var directory = Path.Combine(root, "artifacts", "load-tests", "file-runtime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            // Compile the actual script and its file-app directives, not the reflection-enabled xUnit host.
            // Only replace the CLI entry point with an isolated fake transport / manifest probe.
            var source = await File.ReadAllTextAsync(Path.Combine(root, "scripts", "load-testing", script), cancellationToken);
            source = source.Replace("../../src/CoreBanking.DemoFixtures/CoreBanking.DemoFixtures.csproj",
                Path.Combine(root, "src", "CoreBanking.DemoFixtures", "CoreBanking.DemoFixtures.csproj"));
            var path = Path.Combine(directory, script);
            await File.WriteAllTextAsync(path, $"#:property DefineConstants={symbol}\n{source}\n{probe}", cancellationToken);
            var start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = directory,
                RedirectStandardOutput = true, RedirectStandardError = true,
                UseShellExecute = false
            };
            foreach (var argument in new[] { "run", "--file", path })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
            try
            {
                await process.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromMinutes(3), cancellationToken);
                Assert.True(process.ExitCode == 0, await stdout + await stderr);
                Assert.Contains("FILE_RUNTIME_JSON_OK", await stdout);
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync(CancellationToken.None);
                }
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    const string RefreshProbe = """"
        internal static class FileRuntimeProbe
        {
            public static async Task<int> Main()
            {
                using var http = new HttpClient(new FakeIdentityProvider());
                var root = Path.GetFullPath("repository");
                var path = Path.GetFullPath("private/tokens.json");
                var result = await RefreshTokensProgram.RunAsync(
                    ["demobank", "--non-interactive", "--token-file", path],
                    root, http, _ => "synthetic-test-password",
                    new RefreshTokensProgram.ConsolePrompt(), Console.Out);
                if (result != 0) return result;
                var first = LoadTestTokenFiles.Read(path, "demobank", root);
                LoadTestTokenFiles.Write(path, first, "demobank", root);
                var second = LoadTestTokenFiles.Read(path, "demobank", root);
                if (first.Count != 2 || second["Teller"] != first["Teller"] ||
                    File.GetUnixFileMode(path) != (UnixFileMode.UserRead | UnixFileMode.UserWrite))
                    return 2;
                Console.WriteLine("FILE_RUNTIME_JSON_OK");
                return 0;
            }
            sealed class FakeIdentityProvider : HttpMessageHandler
            {
                protected override async Task<HttpResponseMessage> SendAsync(
                    HttpRequestMessage request, CancellationToken cancellationToken)
                {
                    var fields = await request.Content!.ReadAsStringAsync(cancellationToken);
                    var role = fields.Contains("username=ops1") ? "ops" : "teller";
                    var json = $$"""
                        {"iss":"http://localhost:18080/realms/demobank","tenant_id":"demobank",
                         "aud":"core-banking-api","sub":"synthetic-test",
                         "exp":{{DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 600}},"roles":["{{role}}"]}
                        """;
                    var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(json))
                        .TrimEnd('=').Replace('+', '-').Replace('/', '_');
                    var token = "synthetic." + payload + ".signature";
                    return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"access_token\":\"" + token + "\"}")
                    };
                }
            }
        }
        """";

    const string SeedProbe = """
        internal static class FileRuntimeProbe
        {
            public static int Main()
            {
                var path = Path.GetFullPath("manifests/seed.json");
                var config = SeedProgram.Config("demobank", "runtime", 1, "2026-01-02", 1);
                using var seedLock = SeedProgram.UnixFiles.Lock(path);
                var manifest = new SeedProgram.Manifest(path, config);
                manifest.Commands["party"] = new JsonObject
                {
                    ["request"] = new JsonObject { ["syntheticName"] = "Runtime", ["count"] = 1 },
                    ["done"] = true
                };
                manifest.Save();
                var restored = new SeedProgram.Manifest(path, config.DeepClone().AsObject());
                if (!restored.Commands["party"]!["done"]!.GetValue<bool>() ||
                    restored.Config["accounts"]!.GetValue<int>() != 1)
                    return 2;
                restored.Commands["party"]!["done"] = false;
                restored.Save();
                var reread = new SeedProgram.Manifest(path, config);
                if (reread.Commands["party"]!["done"]!.GetValue<bool>() ||
                    File.GetUnixFileMode(path) != (UnixFileMode.UserRead | UnixFileMode.UserWrite))
                    return 3;
                Console.WriteLine("FILE_RUNTIME_JSON_OK");
                return 0;
            }
        }
        """;
}
