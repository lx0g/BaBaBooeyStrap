using System.Diagnostics;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Companion;
using BaBaBooeyStrap.Integrations.Watcher;
using BaBaBooeyStrap.Integrations.Window;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier4_RealWorldScenarios;

[Trait("Tier", "Tier4")]
[Trait("Requirement", "R4")]
[Trait("Feature", "F11")]
[Trait("Feature", "F12")]
[Trait("Feature", "F14")]
[Trait("Category", "R4Companion")]
public sealed class Scenario10_R4CompanionBackendEndToEndTests
{
    [Fact]
    public async Task Scenario10_R4CompanionBackend_MultiInstanceFocusAudioEcoQoSWindowTimersAndCleanup_EndToEnd()
    {
        await StaWpfRunner.RunAsync(async () =>
        {
            using var sandbox = new TestSandboxPaths();
            var clock = new TestClock(DateTimeOffset.UtcNow);

            // 1. Launch two real Win32 E2eNativeTestWindows + one real short-lived disposable child cmd.exe
            using var win1 = new E2eNativeTestWindow("Roblox", x: 60, y: 60, width: 800, height: 600, visible: true);
            using var win2 = new E2eNativeTestWindow("Roblox", x: 100, y: 100, width: 800, height: 600, visible: true);

            using var dummyChild = Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/c \"set /p dummy=\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            dummyChild.Should().NotBeNull();

            try
            {
                int pid1 = dummyChild!.Id;
                int pid2 = Environment.ProcessId + 50_000; // Virtual secondary PID mapped to win2 in probe

                var mon = new MonitorInfo(
                    1,
                    @"\\.\DISPLAY1",
                    true,
                    new User32.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 },
                    new User32.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 });

                bool focusOnFirst = true;
                var appSettings = new Settings { AutoTagMultiInstanceWindowTitle = true };

                await using var tracker = new RunningInstanceTracker(
                    () => appSettings,
                    new Win32WindowInterop(),
                    new FakeMonitorProvider([mon]),
                    windowProbe: () =>
                    [
                        new ObservedRobloxWindow(pid1, win1.Hwnd, win1.GetTitle(), false, focusOnFirst, mon),
                        new ObservedRobloxWindow(pid2, win2.Hwnd, win2.GetTitle(), false, !focusOnFirst, mon)
                    ]);

                tracker.RegisterLaunchedAccount(pid1, new RobloxAccount { Id = Guid.NewGuid(), UserId = 111, Username = "MainAcc" });
                tracker.RegisterLaunchedAccount(pid2, new RobloxAccount { Id = Guid.NewGuid(), UserId = 222, Username = "AltAcc" });
                win1.GetTitle().Should().Be("[#1] MainAcc - Roblox");
                win2.GetTitle().Should().Be("[#2] AltAcc - Roblox");

                // 2. Simulate active Roblox log stream -> ActivityWatcher -> SessionHistoryStore
                string logPath = Path.Combine(sandbox.RobloxLogs, "Player_s10.log");
                await using var logFs = new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                await using var logWriter = new StreamWriter(logFs, Encoding.UTF8) { AutoFlush = true };
                await using var watcher = new ActivityWatcher(options: new ActivityWatcherOptions
                {
                    PollInterval = TimeSpan.FromMilliseconds(15),
                    RpcRateLimit = TimeSpan.Zero
                });

                var joinTcs = new TaskCompletionSource<GameJoinEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
                watcher.GameJoined += (_, e) => joinTcs.TrySetResult(e);
                watcher.StartWatching(logPath);

                logWriter.WriteLine("! Joining game 'job-s10-boss' place 189707 at 128.116.119.5");
                logWriter.WriteLine("Server Prefix: 0.650.0_20261206T154500Z_RCC_s10");
                logWriter.WriteLine("serverId: 128.116.119.5|53640");

                var joined = await joinTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));

                var history = new SessionHistoryStore(Path.Combine(sandbox.Base, "SessionHistory.json"));
                await history.RecordSessionStartAsync(new SessionHistoryEntry
                {
                    PlaceId = long.Parse(joined.PlaceId),
                    GameName = "Natural Disaster Survival",
                    JobId = joined.JobId,
                    ServerRegion = "US-East",
                    EstimatedPingMs = 25,
                    ServerStartedAtUtc = clock.GetUtcNow().AddMinutes(-15),
                    StartedAtUtc = clock.GetUtcNow().AddSeconds(-20),
                    ProcessId = pid1
                });

                // 3. Configure R4 Companion Backend: WASAPI fake, real ProcessErgonomicsService on dummyChild, SessionTimerService
                var s1 = new FakeAudioSession(pid1, "sess-pid1", false);
                var s2 = new FakeAudioSession(pid2, "sess-pid2", false);
                var audio = new WasapiAudioController(new FakeAudioSessionProvider([s1, s2]));

                var ergRecorder = new HybridErgonomicsInterop(pid1);
                var ergonomics = new ProcessErgonomicsService(ergRecorder, new Win32WindowInterop());
                var timers = new SessionTimerService(clock, sandbox.Base);
                var swTimer = timers.StartStopwatch("BossRun");
                timers.SetPlaceNote(189707, "Stay on high ground");

                var companionSettings = new CompanionSettings
                {
                    HudEnabled = true,
                    AutoMuteBackgroundInstances = true,
                    ActiveInstancePriority = ProcessPriorityClass.AboveNormal,
                    BackgroundInstanceEcoQoS = true,
                    ComplianceAcknowledged = true
                };

                await using var hud = new CompanionHudStateService(
                    tracker,
                    history,
                    timers,
                    audio,
                    ergonomics,
                    () => companionSettings,
                    clock);

                // 4. First refresh: focus on pid1 -> pid1 AboveNormal + unmuted, pid2 EcoQoS + muted
                await hud.RefreshOnceAsync();
                dummyChild.Refresh();
                dummyChild.PriorityClass.Should().Be(ProcessPriorityClass.AboveNormal);
                s1.GetMute().Should().BeFalse();
                s2.GetMute().Should().BeTrue();
                hud.CurrentSnapshot.PlaceId.Should().Be(189707);
                hud.CurrentSnapshot.GameName.Should().Be("Natural Disaster Survival");
                hud.CurrentSnapshot.Timers.Should().ContainSingle();
                timers.GetPlaceNote(189707).Should().Be("Stay on high ground");

                // 5. Window borderless/topmost ergonomics on real E2eNativeTestWindow
                (await ergonomics.SetWindowTopmostAsync(win1.Hwnd, true)).Should().BeTrue();
                (await ergonomics.SetWindowBorderlessAsync(win1.Hwnd, true)).Should().BeTrue();
                (await ergonomics.SetWindowBorderlessAsync(win1.Hwnd, false)).Should().BeTrue();
                win1.GetWindowRect().Width.Should().Be(800);
                win1.GetWindowRect().Height.Should().Be(600);

                // 6. Focus transitions to pid2 -> pid1 gets EcoQoS + auto-muted; clock advances
                clock.Advance(TimeSpan.FromSeconds(15));
                focusOnFirst = false;
                tracker.RefreshNow();
                await hud.RefreshOnceAsync();

                dummyChild!.Refresh();
                dummyChild.PriorityClass.Should().Be(ProcessPriorityClass.Normal);
                s1.GetMute().Should().BeTrue();
                s2.GetMute().Should().BeFalse();
                timers.GetTimers().Single(t => t.TimerId == swTimer.TimerId).Remaining.Should().Be(TimeSpan.FromSeconds(15));

                // 7. StopAsync restores all applied ergonomics & unmutes auto-muted sessions cleanly
                await hud.StopAsync();
                ergRecorder.Calls.Should().Contain((pid1, ProcessPriorityClass.Normal, false));
                s1.GetMute().Should().BeFalse();
                s2.GetMute().Should().BeFalse();
            }
            finally
            {
                try
                {
                    if (dummyChild != null && !dummyChild.HasExited)
                    {
                        dummyChild.Kill(entireProcessTree: true);
                        dummyChild.WaitForExit(2000);
                    }
                }
                catch { }
            }
        });
    }

    private sealed class HybridErgonomicsInterop(int realPid) : IProcessErgonomicsInterop
    {
        private readonly IProcessErgonomicsInterop _real = CreateDefaultInterop();
        public List<(int Pid, ProcessPriorityClass Priority, bool Eco)> Calls { get; } = [];

        public bool TryApplyPriorityAndEcoQoS(int pid, ProcessPriorityClass priority, bool ecoQoS, out int win32Error)
        {
            Calls.Add((pid, priority, ecoQoS));
            if (pid == realPid)
            {
                return _real.TryApplyPriorityAndEcoQoS(pid, priority, ecoQoS, out win32Error);
            }

            win32Error = 0;
            return true;
        }

        private static IProcessErgonomicsInterop CreateDefaultInterop()
        {
            var svc = new ProcessErgonomicsService();
            var field = typeof(ProcessErgonomicsService).GetField("_interop", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            return (IProcessErgonomicsInterop)field.GetValue(svc)!;
        }
    }

    private sealed class TestClock(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtc;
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

    private sealed class FakeMonitorProvider(IReadOnlyList<MonitorInfo> monitors) : IMonitorProvider
    {
        public IReadOnlyList<MonitorInfo> GetMonitors() => monitors;
        public MonitorInfo GetPrimaryMonitor() => monitors[0];
        public MonitorInfo GetMonitorFromCursor() => monitors[0];
        public MonitorInfo GetMonitorFromWindow(nint hWnd) => monitors[0];
        public MonitorInfo? FindMonitorByDeviceName(string? deviceName) => monitors[0];
    }
}
