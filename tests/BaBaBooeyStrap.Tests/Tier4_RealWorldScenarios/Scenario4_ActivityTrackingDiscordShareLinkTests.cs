using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Discord;
using BaBaBooeyStrap.Integrations.Matchmaking;
using BaBaBooeyStrap.Integrations.Watcher;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier4_RealWorldScenarios;

[Trait("Tier", "Tier4")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F12")]
[Trait("Feature", "F13")]
public sealed class Scenario4_ActivityTrackingDiscordShareLinkTests
{
    private static ActivityWatcherOptions FastWatcherOptions() => new()
    {
        PollInterval = TimeSpan.FromMilliseconds(15),
        RpcRateLimit = TimeSpan.Zero,
        DirectoryScanWindow = TimeSpan.FromSeconds(15)
    };

    [Fact]
    public async Task Scenario4_VipShareLinkToDiscordRpc_ResolvesLinkAndStreamsJoinPresence()
    {
        // 1. Arrange Web API, Share Link, Game Metadata & Geo Endpoints
        using var sandbox = new TestSandboxPaths();
        var handler = new MockHttpMessageHandler()
            .SetupShareLinkWorkflow("share_code_vip", 1818, "priv-server-777");

        handler.WhenGet("apis.roblox.com/universes/v1/places/1818/universe")
            .RespondWithJson(new { universeId = 551818 });
        handler.WhenGet("games.roblox.com/v1/games?universeIds=551818")
            .RespondWithJson(new { data = new[] { new { id = 551818, name = "Classic Crossroads" } } });
        handler.WhenGet("thumbnails.roblox.com/v1/games/icons?universeIds=551818")
            .RespondWithJson(new { data = new[] { new { targetId = 551818, imageUrl = "https://tr.rbxcdn.com/crossroads.png" } } });
        handler.WhenGet("ipinfo.io/128.116.119.5/json")
            .RespondWithJson(new { ip = "128.116.119.5", country = "US", city = "San Jose", region = "California", loc = "37.3382,-121.8863" });

        using var httpClient = handler.ToHttpClient();
        using var authService = new RobloxAuthService(httpClient);
        using var rovalra = new RoValraService(httpClient);
        var historyStore = new SessionHistoryStore(Path.Combine(sandbox.Base, "session_history.json"));

        // Resolve Share Link (F4)
        var shareResult = await authService.ResolveShareLinkAsync("cookie_unused", "share_code_vip");
        shareResult.PlaceId.Should().Be(1818);
        shareResult.LinkCode.Should().Be("priv-server-777");

        var builder = new PlaceLauncherUriBuilder
        {
            PlaceId = shareResult.PlaceId,
            LinkCode = shareResult.LinkCode
        };
        string launchUrl = builder.BuildPlaceLauncherUrl();
        launchUrl.Should().Contain("linkCode=priv-server-777");
        launchUrl.Should().Contain("placeId=1818");

        // 2. Start Discord IPC Mock Server with custom ClientId
        string pipeName = $"test-ipc-{Guid.NewGuid():N}";
        using var discordServer = new MockDiscordIpcServer(pipeName);
        discordServer.Start();

        await using var rpcClient = new DiscordRpcService(new DiscordRpcOptions
        {
            ClientId = "1310479853992345600",
            PipeNameOverride = pipeName,
            UpdateThrottle = TimeSpan.Zero,
            AutoReconnect = false,
            ResolveGameTitlesViaApi = true
        }, httpClient);
        (await rpcClient.ConnectAsync()).Should().BeTrue();

        // 3. Start Live Log Streaming & Real ActivityWatcher
        string logPath = Path.Combine(sandbox.RobloxLogs, "Player_live_session.log");
        await using var logFs = new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        await using var logStream = new StreamWriter(logFs, Encoding.UTF8) { AutoFlush = true };
        await using var watcher = new ActivityWatcher(options: FastWatcherOptions());

        var joinTcs = new TaskCompletionSource<GameJoinEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var leftTcs = new TaskCompletionSource<GameLeaveEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.GameJoined += (_, e) => joinTcs.TrySetResult(e);
        watcher.GameLeft += (_, e) => leftTcs.TrySetResult(e);

        watcher.StartWatching(logPath);

        // 4. Stream Log Lines into Active Stream
        logStream.WriteLine("2026-12-06T12:30:00.000Z,0.000,0,Info [FLog::Output] Log initialized");
        logStream.WriteLine("2026-12-06T12:30:01.000Z,1.000,0,Info [FLog::Output] ! Joining game 'job-session-789' place 1818 at 10.0.0.1");
        logStream.WriteLine("2026-12-06T12:30:02.000Z,2.000,0,Info [FLog::Network] UDMUX Address = 128.116.119.5, Port = 53640 | RCC Server Address = 10.0.0.1, Port = 53640");
        logStream.WriteLine("2026-12-06T12:30:03.000Z,3.000,0,Info [FLog::Network] serverId: 128.116.119.5|53640");

        var joinEvent = await joinTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        joinEvent.PlaceId.Should().Be("1818");
        joinEvent.ServerIp.Should().Be("128.116.119.5");
        joinEvent.IsUdmux.Should().BeTrue();

        // 5. Matchmaking Geo-Lookup & SessionHistoryStore Persistence
        var geo = await rovalra.ResolveServerLocationAsync(joinEvent.ServerIp);
        geo.Should().NotBeNull();
        string locationBadge = RoValraService.FormatLocationBadge(geo!);
        locationBadge.Should().Contain("San Jose");

        var sessionEntry = new SessionHistoryEntry
        {
            PlaceId = long.Parse(joinEvent.PlaceId),
            GameName = "Classic Crossroads",
            JobId = joinEvent.JobId,
            ServerRegion = geo!.RegionCode,
            EstimatedPingMs = geo!.EstimatedPingMs,
            StartedAtUtc = DateTimeOffset.UtcNow
        };
        await historyStore.RecordSessionStartAsync(sessionEntry);

        // 6. Update Discord Rich Presence with Resolved Game Title & Icon
        await rpcClient.UpdatePresenceForPlaceAsync(
            placeId: 1818,
            jobId: joinEvent.JobId,
            serverDetails: $"{locationBadge} | Server {joinEvent.JobId}",
            accountName: "PlayerMain");

        bool receivedPresence = await discordServer.WaitForMessageAsync(
            msg => msg.Contains("SET_ACTIVITY") &&
                   msg.Contains("Playing Classic Crossroads (PlayerMain)") &&
                   msg.Contains("San Jose") &&
                   msg.Contains("1818"),
            TimeSpan.FromSeconds(3));
        receivedPresence.Should().BeTrue();

        // 7. Disconnect, Record Session End, and Clear Presence
        logStream.WriteLine("2026-12-06T12:35:00.000Z,300.000,0,Info [FLog::Network] Time to disconnect replication data: 0.015");
        await leftTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));

        await historyStore.RecordSessionEndAsync(sessionEntry.SessionId, DateTimeOffset.UtcNow);
        await rpcClient.ClearPresenceAsync();

        bool receivedClear = await discordServer.WaitForMessageAsync(
            msg => msg.Contains("SET_ACTIVITY") && msg.Contains("\"activity\":null"),
            TimeSpan.FromSeconds(3));
        receivedClear.Should().BeTrue();

        var recent = await historyStore.GetRecentAsync(10);
        recent.Should().ContainSingle(e => e.SessionId == sessionEntry.SessionId && e.EndedAtUtc.HasValue);
    }

    [Fact]
    public async Task Scenario4_BloxstrapRpcLogStreaming_ParsesCustomRpcCommandsAndUpdatesRichPresence()
    {
        string pipeName = $"test-ipc-{Guid.NewGuid():N}";
        using var discordServer = new MockDiscordIpcServer(pipeName);
        discordServer.Start();

        await using var rpcClient = new DiscordRpcService(new DiscordRpcOptions
        {
            PipeNameOverride = pipeName,
            UpdateThrottle = TimeSpan.Zero,
            AutoReconnect = false,
            ResolveGameTitlesViaApi = false
        });
        (await rpcClient.ConnectAsync()).Should().BeTrue();

        using var env = new MockRobloxEnvironment();
        using var logStream = env.CreateActiveLogStream("Player_bloxstrap_rpc.log");
        await using var watcher = new ActivityWatcher(options: FastWatcherOptions());

        var rpcTcs = new TaskCompletionSource<BloxstrapRpcEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.BloxstrapRpcReceived += (_, args) => rpcTcs.TrySetResult(args);

        watcher.StartWatching(logStream.FilePath);

        // Stream custom BloxstrapRPC command from game
        logStream.WriteLine("[FLog::Output] [BloxstrapRPC] {\"command\":\"SetRichPresence\",\"data\":{\"details\":\"Speedrunning World 1\",\"state\":\"Level 5 Complete\"}}");

        var rpcArgs = await rpcTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        using var doc = JsonDocument.Parse(rpcArgs.RawJson);
        var dataElem = doc.RootElement.GetProperty("data");
        string details = dataElem.GetProperty("details").GetString()!;
        string state = dataElem.GetProperty("state").GetString()!;

        await rpcClient.UpdatePresenceAsync(new DiscordActivity(details, state, null, null, null, null, null, null, null));

        bool receivedOnDiscord = await discordServer.WaitForMessageAsync(
            msg => msg.Contains("Speedrunning World 1") && msg.Contains("Level 5 Complete"),
            TimeSpan.FromSeconds(3));

        receivedOnDiscord.Should().BeTrue();
    }

    [Fact]
    public async Task Scenario4_RoValraGeoLocation_EnrichesPresenceWithCountryFlagAndCityBadge()
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("ipinfo.io/128.116.119.5/json")
            .RespondWithJson(new { ip = "128.116.119.5", country = "US", city = "San Jose", region = "California" });
        handler.WhenGet("ipinfo.io/185.10.10.1/json")
            .RespondWithJson(new { ip = "185.10.10.1", country = "GB", city = "London", region = "England" });
        handler.WhenGet("ipinfo.io/194.12.12.1/json")
            .RespondWithJson(new { ip = "194.12.12.1", country = "DE", city = "Frankfurt", region = "Hesse" });
        handler.WhenGet("ipinfo.io/133.1.1.1/json")
            .RespondWithJson(new { ip = "133.1.1.1", country = "JP", city = "Tokyo", region = "Kanto" });

        handler.WhenGet("games.roblox.com/v1/games/1818/servers/0").RespondWithJson(new
        {
            data = new[]
            {
                new { id = "srv-slow", playing = 4, maxPlayers = 10, ping = 140, fps = 60.0 },
                new { id = "srv-fast", playing = 3, maxPlayers = 10, ping = 19, fps = 60.0 }
            }
        });
        handler.WhenGet("https://ipinfo.io/json").RespondWithStatus(HttpStatusCode.BadGateway);

        using var httpClient = handler.ToHttpClient();
        using var rovalra = new RoValraService(httpClient);

        var geoUS = await rovalra.ResolveServerLocationAsync("128.116.119.5");
        var geoGB = await rovalra.ResolveServerLocationAsync("185.10.10.1");
        var geoDE = await rovalra.ResolveServerLocationAsync("194.12.12.1");
        var geoJP = await rovalra.ResolveServerLocationAsync("133.1.1.1");

        RoValraService.FormatLocationBadge(geoUS!).Should().Be("🇺🇸 San Jose");
        RoValraService.FormatLocationBadge(geoGB!).Should().Be("🇬🇧 London");
        RoValraService.FormatLocationBadge(geoDE!).Should().Be("🇩🇪 Frankfurt");
        RoValraService.FormatLocationBadge(geoJP!).Should().Be("🇯🇵 Tokyo");

        var hop = await rovalra.FindLowestPingServerAsync(1818, currentJobId: "srv-slow");
        hop.Should().NotBeNull();
        hop!.ServerId.Should().Be("srv-fast");
        hop.PingMs.Should().Be(19);
    }

    [Fact]
    public async Task Scenario4_GameDisconnectAndLeave_FiresGameLeftAndClearsDiscordPresenceSafely()
    {
        string pipeName = $"test-ipc-{Guid.NewGuid():N}";
        using var discordServer = new MockDiscordIpcServer(pipeName);
        discordServer.Start();

        await using var rpcClient = new DiscordRpcService(new DiscordRpcOptions
        {
            PipeNameOverride = pipeName,
            UpdateThrottle = TimeSpan.Zero,
            AutoReconnect = false,
            ResolveGameTitlesViaApi = false
        });
        (await rpcClient.ConnectAsync()).Should().BeTrue();

        using var env = new MockRobloxEnvironment();
        using var logStream = env.CreateActiveLogStream("Player_leave_test.log");
        await using var watcher = new ActivityWatcher(options: FastWatcherOptions());

        var joinTcs = new TaskCompletionSource<GameJoinEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var leftTcs = new TaskCompletionSource<GameLeaveEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.GameJoined += (_, e) => joinTcs.TrySetResult(e);
        watcher.GameLeft += (_, e) => leftTcs.TrySetResult(e);

        watcher.StartWatching(logStream.FilePath);

        logStream.WriteLine("2026-12-06T12:30:00.000Z,0.000,0,Info [FLog::Output] Log initialized");
        logStream.WriteLine("2026-12-06T12:30:01.000Z,1.000,0,Info [FLog::Output] ! Joining game 'job-leave-active' place 1818 at 128.116.10.1");
        logStream.WriteLine("2026-12-06T12:30:02.000Z,2.000,0,Info [FLog::Network] serverId: 128.116.10.1|53640");
        await joinTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));

        await rpcClient.UpdatePresenceAsync(new DiscordActivity("Playing Game", "In Session", null, null, null, null, null, null, null));
        (await discordServer.WaitForMessageAsync(msg => msg.Contains("Playing Game"), TimeSpan.FromSeconds(2))).Should().BeTrue();

        logStream.WriteLine("2026-12-06T13:00:00.000Z,100.000,0,Info [FLog::Network] Time to disconnect replication data: 0.042");
        await leftTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));

        await rpcClient.ClearPresenceAsync();

        bool receivedClear = await discordServer.WaitForMessageAsync(
            msg => msg.Contains("SET_ACTIVITY") && msg.Contains("\"activity\":null"),
            TimeSpan.FromSeconds(3));

        receivedClear.Should().BeTrue();
    }
}
