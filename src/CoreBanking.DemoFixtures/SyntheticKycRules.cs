namespace CoreBanking.DemoFixtures;

/// <summary>NON-PRODUCTION simulation only. Never supply real identity data or use as KYC advice.</summary>
public static class SyntheticKycRules
{
    public static bool IsSynthetic(string? name, string? document) =>
        name is { Length: > 10 and <= 128 } && name.StartsWith("SYNTHETIC ", StringComparison.Ordinal) &&
        document is { Length: > 5 and <= 128 } && document.StartsWith("DEMO-", StringComparison.Ordinal) &&
        !name.Any(char.IsControl) && !document.Any(char.IsControl);

    public static SyntheticKycDecision Evaluate(string name, string document)
    {
        if (!IsSynthetic(name, document)) throw new ArgumentException("Only explicitly synthetic demo fixtures are accepted.");
        var approved = document.StartsWith("DEMO-APPROVE-", StringComparison.Ordinal);
        return new(approved, approved ? "SYNTHETIC_APPROVED" : "SYNTHETIC_REJECTED");
    }
}

public sealed record SyntheticKycDecision(bool Approved, string ReasonCode);
