using System.Diagnostics;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Companion;
using BaBaBooeyStrap.Integrations.Matchmaking;
using BaBaBooeyStrap.Integrations.Watcher;
using BaBaBooeyStrap.Integrations.Window;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier4_RealWorldScenarios;

[Trait("Tier", "Tier4")]
[Trait("Requirement", "R3")]
[Trait("Feature", "F12")]
[Trait("Feature", "F13")]
[Trait("Feature", "F14")]
[Trait("Category", "R4Companion")]
public sealed class Scenario8_ServerBrowserHistoryRejoinAndCompanionTelemetryTests
{
    [Fact]
    public async Task Scenario8_LiveServerBrowserPingProbeHistoryRejoin_And_CompanionHudTelemetry_EndToEnd()
    {
        using var sandbox = new TestSandboxPaths();
        var clock = new TestClock(new DateTimeOffset(2026, 12, 6, 15, 0, 0, TimeSpan.Zero));
        using var win = new E2eNativeTestWindow("Roblox", visible: true);

        // 1. Configure mocked Roblox Server Browser, IpInfo, and RoValra endpoints + Ping/TCP probes
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("ipinfo.io/128.116.119.5/json").RespondWithJson(new
        {
            ip = "128.116.119.5",
            city = "Ashburn",
            region = "Virginia",
            country = "US",
            loc = "39.0438,-77.4874"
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
        handler.WhenGet("apis.rovalra.com/v1/servers/region?place_id=189707&region=US").RespondWithJson(new
        {
            servers = new[]
            {
                new { server_id = "job-s8-initial" },
                new { server_id = "job-s8-faster" }
            }
        });
        handler.WhenGet("https://games.roblox.com/v1/games/189707/servers/0?sortOrder=Desc&excludeFullGames=true&limit=100")
            .RespondWithJson(new
            {
                nextPageCursor = (string?)null,
                data = new[]
                {
                    new { id = "job-s8-initial", playing = 5, maxPlayers = 10, ping = 65, fps = 59.5 },
                    new { id = "job-s8-faster", playing = 3, maxPlayers = 10, ping = 19, fps = 60.0 }
                }
            });

        using var http = handler.ToHttpClient();
        using var rovalra = new RoValraService(
            httpClient: http,
            pingProbe: new StubPingProbe(ip => ip == "128.116.119.5" ? 24 : null),
            logger: null,
            clientLatitude: 39.0438,
            clientLongitude: -77.4874,
            tcpRttProbe: (ip, port, _, _) => Task.FromResult<int?>(ip == "1.1.1.1" && port == 443 ? 28 : null));

        // 2. ActivityWatcher + WatcherSession record initial join into SessionHistoryStore
        string logPath = Path.Combine(sandbox.RobloxLogs, "Player_s8.log");
        await File.WriteAllTextAsync(logPath, "");

        var historyStore = new SessionHistoryStore(Path.Combine(sandbox.Base, "SessionHistory.json"));
        await using var watcher = new ActivityWatcher(options: new ActivityWatcherOptions
        {
            PollInterval = TimeSpan.FromMilliseconds(15),
            RpcRateLimit = TimeSpan.Zero
        });

        var joinTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.GameJoined += (_, _) => joinTcs.TrySetResult();

        var launcherExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var childExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lifecycle = new StubLifecycleMonitor(7400, 7401, () => launcherExited.Task, () => childExited.Task);

        using var session = new WatcherSession(
            new WatcherData { ProcessId = 7400, AccountId = Guid.NewGuid(), AccountUsername = "BrowserPlayer", LogFile = logPath },
            watcher,
            lifecycle,
            discordRpc: null,
            windowManipulation: null,
            logger: null,
            gracefulCloseTimeout: TimeSpan.FromMilliseconds(10),
            ownsIntegrations: false,
            historyStore: historyStore,
            authService: null,
            matchmaking: rovalra,
            isRobloxPlayerProcess: pid => pid == 7401);

        Task runTask = session.RunAsync();
        launcherExited.SetResult();
        await Task.Delay(40);

        await File.AppendAllTextAsync(logPath, string.Join("\n",
        [
            "! Joining game 'job-s8-initial' place 189707 at 128.116.119.5",
            "Server Prefix: 0.650.0_20261206T144500Z_RCC_abc1",
            "serverId: 128.116.119.5|53640"
        ]) + "\n");

        await joinTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(80);

        // 3. CompanionHudStateService aggregates live telemetry from SessionHistoryStore + RunningInstanceTracker
        var tracker = new StubTracker([
            new RunningRobloxInstance(7401, win.Hwnd, 1, null, 1, "BrowserPlayer", "BrowserPlayer", null, false, false, true, "DISPLAY1", 0, clock.GetUtcNow().AddSeconds(-10))
        ]);
        await using var hud = new CompanionHudStateService(
            tracker,
            historyStore,
            new SessionTimerService(clock, sandbox.Base),
            new NoopAudio(),
            new ProcessErgonomicsService(new NoopErgInterop()),
            () => new CompanionSettings { HudEnabled = true },
            clock,
            rovalra);

        await hud.RefreshOnceAsync();
        hud.CurrentSnapshot.PlaceId.Should().Be(189707);
        hud.CurrentSnapshot.JobId.Should().Be("job-s8-initial");
        hud.CurrentSnapshot.ServerRegion.Should().Be("US-East");
        hud.CurrentSnapshot.EstimatedPingMs.Should().Be(24);
        hud.CurrentSnapshot.ServerUptime.Should().BeGreaterOrEqualTo(TimeSpan.FromMinutes(15));

        // 4. Browse live public servers, probe RTT, find lowest-ping hop target, and build 1-click rejoin URI
        var page = await rovalra.BrowsePublicServersAsync(189707, new ServerBrowserQuery(SortByPing: true));
        page.Servers.Select(s => s.Id).Should().Equal("job-s8-faster", "job-s8-initial");

        (await rovalra.ProbeEndpointRttAsync("128.116.119.5")).Should().Be(24);
        (await rovalra.ProbeEndpointRttAsync("1.1.1.1", port: 443)).Should().Be(28);

        var hop = await rovalra.FindLowestPingServerAsync(189707, currentJobId: "job-s8-initial");
        hop.Should().NotBeNull();
        hop!.ServerId.Should().Be("job-s8-faster");
        hop.PingMs.Should().Be(19);

        var recent = await historyStore.GetRecentAsync(10);
        recent.Should().ContainSingle(e => e.PlaceId == 189707 && e.JobId == "job-s8-initial");

        var uriBuilder = new PlaceLauncherUriBuilder
        {
            PlaceId = recent[0].PlaceId,
            JobId = hop.ServerId
        };
        string rejoinUrl = uriBuilder.BuildPlaceLauncherUrl();
        rejoinUrl.Should().Contain("request=RequestGameJob");
        rejoinUrl.Should().Contain("placeId=189707");
        rejoinUrl.Should().Contain("gameId=job-s8-faster");

        childExited.SetResult();
        await runTask.WaitAsync(TimeSpan.FromSeconds(3));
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

    private sealed class TestClock(DateTimeOffset initialUtc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => initialUtc;
    }

    private sealed class StubTracker(IReadOnlyList<RunningRobloxInstance> instances) : IRunningInstanceTracker
    {
        public event EventHandler<IReadOnlyList<RunningRobloxInstance>>? InstancesChanged { add { } remove { } }
        public event EventHandler<RunningRobloxInstance?>? FocusedInstanceChanged { add { } remove { } }
        public IReadOnlyList<RunningRobloxInstance> GetRunningInstances() => instances;
        public RunningRobloxInstance? GetFocusedInstance() => instances.FirstOrDefault(i => i.IsFocused);
        public void Start() { }
        public void Stop() { }
        public void RefreshNow() { }
        public void RegisterLaunchedAccount(int pid, RobloxAccount account) { }
        public bool TryAssociateUserId(int pid, long userId) => false;
        public void MarkTitleManagedExternally(int pid, bool managed) { }
        public IReadOnlyDictionary<string, string> GetPlaceholdersForPid(int pid) => new Dictionary<string, string>();
        public void Dispose() { }
    }

    private sealed class NoopAudio : IWasapiAudioController
    {
        public Task SetProcessMutedAsync(int pid, bool muted, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool?> IsProcessMutedAsync(int pid, CancellationToken ct = default) => Task.FromResult<bool?>(false);
        public Task EnforceFocusAutoMuteAsync(int? focusedRobloxPid, IReadOnlyCollection<int> allRobloxPids, bool autoMuteEnabled, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopErgInterop : IProcessErgonomicsInterop
    {
        public bool TryApplyPriorityAndEcoQoS(int pid, ProcessPriorityClass priority, bool ecoQoS, out int win32Error) { win32Error = 0; return true; }
    }
}
