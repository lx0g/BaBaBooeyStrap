namespace BaBaBooeyStrap.Integrations.Discord;

public record DiscordActivity(
    string Details,
    string State,
    string? LargeImageKey,
    string? LargeImageText,
    string? SmallImageKey,
    string? SmallImageText,
    long? StartTimestamps,
    string? JoinSecret,
    string? DeepLinkUrl
);

public sealed record RobloxPlaceMetadata(
    long PlaceId,
    long? UniverseId,
    string Name,
    string? IconUrl
);

public interface IDiscordRpcService : IDisposable
{
    bool IsConnected { get; }
    Task<bool> ConnectAsync(CancellationToken ct = default);
    Task UpdatePresenceAsync(DiscordActivity activity, CancellationToken ct = default);
    Task ClearPresenceAsync(CancellationToken ct = default);
    void Disconnect();
    Task DisconnectAsync()
    {
        Disconnect();
        return Task.CompletedTask;
    }

    Task<RobloxPlaceMetadata?> ResolveGameMetadataAsync(long placeId, CancellationToken ct = default) =>
        Task.FromResult<RobloxPlaceMetadata?>(null);

    Task UpdatePresenceForPlaceAsync(
        long placeId,
        string? jobId = null,
        string? serverDetails = null,
        string? accountName = null,
        long? startTimestamp = null,
        string? accessCode = null,
        string? launchData = null,
        CancellationToken ct = default)
    {
        string details = string.IsNullOrWhiteSpace(accountName)
            ? $"Playing Place {placeId}"
            : $"Playing Place {placeId} ({accountName.Trim()})";
        string state = string.IsNullOrWhiteSpace(serverDetails) ? "In Game" : serverDetails.Trim();
        string deepLink = DiscordIpcProtocol.BuildRobloxDeepLink(placeId.ToString(), jobId, accessCode, launchData);
        return UpdatePresenceAsync(
            new DiscordActivity(
                details,
                state,
                null,
                null,
                null,
                null,
                startTimestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                jobId,
                deepLink),
            ct);
    }
}
