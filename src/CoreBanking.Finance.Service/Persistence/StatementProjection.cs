using JasperFx.Events;
using Marten.Events.Aggregation;
using Marten.Events.Projections;

namespace CoreBanking.Finance.Service.Persistence;

public sealed class StatementReadModel
{
    public Guid Id { get; set; }
    public string TenantId { get; set; } = string.Empty;
    public Guid AccountId { get; set; }
    public Guid ProductId { get; set; }
    public int ProductVersion { get; set; }
    public string Currency { get; set; } = string.Empty;
    public DateOnly PeriodStart { get; set; }
    public DateOnly PeriodEnd { get; set; }
    public int CurrentRevision { get; set; }
    public long ProjectionPosition { get; set; }
    public DateTimeOffset? LastProjectedAt { get; set; }
    public StatementBalanceSnapshot? Balances { get; set; }
    public List<StatementRevisionIssuedEvent> Revisions { get; set; } = [];
}

public sealed class StatementProjection : SingleStreamProjection<StatementReadModel, Guid>
{
    public StatementReadModel Create(IEvent<StatementRevisionIssuedEvent> @event) =>
        From(@event);

    public void Apply(IEvent<StatementRevisionIssuedEvent> @event, StatementReadModel model)
    {
        var issued = @event.Data;
        model.TenantId = issued.TenantId;
        model.AccountId = issued.AccountId;
        model.ProductId = issued.ProductId;
        model.ProductVersion = issued.ProductVersion;
        model.Currency = issued.Currency;
        model.PeriodStart = issued.PeriodStart;
        model.PeriodEnd = issued.PeriodEnd;
        model.CurrentRevision = issued.Revision;
        model.Balances = issued.Balances;
        model.ProjectionPosition = @event.Sequence;
        model.LastProjectedAt = @event.Timestamp;
        model.Revisions.Add(issued);
    }

    private static StatementReadModel From(IEvent<StatementRevisionIssuedEvent> @event)
    {
        var issued = @event.Data;
        return new StatementReadModel
        {
            Id = issued.StatementId,
            TenantId = issued.TenantId,
            AccountId = issued.AccountId,
            ProductId = issued.ProductId,
            ProductVersion = issued.ProductVersion,
            Currency = issued.Currency,
            PeriodStart = issued.PeriodStart,
            PeriodEnd = issued.PeriodEnd,
            CurrentRevision = issued.Revision,
            Balances = issued.Balances,
            ProjectionPosition = @event.Sequence,
            LastProjectedAt = @event.Timestamp,
            Revisions = [issued]
        };
    }
}
