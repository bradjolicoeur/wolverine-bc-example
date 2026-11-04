using System.Globalization;
using CoreBanking.Party.Api.Persistence;
using CoreBanking.ServiceDefaults;
using Marten;
using Marten.Linq;
using Microsoft.AspNetCore.Authorization;
using Wolverine.Http;

namespace CoreBanking.Party.Api.Features;

public static class PartyDirectoryEndpoints
{
    private static readonly HashSet<string> AllowedQueryParameters = new(StringComparer.Ordinal)
    {
        "query", "eligibility", "page", "pageSize"
    };

    [WolverineGet("/api/tenants/{tenantId}/parties")]
    [Authorize(Policy = BankAuthentication.Policies.StaffDirectoryRead)]
    public static async Task<IResult> List(HttpRequest request, IQuerySession session, CancellationToken cancellationToken)
    {
        if (!TryReadQuery(request, out var query)) return Results.BadRequest(new { error = "Invalid directory query." });

        var normalizedQuery = PartyDirectoryMaterializer.NormalizeName(query!.Query);
        var matches = session.Query<PartyDirectoryEntry>().Where(entry =>
            entry.DisplayNameNormalized.Contains(normalizedQuery) ||
            entry.LegalNameNormalized.Contains(normalizedQuery) ||
            entry.TradingNameNormalized.Contains(normalizedQuery) ||
            entry.SyntheticNameNormalized.Contains(normalizedQuery));

        if (query.Eligibility != PartyDirectoryEligibility.All)
        {
            var eligibility = query.Eligibility.ToString();
            matches = matches.Where(entry => entry.Eligibility == eligibility);
        }

        var totalItems = await matches.CountAsync(cancellationToken);
        var entries = await matches
            .OrderBy(entry => entry.DisplayNameNormalized)
            .ThenBy(entry => entry.Id)
            .Skip((int)((long)(query.Page - 1) * query.PageSize))
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);
        var items = entries.Select(ToItem).ToArray();
        var page = new PartyDirectoryPage<PartyDirectoryItem>(items, query.Page, query.PageSize,
            totalItems, (long)query.Page * query.PageSize < totalItems,
            new PartyDirectoryFreshness(DateTimeOffset.UtcNow));
        return Results.Ok(page);
    }

    [WolverineGet("/api/tenants/{tenantId}/parties/{partyId:guid}/summary")]
    [Authorize(Policy = BankAuthentication.Policies.StaffDirectoryRead)]
    public static async Task<IResult> Summary(Guid partyId, IQuerySession session, CancellationToken cancellationToken)
    {
        var entry = await session.LoadAsync<PartyDirectoryEntry>(partyId, cancellationToken);
        return entry is null
            ? Results.NotFound()
            : Results.Ok(ToSummary(entry, new PartyDirectoryFreshness(DateTimeOffset.UtcNow)));
    }

    private static bool TryReadQuery(HttpRequest request, out PartyDirectoryQuery? query)
    {
        query = null;
        if (request.Query.Keys.Any(key => !AllowedQueryParameters.Contains(key)) ||
            request.Query.Any(pair => pair.Value.Count != 1)) return false;

        var name = request.Query["query"].ToString();
        var eligibilityText = request.Query["eligibility"].ToString();
        var eligibility = !request.Query.ContainsKey("eligibility")
            ? PartyDirectoryEligibility.Eligible
            : eligibilityText switch
            {
                "eligible" => PartyDirectoryEligibility.Eligible,
                "pending" => PartyDirectoryEligibility.Pending,
                "ineligible" => PartyDirectoryEligibility.Ineligible,
                "all" => PartyDirectoryEligibility.All,
                _ => (PartyDirectoryEligibility)(-1)
            };

        var page = ParsePositiveInt(request.Query, "page", 1);
        var pageSize = ParsePositiveInt(request.Query, "pageSize", 20);
        if (page is null || pageSize is null) return false;

        var candidate = new PartyDirectoryQuery(name, eligibility, page.Value, pageSize.Value);
        if (!candidate.IsValid()) return false;
        query = candidate;
        return true;
    }

    private static int? ParsePositiveInt(IQueryCollection values, string name, int fallback)
    {
        if (!values.ContainsKey(name)) return fallback;
        var value = values[name].ToString();
        if (string.IsNullOrEmpty(value)) return null;
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private static PartyDirectoryItem ToItem(PartyDirectoryEntry entry) => new(
        entry.Id, entry.DisplayName, entry.SyntheticDocumentReference, entry.Locality,
        entry.MaskedReference, entry.Eligibility, entry.DirectoryRevision, entry.EligibilityDecisionAt);

    private static PartySummaryResponse ToSummary(PartyDirectoryEntry entry, PartyDirectoryFreshness freshness) => new(
        entry.Id, entry.DisplayName, entry.SyntheticDocumentReference, entry.Locality,
        entry.MaskedReference, entry.Eligibility, entry.DirectoryRevision, entry.EligibilityDecisionAt, freshness);
}
