using System.Globalization;
using CoreBanking.ServiceDefaults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace CoreBanking.LoadTests.Worker;

public enum AccountSelectionMode { Partitioned, Shared }

public sealed record LoadTestingOptions(
    Uri AccountsBaseAddress,
    Uri FinanceBaseAddress,
    Uri OtlpEndpoint,
    string TokenFilePath,
    string ArtifactDirectory,
    int WorkerSlot,
    TimeSpan RequestTimeout,
    TimeSpan ObserverTimeout,
    TimeSpan ObserverPollInterval)
{
    public int WorkerCount { get; init; } = 1;
    public AccountSelectionMode AccountSelection { get; init; } = AccountSelectionMode.Partitioned;
    public int MaxAdmissionAttempts { get; init; } = 4;

    public const int MaximumRequests = 10_000;
    public const int MaximumConcurrency = 32;
    public const int MaximumAccountPoolSize = 32;
    public const int MaximumOutstanding = 10_000;
    public const long MaximumLedgerBytes = 64 * 1024 * 1024;
    public const string Profile = "closed";
    public static string DefaultTokenFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".corebanking-load-tests", "tokens.json");

    public static LoadTestingOptions FromConfiguration(
        IConfiguration configuration, string environmentName)
    {
        if (!string.Equals(environmentName, Environments.Development, StringComparison.Ordinal))
            throw new InvalidOperationException("DFrame load workers may run only in Development.");
        if (!configuration.GetValue("LoadTesting:Enabled", false))
            throw new InvalidOperationException("Set LoadTesting:Enabled=true to start a DFrame worker.");

        var accounts = RequireLocalTarget(configuration["LoadTesting:AccountsBaseAddress"], 18081, "Accounts");
        var finance = RequireLocalTarget(configuration["LoadTesting:FinanceBaseAddress"], 18082, "Finance");
        var otlp = RequireLocalTarget(configuration["LoadTesting:OtlpEndpoint"], 14317, "Otlp");
        var tokenFile = configuration["LoadTesting:TokenFilePath"] ?? DefaultTokenFilePath;
        if (!Path.IsPathFullyQualified(tokenFile))
            throw new InvalidOperationException("LoadTesting:TokenFilePath must be an absolute path.");
        var artifactDirectory = configuration["LoadTesting:ArtifactDirectory"];
        if (string.IsNullOrWhiteSpace(artifactDirectory) || !Path.IsPathFullyQualified(artifactDirectory))
            throw new InvalidOperationException("LoadTesting:ArtifactDirectory must be an absolute path.");
        if (!int.TryParse(configuration["LoadTesting:WorkerSlot"], NumberStyles.None,
                CultureInfo.InvariantCulture, out var workerSlot) || workerSlot is < 1 or > 4)
            throw new InvalidOperationException("LoadTesting:WorkerSlot must be between 1 and 4.");

        var workerCount = configuration.GetValue("LoadTesting:WorkerCount", 1);
        if (workerCount is < 1 or > 4 || workerSlot > workerCount)
            throw new InvalidOperationException("LoadTesting:WorkerCount must be between 1 and 4 and include WorkerSlot.");
        var selection = configuration["LoadTesting:AccountSelection"] ?? "Partitioned";
        if (!Enum.TryParse<AccountSelectionMode>(selection, ignoreCase: true, out var accountSelection) ||
            !Enum.IsDefined(accountSelection))
            throw new InvalidOperationException("LoadTesting:AccountSelection must be Partitioned or Shared.");
        var maxAttempts = configuration.GetValue("LoadTesting:MaxAdmissionAttempts", 4);
        if (maxAttempts is < 1 or > 8)
            throw new InvalidOperationException("LoadTesting:MaxAdmissionAttempts must be between 1 and 8.");

        return new LoadTestingOptions(
            accounts, finance, otlp, Path.GetFullPath(tokenFile), Path.GetFullPath(artifactDirectory),
            workerSlot, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(250))
        {
            WorkerCount = workerCount,
            AccountSelection = accountSelection,
            MaxAdmissionAttempts = maxAttempts
        };
    }

    public static Uri RequireLocalTarget(string? value, int expectedPort, string targetName)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var target) ||
            target.Scheme != Uri.UriSchemeHttp ||
            target.Host is not ("localhost" or "127.0.0.1" or "::1") ||
            target.Port != expectedPort ||
            target.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(target.UserInfo) ||
            !string.IsNullOrEmpty(target.Query) ||
            !string.IsNullOrEmpty(target.Fragment))
            throw new InvalidOperationException(
                $"LoadTesting:{targetName}BaseAddress must be the allowlisted local endpoint on port {expectedPort}.");

        return target;
    }

    public static void ValidateRequest(string commandMode, long totalRequests, int concurrency)
    {
        if (!string.Equals(commandMode, "Request", StringComparison.Ordinal))
            throw new InvalidOperationException("Only bounded DFrame Request mode is supported; Duration, Infinite, and Repeat are disabled.");
        if (totalRequests is < 1 or > MaximumRequests)
            throw new InvalidOperationException($"TotalRequest must be between 1 and {MaximumRequests}.");
        if (concurrency is < 1 or > MaximumConcurrency)
            throw new InvalidOperationException($"Concurrency must be between 1 and {MaximumConcurrency}.");
    }

    public static string RequireTenant(string? tenantId)
    {
        if (tenantId is not (BankTenantRegistry.DemoBank or BankTenantRegistry.HarborCreditUnion))
            throw new InvalidOperationException("Tenant must be one of the provisioned local banks: demobank or harborcu.");
        return tenantId;
    }

    public static string RequireToken(string? token, string purpose)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 16_384 || token.Contains('\n') || token.Contains('\r'))
            throw new InvalidOperationException($"A runtime {purpose} bearer token is required; tokens are never accepted as DFrame workload parameters.");
        return token;
    }
}
