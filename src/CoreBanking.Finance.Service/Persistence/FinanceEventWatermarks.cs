using JasperFx.Events;

namespace CoreBanking.Finance.Service.Persistence;

public static class FinanceEventWatermarks
{
    public static long LatestSequence<TEvent>(IEnumerable<IEvent> events) =>
        events.Where(@event => @event.Data is TEvent)
            .Select(@event => @event.Sequence)
            .DefaultIfEmpty()
            .Max();
}
