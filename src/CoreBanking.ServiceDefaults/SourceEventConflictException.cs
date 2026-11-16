namespace CoreBanking.ServiceDefaults;

public sealed class SourceEventConflictException(Guid sourceEventId)
    : Exception($"Source event identity '{sourceEventId:D}' was reused for different business facts.")
{
    public Guid SourceEventId { get; } = sourceEventId;
}
