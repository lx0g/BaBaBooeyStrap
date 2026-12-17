using System.Xml.Linq;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.App.Services.Pipeline;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Bootstrapper.Profiles;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.MultiInstance;
using BaBaBooeyStrap.MultiInstance.Abstractions;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier4_RealWorldScenarios;

[Trait("Tier", "Tier4")]
[Trait("Requirement", "R3")]
[Trait("Feature", "F09")]
public sealed class Scenario7_ExperienceProfilePreLaunchAndRestoreTests
{
    [Fact]
    public async Task Scenario7_PlaceIdAndUniverseIdProfileResolution_OrchestratorAppliesAndRestoresOnLaunch()
    {
        using var sandbox = new TestSandboxPaths();
        const string versionGuid = "version-s7-univ-resolve";
        string versionDir = sandbox.GetVersionDirectory(versionGuid);
        Directory.CreateDirectory(versionDir);
        await File.WriteAllBytesAsync(Path.Combine(versionDir, "RobloxPlayerBeta.exe"), [0x4D, 0x5A, 0x01]);

        // Seed baseline ClientAppSettings.json (both in Modifications for ModsApplicationStep and versionDir) and ReadOnly GlobalBasicSettings_13.xml
        string modFlagsPath = sandbox.GetClientSettingsPath();
        var modBaselineFlags = new FastFlagManager(modFlagsPath);
        modBaselineFlags.SetFlag("DFIntTaskSchedulerTargetFps", 60);
        modBaselineFlags.Save();

        string versionFlagsPath = sandbox.GetClientSettingsPath(versionGuid);
        Directory.CreateDirectory(Path.GetDirectoryName(versionFlagsPath)!);
        var baselineFlags = new FastFlagManager(versionFlagsPath);
        baselineFlags.SetFlag("DFIntTaskSchedulerTargetFps", 60);
        baselineFlags.Save();
        string baselineFlagsContent = await File.ReadAllTextAsync(versionFlagsPath);

        var globalMgr = new GlobalSettingsManager(sandbox.RobloxGlobalSettings);
        globalMgr.EnsureTemplateExists(60);
        globalMgr.FramerateCap = 60;
        globalMgr.Save();
        string baselineXmlContent = await File.ReadAllTextAsync(sandbox.RobloxGlobalSettings);
        File.SetAttributes(sandbox.RobloxGlobalSettings, File.GetAttributes(sandbox.RobloxGlobalSettings) | FileAttributes.ReadOnly);

        // Seed ModPacks: pack-a (global) and pack-b (UniverseId profile override)
        await WritePackFileAsync(sandbox.Base, "pack-a", "content/textures/sky.png", [1, 1, 1]);
        await WritePackFileAsync(sandbox.Base, "pack-b", "content/textures/sky.png", [2, 2, 2]);

        var settingsMgr = new SettingsStore(sandbox.SettingsFile);
        settingsMgr.Prop.MultiInstanceEnabled = false;
        settingsMgr.Prop.UseFastFlagManager = true;
        settingsMgr.Prop.SelectedSoundPack = SoundPackPreset.OldWalk;
        settingsMgr.Prop.ModPacks = [new ModPackConfig { Id = "pack-a", Priority = 0, Enabled = true }];
        settingsMgr.Prop.ActiveDefaultProfileId = "default-profile";
        settingsMgr.Prop.ExperienceProfiles =
        [
            new ExperienceProfile
            {
                Id = "place-specific",
                Name = "Specific Place",
                PlaceId = 1001,
                UniverseId = 500,
                PreferredSoundPack = SoundPackPreset.OldGetUp,
                EnabledModPackIds = ["pack-a"]
            },
            new ExperienceProfile
            {
                Id = "universe-match",
                Name = "Universe Wide",
                PlaceId = null,
                UniverseId = 500,
                PreferredSoundPack = SoundPackPreset.OldJump,
                EnabledModPackIds = ["pack-b"],
                FastFlagOverrides = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
                {
                    ["DFIntTaskSchedulerTargetFps"] = 240,
                    ["FFlagDebugDisplayFPS"] = true
                },
                ClientSettings = new RobloxClientSettingsProfile
                {
                    FramerateCap = 240,
                    MasterVolumePercent = 30
                }
            },
            new ExperienceProfile
            {
                Id = "default-profile",
                Name = "Default Fallback",
                PreferredSoundPack = SoundPackPreset.Empty
            }
        ];
        settingsMgr.Save();

        var stateMgr = new JsonManager<State>(sandbox.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);
        robloxStateMgr.Prop.Player.VersionGuid = versionGuid;
        robloxStateMgr.Save();

        var handler = new MockHttpMessageHandler();
        handler.WhenGet("apis.roblox.com/universes/v1/places/2002/universe")
            .RespondWithJson(new { universeId = 500 });
        handler.WhenGet("games.roblox.com/v1/games?universeIds=500")
            .RespondWithJson(new { data = new[] { new { id = 500, name = "Universe Test Game" } } });
        handler.WhenGet("thumbnails.roblox.com/v1/games/icons")
            .RespondWithJson(new { data = Array.Empty<object>() });

        using var httpClient = handler.ToHttpClient();
        var authService = new RobloxAuthService(httpClient);
        using var orchestrator = new BootstrapperOrchestrator(
            sandbox,
            settingsMgr,
            stateMgr,
            robloxStateMgr,
            multiInstanceController: new StubMultiInstanceController(),
            processSupervisor: new ProcessSupervisor(processName: "Scenario7SandboxPlayer"),
            authService: authService,
            httpClient: httpClient,
            logger: Logger.Current);

        const string launchUri = "roblox-player:1+launchmode:play+gameinfo:ticket_s7+placelauncherurl:https%3A%2F%2Fassetgame.roblox.com%2Fgame%2FPlaceLauncher.ashx%3Frequest%3DRequestGame%26placeId%3D2002";
        var launchSettings = new LaunchSettings([launchUri, "-nolaunch"]);

        var result = await orchestrator.LaunchWithProgressAsync(launchSettings, null, null, skipDeploymentCheck: true);

        result.Success.Should().BeTrue("launch should succeed, but returned {0}", result.ErrorMessage);
        result.ProcessId.Should().BeNull("because -nolaunch must not spawn RobloxPlayerBeta.exe");
        handler.RecordedRequests.Should().Contain(r => r.RequestUri!.AbsoluteUri.Contains("places/2002/universe"));

        // UniverseId-matched profile applied pack-b + OldJump via ModsApplicationStep
        (await File.ReadAllBytesAsync(Path.Combine(versionDir, "content", "textures", "sky.png"))).Should().Equal([2, 2, 2]);
        File.Exists(Path.Combine(versionDir, "content", "sounds", "action_jump.mp3")).Should().BeTrue();
        File.Exists(Path.Combine(versionDir, "content", "sounds", "action_footsteps_plastic.mp3")).Should().BeFalse();

        // AppliedProfileScope restored baseline ClientAppSettings.json + GlobalBasicSettings_13.xml (ReadOnly intact)
        (await File.ReadAllTextAsync(versionFlagsPath)).Should().Be(baselineFlagsContent);
        (await File.ReadAllTextAsync(sandbox.RobloxGlobalSettings)).Should().Be(baselineXmlContent);
        File.GetAttributes(sandbox.RobloxGlobalSettings).Should().HaveFlag(FileAttributes.ReadOnly);
    }

    [Fact]
    public async Task Scenario7_FullPipelineWithProfile_VersionCheckDeployModsAndProfileRollback_EndToEnd()
    {
        using var sandbox = new TestSandboxPaths();
        const string versionGuid = "version-s7-full-pipeline";

        var packages = new Dictionary<string, byte[]>
        {
            ["RobloxApp.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, byte[]> { ["RobloxPlayerBeta.exe"] = [0x4D, 0x5A, 0x55] }),
            ["WebView2.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, byte[]> { ["WebView2Loader.dll"] = [0x4D, 0x5A, 0x66] }),
            ["ssl.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["cacert.pem"] = "cert" }),
            ["content-textures3.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["t.txt"] = "ok" }),
            ["content-terrain.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["t.txt"] = "ok" }),
            ["content-platform-fonts.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["t.txt"] = "ok" }),
            ["content-configs.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["t.txt"] = "ok" }),
            ["content-fonts.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["t.txt"] = "ok" }),
            ["content-sky.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["t.txt"] = "ok" }),
            ["content-sounds.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["t.txt"] = "ok" }),
            ["content-textures2.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["t.txt"] = "ok" }),
            ["extracontent-luapackages.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["t.txt"] = "ok" }),
            ["extracontent-translations.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["t.txt"] = "ok" }),
            ["shaders.zip"] = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, string> { ["t.txt"] = "ok" })
        };

        var manifestSb = new StringBuilder("v0\n");
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("clientsettings.roblox.com/v2/client-version/WindowsPlayer")
            .RespondWithJson(new { version = "0.730.0.2", clientVersionUpload = versionGuid });
        handler.WhenGet("setup.rbxcdn.com/version").RespondWithString(versionGuid);

        foreach (var (name, bytes) in packages)
        {
            string md5 = Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();
            manifestSb.Append(name).Append('\n').Append(md5).Append('\n').Append(bytes.Length).Append('\n').Append(bytes.Length).Append('\n');
            byte[] captured = bytes;
            handler.WhenGet($"setup.rbxcdn.com/{versionGuid}-{name}")
                .RespondWith((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(captured) }));
        }
        handler.WhenGet($"setup.rbxcdn.com/{versionGuid}-rbxPkgManifest.txt").RespondWithString(manifestSb.ToString());

        // Seed baseline global flags in Modifications/ClientSettings & GlobalBasicSettings_13.xml
        var modFlags = new FastFlagManager(sandbox.GetClientSettingsPath());
        modFlags.SetFlag("FFlagBaseline", true);
        modFlags.Save();

        var globalMgr = new GlobalSettingsManager(sandbox.RobloxGlobalSettings);
        globalMgr.EnsureTemplateExists(60);
        globalMgr.FramerateCap = 60;
        globalMgr.Save();
        string baselineXml = await File.ReadAllTextAsync(sandbox.RobloxGlobalSettings);

        await WritePackFileAsync(sandbox.Base, "s7-pack", "content/textures/s7.png", [7, 8, 9]);

        var settingsMgr = new SettingsStore(sandbox.SettingsFile);
        settingsMgr.Prop.MultiInstanceEnabled = false;
        settingsMgr.Prop.CheckForUpdates = true;
        settingsMgr.Prop.UseFastFlagManager = true;
        settingsMgr.Prop.ExperienceProfiles =
        [
            new ExperienceProfile
            {
                Id = "s7-place",
                Name = "S7 Place Profile",
                PlaceId = 445566,
                PreferredSoundPack = SoundPackPreset.Empty,
                EnabledModPackIds = ["s7-pack"],
                FastFlagOverrides = new Dictionary<string, object> { ["DFIntTaskSchedulerTargetFps"] = 180 },
                ClientSettings = new RobloxClientSettingsProfile { FramerateCap = 180 }
            }
        ];
        settingsMgr.Save();

        var stateMgr = new JsonManager<State>(sandbox.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);

        using var httpClient = handler.ToHttpClient();
        using var orchestrator = new BootstrapperOrchestrator(
            sandbox,
            settingsMgr,
            stateMgr,
            robloxStateMgr,
            multiInstanceController: new StubMultiInstanceController(),
            processSupervisor: new ProcessSupervisor(processName: "Scenario7SandboxPlayer"),
            authService: new RobloxAuthService(httpClient),
            httpClient: httpClient,
            logger: Logger.Current);

        const string launchUri = "roblox-player:1+launchmode:play+gameinfo:ticket_full+placelauncherurl:https%3A%2F%2Fassetgame.roblox.com%2Fgame%2FPlaceLauncher.ashx%3Frequest%3DRequestGame%26placeId%3D445566";
        var result = await orchestrator.LaunchWithProgressAsync(new LaunchSettings([launchUri, "-nolaunch"]), null, null, skipDeploymentCheck: false);

        result.Success.Should().BeTrue("launch should succeed, but returned {0}", result.ErrorMessage);
        result.ProcessId.Should().BeNull();

        string versionDir = sandbox.GetVersionDirectory(versionGuid);
        File.Exists(Path.Combine(versionDir, "RobloxPlayerBeta.exe")).Should().BeTrue();
        (await File.ReadAllBytesAsync(Path.Combine(versionDir, "content", "textures", "s7.png"))).Should().Equal([7, 8, 9]);
        File.Exists(Path.Combine(versionDir, "content", "sounds", "action_jump.mp3")).Should().BeTrue();

        // ClientAppSettings.json restored to baseline (FFlagBaseline only) and GlobalBasicSettings_13.xml restored to 60 FPS
        var restoredFlags = new FastFlagManager(sandbox.GetClientSettingsPath(versionGuid));
        restoredFlags.Load();
        restoredFlags.Flags["FFlagBaseline"].Should().Be(true);
        restoredFlags.Flags.Should().NotContainKey("DFIntTaskSchedulerTargetFps");
        (await File.ReadAllTextAsync(sandbox.RobloxGlobalSettings)).Should().Be(baselineXml);
    }

    [Fact]
    public async Task Scenario7_OrphanedProfileCrashJournal_RecoveredAutomaticallyByModsApplicationStep()
    {
        using var sandbox = new TestSandboxPaths();
        const string versionGuid = "version-s7-crash-recover";
        string versionDir = sandbox.GetVersionDirectory(versionGuid);
        Directory.CreateDirectory(versionDir);

        string versionFlagsPath = sandbox.GetClientSettingsPath(versionGuid);
        Directory.CreateDirectory(Path.GetDirectoryName(versionFlagsPath)!);

        byte[] baselineFlags = Encoding.UTF8.GetBytes("{\n  \"DFIntTaskSchedulerTargetFps\": 60\n}");
        await File.WriteAllBytesAsync(versionFlagsPath, Encoding.UTF8.GetBytes("{\n  \"DFIntTaskSchedulerTargetFps\": 360\n}"));

        byte[] baselineXml = Encoding.UTF8.GetBytes("<roblox version=\"4\"><Item class=\"GlobalBasicSettings\"><Properties><int name=\"FramerateCap\">60</int></Properties></Item></roblox>");
        await File.WriteAllBytesAsync(sandbox.RobloxGlobalSettings, Encoding.UTF8.GetBytes("<roblox version=\"4\"><Item class=\"GlobalBasicSettings\"><Properties><int name=\"FramerateCap\">360</int></Properties></Item></roblox>"));

        string flagsHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(versionFlagsPath).ToUpperInvariant())));
        string flagsJournal = Path.Combine(sandbox.Base, $"profile-flags-{flagsHash}.json");
        string globalJournal = Path.Combine(sandbox.Base, "profile-global.json");

        await File.WriteAllTextAsync(flagsJournal, JsonSerializer.Serialize(new { Content = baselineFlags, ReadOnly = false }));
        await File.WriteAllTextAsync(globalJournal, JsonSerializer.Serialize(new { Content = baselineXml, ReadOnly = true }));

        var appSettings = new Settings
        {
            UseFastFlagManager = true // No Modifications/ClientAppSettings.json present, so recovered versionFlagsPath stays intact
        };
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);
        var step = new ModsApplicationStep(sandbox, robloxStateMgr, Logger.Current);
        var ctx = new BootstrapPipelineContext(new LaunchSettings(), appSettings, isStudio: false)
        {
            TargetVersionDirectory = versionDir
        };

        await step.ExecuteAsync(ctx);
        ctx.FailureReason.Should().BeNull();

        File.Exists(flagsJournal).Should().BeFalse();
        File.Exists(globalJournal).Should().BeFalse();
        (await File.ReadAllBytesAsync(versionFlagsPath)).Should().Equal(baselineFlags);
        (await File.ReadAllBytesAsync(sandbox.RobloxGlobalSettings)).Should().Equal(baselineXml);
        File.GetAttributes(sandbox.RobloxGlobalSettings).Should().HaveFlag(FileAttributes.ReadOnly);
    }

    private static async Task WritePackFileAsync(string baseDir, string packId, string relPath, byte[] bytes)
    {
        string path = Path.Combine(baseDir, "ModPacks", packId, relPath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, bytes);
    }

    private sealed class StubMultiInstanceController : IMultiInstanceController
    {
        public MultiInstanceStatus Enable() => new(true, true, false, [], null);
        public MultiInstanceStatus Disable() => new(false, false, false, [], null);
        public MultiInstanceStatus GetStatus() => new(false, false, false, [], null);
        public void Dispose() { }
    }
}
