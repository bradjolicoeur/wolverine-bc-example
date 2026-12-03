using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace CoreBanking.AppHost;

public sealed record LoadTestingPreparationOptions(
    string Tenant, int Accounts, string SeedSet, string? BusinessDate, int WaitTimeout, string TokenFilePath,
    string Workload, string Profile, string Amount)
{
    public const int SteppedPeakVus = 100;
    public const int SteppedDurationSeconds = 900;
    public const int MinimumRunTokenLifetimeSeconds = SteppedDurationSeconds + 60;

    public static LoadTestingPreparationOptions FromConfiguration(IConfiguration configuration, string root)
    {
        var tenant = configuration["LoadTesting:Tenant"] ?? "demobank";
        if (tenant is not ("demobank" or "harborcu"))
            throw new InvalidOperationException("LoadTesting:Tenant must be demobank or harborcu.");
        var workload = configuration["LoadTesting:Workload"] ?? "deposit";
        if (workload is not ("deposit" or "eod"))
            throw new InvalidOperationException("LoadTesting:Workload must be deposit or eod.");
        var profile = configuration["LoadTesting:Profile"] ?? "smoke";
        if (profile is not ("smoke" or "stepped"))
            throw new InvalidOperationException("LoadTesting:Profile must be smoke or stepped.");
        var amount = configuration["LoadTesting:Amount"] ?? "1.25";
        if (!decimal.TryParse(amount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsedAmount) ||
            parsedAmount is < 0.01m or > 1_000m || decimal.Round(parsedAmount, 2) != parsedAmount)
            throw new InvalidOperationException("LoadTesting:Amount must be 0.01–1,000.00 with at most two decimal places.");
        var defaultAccounts = workload == "deposit" && profile == "stepped" ? SteppedPeakVus : 4;
        var accounts = Number("SeedAccounts", defaultAccounts, 1, SteppedPeakVus);
        if (workload == "deposit" && profile == "stepped" && accounts < SteppedPeakVus)
            throw new InvalidOperationException("Stepped deposit runs need LoadTesting:SeedAccounts=100 so every active VU has a distinct account.");
        var timeout = Number("SeedWaitTimeoutSeconds", 120, 1, 600);
        var set = configuration["LoadTesting:SeedSet"];
        if (set is null)
            set = "launch-" + Guid.NewGuid().ToString("N")[..24];
        if (!Regex.IsMatch(set, @"\A[a-z0-9][a-z0-9-]{0,31}\z"))
            throw new InvalidOperationException("LoadTesting:SeedSet must be 1–32 lowercase ASCII letters, digits or hyphens.");
        var date = configuration["LoadTesting:BusinessDate"];
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,
            TimeZoneInfo.FindSystemTimeZoneById("America/New_York")).DateTime);
        if (date is not null && (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var parsed) || parsed == DateOnly.MinValue || parsed > today))
            throw new InvalidOperationException("LoadTesting:BusinessDate must be yyyy-MM-dd, non-default and no later than today in America/New_York.");
        var tokenFile = configuration["LoadTesting:TokenFilePath"] ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".corebanking-load-tests", "tokens.json");
        if (!Path.IsPathFullyQualified(tokenFile))
            throw new InvalidOperationException("LoadTesting:TokenFilePath must be an absolute private path outside the repository.");
        tokenFile = Path.GetFullPath(tokenFile);
        var relative = Path.GetRelativePath(Path.GetFullPath(root), tokenFile);
        if (relative != ".." && !relative.StartsWith("../", StringComparison.Ordinal) && !Path.IsPathFullyQualified(relative))
            throw new InvalidOperationException("LoadTesting:TokenFilePath must be outside the repository.");
        return new(tenant, accounts, set, date, timeout, tokenFile, workload, profile,
            parsedAmount.ToString("0.00", CultureInfo.InvariantCulture));

        int Number(string name, int fallback, int min, int max)
        {
            var value = configuration[$"LoadTesting:{name}"];
            if (value is null) return fallback;
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < min || number > max)
                throw new InvalidOperationException($"LoadTesting:{name} must be between {min} and {max}.");
            return number;
        }
    }

    public string[] RefreshArguments(int minimumLifetimeSeconds = 5) =>
        ["run", "--file", "scripts/load-testing/refresh_tokens.cs", "--", Tenant,
            "--non-interactive", "--token-file", TokenFilePath,
            "--minimum-lifetime-seconds", minimumLifetimeSeconds.ToString(CultureInfo.InvariantCulture)];

    public string[] SeedArguments() =>
        ["run", "--file", "scripts/load-testing/seed.cs", "--", Tenant,
            "--accounts", Accounts.ToString(CultureInfo.InvariantCulture), "--seed-set", SeedSet,
            "--wait-timeout", WaitTimeout.ToString(CultureInfo.InvariantCulture), "--token-file", TokenFilePath,
            .. BusinessDate is null ? Array.Empty<string>() : ["--business-date", BusinessDate]];
}
