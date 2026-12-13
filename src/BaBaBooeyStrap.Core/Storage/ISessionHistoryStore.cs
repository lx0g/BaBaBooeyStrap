using BaBaBooeyStrap.Core.Models;

namespace BaBaBooeyStrap.Core.Storage;

public interface ISessionHistoryStore
{
    Task RecordSessionStartAsync(SessionHistoryEntry entry, CancellationToken ct = default);

    Task RecordSessionEndAsync(string sessionId, DateTimeOffset endUtc, CancellationToken ct = default);

    Task RecordServerStartAsync(string sessionId, DateTimeOffset serverStart, CancellationToken ct = default);

    Task<IReadOnlyList<SessionHistoryEntry>> GetRecentAsync(int limit = 50, CancellationToken ct = default);
}
