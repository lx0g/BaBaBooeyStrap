using BaBaBooeyStrap.Integrations.Cleaner;
using BaBaBooeyStrap.MultiInstance;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier3_CrossFeatureCombinations;

[Trait("Tier", "Tier3")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F19")]
public sealed class Cleaner_With_ActiveSessionTests
{
    [Fact]
    public void T3_Cleaner_ActiveSession_DeletesExpiredLogs_KeepsActiveLogFileIntact()
    {
        using var sandbox = new TestSandboxPaths();
        DateTime now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        var cleaner = new CacheCleaner(sandbox, utcNowProvider: () => now);

        string oldLog = Path.Combine(sandbox.RobloxLogs, $"old_expired_{Guid.NewGuid():N}.log");
        File.WriteAllText(oldLog, "old log content from 14 days ago");
        File.SetLastWriteTimeUtc(oldLog, now.AddDays(-14));

        string activeLog = Path.Combine(sandbox.RobloxLogs, $"active_session_{Guid.NewGuid():N}.log");
        using var activeStream = new FileStream(activeLog, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite);
        byte[] liveBytes = Encoding.UTF8.GetBytes("Active live session streaming data\n");
        activeStream.Write(liveBytes);
        activeStream.Flush();

        var result = cleaner.CleanDirectories(new[] { sandbox.RobloxLogs }, sandbox.Roblox, TimeSpan.FromDays(7));

        File.Exists(oldLog).Should().BeFalse();
        File.Exists(activeLog).Should().BeTrue();
        result.FilesDeleted.Should().BeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public void T3_Cleaner_ActiveSession_RunningRobloxInstances_SafelySkipsLockedLogFiles()
    {
        using var sandbox = new TestSandboxPaths();
        DateTime now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        var cleaner = new CacheCleaner(sandbox, utcNowProvider: () => now);

        string lockedLog = Path.Combine(sandbox.RobloxLogs, $"locked_{Guid.NewGuid():N}.log");
        File.WriteAllText(lockedLog, "locked stale file");
        File.SetLastWriteTimeUtc(lockedLog, now.AddDays(-10));

        using var lockStream = new FileStream(lockedLog, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var result = cleaner.CleanDirectories(new[] { sandbox.RobloxLogs }, sandbox.Roblox, TimeSpan.FromDays(1));

        File.Exists(lockedLog).Should().BeTrue();
        result.Errors.Should().ContainSingle(e => e.Contains("locked_"));
    }

    [Fact]
    public void T3_Cleaner_ActiveSession_SafeRootValidation_PreventsPathTraversalEscape()
    {
        using var sandbox = new TestSandboxPaths();
        var cleaner = new CacheCleaner(sandbox);
        string outsideDir = Path.Combine(Path.GetTempPath(), $"OutsideTarget_{Guid.NewGuid():N}");
        Directory.CreateDirectory(outsideDir);

        try
        {
            Action act = () => cleaner.CleanDirectories(new[] { outsideDir }, sandbox.RootPath, TimeSpan.FromDays(1));
            act.Should().Throw<InvalidOperationException>().WithMessage("*Safety violation*");
        }
        finally
        {
            try { Directory.Delete(outsideDir, true); } catch { }
        }
    }

    [Fact]
    public void T3_Cleaner_ActiveSession_ReclaimsDiskSpace_UpdatesDiagnosticState()
    {
        using var sandbox = new TestSandboxPaths();
        DateTime now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        var cleaner = new CacheCleaner(sandbox, utcNowProvider: () => now);

        byte[] dummyData = new byte[1024];
        for (int i = 0; i < 3; i++)
        {
            string pkgFile = Path.Combine(sandbox.Downloads, $"stale_pkg_{i}_{Guid.NewGuid():N}.zip");
            File.WriteAllBytes(pkgFile, dummyData);
            File.SetLastWriteTimeUtc(pkgFile, now.AddDays(-30));
        }

        var res = cleaner.CleanDirectories(new[] { sandbox.Downloads }, sandbox.Base, TimeSpan.FromDays(1));

        res.FilesDeleted.Should().BeGreaterThanOrEqualTo(3);
        res.BytesFreed.Should().BeGreaterThanOrEqualTo(3072);
    }

    [Fact]
    public async Task T3_Cleaner_ActiveSession_PreemptiveMutexHeld_DoesNotDisruptMultiInstanceController()
    {
        using var sandbox = new TestSandboxPaths();
        using var helper = new ParameterizedMutexTestHelper("T3_Cleaner_Mutex");
        await using var controller = new WindowsMultiInstanceController(helper.MutexName, helper.EventName);
        await controller.EnableAsync();

        controller.GetStatus().OwnsMutex.Should().BeTrue();

        DateTime now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        var cleaner = new CacheCleaner(sandbox, utcNowProvider: () => now);
        string tempFile = Path.Combine(sandbox.TempLogs, "temp_clean.log");
        await File.WriteAllTextAsync(tempFile, "temp log");
        File.SetLastWriteTimeUtc(tempFile, now.AddDays(-5));

        var cleanResult = cleaner.CleanDirectories(new[] { sandbox.TempLogs }, sandbox.Temp, TimeSpan.FromDays(1));

        cleanResult.FilesDeleted.Should().Be(1);
        controller.GetStatus().OwnsMutex.Should().BeTrue();
    }
}
