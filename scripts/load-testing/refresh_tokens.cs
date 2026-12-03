#:project ../../src/CoreBanking.DemoFixtures/CoreBanking.DemoFixtures.csproj
#:property PublishAot=false

using System.Runtime.CompilerServices;
using System.Text;
using CoreBanking.DemoFixtures;

#if !REFRESH_TESTS
using (var http = LoadTestTokenAcquisition.CreateClient())
    return await RefreshTokensProgram.RunAsync(args, RefreshTokensProgram.SourceRoot(), http,
        Environment.GetEnvironmentVariable, new RefreshTokensProgram.ConsolePrompt(), Console.Out);
#endif

internal static class RefreshTokensProgram
{
    internal static string SourceRoot([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../.."));

    internal interface IPrompt
    {
        (string Username, string Password) Read(string tenant, string role);
    }

    internal sealed class ConsolePrompt : IPrompt
    {
        public (string Username, string Password) Read(string tenant, string role)
        {
            if (Console.IsInputRedirected)
                throw new InvalidOperationException("Manual refresh requires an interactive terminal; use --non-interactive with environment secrets instead.");
            Console.Write($"{tenant} {role} username: ");
            var username = Console.ReadLine()?.Trim() ?? "";
            Console.Write($"{tenant} {role} password: ");
            var password = new StringBuilder();
            while (true)
            {
                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter) break;
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (password.Length > 0) password.Length--;
                }
                else if (!char.IsControl(key.KeyChar)) password.Append(key.KeyChar);
            }
            Console.WriteLine();
            return (username, password.ToString());
        }
    }

    internal static async Task<int> RunAsync(string[] args, string root, HttpClient http,
        Func<string, string?> environment, IPrompt prompt, TextWriter output, TimeSpan? requestTimeout = null)
    {
        if (args.Contains("--help") || args.Contains("-h"))
        {
            await output.WriteLineAsync("Usage: dotnet run --file scripts/load-testing/refresh_tokens.cs -- TENANT [--token-file PATH] [--minimum-lifetime-seconds SECONDS] [--non-interactive]\nNoninteractive mode requires LOADTEST_TELLER_PASSWORD and LOADTEST_OPERATIONS_PASSWORD environment secrets.");
            return 0;
        }
        try
        {
            if (args.Length == 0) throw new InvalidOperationException("A provisioned local tenant is required.");
            var tenant = args[0];
            LoadTestTokenFiles.RequireTenant(tenant);
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".corebanking-load-tests", "tokens.json");
            var minimumLifetimeSeconds = 5;
            var noninteractive = false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 1; i < args.Length; i++)
            {
                if (!seen.Add(args[i])) throw new InvalidOperationException("Repeated refresh option.");
                switch (args[i])
                {
                    case "--non-interactive": noninteractive = true; break;
                    case "--token-file" when i + 1 < args.Length: path = args[++i]; break;
                    case "--minimum-lifetime-seconds" when i + 1 < args.Length:
                        if (!int.TryParse(args[++i], out minimumLifetimeSeconds) ||
                            minimumLifetimeSeconds is < 1 or > 3600)
                            throw new InvalidOperationException("Minimum token lifetime must be 1–3600 seconds.");
                        break;
                    default: throw new InvalidOperationException("Unknown refresh option or missing value; use --help.");
                }
            }
            LoadTestTokenFiles.ValidatePath(path, root);
            var identity = noninteractive
                ? LoadTestTokenAcquisition.LocalIdentities(tenant, environment)
                : role => prompt.Read(tenant, role);
            await LoadTestTokenAcquisition.RefreshAsync(http, path, tenant, root, identity,
                minimumLifetimeSeconds, requestTimeout: requestTimeout);
            await output.WriteLineAsync($"Local {tenant} tokens saved privately with the requested minimum lifetime.");
            return 0;
        }
        catch (InvalidOperationException error)
        {
            await output.WriteLineAsync($"Token refresh failed: {error.Message}");
            return 1;
        }
        catch (Exception)
        {
            await output.WriteLineAsync("Token refresh failed: verify the local realm, credentials, private token path and API readiness; the request may have timed out.");
            return 1;
        }
    }
}
