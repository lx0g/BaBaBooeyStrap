using System.Globalization;
using System.Reflection;
using System.Text.Json;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.MultiInstance;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier1_FeatureCoverage;

[Trait("Tier", "Tier1")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F01")]
public sealed class Core_SchemaV2AndLocaleTests
{
    // =========================================================================
    // Feature #1: Version 2.1.10 Metadata, Settings v2, Migration, ProfileTransferService
    // =========================================================================

    [Fact]
    public void F01_AssemblyMetadata_ProductAndVersions_Are217()
    {
        Assembly[] assemblies =
        [
            typeof(Settings).Assembly,
            typeof(FastFlagManager).Assembly,
            typeof(BootstrapperOrchestrator).Assembly
        ];

        foreach (Assembly asm in assemblies)
        {
            asm.GetName().Version.Should().Be(new Version(2, 1, 10, 0), $"assembly {asm.GetName().Name} must report 2.1.10.0");
            string? infoVersion = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            infoVersion.Should().NotBeNullOrWhiteSpace();
            infoVersion!.Should().StartWith("2.1.10");
        }
    }

    [Fact]
    public void F01_SettingsStore_FreshLoad_WritesCleanV2SchemaWithoutLegacyKeys()
    {
        using var sandbox = new TestSandboxPaths();
        var store = new SettingsStore(sandbox.SettingsFile);

        store.CurrentSchemaVersion.Should().Be(2);
        store.Load(alertFailure: false);

        store.Prop.SettingsVersion.Should().Be(Settings.CurrentSettingsVersion);
        store.Prop.ThemePalette.Should().Be(ThemePalette.ObsidianIndigo);
        store.Prop.ThemeMode.Should().Be(ThemeMode.System);
        store.Prop.ChannelChangeMode.Should().Be(ChannelChangeMode.ForceSwitch);
        store.Prop.Companion.Should().NotBeNull();
        store.Prop.ExperienceProfiles.Should().NotBeNull();
        store.Prop.ModPacks.Should().NotBeNull();

        string diskJson = File.ReadAllText(sandbox.SettingsFile);
        using var doc = JsonDocument.Parse(diskJson);
        doc.RootElement.GetProperty("SettingsVersion").GetInt32().Should().Be(2);

        string[] forbiddenLegacyKeys =
        [
            "Theme",
            "SelectedCustomTheme",
            "CheckAppUpdates",
            "UseDisableAppPatch",
            "DistributorType",
            "WebEnvironment",
            "ForceLocalData",
            "StaticDirectory",
            "AllowCookieAccess",
            "EnableAnalytics",
            "RobloxTheme",
            "EnableRobloxBackgroundApp"
        ];

        foreach (string legacyKey in forbiddenLegacyKeys)
        {
            doc.RootElement.TryGetProperty(legacyKey, out _).Should().BeFalse($"legacy key '{legacyKey}' must not be serialized in v2 schema");
        }
    }

    [Fact]
    public void F01_SettingsStore_1xJsonImport_MigratesThemeCustomThemeCheckUpdatesAndChannelMode()
    {
        using var sandbox = new TestSandboxPaths();
        File.WriteAllText(sandbox.SettingsFile, """
            {
              "Theme": "Dark",
              "SelectedCustomTheme": "Midnight",
              "CheckAppUpdates": false,
              "ChannelChangeMode": "Automatic",
              "UseDisableAppPatch": true,
              "DistributorType": "WindowsPlayer",
              "WebEnvironment": "Production",
              "ForceLocalData": true,
              "EnableAnalytics": true
            }
            """);

        var store = new SettingsStore(sandbox.SettingsFile);
        store.Load(alertFailure: false);

        store.Prop.SettingsVersion.Should().Be(Settings.CurrentSettingsVersion);
        store.Prop.ThemeMode.Should().Be(ThemeMode.Dark);
        store.Prop.CustomThemeName.Should().Be("Midnight");
        store.Prop.CheckForAppUpdates.Should().BeFalse();
        store.Prop.ChannelChangeMode.Should().Be(ChannelChangeMode.ForceSwitch);

        store.Save();
        string savedJson = File.ReadAllText(sandbox.SettingsFile);
        using var doc = JsonDocument.Parse(savedJson);
        doc.RootElement.GetProperty("SettingsVersion").GetInt32().Should().Be(2);
        doc.RootElement.TryGetProperty("Theme", out _).Should().BeFalse();
        doc.RootElement.TryGetProperty("SelectedCustomTheme", out _).Should().BeFalse();
        doc.RootElement.TryGetProperty("CheckAppUpdates", out _).Should().BeFalse();
        doc.RootElement.TryGetProperty("UseDisableAppPatch", out _).Should().BeFalse();
    }

    [Fact]
    public void F01_ProfileTransferService_V2ExportAndImport_PreservesRichV2SchemaAndExcludesCredentials()
    {
        using var sandbox = new TestSandboxPaths();
        var accountStore = new DpapiAccountStore(sandbox.AccountsFile);
        accountStore.Upsert(new RobloxAccount
        {
            UserId = 999111,
            Username = "SecretCookieOwner",
            Cookie = "_|WARNING:-SECRET-COOKIE-MUST-NOT-EXPORT|_"
        });

        var joinTargetStore = new JoinTargetStore(sandbox.TargetsFile);
        joinTargetStore.Upsert(new SavedJoinTarget { Id = Guid.NewGuid(), Name = "PublicPlace", TargetInput = "1818", PlaceId = 1818 });
        joinTargetStore.Upsert(new SavedJoinTarget { Id = Guid.NewGuid(), Name = "VipLink", TargetInput = "https://www.roblox.com/games/1818?privateServerLinkCode=secret", PlaceId = 1818 });

        var ffManager = new FastFlagManager(sandbox.GetClientSettingsPath());
        ffManager.SetFlag("DFIntTaskSchedulerTargetFps", 165L);
        ffManager.SetFlag("FFlagDebugDisplayFPS", true);

        var sourceSettings = new Settings
        {
            ThemePalette = ThemePalette.SakuraInk,
            ThemeMode = ThemeMode.Dark,
            ReducedMotion = true,
            BackgroundUpdatesEnabled = true,
            DeveloperMode = true,
            SelectedSoundPack = SoundPackPreset.OldWalk,
            ExperienceProfiles =
            [
                new ExperienceProfile
                {
                    Id = "exp-1",
                    Name = "Competitive",
                    PlaceId = 1818,
                    FastFlagOverrides = new Dictionary<string, object>
                    {
                        ["DFIntLarge"] = 9007199254740993L,
                        ["FNumScale"] = 1.5,
                        ["FFlagFlag"] = true
                    },
                    PreferredSoundPack = SoundPackPreset.OldJump,
                    EnabledModPackIds = ["pack-a"]
                }
            ],
            ModPacks =
            [
                new ModPackConfig { Id = "pack-a", Name = "Pack A", Priority = 1, Enabled = true }
            ],
            Companion = new CompanionSettings
            {
                HudEnabled = true,
                HudCorner = HudCorner.BottomLeft,
                HudOpacity = 0.75,
                AutoMuteBackgroundInstances = true
            }
        };

        string bundlePath = Path.Combine(sandbox.Base, "export_v2.json");
        ProfileTransferService.ExportToFile(bundlePath, sourceSettings, ffManager, joinTargetStore, includePrivateLinks: false);

        string exportedJson = File.ReadAllText(bundlePath);
        exportedJson.Should().NotContain("SECRET-COOKIE-MUST-NOT-EXPORT");
        exportedJson.Should().NotContain("privateServerLinkCode");

        var imported = ProfileTransferService.ImportFromFile(bundlePath);
        imported.SchemaVersion.Should().Be(ProfileBundle.CurrentSchemaVersion);
        imported.AppVersion.Should().Be("2.1.10");
        imported.SavedTargets.Should().ContainSingle(t => t.Name == "PublicPlace");
        imported.Settings.ThemePalette.Should().Be(ThemePalette.SakuraInk);
        imported.Settings.ExperienceProfiles.Should().ContainSingle();
        imported.Settings.ExperienceProfiles[0].FastFlagOverrides["DFIntLarge"].Should().Be(9007199254740993L);
        imported.Settings.ExperienceProfiles[0].FastFlagOverrides["FNumScale"].Should().Be(1.5);

        var targetSettings = new Settings();
        var targetFf = new FastFlagManager(Path.Combine(sandbox.Base, "imported_flags.json"));
        var targetJoinStore = new JoinTargetStore(Path.Combine(sandbox.Base, "imported_targets.json"));
        ProfileTransferService.ApplyImportedProfile(imported, targetSettings, targetFf, targetJoinStore, replaceSavedTargets: true);

        // Deep-copy isolation check
        targetSettings.Companion.HudOpacity = 0.2;
        imported.Settings.Companion.HudOpacity.Should().Be(0.75);
        targetSettings.ExperienceProfiles[0].FastFlagOverrides["DFIntLarge"] = 1L;
        imported.Settings.ExperienceProfiles[0].FastFlagOverrides["DFIntLarge"].Should().Be(9007199254740993L);
    }

    [Fact]
    public void F01_ProfileTransferService_V1BundleImport_MigratesSettingsToV2AndSanitizesDomain()
    {
        using var sandbox = new TestSandboxPaths();
        string v1Path = Path.Combine(sandbox.Base, "v1_bundle.json");
        File.WriteAllText(v1Path, """
            {
              "SchemaVersion": 1,
              "AppVersion": "1.9.0",
              "Settings": {
                "Theme": "Dark",
                "SelectedCustomTheme": "ClassicSlate",
                "CheckAppUpdates": false,
                "ChannelChangeMode": "0",
                "RobloxDomain": "evil.example.com"
              },
              "FastFlags": {
                "DFIntTaskSchedulerTargetFps": 144
              },
              "SavedTargets": []
            }
            """);

        var bundle = ProfileTransferService.ImportFromFile(v1Path);
        bundle.Settings.SettingsVersion.Should().Be(Settings.CurrentSettingsVersion);
        bundle.Settings.ThemeMode.Should().Be(ThemeMode.Dark);
        bundle.Settings.CustomThemeName.Should().Be("ClassicSlate");
        bundle.Settings.CheckForAppUpdates.Should().BeFalse();
        bundle.Settings.ChannelChangeMode.Should().Be(ChannelChangeMode.ForceSwitch);
        bundle.Settings.RobloxDomain.Should().Be("roblox.com");
    }

    // =========================================================================
    // Feature #6: RobloxLocaleResolver (ForceRobloxLanguage + Locale)
    // =========================================================================

    [Fact]
    [Trait("Feature", "F06")]
    public void F06_RobloxLocaleResolver_ForceFalseWithExplicitLocale_ReturnsNormalizedExplicitLocale()
    {
        var settings = new Settings
        {
            ForceRobloxLanguage = false,
            Locale = "zh-TW"
        };

        string? resolved = RobloxLocaleResolver.ResolveEffectiveLocale(settings, CultureInfo.GetCultureInfo("en-US"));
        resolved.Should().Be("zh_tw");
    }

    [Fact]
    [Trait("Feature", "F06")]
    public void F06_RobloxLocaleResolver_ForceTrueWithNilLocale_MapsAppLanguageToRobloxLocale()
    {
        var zhTwSettings = new Settings
        {
            ForceRobloxLanguage = true,
            Locale = "nil",
            Language = AppLanguage.TraditionalChinese
        };
        var enSettings = new Settings
        {
            ForceRobloxLanguage = true,
            Locale = "nil",
            Language = AppLanguage.English
        };

        RobloxLocaleResolver.ResolveEffectiveLocale(zhTwSettings).Should().Be("zh_tw");
        RobloxLocaleResolver.ResolveEffectiveLocale(enSettings).Should().Be("en_us");
    }

    [Fact]
    [Trait("Feature", "F06")]
    public void F06_RobloxLocaleResolver_ForceTrueWithAutoLanguage_MapsSystemCulture()
    {
        var settings = new Settings
        {
            ForceRobloxLanguage = true,
            Locale = "nil",
            Language = AppLanguage.Auto
        };

        RobloxLocaleResolver.ResolveEffectiveLocale(settings, CultureInfo.GetCultureInfo("zh-HK")).Should().Be("zh_tw");
        RobloxLocaleResolver.ResolveEffectiveLocale(settings, CultureInfo.GetCultureInfo("zh-Hant")).Should().Be("zh_tw");
        RobloxLocaleResolver.ResolveEffectiveLocale(settings, CultureInfo.GetCultureInfo("zh-CN")).Should().Be("zh_cn");
        RobloxLocaleResolver.ResolveEffectiveLocale(settings, CultureInfo.GetCultureInfo("zh-Hans")).Should().Be("zh_cn");
        RobloxLocaleResolver.ResolveEffectiveLocale(settings, CultureInfo.GetCultureInfo("ja-JP")).Should().Be("ja_jp");
        RobloxLocaleResolver.ResolveEffectiveLocale(settings, CultureInfo.GetCultureInfo("ko-KR")).Should().Be("ko_kr");
        RobloxLocaleResolver.ResolveEffectiveLocale(settings, CultureInfo.GetCultureInfo("en-US")).Should().Be("en_us");
        RobloxLocaleResolver.ResolveEffectiveLocale(settings, CultureInfo.GetCultureInfo("fr-FR")).Should().Be("en_us");
    }

    [Fact]
    [Trait("Feature", "F06")]
    public void F06_RobloxLocaleResolver_ExplicitLocaleOverridesForceLanguageMapping()
    {
        var settings = new Settings
        {
            ForceRobloxLanguage = true,
            Language = AppLanguage.English,
            Locale = "ja-JP"
        };

        RobloxLocaleResolver.ResolveEffectiveLocale(settings, CultureInfo.GetCultureInfo("en-US")).Should().Be("ja_jp");
    }

    [Fact]
    [Trait("Feature", "F06")]
    public async Task F06_BootstrapperOrchestrator_LaunchPlayer_InjectsResolvedLocaleIntoProtocolUri()
    {
        using var sandbox = new TestSandboxPaths();
        using var mutexHelper = new ParameterizedMutexTestHelper("F06_LocaleLaunch");
        using var multiInstance = new WindowsMultiInstanceController(mutexHelper.MutexName, mutexHelper.EventName);

        var settingsMgr = new SettingsStore(sandbox.SettingsFile);
        settingsMgr.Prop.ForceRobloxLanguage = true;
        settingsMgr.Prop.Language = AppLanguage.TraditionalChinese;
        settingsMgr.Prop.Locale = "nil";
        settingsMgr.Prop.MultiInstanceEnabled = false;
        settingsMgr.Prop.EnableActivityTracking = false;
        settingsMgr.Prop.UseDiscordRichPresence = false;
        settingsMgr.Prop.EnableBetterMatchmaking = false;
        settingsMgr.Save();

        var stateMgr = new JsonManager<State>(sandbox.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);
        var handler = new MockHttpMessageHandler();
        using var httpClient = handler.ToHttpClient();
        using var authService = new RobloxAuthService(httpClient);
        using var orchestrator = new BootstrapperOrchestrator(
            sandbox,
            settingsMgr,
            stateMgr,
            robloxStateMgr,
            multiInstanceController: multiInstance,
            authService: authService,
            logger: Logger.Current,
            pipelineSteps: [],
            httpClient: httpClient);

        const string inputUri =
            "roblox-player:1+launchmode:play+placelauncherurl:https%3A%2F%2Fassetgame.roblox.com%2Fgame%2FPlaceLauncher.ashx%3Frequest%3DRequestGame%26placeId%3D1818";
        var launchSettings = new LaunchSettings([inputUri, "-nolaunch"]);

        var result = await orchestrator.LaunchWithProgressAsync(launchSettings, null, null, skipDeploymentCheck: true);

        result.Success.Should().BeTrue();
        result.LaunchUri.Should().Contain("+robloxLocale:zh_tw");
        result.LaunchUri.Should().Contain("+gameLocale:zh_tw");
        launchSettings.RobloxLaunchArgs.Should().Contain("+robloxLocale:zh_tw+gameLocale:zh_tw");
    }
}
