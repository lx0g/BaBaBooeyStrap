namespace BaBaBooeyStrap.Core.Models;

public sealed class SessionHistoryEntry
{
    public string SessionId { get; set; } = Guid.NewGuid().ToString("N");
    public Guid? AccountId { get; set; }
    public string? AccountUsername { get; set; }
    public long PlaceId { get; set; }
    public long? UniverseId { get; set; }
    public string? GameName { get; set; }
    public string? JobId { get; set; }
    public string? ServerRegion { get; set; }
    public DateTimeOffset? ServerStartedAtUtc { get; set; }
    public int? EstimatedPingMs { get; set; }
    public DateTimeOffset StartedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? EndedAtUtc { get; set; }
    public int? ProcessId { get; set; }
}
