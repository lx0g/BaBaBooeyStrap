using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using BaBaBooeyStrap.App.Services.Pipeline;
using BaBaBooeyStrap.Bootstrapper.Deployment;
using BaBaBooeyStrap.Bootstrapper.Mods;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Cleaner;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;
using FluentAssertions;
using Xunit;

namespace BaBaBooeyStrap.Tests.Tier4_RealWorldScenarios;

[Trait("Tier", "Tier4")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F04")]
public sealed class Scenario5_CorruptedInstallationAutoRecoveryTests
{
    [Fact]
    public async Task Scenario5_CorruptBinaryDetection_TriggersManifestDownloadAndRepairsExecutable()
    {
        // 1. Arrange Sandbox with Corrupted Binary & Old Logs
        using var sandbox = new TestSandboxPaths();
        string versionDir = sandbox.GetVersionDirectory("version-repair-test");
        Directory.CreateDirectory(versionDir);

        string exePath = Path.Combine(versionDir, "RobloxPlayerBeta.exe");
        File.WriteAllBytes(exePath, new byte[] { 0x00, 0x00 }); // Corrupted PE header

        // Create old logs (>30 days) and active live log
        DateTime now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        string oldLog = Path.Combine(sandbox.RobloxLogs, "old_log_30days.log");
        File.WriteAllText(oldLog, "old log content");
        File.SetLastWriteTimeUtc(oldLog, now.AddDays(-30));

        string activeLogPath = Path.Combine(sandbox.RobloxLogs, "active_session.log");
        await using var activeFs = new FileStream(activeLogPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        await using var activeWriter = new StreamWriter(activeFs, Encoding.UTF8) { AutoFlush = true };
        activeWriter.WriteLine("Active live session data");

        // 2. Detect Corruption (F10)
        byte[] currentExeBytes = File.ReadAllBytes(exePath);
        bool isValidHeader = currentExeBytes.Length >= 4 && currentExeBytes[0] == 0x4D && currentExeBytes[1] == 0x5A;
        isValidHeader.Should().BeFalse(); // Verified corrupt

        // 3. Setup CDN with Healthy Package
        byte[] validExe = new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0xAA, 0xBB, 0xCC };
        var healthyPackages = new Dictionary<string, byte[]>
        {
            ["RobloxApp.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, byte[]>
            {
                ["RobloxPlayerBeta.exe"] = validExe
            })
        };

        var handler = new MockHttpMessageHandler()
            .SetupCdnDeployment("https://setup.rbxcdn.com", "version-repair-test", healthyPackages);
        using var httpClient = handler.ToHttpClient();

        // 4. Auto-Recovery Download & Extraction (F10, F11) — using production 3-line manifest parsing
        var parser = new DeploymentManifestParser();
        var downloader = new PackageDownloader();
        var extractor = new PackageExtractor();

        var manifest = await parser.FetchAndParseAsync("https://setup.rbxcdn.com", "version-repair-test", httpClient);

        var downloaded = await downloader.DownloadPackagesAsync(
            httpClient, "https://setup.rbxcdn.com", "version-repair-test", manifest, sandbox.Downloads);

        foreach (var file in downloaded)
        {
            extractor.ExtractZipFile(file, versionDir);
        }

        // Assert Binary Repaired
        byte[] restoredBytes = File.ReadAllBytes(exePath);
        restoredBytes.Should().BeEquivalentTo(validExe);

        // 5. Diagnostic CacheCleaner Execution with Active Session Protection (F19)
        var cleaner = new CacheCleaner(sandbox, utcNowProvider: () => now);
        var cleanResult = cleaner.CleanDirectories(new[] { sandbox.RobloxLogs }, sandbox.Roblox, TimeSpan.FromDays(7));

        // Assertions
        cleanResult.FilesDeleted.Should().BeGreaterThanOrEqualTo(1);
        File.Exists(oldLog).Should().BeFalse(); // Purged
        File.Exists(activeLogPath).Should().BeTrue(); // Preserved active session!

        // Cleaner safety guard check
        var escapeAction = () => cleaner.CleanDirectories(new[] { @"C:\Windows\System32" }, sandbox.RootPath, TimeSpan.FromDays(7));
        escapeAction.Should().Throw<InvalidOperationException>().WithMessage("*Safety violation*");
    }

    [Fact]
    public async Task Scenario5_CorruptZipPackage_FailsMd5CheckAndReDownloadsHealthyPackage()
    {
        using var env = new MockRobloxEnvironment();
        string versionGuid = "version-md5-repair-test";

        byte[] healthyZipBytes = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string>
        {
            ["RobloxPlayerBeta.exe"] = "valid_decompressed_executable"
        });
        string expectedMd5 = Convert.ToHexString(MD5.HashData(healthyZipBytes)).ToLowerInvariant();

        // Place corrupted zip file in Downloads
        string downloadsDir = Path.Combine(env.BaBaBooeyStrapPath, "Downloads");
        Directory.CreateDirectory(downloadsDir);
        string corruptedZipPath = Path.Combine(downloadsDir, "RobloxApp.zip");
        File.WriteAllBytes(corruptedZipPath, new byte[] { 0xFF, 0xEE, 0xDD, 0xCC }); // Bad archive

        // Checksum verification fails
        var verifier = new PackageVerifier();
        bool corruptValid = verifier.VerifyFileMd5(corruptedZipPath, expectedMd5);
        corruptValid.Should().BeFalse();

        // Setup CDN to serve healthy package
        var healthyPackages = new Dictionary<string, byte[]>
        {
            ["RobloxApp.zip"] = healthyZipBytes
        };
        var handler = new MockHttpMessageHandler()
            .SetupCdnDeployment("https://setup.rbxcdn.com", versionGuid, healthyPackages);
        using var httpClient = handler.ToHttpClient();

        var parser = new DeploymentManifestParser();
        var downloader = new PackageDownloader(verifier);
        var extractor = new PackageExtractor();

        var manifest = await parser.FetchAndParseAsync("https://setup.rbxcdn.com", versionGuid, httpClient);

        // Auto-recovery re-downloads healthy package
        var downloaded = await downloader.DownloadPackagesAsync(
            httpClient, "https://setup.rbxcdn.com", versionGuid, manifest, downloadsDir);

        downloaded.Should().HaveCount(1);
        bool healthyValid = verifier.VerifyFileMd5(downloaded[0], expectedMd5);
        healthyValid.Should().BeTrue();

        // Extraction restores version files
        string versionDir = Path.Combine(env.RobloxVersionsPath, versionGuid);
        extractor.ExtractZipFile(downloaded[0], versionDir);

        File.Exists(Path.Combine(versionDir, "RobloxPlayerBeta.exe")).Should().BeTrue();
    }

    [Fact]
    public void Scenario5_DiagnosticCleaner_PurgesStaleLogsWhilePreservingActiveGameSessionLog()
    {
        using var sandbox = new TestSandboxPaths();
        DateTime now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        var cleaner = new CacheCleaner(sandbox, utcNowProvider: () => now);

        // 1. Create logs with different ages
        string log45d = Path.Combine(sandbox.RobloxLogs, "log_45days.log");
        string log15d = Path.Combine(sandbox.RobloxLogs, "log_15days.log");
        string log2d = Path.Combine(sandbox.RobloxLogs, "log_2days.log");

        File.WriteAllText(log45d, "ancient log data");
        File.SetLastWriteTimeUtc(log45d, now.AddDays(-45));

        File.WriteAllText(log15d, "stale log data");
        File.SetLastWriteTimeUtc(log15d, now.AddDays(-15));

        File.WriteAllText(log2d, "recent log data");
        File.SetLastWriteTimeUtc(log2d, now.AddDays(-2));

        // 2. Open active session log stream (locked with FileShare.ReadWrite, recent write time)
        string activeLogPath = Path.Combine(sandbox.RobloxLogs, "active_game_process.log");
        using var activeFs = new FileStream(activeLogPath, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite);
        using var activeWriter = new StreamWriter(activeFs, Encoding.UTF8) { AutoFlush = true };
        activeWriter.WriteLine("Live streaming telemetry");

        // 3. Execute CacheCleaner with 7-day policy
        var result = cleaner.ExecuteCleanup(new CleanerPolicy(
            LogAgeThreshold: TimeSpan.FromDays(7),
            MaxTotalSizeBytes: 0,
            CleanLogs: true,
            CleanCrashDumps: false,
            CleanLauncherLogs: false,
            CleanHttpCache: false));

        // 4. Assertions
        result.FilesDeleted.Should().Be(2); // 45d and 15d removed
        File.Exists(log45d).Should().BeFalse();
        File.Exists(log15d).Should().BeFalse();
        File.Exists(log2d).Should().BeTrue(); // Recent log kept
        File.Exists(activeLogPath).Should().BeTrue(); // Active session preserved
    }

    [Fact]
    public void Scenario5_CleanerSafetyGuard_RejectsPathsOutsideSandboxRoot()
    {
        using var sandbox = new TestSandboxPaths();
        var cleaner = new CacheCleaner(sandbox);

        // Attempting to clean directory outside sandbox allowedRoot throws
        var cleanOutside = () => cleaner.CleanDirectories(
            new[] { @"C:\Windows\Temp" },
            sandbox.RootPath,
            TimeSpan.FromDays(7));

        cleanOutside.Should().Throw<InvalidOperationException>()
            .WithMessage("*Safety violation*");

        // Directory traversal path attempt
        string traversalPath = Path.Combine(sandbox.RootPath, "..", "EscapeFolder");
        var cleanTraversal = () => cleaner.CleanDirectories(
            new[] { traversalPath },
            sandbox.RootPath,
            TimeSpan.FromDays(7));

        cleanTraversal.Should().Throw<InvalidOperationException>().WithMessage("*Safety violation*");
    }

    [Fact]
    [Trait("Feature", "F10")]
    [Trait("Feature", "F13")]
    public async Task Scenario5_CorruptSessionHistoryAndSettingsGuardState_QuarantinesAndSelfHealsOnRecovery()
    {
        using var sandbox = new TestSandboxPaths();

        // 1. Corrupt GlobalSettingsGuard state file -> RecoverOnStartup quarantines & does not throw
        GlobalSettingsManager.EnsureConfigured(sandbox.RobloxGlobalSettings, defaultFps: 144);
        var settingsManager = new GlobalSettingsManager(sandbox.RobloxGlobalSettings);
        string guardStatePath = Path.Combine(sandbox.Base, "global_settings_guard.json");
        await File.WriteAllTextAsync(guardStatePath, "{corrupt_guard_json");

        using (var guard = new GlobalSettingsGuard(settingsManager, sandbox.Base, () => Array.Empty<int>()))
        {
            guard.RecoverOnStartup();
            guard.IsProtectionActive.Should().BeFalse();
        }

        Directory.GetFiles(sandbox.Base, "global_settings_guard.json.corrupted.*.bak").Should().ContainSingle();

        // 2. Corrupt SessionHistory.json -> GetRecentAsync quarantines once and RecordSessionStartAsync self-heals
        string historyPath = Path.Combine(sandbox.Base, "SessionHistory.json");
        await File.WriteAllTextAsync(historyPath, "{corrupt_history_json");
        var historyStore = new SessionHistoryStore(historyPath);

        (await historyStore.GetRecentAsync(20)).Should().BeEmpty();
        Directory.GetFiles(sandbox.Base, "SessionHistory.json.corrupted.*.bak").Should().ContainSingle();

        await historyStore.RecordSessionStartAsync(new SessionHistoryEntry
        {
            SessionId = "s5-healed-1",
            PlaceId = 1818,
            GameName = "Healed Session",
            StartedAtUtc = DateTimeOffset.UtcNow
        });

        var reloaded = await new SessionHistoryStore(historyPath).GetRecentAsync(20);
        reloaded.Should().ContainSingle(e => e.SessionId == "s5-healed-1" && e.PlaceId == 1818);
    }

    [Fact]
    public async Task Scenario5_PackageDeploymentStep_AtomicStaging_LockedPreserve_And_CachedRepair()
    {
        using var sandbox = new TestSandboxPaths();
        const string versionGuid = "version-s5-atomic-repair";

        var packages = new Dictionary<string, byte[]>
        {
            ["RobloxApp.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, byte[]> { ["RobloxPlayerBeta.exe"] = [0x4D, 0x5A, 0x77] }),
            ["WebView2.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, byte[]> { ["WebView2Loader.dll"] = [0x4D, 0x5A, 0x88] }),
            ["ssl.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["cacert.pem"] = "cert-pem" }),
            ["content-textures3.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" }),
            ["content-terrain.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" }),
            ["content-platform-fonts.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" }),
            ["content-configs.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" }),
            ["content-fonts.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" }),
            ["content-sky.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" }),
            ["content-sounds.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" }),
            ["content-textures2.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" }),
            ["extracontent-luapackages.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" }),
            ["extracontent-translations.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" }),
            ["shaders.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" })
        };

        var manifestSb = new StringBuilder("v0\n");
        var handler = new MockHttpMessageHandler();
        foreach (var (name, bytes) in packages)
        {
            string md5 = Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();
            manifestSb.Append(name).Append('\n').Append(md5).Append('\n').Append(bytes.Length).Append('\n').Append(bytes.Length).Append('\n');
            byte[] captured = bytes;
            handler.WhenGet($"https://setup.rbxcdn.com/{versionGuid}-{name}")
                .RespondWith((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(captured) }));
        }
        handler.WhenGet($"https://setup.rbxcdn.com/{versionGuid}-rbxPkgManifest.txt").RespondWithString(manifestSb.ToString());

        using var httpClient = handler.ToHttpClient();
        var stateMgr = new JsonManager<State>(sandbox.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);
        var deployStep = new PackageDeploymentStep(sandbox, stateMgr, robloxStateMgr, httpClient, Logger.Current);

        // 1. Initial complete deployment
        var initialCtx = new BootstrapPipelineContext(new LaunchSettings(), new Settings(), isStudio: false)
        {
            ResolvedVersionGuid = versionGuid,
            LatestVersion = "0.730.0.1",
            CdnBaseUrl = "https://setup.rbxcdn.com",
            CdnMirrors = ["https://setup.rbxcdn.com"],
            RequiresDownload = true
        };
        await deployStep.ExecuteAsync(initialCtx);
        initialCtx.FailureReason.Should().BeNull();

        string versionDir = sandbox.GetVersionDirectory(versionGuid);
        string exePath = Path.Combine(versionDir, "RobloxPlayerBeta.exe");
        string webViewPath = Path.Combine(versionDir, "WebView2Loader.dll");
        string cacertPath = Path.Combine(versionDir, "ssl", "cacert.pem");

        // 2. Locked target directory preserves original install and cleans staging
        var lockedCtx = new BootstrapPipelineContext(new LaunchSettings(), new Settings(), isStudio: false)
        {
            ExistingVersionGuid = versionGuid,
            ResolvedVersionGuid = versionGuid,
            CdnBaseUrl = "https://setup.rbxcdn.com",
            CdnMirrors = ["https://setup.rbxcdn.com"],
            RequiresDownload = true
        };
        using (new FileStream(exePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await deployStep.ExecuteAsync(lockedCtx);
        }
        lockedCtx.FailureReason.Should().Contain("locked");
        File.ReadAllBytes(exePath).Should().Equal([0x4D, 0x5A, 0x77]);
        Directory.GetDirectories(sandbox.Versions, "*.staging_*").Should().BeEmpty();

        // 3. Delete WebView2Loader.dll & cacert.pem and repair from cached Downloads/{guid} with RequiresDownload=false
        File.Delete(webViewPath);
        File.Delete(cacertPath);

        var repairCtx = new BootstrapPipelineContext(new LaunchSettings(), new Settings(), isStudio: false)
        {
            ExistingVersionGuid = versionGuid,
            ResolvedVersionGuid = versionGuid,
            RequiresDownload = false
        };
        await deployStep.ExecuteAsync(repairCtx);

        repairCtx.FailureReason.Should().BeNull();
        File.Exists(webViewPath).Should().BeTrue();
        File.Exists(cacertPath).Should().BeTrue();
    }

    [Fact]
    [Trait("Feature", "F08")]
    public async Task Scenario5_ModOverlayRootPrefixRecovery_RestoresDeletedCoreAssetFromCachedPackage()
    {
        using var sandbox = new TestSandboxPaths();
        const string versionGuid = "version-s5-modoverlay-root-recovery";
        string versionDir = sandbox.GetVersionDirectory(versionGuid);
        Directory.CreateDirectory(versionDir);

        byte[] origWebViewDll = [0x4D, 0x5A, 0x01, 0x02, 0x03];
        byte[] origLocalePak = Encoding.UTF8.GetBytes("original-en-us-pak");
        byte[] origExe = [0x4D, 0x5A, 0x90, 0x00];

        string downloadsDir = Path.Combine(sandbox.Downloads, versionGuid);
        Directory.CreateDirectory(downloadsDir);
        string webViewZipPath = Path.Combine(downloadsDir, "WebView2.zip");
        await File.WriteAllBytesAsync(webViewZipPath, MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, byte[]>
        {
            ["WebView2Loader.dll"] = origWebViewDll,
            ["locales/en-US.pak"] = origLocalePak
        }));
        string robloxAppZipPath = Path.Combine(downloadsDir, "RobloxApp.zip");
        await File.WriteAllBytesAsync(robloxAppZipPath, MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, byte[]>
        {
            ["RobloxPlayerBeta.exe"] = origExe
        }));

        var extractor = new PackageExtractor();
        extractor.ExtractZipFile(robloxAppZipPath, versionDir);
        extractor.ExtractZipFile(webViewZipPath, versionDir);

        // Shadow WebView2Loader.dll & locales/en-US.pak via Modifications
        string modDll = Path.Combine(sandbox.Modifications, "WebView2Loader.dll");
        string modPak = Path.Combine(sandbox.Modifications, "locales", "en-US.pak");
        Directory.CreateDirectory(Path.GetDirectoryName(modPak)!);
        await File.WriteAllBytesAsync(modDll, [0x99, 0x88, 0x77]);
        await File.WriteAllBytesAsync(modPak, Encoding.UTF8.GetBytes("modded-locale-pak"));

        var engine = new ModOverlayEngine();
        var applyResult = await engine.ApplyModificationsAsync(sandbox.Modifications, versionDir);
        applyResult.Success.Should().BeTrue();
        (await File.ReadAllBytesAsync(Path.Combine(versionDir, "WebView2Loader.dll"))).Should().Equal([0x99, 0x88, 0x77]);
        (await File.ReadAllBytesAsync(Path.Combine(versionDir, "locales", "en-US.pak"))).Should().Equal(Encoding.UTF8.GetBytes("modded-locale-pak"));

        // Remove mods and reconcile using cached package zips in Downloads/{versionGuid}
        File.Delete(modDll);
        File.Delete(modPak);

        async Task<PackageFileRestoreOutcome> RestoreFromCacheAsync(string packageName, string packageRelativeFile)
        {
            string candidateZip = Path.Combine(downloadsDir, packageName);
            if (!File.Exists(candidateZip)) return PackageFileRestoreOutcome.CacheUnavailable;
            string relSubdir = PackageExtractor.PackageDirectoryMap.TryGetValue(packageName, out string? mapped) ? mapped : string.Empty;
            int count = await extractor.ExtractPackageWithCountAsync(candidateZip, versionDir, relSubdir, [packageRelativeFile]);
            return count > 0 ? PackageFileRestoreOutcome.Restored : PackageFileRestoreOutcome.NotInPackage;
        }

        var recoveryResult = await engine.ApplyModificationsAsync(
            sandbox.Modifications,
            versionDir,
            applyResult.ManifestedFiles,
            RestoreFromCacheAsync,
            excludeClientSettings: true);

        recoveryResult.Success.Should().BeTrue();
        recoveryResult.RestoredCount.Should().Be(2);
        (await File.ReadAllBytesAsync(Path.Combine(versionDir, "WebView2Loader.dll"))).Should().Equal(origWebViewDll);
        (await File.ReadAllBytesAsync(Path.Combine(versionDir, "locales", "en-US.pak"))).Should().Equal(origLocalePak);
        (await File.ReadAllBytesAsync(Path.Combine(versionDir, "RobloxPlayerBeta.exe"))).Should().Equal(origExe);
    }
}
