using System.Diagnostics;
using System.Windows.Threading;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Core.Launch;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Integrations.Window;
using BaBaBooeyStrap.MultiInstance;
using BaBaBooeyStrap.MultiInstance.Abstractions;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier1_FeatureCoverage;

[Trait("Tier", "Tier1")]
[Trait("Requirement", "R1")]
public sealed class M3_MultiInstanceLaunchAndWindowTests
{
    // =========================================================================
    // Feature #10: Unified LaunchCoordinator, LaunchReadinessBarrier,
    //              GlobalSettingsGuard & -nohold IPC (5 Tests)
    // =========================================================================

    [Fact]
    [Trait("Feature", "F10")]
    public async Task F10_LaunchCoordinator_ConcurrentUiTrayCliLaunches_SerializesThroughSingleSemaphoreAndMarksWasQueued()
    {
        int active = 0;
        int maxActive = 0;
        var uiEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseUi = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var coordinator = new LaunchCoordinator(async (req, ct) =>
        {
            int now = Interlocked.Increment(ref active);
            int prev;
            do
            {
                prev = Volatile.Read(ref maxActive);
                if (now <= prev) break;
            } while (Interlocked.CompareExchange(ref maxActive, now, prev) != prev);

            try
            {
                if (req.RawTargetInput == "ui")
                {
                    uiEntered.TrySetResult();
                    await releaseUi.Task.WaitAsync(ct);
                }

                return new LaunchExecutionResult(true, null, 1000 + req.RawTargetInput!.Length, null);
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        });

        Task<LaunchExecutionResult> uiTask = coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "ui"));
        await uiEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        coordinator.IsLaunchInProgress.Should().BeTrue();
        Task<LaunchExecutionResult> trayTask = coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "tray"));
        Task<LaunchExecutionResult> cliTask = coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "cli"));

        coordinator.PendingLaunchCount.Should().Be(3);

        releaseUi.SetResult();

        var uiResult = await uiTask;
        var trayResult = await trayTask;
        var cliResult = await cliTask;

        maxActive.Should().Be(1);
        uiResult.WasQueued.Should().BeFalse();
        trayResult.WasQueued.Should().BeTrue();
        cliResult.WasQueued.Should().BeTrue();
        coordinator.IsLaunchInProgress.Should().BeFalse();
        coordinator.PendingLaunchCount.Should().Be(0);
    }

    [Fact]
    [Trait("Feature", "F10")]
    public async Task F10_LaunchCoordinator_NoHoldCliFlag_ForwardsNoHoldReleasesMutexAndSkipsLaunchGate()
    {
        using var mutexHelper = new ParameterizedMutexTestHelper("F10_NoHold");
        await using var controller = new WindowsMultiInstanceController(mutexHelper.MutexName, mutexHelper.EventName);
        (await controller.EnableAsync()).OwnsMutex.Should().BeTrue();

        var gate = new LaunchGate(controller);
        LaunchRequest? observed = null;

        await using var coordinator = new LaunchCoordinator(
            execute: null,
            multiInstanceController: controller,
            launchGate: gate);

        var launchSettings = new LaunchSettings(["-nohold", "-account", "AltTwo"]);
        launchSettings.NoHoldFlag.Active.Should().BeTrue();

        var result = await coordinator.LaunchAsync(
            new LaunchRequest(LaunchSettings: launchSettings, ForceDisableMultiInstance: false),
            (effective, _) =>
            {
                observed = effective;
                return Task.FromResult(new LaunchExecutionResult(true, null, 4567, null));
            });

        result.Success.Should().BeTrue();
        observed.Should().NotBeNull();
        observed!.ForceDisableMultiInstance.Should().BeTrue();
        controller.GetStatus().Enabled.Should().BeFalse();
        controller.GetStatus().OwnsMutex.Should().BeFalse();
    }

    [Fact]
    [Trait("Feature", "F10")]
    public async Task F10_LaunchReadinessBarrier_ExplicitSignalOrResponsiveNativeWindow_ResolvesWithoutBlindDelay()
    {
        // Case 1: Explicit readiness signal resolves immediately
        var supervisor = new ProcessSupervisor();
        var barrier = new LaunchReadinessBarrier(supervisor);

        var sw = Stopwatch.StartNew();
        Task<ClientReadinessResult> signalWait = barrier.WaitForClientReadyAsync(
            pid: 9101,
            options: new ClientReadinessOptions(Timeout: TimeSpan.FromSeconds(10)));

        barrier.SignalClientReady(9101);
        ClientReadinessResult signalResult = await signalWait;
        sw.Stop();

        signalResult.Ready.Should().BeTrue();
        signalResult.TimedOut.Should().BeFalse();
        sw.ElapsedMilliseconds.Should().BeLessThan(300);

        // Case 2: Responsive Win32 E2eNativeTestWindow discovered by ProcessSupervisor probe
        using var window = new E2eNativeTestWindow("ReadyClientWindow", visible: true);
        var windowSupervisor = new ProcessSupervisor(
            clientWindowProbe: () => [new ClientWindowInfo(9102, window.Hwnd, IsVisible: true)],
            processNames: ["RobloxPlayerBeta"],
            responsivenessProbe: (_, _) => true);

        var windowBarrier = new LaunchReadinessBarrier(windowSupervisor);
        ClientReadinessResult windowResult = await windowBarrier.WaitForClientReadyAsync(
            pid: 9102,
            options: new ClientReadinessOptions(Timeout: TimeSpan.FromSeconds(2), PollInterval: TimeSpan.FromMilliseconds(20)));

        windowResult.Ready.Should().BeTrue();
        windowResult.MainWindowHandle.Should().Be(window.Hwnd);
        windowResult.MessagePumpResponsive.Should().BeTrue();
    }

    [Fact]
    [Trait("Feature", "F10")]
    public async Task F10_GlobalSettingsGuard_SignalDrivenLifecycle_ProtectsReadOnlyUntilTrackedPidsExit()
    {
        using var sandbox = new TestSandboxPaths();
        GlobalSettingsManager.EnsureConfigured(sandbox.RobloxGlobalSettings, defaultFps: 144);
        var manager = new GlobalSettingsManager(sandbox.RobloxGlobalSettings);

        var livePids = new List<int> { 7001, 7002 };
        using var guard = new GlobalSettingsGuard(manager, sandbox.Base, () => livePids.ToArray());

        string originalXml = await File.ReadAllTextAsync(sandbox.RobloxGlobalSettings);
        var afkProfile = RobloxClientSettingsProfile.CreateAfkLowPerfPreset();

        await using (await guard.BeginLaunchSessionAsync())
        {
            guard.EnsureBackupCaptured();
            guard.ApplyProfileForLaunch(afkProfile);

            manager.Load();
            manager.FramerateCap.Should().Be(30);

            guard.RestoreOriginalAndProtect(livePids, enableReadOnlyProtection: true);
        }

        await File.ReadAllTextAsync(sandbox.RobloxGlobalSettings);
        manager.ReadOnlyLocked.Should().BeTrue();
        guard.IsProtectionActive.Should().BeTrue();
        File.ReadAllText(sandbox.RobloxGlobalSettings).Should().Be(originalXml);

        // First PID exits -> still locked
        livePids.Remove(7001);
        await WaitUntilAsync(() => guard.ProtectedPids.Count == 1, TimeSpan.FromSeconds(2));
        manager.ReadOnlyLocked.Should().BeTrue();

        // Final PID exits -> ReadOnly unlocked and guard state file cleaned up
        livePids.Clear();
        await WaitUntilAsync(
            () => !guard.IsProtectionActive && !File.Exists(Path.Combine(sandbox.Base, "global_settings_guard.json")),
            TimeSpan.FromSeconds(3));
        manager.ReadOnlyLocked.Should().BeFalse();
    }

    [Fact]
    [Trait("Feature", "F10")]
    public async Task F10_GlobalSettingsGuard_PrimaryAndAltCoexistence_KeepsWritableForPrimaryAndLocksOnExit()
    {
        using var sandbox = new TestSandboxPaths();
        GlobalSettingsManager.EnsureConfigured(sandbox.RobloxGlobalSettings, defaultFps: 120);
        var manager = new GlobalSettingsManager(sandbox.RobloxGlobalSettings);

        const int altPid = 8001;
        const int primaryPid = 8100;
        var livePids = new List<int> { altPid };
        using var guard = new GlobalSettingsGuard(manager, sandbox.Base, () => livePids.ToArray());

        // 1. Alt launches first -> ReadOnly active
        await using (await guard.BeginLaunchSessionAsync())
        {
            guard.EnsureBackupCaptured();
            guard.RestoreOriginalAndProtect([altPid], enableReadOnlyProtection: true, primaryPids: null);
        }
        manager.ReadOnlyLocked.Should().BeTrue();
        guard.IsPrimaryAccountActive.Should().BeFalse();

        // 2. Primary launches alongside alt -> ReadOnly lifted
        livePids.Add(primaryPid);
        await using (await guard.BeginLaunchSessionAsync())
        {
            guard.EnsureBackupCaptured();
            guard.RestoreOriginalAndProtect([altPid], enableReadOnlyProtection: true, primaryPids: [primaryPid]);
        }
        manager.ReadOnlyLocked.Should().BeFalse();
        guard.IsPrimaryAccountActive.Should().BeTrue();

        // 3. Primary changes FPS cap to 240, then exits -> ReadOnly re-engages for remaining alt
        manager.Load();
        manager.FramerateCap = 240;
        manager.Save();

        livePids.Remove(primaryPid);
        await WaitUntilAsync(() => !guard.IsPrimaryAccountActive && manager.ReadOnlyLocked, TimeSpan.FromSeconds(3));
        guard.IsProtectionActive.Should().BeTrue();

        // 4. Alt exits -> unlocked & primary's 240 FPS cap preserved
        livePids.Clear();
        await WaitUntilAsync(() => !guard.IsProtectionActive, TimeSpan.FromSeconds(3));
        manager.Load();
        manager.FramerateCap.Should().Be(240);
    }

    // =========================================================================
    // Feature #11: Async Multi-Instance, IPC, Window Tracking,
    //              Tiling, Layout & GlobalHotkeys (6 Tests)
    // =========================================================================

    [Fact]
    [Trait("Feature", "F11")]
    public async Task F11_WindowsMultiInstanceController_EnableAsyncDisableAsync_AcquiresAndReleasesScopedMutexNonBlocking()
    {
        using var mutexHelper = new ParameterizedMutexTestHelper("F11_AsyncMutex");
        await using var controller = new WindowsMultiInstanceController(mutexHelper.MutexName, mutexHelper.EventName);

        var enabled = await controller.EnableAsync();
        enabled.Enabled.Should().BeTrue();
        enabled.OwnsMutex.Should().BeTrue();
        mutexHelper.IsMutexHeld().Should().BeTrue();

        await controller.DisableAsync();
        var disabled = controller.GetStatus();
        disabled.Enabled.Should().BeFalse();
        disabled.OwnsMutex.Should().BeFalse();
        mutexHelper.IsMutexHeld().Should().BeFalse();
    }

    [Fact]
    [Trait("Feature", "F11")]
    public async Task F11_AsyncSingleInstanceIpc_TryAcquireAndSendNoHoldArgs_TransfersArgsAndDisposesAsync()
    {
        string suffix = Guid.NewGuid().ToString("N");
        string mutexName = $@"Local\F11_Ipc_{suffix}";
        string pipeName = $"F11_IpcPipe_{suffix}";

        await using var primary = new AsyncSingleInstanceIpc(mutexName, pipeName);
        primary.TryAcquirePrimary().Should().BeTrue();
        primary.IsPrimaryInstance.Should().BeTrue();

        var receivedTcs = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        primary.ArgumentsReceived += (_, args) => receivedTcs.TrySetResult(args);
        primary.StartPipeServer();

        await using var secondary = new AsyncSingleInstanceIpc(mutexName, pipeName);
        bool secondaryIsPrimary = true;
        var thread = new Thread(() => secondaryIsPrimary = secondary.TryAcquirePrimary()) { IsBackground = true };
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(3)).Should().BeTrue();
        secondaryIsPrimary.Should().BeFalse();

        string[] outgoing = ["-nohold", "-account", "RunnerOne", "-placeid", "1818"];
        bool sent = await secondary.SendArgumentsToPrimaryAsync(outgoing, TimeSpan.FromSeconds(2));
        sent.Should().BeTrue();

        string[] received = await receivedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        received.Should().Equal(outgoing);
        AsyncSingleInstanceIpc.ShouldSuppressMutexHold(received).Should().BeTrue();

        var sw = Stopwatch.StartNew();
        await primary.DisposeAsync();
        sw.Stop();
        sw.ElapsedMilliseconds.Should().BeLessThan(1000);
    }

    [Fact]
    [Trait("Feature", "F11")]
    public async Task F11_RunningInstanceTracker_MultiAccountSlotsAndServerCodes_FormatsAndCompactsOnClose()
    {
        using var win1 = new E2eNativeTestWindow("Roblox", visible: true);
        using var win2 = new E2eNativeTestWindow("Roblox", visible: true);

        var settings = new Settings
        {
            AutoTagMultiInstanceWindowTitle = true,
            MultiInstanceWindowTitleTemplate = Settings.DefaultMultiInstanceWindowTitleTemplate
        };

        var mon = new MonitorInfo(
            1,
            @"\\.\DISPLAY1",
            true,
            new User32.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 },
            new User32.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 });
        var monitorProvider = new FakeMonitorProvider([mon]);

        var observed = new List<ObservedRobloxWindow>
        {
            new(5001, win1.Hwnd, win1.GetTitle(), false, true, mon),
            new(5002, win2.Hwnd, win2.GetTitle(), false, false, mon)
        };

        await using var tracker = new RunningInstanceTracker(
            () => settings,
            new Win32WindowInterop(),
            monitorProvider,
            windowProbe: () => observed.Select(o => o with { WindowTitle = o.WindowHandle == win1.Hwnd ? win1.GetTitle() : win2.GetTitle() }).ToList());

        tracker.RegisterLaunchedAccount(5001, new RobloxAccount { UserId = 11, Username = "PlayerA" });
        tracker.RegisterLaunchedAccount(5002, new RobloxAccount { UserId = 22, Username = "PlayerB" });
        tracker.UpdateServerCode(5001, "US");
        tracker.UpdateServerCode(5002, "Japan");

        win1.GetTitle().Should().Be("[#1] [US] PlayerA - Roblox");
        win2.GetTitle().Should().Be("[#2] [JP] PlayerB - Roblox");

        // Close slot #1 -> slot #2 compacts to #1 immediately
        observed.RemoveAll(o => o.ProcessId == 5001);
        tracker.RefreshNow();

        var remaining = tracker.GetRunningInstances();
        remaining.Should().ContainSingle(i => i.ProcessId == 5002 && i.SlotIndex == 1);
        win2.GetTitle().Should().Be("[#1] [JP] PlayerB - Roblox");
    }

    [Fact]
    [Trait("Feature", "F11")]
    public void F11_WindowTilingService_SingleAndMultiMonitorGridAndMainSide_PositionsWithoutOverlap()
    {
        using var win1 = new E2eNativeTestWindow("TileWin1", x: 10, y: 10, width: 400, height: 300, visible: true, overlapped: false);
        using var win2 = new E2eNativeTestWindow("TileWin2", x: 50, y: 50, width: 400, height: 300, visible: true, overlapped: false);

        var mon1 = new MonitorInfo(
            1,
            @"\\.\DISPLAY1",
            true,
            new User32.RECT { Left = 0, Top = 0, Right = 1280, Bottom = 720 },
            new User32.RECT { Left = 0, Top = 0, Right = 1280, Bottom = 720 });
        var mon2 = new MonitorInfo(
            2,
            @"\\.\DISPLAY2",
            false,
            new User32.RECT { Left = 1280, Top = 0, Right = 2560, Bottom = 720 },
            new User32.RECT { Left = 1280, Top = 0, Right = 2560, Bottom = 720 });

        var tiling = new WindowTilingService(new Win32WindowInterop(), new FakeMonitorProvider([mon1, mon2]));

        int tiled = tiling.TileSingleMonitor([win1.Hwnd, win2.Hwnd], mon1);
        tiled.Should().Be(2);

        var winInterop = new Win32WindowInterop();
        winInterop.TryGetExtendedFrameBounds(win1.Hwnd, out var rect1).Should().BeTrue();
        winInterop.TryGetExtendedFrameBounds(win2.Hwnd, out var rect2).Should().BeTrue();
        rect1.Left.Should().Be(0);
        rect1.Right.Should().Be(640);
        rect2.Left.Should().Be(640);
        rect2.Right.Should().Be(1280);

        bool overlaps =
            rect1.Left < rect2.Right &&
            rect1.Right > rect2.Left &&
            rect1.Top < rect2.Bottom &&
            rect1.Bottom > rect2.Top;
        overlaps.Should().BeFalse();

        // Main-and-side across two monitors places win1 on mon1 and win2 on mon2
        tiling.TileMainAndSide(win1.Hwnd, [win2.Hwnd], mon1, mon2).Should().Be(2);
        winInterop.TryGetExtendedFrameBounds(win1.Hwnd, out var mainRect).Should().BeTrue();
        winInterop.TryGetExtendedFrameBounds(win2.Hwnd, out var sideRect).Should().BeTrue();
        mainRect.Left.Should().Be(0);
        mainRect.Width.Should().Be(1280);
        sideRect.Left.Should().Be(1280);
        sideRect.Width.Should().Be(1280);
    }

    [Fact]
    [Trait("Feature", "F11")]
    public void F11_AccountWindowLayoutService_SaveRestoreBoundsAcrossDisplays_PreservesMaximizedAndCenterFallbacks()
    {
        var mon1 = new MonitorInfo(
            1,
            @"\\.\DISPLAY1",
            true,
            new User32.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 },
            new User32.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 });

        using var window = new E2eNativeTestWindow("LayoutTestWin", x: 180, y: 120, width: 900, height: 600, visible: true);
        var layoutService = new AccountWindowLayoutService(new Win32WindowInterop(), new FakeMonitorProvider([mon1]));

        var captured = layoutService.CaptureBounds(window.Hwnd);
        captured.Should().NotBeNull();
        captured!.Width.Should().Be(900);
        captured.Height.Should().Be(600);

        // Move window elsewhere, then restore from saved bounds
        window.MoveResize(10, 10, 400, 300);
        bool restored = layoutService.TryRestoreWindow(
            window.Hwnd,
            captured,
            new Settings { RestoreAccountWindowBounds = true, FakeBorderlessFullscreen = false });

        restored.Should().BeTrue();
        var after = window.GetWindowRect();
        after.Left.Should().Be(captured.Left);
        after.Top.Should().Be(captured.Top);
        after.Width.Should().Be(900);
        after.Height.Should().Be(600);

        // Off-screen disconnected monitor centers cleanly on primary work area
        var offscreen = new AccountWindowBounds
        {
            Left = 3000,
            Top = 200,
            Width = 800,
            Height = 600,
            MonitorDeviceName = @"\\.\DISPLAY_GONE"
        };
        var fallbackRect = AccountWindowLayoutService.ComputeRestoredRect(offscreen, [mon1], mon1);
        fallbackRect.Left.Should().Be((1920 - 800) / 2);
        fallbackRect.Top.Should().Be((1040 - 600) / 2);
    }

    [Fact]
    [Trait("Feature", "F11")]
    public void F11_GlobalHotkeyService_TryMatchDirectSlotAndReloadSettings_RegistersAndDisposesOnStaDispatcher()
    {
        // 1. Pure direct-slot modifier + digit matching & swallowing
        var swallowed = new HashSet<uint>();
        GlobalHotkeyService.TryMatchDirectSlotKey(
            User32.MOD_CONTROL | User32.MOD_ALT,
            User32.MOD_CONTROL | User32.MOD_ALT,
            0x33, // '3'
            isKeyDown: true,
            swallowed,
            out int slot,
            out bool swallowDown).Should().BeTrue();
        slot.Should().Be(3);
        swallowDown.Should().BeTrue();

        GlobalHotkeyService.TryMatchDirectSlotKey(
            User32.MOD_CONTROL | User32.MOD_ALT,
            0,
            0x33,
            isKeyDown: false,
            swallowed,
            out int upSlot,
            out bool swallowUp).Should().BeTrue();
        upSlot.Should().Be(0);
        swallowUp.Should().BeTrue();

        // 2. Real STA Dispatcher HwndSource lifecycle without registering live OS hotkeys
        StaWpfRunner.Run(() =>
        {
            using var hotkeyService = new GlobalHotkeyService(dispatcher: Dispatcher.CurrentDispatcher);
            hotkeyService.Initialize();

            var settings = new Settings
            {
                EnableQuickSwitcherHotkey = false,
                EnableCycleWindowHotkey = false,
                EnableCyclePreviousWindowHotkey = false,
                EnableDirectSlotHotkeys = false,
                Companion = new CompanionSettings { ComplianceAcknowledged = false }
            };

            hotkeyService.ReloadFromSettings(settings);
            hotkeyService.IsRegistered(GlobalHotkeyService.KeyQuickSwitcher).Should().BeTrue();
            hotkeyService.IsRegistered(GlobalHotkeyService.KeyDirectSlots).Should().BeTrue();
        });
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }
        condition().Should().BeTrue();
    }

    private sealed class FakeMonitorProvider(IReadOnlyList<MonitorInfo> monitors) : IMonitorProvider
    {
        public IReadOnlyList<MonitorInfo> GetMonitors() => monitors;
        public MonitorInfo GetPrimaryMonitor() => monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
        public MonitorInfo GetMonitorFromCursor() => monitors[0];
        public MonitorInfo GetMonitorFromWindow(nint hWnd) => monitors[0];
        public MonitorInfo? FindMonitorByDeviceName(string? deviceName) =>
            monitors.FirstOrDefault(m => string.Equals(m.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));
    }
}
