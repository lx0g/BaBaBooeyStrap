using BaBaBooeyStrap.Integrations.Cleaner;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier1_FeatureCoverage;

[Trait("Tier", "Tier1")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F19")]
public sealed class Integrations_CleanerTests
{
    [Fact]
    public void F19_Cleaner_TwoWeeksPolicy_DeletesFilesOlderThan14Days()
    {
        // Arrange
        using var sandbox = new TestSandboxPaths();
        DateTime now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        var cleaner = new CacheCleaner(sandbox, utcNowProvider: () => now);

        string oldFile = Path.Combine(sandbox.RobloxLogs, "old_log.log");
        File.WriteAllText(oldFile, "Old content");
        File.SetLastWriteTimeUtc(oldFile, now.AddDays(-20));

        string recentFile = Path.Combine(sandbox.RobloxLogs, "recent_log.log");
        File.WriteAllText(recentFile, "Recent content");
        File.SetLastWriteTimeUtc(recentFile, now.AddDays(-5));

        // Act
        var result = cleaner.ExecuteCleanup(new CleanerPolicy(
            LogAgeThreshold: TimeSpan.FromDays(14),
            MaxTotalSizeBytes: 0,
            CleanLogs: true,
            CleanCrashDumps: false,
            CleanLauncherLogs: false,
            CleanHttpCache: false));

        // Assert
        result.Errors.Should().BeEmpty();
        result.FilesDeleted.Should().Be(1);
        File.Exists(oldFile).Should().BeFalse();
        File.Exists(recentFile).Should().BeTrue();
    }

    [Fact]
    public void F19_Cleaner_DirectoryTargeting_CleansOnlyConfiguredDirectories()
    {
        // Arrange
        using var sandbox = new TestSandboxPaths();
        DateTime now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        var cleaner = new CacheCleaner(sandbox, utcNowProvider: () => now);

        string cleanDir = Path.Combine(sandbox.RootPath, "clean_target_dir");
        string preserveDir = Path.Combine(sandbox.RootPath, "preserve_target_dir");
        Directory.CreateDirectory(cleanDir);
        Directory.CreateDirectory(preserveDir);

        string oldFile1 = Path.Combine(cleanDir, "old1.log");
        File.WriteAllText(oldFile1, "Data");
        File.SetLastWriteTimeUtc(oldFile1, now.AddDays(-30));

        string oldFile2 = Path.Combine(preserveDir, "old2.log");
        File.WriteAllText(oldFile2, "Data");
        File.SetLastWriteTimeUtc(oldFile2, now.AddDays(-30));

        // Act: Only target cleanDir
        var result = cleaner.CleanDirectories(new[] { cleanDir }, sandbox.RootPath, TimeSpan.FromDays(14));

        // Assert
        result.FilesDeleted.Should().Be(1);
        File.Exists(oldFile1).Should().BeFalse();
        File.Exists(oldFile2).Should().BeTrue();
    }

    [Fact]
    public void F19_Cleaner_SafePathValidation_RejectsPathsOutsideDesignatedFolders()
    {
        // Arrange
        using var sandbox = new TestSandboxPaths();
        var cleaner = new CacheCleaner(sandbox);
        string traversalPath = Environment.SystemDirectory;

        // Act
        bool isSafe = PathSafetyValidator.ValidateDirectorySafety(traversalPath, sandbox.RootPath);
        Action act = () => cleaner.CleanDirectories(new[] { traversalPath }, sandbox.RootPath, TimeSpan.FromDays(14));

        // Assert
        isSafe.Should().BeFalse();
        act.Should().Throw<InvalidOperationException>().WithMessage("*Safety violation*");
    }

    [Fact]
    public void F19_Cleaner_LockedFileResilience_SkipsOpenFileWithoutFailing()
    {
        // Arrange
        using var sandbox = new TestSandboxPaths();
        DateTime now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        var cleaner = new CacheCleaner(sandbox, utcNowProvider: () => now);

        string logDir = Path.Combine(sandbox.RootPath, "cleaner_locked_test");
        Directory.CreateDirectory(logDir);

        string lockedFile = Path.Combine(logDir, "locked.log");
        File.WriteAllText(lockedFile, "Locked content");
        File.SetLastWriteTimeUtc(lockedFile, now.AddDays(-30));

        string normalFile = Path.Combine(logDir, "normal.log");
        File.WriteAllText(normalFile, "Normal content");
        File.SetLastWriteTimeUtc(normalFile, now.AddDays(-30));

        // Lock one file exclusively
        using var fs = new FileStream(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        // Act: Cleaner runs and does not crash
        var result = cleaner.CleanDirectories(new[] { logDir }, sandbox.RootPath, TimeSpan.FromDays(14));

        // Assert: Normal file deleted, locked file skipped
        File.Exists(normalFile).Should().BeFalse();
        File.Exists(lockedFile).Should().BeTrue();
        result.FilesDeleted.Should().Be(1);
        result.Errors.Should().ContainSingle(e => e.Contains("locked.log"));
    }

    [Fact]
    public void F19_Cleaner_ReportDeletedCountAndBytes_ReturnsAccurateSummary()
    {
        // Arrange
        using var sandbox = new TestSandboxPaths();
        DateTime now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        var cleaner = new CacheCleaner(sandbox, utcNowProvider: () => now);

        string logDir = Path.Combine(sandbox.RootPath, "cleaner_summary_test");
        Directory.CreateDirectory(logDir);

        byte[] payload1 = new byte[1000];
        byte[] payload2 = new byte[2500];

        string file1 = Path.Combine(logDir, "f1.log");
        string file2 = Path.Combine(logDir, "f2.log");
        File.WriteAllBytes(file1, payload1);
        File.WriteAllBytes(file2, payload2);
        File.SetLastWriteTimeUtc(file1, now.AddDays(-20));
        File.SetLastWriteTimeUtc(file2, now.AddDays(-20));

        // Act
        var result = cleaner.CleanDirectories(new[] { logDir }, sandbox.RootPath, TimeSpan.FromDays(14));

        // Assert
        result.FilesDeleted.Should().Be(2);
        result.BytesFreed.Should().Be(3500);
    }
}
