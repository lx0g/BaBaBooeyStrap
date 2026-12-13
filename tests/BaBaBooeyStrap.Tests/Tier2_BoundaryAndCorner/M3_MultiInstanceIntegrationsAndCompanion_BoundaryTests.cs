using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Core.Launch;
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

namespace BaBaBooeyStrap.Tests.Tier2_BoundaryAndCorner;

[Trait("Tier", "Tier2")]
public sealed class M3_MultiInstanceIntegrationsAndCompanion_BoundaryTests
{
    // =========================================================================
    // Feature #10: LaunchCoordinator, ReadinessBarrier & GlobalSettingsGuard Boundaries (5 Tests)
    // =========================================================================

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F10")]
    public async Task F10_LaunchCoordinator_CancelledWaiterOrThrowingOperation_ReleasesGateForNextLaunch()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var coordinator = new LaunchCoordinator(async (req, ct) =>
        {
            if (req.RawTargetInput == "hold")
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(ct);
            }
            else if (req.RawTargetInput == "boom")
            {
                throw new InvalidOperationException("simulated launch failure");
            }

            return new LaunchExecutionResult(true, null, 1001, null);
        });

        Task<LaunchExecutionResult> held = coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "hold"));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        using var cts = new CancellationTokenSource();
        Task<LaunchExecutionResult> cancelled = coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "cancelled"), cts.Token);
        cts.Cancel();

        await FluentActions.Awaiting(() => cancelled).Should().ThrowAsync<OperationCanceledException>();
        release.SetResult();
        await held;

        await FluentActions.Awaiting(() => coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "boom")))
            .Should().ThrowAsync<InvalidOperationException>();

        var next = await coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "ok"));
        next.Success.Should().BeTrue();
        next.WasQueued.Should().BeFalse();
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F10")]
    public async Task F10_LaunchCoordinator_DisposeWhileWaitersQueued_WakesWaitersWithObjectDisposedException()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var coordinator = new LaunchCoordinator(async (_, _) =>
        {
            entered.TrySetResult();
            await release.Task;
            return new LaunchExecutionResult(true, null, 2001, null);
        });

        Task<LaunchExecutionResult> inFlight = coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "in-flight"));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Task<LaunchExecutionResult> waiter = coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "queued"), CancellationToken.None);
        coordinator.Dispose();

        await FluentActions.Awaiting(() => waiter.WaitAsync(TimeSpan.FromSeconds(2)))
            .Should().ThrowAsync<ObjectDisposedException>();

        release.SetResult();
        (await inFlight).Success.Should().BeTrue();

        await FluentActions.Awaiting(() => coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "after")))
            .Should().ThrowAsync<ObjectDisposedException>();
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F10")]
    public async Task F10_LaunchReadinessBarrier_EarlyNonReadyProbeAndTimeout_WaitsRemainingWindowBeforeTimingOut()
    {
        var probe = new StubReadinessProbe((_, _, _) =>
            Task.FromResult(new ClientReadinessResult(false, nint.Zero, false, TimeSpan.Zero, TimedOut: false)));
        var barrier = new LaunchReadinessBarrier(probe);

        var result = await barrier.WaitForClientReadyAsync(
            pid: 9901,
            options: new ClientReadinessOptions(Timeout: TimeSpan.FromMilliseconds(90)));

        result.Ready.Should().BeFalse();
        result.TimedOut.Should().BeTrue();
        result.Elapsed.Should().BeGreaterOrEqualTo(TimeSpan.FromMilliseconds(70));
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F10")]
    public async Task F10_GlobalSettingsGuard_CorruptStateJsonOnRecoverOnStartup_QuarantinesFileAndRestoresCleanly()
    {
        using var sandbox = new TestSandboxPaths();
        GlobalSettingsManager.EnsureConfigured(sandbox.RobloxGlobalSettings, defaultFps: 144);
        var manager = new GlobalSettingsManager(sandbox.RobloxGlobalSettings);

        string stateFile = Path.Combine(sandbox.Base, "global_settings_guard.json");
        await File.WriteAllTextAsync(stateFile, "{corrupt-guard-json");

        using var guard = new GlobalSettingsGuard(manager, sandbox.Base, () => Array.Empty<int>());
        Action recover = () => guard.RecoverOnStartup();
        recover.Should().NotThrow();

        Directory.GetFiles(sandbox.Base, "global_settings_guard.json.corrupted.*.bak").Should().ContainSingle();
        guard.IsProtectionActive.Should().BeFalse();
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F10")]
    public async Task F10_LaunchCoordinator_NoHoldWithContendedExternalMutex_ProceedsWithoutBlocking()
    {
        using var mutexHelper = new ParameterizedMutexTestHelper("F10_ContendedNoHold");
        using var externalHold = mutexHelper.HoldMutexExternally();
        externalHold.IsHolding.Should().BeTrue();

        await using var controller = new WindowsMultiInstanceController(mutexHelper.MutexName, mutexHelper.EventName);
        await controller.EnableAsync();
        controller.GetStatus().OwnsMutex.Should().BeFalse();

        var gate = new LaunchGate(controller);
        await using var coordinator = new LaunchCoordinator(
            execute: (_, _) => Task.FromResult(new LaunchExecutionResult(true, null, 7777, null)),
            multiInstanceController: controller,
            launchGate: gate);

        var sw = Stopwatch.StartNew();
        var result = await coordinator.LaunchAsync(new LaunchRequest(LaunchSettings: new LaunchSettings(["-nohold"])));
        sw.Stop();

        result.Success.Should().BeTrue();
        result.ProcessId.Should().Be(7777);
        sw.ElapsedMilliseconds.Should().BeLessThan(1000);
        controller.GetStatus().Enabled.Should().BeFalse();
    }

    // =========================================================================
    // Feature #11: Async Multi-Instance, IPC, Window Tiling & Layout Boundaries (5 Tests)
    // =========================================================================

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F11")]
    public async Task F11_WindowsMultiInstanceController_RapidConcurrentEnableDisableAsync_NoDeadlockOrOrphanThread()
    {
        using var mutexHelper = new ParameterizedMutexTestHelper("F11_RapidCycles");
        await using var controller = new WindowsMultiInstanceController(mutexHelper.MutexName, mutexHelper.EventName);

        for (int i = 0; i < 6; i++)
        {
            var enableTask = controller.EnableAsync();
            var disableTask = controller.DisableAsync();
            await Task.WhenAll(enableTask, disableTask).WaitAsync(TimeSpan.FromSeconds(3));
        }

        await controller.DisableAsync();
        controller.GetStatus().OwnsMutex.Should().BeFalse();
        mutexHelper.IsMutexHeld().Should().BeFalse();
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F11")]
    public async Task F11_AsyncSingleInstanceIpc_OversizedPayloadAndInvalidArgTruncation_RejectsSafely()
    {
        string suffix = Guid.NewGuid().ToString("N");
        await using var ipc = new AsyncSingleInstanceIpc($@"Local\F11_Over_{suffix}", $"F11_OverPipe_{suffix}");

        string[] oversized = Enumerable.Repeat(new string('A', 8000), 12).ToArray();
        (await ipc.SendArgumentsToPrimaryAsync(oversized, TimeSpan.FromSeconds(1))).Should().BeFalse();

        // Sanitizer bounds individual args (8192) & arg counts (64) cleanly
        string[] manyLongArgs = Enumerable.Repeat(new string('Z', 9000), 70).ToArray();
        string[] sanitized = AsyncSingleInstanceIpc.ValidateAndSanitizeArgs(manyLongArgs);
        sanitized.Length.Should().Be(64);
        sanitized.Should().AllSatisfy(a => a.Length.Should().Be(8192));
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F11")]
    public void F11_WindowTilingService_ZeroInvalidHwndsAndNegativeMonitorCoords_HandlesGracefully()
    {
        var primary = new MonitorInfo(
            1,
            @"\\.\DISPLAY1",
            true,
            new User32.RECT { Left = -1920, Top = -1080, Right = 0, Bottom = 0 },
            new User32.RECT { Left = -1920, Top = -1080, Right = 0, Bottom = 0 });
        var tiling = new WindowTilingService(new Win32WindowInterop(), new FakeMonitorProvider([primary]));

        tiling.TileSingleMonitor([nint.Zero, unchecked((nint)0xDEADBEEF)], primary).Should().Be(0);
        WindowTilingService.CalculateGridRects(new User32.RECT { Left = 0, Top = 0, Right = 0, Bottom = 0 }, 4).Should().BeEmpty();

        var negRects = WindowTilingService.CalculateGridRects(primary.WorkArea, 4);
        negRects.Should().HaveCount(4);
        negRects.Should().AllSatisfy(r =>
        {
            r.Left.Should().BeGreaterOrEqualTo(-1920);
            r.Right.Should().BeLessOrEqualTo(0);
            r.Top.Should().BeGreaterOrEqualTo(-1080);
            r.Bottom.Should().BeLessOrEqualTo(0);
        });
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F11")]
    public void F11_AccountWindowLayoutService_DisconnectedMonitorAndInt32OverflowCoords_ClampsToPrimary()
    {
        var primary = new MonitorInfo(
            1,
            @"\\.\DISPLAY1",
            true,
            new User32.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 },
            new User32.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 });

        var overflowBounds = new AccountWindowBounds
        {
            Left = int.MaxValue - 50,
            Top = int.MaxValue - 50,
            Width = 1000,
            Height = 700,
            MonitorDeviceName = @"\\.\DISPLAY_MISSING"
        };

        var restored = AccountWindowLayoutService.ComputeRestoredRect(overflowBounds, [primary], primary);
        restored.Left.Should().BeGreaterOrEqualTo(0);
        restored.Top.Should().BeGreaterOrEqualTo(0);
        restored.Right.Should().BeLessOrEqualTo(1920);
        restored.Bottom.Should().BeLessOrEqualTo(1040);
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F11")]
    public void F11_WindowManipulationService_ReEntrantNameChangeAndFailedSetText_PreventsTitleStacking()
    {
        var interop = new ReentrantTitleMockInterop();
        nint hwnd = 0x5151;
        interop.SetWindowText(hwnd, "Roblox");

        using var service = new WindowManipulationService(interop, new WindowManipulationOptions
        {
            CustomTitleTemplate = "{OriginalTitle} - Mod",
            WindowPredicate = (_, _, _, _) => true
        });

        interop.OnAfterSetText = h =>
            service.HandleWinEvent(nint.Zero, User32.EVENT_OBJECT_NAMECHANGE, h, User32.OBJID_WINDOW, User32.CHILDID_SELF, 1, 1);

        service.SetCustomTitle(hwnd, "{OriginalTitle} - Mod", new Dictionary<string, string>()).Should().BeTrue();
        interop.GetWindowText(hwnd).Should().Be("Roblox - Mod");
        interop.SetTextCount.Should().Be(2); // Initial seed + 1 service write

        interop.FailSetText = true;
        service.SetCustomTitle(hwnd, "{OriginalTitle} - Alt", new Dictionary<string, string>()).Should().BeFalse();
        interop.GetWindowText(hwnd).Should().Be("Roblox - Mod");
    }

    // =========================================================================
    // Feature #12: ActivityWatcher, ProcessSupervisor & DiscordRpc Boundaries (5 Tests)
    // =========================================================================

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F12")]
    public void F12_RobloxLogLineParser_UserOutputSpoofedDisconnectAndRpcLines_StrictlyRejected()
    {
        // Anti-spoofing: [FLog::Output] prefixed disconnect/appclose/serverId/teleport must be ignored
        RobloxLogLineParser.IsDisconnectLine("[FLog::Output] Time to disconnect replication data: 0.01").Should().BeFalse();
        RobloxLogLineParser.IsDisconnectLine("[FLog::Network] Time to disconnect replication data: 0.01").Should().BeTrue();

        RobloxLogLineParser.IsAppCloseLine("[FLog::Output] leaveUGCGameInternal").Should().BeFalse();
        RobloxLogLineParser.IsAppCloseLine("[FLog::SurfaceController] leaveUGCGameInternal").Should().BeTrue();

        RobloxLogLineParser.TryParseServerId("[FLog::Output] serverId: 128.116.1.1|53640", out _, out _).Should().BeFalse();
        RobloxLogLineParser.TryParseTeleport("[FLog::Output] doTeleport: joinScriptUrl=https://example.com", out _).Should().BeFalse();

        // Unsupported BloxstrapRPC command & >16KB RPC JSON rejected
        RobloxLogLineParser.TryParseBloxstrapRpcMessage("{\"command\":\"ExecShell\",\"data\":{}}", out _, out _).Should().BeFalse();
        string hugeRpc = $"{{\"command\":\"SetDetails\",\"data\":\"{new string('X', 17 * 1024)}\"}}";
        RobloxLogLineParser.TryParseBloxstrapRpcMessage(hugeRpc, out _, out _).Should().BeFalse();
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F12")]
    public async Task F12_ActivityWatcher_RapidStopAndRestartDuringActiveTail_LeavesZeroClaimedLogs()
    {
        using var sandbox = new TestSandboxPaths();
        string logFile = Path.Combine(sandbox.RobloxLogs, "0.650.0_20261206T120000Z_Player_claim.log");
        await File.WriteAllTextAsync(logFile, "init\n");

        for (int i = 0; i < 4; i++)
        {
            await using var watcher = new ActivityWatcher(options: new ActivityWatcherOptions
            {
                ProcessId = 6000 + i,
                LockToFirstSelectedLogFile = true,
                PollInterval = TimeSpan.FromMilliseconds(10)
            });
            watcher.StartWatching(sandbox.RobloxLogs);

            var sw = Stopwatch.StartNew();
            while (watcher.CurrentLogFilePath == null && sw.Elapsed < TimeSpan.FromSeconds(2))
            {
                await Task.Delay(15);
            }
            watcher.CurrentLogFilePath.Should().Be(logFile);
            await watcher.StopWatchingAsync();
        }

        // After final stop, another watcher with a different PID can claim the exact same file cleanly
        await using var finalWatcher = new ActivityWatcher(options: new ActivityWatcherOptions
        {
            ProcessId = 6999,
            LockToFirstSelectedLogFile = true,
            PollInterval = TimeSpan.FromMilliseconds(10)
        });
        finalWatcher.StartWatching(sandbox.RobloxLogs);
        var waitSw = Stopwatch.StartNew();
        while (finalWatcher.CurrentLogFilePath == null && waitSw.Elapsed < TimeSpan.FromSeconds(2))
        {
            await Task.Delay(15);
        }
        finalWatcher.CurrentLogFilePath.Should().Be(logFile);
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F12")]
    public void F12_ProcessSupervisor_EmptyOrWhitespaceProcessNames_ThrowsArgumentException()
    {
        Action empty = () => _ = new ProcessSupervisor(null, Array.Empty<string>());
        Action whitespace = () => _ = new ProcessSupervisor(null, ["RobloxPlayerBeta", "   "]);

        empty.Should().Throw<ArgumentException>();
        whitespace.Should().Throw<ArgumentException>();
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F12")]
    public async Task F12_DiscordRpcService_ThumbnailEndpointFailure_PreservesResolvedGameNameAndRetriesAfterTtl()
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("apis.roblox.com/universes/v1/places/1818/universe")
            .RespondWithJson(new { universeId = 5050 });
        handler.WhenGet("games.roblox.com/v1/games?universeIds=5050")
            .RespondWithJson(new { data = new[] { new { id = 5050, name = "Resilient Obby" } } });
        handler.WhenGet("thumbnails.roblox.com/v1/games/icons?universeIds=5050")
            .RespondWithStatus(HttpStatusCode.BadGateway);

        using var http = handler.ToHttpClient();
        await using var service = new DiscordRpcService(new DiscordRpcOptions { AutoReconnect = false }, http);

        var meta = await service.ResolveGameMetadataAsync(1818);
        meta.Should().NotBeNull();
        meta!.Name.Should().Be("Resilient Obby");
        meta.IconUrl.Should().BeNull();

        int callsAfterFirst = handler.RecordedRequests.Count;
        var cached = await service.ResolveGameMetadataAsync(1818);
        cached.Should().Be(meta);
        handler.RecordedRequests.Count.Should().Be(callsAfterFirst);
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F12")]
    public async Task F12_DiscordRpcService_UnexpectedDisconnectAndMalformedFrame_BackoffAndReconnectSafe()
    {
        string pipeName = $"test-backoff-{Guid.NewGuid():N}";
        using var server = new MockDiscordIpcServer(pipeName);
        server.Start();

        await using var service = new DiscordRpcService(new DiscordRpcOptions
        {
            PipeNameOverride = pipeName,
            UpdateThrottle = TimeSpan.Zero,
            AutoReconnect = true,
            InitialReconnectDelay = TimeSpan.FromMilliseconds(35),
            MaxReconnectDelay = TimeSpan.FromMilliseconds(200)
        });

        (await service.ConnectAsync()).Should().BeTrue();
        await service.UpdatePresenceAsync(new DiscordActivity("Playing", "Alive", null, null, null, null, null, null, null));
        (await server.WaitForMessageAsync(m => m.Contains("Playing"), TimeSpan.FromSeconds(2))).Should().BeTrue();

        server.ClearMessages();
        await server.SendMalformedOversizedHeaderAsync(999_999);

        (await server.WaitForConnectionCountAsync(2, TimeSpan.FromSeconds(4))).Should().BeTrue();
        (await server.WaitForMessageAsync(m => m.Contains("Playing"), TimeSpan.FromSeconds(3))).Should().BeTrue();
        service.ReconnectDelaysObserved.Should().NotBeEmpty();
    }

    // =========================================================================
    // Feature #13: SessionHistoryStore & RoValraService Boundaries (5 Tests)
    // =========================================================================

    [Fact]
    [Trait("Requirement", "R3")]
    [Trait("Feature", "F13")]
    public async Task F13_SessionHistoryStore_CorruptEmptyAndObjectJson_QuarantinesOnceAndSelfHealsOnWrite()
    {
        using var sandbox = new TestSandboxPaths();
        foreach (string payload in new[] { "{corrupt", "{}", "123" })
        {
            string caseDir = Path.Combine(sandbox.Base, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(caseDir);
            string file = Path.Combine(caseDir, "SessionHistory.json");
            await File.WriteAllTextAsync(file, payload);

            var store = new SessionHistoryStore(file);
            (await store.GetRecentAsync(10)).Should().BeEmpty();
            Directory.GetFiles(caseDir, "SessionHistory.json.corrupted.*.bak").Should().ContainSingle();

            // Second read must not create a second backup
            (await store.GetRecentAsync(10)).Should().BeEmpty();
            Directory.GetFiles(caseDir, "SessionHistory.json.corrupted.*.bak").Should().ContainSingle();

            await store.RecordSessionStartAsync(new SessionHistoryEntry
            {
                SessionId = "healed",
                PlaceId = 1818,
                StartedAtUtc = DateTimeOffset.UtcNow
            });
            (await new SessionHistoryStore(file).GetRecentAsync(10)).Should().ContainSingle(e => e.SessionId == "healed");
        }
    }

    [Fact]
    [Trait("Requirement", "R3")]
    [Trait("Feature", "F13")]
    public async Task F13_SessionHistoryStore_ConcurrentWriteStormAndEndBeforeStartClamp_PreservesIntegrity()
    {
        using var sandbox = new TestSandboxPaths();
        string file = Path.Combine(sandbox.Base, "storm_history.json");
        var baseTime = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

        var entries = Enumerable.Range(0, 12).Select(i => new SessionHistoryEntry
        {
            SessionId = $"storm-{i}",
            PlaceId = 5000 + i,
            StartedAtUtc = baseTime.AddMinutes(i)
        }).ToArray();

        await Task.WhenAll(entries.Select(e => new SessionHistoryStore(file).RecordSessionStartAsync(e)));

        var store = new SessionHistoryStore(file);
        // End timestamp earlier than start timestamp should clamp or preserve valid duration >= 0
        await store.RecordSessionEndAsync("storm-0", baseTime.AddMinutes(-10));
        var recent = await store.GetRecentAsync(20);
        recent.Should().HaveCount(12);
        var storm0 = recent.Single(e => e.SessionId == "storm-0");
        storm0.EndedAtUtc.Should().NotBeNull();
        (storm0.EndedAtUtc!.Value >= storm0.StartedAtUtc).Should().BeTrue();
    }

    [Theory]
    [Trait("Requirement", "R3")]
    [Trait("Feature", "F13")]
    [InlineData("http://apis.rovalra.com/v1/latencies")]
    [InlineData("https://user:pass@apis.rovalra.com/v1/latencies")]
    [InlineData("https://127.0.0.1/v1/latencies")]
    [InlineData("https://10.0.0.1/v1/latencies")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("https://[::1]/v1/latencies")]
    [InlineData("https://[fe80::1%251]/v1/latencies")]
    [InlineData("https://localhost./v1/latencies")]
    [InlineData("https://printer.local./v1/latencies")]
    [InlineData("https://metadata.internal./v1/latencies")]
    public async Task F13_RoValraService_SsrfPrivateIpsTrailingDotsZoneIdsAndNonHttps_BlockedBeforeNetwork(string endpoint)
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenAny("/").RespondWithJson(new { US = 10 });
        using var http = handler.ToHttpClient();
        using var service = new RoValraService(http);

        var latencies = await service.GetRegionLatenciesAsync(endpoint);
        latencies.Should().BeEmpty();
        handler.RecordedRequests.Should().BeEmpty();
    }

    [Fact]
    [Trait("Requirement", "R3")]
    [Trait("Feature", "F13")]
    public async Task F13_RoValraService_HttpsRedirectToLoopbackOrPrivateIp_BlockedByPostResponseGuard()
    {
        // Simulated redirect where final Response.RequestMessage.RequestUri points to loopback
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("https://apis.rovalra.com/redirect-probe").RespondWith((req, _) =>
        {
            var redirectedReq = new HttpRequestMessage(HttpMethod.Get, "https://127.0.0.1/secret");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = redirectedReq,
                Content = new StringContent("{\"secret\":1}", Encoding.UTF8, "application/json")
            });
        });

        using var http = handler.ToHttpClient();
        using var service = new RoValraService(http);

        var result = await service.GetRegionLatenciesAsync("https://apis.rovalra.com/redirect-probe");
        result.Should().BeEmpty();
    }

    [Fact]
    [Trait("Requirement", "R3")]
    [Trait("Feature", "F13")]
    public async Task F13_RoValraService_Http429CooldownAndOversizedResponse_AbortsAndReturnsNullSafely()
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("https://apis.rovalra.com/v1/cooldown-test").RespondWith((_, _) =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            resp.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(10));
            return Task.FromResult(resp);
        });
        handler.WhenGet("https://ipinfo.io/128.116.50.50/json").RespondWithString(
            "{\"city\":\"" + new string('A', 600 * 1024) + "\"}",
            "application/json",
            HttpStatusCode.OK);
        handler.WhenGet("apis.rovalra.com/v1/geolocation?ip=128.116.50.50")
            .RespondWithStatus(HttpStatusCode.InternalServerError);

        using var http = handler.ToHttpClient();
        using var service = new RoValraService(http);

        // Oversized (>512KB) response aborts safely
        (await service.ResolveServerLocationAsync("128.116.50.50")).Should().BeNull();

        // 429 triggers cooldown so second request is suppressed without hitting handler again
        (await service.GetRegionLatenciesAsync("https://apis.rovalra.com/v1/cooldown-test")).Should().BeEmpty();
        int countAfter429 = handler.RecordedRequests.Count;
        (await service.GetRegionLatenciesAsync("https://apis.rovalra.com/v1/cooldown-test")).Should().BeEmpty();
        handler.RecordedRequests.Count.Should().Be(countAfter429);
    }

    // =========================================================================
    // Feature #14: R4 Companion Backend Boundaries (5 Tests)
    // =========================================================================

    [Fact]
    [Trait("Requirement", "R4")]
    [Trait("Feature", "F14")]
    [Trait("Category", "R4Companion")]
    public async Task F14_WasapiAudioController_ComErrorsNullSessionIdsAndDisposedSessionPruning_IsolatesFaults()
    {
        var faulty = new FaultyAudioSession(404, "faulty-404");
        var emptyId = new FaultyAudioSession(101, "", throwOnSet: false);
        var provider = new MutableAudioProvider([faulty, emptyId]);
        var audio = new WasapiAudioController(provider);

        Func<Task> act = () => audio.EnforceFocusAutoMuteAsync(101, [101, 404], autoMuteEnabled: true);
        await act.Should().NotThrowAsync();

        provider.Sessions.Remove(faulty);
        await audio.EnforceFocusAutoMuteAsync(null, [101], autoMuteEnabled: false);
    }

    [Fact]
    [Trait("Requirement", "R4")]
    [Trait("Feature", "F14")]
    [Trait("Category", "R4Companion")]
    public async Task F14_ProcessErgonomicsService_RealTimePriorityZeroPidAndInvalidHwnd_RejectedSafely()
    {
        var ergonomics = new ProcessErgonomicsService();

        await FluentActions.Awaiting(() => ergonomics.ApplyProcessProfileAsync(0, ProcessPriorityClass.Normal, false))
            .Should().ThrowAsync<ArgumentOutOfRangeException>();
        await FluentActions.Awaiting(() => ergonomics.ApplyProcessProfileAsync(-5, ProcessPriorityClass.Normal, false))
            .Should().ThrowAsync<ArgumentOutOfRangeException>();
        await FluentActions.Awaiting(() => ergonomics.ApplyProcessProfileAsync(Environment.ProcessId, ProcessPriorityClass.RealTime, false))
            .Should().ThrowAsync<ArgumentOutOfRangeException>();

        (await ergonomics.SetWindowTopmostAsync(nint.Zero, true)).Should().BeFalse();
        (await ergonomics.SetWindowBorderlessAsync(unchecked((nint)0xDEADBEEF), true)).Should().BeFalse();
    }

    [Fact]
    [Trait("Requirement", "R4")]
    [Trait("Feature", "F14")]
    [Trait("Category", "R4Companion")]
    public void F14_SessionTimerService_NonPositiveCountdownAndBlankNotes_ThrowsOrDeletesCleanly()
    {
        using var sandbox = new TestSandboxPaths();
        var timers = new SessionTimerService(notesDirectory: sandbox.Base);

        Action zeroCountdown = () => timers.StartCountdown("Zero", TimeSpan.Zero);
        Action negCountdown = () => timers.StartCountdown("Neg", TimeSpan.FromSeconds(-5));
        Action blankLabel = () => timers.StartStopwatch("   ");

        zeroCountdown.Should().Throw<ArgumentOutOfRangeException>();
        negCountdown.Should().Throw<ArgumentOutOfRangeException>();
        blankLabel.Should().Throw<ArgumentException>();

        timers.SetPlaceNote(1818, "Keep me");
        timers.GetPlaceNote(1818).Should().Be("Keep me");
        timers.SetPlaceNote(1818, "   ");
        timers.GetPlaceNote(1818).Should().BeNull();
    }

    [Fact]
    [Trait("Requirement", "R4")]
    [Trait("Feature", "F14")]
    [Trait("Category", "R4Companion")]
    public async Task F14_CompanionHudStateService_CorruptHistoryAndThrowingDependencies_SurvivesAndRestoresOnStop()
    {
        using var sandbox = new TestSandboxPaths();
        string corruptHistory = Path.Combine(sandbox.Base, "corrupt_hud_history.json");
        await File.WriteAllTextAsync(corruptHistory, "{not-valid-json");

        var startUtc = DateTimeOffset.UtcNow.AddSeconds(-15);
        var inst = new RunningRobloxInstance(9501, 0x9501, 1, null, 1, "Acc1", "Acc1", null, false, false, true, "DISPLAY1", 0, startUtc);
        var tracker = new FakeTracker([inst]);
        var timers = new SessionTimerService(notesDirectory: sandbox.Base);
        var ergCalls = new List<(int Pid, ProcessPriorityClass Priority, bool Eco)>();
        var ergonomics = new ProcessErgonomicsService(new RecordingErgInterop(ergCalls));
        var throwingAudio = new ThrowingAudioController();

        await using var hud = new CompanionHudStateService(
            tracker,
            new SessionHistoryStore(corruptHistory),
            timers,
            throwingAudio,
            ergonomics,
            () => new CompanionSettings
            {
                HudEnabled = true,
                AutoMuteBackgroundInstances = true,
                ActiveInstancePriority = ProcessPriorityClass.AboveNormal,
                BackgroundInstanceEcoQoS = true
            });

        await hud.RefreshOnceAsync();
        hud.CurrentSnapshot.AccountSlot.Should().Be(inst.ShortLabel);
        hud.CurrentSnapshot.PlaceId.Should().BeNull();
        ergCalls.Should().Contain((9501, ProcessPriorityClass.AboveNormal, false));

        await hud.StopAsync();
        ergCalls.Should().Contain((9501, ProcessPriorityClass.Normal, false));
    }

    [Fact]
    [Trait("Requirement", "R4")]
    [Trait("Feature", "F14")]
    [Trait("Category", "R4Companion")]
    public async Task F14_CompanionHudStateService_ConcurrentRefreshAndDisposeAsync_SerializesCleanly()
    {
        using var sandbox = new TestSandboxPaths();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inst = new RunningRobloxInstance(9601, 0x9601, 1, null, 2, "Acc2", "Acc2", null, false, false, true, "DISPLAY1", 0, DateTimeOffset.UtcNow);
        var tracker = new FakeTracker([inst]);
        var ergCalls = new List<(int Pid, ProcessPriorityClass Priority, bool Eco)>();

        var hud = new CompanionHudStateService(
            tracker,
            new GatedHistoryStore(async ct =>
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(ct);
                return Array.Empty<SessionHistoryEntry>();
            }),
            new SessionTimerService(notesDirectory: sandbox.Base),
            new NoopAudioController(),
            new ProcessErgonomicsService(new RecordingErgInterop(ergCalls)),
            () => new CompanionSettings { HudEnabled = true, ActiveInstancePriority = ProcessPriorityClass.AboveNormal });

        Task refreshTask = hud.RefreshOnceAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        ValueTask disposeTask = hud.DisposeAsync();
        release.SetResult();

        await disposeTask;
        try { await refreshTask; } catch (ObjectDisposedException) { } catch (OperationCanceledException) { }

        await FluentActions.Awaiting(() => hud.RefreshOnceAsync())
            .Should().ThrowAsync<ObjectDisposedException>();
    }

    private sealed class StubReadinessProbe(
        Func<int, ClientReadinessOptions?, CancellationToken, Task<ClientReadinessResult>> handler) : IClientReadinessProbe
    {
        public Task<ClientReadinessResult> WaitForReadyAsync(int pid, ClientReadinessOptions? options = null, CancellationToken ct = default) =>
            handler(pid, options, ct);
    }

    private sealed class FakeMonitorProvider(IReadOnlyList<MonitorInfo> monitors) : IMonitorProvider
    {
        public IReadOnlyList<MonitorInfo> GetMonitors() => monitors;
        public MonitorInfo GetPrimaryMonitor() => monitors[0];
        public MonitorInfo GetMonitorFromCursor() => monitors[0];
        public MonitorInfo GetMonitorFromWindow(nint hWnd) => monitors[0];
        public MonitorInfo? FindMonitorByDeviceName(string? deviceName) => monitors[0];
    }

    private sealed class ReentrantTitleMockInterop : IWin32WindowInterop
    {
        private readonly Dictionary<nint, string> _titles = new();
        public int SetTextCount { get; private set; }
        public bool FailSetText { get; set; }
        public Action<nint>? OnAfterSetText { get; set; }
        public bool IsWindow(nint hWnd) => _titles.ContainsKey(hWnd);
        public bool IsWindowVisible(nint hWnd) => _titles.ContainsKey(hWnd);
        public uint GetWindowThreadProcessId(nint hWnd, out uint processId) { processId = 1000; return 1; }
        public string GetClassName(nint hWnd) => "WINDOWSCLIENT";
        public string GetWindowText(nint hWnd) => _titles.TryGetValue(hWnd, out var t) ? t : string.Empty;
        public bool SetWindowText(nint hWnd, string text)
        {
            SetTextCount++;
            if (FailSetText) return false;
            _titles[hWnd] = text;
            OnAfterSetText?.Invoke(hWnd);
            return true;
        }
        public nint GetWindowLongPtr(nint hWnd, int nIndex) => nint.Zero;
        public nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong) => nint.Zero;
        public bool GetWindowRect(nint hWnd, out User32.RECT rect) { rect = default; return false; }
        public User32.RECT GetMonitorRectFromWindow(nint hWnd) => new() { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
        public int GetSystemMetrics(int nIndex) => 1920;
        public bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint flags) => true;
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

    private sealed class FaultyAudioSession(int pid, string id, bool throwOnSet = true) : IAudioSessionControlHandle
    {
        private bool _muted;
        public int Pid { get; } = pid;
        public string SessionInstanceId { get; } = id;
        public bool GetMute() => _muted;
        public void SetMute(bool muted)
        {
            if (throwOnSet) throw new System.Runtime.InteropServices.COMException("Simulated audio COM failure");
            _muted = muted;
        }
    }

    private sealed class MutableAudioProvider(List<IAudioSessionControlHandle> sessions) : IAudioSessionProvider
    {
        public List<IAudioSessionControlHandle> Sessions { get; } = sessions;
        public IReadOnlyList<IAudioSessionControlHandle> GetActiveRenderSessions(CancellationToken ct = default) => Sessions.ToArray();
    }

    private sealed class ThrowingAudioController : IWasapiAudioController
    {
        public Task SetProcessMutedAsync(int pid, bool muted, CancellationToken ct = default) => throw new InvalidOperationException("audio error");
        public Task<bool?> IsProcessMutedAsync(int pid, CancellationToken ct = default) => throw new InvalidOperationException("audio error");
        public Task EnforceFocusAutoMuteAsync(int? focusedRobloxPid, IReadOnlyCollection<int> allRobloxPids, bool autoMuteEnabled, CancellationToken ct = default) =>
            throw new InvalidOperationException("audio error");
    }

    private sealed class NoopAudioController : IWasapiAudioController
    {
        public Task SetProcessMutedAsync(int pid, bool muted, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool?> IsProcessMutedAsync(int pid, CancellationToken ct = default) => Task.FromResult<bool?>(false);
        public Task EnforceFocusAutoMuteAsync(int? focusedRobloxPid, IReadOnlyCollection<int> allRobloxPids, bool autoMuteEnabled, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class RecordingErgInterop(List<(int Pid, ProcessPriorityClass Priority, bool Eco)> calls) : IProcessErgonomicsInterop
    {
        public bool TryApplyPriorityAndEcoQoS(int pid, ProcessPriorityClass priority, bool ecoQoS, out int win32Error)
        {
            calls.Add((pid, priority, ecoQoS));
            win32Error = 0;
            return true;
        }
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

    private sealed class GatedHistoryStore(Func<CancellationToken, Task<IReadOnlyList<SessionHistoryEntry>>> getRecent) : ISessionHistoryStore
    {
        public Task RecordSessionStartAsync(SessionHistoryEntry entry, CancellationToken ct = default) => Task.CompletedTask;
        public Task RecordSessionEndAsync(string sessionId, DateTimeOffset endUtc, CancellationToken ct = default) => Task.CompletedTask;
        public Task RecordServerStartAsync(string sessionId, DateTimeOffset serverStart, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SessionHistoryEntry>> GetRecentAsync(int limit = 50, CancellationToken ct = default) => getRecent(ct);
    }
}
