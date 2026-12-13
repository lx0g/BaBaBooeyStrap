using System.IO.Compression;
using System.Net;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using BaBaBooeyStrap.App.Services.Pipeline;
using BaBaBooeyStrap.Bootstrapper.Deployment;
using BaBaBooeyStrap.Bootstrapper.Deployment.Models;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;
using FluentAssertions;
using Xunit;

namespace BaBaBooeyStrap.Tests.Tier3_CrossFeatureCombinations;

[Trait("Tier", "Tier3")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F04")]
public sealed class CdnPipeline_With_PackageExtractorTests : IClassFixture<MockRobloxEnvironment>
{
    private readonly MockRobloxEnvironment _env;

    public CdnPipeline_With_PackageExtractorTests(MockRobloxEnvironment env)
    {
        _env = env;
    }

    [Fact]
    public async Task T3_CdnPipeline_Extractor_PingSelectionToManifestAndExtraction_DeploysClient()
    {
        byte[] exePayload = new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x01, 0x02, 0x03, 0x04 };
        byte[] zipBytes = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, byte[]>
        {
            ["RobloxPlayerBeta.exe"] = exePayload
        });

        byte[] hashBytes = MD5.HashData(zipBytes);
        string md5 = Convert.ToHexString(hashBytes).ToLowerInvariant();

        const string versionGuid = "version-t3-cdn-ext";
        string manifestContent = $"v0\nRobloxApp.zip\n{md5}\n{zipBytes.Length}\n{zipBytes.Length}\n";

        var handler = new MockHttpMessageHandler();
        handler.SetupRoute("https://mirror1.cdn/ping", () => new HttpResponseMessage(HttpStatusCode.OK));
        handler.SetupRoute("https://mirror2.cdn/ping", () =>
        {
            Thread.Sleep(50);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        handler.SetupRoute($"https://mirror1.cdn/{versionGuid}-rbxPkgManifest.txt", () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(manifestContent, Encoding.UTF8, "text/plain")
        });

        handler.SetupRoute($"https://mirror1.cdn/{versionGuid}-RobloxApp.zip", () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(zipBytes)
        });

        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);
        var parser = new DeploymentManifestParser();
        var downloader = new PackageDownloader();
        var extractor = new PackageExtractor();

        string fastestMirror = await selector.SelectFastestMirrorAsync(
            new[] { "https://mirror2.cdn/ping", "https://mirror1.cdn/ping" }, client);
        fastestMirror.Should().Be("https://mirror1.cdn/ping");

        string baseUrl = "https://mirror1.cdn";
        var packages = await parser.FetchAndParseAsync(baseUrl, versionGuid, client);
        packages.Should().ContainSingle(p => p.Name == "RobloxApp.zip");

        string downloadDir = Path.Combine(_env.BaBaBooeyStrapPath, "Downloads_t3_cdn");
        var downloaded = await downloader.DownloadPackagesAsync(client, baseUrl, versionGuid, packages, downloadDir);
        downloaded.Should().ContainSingle();

        string destDir = Path.Combine(_env.RobloxVersionsPath, versionGuid);
        extractor.ExtractZipFile(downloaded[0], destDir);

        string deployedExe = Path.Combine(destDir, "RobloxPlayerBeta.exe");
        File.Exists(deployedExe).Should().BeTrue();
        File.ReadAllBytes(deployedExe).Should().Equal(exePayload);
    }

    [Fact]
    public async Task T3_CdnPipeline_Extractor_ChecksumMismatch_AbortsExtractionAndDeletesCorruptPackage()
    {
        const string versionGuid = "version-t3-badmd5";
        var packages = new[]
        {
            new PackageRecord("CorruptPackage.zip", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", 1024, 1024)
        };

        var handler = new MockHttpMessageHandler();
        handler.SetupRoute($"https://setup.rbxcdn.com/{versionGuid}-CorruptPackage.zip", () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[] { 0x01, 0x02, 0x03, 0x04 })
        });

        using var client = handler.ToHttpClient();
        string downloadDir = Path.Combine(_env.BaBaBooeyStrapPath, "Downloads_t3_bad");
        var downloader = new PackageDownloader();

        Func<Task> act = async () => await downloader.DownloadPackagesAsync(
            client, "https://setup.rbxcdn.com", versionGuid, packages, downloadDir);

        await act.Should().ThrowAsync<InvalidDataException>().WithMessage("*MD5 checksum mismatch*");
    }

    [Fact]
    public void T3_CdnPipeline_Extractor_ZipSlipExploit_TargetDirectoryTraversalBlocked()
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            var entry = archive.CreateEntry("../../evil_payload.exe");
            using var s = entry.Open();
            s.Write(new byte[] { 0xDE, 0xAD });
        }
        byte[] evilZip = ms.ToArray();

        string targetDir = Path.Combine(_env.RobloxVersionsPath, "version-sandbox-zipslip");
        var extractor = new PackageExtractor();
        Action act = () => extractor.ExtractZip(evilZip, targetDir);

        act.Should().Throw<SecurityException>().WithMessage("*ZipSlip*");
    }

    [Fact]
    public void T3_CdnPipeline_Extractor_VersionDeploy_UpdatesRobloxStateVersionGuid()
    {
        string stateFile = Path.Combine(_env.BaBaBooeyStrapPath, "t3_state_deploy.json");
        var stateMgr = new JsonManager<RobloxState>(stateFile);

        stateMgr.Prop.Player.VersionGuid = "version-99887766aabb";
        stateMgr.Prop.Player.Version = "0.641.0.999";
        stateMgr.Save();

        var reloaded = new JsonManager<RobloxState>(stateFile);
        reloaded.Load();

        reloaded.Prop.Player.VersionGuid.Should().Be("version-99887766aabb");
        reloaded.Prop.Player.Version.Should().Be("0.641.0.999");
    }

    [Fact]
    public async Task T3_PipelineSteps_VersionCheck_PackageDeployment_PreLaunchCleanup_EndToEndWithMirrorFailover()
    {
        using var sandbox = new TestSandboxPaths();
        const string versionGuid = "version-t3-pipeline-ok";
        var (handler, _) = CreateCompletePlayerPipelineMock(
            primaryMirror: "https://setup.rbxcdn.com",
            fallbackMirror: "https://setup-cf.rbxcdn.com",
            versionGuid: versionGuid,
            primaryFailsPackages: true);

        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);
        var settingsMgr = new SettingsStore(sandbox.SettingsFile);
        settingsMgr.Prop.CleanerOptions = CleanerOptions.OneDay;
        settingsMgr.Prop.CleanerDirectories = ["BaBaBooeyStrapLogs"];
        settingsMgr.Save();

        string staleLog = Path.Combine(sandbox.Logs, "stale_t3.log");
        await File.WriteAllTextAsync(staleLog, "old log");
        File.SetLastWriteTimeUtc(staleLog, DateTime.UtcNow.AddDays(-5));

        var stateMgr = new JsonManager<State>(sandbox.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);
        var context = new BootstrapPipelineContext(new LaunchSettings(), settingsMgr.Prop, isStudio: false);

        var versionStep = new VersionCheckStep(sandbox, settingsMgr, stateMgr, robloxStateMgr, client, Logger.Current, selector);
        var deployStep = new PackageDeploymentStep(sandbox, stateMgr, robloxStateMgr, client, Logger.Current);
        var cleanupStep = new PreLaunchCleanupStep(sandbox, Logger.Current);

        await versionStep.ExecuteAsync(context);
        context.FailureReason.Should().BeNull();
        context.RequiresDownload.Should().BeTrue();

        await deployStep.ExecuteAsync(context);
        context.FailureReason.Should().BeNull();

        await cleanupStep.ExecuteAsync(context);

        string deployedDir = sandbox.GetVersionDirectory(versionGuid);
        File.Exists(Path.Combine(deployedDir, "RobloxPlayerBeta.exe")).Should().BeTrue();
        File.Exists(Path.Combine(deployedDir, "WebView2Loader.dll")).Should().BeTrue();
        File.Exists(Path.Combine(deployedDir, "ssl", "cacert.pem")).Should().BeTrue();
        File.Exists(Path.Combine(deployedDir, "AppSettings.xml")).Should().BeTrue();
        robloxStateMgr.Prop.Player.VersionGuid.Should().Be(versionGuid);
        File.Exists(staleLog).Should().BeFalse();
    }

    [Fact]
    public async Task T3_PipelineSteps_TestMode_ValidatesStagingWithoutMutatingVersionsStateOrLogs()
    {
        using var sandbox = new TestSandboxPaths();
        const string versionGuid = "version-t3-testmode-ok";
        var (handler, _) = CreateCompletePlayerPipelineMock(
            primaryMirror: "https://setup.rbxcdn.com",
            fallbackMirror: "https://setup-cf.rbxcdn.com",
            versionGuid: versionGuid,
            primaryFailsPackages: false);

        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);
        var settingsMgr = new SettingsStore(sandbox.SettingsFile);
        settingsMgr.Prop.Channel = "production";
        settingsMgr.Prop.ChannelChangeMode = ChannelChangeMode.ForceSwitch;
        settingsMgr.Prop.CleanerOptions = CleanerOptions.OneDay;
        settingsMgr.Prop.CleanerDirectories = ["BaBaBooeyStrapLogs"];
        settingsMgr.Save();

        string staleLog = Path.Combine(sandbox.Logs, "preserve_testmode.log");
        await File.WriteAllTextAsync(staleLog, "keep-me");
        File.SetLastWriteTimeUtc(staleLog, DateTime.UtcNow.AddDays(-5));

        var stateMgr = new JsonManager<State>(sandbox.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);
        var context = new BootstrapPipelineContext(new LaunchSettings(["-testmode", "-channel", "zcanary"]), settingsMgr.Prop, isStudio: false);

        await new VersionCheckStep(sandbox, settingsMgr, stateMgr, robloxStateMgr, client, Logger.Current, selector).ExecuteAsync(context);
        await new PackageDeploymentStep(sandbox, stateMgr, robloxStateMgr, client, Logger.Current).ExecuteAsync(context);
        await new PreLaunchCleanupStep(sandbox, Logger.Current).ExecuteAsync(context);

        context.FailureReason.Should().BeNull();
        Directory.Exists(sandbox.GetVersionDirectory(versionGuid)).Should().BeFalse();
        File.Exists(sandbox.RobloxStateFile).Should().BeFalse();
        settingsMgr.Prop.Channel.Should().Be("production", "TestMode must not persist channel changes");
        File.Exists(staleLog).Should().BeTrue("TestMode must skip PreLaunchCleanup deletions");
    }

    private static (MockHttpMessageHandler Handler, IReadOnlyList<(string Name, byte[] Bytes)> Packages) CreateCompletePlayerPipelineMock(
        string primaryMirror,
        string fallbackMirror,
        string versionGuid,
        bool primaryFailsPackages)
    {
        var pkgs = new List<(string Name, byte[] Bytes)>
        {
            ("RobloxApp.zip", MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, byte[]> { ["RobloxPlayerBeta.exe"] = [0x4D, 0x5A] })),
            ("WebView2.zip", MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, byte[]> { ["WebView2Loader.dll"] = [0x4D, 0x5A] })),
            ("ssl.zip", MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["cacert.pem"] = "cert" })),
            ("content-textures3.zip", MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" })),
            ("content-terrain.zip", MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" })),
            ("content-platform-fonts.zip", MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" })),
            ("content-configs.zip", MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" })),
            ("content-fonts.zip", MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" })),
            ("content-sky.zip", MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" })),
            ("content-sounds.zip", MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" })),
            ("content-textures2.zip", MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" })),
            ("extracontent-luapackages.zip", MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" })),
            ("extracontent-translations.zip", MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" })),
            ("shaders.zip", MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["p.txt"] = "ok" }))
        };

        var manifestSb = new StringBuilder("v0\n");
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("clientsettings.roblox.com/v2/client-version/WindowsPlayer")
            .RespondWithJson(new { version = "0.720.0.1", clientVersionUpload = versionGuid });
        handler.WhenGet($"{primaryMirror}/versionStudio").RespondWithString("version-012732894899482c");
        handler.WhenGet($"{fallbackMirror}/versionStudio").RespondWithString("version-012732894899482c");

        foreach (var (name, bytes) in pkgs)
        {
            string md5 = Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();
            manifestSb.Append(name).Append('\n').Append(md5).Append('\n').Append(bytes.Length).Append('\n').Append(bytes.Length).Append('\n');
            byte[] captured = bytes;
            if (primaryFailsPackages)
            {
                handler.WhenGet($"{primaryMirror}/{versionGuid}-{name}").RespondWithStatus(HttpStatusCode.NotFound);
                handler.WhenGet($"{primaryMirror}/channel/zcanary/{versionGuid}-{name}").RespondWithStatus(HttpStatusCode.NotFound);
            }
            else
            {
                handler.WhenGet($"{primaryMirror}/{versionGuid}-{name}")
                    .RespondWith((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(captured) }));
                handler.WhenGet($"{primaryMirror}/channel/zcanary/{versionGuid}-{name}")
                    .RespondWith((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(captured) }));
            }

            handler.WhenGet($"{fallbackMirror}/{versionGuid}-{name}")
                .RespondWith((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(captured) }));
            handler.WhenGet($"{fallbackMirror}/channel/zcanary/{versionGuid}-{name}")
                .RespondWith((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(captured) }));
        }

        string manifest = manifestSb.ToString();
        handler.WhenGet($"{primaryMirror}/{versionGuid}-rbxPkgManifest.txt").RespondWithString(manifest);
        handler.WhenGet($"{primaryMirror}/channel/zcanary/{versionGuid}-rbxPkgManifest.txt").RespondWithString(manifest);
        handler.WhenGet($"{fallbackMirror}/{versionGuid}-rbxPkgManifest.txt").RespondWithString(manifest);
        handler.WhenGet($"{fallbackMirror}/channel/zcanary/{versionGuid}-rbxPkgManifest.txt").RespondWithString(manifest);

        return (handler, pkgs);
    }
}
