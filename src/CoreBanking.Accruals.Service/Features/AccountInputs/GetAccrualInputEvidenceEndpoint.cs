using System.Globalization;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine.Http;

namespace CoreBanking.Accruals.Service.Features;

public static class GetAccrualInputEvidenceEndpoint
{
    [WolverineGet("/api/tenants/{tenantId}/accruals/accounts/{accountId:guid}/input-status")]
    [Authorize(Policy = BankAuthentication.Policies.Operations)]
    public static async Task<IResult> Get(Guid accountId, HttpContext http, IQuerySession session,
        TimeProvider clock, CancellationToken token)
    {
        if (!TryParse(http.Request.Query, out var query)) return Results.BadRequest(new { error = "Invalid dated source input query." });
        var snapshot = await session.LoadAsync<AccrualAccountSnapshot>(accountId, token);
        return Results.Ok(Observe(accountId, query!, snapshot, clock.GetUtcNow()));
    }

    public static bool TryParse(IQueryCollection values, out AccrualInputEvidenceQuery? query)
    {
        query = null;
        if (values.Any(p => p.Value.Count != 1 || p.Key is not ("businessDate" or "sourceEventIds")) ||
            !DateOnly.TryParseExact(values["businessDate"], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return false;
        var csv = values["sourceEventIds"].FirstOrDefault() ?? "";
        // At most 100 canonical GUIDs including percent-encoded separators.
        if (csv.Length > 3699 || Uri.EscapeDataString(csv).Length > 3897) return false;
        var ids = new List<Guid>();
        if (csv.Length != 0)
            foreach (var text in csv.Split(','))
            {
                if (!Guid.TryParseExact(text, "D", out var id)) return false;
                ids.Add(id);
            }
        query = new(date, ids);
        return query.IsValid();
    }

    public static AccrualInputEvidenceResponse Observe(Guid accountId, AccrualInputEvidenceQuery query,
        AccrualAccountSnapshot? snapshot, DateTimeOffset now)
    {
        var opening = snapshot is not null && snapshot.OpeningBusinessDate <= query.BusinessDate;
        var recorded = snapshot?.Transactions.Where(t => t.BusinessDate <= query.BusinessDate)
            .Select(t => t.SourceEventId).ToHashSet() ?? [];
        // AccountOpened's validated source identity is the account ID, not a stream's max version.
        if (opening) recorded.Add(accountId);
        var observed = query.SourceEventIds.Where(recorded.Contains).ToArray();
        return new(accountId, opening, opening ? snapshot!.OpeningBusinessDate : null,
            opening ? snapshot!.Terms?.ProductId : null, opening ? snapshot!.Terms?.ProductVersion : null,
            opening ? snapshot!.Currency : null, observed, query.SourceEventIds.Where(id => !recorded.Contains(id)).ToArray(), now,
            opening ? snapshot!.OpeningBalance : null, opening ? snapshot!.Terms : null);
    }
}
