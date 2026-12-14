using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Networking;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Companion;
using BaBaBooeyStrap.Integrations.Discord;
using BaBaBooeyStrap.Integrations.Matchmaking;
using BaBaBooeyStrap.Integrations.Watcher;
using BaBaBooeyStrap.Integrations.Window;
using BaBaBooeyStrap.Tests.Mocks;

namespace BaBaBooeyStrap.Tests.Integrations;

public sealed class ServerHubAndR4CompanionTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("m3-integrations-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    // =========================================================================
    // 1. ActivityWatcher Concurrent Non-PID Disambiguation & Self-Healing
    // =========================================================================

    [Fact]
    public async Task ActivityWatcher_ConcurrentNonPidLogs_DisambiguatesByEarliestCreationAndRankWithoutSwapping()
    {
        // Case 1: Both logs already exist -> earlier launch picks earliest logA (not newest logB)
        string logDir1 = Path.Combine(_tempDir, "concurrent_logs_existing");
        Directory.CreateDirectory(logDir1);

        DateTime baseUtc = DateTime.UtcNow;
        var logA = Path.Combine(logDir1, "0.650.0_20261203T120000Z_Player_aaa.log");
        var logB = Path.Combine(logDir1, "0.650.0_20261203T120001Z_Player_bbb.log");
        await File.WriteAllTextAsync(logA, "");
        await File.WriteAllTextAsync(logB, "");
        File.SetCreationTimeUtc(logA, baseUtc.AddMilliseconds(100));
        File.SetLastWriteTimeUtc(logA, baseUtc.AddMilliseconds(100));
        File.SetCreationTimeUtc(logB, baseUtc.AddMilliseconds(500));
        File.SetLastWriteTimeUtc(logB, baseUtc.AddMilliseconds(900));

        await using var watcherA = new ActivityWatcher(options: new ActivityWatcherOptions
        {
            ProcessId = 1001,
            ProcessStartedUtc = baseUtc,
            LockToFirstSelectedLogFile = true,
            PollInterval = TimeSpan.FromMilliseconds(15)
        });
        await using var watcherB = new ActivityWatcher(options: new ActivityWatcherOptions
        {
            ProcessId = 1002,
            ProcessStartedUtc = baseUtc.AddMilliseconds(200),
            LockToFirstSelectedLogFile = true,
            PollInterval = TimeSpan.FromMilliseconds(15)
        });

        watcherA.StartWatching(logDir1);
        watcherB.StartWatching(logDir1);

        var sw = Stopwatch.StartNew();
        while ((watcherA.CurrentLogFilePath == null || watcherB.CurrentLogFilePath == null) &&
               sw.Elapsed < TimeSpan.FromSeconds(4))
        {
            await Task.Delay(20);
        }

        watcherA.CurrentLogFilePath.Should().Be(logA);
        watcherB.CurrentLogFilePath.Should().Be(logB);

        await watcherA.StopWatchingAsync();
        await watcherB.StopWatchingAsync();
        watcherA.IsWatching.Should().BeFalse();
        watcherB.IsWatching.Should().BeFalse();

        // Case 2: Both watchers registered before logs exist (watcher B polls before A, must yield log1 to rank-0 A)
        string logDir2 = Path.Combine(_tempDir, "concurrent_logs_yield");
        Directory.CreateDirectory(logDir2);

        DateTime baseUtc2 = DateTime.UtcNow;
        await using var yieldA = new ActivityWatcher(options: new ActivityWatcherOptions
        {
            ProcessId = 1011,
            ProcessStartedUtc = baseUtc2,
            LockToFirstSelectedLogFile = true,
            PollInterval = TimeSpan.FromMilliseconds(15),
            ConcurrentYieldGrace = TimeSpan.FromSeconds(4)
        });
        await using var yieldB = new ActivityWatcher(options: new ActivityWatcherOptions
        {
            ProcessId = 1012,
            ProcessStartedUtc = baseUtc2.AddMilliseconds(200),
            LockToFirstSelectedLogFile = true,
            PollInterval = TimeSpan.FromMilliseconds(15),
            ConcurrentYieldGrace = TimeSpan.FromSeconds(4)
        });

        yieldB.StartWatching(logDir2);
        yieldA.StartWatching(logDir2);
        await Task.Delay(40);

        var log1 = Path.Combine(logDir2, "0.650.0_20261203T120010Z_Player_first.log");
        await File.WriteAllTextAsync(log1, "");
        await Task.Delay(120);
        yieldA.CurrentLogFilePath.Should().Be(log1);
        yieldB.CurrentLogFilePath.Should().BeNull();

        var log2 = Path.Combine(logDir2, "0.650.0_20261203T120011Z_Player_second.log");
        await File.WriteAllTextAsync(log2, "");
        sw.Restart();
        while (yieldB.CurrentLogFilePath == null && sw.Elapsed < TimeSpan.FromSeconds(4))
        {
            await Task.Delay(20);
        }
        yieldB.CurrentLogFilePath.Should().Be(log2);
    }

    [Fact]
    public async Task ActivityWatcher_ExpectedUserIdMismatch_ReleasesWrongLogAndSelfHealsToCorrectUserLog()
    {
        string logDir = Path.Combine(_tempDir, "userid_selfheal");
        Directory.CreateDirectory(logDir);

        DateTime baseUtc = DateTime.UtcNow;
        string wrongLog = Path.Combine(logDir, "0.650.0_20261203T120000Z_Player_wrong.log");
        string rightLog = Path.Combine(logDir, "0.650.0_20261203T120001Z_Player_right.log");

        await File.WriteAllTextAsync(wrongLog, string.Join("\n",
        [
            "! Joining game '11111111-1111-1111-1111-111111111111' place 500 at 128.116.1.1",
            "Report game_join_loadtime: placeid:500 universeid:5000 userid:999999 referral_page:Home",
            "serverId: 128.116.1.1|53000"
        ]) + "\n");
        File.SetCreationTimeUtc(wrongLog, baseUtc.AddMilliseconds(100));

        await File.WriteAllTextAsync(rightLog, string.Join("\n",
        [
            "! Joining game '22222222-2222-2222-2222-222222222222' place 777 at 128.116.2.2",
            "Report game_join_loadtime: placeid:777 universeid:7770 userid:111222 referral_page:Home",
            "serverId: 128.116.2.2|53001"
        ]) + "\n");
        File.SetCreationTimeUtc(rightLog, baseUtc.AddMilliseconds(300));

        await using var watcher = new ActivityWatcher(options: new ActivityWatcherOptions
        {
            ProcessId = 2001,
            ProcessStartedUtc = baseUtc,
            ExpectedUserId = 111222,
            LockToFirstSelectedLogFile = true,
            PollInterval = TimeSpan.FromMilliseconds(15)
        });

        var joinedTcs = new TaskCompletionSource<GameJoinEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var joinedPlaces = new List<string>();
        watcher.GameJoined += (_, args) =>
        {
            joinedPlaces.Add(args.PlaceId);
            if (args.PlaceId == "777")
            {
                joinedTcs.TrySetResult(args);
            }
        };

        watcher.StartWatching(logDir);

        var joined = await joinedTcs.Task.WaitAsync(TimeSpan.FromSeconds(4));
        joined.PlaceId.Should().Be("777");
        joinedPlaces.Should().NotContain("500");
        watcher.CurrentLogFilePath.Should().Be(rightLog);
    }

    // =========================================================================
    // 2. WatcherSession Child PID History Persistence
    // =========================================================================

    [Fact]
    public async Task WatcherSession_ChildClientPidTransition_PersistsChildProcessIdInSessionHistory()
    {
        string logPath = Path.Combine(_tempDir, "session_child_pid.log");
        await File.WriteAllTextAsync(logPath, "");

        string historyPath = Path.Combine(_tempDir, "session_history.json");
        var historyStore = new SessionHistoryStore(historyPath);

        using var watcher = new ActivityWatcher(options: new ActivityWatcherOptions
        {
            PollInterval = TimeSpan.FromMilliseconds(15)
        });

        var joinPublished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.GameJoined += (_, _) => joinPublished.TrySetResult();

        var launcherExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var childExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var fakeMonitor = new ChildFollowProcessMonitor(
            launcherPid: 3000,
            childPid: 3001,
            onWaitLauncher: () => launcherExited.Task,
            onWaitChild: () => childExited.Task);

        var data = new WatcherData
        {
            ProcessId = 3000,
            AccountId = Guid.NewGuid(),
            AccountUsername = "PlayerChildTest",
            LogFile = logPath
        };

        using var session = new WatcherSession(
            data,
            watcher,
            fakeMonitor,
            discordRpc: null,
            windowManipulation: null,
            logger: null,
            gracefulCloseTimeout: TimeSpan.FromMilliseconds(10),
            ownsIntegrations: false,
            historyStore: historyStore,
            authService: null,
            matchmaking: null,
            isRobloxPlayerProcess: pid => pid == 3001);

        var runTask = session.RunAsync();

        // Transition from launcher (3000) to child client (3001) BEFORE game join
        launcherExited.SetResult();
        await Task.Delay(50);

        await File.AppendAllTextAsync(logPath, string.Join("\n",
        [
            "! Joining game 'aaaaaaaa-1111-2222-3333-bbbbbbbbbbbb' place 1818 at 128.116.5.5",
            "serverId: 128.116.5.5|54000"
        ]) + "\n");

        await joinPublished.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(100);

        childExited.SetResult();
        await runTask.WaitAsync(TimeSpan.FromSeconds(3));

        var entries = await historyStore.GetRecentAsync(10);
        entries.Should().ContainSingle();
        entries[0].PlaceId.Should().Be(1818);
        entries[0].ProcessId.Should().Be(3001);
        entries[0].EndedAtUtc.Should().NotBeNull();
    }

    // =========================================================================
    // 3. DiscordRpcOptions & DiscordRpcService API Resolution
    // =========================================================================

    [Fact]
    public async Task DiscordRpcOptions_DefaultsToBaBaBooeyStrapClientId_AndServiceResolvesAndCachesGameName()
    {
        var defaultOptions = new DiscordRpcOptions();
        defaultOptions.ClientId.Should().Be(DiscordRpcOptions.DefaultClientId);
        defaultOptions.ClientId.Should().NotBe("1005469189907173486");

        string whitespacePipe = $"test-whitespace-cid-{Guid.NewGuid():N}";
        using var ipcServer = new MockDiscordIpcServer(whitespacePipe);
        ipcServer.Start();

        var handler = new MockHttpMessageHandler();
        handler.WhenGet("apis.roblox.com/universes/v1/places/189707/universe")
            .RespondWithJson(new { universeId = 424242 });
        handler.WhenGet("games.roblox.com/v1/games?universeIds=424242")
            .RespondWithJson(new { data = new[] { new { id = 424242, name = "Natural Disaster Survival" } } });
        handler.WhenGet("thumbnails.roblox.com/v1/games/icons?universeIds=424242")
            .RespondWithJson(new { data = new[] { new { targetId = 424242, imageUrl = "https://tr.rbxcdn.com/nds-icon.png" } } });

        handler.WhenGet("apis.roblox.com/universes/v1/places/999999/universe")
            .RespondWithStatus(HttpStatusCode.InternalServerError);

        var factory = new TestHttpClientFactory(handler.ToHttpClient());

        await using var service = new DiscordRpcService(
            new DiscordRpcOptions
            {
                ClientId = "   ",
                PipeNameOverride = whitespacePipe,
                UpdateThrottle = TimeSpan.Zero,
                AutoReconnect = false
            },
            factory);

        (await service.ConnectAsync()).Should().BeTrue();
        (await ipcServer.WaitForFrameAsync(
            f => f.Opcode == 0 && f.Json.Contains(DiscordRpcOptions.DefaultClientId),
            TimeSpan.FromSeconds(2))).Should().BeTrue();

        // First call resolves from API
        await service.UpdatePresenceForPlaceAsync(
            placeId: 189707,
            jobId: "job-123",
            serverDetails: "Ashburn, US",
            accountName: "TestUser");

        (await ipcServer.WaitForMessageAsync(m => m.Contains("Playing Natural Disaster Survival (TestUser)"), TimeSpan.FromSeconds(2)))
            .Should().BeTrue();
        string resolvedJson = ipcServer.ReceivedFrames.Last(f => f.Opcode == 1).Json;
        resolvedJson.Should().Contain("https://tr.rbxcdn.com/nds-icon.png");

        int requestsAfterFirst = handler.RecordedRequests.Count;

        // Second call hits cache (zero extra HTTP requests)
        await service.UpdatePresenceForPlaceAsync(placeId: 189707, jobId: "job-456");
        handler.RecordedRequests.Count.Should().Be(requestsAfterFirst);

        // Failing API falls back cleanly to Place {placeId}
        ipcServer.ClearMessages();
        await service.UpdatePresenceForPlaceAsync(placeId: 999999);
        (await ipcServer.WaitForMessageAsync(m => m.Contains("Playing Place 999999"), TimeSpan.FromSeconds(2)))
            .Should().BeTrue();
    }

    // =========================================================================
    // 4. RoValraService Server Browser, RTT Probe & Lowest-Ping Server Hop
    // =========================================================================

    [Fact]
    public async Task RoValraService_ServerBrowserRttProbeAndLowestPingHop_WorkAndFallbackGracefully()
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("https://games.roblox.com/v1/games/1818/servers/0?sortOrder=Desc&excludeFullGames=true&limit=100")
            .RespondWithJson(new
            {
                nextPageCursor = "page2",
                data = new[]
                {
                    new { id = "srv-high-ping", playing = 4, maxPlayers = 10, ping = 140, fps = 59.8 },
                    new { id = "srv-current", playing = 5, maxPlayers = 10, ping = 12, fps = 60.0 }
                }
            });
        handler.WhenGet("https://games.roblox.com/v1/games/1818/servers/0?sortOrder=Desc&excludeFullGames=true&limit=100&cursor=page2")
            .RespondWithJson(new
            {
                nextPageCursor = (string?)null,
                data = new[]
                {
                    new { id = "srv-best-us", playing = 2, maxPlayers = 10, ping = 24, fps = 60.0 },
                    new { id = "srv-full", playing = 10, maxPlayers = 10, ping = 5, fps = 60.0 }
                }
            });

        handler.WhenGet("https://ipinfo.io/json").RespondWithJson(new
        {
            ip = "203.0.113.10",
            city = "Ashburn",
            region = "Virginia",
            country = "US",
            loc = "39.0438,-77.4874"
        });
        handler.WhenGet("apis.rovalra.com/v1/datacenters/list").RespondWithJson(new[]
        {
            new { location = new { country = "US", latLong = new[] { 39.0438, -77.4874 } } }
        });
        handler.WhenGet("apis.rovalra.com/v1/servers/region?place_id=1818&region=US").RespondWithJson(new
        {
            servers = new[]
            {
                new { server_id = "srv-high-ping" },
                new { server_id = "srv-current" },
                new { server_id = "srv-best-us" }
            }
        });

        var factory = new TestHttpClientFactory(handler.ToHttpClient());
        using var service = new RoValraService(factory);

        // 1) Multi-page server browser
        var page = await service.BrowsePublicServersAsync(1818, new ServerBrowserQuery(MaxPages: 3, MinAvailableSlots: 1, SortByPing: true));
        page.PagesFetched.Should().Be(2);
        page.Servers.Select(s => s.Id).Should().Equal("srv-current", "srv-best-us", "srv-high-ping");
        page.Servers[1].Fps.Should().BeApproximately(60.0, 0.01);

        // 2) Lowest-ping server hop excludes currentJobId and ignores full servers
        var hop = await service.FindLowestPingServerAsync(1818, currentJobId: "srv-current", minAvailableSlots: 2);
        hop.Should().NotBeNull();
        hop!.ServerId.Should().Be("srv-best-us");
        hop.PingMs.Should().Be(24);
        hop.SelectionSource.Should().Be("RoValra+Roblox");

        // 3) Fallback to Roblox public server when RoValra fails
        var fallbackHandler = new MockHttpMessageHandler();
        fallbackHandler.WhenGet("https://ipinfo.io/json").RespondWithStatus(HttpStatusCode.BadGateway);
        fallbackHandler.WhenGet("https://games.roblox.com/v1/games/1818/servers/0")
            .RespondWithJson(new
            {
                data = new[]
                {
                    new { id = "srv-a", playing = 2, maxPlayers = 10, ping = 80, fps = 60.0 },
                    new { id = "srv-b", playing = 3, maxPlayers = 10, ping = 31, fps = 60.0 }
                }
            });
        using var fallbackHttp = fallbackHandler.ToHttpClient();
        using var fallbackSvc = new RoValraService(fallbackHttp);
        var fallbackHop = await fallbackSvc.FindLowestPingServerAsync(1818, currentJobId: "srv-a");
        fallbackHop.Should().NotBeNull();
        fallbackHop!.ServerId.Should().Be("srv-b");
        fallbackHop.SelectionSource.Should().Be("RobloxPublicFallback");

        // 4) RTT probe: ICMP success, ICMP null -> TCP fallback, and SSRF guard
        using var probeSvc = new RoValraService(
            httpClient: handler.ToHttpClient(),
            pingProbe: new StubPingProbe(ip => ip == "8.8.8.8" ? 17 : null),
            logger: null,
            clientLatitude: null,
            clientLongitude: null,
            tcpRttProbe: (ip, port, _, _) => Task.FromResult<int?>(ip == "1.1.1.1" && port == 443 ? 29 : null));

        (await probeSvc.ProbeEndpointRttAsync("8.8.8.8")).Should().Be(17);
        (await probeSvc.ProbeEndpointRttAsync("1.1.1.1", port: 443)).Should().Be(29);
        (await probeSvc.ProbeEndpointRttAsync("127.0.0.1")).Should().BeNull();
        (await probeSvc.ProbeEndpointRttAsync("10.0.0.1")).Should().BeNull();
        (await probeSvc.ProbeEndpointRttAsync("localhost")).Should().BeNull();
        (await probeSvc.ProbeEndpointRttAsync("localhost.")).Should().BeNull();
        (await probeSvc.ProbeEndpointRttAsync("printer.local.")).Should().BeNull();
        (await probeSvc.ProbeEndpointRttAsync("metadata.internal.")).Should().BeNull();
    }

    [Fact]
    public async Task RoValraService_GetRegionLatenciesAsync_RejectsTrailingDotLocalhostLocalInternalAndNonPublicIps()
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenAny("/lat").RespondWithJson(new { US_East = 15 });

        using var http = handler.ToHttpClient();
        using var service = new RoValraService(http);

        string[] blockedEndpoints =
        [
            "https://localhost./lat",
            "https://sub.localhost./lat",
            "https://printer.local./lat",
            "https://metadata.internal./lat",
            "https://localhost/lat",
            "https://printer.local/lat",
            "https://metadata.internal/lat",
            "https://127.0.0.1/lat",
            "https://[::1]/lat",
            "https://169.254.169.254/lat",
            "http://apis.rovalra.com/lat"
        ];

        foreach (string endpoint in blockedEndpoints)
        {
            var result = await service.GetRegionLatenciesAsync(endpoint);
            result.Should().BeEmpty($"SSRF endpoint '{endpoint}' must be rejected");
        }

        handler.RecordedRequests.Should().BeEmpty("rejected SSRF endpoints must never issue HTTP requests");

        var allowed = await service.GetRegionLatenciesAsync("https://apis.rovalra.com/lat");
        allowed.Should().ContainKey("US_East").WhoseValue.Should().Be(15);
    }

    // =========================================================================
    // 5. R4 Companion Backend: WasapiAudio, ProcessErgonomics, HudState, Timer
    // =========================================================================

    [Fact]
    public async Task WasapiAudioController_FocusAutoMute_PreservesManualMuteHandlesNullIdsAndIsolatesComErrors()
    {
        var provider = new FakeAudioSessionProvider
        {
            Sessions =
            [
                new FakeAudioSession(101, "sess-101-a", initialMuted: false),
                new FakeAudioSession(101, "", initialMuted: false), // Null/empty sessionId fallback
                new FakeAudioSession(202, "sess-202-manual", initialMuted: true), // User manually muted!
                new FakeAudioSession(303, "sess-303-bg", initialMuted: false),
                new FakeAudioSession(999, "sess-nonroblox", initialMuted: false),
                new FakeAudioSession(404, "sess-404-throwing", initialMuted: false, throwComOnSet: true)
            ]
        };

        var audio = new WasapiAudioController(provider);

        // Focus on 101: 303 gets auto-muted, 202 stays muted, 999 untouched, 404 isolated
        await audio.EnforceFocusAutoMuteAsync(101, new[] { 101, 202, 303 }, autoMuteEnabled: true);
        (await audio.IsProcessMutedAsync(101)).Should().BeFalse();
        (await audio.IsProcessMutedAsync(303)).Should().BeTrue();
        provider.Sessions.Single(s => s.SessionInstanceId == "sess-nonroblox").GetMute().Should().BeFalse();

        // Focus moves to 303: 303 is auto-unmuted, 101 (both sessions) auto-muted, 202 STILL muted
        await audio.EnforceFocusAutoMuteAsync(303, new[] { 101, 202, 303 }, autoMuteEnabled: true);
        (await audio.IsProcessMutedAsync(303)).Should().BeFalse();
        (await audio.IsProcessMutedAsync(101)).Should().BeTrue();
        provider.Sessions.Single(s => s.SessionInstanceId == "sess-202-manual").GetMute().Should().BeTrue();

        // Disable auto-mute: 101 unmuted, 202 remains manually muted
        await audio.EnforceFocusAutoMuteAsync(null, new[] { 101, 202, 303 }, autoMuteEnabled: false);
        (await audio.IsProcessMutedAsync(101)).Should().BeFalse();
        provider.Sessions.Single(s => s.SessionInstanceId == "sess-202-manual").GetMute().Should().BeTrue();

        // Explicit SetProcessMutedAsync
        await audio.SetProcessMutedAsync(101, true);
        (await audio.IsProcessMutedAsync(101)).Should().BeTrue();
    }

    [Fact]
    public async Task WasapiAudioController_ManualOverrideMultiSessionAggregationPruningGuardsAndCancellation()
    {
        var sess101A = new FakeAudioSession(101, "sess-101-a", initialMuted: false);
        var sess101B = new FakeAudioSession(101, "sess-101-b", initialMuted: true);
        var sess202 = new FakeAudioSession(202, "sess-202", initialMuted: false);
        var sessInvalidPid = new FakeAudioSession(0, "sess-zero-pid", initialMuted: false);

        var provider = new FakeAudioSessionProvider
        {
            Sessions = [sess101A, sess101B, sess202, sessInvalidPid]
        };

        var audio = new WasapiAudioController(provider);

        // 1) Multi-session aggregation: one unmuted + one muted -> false; both muted -> true; absent PID -> null
        (await audio.IsProcessMutedAsync(101)).Should().BeFalse();
        (await audio.IsProcessMutedAsync(8888)).Should().BeNull();

        // 2) Auto-mute 202 while 101 is focused, then user manually mutes 202 via SetProcessMutedAsync
        await audio.EnforceFocusAutoMuteAsync(101, new[] { 101, 202 }, autoMuteEnabled: true);
        sess202.GetMute().Should().BeTrue();
        await audio.SetProcessMutedAsync(202, true);

        // Focus moves to 202: manual override cleared _autoMuted, so 202 MUST stay muted while 101 (both sessions) is auto-muted
        await audio.EnforceFocusAutoMuteAsync(202, new[] { 101, 202 }, autoMuteEnabled: true);
        (await audio.IsProcessMutedAsync(202)).Should().BeTrue("manual SetProcessMutedAsync(true) must override prior auto-mute across focus changes");
        (await audio.IsProcessMutedAsync(101)).Should().BeTrue();

        // Disable auto-mute: 101A unmuted, 101B remains manually muted, 202 remains manually muted
        await audio.EnforceFocusAutoMuteAsync(null, new[] { 101, 202 }, autoMuteEnabled: false);
        sess101A.GetMute().Should().BeFalse();
        sess101B.GetMute().Should().BeTrue();
        sess202.GetMute().Should().BeTrue();

        // 3) _autoMuted pruning when an auto-muted session exits and its SessionInstanceId is later reused manually muted
        await audio.SetProcessMutedAsync(202, false);
        await audio.EnforceFocusAutoMuteAsync(101, new[] { 101, 202 }, autoMuteEnabled: true);
        sess202.GetMute().Should().BeTrue();

        provider.Sessions.Remove(sess202);
        await audio.EnforceFocusAutoMuteAsync(101, new[] { 101 }, autoMuteEnabled: true); // prunes "sess-202"

        var reusedSess202 = new FakeAudioSession(202, "sess-202", initialMuted: true);
        provider.Sessions.Add(reusedSess202);
        await audio.EnforceFocusAutoMuteAsync(null, new[] { 101, 202 }, autoMuteEnabled: false);
        reusedSess202.GetMute().Should().BeTrue("pruned stale _autoMuted entry must not unmute a new session");

        // 4) Invalid PID & null guards
        await FluentActions.Awaiting(() => audio.SetProcessMutedAsync(0, true)).Should().ThrowAsync<ArgumentOutOfRangeException>();
        await FluentActions.Awaiting(() => audio.SetProcessMutedAsync(-4, false)).Should().ThrowAsync<ArgumentOutOfRangeException>();
        await FluentActions.Awaiting(() => audio.IsProcessMutedAsync(0)).Should().ThrowAsync<ArgumentOutOfRangeException>();
        await FluentActions.Awaiting(() => audio.IsProcessMutedAsync(-1)).Should().ThrowAsync<ArgumentOutOfRangeException>();
        await FluentActions.Awaiting(() => audio.EnforceFocusAutoMuteAsync(101, null!, true)).Should().ThrowAsync<ArgumentNullException>();

        // 5) CancellationToken mid-iteration cancellation
        using var midCts = new CancellationTokenSource();
        var cancelingProvider = new CancelingAudioSessionProvider(
            [new FakeAudioSession(101, "s1", false), new FakeAudioSession(202, "s2", false)],
            onGetSessions: () => midCts.Cancel());
        var cancelingAudio = new WasapiAudioController(cancelingProvider);

        await FluentActions.Awaiting(() => cancelingAudio.EnforceFocusAutoMuteAsync(101, new[] { 101, 202 }, true, midCts.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        using var preCanceledCts = new CancellationTokenSource();
        preCanceledCts.Cancel();
        await FluentActions.Awaiting(() => audio.SetProcessMutedAsync(101, true, preCanceledCts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
        await FluentActions.Awaiting(() => audio.IsProcessMutedAsync(101, preCanceledCts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task WasapiAudioController_LiveCoreAudioSmoke_DoesNotThrowComCastOrUnauthorizedExceptions()
    {
        var audio = new WasapiAudioController();
        Func<Task> checkMute = async () => _ = await audio.IsProcessMutedAsync(Environment.ProcessId);
        await checkMute.Should().NotThrowAsync();

        await FluentActions.Awaiting(() =>
            audio.EnforceFocusAutoMuteAsync(Environment.ProcessId, new[] { Environment.ProcessId }, autoMuteEnabled: true))
            .Should().NotThrowAsync();
        await FluentActions.Awaiting(() =>
            audio.EnforceFocusAutoMuteAsync(null, Array.Empty<int>(), autoMuteEnabled: false))
            .Should().NotThrowAsync();
    }

    [Fact]
    public async Task ProcessErgonomicsService_AppliesPriorityEcoQoSAndWindowHelpersCorrectly()
    {
        var calls = new List<(int Pid, ProcessPriorityClass Priority, bool EcoQoS)>();
        var interop = new FakeProcessErgonomicsInterop((int pid, ProcessPriorityClass priority, bool eco, out int err) =>
        {
            calls.Add((pid, priority, eco));
            err = 0;
            return true;
        });
        var windowInterop = new FakeWindowInterop();
        nint hwnd = 0x5555;
        windowInterop.Windows[hwnd] = new FakeWindowInterop.WindowRecord(
            User32.WS_OVERLAPPEDWINDOW,
            0,
            new User32.RECT { Left = 50, Top = 60, Right = 850, Bottom = 660 },
            new User32.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 });

        var ergonomics = new ProcessErgonomicsService(interop, windowInterop);

        await ergonomics.ApplyProcessProfileAsync(500, ProcessPriorityClass.AboveNormal, ecoQoS: false);
        await ergonomics.ApplyProcessProfileAsync(501, ProcessPriorityClass.Normal, ecoQoS: true);
        await ergonomics.ApplyProcessProfileAsync(501, ProcessPriorityClass.Normal, ecoQoS: false);

        calls.Should().Equal(
            (500, ProcessPriorityClass.AboveNormal, false),
            (501, ProcessPriorityClass.Normal, true),
            (501, ProcessPriorityClass.Normal, false));

        await FluentActions.Awaiting(() =>
            ergonomics.ApplyProcessProfileAsync(0, ProcessPriorityClass.Normal, false))
            .Should().ThrowAsync<ArgumentOutOfRangeException>();
        await FluentActions.Awaiting(() =>
            ergonomics.ApplyProcessProfileAsync(500, ProcessPriorityClass.RealTime, false))
            .Should().ThrowAsync<ArgumentOutOfRangeException>();

        (await ergonomics.SetWindowTopmostAsync(hwnd, true)).Should().BeTrue();
        windowInterop.LastInsertAfter.Should().Be(User32.HWND_TOPMOST);

        (await ergonomics.SetWindowTopmostAsync(hwnd, false)).Should().BeTrue();
        windowInterop.LastInsertAfter.Should().Be(User32.HWND_NOTOPMOST);

        (await ergonomics.SetWindowBorderlessAsync(hwnd, true)).Should().BeTrue();
        (unchecked((uint)windowInterop.Windows[hwnd].Style) & User32.WS_POPUP).Should().Be(User32.WS_POPUP);
        windowInterop.LastBounds.Should().Be((0, 0, 1920, 1080));

        (await ergonomics.SetWindowBorderlessAsync(hwnd, false)).Should().BeTrue();
        windowInterop.Windows[hwnd].Style.Should().Be(User32.WS_OVERLAPPEDWINDOW);
        windowInterop.LastBounds.Should().Be((50, 60, 800, 600));
    }

    [Fact]
    public async Task CompanionHudStateService_AggregatesSnapshotHandlesFocusTransitionsAndCleansUpOnStopError()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
        var accountId = Guid.NewGuid();
        var startUtc = clock.GetUtcNow().AddSeconds(-30);

        var focusedInstance = new RunningRobloxInstance(
            ProcessId: 7001,
            WindowHandle: 0x7001,
            SlotIndex: 1,
            AccountId: accountId,
            UserId: 12345,
            Username: "FocusedAcc",
            DisplayName: "FocusedAcc",
            Notes: null,
            IsExternal: false,
            IsMinimized: false,
            IsFocused: true,
            MonitorDeviceName: "DISPLAY1",
            MonitorIndex: 0,
            StartedAtUtc: startUtc);

        var bgInstance = new RunningRobloxInstance(
            ProcessId: 7002,
            WindowHandle: 0x7002,
            SlotIndex: 2,
            AccountId: Guid.NewGuid(),
            UserId: 67890,
            Username: "BgAcc",
            DisplayName: "BgAcc",
            Notes: null,
            IsExternal: false,
            IsMinimized: false,
            IsFocused: false,
            MonitorDeviceName: "DISPLAY1",
            MonitorIndex: 0,
            StartedAtUtc: startUtc);

        var tracker = new FakeRunningInstanceTracker([focusedInstance, bgInstance]);

        string historyPath = Path.Combine(_tempDir, "hud_history.json");
        var history = new SessionHistoryStore(historyPath);
        await history.RecordSessionStartAsync(new SessionHistoryEntry
        {
            PlaceId = 189707,
            GameName = "Natural Disaster Survival",
            JobId = "job-hud-1",
            ServerRegion = "US-East",
            EstimatedPingMs = 28,
            ServerStartedAtUtc = clock.GetUtcNow().AddMinutes(-15),
            StartedAtUtc = startUtc.AddSeconds(5),
            ProcessId = 7001,
            AccountId = accountId,
            AccountUsername = "FocusedAcc"
        });

        var timers = new SessionTimerService(clock, _tempDir);
        timers.StartStopwatch("Boss");

        var audio = new FakeAudioController();
        var ergCalls = new List<(int Pid, ProcessPriorityClass Priority, bool Eco)>();
        var ergonomics = new FakeErgonomicsService(ergCalls);

        var settings = new CompanionSettings
        {
            AutoMuteBackgroundInstances = true,
            ActiveInstancePriority = ProcessPriorityClass.AboveNormal,
            BackgroundInstanceEcoQoS = true
        };

        await using var hud = new CompanionHudStateService(
            tracker,
            history,
            timers,
            audio,
            ergonomics,
            () => settings,
            clock);

        await hud.RefreshOnceAsync();
        var snap = hud.CurrentSnapshot;

        snap.PlaceId.Should().Be(189707);
        snap.GameName.Should().Be("Natural Disaster Survival");
        snap.JobId.Should().Be("job-hud-1");
        snap.ServerRegion.Should().Be("US-East");
        snap.EstimatedPingMs.Should().Be(28);
        snap.ServerUptime.Should().Be(TimeSpan.FromMinutes(15));
        snap.SessionDuration.Should().Be(TimeSpan.FromSeconds(25));
        snap.IsEcoQoS.Should().BeFalse();
        snap.Timers.Should().ContainSingle();

        ergCalls.Should().Contain((7001, ProcessPriorityClass.AboveNormal, false));
        ergCalls.Should().Contain((7002, ProcessPriorityClass.Normal, true));

        // Flip focus to 7002
        tracker.SetInstances([
            focusedInstance with { IsFocused = false },
            bgInstance with { IsFocused = true }
        ]);
        await hud.RefreshOnceAsync();

        ergCalls.Should().Contain((7001, ProcessPriorityClass.Normal, true));
        ergCalls.Should().Contain((7002, ProcessPriorityClass.AboveNormal, false));

        // Even if audio throws on StopAsync, ergonomics restore must still execute!
        audio.ThrowOnAutoMute = true;
        await hud.StopAsync();

        ergCalls.Should().Contain((7001, ProcessPriorityClass.Normal, false));
        ergCalls.Should().Contain((7002, ProcessPriorityClass.Normal, false));
    }

    [Fact]
    public async Task CompanionHudStateService_ConcurrentRefreshOnceAndStopAsync_SerializesAndRestoresAppliedErgonomics()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
        var startUtc = clock.GetUtcNow().AddSeconds(-10);

        var focusedInstance = new RunningRobloxInstance(
            ProcessId: 8001,
            WindowHandle: 0x8001,
            SlotIndex: 1,
            AccountId: Guid.NewGuid(),
            UserId: 12345,
            Username: "ConcurrentAcc",
            DisplayName: "ConcurrentAcc",
            Notes: null,
            IsExternal: false,
            IsMinimized: false,
            IsFocused: true,
            MonitorDeviceName: "DISPLAY1",
            MonitorIndex: 0,
            StartedAtUtc: startUtc);

        var tracker = new FakeRunningInstanceTracker([focusedInstance]);
        var enteredHistory = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHistory = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var history = new GatedHistoryStore(
            [
                new SessionHistoryEntry
                {
                    PlaceId = 189707,
                    GameName = "Concurrent Game",
                    JobId = "job-concurrent",
                    StartedAtUtc = startUtc.AddSeconds(1),
                    ProcessId = 8001
                }
            ],
            onGetRecent: async ct =>
            {
                enteredHistory.TrySetResult();
                await releaseHistory.Task.WaitAsync(ct);
            });

        var timers = new SessionTimerService(clock, _tempDir);
        var audio = new FakeAudioController();
        var ergCalls = new List<(int Pid, ProcessPriorityClass Priority, bool Eco)>();
        var ergonomics = new FakeErgonomicsService(ergCalls);
        var settings = new CompanionSettings
        {
            AutoMuteBackgroundInstances = true,
            ActiveInstancePriority = ProcessPriorityClass.AboveNormal,
            BackgroundInstanceEcoQoS = true
        };

        await using var hud = new CompanionHudStateService(
            tracker,
            history,
            timers,
            audio,
            ergonomics,
            () => settings,
            clock);

        var refreshTask = hud.RefreshOnceAsync();
        await enteredHistory.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var stopTask = hud.StopAsync();
        await Task.Delay(40);
        stopTask.IsCompleted.Should().BeFalse("StopAsync must serialize behind an active RefreshOnceAsync");

        releaseHistory.SetResult();
        await Task.WhenAll(refreshTask, stopTask).WaitAsync(TimeSpan.FromSeconds(2));

        ergCalls.Should().Contain((8001, ProcessPriorityClass.AboveNormal, false));
        ergCalls.Last().Should().Be((8001, ProcessPriorityClass.Normal, false));

        // Idempotent second StopAsync and concurrent RefreshOnceAsync storm during polling
        await hud.StopAsync();

        var stormHistory = new GatedHistoryStore([
            new SessionHistoryEntry
            {
                PlaceId = 189707,
                GameName = "Storm Game",
                JobId = "job-storm",
                StartedAtUtc = startUtc.AddSeconds(1),
                ProcessId = 8001
            }
        ]);

        await using var stormHud = new CompanionHudStateService(
            tracker,
            stormHistory,
            timers,
            audio,
            ergonomics,
            () => settings,
            clock);

        await stormHud.StartAsync();
        await Task.WhenAll(Enumerable.Range(0, 15).Select(_ => stormHud.RefreshOnceAsync()));
        await stormHud.StopAsync();
        stormHud.CurrentSnapshot.PlaceId.Should().Be(189707);
    }

    [Fact]
    public async Task CompanionHudStateService_FallbackPingLookup_CachesPerJobIdWithinTtl_AndMatchesLateTrackerDiscovery()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 12, 30, 0, TimeSpan.Zero));
        var trackerDiscoveryUtc = clock.GetUtcNow();
        var actualJoinUtc = trackerDiscoveryUtc.AddMinutes(-20);

        var lateDiscoveredInstance = new RunningRobloxInstance(
            ProcessId: 8101,
            WindowHandle: 0x8101,
            SlotIndex: 1,
            AccountId: Guid.NewGuid(),
            UserId: 98765,
            Username: "LateAcc",
            DisplayName: "LateAcc",
            Notes: null,
            IsExternal: true,
            IsMinimized: false,
            IsFocused: true,
            MonitorDeviceName: "DISPLAY1",
            MonitorIndex: 0,
            StartedAtUtc: trackerDiscoveryUtc);

        var tracker = new FakeRunningInstanceTracker([lateDiscoveredInstance]);
        var history = new GatedHistoryStore([
            new SessionHistoryEntry
            {
                PlaceId = 189707,
                GameName = "Late Discovered Game",
                JobId = "private-job-1",
                EstimatedPingMs = null,
                StartedAtUtc = actualJoinUtc,
                ProcessId = 8101
            }
        ]);

        var matchmaking = new CountingRoValraService(_ => []);
        var timers = new SessionTimerService(clock, _tempDir);

        await using var hud = new CompanionHudStateService(
            tracker,
            history,
            timers,
            new FakeAudioController(),
            new FakeErgonomicsService([]),
            () => new CompanionSettings(),
            clock,
            matchmaking);

        // 1. Late tracker discovery matches session from 20m ago and caches missing private-server ping
        await hud.RefreshOnceAsync();
        hud.CurrentSnapshot.PlaceId.Should().Be(189707);
        hud.CurrentSnapshot.JobId.Should().Be("private-job-1");
        hud.CurrentSnapshot.EstimatedPingMs.Should().BeNull();
        matchmaking.PublicServerCalls.Should().Be(1);

        // 2. Subsequent 1Hz ticks within TTL reuse the cached miss without calling API again
        for (int i = 0; i < 5; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await hud.RefreshOnceAsync();
        }
        matchmaking.PublicServerCalls.Should().Be(1);

        // 3. After TTL expires, it re-queries once and caches the found ping
        matchmaking.SetServers([new PublicServerInfo("private-job-1", 4, 10, 37)]);
        clock.Advance(TimeSpan.FromSeconds(30));
        await hud.RefreshOnceAsync();
        matchmaking.PublicServerCalls.Should().Be(2);
        hud.CurrentSnapshot.EstimatedPingMs.Should().Be(37);

        // 4. Newer accurate session (-5s) takes priority over older session (-20m)
        history.SetEntries([
            new SessionHistoryEntry
            {
                PlaceId = 189707,
                GameName = "Older Session",
                JobId = "old-job",
                EstimatedPingMs = 99,
                StartedAtUtc = actualJoinUtc,
                ProcessId = 8101
            },
            new SessionHistoryEntry
            {
                PlaceId = 4483381587,
                GameName = "Current Session",
                JobId = "current-job",
                EstimatedPingMs = 19,
                StartedAtUtc = trackerDiscoveryUtc.AddSeconds(-5),
                ProcessId = 8101
            }
        ]);
        clock.Advance(TimeSpan.FromSeconds(6));
        await hud.RefreshOnceAsync();
        hud.CurrentSnapshot.GameName.Should().Be("Current Session");
        hud.CurrentSnapshot.EstimatedPingMs.Should().Be(19);
    }

    [Fact]
    public async Task WatcherSession_ConfigurableProcessNames_MatchesRealProcessNameAndNormalizesEntries()
    {
        string currentProcName = Process.GetCurrentProcess().ProcessName;
        int currentPid = Environment.ProcessId;

        string logPath = Path.Combine(_tempDir, "configurable_proc.log");
        await File.WriteAllTextAsync(logPath, "");
        string historyPath = Path.Combine(_tempDir, "configurable_proc_history.json");
        var historyStore = new SessionHistoryStore(historyPath);

        using var watcher = new ActivityWatcher(options: new ActivityWatcherOptions
        {
            PollInterval = TimeSpan.FromMilliseconds(15)
        });

        var launcherExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var childExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var joinPublished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.GameJoined += (_, _) => joinPublished.TrySetResult();

        var monitor = new ChildFollowProcessMonitor(
            launcherPid: 999991,
            childPid: currentPid,
            onWaitLauncher: () => launcherExited.Task,
            onWaitChild: () => childExited.Task);

        var data = new WatcherData
        {
            ProcessId = 999991,
            LogFile = logPath,
            AccountUsername = "CustomClientUser"
        };

        // Invalid process names throw ArgumentException
        FluentActions.Invoking(() => new WatcherSession(data, watcher, processNames: Array.Empty<string>()))
            .Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => new WatcherSession(data, watcher, processNames: ["  "]))
            .Should().Throw<ArgumentException>();

        // Default constructor uses RobloxPlayerBeta
        using var defaultSession = new WatcherSession(data, watcher, monitor);
        defaultSession.ProcessNames.Should().Equal("RobloxPlayerBeta");
        WatcherSession.IsProcessNameMatch("RobloxPlayerBeta", defaultSession.ProcessNames).Should().BeTrue();
        WatcherSession.IsProcessNameMatch(currentProcName, defaultSession.ProcessNames).Should().BeFalse();

        // Custom processNames normalizes .exe + deduplicates and matches real running child process via IsRunningRobloxPlayerProcess
        using var customSession = new WatcherSession(
            data,
            watcher,
            processNames: [$"{currentProcName}.exe", currentProcName.ToUpperInvariant(), "RobloxPlayerBeta"],
            processMonitor: monitor,
            gracefulCloseTimeout: TimeSpan.FromMilliseconds(10),
            historyStore: historyStore);

        customSession.ProcessNames.Should().Equal(currentProcName, "RobloxPlayerBeta");

        var runTask = customSession.RunAsync();
        launcherExited.SetResult();
        await Task.Delay(50);

        await File.AppendAllTextAsync(logPath, string.Join("\n",
        [
            "! Joining game 'bbbbbbbb-1111-2222-3333-cccccccccccc' place 424242 at 128.116.6.6",
            "serverId: 128.116.6.6|55000"
        ]) + "\n");

        await joinPublished.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(100);

        childExited.SetResult();
        await runTask.WaitAsync(TimeSpan.FromSeconds(3));

        var entries = await historyStore.GetRecentAsync(10);
        entries.Should().ContainSingle();
        entries[0].PlaceId.Should().Be(424242);
        entries[0].ProcessId.Should().Be(currentPid);
    }

    [Fact]
    public async Task SessionTimerService_ClearingPlaceNote_DeletesEmptyNoteFile_AndAsyncWindowServicesDisposeCleanly()
    {
        var timers = new SessionTimerService(notesDirectory: _tempDir);
        timers.SetPlaceNote(4242, "Farm spot");
        string noteFile = Path.Combine(_tempDir, "4242.json");
        File.Exists(noteFile).Should().BeTrue();

        timers.SetPlaceNote(4242, "   ");
        File.Exists(noteFile).Should().BeFalse();
        timers.GetPlaceNote(4242).Should().BeNull();

        await using var tracker = new RunningInstanceTracker(
            () => new Settings(),
            windowProbe: () => Array.Empty<ObservedRobloxWindow>(),
            processNames: ["RobloxPlayerBeta.exe", "RobloxStudioBeta"]);
        tracker.ProcessNames.Should().Equal("RobloxPlayerBeta", "RobloxStudioBeta");
        await tracker.StartAsync();
        await tracker.StopAsync();

        await using var manip = new WindowManipulationService(
            new Win32WindowInterop(),
            new WindowManipulationOptions { WindowPredicate = (_, _, _, _) => false });
        await manip.StartHookAsync();
        manip.IsHookRunning.Should().BeTrue();
        await manip.StopHookAsync();
        manip.IsHookRunning.Should().BeFalse();
    }

    // =========================================================================
    // Test Doubles
    // =========================================================================

    [Fact]
    public async Task Browser_EnrichesFromClosestRegionAndPreservesPingOrder()
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("games.roblox.com/v1/games/1818/servers/0").RespondWithJson(new
        {
            data = new[]
            {
                new { id = "slow", maxPlayers = 10, ping = 80 },
                new { id = "fast", maxPlayers = 10, ping = 20 }
            }
        });
        handler.WhenGet("apis.rovalra.com/v1/datacenters/list").RespondWithJson(new[]
        {
            new { location = new { country = "JP", latLong = new[] { 35, 139 } } },
            new { location = new { country = "US", latLong = new[] { 39, -77 } } }
        });
        handler.WhenGet("servers/region?place_id=1818&region=US")
            .RespondWithJson(new { servers = new[] { new { server_id = "FAST" } } });
        handler.WhenGet("servers/region?place_id=1818&region=JP")
            .RespondWithJson(new { servers = new[] { new { server_id = "fast" }, new { server_id = "slow" } } });
        using var service = new RoValraService(handler.ToHttpClient(), clientLatitude: 39, clientLongitude: -77);

        var page = await service.BrowsePublicServersAsync(1818, new ServerBrowserQuery(SortByPing: true, EnrichRegions: true));

        page.Servers.Select(s => s.Id).Should().Equal("fast", "slow");
        page.Servers.Select(s => s.CountryCode).Should().Equal("US", "JP");
        page.Servers[0].RegionCode.Should().Be("US-East");
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task Browser_StillReturnsServersWhenRegionQueryFails(HttpStatusCode status)
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("games.roblox.com/v1/games/1818/servers/0")
            .RespondWithJson(new { data = new[] { new { id = "live", maxPlayers = 10 } } });
        handler.WhenGet("apis.rovalra.com/v1/datacenters/list")
            .RespondWithJson(new[] { new { location = new { country = "US" } } });
        handler.WhenGet("servers/region?place_id=1818&region=US").RespondWithStatus(status);
        using var service = new RoValraService(handler.ToHttpClient(), clientLatitude: 39, clientLongitude: -77);

        var page = await service.BrowsePublicServersAsync(1818, new ServerBrowserQuery(EnrichRegions: true));

        var server = page.Servers.Should().ContainSingle().Which;
        server.Id.Should().Be("live");
        server.CountryCode.Should().BeNull();
    }

    [Fact]
    public async Task Browser_RoValraCooldownDoesNotBlockRoblox()
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("apis.rovalra.com/v1/datacenters/list").RespondWithStatus(HttpStatusCode.TooManyRequests);
        handler.WhenGet("games.roblox.com/v1/games/1818/servers/0")
            .RespondWithJson(new { data = new[] { new { id = "live", maxPlayers = 10 } } });
        using var client = new HttpClient(new RetryAfterHandler(handler));
        using var service = new RoValraService(client, clientLatitude: 39, clientLongitude: -77);

        await service.BrowsePublicServersAsync(1818, new ServerBrowserQuery(EnrichRegions: true));
        var page = await service.BrowsePublicServersAsync(1818);

        handler.RecordedRequests.Count.Should().Be(3);
        page.Servers.Should().ContainSingle().Which.Id.Should().Be("live");
        page.ErrorCode.Should().BeNull();
    }

    private sealed class RetryAfterHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                response.Headers.RetryAfter = new(TimeSpan.FromSeconds(30));
            return response;
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "RateLimited")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "FetchFailed")]
    public async Task Browser_ReportsRobloxFetchErrors(HttpStatusCode status, string expected)
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("games.roblox.com/v1/games/1818/servers/0").RespondWithStatus(status);
        using var service = new RoValraService(handler.ToHttpClient());

        var page = await service.BrowsePublicServersAsync(1818);

        page.PagesFetched.Should().Be(0);
        page.ErrorCode.Should().Be(expected);
    }

    [Theory]
    [InlineData(true, "CA")]
    [InlineData(false, "SG")]
    public async Task Browser_UsesDatacentersOrHubsWhenIpInfoFails(bool hasCenters, string country)
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("ipinfo.io/json").RespondWithStatus(HttpStatusCode.ServiceUnavailable);
        object[] centers = hasCenters ? [new { location = new { country } }] : [];
        handler.WhenGet("apis.rovalra.com/v1/datacenters/list").RespondWithJson(centers);
        handler.WhenGet($"servers/region?place_id=1818&region={country}")
            .RespondWithJson(new { servers = new[] { new { server_id = "live" } } });
        handler.WhenGet("games.roblox.com/v1/games/1818/servers/0")
            .RespondWithJson(new { data = new[] { new { id = "live", maxPlayers = 10 } } });
        using var service = new RoValraService(handler.ToHttpClient());

        var page = await service.BrowsePublicServersAsync(1818, new ServerBrowserQuery(EnrichRegions: true));

        page.Servers.Should().ContainSingle().Which.CountryCode.Should().Be(country);
        page.ErrorCode.Should().BeNull();
    }

    [Fact]
    public async Task Browser_LoadMoreReusesCountryMapForPlace()
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("apis.rovalra.com/v1/datacenters/list")
            .RespondWithJson(new[] { new { location = new { country = "US" } } });
        handler.WhenGet("servers/region?place_id=1818&region=US")
            .RespondWithJson(new { servers = new[] { new { server_id = "first" } } });
        handler.WhenGet("games.roblox.com/v1/games/1818/servers/0")
            .RespondWithJson(new { nextPageCursor = "next", data = new[] { new { id = "first", maxPlayers = 10 } } });
        using var service = new RoValraService(handler.ToHttpClient(), clientLatitude: 39, clientLongitude: -77);
        var query = new ServerBrowserQuery(MaxPages: 1, EnrichRegions: true);
        var first = await service.BrowsePublicServersAsync(1818, query);
        first.Servers.Should().ContainSingle().Which.CountryCode.Should().Be("US");
        int requests = handler.RecordedRequests.Count;

        var second = await service.BrowsePublicServersAsync(1818, query with { Cursor = first.NextCursor });

        second.Servers.Should().ContainSingle().Which.CountryCode.Should().Be("US");
        handler.RecordedRequests.Count.Should().Be(requests + 1, "only the Roblox page should be fetched");
    }

    [Fact]
    public async Task Browser_ForwardsEscapedCursorAndReturnsNextCursor()
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("limit=100&cursor=a%2Bb%3D")
            .RespondWithJson(new { nextPageCursor = "next", data = new[] { new { id = "live", maxPlayers = 10 } } });
        using var service = new RoValraService(handler.ToHttpClient());

        var page = await service.BrowsePublicServersAsync(1818, new ServerBrowserQuery(MaxPages: 1, Cursor: "a+b="));

        page.PagesFetched.Should().Be(1);
        page.NextCursor.Should().Be("next");
        page.Servers.Should().ContainSingle().Which.CountryCode.Should().BeNull();
    }

    private sealed class TestHttpClientFactory(HttpClient client) : IAppHttpClientFactory
    {
        public HttpClient CreateClient(string name = AppHttpClientNames.Default) => client;
    }

    private sealed class StubPingProbe(Func<string, int?> probe) : IPingProbe
    {
        public Task<int?> PingAsync(string ip, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(probe(ip));
    }

    private sealed class ChildFollowProcessMonitor(
        int launcherPid,
        int childPid,
        Func<Task> onWaitLauncher,
        Func<Task> onWaitChild) : IProcessLifecycleMonitor
    {
        public IReadOnlyList<int> GetChildProcessIds(int parentPid) =>
            parentPid == launcherPid ? [childPid] : [];

        public bool TryGetProcessStartTimeUtc(int pid, out DateTime startTimeUtc)
        {
            startTimeUtc = DateTime.UtcNow.AddSeconds(-5);
            return true;
        }

        public bool IsProcessRunning(int pid, DateTime? expectedStartTimeUtc = null) => true;

        public bool TerminateProcessSafely(int pid, DateTime? expectedStartTimeUtc, TimeSpan gracefulTimeout) => true;

        public Task WaitForProcessExitAsync(int pid, DateTime? expectedStartTimeUtc, CancellationToken ct = default) =>
            pid == launcherPid ? onWaitLauncher() : onWaitChild();
    }

    private sealed class FakeAudioSession(int pid, string sessionInstanceId, bool initialMuted, bool throwComOnSet = false)
        : IAudioSessionControlHandle
    {
        private bool _muted = initialMuted;
        public int Pid { get; } = pid;
        public string SessionInstanceId { get; } = sessionInstanceId;
        public bool GetMute() => _muted;

        public void SetMute(bool muted)
        {
            if (throwComOnSet)
            {
                throw new COMException("Device invalidated", unchecked((int)0x88890004));
            }
            _muted = muted;
        }
    }

    private sealed class FakeAudioSessionProvider : IAudioSessionProvider
    {
        public List<IAudioSessionControlHandle> Sessions { get; init; } = [];
        public IReadOnlyList<IAudioSessionControlHandle> GetActiveRenderSessions(CancellationToken ct = default) => Sessions;
    }

    private sealed class CancelingAudioSessionProvider(
        IReadOnlyList<IAudioSessionControlHandle> sessions,
        Action onGetSessions) : IAudioSessionProvider
    {
        public IReadOnlyList<IAudioSessionControlHandle> GetActiveRenderSessions(CancellationToken ct = default)
        {
            onGetSessions();
            return sessions;
        }
    }

    private delegate bool TryApplyDelegate(int pid, ProcessPriorityClass priority, bool ecoQoS, out int win32Error);

    private sealed class FakeProcessErgonomicsInterop(TryApplyDelegate handler) : IProcessErgonomicsInterop
    {
        public bool TryApplyPriorityAndEcoQoS(int pid, ProcessPriorityClass priority, bool ecoQoS, out int win32Error) =>
            handler(pid, priority, ecoQoS, out win32Error);
    }

    private sealed class FakeWindowInterop : IWin32WindowInterop
    {
        public sealed class WindowRecord(uint style, uint exStyle, User32.RECT bounds, User32.RECT monitorBounds)
        {
            public uint Style { get; set; } = style;
            public uint ExStyle { get; set; } = exStyle;
            public User32.RECT Bounds { get; set; } = bounds;
            public User32.RECT MonitorBounds { get; } = monitorBounds;
        }

        public Dictionary<nint, WindowRecord> Windows { get; } = new();
        public nint LastInsertAfter { get; private set; }
        public (int X, int Y, int W, int H) LastBounds { get; private set; }

        public bool IsWindow(nint hWnd) => Windows.ContainsKey(hWnd);
        public bool IsWindowVisible(nint hWnd) => Windows.ContainsKey(hWnd);
        public uint GetWindowThreadProcessId(nint hWnd, out uint processId) { processId = 1; return 1; }
        public string GetClassName(nint hWnd) => "WINDOWSCLIENT";
        public string GetWindowText(nint hWnd) => "Roblox";
        public bool SetWindowText(nint hWnd, string text) => true;

        public nint GetWindowLongPtr(nint hWnd, int nIndex)
        {
            if (!Windows.TryGetValue(hWnd, out var w)) return nint.Zero;
            return nIndex == User32.GWL_EXSTYLE ? unchecked((nint)w.ExStyle) : unchecked((nint)w.Style);
        }

        public nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong)
        {
            if (!Windows.TryGetValue(hWnd, out var w)) return nint.Zero;
            if (nIndex == User32.GWL_EXSTYLE) w.ExStyle = unchecked((uint)dwNewLong.ToInt64());
            else w.Style = unchecked((uint)dwNewLong.ToInt64());
            return nint.Zero;
        }

        public bool GetWindowRect(nint hWnd, out User32.RECT rect)
        {
            if (Windows.TryGetValue(hWnd, out var w))
            {
                rect = w.Bounds;
                return true;
            }
            rect = default;
            return false;
        }

        public User32.RECT GetMonitorRectFromWindow(nint hWnd) =>
            Windows.TryGetValue(hWnd, out var w) ? w.MonitorBounds : default;

        public int GetSystemMetrics(int nIndex) => 1920;

        public bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint flags)
        {
            if (!Windows.TryGetValue(hWnd, out var w)) return false;
            LastInsertAfter = hWndInsertAfter;
            if ((flags & User32.SWP_NOMOVE) == 0 && (flags & User32.SWP_NOSIZE) == 0)
            {
                w.Bounds = new User32.RECT { Left = x, Top = y, Right = x + cx, Bottom = y + cy };
                LastBounds = (x, y, cx, cy);
            }
            return true;
        }

        public nint SendMessage(nint hWnd, uint msg, nint wParam, nint lParam) => nint.Zero;
        public nint LoadImageIcon(string filePath, int cx, int cy) => nint.Zero;
        public (nint SmallIcon, nint LargeIcon) ExtractFirstIconPair(string executablePath) => (0, 0);
        public bool DestroyIcon(nint hIcon) => true;
        public nint SetWinEventHook(uint eventMin, uint eventMax, User32.WinEventDelegate callback, uint idProcess, uint idThread, uint flags) => 1;
        public bool UnhookWinEvent(nint hWinEventHook) => true;
        public uint GetCurrentThreadId() => 1;
        public bool PeekMessage(out User32.MSG msg, nint hWnd, uint filterMin, uint filterMax, uint removeMsg) { msg = default; return false; }
        public int GetMessage(out User32.MSG msg, nint hWnd, uint filterMin, uint filterMax) { msg = default; return 0; }
        public bool TranslateMessage(ref User32.MSG msg) => false;
        public nint DispatchMessage(ref User32.MSG msg) => nint.Zero;
        public bool PostThreadMessage(uint idThread, uint msg, nint wParam, nint lParam) => true;
    }

    private sealed class FakeTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _utc = initialUtc;
        public void Advance(TimeSpan delta) => _utc = _utc.Add(delta);
        public override DateTimeOffset GetUtcNow() => _utc;
        public override long GetTimestamp() => _utc.UtcTicks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    private sealed class GatedHistoryStore(
        IReadOnlyList<SessionHistoryEntry> entries,
        Func<CancellationToken, Task>? onGetRecent = null) : ISessionHistoryStore
    {
        private IReadOnlyList<SessionHistoryEntry> _entries = entries;
        public void SetEntries(IReadOnlyList<SessionHistoryEntry> entries) => _entries = entries;
        public Task RecordSessionStartAsync(SessionHistoryEntry entry, CancellationToken ct = default) => Task.CompletedTask;
        public Task RecordSessionEndAsync(string sessionId, DateTimeOffset endUtc, CancellationToken ct = default) => Task.CompletedTask;
        public Task RecordServerStartAsync(string sessionId, DateTimeOffset serverStartUtc, CancellationToken ct = default) => Task.CompletedTask;

        public async Task<IReadOnlyList<SessionHistoryEntry>> GetRecentAsync(int limit = 50, CancellationToken ct = default)
        {
            if (onGetRecent is not null)
            {
                await onGetRecent(ct).ConfigureAwait(false);
            }
            return _entries.Take(limit).ToArray();
        }
    }

    private sealed class CountingRoValraService(Func<long, IReadOnlyList<PublicServerInfo>> initialServers) : IRoValraService
    {
        private Func<long, IReadOnlyList<PublicServerInfo>> _servers = initialServers;
        private int _publicServerCalls;
        public int PublicServerCalls => Volatile.Read(ref _publicServerCalls);
        public void SetServers(IReadOnlyList<PublicServerInfo> servers) => _servers = _ => servers;

        public Task<IReadOnlyList<PublicServerInfo>> GetPublicServersAsync(long placeId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _publicServerCalls);
            return Task.FromResult(_servers(placeId));
        }

        public Task<ServerLocationInfo?> ResolveServerLocationAsync(string ip, CancellationToken ct = default) =>
            Task.FromResult<ServerLocationInfo?>(null);
    }

    private sealed class FakeRunningInstanceTracker(IReadOnlyList<RunningRobloxInstance> initial) : IRunningInstanceTracker
    {
        private IReadOnlyList<RunningRobloxInstance> _instances = initial;
        public void SetInstances(IReadOnlyList<RunningRobloxInstance> instances) => _instances = instances;
        public event EventHandler<IReadOnlyList<RunningRobloxInstance>>? InstancesChanged { add { } remove { } }
        public event EventHandler<RunningRobloxInstance?>? FocusedInstanceChanged { add { } remove { } }
        public IReadOnlyList<RunningRobloxInstance> GetRunningInstances() => _instances;
        public RunningRobloxInstance? GetFocusedInstance() => _instances.FirstOrDefault(i => i.IsFocused);
        public void Start() { }
        public void Stop() { }
        public void RefreshNow() { }
        public void RegisterLaunchedAccount(int pid, RobloxAccount account) { }
        public bool TryAssociateUserId(int pid, long userId) => false;
        public void MarkTitleManagedExternally(int pid, bool managed) { }
        public IReadOnlyDictionary<string, string> GetPlaceholdersForPid(int pid) => new Dictionary<string, string>();
        public void Dispose() { }
    }

    private sealed class FakeAudioController : IWasapiAudioController
    {
        public bool ThrowOnAutoMute { get; set; }
        public Task SetProcessMutedAsync(int pid, bool muted, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool?> IsProcessMutedAsync(int pid, CancellationToken ct = default) => Task.FromResult<bool?>(false);
        public Task EnforceFocusAutoMuteAsync(int? focusedRobloxPid, IReadOnlyCollection<int> allRobloxPids, bool autoMuteEnabled, CancellationToken ct = default)
        {
            if (ThrowOnAutoMute) throw new InvalidOperationException("simulated audio failure");
            return Task.CompletedTask;
        }
    }

    private sealed class FakeErgonomicsService(List<(int Pid, ProcessPriorityClass Priority, bool Eco)> calls) : IProcessErgonomicsService
    {
        public Task ApplyProcessProfileAsync(int pid, ProcessPriorityClass priority, bool ecoQoS, CancellationToken ct = default)
        {
            calls.Add((pid, priority, ecoQoS));
            return Task.CompletedTask;
        }
    }
}
