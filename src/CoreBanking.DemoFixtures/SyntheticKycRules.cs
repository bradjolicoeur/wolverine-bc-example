namespace CoreBanking.DemoFixtures;

/// <summary>NON-PRODUCTION simulation only. Never supply real identity data or use as KYC advice.</summary>
public static class SyntheticKycRules
{
    public static bool IsValidInput(string? name, string? document) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 128 &&
        !string.IsNullOrWhiteSpace(document) && document.Length <= 128 &&
        !name.Any(char.IsControl) && !document.Any(char.IsControl);

    public static SyntheticKycDecision Evaluate(string name, string document)
    {
        if (!IsValidInput(name, document)) throw new ArgumentException("A name and document reference of at most 128 characters, without control characters, are required.");
        var approved = document.StartsWith("DEMO-APPROVE-", StringComparison.Ordinal);
        return new(approved, approved ? "SYNTHETIC_APPROVED" : "SYNTHETIC_REJECTED");
    }
}

public sealed record SyntheticKycDecision(bool Approved, string ReasonCode);
