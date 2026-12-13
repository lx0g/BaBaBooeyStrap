using System.Diagnostics;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Core.Launch;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Window;
using BaBaBooeyStrap.MultiInstance;
using BaBaBooeyStrap.MultiInstance.Abstractions;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier4_RealWorldScenarios;

[Trait("Tier", "Tier4")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F10")]
[Trait("Feature", "F11")]
public sealed class Scenario2_MultiAccountSimultaneousGamingTests
{
    [Fact]
    public async Task Scenario2_ThreeAccountsSequentialLaunch_Enforces1500msThrottleAndMaintainsMutexOwnership()
    {
        // 1. Arrange DPAPI Account Store with 3 accounts
        using var env = new MockRobloxEnvironment();
        string accountDb = Path.Combine(env.BaBaBooeyStrapPath, "accounts.dat");
        var store = new DpapiAccountStore(accountDb);

        var acc1 = new RobloxAccount { UserId = 10001, Username = "MainAccount", Cookie = "cookie_secret_1" };
        var acc2 = new RobloxAccount { UserId = 10002, Username = "AltAccount1", Cookie = "cookie_secret_2" };
        var acc3 = new RobloxAccount { UserId = 10003, Username = "AltAccount2", Cookie = "cookie_secret_3" };

        store.Upsert(acc1);
        store.Upsert(acc2);
        store.Upsert(acc3);

        var loadedAccounts = store.LoadAll();
        loadedAccounts.Count.Should().Be(3);

        loadedAccounts.Single(a => a.UserId == 10001).Cookie.Should().Be("cookie_secret_1");
        loadedAccounts.Single(a => a.UserId == 10002).Cookie.Should().Be("cookie_secret_2");
        loadedAccounts.Single(a => a.UserId == 10003).Cookie.Should().Be("cookie_secret_3");

        byte[] rawEncryptedBytes = File.ReadAllBytes(accountDb);
        string rawAsText = Encoding.UTF8.GetString(rawEncryptedBytes);
        rawAsText.Should().NotContain("cookie_secret_1");
        rawAsText.Should().NotContain("cookie_secret_2");
        rawAsText.Should().NotContain("cookie_secret_3");
        rawAsText.Should().NotContain("MainAccount");

        // 2. Preemptive Mutex Initialization (F11)
        using var mutexHelper = new ParameterizedMutexTestHelper("Tier4_MultiAcct");
        var activePids = new List<int>();
        await using var controller = new WindowsMultiInstanceController(mutexHelper.MutexName, mutexHelper.EventName, () => activePids);
        var status = await controller.EnableAsync();
        status.OwnsMutex.Should().BeTrue();

        // 3. Launch Gate Verification (F10)
        var gateResult = LaunchGate.VerifyLaunchReadiness(controller, multiInstanceEnabled: true);
        gateResult.CanLaunch.Should().BeTrue();

        // 4. Process Supervisor & E2eNativeTestWindow Probing Setup
        using var win1 = new E2eNativeTestWindow("Roblox_Account_10001", visible: true);
        using var win2 = new E2eNativeTestWindow("Roblox_Account_10002", visible: true);
        using var win3 = new E2eNativeTestWindow("Roblox_Account_10003", visible: true);

        var simulatedWindows = new List<ClientWindowInfo>
        {
            new(5001, win1.Hwnd, true),
            new(5002, win2.Hwnd, true),
            new(5003, win3.Hwnd, true)
        };

        var supervisor = new ProcessSupervisor(() => simulatedWindows);

        // 5. Account 1 Launch
        await supervisor.ThrottleLaunchAsync();
        activePids.Add(5001);
        controller.TrackProcess(5001);
        var hwnd1 = await supervisor.WaitForNewClientMainWindowAsync(5001, TimeSpan.FromSeconds(2));
        hwnd1.Should().Be(win1.Hwnd);

        // 6. Account 2 Launch with default 1500ms launch throttle verification
        var sw = Stopwatch.StartNew();
        var delay2 = await supervisor.ThrottleLaunchAsync();
        activePids.Add(5002);
        controller.TrackProcess(5002);
        var hwnd2 = await supervisor.WaitForNewClientMainWindowAsync(5002, TimeSpan.FromSeconds(2));
        hwnd2.Should().Be(win2.Hwnd);
        delay2.TotalMilliseconds.Should().BeGreaterThanOrEqualTo(1400);
        sw.ElapsedMilliseconds.Should().BeGreaterThanOrEqualTo(1400);

        // 7. Account 3 Launch with default 1500ms launch throttle
        var sw3 = Stopwatch.StartNew();
        var delay3 = await supervisor.ThrottleLaunchAsync();
        activePids.Add(5003);
        controller.TrackProcess(5003);
        var hwnd3 = await supervisor.WaitForNewClientMainWindowAsync(5003, TimeSpan.FromSeconds(2));
        hwnd3.Should().Be(win3.Hwnd);
        delay3.TotalMilliseconds.Should().BeGreaterThanOrEqualTo(1400);
        sw3.ElapsedMilliseconds.Should().BeGreaterThanOrEqualTo(1400);

        // 8. Assert All 3 Running Concurrently with Mutex Intact
        var finalStatus = controller.GetStatus();
        finalStatus.RunningRobloxPids.Should().BeEquivalentTo(new[] { 5001, 5002, 5003 });
        finalStatus.OwnsMutex.Should().BeTrue();

        // 9. Teardown & Clean Release
        await controller.DisableAsync();
        controller.GetStatus().OwnsMutex.Should().BeFalse();
    }

    [Fact]
    public async Task Scenario2_SimultaneousLaunchContention_LaunchGateBlocksWhenMutexNotOwnedUntilAcquired()
    {
        using var mutexHelper = new ParameterizedMutexTestHelper("Tier4_Contention");

        // 1. External process acquires and holds the mutex
        using var externalHold = mutexHelper.HoldMutexExternally();
        externalHold.IsHolding.Should().BeTrue();

        // 2. Controller tries to enable while mutex is contended
        await using var controller = new WindowsMultiInstanceController(mutexHelper.MutexName, mutexHelper.EventName, () => []);
        await controller.EnableAsync();

        var initialStatus = controller.GetStatus();
        initialStatus.OwnsMutex.Should().BeFalse();
        initialStatus.WaitingForMutex.Should().BeTrue();

        // LaunchGate must block launch while mutex is not owned
        var gateBefore = LaunchGate.VerifyLaunchReadiness(controller, multiInstanceEnabled: true);
        gateBefore.CanLaunch.Should().BeFalse();

        // 3. External process releases mutex
        externalHold.Dispose();

        // 4. Controller background thread automatically acquires mutex
        bool acquired = SpinWait.SpinUntil(() => controller.GetStatus().OwnsMutex, TimeSpan.FromSeconds(3));
        acquired.Should().BeTrue();

        var gateAfter = LaunchGate.VerifyLaunchReadiness(controller, multiInstanceEnabled: true);
        gateAfter.CanLaunch.Should().BeTrue();

        await controller.DisableAsync();
    }

    [Fact]
    public async Task Scenario2_ProcessExitAndUntrack_MaintainsMutexUntilExplicitControllerDisable()
    {
        using var mutexHelper = new ParameterizedMutexTestHelper("Tier4_ProcessExit");
        var activePids = new List<int> { 6001, 6002, 6003 };
        await using var controller = new WindowsMultiInstanceController(mutexHelper.MutexName, mutexHelper.EventName, () => activePids);

        await controller.EnableAsync();
        controller.TrackProcess(6001);
        controller.TrackProcess(6002);
        controller.TrackProcess(6003);

        var supervisor = new ProcessSupervisor();
        supervisor.RegisterProcess(6001);
        supervisor.RegisterProcess(6002);
        supervisor.RegisterProcess(6003);

        controller.GetStatus().OwnsMutex.Should().BeTrue();
        controller.GetStatus().RunningRobloxPids.Should().HaveCount(3);

        // Account 1 (PID 6001) terminates
        activePids.Remove(6001);
        controller.UntrackProcess(6001);
        supervisor.UnregisterProcess(6001);

        var statusAfterOneExit = controller.GetStatus();
        statusAfterOneExit.OwnsMutex.Should().BeTrue();
        statusAfterOneExit.RunningRobloxPids.Should().BeEquivalentTo(new[] { 6002, 6003 });

        // Account 2 and Account 3 terminate
        activePids.Clear();
        controller.UntrackProcess(6002);
        controller.UntrackProcess(6003);
        supervisor.ClearTrackedProcesses();

        var statusAllExited = controller.GetStatus();
        statusAllExited.OwnsMutex.Should().BeTrue();
        statusAllExited.RunningRobloxPids.Should().BeEmpty();

        // Only explicit disable releases mutex
        await controller.DisableAsync();
        controller.GetStatus().OwnsMutex.Should().BeFalse();
    }

    [Fact]
    public async Task Scenario2_WindowProbeDiscovery_TracksMainWindowHandlesForMultipleConcurrentPids()
    {
        using var winA = new E2eNativeTestWindow("RobloxGameWindow_Alpha", visible: true);
        using var winB = new E2eNativeTestWindow("RobloxGameWindow_Beta", visible: true);

        var windowList = new List<ClientWindowInfo>
        {
            new(7001, winA.Hwnd, true),
            new(7002, winB.Hwnd, true)
        };

        var supervisor = new ProcessSupervisor(() => windowList);

        var hwndA = await supervisor.WaitForNewClientMainWindowAsync(7001, TimeSpan.FromSeconds(2));
        var hwndB = await supervisor.WaitForNewClientMainWindowAsync(7002, TimeSpan.FromSeconds(2));

        hwndA.Should().Be(winA.Hwnd);
        hwndB.Should().Be(winB.Hwnd);

        User32.IsWindowVisible(hwndA).Should().BeTrue();
        User32.IsWindowVisible(hwndB).Should().BeTrue();
    }

    [Fact]
    public async Task Scenario2_V2LaunchCoordinator_With_SignalGlobalSettingsGuardReadinessBarrierAndNoHoldIpc_EndToEnd()
    {
        using var sandbox = new TestSandboxPaths();
        using var mutexHelper = new ParameterizedMutexTestHelper("Tier4_S2_V2");
        using var winPrimary = new E2eNativeTestWindow("Roblox", visible: true);
        using var winAlt = new E2eNativeTestWindow("Roblox", visible: true);

        GlobalSettingsManager.EnsureConfigured(sandbox.RobloxGlobalSettings, defaultFps: 144);
        var globalSettings = new GlobalSettingsManager(sandbox.RobloxGlobalSettings);

        var livePids = new List<int>();
        using var guard = new GlobalSettingsGuard(globalSettings, sandbox.Base, () => livePids.ToArray());

        await using var controller = new WindowsMultiInstanceController(mutexHelper.MutexName, mutexHelper.EventName, () => livePids);
        (await controller.EnableAsync()).OwnsMutex.Should().BeTrue();

        var windowInfos = new List<ClientWindowInfo>();
        var supervisor = new ProcessSupervisor(
            clientWindowProbe: () => windowInfos,
            processNames: ["RobloxPlayerBeta"],
            responsivenessProbe: (_, _) => true);
        var barrier = new LaunchReadinessBarrier(supervisor);
        var gate = new LaunchGate(controller);

        int maxConcurrentExecutions = 0;
        int currentExecutions = 0;

        await using var coordinator = new LaunchCoordinator(
            execute: async (req, ct) =>
            {
                int active = Interlocked.Increment(ref currentExecutions);
                int prev;
                do
                {
                    prev = Volatile.Read(ref maxConcurrentExecutions);
                    if (active <= prev) break;
                } while (Interlocked.CompareExchange(ref maxConcurrentExecutions, active, prev) != prev);

                try
                {
                    await using var guardScope = await guard.BeginLaunchSessionAsync(ct);
                    int pid = req.Account?.UserId == 1 ? 9001 : 9002;
                    nint hwnd = pid == 9001 ? winPrimary.Hwnd : winAlt.Hwnd;

                    livePids.Add(pid);
                    if (!req.ForceDisableMultiInstance)
                    {
                        controller.TrackProcess(pid);
                    }

                    windowInfos.Add(new ClientWindowInfo(pid, hwnd, true));
                    var ready = await barrier.WaitForClientReadyAsync(
                        pid,
                        new ClientReadinessOptions(Timeout: TimeSpan.FromSeconds(2), PollInterval: TimeSpan.FromMilliseconds(20)),
                        ct);
                    ready.Ready.Should().BeTrue();

                    if (pid == 9002)
                    {
                        guard.RestoreOriginalAndProtect([9002], enableReadOnlyProtection: true, primaryPids: null);
                    }
                    else
                    {
                        guard.RestoreOriginalAndProtect([9002], enableReadOnlyProtection: true, primaryPids: [9001]);
                    }

                    return new LaunchExecutionResult(true, null, pid, null);
                }
                finally
                {
                    Interlocked.Decrement(ref currentExecutions);
                }
            },
            multiInstanceController: controller,
            launchGate: gate,
            processSupervisor: supervisor,
            readinessBarrier: barrier);

        // Concurrent UI alt launch + Tray primary launch serialize cleanly through LaunchCoordinator
        Task<LaunchExecutionResult> altLaunch = coordinator.LaunchAsync(new LaunchRequest(
            Account: new RobloxAccount { UserId = 2, Username = "Alt" }));
        Task<LaunchExecutionResult> primaryLaunch = coordinator.LaunchAsync(new LaunchRequest(
            Account: new RobloxAccount { UserId = 1, Username = "Primary" }));

        var results = await Task.WhenAll(altLaunch, primaryLaunch);
        results.Should().AllSatisfy(r => r.Success.Should().BeTrue());
        maxConcurrentExecutions.Should().Be(1);
        globalSettings.ReadOnlyLocked.Should().BeFalse("primary coexistence keeps GlobalBasicSettings_13.xml writable");

        // Primary exits -> ReadOnly re-engages for Alt; Alt exits -> ReadOnly unlocks
        livePids.Remove(9001);
        await WaitUntilAsync(() => !guard.IsPrimaryAccountActive && globalSettings.ReadOnlyLocked, TimeSpan.FromSeconds(3));
        livePids.Clear();
        await WaitUntilAsync(() => !guard.IsProtectionActive && !globalSettings.ReadOnlyLocked, TimeSpan.FromSeconds(3));

        // Subsequent CLI -nohold IPC forward releases mutex cleanly
        string suffix = Guid.NewGuid().ToString("N");
        await using var ipcPrimary = new AsyncSingleInstanceIpc($@"Local\S2Ipc_{suffix}", $"S2IpcPipe_{suffix}");
        ipcPrimary.TryAcquirePrimary().Should().BeTrue();
        var ipcTcs = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        ipcPrimary.ArgumentsReceived += (_, a) => ipcTcs.TrySetResult(a);
        ipcPrimary.StartPipeServer();

        await using var ipcSecondary = new AsyncSingleInstanceIpc($@"Local\S2Ipc_{suffix}", $"S2IpcPipe_{suffix}");
        (await ipcSecondary.SendArgumentsToPrimaryAsync(["-nohold", "-account", "Solo"], TimeSpan.FromSeconds(2))).Should().BeTrue();
        string[] forwarded = await ipcTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var noHoldResult = await coordinator.LaunchAsync(new LaunchRequest(LaunchSettings: new LaunchSettings(forwarded)));
        noHoldResult.Success.Should().BeTrue();
        controller.GetStatus().OwnsMutex.Should().BeFalse();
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
}
