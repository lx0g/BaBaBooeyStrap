using System.Diagnostics;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Companion;
using BaBaBooeyStrap.Integrations.Matchmaking;
using BaBaBooeyStrap.Integrations.Watcher;
using BaBaBooeyStrap.Integrations.Window;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier3_CrossFeatureCombinations;

[Trait("Tier", "Tier3")]
[Trait("Requirement", "R3")]
[Trait("Feature", "F12")]
[Trait("Feature", "F13")]
public sealed class M3_Watcher_With_SessionHistoryRoValraAndCompanionTests
{
    [Fact]
    public async Task T3_WatcherSession_With_SessionHistoryStoreAndRoValra_RecordsChildPidRegionAndEndTime()
    {
        using var sandbox = new TestSandboxPaths();
        string logPath = Path.Combine(sandbox.RobloxLogs, "Player_t3_history.log");
        await File.WriteAllTextAsync(logPath, "");

        var handler = new MockHttpMessageHandler();
        handler.WhenGet("ipinfo.io/128.116.119.5/json").RespondWithJson(new
        {
            ip = "128.116.119.5",
            city = "Ashburn",
            region = "Virginia",
            country = "US",
            loc = "39.0438,-77.4874"
        });
        using var http = handler.ToHttpClient();
        using var rovalra = new RoValraService(http, new StubPingProbe(_ => 21));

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
        var monitor = new StubLifecycleMonitor(4300, 4301, () => launcherExited.Task, () => childExited.Task);

        using var session = new WatcherSession(
            new WatcherData { ProcessId = 4300, AccountId = Guid.NewGuid(), AccountUsername = "HistoryUser", LogFile = logPath },
            watcher,
            monitor,
            discordRpc: null,
            windowManipulation: null,
            logger: null,
            gracefulCloseTimeout: TimeSpan.FromMilliseconds(10),
            ownsIntegrations: false,
            historyStore: historyStore,
            authService: null,
            matchmaking: rovalra,
            isRobloxPlayerProcess: pid => pid == 4301);

        Task runTask = session.RunAsync();
        launcherExited.SetResult();
        await Task.Delay(40);

        await File.AppendAllTextAsync(logPath, string.Join("\n",
        [
            "! Joining game 'job-t3-hist' place 1818 at 128.116.119.5",
            "serverId: 128.116.119.5|53640"
        ]) + "\n");

        await joinTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(80);
        childExited.SetResult();
        await runTask.WaitAsync(TimeSpan.FromSeconds(3));

        var entries = await historyStore.GetRecentAsync(10);
        entries.Should().ContainSingle();
        entries[0].ProcessId.Should().Be(4301);
        entries[0].PlaceId.Should().Be(1818);
        entries[0].ServerRegion.Should().Be("US-East");
        entries[0].EstimatedPingMs.Should().Be(21);
        entries[0].EndedAtUtc.Should().NotBeNull();
    }

    [Fact]
    [Trait("Feature", "F14")]
    [Trait("Category", "R4Companion")]
    public async Task T3_SessionHistoryStore_With_RoValraAndCompanionHudState_FallbacksPingAndTracksServerUptime()
    {
        using var sandbox = new TestSandboxPaths();
        var clock = new TestClock(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("https://games.roblox.com/v1/games/189707/servers/0").RespondWithJson(new
        {
            data = new[]
            {
                new { id = "job-fallback-ping", playing = 5, maxPlayers = 10, ping = 33, fps = 60.0 }
            }
        });
        using var http = handler.ToHttpClient();
        using var rovalra = new RoValraService(http);

        var history = new SessionHistoryStore(Path.Combine(sandbox.Base, "hud_history.json"));
        await history.RecordSessionStartAsync(new SessionHistoryEntry
        {
            PlaceId = 189707,
            GameName = "Natural Disaster Survival",
            JobId = "job-fallback-ping",
            ServerRegion = "US-East",
            EstimatedPingMs = null, // Force fallback lookup from RoValraService
            ServerStartedAtUtc = clock.GetUtcNow().AddMinutes(-22),
            StartedAtUtc = clock.GetUtcNow().AddSeconds(-30),
            ProcessId = 8201
        });

        var inst = new RunningRobloxInstance(8201, 0x8201, 1, null, 10, "PingTester", "PingTester", null, false, false, true, "DISPLAY1", 0, clock.GetUtcNow().AddSeconds(-35));
        await using var hud = new CompanionHudStateService(
            new FakeTracker([inst]),
            history,
            new SessionTimerService(clock, sandbox.Base),
            new NoopAudioController(),
            new ProcessErgonomicsService(new NoopErgInterop()),
            () => new CompanionSettings { HudEnabled = true },
            clock,
            rovalra);

        await hud.RefreshOnceAsync();

        var snap = hud.CurrentSnapshot;
        snap.EstimatedPingMs.Should().Be(33);
        snap.ServerUptime.Should().Be(TimeSpan.FromMinutes(22));
        snap.SessionDuration.Should().Be(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task T3_ActivityWatcher_With_RunningInstanceTracker_UpdatesWindowTitleWithLiveServerCode()
    {
        await StaWpfRunner.RunAsync(async () =>
        {
            using var sandbox = new TestSandboxPaths();
            using var win = new E2eNativeTestWindow("Roblox", visible: true);

            var mon = new MonitorInfo(
                1,
                @"\\.\DISPLAY1",
                true,
                new User32.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 },
                new User32.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 });
            var settings = new Settings { AutoTagMultiInstanceWindowTitle = true };

            await using var tracker = new RunningInstanceTracker(
                () => settings,
                new Win32WindowInterop(),
                new FakeMonitorProvider([mon]),
                windowProbe: () => [new ObservedRobloxWindow(8301, win.Hwnd, win.GetTitle(), false, true, mon)]);

            tracker.RegisterLaunchedAccount(8301, new RobloxAccount { UserId = 777, Username = "Player" });
            win.GetTitle().Should().Be("[#1] Player - Roblox");

            var handler = new MockHttpMessageHandler();
            handler.WhenGet("ipinfo.io/128.116.119.5/json").RespondWithJson(new
            {
                ip = "128.116.119.5",
                city = "Ashburn",
                region = "Virginia",
                country = "US",
                loc = "39.0438,-77.4874"
            });
            using var http = handler.ToHttpClient();
            using var rovalra = new RoValraService(http);

            string logPath = Path.Combine(sandbox.RobloxLogs, "Player_title_update.log");
            await using var fs = new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
            await using var writer = new StreamWriter(fs, Encoding.UTF8) { AutoFlush = true };
            await using var watcher = new ActivityWatcher(options: new ActivityWatcherOptions
            {
                PollInterval = TimeSpan.FromMilliseconds(15),
                RpcRateLimit = TimeSpan.Zero
            });

            var joinTcs = new TaskCompletionSource<GameJoinEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher.GameJoined += (_, e) => joinTcs.TrySetResult(e);
            watcher.StartWatching(logPath);

            writer.WriteLine("! Joining game 'job-us-1' place 1818 at 128.116.119.5");
            writer.WriteLine("serverId: 128.116.119.5|53640");

            var joined = await joinTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var geo = await rovalra.ResolveServerLocationAsync(joined.ServerIp);
            geo.Should().NotBeNull();

            tracker.UpdateServerCode(8301, geo!.Country);
            win.GetTitle().Should().Be("[#1] [US] Player - Roblox");
        });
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
        private DateTimeOffset _utcNow = initialUtc;
        public override DateTimeOffset GetUtcNow() => _utcNow;
    }

    private sealed class FakeTracker(IReadOnlyList<RunningRobloxInstance> instances) : IRunningInstanceTracker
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

    private sealed class NoopAudioController : IWasapiAudioController
    {
        public Task SetProcessMutedAsync(int pid, bool muted, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool?> IsProcessMutedAsync(int pid, CancellationToken ct = default) => Task.FromResult<bool?>(false);
        public Task EnforceFocusAutoMuteAsync(int? focusedRobloxPid, IReadOnlyCollection<int> allRobloxPids, bool autoMuteEnabled, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopErgInterop : IProcessErgonomicsInterop
    {
        public bool TryApplyPriorityAndEcoQoS(int pid, ProcessPriorityClass priority, bool ecoQoS, out int win32Error) { win32Error = 0; return true; }
    }

    private sealed class FakeMonitorProvider(IReadOnlyList<MonitorInfo> monitors) : IMonitorProvider
    {
        public IReadOnlyList<MonitorInfo> GetMonitors() => monitors;
        public MonitorInfo GetPrimaryMonitor() => monitors[0];
        public MonitorInfo GetMonitorFromCursor() => monitors[0];
        public MonitorInfo GetMonitorFromWindow(nint hWnd) => monitors[0];
        public MonitorInfo? FindMonitorByDeviceName(string? deviceName) => monitors[0];
    }
}
