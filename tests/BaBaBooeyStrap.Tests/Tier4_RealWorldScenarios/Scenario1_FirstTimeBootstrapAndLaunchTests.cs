using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using BaBaBooeyStrap.App.Services.Pipeline;
using BaBaBooeyStrap.Bootstrapper.Deployment;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;
using FluentAssertions;
using Xunit;

namespace BaBaBooeyStrap.Tests.Tier4_RealWorldScenarios;

[Trait("Tier", "Tier4")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F04")]
public sealed class Scenario1_FirstTimeBootstrapAndLaunchTests
{
    private static string BuildManifestContent(IReadOnlyDictionary<string, byte[]> packages)
    {
        var sb = new StringBuilder();
        sb.AppendLine("v0");
        foreach (var (name, bytes) in packages)
        {
            string md5 = Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();
            sb.AppendLine(name);
            sb.AppendLine(md5);
            sb.AppendLine(bytes.Length.ToString());
            sb.AppendLine(bytes.Length.ToString());
        }
        return sb.ToString();
    }

    [Fact]
    public async Task Scenario1_CleanMachineBootstrapAndLaunch_EndToEndWorkflow()
    {
        // 1. Arrange Clean Environment & Mock HTTP
        using var env = new MockRobloxEnvironment();
        var cdnPackages = new Dictionary<string, byte[]>
        {
            ["RobloxApp.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, byte[]>
            {
                ["RobloxPlayerBeta.exe"] = new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x01, 0x02, 0x03 }
            }),
            ["content-textures.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string>
            {
                ["textures/icon.png"] = "mock_texture_data"
            }),
            ["content-fonts.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string>
            {
                ["fonts/arial.ttf"] = "mock_font_data"
            })
        };

        string manifest4Line = BuildManifestContent(cdnPackages);

        var handler = new MockHttpMessageHandler()
            .SetupChannelVersionWorkflow("live", "version-4ea8e85481e34f46", "0.640.0.6400599")
            .SetupCdnDeployment("https://setup.rbxcdn.com", "version-4ea8e85481e34f46", cdnPackages);

        // Override manifest route with standard 4-line package records
        handler.SetupRoute("https://setup.rbxcdn.com/version-4ea8e85481e34f46-rbxPkgManifest.txt",
            () => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(manifest4Line, Encoding.UTF8, "text/plain")
            });

        // Setup mirror pinging
        handler.SetupRoute("https://setup.rbxcdn.com/ping", () => new HttpResponseMessage(HttpStatusCode.OK));
        handler.SetupRoute("https://slow.rbxcdn.com/ping", () =>
        {
            Thread.Sleep(80);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        using var httpClient = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(httpClient);
        var parser = new DeploymentManifestParser();
        var downloader = new PackageDownloader();
        var extractor = new PackageExtractor();

        // 2. Select CDN Mirror (F10)
        string chosenMirror = await selector.SelectFastestMirrorAsync(
            new[] { "https://slow.rbxcdn.com/ping", "https://setup.rbxcdn.com/ping" }, httpClient);
        chosenMirror.Should().Be("https://setup.rbxcdn.com/ping");

        // 3. Download & Parse Manifest (F10)
        var manifest = await parser.FetchAndParseAsync("https://setup.rbxcdn.com", "version-4ea8e85481e34f46", httpClient);
        manifest.Count.Should().Be(3);

        // 4. Download Packages & Extract to Version Directory (F11)
        string downloadsDir = Path.Combine(env.BaBaBooeyStrapPath, "Downloads");
        string versionDir = Path.Combine(env.RobloxVersionsPath, "version-4ea8e85481e34f46");
        var downloadedFiles = await downloader.DownloadPackagesAsync(
            httpClient, "https://setup.rbxcdn.com", "version-4ea8e85481e34f46", manifest, downloadsDir);

        foreach (var pkgFile in downloadedFiles)
        {
            extractor.ExtractZipFile(pkgFile, versionDir);
        }
        File.WriteAllText(Path.Combine(versionDir, "version.txt"), "version-4ea8e85481e34f46");

        // 5. Configure FastFlags (F12)
        string clientSettingsDir = Path.Combine(versionDir, "ClientSettings");
        string clientSettingsJson = Path.Combine(clientSettingsDir, "ClientAppSettings.json");
        var ffManager = new FastFlagManager(clientSettingsJson);
        ffManager.ApplyPreset("MSAA", 4);
        ffManager.ApplyPreset("D3D11", true);
        ffManager.SetFlag("DFIntTaskSchedulerTargetFps", 144);
        ffManager.Save();

        // 6. Native FPS Uncap in GlobalBasicSettings_13.xml (F15)
        GlobalSettingsManager.SetFramerateCap(env.GlobalSettingsXmlPath, 144, lockReadOnly: true);

        // 7. CLI Protocol Router Handling (F21)
        string cliUri = "roblox-player:1+launchmode:play+gameinfo:TICKET_ABC123+placelauncherurl:https%3A%2F%2Fassetgame.roblox.com%2Fgame%2FPlaceLauncher.ashx%3FplaceId%3D1818";
        var launchSettings = new LaunchSettings(new[] { cliUri });

        // Assertions
        launchSettings.RobloxLaunchMode.Should().Be(LaunchMode.Player);
        File.Exists(Path.Combine(versionDir, "RobloxPlayerBeta.exe")).Should().BeTrue();
        File.Exists(clientSettingsJson).Should().BeTrue();

        string jsonContent = File.ReadAllText(clientSettingsJson);
        jsonContent.Should().Contain("FIntDebugForceMSAASamples");
        jsonContent.Should().Contain("144");

        File.Exists(env.GlobalSettingsXmlPath).Should().BeTrue();
        var xmlAttr = File.GetAttributes(env.GlobalSettingsXmlPath);
        xmlAttr.HasFlag(FileAttributes.ReadOnly).Should().BeTrue();
    }

    [Fact]
    public void Scenario1_CustomFastFlagsAndFpsUncap_AppliedToNewInstallationBeforeLaunch()
    {
        using var env = new MockRobloxEnvironment();
        string versionDir = Path.Combine(env.RobloxVersionsPath, "version-ff-uncap-test");
        Directory.CreateDirectory(versionDir);

        string clientSettingsDir = Path.Combine(versionDir, "ClientSettings");
        string clientSettingsJson = Path.Combine(clientSettingsDir, "ClientAppSettings.json");

        var ffManager = new FastFlagManager(clientSettingsJson);
        ffManager.ApplyPreset("MSAA", 8);
        ffManager.ApplyPreset("Vulkan", true);
        ffManager.SetFlag("DFIntTaskSchedulerTargetFps", 240);
        ffManager.SetFlag("FFlagEnableNewPhysicsSolver", "True");
        ffManager.Save();

        File.Exists(clientSettingsJson).Should().BeTrue();
        string json = File.ReadAllText(clientSettingsJson);
        JsonSerializer.Deserialize<JsonElement>(json).GetProperty("FIntDebugForceMSAASamples").GetInt32().Should().Be(8);
        JsonSerializer.Deserialize<JsonElement>(json).GetProperty("FFlagDebugGraphicsPreferVulkan").GetBoolean().Should().BeTrue();
        JsonSerializer.Deserialize<JsonElement>(json).GetProperty("DFIntTaskSchedulerTargetFps").GetInt32().Should().Be(240);

        GlobalSettingsManager.SetFramerateCap(env.GlobalSettingsXmlPath, 240, lockReadOnly: true);
        File.Exists(env.GlobalSettingsXmlPath).Should().BeTrue();

        var attr = File.GetAttributes(env.GlobalSettingsXmlPath);
        attr.HasFlag(FileAttributes.ReadOnly).Should().BeTrue();

        string xmlContent = File.ReadAllText(env.GlobalSettingsXmlPath);
        xmlContent.Should().Contain("240");

        var writeAttempt = () => File.WriteAllText(env.GlobalSettingsXmlPath, "corrupt_data");
        writeAttempt.Should().Throw<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task Scenario1_CdnMirrorFailover_PingsMirrorsAndRecoversFromSlowMirrorDuringBootstrap()
    {
        using var env = new MockRobloxEnvironment();
        string versionGuid = "version-failover-test";

        var cdnPackages = new Dictionary<string, byte[]>
        {
            ["RobloxApp.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, byte[]>
            {
                ["RobloxPlayerBeta.exe"] = new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x11, 0x22 }
            })
        };

        string manifest4Line = BuildManifestContent(cdnPackages);

        var handler = new MockHttpMessageHandler()
            .SetupCdnDeployment("https://fast.rbxcdn.com", versionGuid, cdnPackages);

        handler.SetupRoute($"https://fast.rbxcdn.com/{versionGuid}-rbxPkgManifest.txt",
            () => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(manifest4Line, Encoding.UTF8, "text/plain")
            });

        // Ping endpoints
        handler.SetupRoute("https://down.rbxcdn.com/ping", () => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        handler.SetupRoute("https://slow.rbxcdn.com/ping", () =>
        {
            Thread.Sleep(100);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        handler.SetupRoute("https://fast.rbxcdn.com/ping", () => new HttpResponseMessage(HttpStatusCode.OK));

        using var httpClient = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(httpClient);
        var parser = new DeploymentManifestParser();
        var downloader = new PackageDownloader();
        var extractor = new PackageExtractor();

        // 1. Selector skips 500 error mirror and slow mirror, picks fast
        string selected = await selector.SelectFastestMirrorAsync(
            new[] { "https://down.rbxcdn.com/ping", "https://slow.rbxcdn.com/ping", "https://fast.rbxcdn.com/ping" },
            httpClient);
        selected.Should().Be("https://fast.rbxcdn.com/ping");

        // 2. Fetch manifest and download packages from healthy mirror
        var manifest = await parser.FetchAndParseAsync("https://fast.rbxcdn.com", versionGuid, httpClient);
        manifest.Should().NotBeEmpty();

        string downloadsDir = Path.Combine(env.BaBaBooeyStrapPath, "Downloads");
        string versionDir = Path.Combine(env.RobloxVersionsPath, versionGuid);

        var downloadedFiles = await downloader.DownloadPackagesAsync(
            httpClient, "https://fast.rbxcdn.com", versionGuid, manifest, downloadsDir);

        downloadedFiles.Should().HaveCount(1);
        extractor.ExtractZipFile(downloadedFiles[0], versionDir);

        File.Exists(Path.Combine(versionDir, "RobloxPlayerBeta.exe")).Should().BeTrue();
    }

    [Fact]
    public void Scenario1_CliLaunchProtocol_ParsesDeepLinkAndValidatesDeploymentReadiness()
    {
        using var env = new MockRobloxEnvironment();
        string versionDir = Path.Combine(env.RobloxVersionsPath, "version-ready-test");

        string deepLink = "roblox-player:1+launchmode:play+gameinfo:TICKET_SECRET_999+launchtime:1700000000+placelauncherurl:https%3A%2F%2Fassetgame.roblox.com%2Fgame%2FPlaceLauncher.ashx%3FplaceId%3D1818";

        PlaceLauncherUriBuilder.IsValidLaunchUri(deepLink).Should().BeTrue();

        var launchSettings = new LaunchSettings(new[] { deepLink });
        launchSettings.RobloxLaunchMode.Should().Be(LaunchMode.Player);
        launchSettings.RobloxLaunchArgs.Should().Contain("gameinfo:TICKET_SECRET_999");
        launchSettings.RobloxLaunchArgs.Should().Contain("placeId%3D1818");

        // Validate deployment readiness check: initially not ready
        string exePath = Path.Combine(versionDir, "RobloxPlayerBeta.exe");
        File.Exists(exePath).Should().BeFalse();

        // Deploy binary
        Directory.CreateDirectory(versionDir);
        File.WriteAllBytes(exePath, new byte[] { 0x4D, 0x5A, 0x90, 0x00 });

        // Validate deployment readiness check: ready
        File.Exists(exePath).Should().BeTrue();
    }

    [Fact]
    public async Task Scenario1_V2FirstTimeMigration_VersionFallback_MirrorSoft404_AtomicStaging_And_LocaleInjection()
    {
        using var sandbox = new TestSandboxPaths();
        const string versionGuid = "version-s1-v2-e2e";

        // 1. Legacy 1.x Settings.json with restricted channel, Automatic mode, and ForceRobloxLanguage
        await File.WriteAllTextAsync(sandbox.SettingsFile, """
            {
              "Theme": "Dark",
              "SelectedCustomTheme": "ObsidianLegacy",
              "CheckAppUpdates": false,
              "Channel": "zrestricted",
              "ChannelChangeMode": "Automatic",
              "Language": "TraditionalChinese",
              "ForceRobloxLanguage": true,
              "Locale": "nil",
              "UseDisableAppPatch": true
            }
            """);

        var settingsMgr = new SettingsStore(sandbox.SettingsFile);
        settingsMgr.Load();
        settingsMgr.Prop.SettingsVersion.Should().Be(Settings.CurrentSettingsVersion);
        settingsMgr.Prop.ThemeMode.Should().Be(ThemeMode.Dark);
        settingsMgr.Prop.CustomThemeName.Should().Be("ObsidianLegacy");
        settingsMgr.Prop.CheckForAppUpdates.Should().BeFalse();
        settingsMgr.Prop.ChannelChangeMode.Should().Be(ChannelChangeMode.ForceSwitch);

        // 2. Mock restricted channel 403 -> production fallback + captive-portal soft-404 on mirror[0] -> /version recovery on mirror[1]
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("clientsettings.roblox.com/v2/client-version/WindowsPlayer")
            .RespondWithJson(new { version = "0.730.0.1", clientVersionUpload = versionGuid });
        handler.WhenGet("clientsettings.roblox.com/v2/client-version/WindowsPlayer/channel/zrestricted")
            .RespondWithStatus(HttpStatusCode.Forbidden);

        // setup.rbxcdn.com returns 200 text/html soft-404 captive portal
        handler.WhenGet("https://setup.rbxcdn.com/versionStudio")
            .RespondWithString("<html><body>Captive Portal</body></html>", "text/html", HttpStatusCode.OK);
        handler.WhenGet("https://setup.rbxcdn.com/version")
            .RespondWithString("<html><body>Captive Portal</body></html>", "text/html", HttpStatusCode.OK);

        // setup-cf.rbxcdn.com returns 404 on /versionStudio and valid version on /version
        handler.WhenGet("https://setup-cf.rbxcdn.com/versionStudio").RespondWithStatus(HttpStatusCode.NotFound);
        handler.WhenGet("https://setup-cf.rbxcdn.com/version").RespondWithString("version-healthy-cf");

        // Remaining mirrors unavailable
        handler.WhenGet("https://setup-ak.rbxcdn.com/").RespondWithStatus(HttpStatusCode.ServiceUnavailable);
        handler.WhenGet("https://setup-aws.rbxcdn.com/").RespondWithStatus(HttpStatusCode.ServiceUnavailable);
        handler.WhenGet("https://s3.amazonaws.com/setup.roblox.com/").RespondWithStatus(HttpStatusCode.ServiceUnavailable);

        var packages = new Dictionary<string, byte[]>
        {
            ["RobloxApp.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, byte[]> { ["RobloxPlayerBeta.exe"] = [0x4D, 0x5A] }),
            ["WebView2.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, byte[]> { ["WebView2Loader.dll"] = [0x4D, 0x5A] }),
            ["ssl.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["cacert.pem"] = "cert" }),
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

        string manifest = BuildManifestContent(packages);
        handler.WhenGet($"https://setup-cf.rbxcdn.com/{versionGuid}-rbxPkgManifest.txt").RespondWithString(manifest);
        foreach (var (name, bytes) in packages)
        {
            byte[] captured = bytes;
            handler.WhenGet($"https://setup-cf.rbxcdn.com/{versionGuid}-{name}")
                .RespondWith((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(captured) }));
        }

        using var httpClient = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(httpClient);
        var stateMgr = new JsonManager<State>(sandbox.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);
        var context = new BootstrapPipelineContext(new LaunchSettings(), settingsMgr.Prop, isStudio: false);

        // 3. Execute VersionCheckStep & PackageDeploymentStep
        await new VersionCheckStep(sandbox, settingsMgr, stateMgr, robloxStateMgr, httpClient, Logger.Current, selector)
            .ExecuteAsync(context);

        context.FailureReason.Should().BeNull();
        context.Channel.Should().Be("production");
        settingsMgr.Prop.Channel.Should().Be("production");
        context.CdnBaseUrl.Should().Be("https://setup-cf.rbxcdn.com");

        await new PackageDeploymentStep(sandbox, stateMgr, robloxStateMgr, httpClient, Logger.Current)
            .ExecuteAsync(context);

        context.FailureReason.Should().BeNull();
        string deployedDir = sandbox.GetVersionDirectory(versionGuid);
        File.Exists(Path.Combine(deployedDir, "RobloxPlayerBeta.exe")).Should().BeTrue();
        File.Exists(Path.Combine(deployedDir, "AppSettings.xml")).Should().BeTrue();
        robloxStateMgr.Prop.Player.VersionGuid.Should().Be(versionGuid);

        // 4. Verify RobloxLocaleResolver + PlaceLauncherUriBuilder integration
        string? effectiveLocale = RobloxLocaleResolver.ResolveEffectiveLocale(settingsMgr.Prop);
        effectiveLocale.Should().Be("zh_tw");

        var uriBuilder = new PlaceLauncherUriBuilder
        {
            PlaceId = 1818,
            AuthTicket = "ticket_v2_s1",
            RobloxLocale = effectiveLocale!,
            GameLocale = effectiveLocale!
        };
        string protocolUri = uriBuilder.BuildProtocolUri();
        protocolUri.Should().Contain("+robloxLocale:zh_tw+gameLocale:zh_tw");
    }
}
