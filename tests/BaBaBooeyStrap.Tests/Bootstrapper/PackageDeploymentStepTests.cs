using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using BaBaBooeyStrap.App.Services.Pipeline;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Tests.Mocks;

namespace BaBaBooeyStrap.Tests.Bootstrapper;

public sealed class PackageDeploymentStepTests : IDisposable
{
    private readonly string _tempDir;

    public PackageDeploymentStepTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "BBBS_DeployStepTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch { }
    }

    [Fact]
    public async Task ExecuteAsync_NonEmptyExistingTarget_UsesStagingAndBackupAtomicSwap()
    {
        var paths = new PathProvider(_tempDir);
        const string versionGuid = "version-atomic-swap-1";
        string targetDir = paths.GetVersionDirectory(versionGuid);
        Directory.CreateDirectory(targetDir);
        string oldSentinel = Path.Combine(targetDir, "old_sentinel.txt");
        await File.WriteAllTextAsync(oldSentinel, "previous-install");

        var (handler, _) = CreateCompletePlayerServer("https://setup.rbxcdn.com", versionGuid);
        using var client = handler.ToHttpClient();

        var stateMgr = new JsonManager<State>(paths.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(paths.RobloxStateFile);
        var step = new PackageDeploymentStep(paths, stateMgr, robloxStateMgr, client, Logger.Current);

        var context = new BootstrapPipelineContext(new LaunchSettings(), new Settings(), isStudio: false)
        {
            ResolvedVersionGuid = versionGuid,
            LatestVersion = "0.720.0.1",
            CdnBaseUrl = "https://setup.rbxcdn.com",
            CdnMirrors = ["https://setup.rbxcdn.com"],
            RequiresDownload = true
        };

        await step.ExecuteAsync(context);

        context.FailureReason.Should().BeNull();
        File.Exists(oldSentinel).Should().BeFalse("atomic swap should replace previous directory contents cleanly");
        File.Exists(Path.Combine(targetDir, "RobloxPlayerBeta.exe")).Should().BeTrue();
        File.Exists(Path.Combine(targetDir, "WebView2Loader.dll")).Should().BeTrue();
        File.Exists(Path.Combine(targetDir, "ssl", "cacert.pem")).Should().BeTrue();
        File.Exists(Path.Combine(targetDir, "AppSettings.xml")).Should().BeTrue();
        robloxStateMgr.Prop.Player.VersionGuid.Should().Be(versionGuid);

        // No lingering staging or backup folders
        Directory.GetDirectories(paths.Versions)
            .Should().OnlyContain(d => string.Equals(Path.GetFileName(d), versionGuid, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ExecuteAsync_IncompleteStagingDeployment_PreservesOriginalTargetDirectoryAndCleansStaging()
    {
        var paths = new PathProvider(_tempDir);
        const string versionGuid = "version-rollback-safe";
        string targetDir = paths.GetVersionDirectory(versionGuid);
        Directory.CreateDirectory(targetDir);
        string originalSentinel = Path.Combine(targetDir, "preserve_me.txt");
        await File.WriteAllTextAsync(originalSentinel, "do-not-corrupt");

        // Only RobloxApp.zip (incomplete installation) -> validator rejects stagingDir before touching targetDir
        byte[] appZip = BuildZip(("RobloxPlayerBeta.exe", [0x4D, 0x5A]));
        string md5 = Convert.ToHexString(MD5.HashData(appZip)).ToLowerInvariant();
        string manifest = $"v0\nRobloxApp.zip\n{md5}\n{appZip.Length}\n{appZip.Length}\n";

        var handler = new MockHttpMessageHandler();
        handler.SetupRoute($"https://setup.rbxcdn.com/{versionGuid}-rbxPkgManifest.txt",
            () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(manifest, Encoding.UTF8) });
        handler.SetupRoute($"https://setup.rbxcdn.com/{versionGuid}-RobloxApp.zip",
            () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(appZip) });

        using var client = handler.ToHttpClient();
        var stateMgr = new JsonManager<State>(paths.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(paths.RobloxStateFile);
        var step = new PackageDeploymentStep(paths, stateMgr, robloxStateMgr, client, Logger.Current);

        var context = new BootstrapPipelineContext(new LaunchSettings(), new Settings(), isStudio: false)
        {
            ExistingVersionGuid = "version-previous",
            ResolvedVersionGuid = versionGuid,
            CdnBaseUrl = "https://setup.rbxcdn.com",
            CdnMirrors = ["https://setup.rbxcdn.com"],
            RequiresDownload = true
        };

        await step.ExecuteAsync(context);

        context.FailureReason.Should().NotBeNullOrWhiteSpace();
        File.Exists(originalSentinel).Should().BeTrue();
        File.ReadAllText(originalSentinel).Should().Be("do-not-corrupt");
        Directory.GetDirectories(paths.Versions, "*.staging_*").Should().BeEmpty();
        Directory.GetDirectories(paths.Versions, "*.backup_*").Should().BeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_LockedExistingDirectory_FailsCleanlyWithoutCorruptingTarget()
    {
        var paths = new PathProvider(_tempDir);
        const string versionGuid = "version-locked-swap";
        string targetDir = paths.GetVersionDirectory(versionGuid);
        Directory.CreateDirectory(targetDir);
        string lockedFile = Path.Combine(targetDir, "RobloxPlayerBeta.exe");
        await File.WriteAllBytesAsync(lockedFile, [0x4D, 0x5A, 0x01]);

        var (handler, _) = CreateCompletePlayerServer("https://setup.rbxcdn.com", versionGuid);
        using var client = handler.ToHttpClient();

        var stateMgr = new JsonManager<State>(paths.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(paths.RobloxStateFile);
        var step = new PackageDeploymentStep(paths, stateMgr, robloxStateMgr, client, Logger.Current);

        var context = new BootstrapPipelineContext(new LaunchSettings(), new Settings(), isStudio: false)
        {
            ExistingVersionGuid = versionGuid,
            ResolvedVersionGuid = versionGuid,
            CdnBaseUrl = "https://setup.rbxcdn.com",
            CdnMirrors = ["https://setup.rbxcdn.com"],
            RequiresDownload = true
        };

        // Hold an exclusive handle inside targetDir so Directory.Move(targetDir, backupDir) fails
        using (new FileStream(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await step.ExecuteAsync(context);
        }

        context.FailureReason.Should().Contain("locked");
        File.ReadAllBytes(lockedFile).Should().Equal([0x4D, 0x5A, 0x01]);
        Directory.GetDirectories(paths.Versions, "*.staging_*").Should().BeEmpty();
    }

    [Fact]
    public async Task TestMode_DoesNotMutateVersionsOrRobloxStateOrCleanerFiles()
    {
        var paths = new PathProvider(_tempDir);
        const string versionGuid = "version-testmode-dryrun";

        var (handler, _) = CreateCompletePlayerServer("https://setup.rbxcdn.com", versionGuid);
        using var client = handler.ToHttpClient();

        var stateMgr = new JsonManager<State>(paths.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(paths.RobloxStateFile);
        var deployStep = new PackageDeploymentStep(paths, stateMgr, robloxStateMgr, client, Logger.Current);

        var settings = new Settings
        {
            CleanerOptions = CleanerOptions.OneDay,
            CleanerDirectories = ["BaBaBooeyStrapLogs"]
        };
        Directory.CreateDirectory(paths.Logs);
        string staleLog = Path.Combine(paths.Logs, "old.log");
        await File.WriteAllTextAsync(staleLog, "keep-in-testmode");
        File.SetLastWriteTimeUtc(staleLog, DateTime.UtcNow.AddDays(-10));

        var context = new BootstrapPipelineContext(new LaunchSettings(["-testmode"]), settings, isStudio: false)
        {
            ResolvedVersionGuid = versionGuid,
            LatestVersion = "0.720.0.1",
            CdnBaseUrl = "https://setup.rbxcdn.com",
            CdnMirrors = ["https://setup.rbxcdn.com"],
            RequiresDownload = true
        };

        await deployStep.ExecuteAsync(context);
        context.FailureReason.Should().BeNull();

        var cleanupStep = new PreLaunchCleanupStep(paths, Logger.Current);
        await cleanupStep.ExecuteAsync(context);

        Directory.Exists(paths.GetVersionDirectory(versionGuid)).Should().BeFalse("TestMode must not create Versions/{guid}");
        robloxStateMgr.Prop.Player.VersionGuid.Should().BeEmpty();
        File.Exists(paths.RobloxStateFile).Should().BeFalse();
        File.Exists(staleLog).Should().BeTrue("PreLaunchCleanupStep must skip deletions in TestMode");
    }

    private static (MockHttpMessageHandler Handler, IReadOnlyList<(string Name, byte[] Bytes)> Packages) CreateCompletePlayerServer(
        string cdnBase,
        string versionGuid)
    {
        var pkgs = new List<(string Name, byte[] Bytes)>
        {
            ("RobloxApp.zip", BuildZip(("RobloxPlayerBeta.exe", [0x4D, 0x5A]))),
            ("WebView2.zip", BuildZip(("WebView2Loader.dll", [0x4D, 0x5A]))),
            ("ssl.zip", BuildZip(("cacert.pem", Encoding.UTF8.GetBytes("cert")))),
            ("content-textures3.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok")))),
            ("content-terrain.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok")))),
            ("content-platform-fonts.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok")))),
            ("content-configs.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok")))),
            ("content-fonts.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok")))),
            ("content-sky.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok")))),
            ("content-sounds.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok")))),
            ("content-textures2.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok")))),
            ("extracontent-luapackages.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok")))),
            ("extracontent-translations.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok")))),
            ("shaders.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok"))))
        };

        var manifestSb = new StringBuilder("v0\n");
        var handler = new MockHttpMessageHandler();
        foreach (var (name, bytes) in pkgs)
        {
            string md5 = Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();
            manifestSb.Append(name).Append('\n').Append(md5).Append('\n').Append(bytes.Length).Append('\n').Append(bytes.Length).Append('\n');
            byte[] captured = bytes;
            handler.SetupRoute($"{cdnBase}/{versionGuid}-{name}",
                () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(captured) });
        }

        string manifest = manifestSb.ToString();
        handler.SetupRoute($"{cdnBase}/{versionGuid}-rbxPkgManifest.txt",
            () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(manifest, Encoding.UTF8) });

        return (handler, pkgs);
    }

    private static byte[] BuildZip(params (string EntryName, byte[] Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (entryName, content) in entries)
            {
                var entry = archive.CreateEntry(entryName);
                using var stream = entry.Open();
                stream.Write(content, 0, content.Length);
            }
        }
        return ms.ToArray();
    }
}
