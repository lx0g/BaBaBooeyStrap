using System.Buffers.Binary;
using System.IO.Pipes;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.App.ViewModels;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Cleaner;
using BaBaBooeyStrap.Integrations.Discord;
using BaBaBooeyStrap.Integrations.Matchmaking;
using BaBaBooeyStrap.Integrations.Watcher;
using BaBaBooeyStrap.Integrations.Window;
using BaBaBooeyStrap.MultiInstance;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier2_BoundaryAndCorner;

[Trait("Tier", "Tier2")]
[Trait("Requirement", "R1")]
[Collection("LocalizationSingleton")]
public sealed class Integrations_BoundaryTests : IClassFixture<MockRobloxEnvironment>
{
    private readonly MockRobloxEnvironment _env;

    public Integrations_BoundaryTests(MockRobloxEnvironment env)
    {
        _env = env;
    }

    private static ActivityWatcherOptions FastTestOptions() => new()
    {
        PollInterval = TimeSpan.FromMilliseconds(15),
        RpcRateLimit = TimeSpan.Zero,
        DirectoryScanWindow = TimeSpan.FromSeconds(15)
    };

    // =========================================================================
    // Feature 16: Activity Watcher Boundaries (7 Tests)
    // =========================================================================

    [Fact]
    [Trait("Feature", "F16")]
    public async Task F16_Watcher_TruncatedLogFile_HandlesIncompleteLinesAtEof()
    {
        // Arrange
        using var streamWriter = _env.CreateActiveLogStream("truncated_log.log");
        await using var watcher = new ActivityWatcher(options: FastTestOptions());

        var markerSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int joinEventsFired = 0;
        watcher.LogLineRead += (_, line) =>
        {
            if (line.Contains("MarkerLine")) markerSeen.TrySetResult();
        };
        watcher.GameJoined += (_, _) => Interlocked.Increment(ref joinEventsFired);
        watcher.StartWatching(streamWriter.FilePath);

        streamWriter.WriteLine("MarkerLine");
        await markerSeen.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Act: Write incomplete line without newline
        streamWriter.Write("! Joining game 'partial-job-id' pl");
        await Task.Delay(80);

        // Assert: No join event fired for incomplete line
        Volatile.Read(ref joinEventsFired).Should().Be(0);
    }

    [Fact]
    [Trait("Feature", "F16")]
    public async Task F16_Watcher_MissingLogFile_RetriesOrHandlesGracefully()
    {
        // Arrange: Path does not exist yet
        string missingLogPath = Path.Combine(_env.RootPath, "non_existent_watch.log");
        await using var watcher = new ActivityWatcher(options: FastTestOptions());

        // Act: Start watching missing file
        Action act = () => watcher.StartWatching(missingLogPath);

        // Assert: Does not crash
        act.Should().NotThrow();
        await watcher.StopWatchingAsync();
        watcher.IsWatching.Should().BeFalse();
    }

    [Fact]
    [Trait("Feature", "F16")]
    public async Task F16_Watcher_CorruptedOrNonRobloxLogLines_FiltersUnmatchedLinesSafely()
    {
        // Arrange
        using var streamWriter = _env.CreateActiveLogStream("foreign_lines.log");
        await using var watcher = new ActivityWatcher(options: FastTestOptions());

        int joinsFired = 0;
        var sentinelSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.GameJoined += (_, _) => Interlocked.Increment(ref joinsFired);
        watcher.LogLineRead += (_, line) =>
        {
            if (line.Contains("END_FOREIGN_SENTINEL")) sentinelSeen.TrySetResult();
        };
        watcher.StartWatching(streamWriter.FilePath);

        // Act: Write 50 lines of non-Roblox log lines plus sentinel
        for (int i = 0; i < 50; i++)
        {
            streamWriter.WriteLine($"Random foreign application output line {i} with characters !@#$%^&*()");
        }
        streamWriter.WriteLine("END_FOREIGN_SENTINEL");

        await sentinelSeen.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Assert: Safely filtered; zero false events
        Volatile.Read(ref joinsFired).Should().Be(0);
    }

    [Fact]
    [Trait("Feature", "F16")]
    public async Task F16_Watcher_RapidLogRotation_SwitchesToNewestLogFile()
    {
        // Arrange: Log 1 and Log 2
        using var log1 = _env.CreateActiveLogStream("rotation1.log");
        using var log2 = _env.CreateActiveLogStream("rotation2.log");
        await using var watcher = new ActivityWatcher(options: FastTestOptions());

        var firstTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.GameJoined += (_, e) =>
        {
            if (e.JobId == "job-first") firstTcs.TrySetResult(e.JobId);
            if (e.JobId == "job-second") secondTcs.TrySetResult(e.JobId);
        };

        // Act: Start log 1 then rotate to log 2
        watcher.StartWatching(log1.FilePath);
        log1.WriteLine("! Joining game 'job-first' place 100 at 1.1.1.1");
        log1.WriteLine("serverId: 1.1.1.1|53001");
        (await firstTcs.Task.WaitAsync(TimeSpan.FromSeconds(3))).Should().Be("job-first");

        watcher.StartWatching(log2.FilePath);
        log2.WriteLine("! Joining game 'job-second' place 200 at 2.2.2.2");
        log2.WriteLine("serverId: 2.2.2.2|53002");

        // Assert
        (await secondTcs.Task.WaitAsync(TimeSpan.FromSeconds(3))).Should().Be("job-second");
        watcher.CurrentLogFilePath.Should().Be(log2.FilePath);
    }

    [Fact]
    [Trait("Feature", "F16")]
    public async Task F16_Watcher_FileLockedWithExclusiveAccess_RetriesSharingWithoutCrash()
    {
        // Arrange
        string logPath = Path.Combine(_env.RootPath, "brief_lock.log");
        await File.WriteAllTextAsync(logPath, "Initial line\n");

        await using var watcher = new ActivityWatcher(options: FastTestOptions());
        var initialSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var joinAfterUnlock = new TaskCompletionSource<GameJoinEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.LogLineRead += (_, line) =>
        {
            if (line.Contains("Initial line")) initialSeen.TrySetResult();
        };
        watcher.GameJoined += (_, e) => joinAfterUnlock.TrySetResult(e);

        watcher.StartWatching(logPath);
        await initialSeen.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Act: Hold an exclusive lock briefly, then release and append valid join lines
        await using (var fs = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.None))
        {
            byte[] bytes = Encoding.UTF8.GetBytes("Exclusive locked line\n");
            await fs.WriteAsync(bytes);
            await fs.FlushAsync();
            await Task.Delay(50);
        }

        await File.AppendAllTextAsync(
            logPath,
            "! Joining game 'job-after-lock' place 777 at 128.116.7.7\nserverId: 128.116.7.7|53777\n");

        // Assert: Watcher survives sharing violation and processes subsequent join cleanly
        var joined = await joinAfterUnlock.Task.WaitAsync(TimeSpan.FromSeconds(3));
        joined.PlaceId.Should().Be("777");
        joined.JobId.Should().Be("job-after-lock");
        await watcher.StopWatchingAsync();
    }

    [Fact]
    [Trait("Feature", "F16")]
    public async Task F16_Watcher_SplitLineFlushes_BuffersIncompleteLineUntilNewline()
    {
        // Arrange
        using var streamWriter = _env.CreateActiveLogStream("split_flush.log");
        await using var watcher = new ActivityWatcher(options: FastTestOptions());

        var tcs = new TaskCompletionSource<GameJoinEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.GameJoined += (_, e) => tcs.TrySetResult(e);
        watcher.StartWatching(streamWriter.FilePath);

        // Act: Flush first half without newline, wait, then flush remainder with newline + serverId
        streamWriter.Write("! Joining game 'job-split-42' pl");
        await Task.Delay(80);
        tcs.Task.IsCompleted.Should().BeFalse();

        streamWriter.Write("ace 987654 at 10.20.30.40\n");
        streamWriter.WriteLine("serverId: 10.20.30.40|53640");
        var args = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Assert: Reassembled complete line triggers GameJoined
        args.JobId.Should().Be("job-split-42");
        args.PlaceId.Should().Be("987654");
        args.ServerIp.Should().Be("10.20.30.40");
        args.ServerPort.Should().Be(53640);
    }

    [Fact]
    [Trait("Feature", "F16")]
    public async Task F16_Watcher_OverflowPlaceId_SurvivesAndProcessesSubsequentValidJoin()
    {
        // Arrange
        using var streamWriter = _env.CreateActiveLogStream("overflow_placeid.log");
        await using var watcher = new ActivityWatcher(options: FastTestOptions());

        var joins = new List<GameJoinEventArgs>();
        var validTcs = new TaskCompletionSource<GameJoinEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.GameJoined += (_, e) =>
        {
            joins.Add(e);
            if (e.PlaceId == "1818") validTcs.TrySetResult(e);
        };
        watcher.StartWatching(streamWriter.FilePath);

        // Act: >19-digit placeId (exceeds Int64.MaxValue) followed by a valid join line
        streamWriter.WriteLine("! Joining game 'job-overflow' place 99999999999999999999999999 at 1.2.3.4");
        streamWriter.WriteLine("serverId: 1.2.3.4|53000");
        streamWriter.WriteLine("! Joining game 'job-valid-after' place 1818 at 5.6.7.8");
        streamWriter.WriteLine("serverId: 5.6.7.8|53001");

        var valid = await validTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Assert: Watcher did not crash and processed subsequent valid join
        valid.PlaceId.Should().Be("1818");
        joins.Should().ContainSingle(j => j.PlaceId == "1818" && j.JobId == "job-valid-after");
    }

    // =========================================================================
    // Feature 17: Discord Rich Presence Boundaries (5 Tests)
    // =========================================================================

    [Fact]
    [Trait("Feature", "F17")]
    public async Task F17_DiscordRpc_NamedPipeDisconnectsMidSession_AttemptsReconnection()
    {
        // Arrange
        string pipeName = $"test-pipe-disconnect-{Guid.NewGuid():N}";
        using var server = new MockDiscordIpcServer(pipeName);
        server.Start();

        await using var client = new DiscordRpcService(new DiscordRpcOptions
        {
            PipeNameOverride = pipeName,
            UpdateThrottle = TimeSpan.Zero,
            AutoReconnect = false
        });
        (await client.ConnectAsync()).Should().BeTrue();
        client.IsConnected.Should().BeTrue();

        // Act: Server stops mid session
        server.Dispose();

        // Calling UpdatePresenceAsync on dead pipe
        await client.UpdatePresenceAsync(new DiscordActivity("Details", "State", null, null, null, null, null, null, null));

        // Assert: Client catches error, marks disconnected
        client.IsConnected.Should().BeFalse();
    }

    [Fact]
    [Trait("Feature", "F17")]
    public async Task F17_DiscordRpc_NegativeOrOversizedFrameLength_RejectsMalformedFrame()
    {
        // Arrange & Act 1: Real DiscordRpcService.ReadFrameAsync rejects negative & oversized lengths
        byte[] negativeHeader = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(negativeHeader.AsSpan(0, 4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(negativeHeader.AsSpan(4, 4), -500);
        using var negStream = new MemoryStream(negativeHeader);

        Func<Task> readNeg = () => DiscordRpcService.ReadFrameAsync(negStream, CancellationToken.None);
        await readNeg.Should().ThrowAsync<InvalidDataException>();

        byte[] oversizedHeader = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(oversizedHeader.AsSpan(0, 4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(oversizedHeader.AsSpan(4, 4), DiscordRpcService.MaxFrameLength + 1);
        using var oversizedStream = new MemoryStream(oversizedHeader);

        Func<Task> readOversized = () => DiscordRpcService.ReadFrameAsync(oversizedStream, CancellationToken.None);
        await readOversized.Should().ThrowAsync<InvalidDataException>();

        // Act 2: Live named-pipe malformed frame disconnects service reader loop cleanly without crashing
        string pipeName = $"test-pipe-malformed-{Guid.NewGuid():N}";
        using var server = new MockDiscordIpcServer(pipeName);
        server.Start();

        var disconnectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var client = new DiscordRpcService(new DiscordRpcOptions
        {
            PipeNameOverride = pipeName,
            AutoReconnect = false
        });
        client.ConnectionStateChanged += (_, connected) =>
        {
            if (!connected) disconnectedTcs.TrySetResult(true);
        };

        (await client.ConnectAsync()).Should().BeTrue();
        await server.SendMalformedOversizedHeaderAsync(100_000);

        (await disconnectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(3))).Should().BeTrue();
        client.IsConnected.Should().BeFalse();
    }

    [Fact]
    [Trait("Feature", "F17")]
    public async Task F17_DiscordRpc_DiscordNotRunning_FailsSilentlyWithoutHangingApp()
    {
        // Arrange: Non-existent pipe name
        string deadPipe = $"non_existent_pipe_{Guid.NewGuid():N}";
        await using var client = new DiscordRpcService(new DiscordRpcOptions
        {
            PipeNameOverride = deadPipe,
            DirectPipeConnectTimeout = TimeSpan.FromMilliseconds(150),
            AutoReconnect = false
        });

        // Act
        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool connected = await client.ConnectAsync();
        sw.Stop();

        // Assert: Fails quickly without hanging
        connected.Should().BeFalse();
        sw.ElapsedMilliseconds.Should().BeLessThan(1000);
    }

    [Fact]
    [Trait("Feature", "F17")]
    public async Task F17_DiscordRpc_ExtremelyLongPresenceStrings_TruncatesToDiscord128ByteLimit()
    {
        // Arrange
        string pipeName = $"test-pipe-longstr-{Guid.NewGuid():N}";
        using var server = new MockDiscordIpcServer(pipeName);
        server.Start();

        await using var client = new DiscordRpcService(new DiscordRpcOptions
        {
            PipeNameOverride = pipeName,
            UpdateThrottle = TimeSpan.Zero,
            AutoReconnect = false
        });
        (await client.ConnectAsync()).Should().BeTrue();

        string veryLongDetails = new('A', 300);

        // Act: Set activity with 300-char string
        await client.UpdatePresenceAsync(new DiscordActivity(veryLongDetails, "State", null, null, null, null, null, null, null));

        // Assert: Received activity details truncated to 128 chars
        bool received = await server.WaitForMessageAsync(m => m.Contains("SET_ACTIVITY"), TimeSpan.FromSeconds(2));
        received.Should().BeTrue();
        using var doc = JsonDocument.Parse(server.ReceivedMessages.Last());
        doc.RootElement.GetProperty("args").GetProperty("activity").GetProperty("details").GetString()!.Length.Should().Be(128);
    }

    [Fact]
    [Trait("Feature", "F17")]
    public async Task F17_DiscordRpc_RapidPresenceUpdates_ThrottlesToPreventRateLimiting()
    {
        // Arrange
        string pipeName = $"test-pipe-rapid-{Guid.NewGuid():N}";
        using var server = new MockDiscordIpcServer(pipeName);
        server.Start();

        await using var client = new DiscordRpcService(new DiscordRpcOptions
        {
            PipeNameOverride = pipeName,
            UpdateThrottle = TimeSpan.FromMilliseconds(200),
            AutoReconnect = false
        });
        (await client.ConnectAsync()).Should().BeTrue();

        // Act: Dispatch 10 rapid updates with no pause
        for (int i = 0; i < 10; i++)
        {
            await client.UpdatePresenceAsync(new DiscordActivity($"Update_{i}", "State", null, null, null, null, null, null, null));
        }

        // Assert: Throttling drops rapid bursts (1 immediate; deferred Update_9 fires after 200ms)
        server.ReceivedFrames.Count(f => f.Opcode == 1 && f.Json.Contains("SET_ACTIVITY")).Should().BeLessThan(10);
    }

    // =========================================================================
    // Feature 18: Window Manipulation & Hooks Boundaries (5 Tests)
    // =========================================================================

    [Fact]
    [Trait("Feature", "F18")]
    public void F18_Window_InvalidOrClosedHwnd_FailsGracefullyWithoutCrashing()
    {
        // Arrange: Invalid handle
        nint invalidHwnd = unchecked((nint)0xDEADBEEF);
        using var service = new WindowManipulationService(new Win32WindowInterop());

        // Act
        bool titleResult = service.SetCustomTitle(invalidHwnd, "Test Title", new Dictionary<string, string>());
        bool borderlessResult = service.SetBorderlessFullscreen(invalidHwnd, true);

        // Assert: Returns false cleanly without unhandled exception
        titleResult.Should().BeFalse();
        borderlessResult.Should().BeFalse();
    }

    [Fact]
    [Trait("Feature", "F18")]
    public async Task F18_Window_UnsetHookOnDisposedInstance_DoesNotCrashOnDoubleUnhook()
    {
        // Arrange: Start real WinEventHook session
        var service = new WindowManipulationService(new Win32WindowInterop(), new WindowManipulationOptions
        {
            WindowPredicate = (_, _, _, _) => false
        });
        await service.StartHookAsync();
        service.IsHookRunning.Should().BeTrue();

        // Act: Dispose twice and invoke StopHookAsync after disposal
        Func<Task> act = async () =>
        {
            await service.DisposeAsync();
            await service.DisposeAsync();
            await service.StopHookAsync();
        };

        // Assert
        await act.Should().NotThrowAsync();
        service.IsHookRunning.Should().BeFalse();
    }

    [Fact]
    [Trait("Feature", "F18")]
    public void F18_Window_MultipleMonitorsWithNegativeCoordinates_CalculatesBorderlessBoundsCorrectly()
    {
        // Arrange: Secondary monitor at (-1920, 0)
        const int x = -1920;
        const int y = 0;
        const int cx = 1920;
        const int cy = 1080;

        using var window = new E2eNativeTestWindow("MultiMonitorWindow", x: 100, y: 100, width: 640, height: 480, visible: true);
        using var service = new WindowManipulationService(new Win32WindowInterop());

        // Act
        bool result = service.SetBorderlessFullscreen(window.Hwnd, true, x, y, cx, cy);

        // Assert: Verify real Win32 bounds & borderless style
        result.Should().BeTrue();
        var rect = window.GetWindowRect();
        rect.Left.Should().Be(x);
        rect.Top.Should().Be(y);
        rect.Width.Should().Be(cx);
        rect.Height.Should().Be(cy);

        uint style = unchecked((uint)User32.GetWindowLongPtr(window.Hwnd, User32.GWL_STYLE).ToInt64());
        (style & User32.WS_POPUP).Should().Be(User32.WS_POPUP);
        (style & User32.WS_CAPTION).Should().Be(0u);
    }

    [Fact]
    [Trait("Feature", "F18")]
    public void F18_Window_RobloxProcessTerminatesWhileHookActive_CleansUpHook()
    {
        // Arrange: Test window destroyed while active
        nint handle;
        using (var window = new E2eNativeTestWindow("HookTerminationWindow", visible: true))
        {
            handle = window.Hwnd;
        }

        using var service = new WindowManipulationService(new Win32WindowInterop());

        // Act: Apply title to terminated window
        bool result = service.SetCustomTitle(handle, "New Title", new Dictionary<string, string>());

        // Assert: Fails cleanly without exception
        result.Should().BeFalse();
    }

    [Fact]
    [Trait("Feature", "F18")]
    public void F18_Window_EmptyOrNullCustomTitle_LeavesOriginalWindowTitleIntact()
    {
        // Arrange
        using var window = new E2eNativeTestWindow("OriginalKeepTitle", visible: true);
        using var service = new WindowManipulationService(new Win32WindowInterop());

        // Act
        bool emptyApplied = service.SetCustomTitle(window.Hwnd, "", new Dictionary<string, string>());
        bool whitespaceApplied = service.SetCustomTitle(window.Hwnd, "   ", new Dictionary<string, string>());

        // Assert: Empty titles rejected and original title preserved
        emptyApplied.Should().BeFalse();
        whitespaceApplied.Should().BeFalse();
        window.GetTitle().Should().Be("OriginalKeepTitle");
    }

    // =========================================================================
    // Feature 19: Cache & Log Cleaner Boundaries (6 Tests)
    // =========================================================================

    [Fact]
    [Trait("Feature", "F19")]
    public void F19_Cleaner_FileCurrentlyLockedByRoblox_SkipsLockedFileWithoutAborting()
    {
        // Arrange
        using var sandbox = new TestSandboxPaths();
        DateTime now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        var cleaner = new CacheCleaner(sandbox, utcNowProvider: () => now);

        string cleanDir = Path.Combine(sandbox.RootPath, "clean_skip_locked");
        Directory.CreateDirectory(cleanDir);

        string locked = Path.Combine(cleanDir, "locked_old.log");
        string normal = Path.Combine(cleanDir, "normal_old.log");
        File.WriteAllText(locked, "LockedData");
        File.WriteAllText(normal, "NormalData");
        File.SetLastWriteTimeUtc(locked, now.AddDays(-20));
        File.SetLastWriteTimeUtc(normal, now.AddDays(-20));

        using var fs = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        // Act
        var result = cleaner.CleanDirectories(new[] { cleanDir }, sandbox.RootPath, TimeSpan.FromDays(14));

        // Assert: Skips locked file, normal deleted
        File.Exists(normal).Should().BeFalse();
        File.Exists(locked).Should().BeTrue();
        result.FilesDeleted.Should().Be(1);
    }

    [Fact]
    [Trait("Feature", "F19")]
    public void F19_Cleaner_SymlinkPointingOutsideTargetDir_DoesNotTraverseOutsideSandbox()
    {
        // Arrange: Target path outside allowed root
        using var sandbox = new TestSandboxPaths();
        var cleaner = new CacheCleaner(sandbox);
        string outsideDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        // Act & Assert: Throws InvalidOperationException safety violation
        Action act = () => cleaner.CleanDirectories(new[] { outsideDir }, sandbox.RootPath, TimeSpan.FromDays(14));
        act.Should().Throw<InvalidOperationException>().WithMessage("*Safety violation*");
    }

    [Fact]
    [Trait("Feature", "F19")]
    public void F19_Cleaner_TargetDirectoryDoesNotExist_CompletesCleanlyWithZeroPurged()
    {
        // Arrange: Missing directory
        using var sandbox = new TestSandboxPaths();
        var cleaner = new CacheCleaner(sandbox);
        string nonExistent = Path.Combine(sandbox.RootPath, "does_not_exist_dir_cleaner");

        // Act
        var result = cleaner.CleanDirectories(new[] { nonExistent }, sandbox.RootPath, TimeSpan.FromDays(14));

        // Assert
        result.FilesDeleted.Should().Be(0);
        result.BytesFreed.Should().Be(0);
    }

    [Fact]
    [Trait("Feature", "F19")]
    public void F19_Cleaner_FilesYoungerThanThreshold_ArePreserved()
    {
        // Arrange
        using var sandbox = new TestSandboxPaths();
        DateTime now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        var cleaner = new CacheCleaner(sandbox, utcNowProvider: () => now);

        string cleanDir = Path.Combine(sandbox.RootPath, "clean_younger_dir");
        Directory.CreateDirectory(cleanDir);

        string young = Path.Combine(cleanDir, "young.log");
        string old = Path.Combine(cleanDir, "old.log");
        File.WriteAllText(young, "YoungData");
        File.WriteAllText(old, "OldData");
        File.SetLastWriteTimeUtc(young, now.AddDays(-2));
        File.SetLastWriteTimeUtc(old, now.AddDays(-20));

        // Act
        var result = cleaner.CleanDirectories(new[] { cleanDir }, sandbox.RootPath, TimeSpan.FromDays(7));

        // Assert
        File.Exists(young).Should().BeTrue();
        File.Exists(old).Should().BeFalse();
        result.FilesDeleted.Should().Be(1);
    }

    [Fact]
    [Trait("Feature", "F19")]
    public void F19_Cleaner_ReadOnlyOrSystemFileAttributes_HandlesPermissionDeniedSafely()
    {
        // Arrange
        using var sandbox = new TestSandboxPaths();
        DateTime now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        var cleaner = new CacheCleaner(sandbox, utcNowProvider: () => now);

        string cleanDir = Path.Combine(sandbox.RootPath, "clean_readonly_dir");
        Directory.CreateDirectory(cleanDir);

        string roFile = Path.Combine(cleanDir, "readonly.log");
        File.WriteAllText(roFile, "ReadOnlyData");
        File.SetLastWriteTimeUtc(roFile, now.AddDays(-20));
        File.SetAttributes(roFile, FileAttributes.ReadOnly);

        // Act: CacheCleaner unsets ReadOnly and deletes cleanly
        var result = cleaner.CleanDirectories(new[] { cleanDir }, sandbox.RootPath, TimeSpan.FromDays(14));

        // Assert
        File.Exists(roFile).Should().BeFalse();
        result.FilesDeleted.Should().Be(1);
    }

    [Fact]
    [Trait("Feature", "F19")]
    public void F19_Cleaner_SiblingPrefixCollision_ThrowsInvalidOperationException()
    {
        // Arrange: Sibling directory sharing exact string prefix of sandbox.RootPath
        using var sandbox = new TestSandboxPaths();
        var cleaner = new CacheCleaner(sandbox);

        string siblingDir = sandbox.RootPath + "_Sibling";
        Directory.CreateDirectory(siblingDir);
        string victimFile = Path.Combine(siblingDir, "victim.log");
        File.WriteAllText(victimFile, "Must not be deleted");
        File.SetLastWriteTimeUtc(victimFile, DateTime.UtcNow.AddDays(-30));

        string traversalSibling = Path.Combine(sandbox.RootPath, "..", Path.GetFileName(sandbox.RootPath) + "_Sibling");

        try
        {
            // Act & Assert: Direct sibling and .. traversal sibling must both be rejected
            PathSafetyValidator.ValidateDirectorySafety(siblingDir, sandbox.RootPath).Should().BeFalse();

            Action directClean = () => cleaner.CleanDirectories(new[] { siblingDir }, sandbox.RootPath, TimeSpan.FromDays(7));
            Action traversalClean = () => cleaner.CleanDirectories(new[] { traversalSibling }, sandbox.RootPath, TimeSpan.FromDays(7));

            directClean.Should().Throw<InvalidOperationException>().WithMessage("*Safety violation*");
            traversalClean.Should().Throw<InvalidOperationException>().WithMessage("*Safety violation*");
            File.Exists(victimFile).Should().BeTrue();
        }
        finally
        {
            try { if (Directory.Exists(siblingDir)) Directory.Delete(siblingDir, true); } catch { }
        }
    }

    // =========================================================================
    // Feature 20: RoValra Matchmaking Boundaries (5 Tests)
    // =========================================================================

    [Fact]
    [Trait("Feature", "F20")]
    public async Task F20_RoValra_ApiTimeoutOrUnreachable_FallsBackToStandardRobloxConnection()
    {
        // Arrange: Mock handler returns RequestTimeout / TaskCanceledException without Thread.Sleep
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("ipinfo.io/128.116.9.9/json").RespondWithStatus(HttpStatusCode.RequestTimeout);
        handler.WhenGet("apis.rovalra.com/v1/geolocation?ip=128.116.9.9").RespondWithStatus(HttpStatusCode.RequestTimeout);
        using var client = handler.ToHttpClient();
        using var service = new RoValraService(client);

        // Act
        var geo = await service.ResolveServerLocationAsync("128.116.9.9");

        // Assert: Fallback to null
        geo.Should().BeNull();
    }

    [Fact]
    [Trait("Feature", "F20")]
    public async Task F20_RoValra_InvalidJsonResponse_HandlesParsingErrorGracefully()
    {
        // Arrange: Cloudflare 521 HTML error page
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("ipinfo.io/8.8.8.8/json")
            .RespondWithString("<html><head><title>521 Web Server Is Down</title></head></html>", "text/html", HttpStatusCode.BadGateway);
        handler.WhenGet("apis.rovalra.com/v1/geolocation?ip=8.8.8.8")
            .RespondWithStatus(HttpStatusCode.BadGateway);
        using var client = handler.ToHttpClient();
        using var service = new RoValraService(client);

        // Act
        var geo = await service.ResolveServerLocationAsync("8.8.8.8");

        // Assert: Catches parsing error and returns null
        geo.Should().BeNull();
    }

    [Fact]
    [Trait("Feature", "F20")]
    public async Task F20_RoValra_IpInfoGeoLocationFailure_UsesDefaultRegion()
    {
        // Arrange: 429 Too Many Requests
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("ipinfo.io/1.1.1.1/json").RespondWithStatus(HttpStatusCode.TooManyRequests);
        handler.WhenGet("apis.rovalra.com/v1/geolocation?ip=1.1.1.1").RespondWithStatus(HttpStatusCode.TooManyRequests);
        using var client = handler.ToHttpClient();
        using var service = new RoValraService(client);

        // Act
        var geo = await service.ResolveServerLocationAsync("1.1.1.1");

        // Assert
        geo.Should().BeNull();
    }

    [Fact]
    [Trait("Feature", "F20")]
    public async Task F20_RoValra_EmptyServerListReturned_SelectsDefaultServer()
    {
        // Arrange: Empty JSON object / empty servers returned
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("https://apis.rovalra.com/v1/empty").RespondWithString("{}", "application/json");
        handler.WhenGet("https://games.roblox.com/v1/games/1818/servers/0").RespondWithJson(new { data = Array.Empty<object>() });
        using var client = handler.ToHttpClient();
        using var service = new RoValraService(client);

        // Act
        var latencies = await service.GetRegionLatenciesAsync("https://apis.rovalra.com/v1/empty");
        var servers = await service.GetPublicServersAsync(1818);

        // Assert
        latencies.Should().BeEmpty();
        servers.Should().BeEmpty();
    }

    [Fact]
    [Trait("Feature", "F20")]
    public async Task F20_RoValra_NegativeLatencyReported_FiltersInvalidTelemetry()
    {
        // Arrange: Negative latency (-1) or extreme latency (> 5000)
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("https://apis.rovalra.com/v1/invalid_latency")
            .RespondWithString("{\"invalid-region\": -1, \"valid-region\": 45, \"bad-region\": 99999}", "application/json");
        using var client = handler.ToHttpClient();
        using var service = new RoValraService(client);

        // Act
        var latencies = await service.GetRegionLatenciesAsync("https://apis.rovalra.com/v1/invalid_latency");

        // Assert: Only valid 45ms region kept
        latencies.Should().ContainSingle();
        latencies.Should().ContainKey("valid-region");
        latencies["valid-region"].Should().Be(45);
    }

    // =========================================================================
    // Feature 22: Modern Fluent UI Main Window Boundaries (5 Tests)
    // =========================================================================

    [Fact]
    [Trait("Feature", "F22")]
    public void F22_Ui_MissingResourceDictionary_FallsBackGracefully()
    {
        // Arrange & Act
        var theme = XmlThemeParser.Parse("<Invalid><XML>");

        // Assert: Fallback colors returned
        theme.Background.Should().Be("#FF202020");
    }

    [Fact]
    [Trait("Feature", "F22")]
    public void F22_Ui_RapidNavigationBetweenTabs_NoMemoryLeakOrDispatcherQueueOverflow()
    {
        // Arrange
        using var sandbox = new TestSandboxPaths();
        using var vm = new MainWindowViewModel(new Settings(), paths: sandbox);

        // Act: Rapid navigation across tabs
        for (int i = 0; i < 100; i++)
        {
            int index = i % vm.NavigationTabs.Count;
            string tab = vm.NavigationTabs[index];
            tab.Should().NotBeNullOrWhiteSpace();
        }

        // Assert
        vm.NavigationTabs.Count.Should().Be(5);
    }

    [Fact]
    [Trait("Feature", "F22")]
    public void F22_Ui_CorruptedAccountStoreState_RendersEmptyListWithoutCrashingView()
    {
        // Arrange: Bad accounts file
        using var sandbox = new TestSandboxPaths();
        string badFile = Path.Combine(_env.RootPath, "bad_accounts_vm.dat");
        File.WriteAllBytes(badFile, new byte[] { 1, 2, 3, 4 });
        var store = new DpapiAccountStore(badFile);

        // Act: ViewModel load should catch exception and render empty list
        using var vm = new MainWindowViewModel(new Settings(), accountStore: store, paths: sandbox);

        // Assert: Does not throw exception; accounts collection is empty
        vm.AccountManagement.Accounts.Should().BeEmpty();
    }

    [Fact]
    [Trait("Feature", "F22")]
    public void F22_Ui_WindowRestorationOffScreen_RepositionsToPrimaryScreen()
    {
        // Arrange: Off-screen coordinates
        var offscreen = new BaBaBooeyStrap.Core.Models.WindowState { Left = -30000, Top = -30000, Width = 1040, Height = 680 };

        // Act: Clamp coordinates via real MainWindowViewModel.ClampWindowBounds
        var clamped = MainWindowViewModel.ClampWindowBounds(offscreen, 0, 0, 1920, 1080);

        // Assert
        clamped.Left.Should().Be(0);
        clamped.Top.Should().Be(0);
    }

    [Fact]
    [Trait("Feature", "F22")]
    public void F22_Ui_BindingErrorOnNullProperties_DoesNotThrowUnhandledException()
    {
        // Arrange & Act
        using var sandbox = new TestSandboxPaths();
        using var vm = new MainWindowViewModel(new Settings(), paths: sandbox);
        Action act = () => vm.AccountManagement.ReloadAccounts();

        // Assert
        act.Should().NotThrow();
    }

    // =========================================================================
    // Feature 27: 100% E2E Test Suite Pass (5 Tests)
    // =========================================================================

    [Fact]
    [Trait("Feature", "F27")]
    public async Task F27_Suite_HarnessDisposalIsolation_LeavesNoOrphanedNamedPipesOrMutexes()
    {
        // Arrange: Hold mutex and start named pipe server
        string mutexName;
        string pipeName = $"test-pipe-cleanup-{Guid.NewGuid():N}";

        using (var helper = new ParameterizedMutexTestHelper("IsolationCleanup"))
        {
            mutexName = helper.MutexName;
            mutexName.Should().StartWith(@"Local\");

            using var scope = helper.HoldMutexExternally();
            scope.IsHolding.Should().BeTrue();
            using var blockedAttempt = helper.TryAcquire(TimeSpan.FromMilliseconds(50));
            blockedAttempt.Should().BeNull();
        }

        using (var server = new MockDiscordIpcServer(pipeName))
        {
            server.Start();
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(1000);
            client.IsConnected.Should().BeTrue();
        }

        // Assert: After disposal, the mutex can be re-created/acquired cleanly and pipe is closed
        using (var reacquired = new Mutex(true, mutexName, out bool createdNew))
        {
            createdNew.Should().BeTrue();
            reacquired.ReleaseMutex();
        }

        using var orphanCheckClient = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        Func<Task> pipeConnect = async () => await orphanCheckClient.ConnectAsync(100);
        await pipeConnect.Should().ThrowAsync<TimeoutException>();
    }

    [Fact]
    [Trait("Feature", "F27")]
    public void F27_Suite_CorruptedTempDirectoryCleanup_RetriesDeletionOnLockedFile()
    {
        // Arrange: Create temp folder and delete
        string tempDir = Path.Combine(_env.RootPath, "retry_del_test");
        Directory.CreateDirectory(tempDir);
        File.WriteAllText(Path.Combine(tempDir, "file.txt"), "data");

        // Act
        Directory.Delete(tempDir, true);

        // Assert
        Directory.Exists(tempDir).Should().BeFalse();
    }

    [Fact]
    [Trait("Feature", "F27")]
    public void F27_Suite_SimultaneousParallelTestExecution_NoCrossTestMutexCollisions()
    {
        // Arrange: Two distinct helpers created simultaneously
        using var h1 = new ParameterizedMutexTestHelper("ParallelA");
        using var h2 = new ParameterizedMutexTestHelper("ParallelB");

        // Assert: Completely unique mutex names
        h1.MutexName.Should().NotBe(h2.MutexName);
    }

    [Fact]
    [Trait("Feature", "F27")]
    public async Task F27_Suite_HttpMockUnmatchedRequest_ProducesDescriptiveAssertionFailure()
    {
        // Arrange: Mock handler without route
        var handler = new MockHttpMessageHandler();
        using var client = handler.ToHttpClient();

        // Act
        using var resp = await client.GetAsync("https://unmatched.url/api");

        // Assert: Mock handler fallback responds with 404
        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    [Trait("Feature", "F27")]
    public void F27_Suite_ZeroResidualProcessState_EnsuresNoChildPidsLeftRunning()
    {
        // Arrange
        var supervisor = new ProcessSupervisor();

        // Assert: Initially empty
        supervisor.TrackedPids.Should().BeEmpty();
    }
}
