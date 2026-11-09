using System.Globalization;
using System.Text;
using CoreBanking.Party.Api.Domain;
using CoreBanking.Party.Api.Features;

namespace CoreBanking.Party.Api.Persistence;

public sealed class PartyDirectoryEntry
{
    public Guid Id { get; set; }
    public string SyntheticName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string DisplayNameNormalized { get; set; } = "";
    public string LegalNameNormalized { get; set; } = "";
    public string TradingNameNormalized { get; set; } = "";
    public string SyntheticNameNormalized { get; set; } = "";
    public string? SyntheticDocumentReference { get; set; }
    public PartyDirectoryLocality? Locality { get; set; }
    public string? MaskedReference { get; set; }
    public string Eligibility { get; set; } = "Pending";
    public int DirectoryRevision { get; set; }
    public DateTimeOffset? EligibilityDecisionAt { get; set; }
}

public static class PartyDirectoryMaterializer
{
    public static PartyDirectoryEntry Create(Guid partyId, PartyProfileData? profile, string syntheticName,
        string? syntheticDocument, string eligibility, DateTimeOffset? eligibilityDecisionAt,
        PartyDirectoryEntry? previous = null)
    {
        var legalName = NormalizeOptional(profile?.LegalName);
        var tradingName = NormalizeOptional(profile?.TradingName);
        var displayName = FirstNonBlank(profile?.PreferredName, profile?.TradingName, profile?.LegalName, syntheticName);
        var primaryAddress = profile?.Addresses?.FirstOrDefault();
        var locality = primaryAddress is null ? null : new PartyDirectoryLocality(primaryAddress.City, primaryAddress.Country);

        return new PartyDirectoryEntry
        {
            Id = partyId,
            SyntheticName = syntheticName,
            DisplayName = displayName,
            DisplayNameNormalized = NormalizeName(displayName),
            LegalNameNormalized = legalName,
            TradingNameNormalized = tradingName,
            SyntheticNameNormalized = NormalizeName(syntheticName),
            SyntheticDocumentReference = previous?.SyntheticDocumentReference ?? MaskDocumentReference(syntheticDocument),
            Locality = locality,
            MaskedReference = previous?.MaskedReference ?? MaskReference(syntheticDocument),
            Eligibility = eligibility,
            DirectoryRevision = previous?.DirectoryRevision ?? 1,
            EligibilityDecisionAt = eligibilityDecisionAt
        };
    }

    public static bool HasSameDirectoryData(PartyDirectoryEntry left, PartyDirectoryEntry right) =>
        left.SyntheticName == right.SyntheticName &&
        left.DisplayName == right.DisplayName &&
        left.DisplayNameNormalized == right.DisplayNameNormalized &&
        left.LegalNameNormalized == right.LegalNameNormalized &&
        left.TradingNameNormalized == right.TradingNameNormalized &&
        left.SyntheticNameNormalized == right.SyntheticNameNormalized &&
        left.SyntheticDocumentReference == right.SyntheticDocumentReference &&
        left.Locality == right.Locality &&
        left.MaskedReference == right.MaskedReference &&
        left.Eligibility == right.Eligibility &&
        left.EligibilityDecisionAt == right.EligibilityDecisionAt;

    public static bool Reconcile(PartyDirectoryEntry current, PartyDirectoryEntry candidate)
    {
        if (HasSameDirectoryData(current, candidate)) return false;
        candidate.DirectoryRevision = checked(current.DirectoryRevision + 1);
        return true;
    }

    public static string NormalizeName(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";

        var decomposed = value.Normalize(NormalizationForm.FormKD);
        var builder = new StringBuilder(decomposed.Length);
        var pendingSpace = false;
        foreach (var character in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(character);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
                continue;
            if (char.IsWhiteSpace(character))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }
            if (pendingSpace) builder.Append(' ');
            pendingSpace = false;
            builder.Append(char.ToLowerInvariant(character));
        }
        return builder.ToString().Normalize(NormalizationForm.FormKC);
    }

    private static string NormalizeOptional(string? value) => NormalizeName(value);

    private static string FirstNonBlank(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? "";

    private static string? MaskDocumentReference(string? document) =>
        string.IsNullOrWhiteSpace(document) ? null :
            $"{(document.StartsWith("DEMO-", StringComparison.Ordinal) ? "DEMO-" : "")}****{(document.Length > 4 ? LastFour(document) : "")}";

    private static string? MaskReference(string? document) =>
        string.IsNullOrWhiteSpace(document) ? null : $"••{(document.Length > 4 ? LastFour(document) : "")}";

    private static string LastFour(string document)
    {
        var suffix = new string(document.Where(char.IsLetterOrDigit).TakeLast(4).ToArray());
        return suffix.ToUpperInvariant();
    }
}
