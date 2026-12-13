using System.Diagnostics;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Companion;
using BaBaBooeyStrap.Integrations.Discord;
using BaBaBooeyStrap.Integrations.Matchmaking;
using BaBaBooeyStrap.Integrations.Watcher;
using BaBaBooeyStrap.Integrations.Window;
using BaBaBooeyStrap.MultiInstance;
using BaBaBooeyStrap.MultiInstance.Abstractions;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier1_FeatureCoverage;

[Trait("Tier", "Tier1")]
public sealed class M3_ActivityDiscordRoValraAndCompanionTests
{
    // =========================================================================
    // Feature #12: ActivityWatcher Disambiguation, ProcessSupervisor Exe Flexibility
    //              & DiscordRpcService Custom ClientId / Title Resolution (5 Tests)
    // =========================================================================

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F12")]
    public async Task F12_ActivityWatcher_ConcurrentNonPidLaunches_DisambiguatesLogsByTimestampAndWatcherRank()
    {
        using var sandbox = new TestSandboxPaths();
        DateTime baseUtc = DateTime.UtcNow;

        string logA = Path.Combine(sandbox.RobloxLogs, "0.650.0_20261206T120000Z_Player_first.log");
        string logB = Path.Combine(sandbox.RobloxLogs, "0.650.0_20261206T120001Z_Player_second.log");
        await File.WriteAllTextAsync(logA, "");
        await File.WriteAllTextAsync(logB, "");
        File.SetCreationTimeUtc(logA, baseUtc.AddMilliseconds(100));
        File.SetLastWriteTimeUtc(logA, baseUtc.AddMilliseconds(100));
        File.SetCreationTimeUtc(logB, baseUtc.AddMilliseconds(500));
        File.SetLastWriteTimeUtc(logB, baseUtc.AddMilliseconds(900));

        await using var watcherA = new ActivityWatcher(options: new ActivityWatcherOptions
        {
            ProcessId = 3101,
            ProcessStartedUtc = baseUtc,
            LockToFirstSelectedLogFile = true,
            PollInterval = TimeSpan.FromMilliseconds(15)
        });
        await using var watcherB = new ActivityWatcher(options: new ActivityWatcherOptions
        {
            ProcessId = 3102,
            ProcessStartedUtc = baseUtc.AddMilliseconds(250),
            LockToFirstSelectedLogFile = true,
            PollInterval = TimeSpan.FromMilliseconds(15)
        });

        watcherA.StartWatching(sandbox.RobloxLogs);
        watcherB.StartWatching(sandbox.RobloxLogs);

        var sw = Stopwatch.StartNew();
        while ((watcherA.CurrentLogFilePath == null || watcherB.CurrentLogFilePath == null) &&
               sw.Elapsed < TimeSpan.FromSeconds(4))
        {
            await Task.Delay(20);
        }

        watcherA.CurrentLogFilePath.Should().Be(logA);
        watcherB.CurrentLogFilePath.Should().Be(logB);
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F12")]
    public async Task F12_ActivityWatcher_ExpectedUserIdMismatch_ReleasesClaimAndSelfHealsToMatchingPlayerLog()
    {
        using var sandbox = new TestSandboxPaths();
        DateTime baseUtc = DateTime.UtcNow;

        string wrongLog = Path.Combine(sandbox.RobloxLogs, "0.650.0_20261206T120000Z_Player_wrong.log");
        string rightLog = Path.Combine(sandbox.RobloxLogs, "0.650.0_20261206T120001Z_Player_right.log");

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
            ProcessId = 3201,
            ProcessStartedUtc = baseUtc,
            ExpectedUserId = 111222,
            LockToFirstSelectedLogFile = true,
            PollInterval = TimeSpan.FromMilliseconds(15)
        });

        var joinedTcs = new TaskCompletionSource<GameJoinEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var seenPlaces = new List<string>();
        watcher.GameJoined += (_, e) =>
        {
            seenPlaces.Add(e.PlaceId);
            if (e.PlaceId == "777") joinedTcs.TrySetResult(e);
        };

        watcher.StartWatching(sandbox.RobloxLogs);

        var joined = await joinedTcs.Task.WaitAsync(TimeSpan.FromSeconds(4));
        joined.PlaceId.Should().Be("777");
        seenPlaces.Should().NotContain("500");
        watcher.CurrentLogFilePath.Should().Be(rightLog);
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F12")]
    public async Task F12_ProcessSupervisorAndWatcherSession_CustomExecutableNames_TracksConfiguredClientProcesses()
    {
        using var sandbox = new TestSandboxPaths();
        string logPath = Path.Combine(sandbox.RobloxLogs, "custom_exe_session.log");
        await File.WriteAllTextAsync(logPath, "");

        using var win = new E2eNativeTestWindow("CustomClient", visible: true);
        var supervisor = new ProcessSupervisor(
            clientWindowProbe: () => [new ClientWindowInfo(4201, win.Hwnd, true)],
            processNames: ["RobloxPlayerBeta.exe", "CustomRobloxClient.exe", "customrobloxclient"]);

        supervisor.ProcessNames.Should().Equal("RobloxPlayerBeta", "CustomRobloxClient");
        var hwnd = await supervisor.WaitForNewClientMainWindowAsync(4201, TimeSpan.FromSeconds(2));
        hwnd.Should().Be(win.Hwnd);

        await using var watcher = new ActivityWatcher(options: new ActivityWatcherOptions
        {
            PollInterval = TimeSpan.FromMilliseconds(15)
        });

        var launcherDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var childDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeMonitor = new StubLifecycleMonitor(4200, 4201, () => launcherDone.Task, () => childDone.Task);
        var historyStore = new SessionHistoryStore(Path.Combine(sandbox.Base, "history.json"));

        using var session = new WatcherSession(
            new WatcherData { ProcessId = 4200, AccountUsername = "CustomUser", LogFile = logPath },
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
            isRobloxPlayerProcess: pid => pid == 4201);

        // Also verify custom processNames overload constructs cleanly without throwing
        using var customNamesSession = new WatcherSession(
            new WatcherData { ProcessId = 4200, AccountUsername = "CustomUser", LogFile = logPath },
            watcher,
            ["CustomRobloxClient.exe"],
            fakeMonitor);

        var runTask = session.RunAsync();
        launcherDone.SetResult();
        await File.AppendAllTextAsync(
            logPath,
            "! Joining game 'aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee' place 1818 at 128.116.5.5\nserverId: 128.116.5.5|53640\n");
        await Task.Delay(120);
        childDone.SetResult();
        await runTask.WaitAsync(TimeSpan.FromSeconds(3));

        var history = await historyStore.GetRecentAsync(10);
        history.Should().ContainSingle(h => h.ProcessId == 4201 && h.PlaceId == 1818);
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F12")]
    public async Task F12_DiscordRpcService_CustomClientIdHandshake_SendsConfiguredClientIdInOpcode0()
    {
        string pipeName = $"test-custom-cid-{Guid.NewGuid():N}";
        using var server = new MockDiscordIpcServer(pipeName);
        server.Start();

        const string customClientId = "998877665544332211";
        await using var service = new DiscordRpcService(new DiscordRpcOptions
        {
            ClientId = customClientId,
            PipeNameOverride = pipeName,
            AutoReconnect = false,
            ResolveGameTitlesViaApi = false
        });

        (await service.ConnectAsync()).Should().BeTrue();
        bool handshakeMatched = await server.WaitForFrameAsync(
            f => f.Opcode == 0 && f.Json.Contains(customClientId),
            TimeSpan.FromSeconds(2));
        handshakeMatched.Should().BeTrue();
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F12")]
    public async Task F12_DiscordRpcService_ResolveGameMetadataAndCachesTitleAndIcon_PublishesRealGameDetails()
    {
        string pipeName = $"test-meta-rpc-{Guid.NewGuid():N}";
        using var server = new MockDiscordIpcServer(pipeName);
        server.Start();

        var handler = new MockHttpMessageHandler();
        handler.WhenGet("apis.roblox.com/universes/v1/places/189707/universe")
            .RespondWithJson(new { universeId = 424242 });
        handler.WhenGet("games.roblox.com/v1/games?universeIds=424242")
            .RespondWithJson(new { data = new[] { new { id = 424242, name = "Natural Disaster Survival" } } });
        handler.WhenGet("thumbnails.roblox.com/v1/games/icons?universeIds=424242")
            .RespondWithJson(new { data = new[] { new { targetId = 424242, imageUrl = "https://tr.rbxcdn.com/nds-icon.png" } } });

        using var httpClient = handler.ToHttpClient();
        await using var service = new DiscordRpcService(new DiscordRpcOptions
        {
            PipeNameOverride = pipeName,
            UpdateThrottle = TimeSpan.Zero,
            AutoReconnect = false,
            ResolveGameTitlesViaApi = true
        }, httpClient);

        (await service.ConnectAsync()).Should().BeTrue();

        await service.UpdatePresenceForPlaceAsync(189707, "job-nds-1", "US-East", "MainUser");
        (await server.WaitForMessageAsync(
            m => m.Contains("Playing Natural Disaster Survival (MainUser)") &&
                 m.Contains("https://tr.rbxcdn.com/nds-icon.png"),
            TimeSpan.FromSeconds(2))).Should().BeTrue();

        int callsAfterFirst = handler.RecordedRequests.Count;

        // Second call uses metadata cache (0 additional HTTP requests)
        await service.UpdatePresenceForPlaceAsync(189707, "job-nds-2", "US-West", "MainUser");
        handler.RecordedRequests.Count.Should().Be(callsAfterFirst);
    }

    // =========================================================================
    // Feature #13: SessionHistoryStore & RoValraService Server Hub (5 Tests)
    // =========================================================================

    [Fact]
    [Trait("Requirement", "R3")]
    [Trait("Feature", "F13")]
    public async Task F13_SessionHistoryStore_RecordStartServerStartAndEnd_PersistsOrderedHistoryAcrossInstances()
    {
        using var sandbox = new TestSandboxPaths();
        string historyPath = Path.Combine(sandbox.Base, "SessionHistory.json");

        var t0 = new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
        var entry1 = new SessionHistoryEntry
        {
            SessionId = "s-old",
            PlaceId = 1001,
            GameName = "Older Place",
            JobId = "job-1",
            StartedAtUtc = t0
        };
        var entry2 = new SessionHistoryEntry
        {
            SessionId = "s-new",
            PlaceId = 2002,
            GameName = "Newer Place",
            JobId = "job-2",
            StartedAtUtc = t0.AddMinutes(10)
        };

        var writerStore = new SessionHistoryStore(historyPath);
        await writerStore.RecordSessionStartAsync(entry1);
        await writerStore.RecordSessionStartAsync(entry2);
        await writerStore.RecordServerStartAsync("s-new", t0.AddMinutes(5));
        await writerStore.RecordSessionEndAsync("s-new", t0.AddMinutes(25));

        var readerStore = new SessionHistoryStore(historyPath);
        var recent = await readerStore.GetRecentAsync(10);

        recent.Should().HaveCount(2);
        recent[0].SessionId.Should().Be("s-new");
        recent[0].ServerStartedAtUtc.Should().Be(t0.AddMinutes(5));
        recent[0].EndedAtUtc.Should().Be(t0.AddMinutes(25));
        recent[1].SessionId.Should().Be("s-old");
    }

    [Fact]
    [Trait("Requirement", "R3")]
    [Trait("Feature", "F13")]
    public async Task F13_RoValraService_BrowsePublicServersAsync_PaginatesFiltersFullAndSortsByPing()
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("https://games.roblox.com/v1/games/1818/servers/0?sortOrder=Desc&excludeFullGames=true&limit=100")
            .RespondWithJson(new
            {
                nextPageCursor = "cursor-p2",
                data = new[]
                {
                    new { id = "srv-slow", playing = 4, maxPlayers = 10, ping = 140, fps = 59.5 },
                    new { id = "srv-fast", playing = 2, maxPlayers = 10, ping = 18, fps = 60.0 }
                }
            });
        handler.WhenGet("https://games.roblox.com/v1/games/1818/servers/0?sortOrder=Desc&excludeFullGames=true&limit=100&cursor=cursor-p2")
            .RespondWithJson(new
            {
                nextPageCursor = (string?)null,
                data = new[]
                {
                    new { id = "srv-med", playing = 3, maxPlayers = 10, ping = 42, fps = 60.0 },
                    new { id = "srv-full", playing = 10, maxPlayers = 10, ping = 5, fps = 60.0 }
                }
            });

        using var http = handler.ToHttpClient();
        using var service = new RoValraService(http);

        var page = await service.BrowsePublicServersAsync(1818, new ServerBrowserQuery(MaxPages: 3, MinAvailableSlots: 1, SortByPing: true));

        page.PagesFetched.Should().Be(2);
        page.Servers.Select(s => s.Id).Should().Equal("srv-fast", "srv-med", "srv-slow");
        page.Servers[0].PingMs.Should().Be(18);
    }

    [Fact]
    [Trait("Requirement", "R3")]
    [Trait("Feature", "F13")]
    public async Task F13_RoValraService_ProbeEndpointRttAsync_PrefersIcmpAndFallsBackToTcpRtt()
    {
        var handler = new MockHttpMessageHandler();
        using var http = handler.ToHttpClient();

        using var service = new RoValraService(
            httpClient: http,
            pingProbe: new StubPingProbe(ip => ip == "8.8.8.8" ? 19 : null),
            logger: null,
            clientLatitude: null,
            clientLongitude: null,
            tcpRttProbe: (ip, port, _, _) => Task.FromResult<int?>(ip == "1.1.1.1" && port == 443 ? 31 : null));

        (await service.ProbeEndpointRttAsync("8.8.8.8")).Should().Be(19);
        (await service.ProbeEndpointRttAsync("1.1.1.1", port: 443)).Should().Be(31);
        (await service.ProbeEndpointRttAsync("9.9.9.9", port: 443)).Should().BeNull();
    }

    [Fact]
    [Trait("Requirement", "R3")]
    [Trait("Feature", "F13")]
    public async Task F13_RoValraService_FindLowestPingServerAsync_ExcludesCurrentJobAndFallsBackToPublicList()
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("https://ipinfo.io/json").RespondWithStatus(HttpStatusCode.BadGateway);
        handler.WhenGet("https://games.roblox.com/v1/games/1818/servers/0").RespondWithJson(new
        {
            data = new[]
            {
                new { id = "srv-current", playing = 4, maxPlayers = 10, ping = 11, fps = 60.0 },
                new { id = "srv-best", playing = 3, maxPlayers = 10, ping = 26, fps = 60.0 },
                new { id = "srv-slow", playing = 2, maxPlayers = 10, ping = 95, fps = 60.0 }
            }
        });

        using var http = handler.ToHttpClient();
        using var service = new RoValraService(http);

        var hop = await service.FindLowestPingServerAsync(1818, currentJobId: "srv-current", minAvailableSlots: 2);

        hop.Should().NotBeNull();
        hop!.ServerId.Should().Be("srv-best");
        hop.PingMs.Should().Be(26);
        hop.SelectionSource.Should().Be("RobloxPublicFallback");
    }

    [Fact]
    [Trait("Requirement", "R3")]
    [Trait("Feature", "F13")]
    public async Task F13_RoValraService_AllocateBetterMatchmakingServersAsync_AssignsSharedOrSplitServersAcrossAccounts()
    {
        var handler = new MockHttpMessageHandler();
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
            new { location = new { country = "US", latLong = new[] { 39.0438, -77.4874 } } },
            new { location = new { country = "CA", latLong = new[] { 43.6532, -79.3832 } } }
        });
        handler.WhenGet("apis.rovalra.com/v1/servers/region?place_id=1818&region=US").RespondWithJson(new
        {
            servers = new[] { new { server_id = "us-srv-1" } }
        });
        handler.WhenGet("apis.rovalra.com/v1/servers/region?place_id=1818&region=CA").RespondWithJson(new
        {
            servers = new[] { new { server_id = "ca-srv-1" } }
        });
        handler.WhenGet("games.roblox.com/v1/games/1818/servers/0").RespondWithJson(new
        {
            data = new[]
            {
                new { id = "us-srv-1", playing = 8, maxPlayers = 10 }, // 2 open slots
                new { id = "ca-srv-1", playing = 9, maxPlayers = 10 }  // 1 open slot
            }
        });

        using var http = handler.ToHttpClient();
        using var service = new RoValraService(http);

        var twoAccounts = await service.AllocateBetterMatchmakingServersAsync(1818, accountCount: 2, randomize: false);
        twoAccounts.Should().Equal("us-srv-1", "us-srv-1");

        var fourAccounts = await service.AllocateBetterMatchmakingServersAsync(1818, accountCount: 4, randomize: false);
        fourAccounts.Should().Equal("us-srv-1", "us-srv-1", "ca-srv-1", null);
    }

    // =========================================================================
    // Feature #14: R4 Compliant External Companion Backend (5 Tests)
    // =========================================================================

    [Fact]
    [Trait("Requirement", "R4")]
    [Trait("Feature", "F14")]
    [Trait("Category", "R4Companion")]
    public async Task F14_WasapiAudioController_EnforceFocusAutoMute_MutesBackgroundAndPreservesManualMutes()
    {
        var manualSession = new FakeAudioSession(202, "sess-202-manual", initialMuted: true);
        var bgSession = new FakeAudioSession(303, "sess-303-bg", initialMuted: false);
        var focusedSession = new FakeAudioSession(101, "sess-101-fg", initialMuted: false);

        var provider = new FakeAudioSessionProvider([focusedSession, manualSession, bgSession]);
        var audio = new WasapiAudioController(provider);

        await audio.EnforceFocusAutoMuteAsync(101, [101, 202, 303], autoMuteEnabled: true);
        (await audio.IsProcessMutedAsync(101)).Should().BeFalse();
        (await audio.IsProcessMutedAsync(303)).Should().BeTrue();
        manualSession.GetMute().Should().BeTrue();

        // Focus shifts to 303 -> 303 unmuted, 101 auto-muted, 202 remains manually muted
        await audio.EnforceFocusAutoMuteAsync(303, [101, 202, 303], autoMuteEnabled: true);
        (await audio.IsProcessMutedAsync(303)).Should().BeFalse();
        (await audio.IsProcessMutedAsync(101)).Should().BeTrue();
        manualSession.GetMute().Should().BeTrue();

        // Disable auto-mute -> 101 unmuted, 202 manual mute still preserved
        await audio.EnforceFocusAutoMuteAsync(null, [101, 202, 303], autoMuteEnabled: false);
        (await audio.IsProcessMutedAsync(101)).Should().BeFalse();
        manualSession.GetMute().Should().BeTrue();
    }

    [Fact]
    [Trait("Requirement", "R4")]
    [Trait("Feature", "F14")]
    [Trait("Category", "R4Companion")]
    public async Task F14_ProcessErgonomicsService_RealDisposableChildProcess_AppliesPriorityAndEcoQoSWithSetInfoOnly()
    {
        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c \"set /p dummy=\"",
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        });
        proc.Should().NotBeNull();

        try
        {
            var ergonomics = new ProcessErgonomicsService();
            await ergonomics.ApplyProcessProfileAsync(proc!.Id, ProcessPriorityClass.AboveNormal, ecoQoS: false);

            proc.Refresh();
            proc.PriorityClass.Should().Be(ProcessPriorityClass.AboveNormal);

            await ergonomics.ApplyProcessProfileAsync(proc.Id, ProcessPriorityClass.Normal, ecoQoS: true);
            proc.Refresh();
            proc.PriorityClass.Should().Be(ProcessPriorityClass.Normal);

            await ergonomics.ApplyProcessProfileAsync(proc.Id, ProcessPriorityClass.Normal, ecoQoS: false);
        }
        finally
        {
            try
            {
                if (!proc!.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(2000);
                }
            }
            catch { }
        }
    }

    [Fact]
    [Trait("Requirement", "R4")]
    [Trait("Feature", "F14")]
    [Trait("Category", "R4Companion")]
    public async Task F14_ProcessErgonomicsService_NativeWindowHelpers_TogglesTopmostAndBorderlessAndRestoresBounds()
    {
        await StaWpfRunner.RunAsync(async () =>
        {
            using var window = new E2eNativeTestWindow("ErgonomicsTarget", x: 90, y: 80, width: 720, height: 540, visible: true);
            var ergonomics = new ProcessErgonomicsService(interop: null, new Win32WindowInterop());

            (await ergonomics.SetWindowTopmostAsync(window.Hwnd, topmost: true)).Should().BeTrue();
            (await ergonomics.SetWindowTopmostAsync(window.Hwnd, topmost: false)).Should().BeTrue();

            (await ergonomics.SetWindowBorderlessAsync(window.Hwnd, borderless: true)).Should().BeTrue();
            uint borderlessStyle = unchecked((uint)User32.GetWindowLongPtr(window.Hwnd, User32.GWL_STYLE).ToInt64());
            (borderlessStyle & User32.WS_POPUP).Should().Be(User32.WS_POPUP);
            (borderlessStyle & User32.WS_CAPTION).Should().Be(0u);

            (await ergonomics.SetWindowBorderlessAsync(window.Hwnd, borderless: false)).Should().BeTrue();
            var restored = window.GetWindowRect();
            restored.Left.Should().Be(90);
            restored.Top.Should().Be(80);
            restored.Width.Should().Be(720);
            restored.Height.Should().Be(540);
        });

        // Also verify HWND_TOPMOST / HWND_NOTOPMOST z-order insert-after values deterministically
        var spyInterop = new TopmostSpyWindowInterop();
        var spyErgonomics = new ProcessErgonomicsService(interop: null, spyInterop);
        (await spyErgonomics.SetWindowTopmostAsync(0x1234, topmost: true)).Should().BeTrue();
        spyInterop.InsertAfterHistory.Should().ContainInOrder(User32.HWND_TOPMOST);
        (await spyErgonomics.SetWindowTopmostAsync(0x1234, topmost: false)).Should().BeTrue();
        spyInterop.InsertAfterHistory.Should().ContainInOrder(User32.HWND_TOPMOST, User32.HWND_NOTOPMOST);
    }

    [Fact]
    [Trait("Requirement", "R4")]
    [Trait("Feature", "F14")]
    [Trait("Category", "R4Companion")]
    public void F14_SessionTimerService_StopwatchCountdownAndPlaceNotes_TracksElapsedAndPersistsNotes()
    {
        using var sandbox = new TestSandboxPaths();
        var clock = new TestClock();
        var timers = new SessionTimerService(clock, sandbox.Base);

        var sw = timers.StartStopwatch("Boss");
        var cd = timers.StartCountdown("Respawn", TimeSpan.FromSeconds(30));

        clock.Advance(TimeSpan.FromSeconds(12));
        timers.GetTimers().Single(t => t.TimerId == sw.TimerId).Remaining.Should().Be(TimeSpan.FromSeconds(12));
        timers.GetTimers().Single(t => t.TimerId == cd.TimerId).Remaining.Should().Be(TimeSpan.FromSeconds(18));

        timers.PauseTimer(sw.TimerId).Should().BeTrue();
        clock.Advance(TimeSpan.FromSeconds(10));
        timers.GetTimers().Single(t => t.TimerId == sw.TimerId).Remaining.Should().Be(TimeSpan.FromSeconds(12));

        timers.SetPlaceNote(1818, "Use Ice Fruit on Boss");
        new SessionTimerService(clock, sandbox.Base).GetPlaceNote(1818).Should().Be("Use Ice Fruit on Boss");
    }

    [Fact]
    [Trait("Requirement", "R4")]
    [Trait("Feature", "F14")]
    [Trait("Category", "R4Companion")]
    public async Task F14_CompanionHudStateService_RefreshAndFocusSwitch_AggregatesHistoryTimersAudioAndEcoQoS()
    {
        using var sandbox = new TestSandboxPaths();
        var clock = new TestClock(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var startUtc = clock.GetUtcNow().AddSeconds(-40);
        var accId1 = Guid.NewGuid();
        var accId2 = Guid.NewGuid();

        var inst1 = new RunningRobloxInstance(9101, 0x9101, 1, accId1, 101, "Main", "Main", null, false, false, true, "DISPLAY1", 0, startUtc);
        var inst2 = new RunningRobloxInstance(9102, 0x9102, 2, accId2, 202, "Alt", "Alt", null, false, false, false, "DISPLAY1", 0, startUtc);

        var tracker = new StubInstanceTracker([inst1, inst2]);
        var history = new SessionHistoryStore(Path.Combine(sandbox.Base, "hud_history.json"));
        await history.RecordSessionStartAsync(new SessionHistoryEntry
        {
            PlaceId = 189707,
            GameName = "Natural Disaster Survival",
            JobId = "job-hud-10",
            ServerRegion = "US-East",
            EstimatedPingMs = 22,
            ServerStartedAtUtc = clock.GetUtcNow().AddMinutes(-10),
            StartedAtUtc = startUtc.AddSeconds(5),
            ProcessId = 9101,
            AccountId = accId1
        });

        var timers = new SessionTimerService(clock, sandbox.Base);
        timers.StartStopwatch("Round");

        var audio = new WasapiAudioController(new FakeAudioSessionProvider([
            new FakeAudioSession(9101, "s1", false),
            new FakeAudioSession(9102, "s2", false)
        ]));
        var ergCalls = new List<(int Pid, ProcessPriorityClass Priority, bool Eco)>();
        var ergonomics = new ProcessErgonomicsService(new RecordingErgonomicsInterop(ergCalls));

        var settings = new CompanionSettings
        {
            HudEnabled = true,
            AutoMuteBackgroundInstances = true,
            ActiveInstancePriority = ProcessPriorityClass.AboveNormal,
            BackgroundInstanceEcoQoS = true
        };

        await using var hud = new CompanionHudStateService(tracker, history, timers, audio, ergonomics, () => settings, clock);
        await hud.RefreshOnceAsync();

        var snap = hud.CurrentSnapshot;
        snap.PlaceId.Should().Be(189707);
        snap.GameName.Should().Be("Natural Disaster Survival");
        snap.ServerRegion.Should().Be("US-East");
        snap.EstimatedPingMs.Should().Be(22);
        snap.ServerUptime.Should().Be(TimeSpan.FromMinutes(10));
        snap.Timers.Should().ContainSingle();
        (await audio.IsProcessMutedAsync(9101)).Should().BeFalse();
        (await audio.IsProcessMutedAsync(9102)).Should().BeTrue();
        ergCalls.Should().Contain((9101, ProcessPriorityClass.AboveNormal, false));
        ergCalls.Should().Contain((9102, ProcessPriorityClass.Normal, true));

        // Switch focus to inst2
        tracker.SetInstances([inst1 with { IsFocused = false }, inst2 with { IsFocused = true }]);
        await hud.RefreshOnceAsync();

        (await audio.IsProcessMutedAsync(9101)).Should().BeTrue();
        (await audio.IsProcessMutedAsync(9102)).Should().BeFalse();
        ergCalls.Should().Contain((9101, ProcessPriorityClass.Normal, true));
        ergCalls.Should().Contain((9102, ProcessPriorityClass.AboveNormal, false));
    }

    private sealed class TopmostSpyWindowInterop : IWin32WindowInterop
    {
        public List<nint> InsertAfterHistory { get; } = [];
        public bool IsWindow(nint hWnd) => hWnd == 0x1234;
        public bool IsWindowVisible(nint hWnd) => true;
        public uint GetWindowThreadProcessId(nint hWnd, out uint processId) { processId = 1; return 1; }
        public string GetClassName(nint hWnd) => "WINDOWSCLIENT";
        public string GetWindowText(nint hWnd) => "Roblox";
        public bool SetWindowText(nint hWnd, string text) => true;
        public nint GetWindowLongPtr(nint hWnd, int nIndex) => nint.Zero;
        public nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong) => nint.Zero;
        public bool GetWindowRect(nint hWnd, out User32.RECT rect) { rect = default; return false; }
        public User32.RECT GetMonitorRectFromWindow(nint hWnd) => new() { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
        public int GetSystemMetrics(int nIndex) => 1920;
        public bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint flags)
        {
            InsertAfterHistory.Add(hWndInsertAfter);
            return true;
        }
        public nint SendMessage(nint hWnd, uint msg, nint wParam, nint lParam) => nint.Zero;
        public nint LoadImageIcon(string filePath, int cx, int cy) => nint.Zero;
        public (nint SmallIcon, nint LargeIcon) ExtractFirstIconPair(string executablePath) => (nint.Zero, nint.Zero);
        public bool DestroyIcon(nint hIcon) => true;
        public nint SetWinEventHook(uint eventMin, uint eventMax, User32.WinEventDelegate callback, uint idProcess, uint idThread, uint flags) => nint.Zero;
        public bool UnhookWinEvent(nint hWinEventHook) => true;
        public uint GetCurrentThreadId() => 1;
        public bool PeekMessage(out User32.MSG msg, nint hWnd, uint filterMin, uint filterMax, uint removeMsg) { msg = default; return false; }
        public int GetMessage(out User32.MSG msg, nint hWnd, uint filterMin, uint filterMax) { msg = default; return 0; }
        public bool TranslateMessage(ref User32.MSG msg) => false;
        public nint DispatchMessage(ref User32.MSG msg) => nint.Zero;
        public bool PostThreadMessage(uint idThread, uint msg, nint wParam, nint lParam) => true;
    }

    private sealed class StubPingProbe(Func<string, int?> handler) : IPingProbe
    {
        public Task<int?> PingAsync(string ip, int timeoutMs, CancellationToken ct = default) => Task.FromResult(handler(ip));
    }

    private sealed class StubLifecycleMonitor(
        int launcherPid,
        int childPid,
        Func<Task> waitLauncher,
        Func<Task> waitChild) : IProcessLifecycleMonitor
    {
        public IReadOnlyList<int> GetChildProcessIds(int parentPid) => parentPid == launcherPid ? [childPid] : [];
        public bool TryGetProcessStartTimeUtc(int pid, out DateTime startTimeUtc) { startTimeUtc = DateTime.UtcNow; return false; }
        public bool IsProcessRunning(int pid, DateTime? expectedStartTimeUtc = null) => pid == launcherPid || pid == childPid;
        public bool TerminateProcessSafely(int pid, DateTime? expectedStartTimeUtc, TimeSpan gracefulTimeout) => true;
        public Task WaitForProcessExitAsync(int pid, DateTime? expectedStartTimeUtc, CancellationToken ct = default) =>
            pid == launcherPid ? waitLauncher() : pid == childPid ? waitChild() : Task.CompletedTask;
    }

    private sealed class TestClock(DateTimeOffset? initialUtc = null) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtc ?? DateTimeOffset.UnixEpoch;
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) { _ticks += delta.Ticks; _utcNow += delta; }
    }

    private sealed class FakeAudioSession(int pid, string id, bool initialMuted) : IAudioSessionControlHandle
    {
        private bool _muted = initialMuted;
        public int Pid { get; } = pid;
        public string SessionInstanceId { get; } = id;
        public bool GetMute() => _muted;
        public void SetMute(bool muted) => _muted = muted;
    }

    private sealed class FakeAudioSessionProvider(IReadOnlyList<IAudioSessionControlHandle> sessions) : IAudioSessionProvider
    {
        public IReadOnlyList<IAudioSessionControlHandle> GetActiveRenderSessions(CancellationToken ct = default) => sessions;
    }

    private sealed class RecordingErgonomicsInterop(List<(int Pid, ProcessPriorityClass Priority, bool Eco)> calls) : IProcessErgonomicsInterop
    {
        public bool TryApplyPriorityAndEcoQoS(int pid, ProcessPriorityClass priority, bool ecoQoS, out int win32Error)
        {
            calls.Add((pid, priority, ecoQoS));
            win32Error = 0;
            return true;
        }
    }

    private sealed class StubInstanceTracker(IReadOnlyList<RunningRobloxInstance> initial) : IRunningInstanceTracker
    {
        private IReadOnlyList<RunningRobloxInstance> _instances = initial;
        public event EventHandler<IReadOnlyList<RunningRobloxInstance>>? InstancesChanged { add { } remove { } }
        public event EventHandler<RunningRobloxInstance?>? FocusedInstanceChanged { add { } remove { } }
        public void SetInstances(IReadOnlyList<RunningRobloxInstance> instances) => _instances = instances;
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
}
