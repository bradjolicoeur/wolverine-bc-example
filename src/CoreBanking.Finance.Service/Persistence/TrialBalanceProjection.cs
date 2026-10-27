using JasperFx.Events;
using Marten.Events.Aggregation;
using Marten.Events.Projections;

namespace CoreBanking.Finance.Service.Persistence;

public sealed class TrialBalanceReadModel
{
    public const string ProjectionId = "tenant-trial-balance";

    public string Id { get; set; } = ProjectionId;
    public Dictionary<string, Dictionary<string, decimal>> Balances { get; set; } = new(StringComparer.Ordinal);
    public long ProjectionPosition { get; set; }
    public DateTimeOffset? LastProjectedAt { get; set; }
}

public sealed class TrialBalanceProjection : MultiStreamProjection<TrialBalanceReadModel, string>
{
    public TrialBalanceProjection()
    {
        Identity<GLJournalPosted>(_ => TrialBalanceReadModel.ProjectionId);
    }

    public TrialBalanceReadModel Create(IEvent<GLJournalPosted> @event)
    {
        var balance = new TrialBalanceReadModel { Id = TrialBalanceReadModel.ProjectionId };
        Apply(@event, balance);
        return balance;
    }

    public void Apply(IEvent<GLJournalPosted> @event, TrialBalanceReadModel balance)
    {
        var posted = @event.Data;
        foreach (var line in posted.Lines)
        {
            if (!balance.Balances.TryGetValue(posted.Currency, out var accounts))
            {
                accounts = new Dictionary<string, decimal>(StringComparer.Ordinal);
                balance.Balances.Add(posted.Currency, accounts);
            }

            accounts.TryGetValue(line.Account, out var current);
            accounts[line.Account] = current + line.Amount;
        }

        balance.ProjectionPosition = @event.Sequence;
        balance.LastProjectedAt = @event.Timestamp;
    }
}
