using System.Diagnostics;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Bootstrapper.Profiles;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Core.Launch;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Integrations.Companion;
using BaBaBooeyStrap.Integrations.Window;
using BaBaBooeyStrap.MultiInstance;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier3_CrossFeatureCombinations;

[Trait("Tier", "Tier3")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F10")]
[Trait("Feature", "F11")]
public sealed class M3_LaunchCoordinator_With_GlobalSettingsGuardAndMultiInstanceTests
{
    [Fact]
    public async Task T3_LaunchCoordinator_With_IpcNoHoldAndMultiInstanceController_ForwardsNoHoldAndReleasesMutex()
    {
        using var mutexHelper = new ParameterizedMutexTestHelper("T3_NoHoldIpc");
        string suffix = Guid.NewGuid().ToString("N");
        string ipcMutex = $@"Local\T3_IpcMtx_{suffix}";
        string ipcPipe = $"T3_IpcPipe_{suffix}";

        await using var primaryIpc = new AsyncSingleInstanceIpc(ipcMutex, ipcPipe);
        primaryIpc.TryAcquirePrimary().Should().BeTrue();
        var forwardedTcs = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        primaryIpc.ArgumentsReceived += (_, args) => forwardedTcs.TrySetResult(args);
        primaryIpc.StartPipeServer();

        await using var secondaryIpc = new AsyncSingleInstanceIpc(ipcMutex, ipcPipe);
        (await secondaryIpc.SendArgumentsToPrimaryAsync(["-nohold", "-account", "Solo"], TimeSpan.FromSeconds(2))).Should().BeTrue();
        string[] receivedArgs = await forwardedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        AsyncSingleInstanceIpc.ShouldSuppressMutexHold(receivedArgs).Should().BeTrue();

        await using var controller = new WindowsMultiInstanceController(mutexHelper.MutexName, mutexHelper.EventName);
        (await controller.EnableAsync()).OwnsMutex.Should().BeTrue();

        var gate = new LaunchGate(controller);
        await using var coordinator = new LaunchCoordinator(
            execute: null,
            multiInstanceController: controller,
            launchGate: gate);

        var launchSettings = new LaunchSettings(receivedArgs);
        LaunchExecutionResult result = await coordinator.LaunchAsync(
            new LaunchRequest(LaunchSettings: launchSettings),
            (effective, _) =>
            {
                effective.ForceDisableMultiInstance.Should().BeTrue();
                return Task.FromResult(new LaunchExecutionResult(true, null, 6101, null));
            });

        result.Success.Should().BeTrue();
        controller.GetStatus().Enabled.Should().BeFalse();
        controller.GetStatus().OwnsMutex.Should().BeFalse();
    }

    [Fact]
    public async Task T3_LaunchCoordinator_With_GlobalSettingsGuardAndExperienceProfile_AppliesAndRestoresAcrossAltAndPrimary()
    {
        using var sandbox = new TestSandboxPaths();
        string flagsPath = sandbox.GetClientSettingsPath("version-t3-guard-exp");
        Directory.CreateDirectory(Path.GetDirectoryName(flagsPath)!);

        var baselineFlags = new FastFlagManager(flagsPath);
        baselineFlags.SetFlag("DFIntTaskSchedulerTargetFps", 60);
        baselineFlags.Save();

        GlobalSettingsManager.EnsureConfigured(sandbox.RobloxGlobalSettings, defaultFps: 120);
        var globalSettings = new GlobalSettingsManager(sandbox.RobloxGlobalSettings);
        string baselineXml = await File.ReadAllTextAsync(sandbox.RobloxGlobalSettings);

        var livePids = new List<int>();
        using var guard = new GlobalSettingsGuard(globalSettings, sandbox.Base, () => livePids.ToArray());
        await using var coordinator = new LaunchCoordinator((_, _) => Task.FromResult(new LaunchExecutionResult(true, null, null, null)));

        var altProfile = new ExperienceProfile
        {
            Id = "alt-afk",
            Name = "AFK",
            PlaceId = 1818,
            FastFlagOverrides = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            {
                ["DFIntTaskSchedulerTargetFps"] = 30
            },
            ClientSettings = new RobloxClientSettingsProfile { FramerateCap = 30, QualityLevel = 1 }
        };

        var profileService = new ExperienceProfileService(() => new Settings(), flagsPath, globalSettings, sandbox.Base);

        // 1. Alt launch serialized through LaunchCoordinator + GlobalSettingsGuard + ExperienceProfileService
        var altResult = await coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "alt"), async (_, ct) =>
        {
            await using var guardScope = await guard.BeginLaunchSessionAsync(ct);
            await using (await profileService.ApplyPreLaunchAsync(altProfile, ct))
            {
                var activeFlags = new FastFlagManager(flagsPath);
                activeFlags.Load();
                activeFlags.Flags["DFIntTaskSchedulerTargetFps"].Should().Be(30L);
            }

            livePids.Add(9201);
            guard.RestoreOriginalAndProtect([9201], enableReadOnlyProtection: true, primaryPids: null);
            return new LaunchExecutionResult(true, null, 9201, null);
        });

        altResult.Success.Should().BeTrue();
        globalSettings.ReadOnlyLocked.Should().BeTrue();
        guard.IsProtectionActive.Should().BeTrue();

        // 2. Primary launches while alt is running -> ReadOnly lifted
        var primaryResult = await coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "primary"), async (_, ct) =>
        {
            await using var guardScope = await guard.BeginLaunchSessionAsync(ct);
            livePids.Add(9202);
            guard.RestoreOriginalAndProtect([9201], enableReadOnlyProtection: true, primaryPids: [9202]);
            return new LaunchExecutionResult(true, null, 9202, null);
        });

        primaryResult.Success.Should().BeTrue();
        globalSettings.ReadOnlyLocked.Should().BeFalse();
        guard.IsPrimaryAccountActive.Should().BeTrue();

        // 3. Both exit -> baseline XML and FastFlags intact and unlocked
        livePids.Clear();
        await WaitUntilAsync(() => !guard.IsProtectionActive && !guard.IsPrimaryAccountActive, TimeSpan.FromSeconds(3));
        globalSettings.ReadOnlyLocked.Should().BeFalse();
        (await File.ReadAllTextAsync(sandbox.RobloxGlobalSettings)).Should().Be(baselineXml);
    }

    [Fact]
    [Trait("Feature", "F14")]
    [Trait("Category", "R4Companion")]
    public async Task T3_RunningInstanceTracker_With_WasapiAudioController_AutoMutesBackgroundOnFocusSwitch()
    {
        using var win1 = new E2eNativeTestWindow("Roblox", visible: true);
        using var win2 = new E2eNativeTestWindow("Roblox", visible: true);

        var mon = new MonitorInfo(
            1,
            @"\\.\DISPLAY1",
            true,
            new User32.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 },
            new User32.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 });
        var monitorProvider = new FakeMonitorProvider([mon]);

        bool win1Focused = true;
        var settings = new Settings { AutoTagMultiInstanceWindowTitle = true };
        var observed = new List<ObservedRobloxWindow>();

        await using var tracker = new RunningInstanceTracker(
            () => settings,
            new Win32WindowInterop(),
            monitorProvider,
            windowProbe: () =>
            [
                new ObservedRobloxWindow(8101, win1.Hwnd, win1.GetTitle(), false, win1Focused, mon),
                new ObservedRobloxWindow(8102, win2.Hwnd, win2.GetTitle(), false, !win1Focused, mon)
            ]);

        tracker.RegisterLaunchedAccount(8101, new RobloxAccount { UserId = 1, Username = "Main" });
        tracker.RegisterLaunchedAccount(8102, new RobloxAccount { UserId = 2, Username = "Alt" });

        var s1 = new FakeAudioSession(8101, "audio-8101", false);
        var s2 = new FakeAudioSession(8102, "audio-8102", false);
        var audio = new WasapiAudioController(new FakeAudioSessionProvider([s1, s2]));

        var running = tracker.GetRunningInstances();
        await audio.EnforceFocusAutoMuteAsync(
            tracker.GetFocusedInstance()?.ProcessId,
            running.Select(i => i.ProcessId).ToArray(),
            autoMuteEnabled: true);

        s1.GetMute().Should().BeFalse();
        s2.GetMute().Should().BeTrue();

        // Switch focus to win2 -> RefreshNow + EnforceFocusAutoMuteAsync swaps mute state
        win1Focused = false;
        tracker.RefreshNow();
        await audio.EnforceFocusAutoMuteAsync(
            tracker.GetFocusedInstance()?.ProcessId,
            tracker.GetRunningInstances().Select(i => i.ProcessId).ToArray(),
            autoMuteEnabled: true);

        s1.GetMute().Should().BeTrue();
        s2.GetMute().Should().BeFalse();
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
        public MonitorInfo GetPrimaryMonitor() => monitors[0];
        public MonitorInfo GetMonitorFromCursor() => monitors[0];
        public MonitorInfo GetMonitorFromWindow(nint hWnd) => monitors[0];
        public MonitorInfo? FindMonitorByDeviceName(string? deviceName) => monitors[0];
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
}
