using System.Xml.Linq;
using BaBaBooeyStrap.App.Services.Pipeline;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Bootstrapper.Mods;
using BaBaBooeyStrap.Bootstrapper.Profiles;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier3_CrossFeatureCombinations;

[Trait("Tier", "Tier3")]
[Trait("Requirement", "R3")]
[Trait("Feature", "F07")]
[Trait("Feature", "F08")]
[Trait("Feature", "F09")]
public sealed class ExperienceProfile_With_ModPacksAndFastFlagsTests
{
    [Fact]
    public async Task T3_ExperienceProfile_With_ModsApplicationStep_OverridesModPacksAndSoundPackOverGlobalSettings()
    {
        using var sandbox = new TestSandboxPaths();
        const string versionGuid = "version-t3-exp-packs";
        string versionDir = sandbox.GetVersionDirectory(versionGuid);
        Directory.CreateDirectory(versionDir);

        string packsDir = Path.Combine(sandbox.Base, "ModPacks");
        await WritePackAssetAsync(packsDir, "pack-a", "content/textures/hud.png", [1, 1, 1]);
        await WritePackAssetAsync(packsDir, "pack-b", "content/textures/hud.png", [2, 2, 2]);
        await WritePackAssetAsync(packsDir, "pack-b", "content/fonts/profile.ttf", [0x00, 0x01, 0x00, 0x00]);

        var settings = new Settings
        {
            UseFastFlagManager = false,
            SelectedSoundPack = SoundPackPreset.OldWalk,
            ModPacks = [new ModPackConfig { Id = "pack-a", Priority = 0, Enabled = true }]
        };

        var profile = new ExperienceProfile
        {
            Id = "exp-packs",
            Name = "PackOverride",
            PlaceId = 1818,
            PreferredSoundPack = SoundPackPreset.Empty,
            EnabledModPackIds = ["pack-b"]
        };

        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);
        var step = new ModsApplicationStep(sandbox, robloxStateMgr, Logger.Current);
        var ctx = new BootstrapPipelineContext(new LaunchSettings(), settings, isStudio: false)
        {
            TargetVersionDirectory = versionDir,
            ExperienceProfile = profile
        };

        await step.ExecuteAsync(ctx);
        ctx.FailureReason.Should().BeNull();

        // PackOverlay & versionDir received pack-b + Empty sound pack (all 3 MP3s)
        (await File.ReadAllBytesAsync(Path.Combine(versionDir, "content", "textures", "hud.png"))).Should().Equal([2, 2, 2]);
        File.Exists(Path.Combine(versionDir, "content", "fonts", "profile.ttf")).Should().BeTrue();
        File.Exists(Path.Combine(versionDir, "content", "sounds", "action_jump.mp3")).Should().BeTrue();
        File.Exists(Path.Combine(versionDir, "content", "sounds", "action_footsteps_plastic.mp3")).Should().BeTrue();
        File.Exists(Path.Combine(versionDir, "content", "sounds", "action_get_up.mp3")).Should().BeTrue();

        // Global Settings preferences remain untouched
        settings.SelectedSoundPack.Should().Be(SoundPackPreset.OldWalk);
        settings.ModPacks.Select(p => p.Id).Should().Equal("pack-a");
    }

    [Fact]
    public async Task T3_ExperienceProfile_With_FastFlagsAndModsOverlay_ExcludesClientSettingsFromModManifestWhileScopingOverrides()
    {
        using var sandbox = new TestSandboxPaths();
        const string versionGuid = "version-t3-exp-ff";
        string versionDir = sandbox.GetVersionDirectory(versionGuid);
        Directory.CreateDirectory(versionDir);

        // Baseline flags in Modifications/ClientSettings/ClientAppSettings.json
        var modFlags = new FastFlagManager(sandbox.GetClientSettingsPath());
        modFlags.SetFlag("FFlagDebugGraphicsPreferD3D11", true);
        modFlags.SetFlag("DFIntTaskSchedulerTargetFps", 60);
        modFlags.Save();

        await WritePackAssetAsync(sandbox.Base, "Modifications/content/textures", "custom.png", [9, 8, 7]);

        var settings = new Settings { UseFastFlagManager = true };
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);
        var step = new ModsApplicationStep(sandbox, robloxStateMgr, Logger.Current);

        var ctx = new BootstrapPipelineContext(new LaunchSettings(), settings, isStudio: false)
        {
            TargetVersionDirectory = versionDir
        };
        await step.ExecuteAsync(ctx);
        ctx.FailureReason.Should().BeNull();

        // ClientSettings/ClientAppSettings.json is deployed to versionDir but excluded from ModManifest
        string versionFlagsPath = sandbox.GetClientSettingsPath(versionGuid);
        File.Exists(versionFlagsPath).Should().BeTrue();
        robloxStateMgr.Prop.ModManifest.Should().Contain("content/textures/custom.png");
        robloxStateMgr.Prop.ModManifest.Should().NotContain("ClientSettings/ClientAppSettings.json");

        string baselineJson = await File.ReadAllTextAsync(versionFlagsPath);

        var profile = new ExperienceProfile
        {
            Id = "exp-ff",
            Name = "Boost",
            FastFlagOverrides = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            {
                ["DFIntTaskSchedulerTargetFps"] = 240,
                ["FFlagDebugDisplayFPS"] = true
            }
        };

        var global = new GlobalSettingsManager(sandbox.RobloxGlobalSettings);
        var profileService = new ExperienceProfileService(() => settings, versionFlagsPath, global, sandbox.Base);

        await using (var scope = await profileService.ApplyPreLaunchAsync(profile))
        {
            var active = new FastFlagManager(versionFlagsPath);
            active.Load();
            active.Flags["DFIntTaskSchedulerTargetFps"].Should().Be(240L);
            active.Flags["FFlagDebugDisplayFPS"].Should().Be(true);
            active.Flags["FFlagDebugGraphicsPreferD3D11"].Should().Be(true);
        }

        // Baseline ClientAppSettings.json restored cleanly on disposal
        (await File.ReadAllTextAsync(versionFlagsPath)).Should().Be(baselineJson);
        var restored = new FastFlagManager(versionFlagsPath);
        restored.Load();
        restored.Flags["DFIntTaskSchedulerTargetFps"].Should().Be(60L);
        restored.Flags.Should().NotContainKey("FFlagDebugDisplayFPS");
    }

    [Fact]
    public async Task T3_ExperienceProfile_With_LocaleAndModDomain_EnforcesDomainAndLanguageTogether()
    {
        using var sandbox = new TestSandboxPaths();
        const string versionGuid = "version-t3-locale-domain";
        string versionDir = sandbox.GetVersionDirectory(versionGuid);
        Directory.CreateDirectory(versionDir);

        var settings = new Settings
        {
            UseFastFlagManager = false,
            ForceRobloxLanguage = true,
            Locale = "ja-jp",
            RobloxDomain = "roblox.com",
            ModPacks = [new ModPackConfig { Id = "locale-pack", Priority = 0, Enabled = true }]
        };
        await WritePackAssetAsync(Path.Combine(sandbox.Base, "ModPacks"), "locale-pack", "content/textures/badge.png", [4, 5, 6]);

        var profile = new ExperienceProfile
        {
            Id = "exp-locale",
            Name = "JP Profile",
            PlaceId = 1818,
            FastFlagOverrides = new Dictionary<string, object> { ["FFlagDebugGraphicsPreferD3D11"] = true }
        };

        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);
        var step = new ModsApplicationStep(sandbox, robloxStateMgr, Logger.Current);
        var ctx = new BootstrapPipelineContext(new LaunchSettings(), settings, isStudio: false)
        {
            TargetVersionDirectory = versionDir,
            ExperienceProfile = profile
        };
        await step.ExecuteAsync(ctx);
        ctx.FailureReason.Should().BeNull();

        // AppSettings.xml normalizes bare "roblox.com" to "http://www.roblox.com"
        var appXml = XDocument.Load(Path.Combine(versionDir, "AppSettings.xml"));
        appXml.Root!.Element("BaseUrl")!.Value.Should().Be("http://www.roblox.com");

        // Switch domain to clientsettings.roblox.com and verify update
        settings.RobloxDomain = "clientsettings.roblox.com";
        await step.ExecuteAsync(ctx);
        var updatedXml = XDocument.Load(Path.Combine(versionDir, "AppSettings.xml"));
        updatedXml.Root!.Element("BaseUrl")!.Value.Should().Be("http://clientsettings.roblox.com");

        // Verify PlaceLauncherUriBuilder + RobloxLocaleResolver work with resolved locale and profile
        string? effectiveLocale = RobloxLocaleResolver.ResolveEffectiveLocale(settings);
        effectiveLocale.Should().Be("ja_jp");

        var uriBuilder = PlaceLauncherUriBuilder.Parse(
            "roblox-player:1+launchmode:play+gameinfo:ticket123+placelauncherurl:https%3A%2F%2Fassetgame.roblox.com%2Fgame%2FPlaceLauncher.ashx%3Frequest%3DRequestGame%26placeId%3D1818");
        uriBuilder.RobloxLocale = effectiveLocale!;
        uriBuilder.GameLocale = effectiveLocale!;
        string launchUri = uriBuilder.BuildProtocolUri();
        launchUri.Should().Contain("robloxLocale:ja_jp");
        launchUri.Should().Contain("gameLocale:ja_jp");
    }

    private static async Task WritePackAssetAsync(string rootDir, string subPath, string relPath, byte[] bytes)
    {
        string path = Path.Combine(rootDir, subPath, relPath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, bytes);
    }
}
