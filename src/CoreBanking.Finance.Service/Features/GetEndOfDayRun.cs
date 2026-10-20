using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine.Http;

namespace CoreBanking.Finance.Service.Features;

public sealed record GetEndOfDayRunResponse(
    Guid JobId, string TenantId, DateTimeOffset RequestedAt, string ServiceActorId,
    string ServiceSubjectId, string ServiceIssuer, string InitiatorActor, string InitiatorSubjectId, string InitiatorIssuer);

public static class GetEndOfDayRunEndpoint
{
    [WolverineGet("/api/ops/eod/{jobId:guid}")]
    [Authorize(Policy = BankAuthentication.Policies.Operations)]
    public static async Task<IResult> Get(Guid jobId, IQuerySession session, CancellationToken cancellationToken)
    {
        var run = await session.Events.AggregateStreamAsync<EndOfDayRun>(jobId, token: cancellationToken);
        return run is null ? Results.NotFound() : Results.Ok(new GetEndOfDayRunResponse(
            run.Id, run.TenantId, run.RequestedAt, run.ServiceActorId, run.ServiceSubjectId, run.ServiceIssuer,
            run.InitiatorActor, run.InitiatorSubjectId, run.InitiatorIssuer));
    }
}
