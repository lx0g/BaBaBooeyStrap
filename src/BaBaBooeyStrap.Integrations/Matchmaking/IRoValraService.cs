namespace BaBaBooeyStrap.Integrations.Matchmaking;

public record ServerLocationInfo(
    string Ip,
    string City,
    string Region,
    string Country,
    string RegionCode,
    double Latitude,
    double Longitude,
    int EstimatedPingMs
);

public sealed record PublicServerInfo(string Id, int Playing, int MaxPlayers, int? PingMs)
{
    public int AvailableSlots => Math.Max(0, MaxPlayers - Playing);
}

public enum ServerBrowserSortOrder
{
    Desc = 0,
    Asc = 1
}

public sealed record ServerBrowserQuery(
    int LimitPerPage = 100,
    int MaxPages = 3,
    int MinAvailableSlots = 1,
    bool ExcludeFullGames = true,
    bool SortByPing = false,
    ServerBrowserSortOrder SortOrder = ServerBrowserSortOrder.Desc,
    string? Cursor = null,
    bool EnrichRegions = false);

public sealed record PublicServerBrowserEntry(
    string Id,
    int Playing,
    int MaxPlayers,
    int? PingMs,
    double? Fps,
    string? RegionCode = null,
    string? CountryCode = null)
{
    public int AvailableSlots => Math.Max(0, MaxPlayers - Playing);
}

public sealed record ServerBrowserPage(
    IReadOnlyList<PublicServerBrowserEntry> Servers,
    string? NextCursor,
    int PagesFetched,
    string? ErrorCode = null);

public sealed record ServerHopResult(
    string ServerId,
    int Playing,
    int MaxPlayers,
    int? PingMs,
    string? RegionCode,
    string SelectionSource);

public interface IRoValraService
{
    Task<IReadOnlyList<PublicServerInfo>> GetPublicServersAsync(long placeId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<PublicServerInfo>>([]);

    Task<ServerLocationInfo?> ResolveServerLocationAsync(string ip, CancellationToken ct = default);

    Task<string?> GetBetterMatchmakingServerIdAsync(
        long placeId,
        bool randomize = false,
        CancellationToken ct = default) => Task.FromResult<string?>(null);

    Task<string?> GetBetterMatchmakingServerIdAsync(
        long placeId,
        bool randomize,
        int requiredSlots,
        IReadOnlySet<string>? excludedServerIds = null,
        CancellationToken ct = default) => GetBetterMatchmakingServerIdAsync(placeId, randomize, ct);

    Task<IReadOnlyList<string?>> AllocateBetterMatchmakingServersAsync(
        long placeId,
        int accountCount,
        bool randomize = false,
        CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string?>>(new string?[Math.Max(0, accountCount)]);

    Task<ServerBrowserPage> BrowsePublicServersAsync(
        long placeId,
        ServerBrowserQuery? query = null,
        CancellationToken ct = default) =>
        Task.FromResult(new ServerBrowserPage(Array.Empty<PublicServerBrowserEntry>(), null, 0));

    Task<int?> ProbeEndpointRttAsync(
        string hostOrIp,
        int port = 443,
        int timeoutMs = 1000,
        CancellationToken ct = default) =>
        Task.FromResult<int?>(null);

    Task<ServerHopResult?> FindLowestPingServerAsync(
        long placeId,
        string? currentJobId = null,
        int minAvailableSlots = 1,
        CancellationToken ct = default) =>
        Task.FromResult<ServerHopResult?>(null);
}
