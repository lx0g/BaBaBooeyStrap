using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Cleaner;
using BaBaBooeyStrap.Integrations.Watcher;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier3_CrossFeatureCombinations;

[Trait("Tier", "Tier3")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F12")]
[Trait("Feature", "F19")]
public sealed class PathsAndLogging_With_CleanerAndWatcherTests
{
    [Fact]
    public void T3_PathProvider_Logger_Cleaner_RotatesAndPurgesExpiredLogsWhilePreservingActiveLog()
    {
        using var sandbox = new TestSandboxPaths();
        DateTime now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        string staleLog = Path.Combine(sandbox.Logs, $"stale_session_{Guid.NewGuid():N}.log");
        string activeLogPath;

        using (var logger = new Logger { MinLevel = LogLevel.Info })
        {
            logger.Initialize(sandbox.Logs);
            activeLogPath = logger.FileLocation!;
            logger.Info("CleanerIntegration", $"Scanning user path: {Path.Combine(Paths.UserProfile, "secret_file.txt")}");
            logger.Flush();

            File.WriteAllText(staleLog, "expired diagnostic log entry");
            File.SetLastWriteTimeUtc(staleLog, now.AddDays(-21));

            var cleaner = new CacheCleaner(sandbox, logger, () => now);
            var cleanResult = cleaner.ExecuteCleanup(new CleanerPolicy(
                LogAgeThreshold: TimeSpan.FromDays(7),
                MaxTotalSizeBytes: 0,
                CleanLogs: false,
                CleanCrashDumps: false,
                CleanLauncherLogs: true,
                CleanHttpCache: false));
            cleanResult.FilesDeleted.Should().BeGreaterThanOrEqualTo(1);

            File.Exists(staleLog).Should().BeFalse();
            File.Exists(activeLogPath).Should().BeTrue();
        }

        using var fs = new FileStream(activeLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(fs, Encoding.UTF8);
        string content = reader.ReadToEnd();
        content.Should().Contain("[CleanerIntegration]");
        content.Should().Contain("%USERPROFILE%");
        content.Should().NotContain(Paths.UserProfile);
    }

    [Fact]
    public async Task T3_PathProvider_Logger_ActivityWatcher_RecordsGameEventsInCanonicalLogsDirectory()
    {
        using var sandbox = new TestSandboxPaths();
        using var logger = new Logger { MinLevel = LogLevel.Info };
        logger.Initialize(sandbox.Logs);

        string liveLogPath = Path.Combine(sandbox.RobloxLogs, $"t3_path_watcher_{Guid.NewGuid():N}.log");
        await using var logFs = new FileStream(liveLogPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        await using var logWriter = new StreamWriter(logFs, Encoding.UTF8) { AutoFlush = true };

        await using var watcher = new ActivityWatcher(logger, new ActivityWatcherOptions
        {
            PollInterval = TimeSpan.FromMilliseconds(15),
            RpcRateLimit = TimeSpan.Zero
        });

        var joinTcs = new TaskCompletionSource<GameJoinEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.GameJoined += (_, e) =>
        {
            logger.Info("ActivityWatcher", $"Joined place {e.PlaceId} job {e.JobId} at {e.ServerIp}");
            logger.Flush();
            joinTcs.TrySetResult(e);
        };

        watcher.StartWatching(liveLogPath);
        logWriter.WriteLine("2026-12-06T12:00:01.000Z,1.000,0,Info [FLog::Output] ! Joining game 'job-log-pair' place 774411 at 128.116.5.9");
        logWriter.WriteLine("2026-12-06T12:00:02.000Z,2.000,0,Info [FLog::Network] serverId: 128.116.5.9|53640");

        await joinTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));

        logger.History.Should().Contain(line => line.Contains("[ActivityWatcher]") && line.Contains("774411") && line.Contains("job-log-pair"));

        using var fs = new FileStream(logger.FileLocation!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(fs, Encoding.UTF8);
        string persistedLog = reader.ReadToEnd();
        persistedLog.Should().Contain("Joined place 774411 job job-log-pair at 128.116.5.9");
    }

    [Fact]
    public void T3_PathProvider_JsonManager_PersistsSettingsAndAppStateAtCanonicalPaths()
    {
        using var sandbox = new TestSandboxPaths();
        var settingsMgr = new JsonManager<Settings>(sandbox.SettingsFile);
        settingsMgr.Prop.BootstrapperTitle = "T3CanonicalPathTest";
        settingsMgr.Save();

        var stateMgr = new JsonManager<AppState>(sandbox.StateFile);
        stateMgr.Prop.VersionGuid = "version-t3-canonical";
        stateMgr.Save();

        var reloadedSettings = new JsonManager<Settings>(sandbox.SettingsFile);
        reloadedSettings.Load();
        var reloadedState = new JsonManager<AppState>(sandbox.StateFile);
        reloadedState.Load();

        reloadedSettings.Prop.BootstrapperTitle.Should().Be("T3CanonicalPathTest");
        reloadedState.Prop.VersionGuid.Should().Be("version-t3-canonical");
    }
}
