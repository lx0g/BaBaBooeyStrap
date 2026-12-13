using System.Diagnostics;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.Launch;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Companion;
using BaBaBooeyStrap.Integrations.Watcher;
using BaBaBooeyStrap.Integrations.Window;
using BaBaBooeyStrap.MultiInstance;

namespace BaBaBooeyStrap.Tests.Integrations;

public sealed class CompanionServicesTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("companion-test-").FullName;

    [Fact]
    public async Task IndependentStoresPreserveConcurrentSessionsAndOriginalEndTime()
    {
        var file = Path.Combine(_directory, "history.json");
        var start = DateTimeOffset.UtcNow;
        var entries = Enumerable.Range(0, 15).Select(i => new SessionHistoryEntry
            { PlaceId = 100 + i, StartedAtUtc = start.AddMinutes(i) }).ToArray();
        await Task.WhenAll(entries.Select(e => new SessionHistoryStore(file).RecordSessionStartAsync(e)));
        var store = new SessionHistoryStore(file);
        await store.RecordSessionEndAsync(entries[14].SessionId, start.AddHours(1));
        await store.RecordSessionStartAsync(entries[14]);
        await store.RecordSessionEndAsync(entries[14].SessionId, start.AddHours(2));
        var all = await store.GetRecentAsync();
        Assert.Equal(15, all.Count);
        Assert.Equal(114, all[0].PlaceId);
        Assert.Equal(start.AddHours(1), all[0].EndedAtUtc);
    }

    private sealed class Clock : TimeProvider
    {
        public TimeSpan Elapsed { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Elapsed.Ticks;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.Add(Elapsed);
    }

    [Fact]
    public void StopwatchAndCountdownPauseResumeAndExpireUsingElapsedTime()
    {
        var clock = new Clock();
        var timers = new SessionTimerService(clock, _directory);
        var sw = timers.StartStopwatch("Route");
        var cd = timers.StartCountdown("Break", TimeSpan.FromSeconds(20));
        clock.Elapsed += TimeSpan.FromSeconds(5);
        Assert.True(timers.PauseTimer(sw.TimerId));
        clock.Elapsed += TimeSpan.FromSeconds(10);
        Assert.Equal(TimeSpan.FromSeconds(5), timers.GetTimers()[0].Remaining);
        Assert.True(timers.ResumeTimer(sw.TimerId));
        clock.Elapsed += TimeSpan.FromSeconds(8);
        Assert.Equal(TimeSpan.FromSeconds(13), timers.GetTimers()[0].Remaining);
        Assert.False(timers.GetTimers()[1].IsRunning);
        Assert.False(timers.ResumeTimer(cd.TimerId));
        Assert.True(timers.ResetTimer(cd.TimerId));
        Assert.Equal(cd.Duration, timers.GetTimers()[1].Remaining);
        timers.SetPlaceNote(123, "Save point");
        Assert.Equal("Save point", new SessionTimerService(notesDirectory: _directory).GetPlaceNote(123));
    }

    [Fact]
    public async Task QueuedLaunchWaitsAndCancelledRequestDoesNotExecute()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int count = 0;
        var coordinator = new LaunchCoordinator(async (_, ct) =>
        {
            if (Interlocked.Increment(ref count) == 1)
            {
                entered.SetResult();
                await release.Task.WaitAsync(ct);
            }
            return new(true, null, null, null);
        });
        var first = coordinator.LaunchAsync(new());
        await entered.Task;
        var second = coordinator.LaunchAsync(new());
        using var cancel = new CancellationTokenSource();
        var third = coordinator.LaunchAsync(new(), cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => third);
        Assert.Equal(1, count);
        release.SetResult();
        Assert.False((await first).WasQueued);
        Assert.True((await second).WasQueued);
        Assert.Equal(2, count);
    }

    [Fact]
    public async Task ConcurrentWatchersClaimTheirOwnPlayerLogsAndReleaseThemOnStop()
    {
        using var first = CreateWatcher(123);
        using var second = CreateWatcher(456);
        first.StartWatching(_directory);
        second.StartWatching(_directory);
        var a = Path.Combine(_directory, "Player_pid123_last.log");
        var b = Path.Combine(_directory, "Player_pid456_last.log");
        await File.WriteAllTextAsync(b, "");
        await File.WriteAllTextAsync(a, "");
        async Task WaitForLogAsync(ActivityWatcher watcher, string file)
        {
            var sw = Stopwatch.StartNew();
            while (watcher.CurrentLogFilePath != file && sw.Elapsed < TimeSpan.FromSeconds(4)) await Task.Delay(20);
            Assert.Equal(file, watcher.CurrentLogFilePath);
        }
        await Task.WhenAll(WaitForLogAsync(first, a), WaitForLogAsync(second, b));
        first.StopWatching();
        using var replacement = CreateWatcher(123);
        replacement.StartWatching(_directory);
        await WaitForLogAsync(replacement, a);
    }

    private static ActivityWatcher CreateWatcher(int pid) => new(options: new ActivityWatcherOptions
    {
        ProcessId = pid, LockToFirstSelectedLogFile = true, PollInterval = TimeSpan.FromMilliseconds(20)
    });

    [Theory]
    [InlineData("", false)]
    [InlineData("   \r\n", false)]
    [InlineData("null", false)]
    [InlineData("[null]", false)]
    [InlineData("{corrupt", true)]
    [InlineData("{}", true)]
    [InlineData("123", true)]
    [InlineData("\"str\"", true)]
    public async Task SessionHistoryStore_EmptyNullOrCorruptJson_RecoversCleanlyAndAllowsSubsequentWrites(
        string initialPayload,
        bool expectsBackupFile)
    {
        string caseDir = Path.Combine(_directory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(caseDir);
        string file = Path.Combine(caseDir, "SessionHistory.json");
        await File.WriteAllTextAsync(file, initialPayload);

        var store = new SessionHistoryStore(file);
        var recent = await store.GetRecentAsync(50);
        recent.Should().BeEmpty();

        string[] backupFiles = Directory.GetFiles(caseDir, "SessionHistory.json.corrupted.*.bak");
        if (expectsBackupFile)
        {
            backupFiles.Should().HaveCount(1);
            File.Exists(file).Should().BeFalse("corrupt file should be moved aside once");
        }
        else
        {
            backupFiles.Should().BeEmpty();
        }

        // Subsequent GetRecentAsync must not create duplicate backups
        (await store.GetRecentAsync(50)).Should().BeEmpty();
        Directory.GetFiles(caseDir, "SessionHistory.json.corrupted.*.bak")
            .Should().HaveCount(expectsBackupFile ? 1 : 0);

        // Subsequent RecordSessionStartAsync self-heals the file cleanly
        var entry = new SessionHistoryEntry
        {
            SessionId = "recovered-session-1",
            PlaceId = 1818,
            GameName = "Recovered Place",
            StartedAtUtc = DateTimeOffset.UtcNow
        };
        await store.RecordSessionStartAsync(entry);

        var reloaded = await new SessionHistoryStore(file).GetRecentAsync(50);
        reloaded.Should().ContainSingle(e => e.SessionId == "recovered-session-1" && e.PlaceId == 1818);
    }

    [Fact]
    public async Task SessionHistoryStore_RecordSessionStartDirectlyOnCorruptJson_RecoversAndPersistsEntry()
    {
        string file = Path.Combine(_directory, "direct-corrupt-write.json");
        await File.WriteAllTextAsync(file, "{corrupt");

        var store = new SessionHistoryStore(file);
        var entry = new SessionHistoryEntry
        {
            SessionId = "direct-heal-1",
            PlaceId = 4242,
            StartedAtUtc = DateTimeOffset.UtcNow
        };

        await store.RecordSessionStartAsync(entry);

        var recent = await store.GetRecentAsync(10);
        recent.Should().ContainSingle(e => e.SessionId == "direct-heal-1" && e.PlaceId == 4242);
        Directory.GetFiles(_directory, "direct-corrupt-write.json.corrupted.*.bak").Should().HaveCount(1);
    }

    [Fact]
    public async Task CompanionHudStateService_RefreshOnceAsync_SurvivesCorruptSessionHistoryAndThrowingStore()
    {
        string file = Path.Combine(_directory, "hud-corrupt-history.json");
        await File.WriteAllTextAsync(file, "{corrupt");

        var clock = new Clock();
        var activeInstance = new RunningRobloxInstance(
            ProcessId: 7777,
            WindowHandle: 0x7777,
            SlotIndex: 1,
            AccountId: null,
            UserId: 1001,
            Username: "PlayerOne",
            DisplayName: "PlayerOne",
            Notes: null,
            IsExternal: false,
            IsMinimized: false,
            IsFocused: true,
            MonitorDeviceName: "DISPLAY1",
            MonitorIndex: 0,
            StartedAtUtc: clock.GetUtcNow());

        await using var hudWithCorruptFile = new CompanionHudStateService(
            new StubInstanceTracker(activeInstance),
            new SessionHistoryStore(file),
            new SessionTimerService(clock, _directory),
            new NoopAudioController(),
            new NoopErgonomicsService(),
            () => new CompanionSettings { HudEnabled = true, AutoMuteBackgroundInstances = false },
            clock: clock);

        await hudWithCorruptFile.RefreshOnceAsync();
        hudWithCorruptFile.CurrentSnapshot.AccountSlot.Should().Be(activeInstance.ShortLabel);
        hudWithCorruptFile.CurrentSnapshot.PlaceId.Should().BeNull();

        await using var hudWithThrowingStore = new CompanionHudStateService(
            new StubInstanceTracker(activeInstance),
            new ThrowingHistoryStore(),
            new SessionTimerService(clock, _directory),
            new NoopAudioController(),
            new NoopErgonomicsService(),
            () => new CompanionSettings { HudEnabled = true, AutoMuteBackgroundInstances = false },
            clock: clock);

        await hudWithThrowingStore.RefreshOnceAsync();
        hudWithThrowingStore.CurrentSnapshot.AccountSlot.Should().Be(activeInstance.ShortLabel);
        hudWithThrowingStore.CurrentSnapshot.PlaceId.Should().BeNull();
    }

    private sealed class StubInstanceTracker(RunningRobloxInstance active) : IRunningInstanceTracker
    {
        public event EventHandler<IReadOnlyList<RunningRobloxInstance>>? InstancesChanged { add { } remove { } }
        public event EventHandler<RunningRobloxInstance?>? FocusedInstanceChanged { add { } remove { } }
        public IReadOnlyList<RunningRobloxInstance> GetRunningInstances() => [active];
        public RunningRobloxInstance? GetFocusedInstance() => active;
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

    private sealed class NoopErgonomicsService : IProcessErgonomicsService
    {
        public Task ApplyProcessProfileAsync(int pid, ProcessPriorityClass priority, bool ecoQoS, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class ThrowingHistoryStore : ISessionHistoryStore
    {
        public Task RecordSessionStartAsync(SessionHistoryEntry entry, CancellationToken ct = default) => Task.CompletedTask;
        public Task RecordSessionEndAsync(string sessionId, DateTimeOffset endUtc, CancellationToken ct = default) => Task.CompletedTask;
        public Task RecordServerStartAsync(string sessionId, DateTimeOffset serverStart, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SessionHistoryEntry>> GetRecentAsync(int limit = 50, CancellationToken ct = default) =>
            throw new InvalidOperationException("Simulated history read failure");
    }

    public void Dispose() => Directory.Delete(_directory, true);
}
