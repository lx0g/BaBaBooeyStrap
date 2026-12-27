using System.Diagnostics;
using System.Text.Json;
using BaBaBooeyStrap.Core.FastFlags;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Storage;

namespace BaBaBooeyStrap.Tests.Core;

public sealed class SettingsV2AndMigrationTests : IDisposable
{
    private readonly string _tempDir;

    public SettingsV2AndMigrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "BBBS_V2Migration_" + Guid.NewGuid().ToString("N"));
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
    public void Settings_Defaults_AreVersion2WithExpectedSubObjects()
    {
        var settings = new Settings();

        settings.SettingsVersion.Should().Be(2);
        settings.ThemePalette.Should().Be(ThemePalette.ObsidianIndigo);
        settings.ThemeMode.Should().Be(ThemeMode.System);
        settings.ReducedMotion.Should().BeFalse();
        settings.ShowLauncherTrayIcon.Should().BeTrue();
        settings.CheckForAppUpdates.Should().BeTrue();
        settings.ChannelChangeMode.Should().Be(ChannelChangeMode.ForceSwitch);
        settings.SelectedSoundPack.Should().Be(SoundPackPreset.Default);
        settings.ExperienceProfiles.Should().BeEmpty();
        settings.ModPacks.Should().BeEmpty();
        settings.Companion.Should().NotBeNull();
        settings.Companion.HudCorner.Should().Be(HudCorner.TopRight);
        settings.Companion.HudHotkey.Should().Be("Ctrl+Alt+H");
    }

    [Fact]
    public void SettingsStore_MigratesLegacy1xJson_AndRoundTripsCleanV2Json()
    {
        string settingsPath = Path.Combine(_tempDir, "Settings.json");
        string legacyJson = """
            {
              "BootstrapperTitle": "Legacy Strap",
              "Theme": "Dark",
              "SelectedCustomTheme": "NeonSlate",
              "CheckAppUpdates": false,
              "Channel": "zcanary",
              "ChannelChangeMode": "Automatic",
              "UseDisableAppPatch": true,
              "DistributorType": "China",
              "WebEnvironment": "GameTest1",
              "ForceLocalData": true,
              "EnableAnalytics": true
            }
            """;
        File.WriteAllText(settingsPath, legacyJson);

        var store = new SettingsStore(settingsPath);
        store.CurrentSchemaVersion.Should().Be(2);
        store.FileLocation.Should().Be(settingsPath);
        store.Load();

        store.Prop.SettingsVersion.Should().Be(2);
        store.Prop.BootstrapperTitle.Should().Be("Legacy Strap");
        store.Prop.ThemeMode.Should().Be(ThemeMode.Dark);
        store.Prop.CustomThemeName.Should().Be("NeonSlate");
        store.Prop.CheckForAppUpdates.Should().BeFalse();
        store.Prop.ChannelChangeMode.Should().Be(ChannelChangeMode.ForceSwitch);

        // Configure v2 rich properties and save
        store.Prop.ThemePalette = ThemePalette.SakuraInk;
        store.Prop.ReducedMotion = true;
        store.Prop.SelectedSoundPack = SoundPackPreset.OldJump;
        store.Prop.ExperienceProfiles.Add(new ExperienceProfile
        {
            Id = "prof-1",
            Name = "Arsenal Competitive",
            PlaceId = 286090429,
            FastFlagOverrides = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            {
                ["DFIntTaskSchedulerTargetFps"] = 240,
                ["FFlagDebugDisplayFPS"] = true
            },
            PreferredSoundPack = SoundPackPreset.Empty,
            EnabledModPackIds = ["clean-sky", "minimal-hud"],
            CompanionHudEnabled = true
        });
        store.Prop.ModPacks.Add(new ModPackConfig
        {
            Id = "clean-sky",
            Name = "Clean Sky",
            Priority = 1,
            Enabled = true
        });
        store.Prop.Companion.HudEnabled = true;
        store.Prop.Companion.AutoMuteBackgroundInstances = true;
        store.Prop.Companion.ActiveInstancePriority = ProcessPriorityClass.High;
        store.Save();

        string savedJson = File.ReadAllText(settingsPath);
        using var doc = JsonDocument.Parse(savedJson);
        doc.RootElement.TryGetProperty("SettingsVersion", out var verEl).Should().BeTrue();
        verEl.GetInt32().Should().Be(2);
        doc.RootElement.TryGetProperty("ThemeMode", out _).Should().BeTrue();
        doc.RootElement.TryGetProperty("Theme", out _).Should().BeFalse();
        doc.RootElement.TryGetProperty("SelectedCustomTheme", out _).Should().BeFalse();
        doc.RootElement.TryGetProperty("CheckAppUpdates", out _).Should().BeFalse();
        doc.RootElement.TryGetProperty("UseDisableAppPatch", out _).Should().BeFalse();
        doc.RootElement.TryGetProperty("EnableAnalytics", out _).Should().BeFalse();

        // Reload and verify primitive normalization of FastFlagOverrides (no raw JsonElement leaks)
        var reloaded = new SettingsStore(settingsPath);
        reloaded.Load();
        reloaded.Prop.SettingsVersion.Should().Be(2);
        reloaded.Prop.ThemePalette.Should().Be(ThemePalette.SakuraInk);
        reloaded.Prop.ReducedMotion.Should().BeTrue();
        reloaded.Prop.SelectedSoundPack.Should().Be(SoundPackPreset.OldJump);
        reloaded.Prop.ExperienceProfiles.Should().ContainSingle();
        var prof = reloaded.Prop.ExperienceProfiles[0];
        prof.PlaceId.Should().Be(286090429);
        prof.FastFlagOverrides["DFIntTaskSchedulerTargetFps"].Should().Be(240L);
        prof.FastFlagOverrides["FFlagDebugDisplayFPS"].Should().Be(true);
        reloaded.Prop.ModPacks.Should().ContainSingle(m => m.Id == "clean-sky");
        reloaded.Prop.Companion.HudEnabled.Should().BeTrue();
        reloaded.Prop.Companion.AutoMuteBackgroundInstances.Should().BeTrue();
        reloaded.Prop.Companion.ActiveInstancePriority.Should().Be(ProcessPriorityClass.High);
    }

    [Fact]
    public void ProfileTransferService_ImportsSchemaVersion1Bundle_AndExportsSchemaVersion2WithDeepCopyIsolation()
    {
        string v1Path = Path.Combine(_tempDir, "legacy_bundle_v1.json");
        string legacyBundleJson = """
            {
              "SchemaVersion": 1,
              "AppVersion": "1.2.8",
              "Settings": {
                "Theme": "Light",
                "SelectedCustomTheme": "ClassicPaper",
                "CheckAppUpdates": false,
                "ChannelChangeMode": "Automatic",
                "Channel": "znext"
              },
              "FastFlags": {
                "FFlagDebugDisplayFPS": true,
                "DFIntTaskSchedulerTargetFps": 144
              },
              "SavedTargets": []
            }
            """;
        File.WriteAllText(v1Path, legacyBundleJson);

        var importedV1 = ProfileTransferService.ImportFromFile(v1Path);
        importedV1.Settings.SettingsVersion.Should().Be(2);
        importedV1.Settings.ThemeMode.Should().Be(ThemeMode.Light);
        importedV1.Settings.CustomThemeName.Should().Be("ClassicPaper");
        importedV1.Settings.CheckForAppUpdates.Should().BeFalse();
        importedV1.Settings.ChannelChangeMode.Should().Be(ChannelChangeMode.ForceSwitch);
        importedV1.FastFlags["FFlagDebugDisplayFPS"].Should().Be(true);
        importedV1.FastFlags["DFIntTaskSchedulerTargetFps"].Should().Be(144L);

        // Verify v2 export/import and deep copy isolation in CopySettingsProperties
        var sourceSettings = new Settings
        {
            ThemePalette = ThemePalette.EmeraldTerminal,
            ExperienceProfiles =
            [
                new ExperienceProfile
                {
                    Id = "p1",
                    Name = "Test Profile",
                    PlaceId = 1818,
                    FastFlagOverrides = new Dictionary<string, object> { ["FIntTest"] = 42 }
                }
            ],
            ModPacks = [new ModPackConfig { Id = "mp1", Name = "Pack 1", Priority = 1, Enabled = true }],
            Companion = new CompanionSettings { HudEnabled = true, HudCorner = HudCorner.BottomLeft }
        };

        var copyTarget = new Settings();
        ProfileTransferService.CopySettingsProperties(sourceSettings, copyTarget);

        sourceSettings.ExperienceProfiles[0].Name = "Mutated";
        sourceSettings.ExperienceProfiles[0].FastFlagOverrides["FIntTest"] = 999;
        sourceSettings.ModPacks[0].Enabled = false;
        sourceSettings.Companion.HudEnabled = false;

        copyTarget.ExperienceProfiles[0].Name.Should().Be("Test Profile");
        copyTarget.ExperienceProfiles[0].FastFlagOverrides["FIntTest"].Should().Be(42);
        copyTarget.ModPacks[0].Enabled.Should().BeTrue();
        copyTarget.Companion.HudEnabled.Should().BeTrue();
        copyTarget.Companion.HudCorner.Should().Be(HudCorner.BottomLeft);

        string v2Path = Path.Combine(_tempDir, "bundle_v2.json");
        var ffStub = new InMemoryFastFlagManager();
        ffStub.SetFlag("FFlagTest", true);
        var targetStore = new JoinTargetStore(Path.Combine(_tempDir, "targets.json"));
        ProfileTransferService.ExportToFile(v2Path, copyTarget, ffStub, targetStore);

        var importedV2 = ProfileTransferService.ImportFromFile(v2Path);
        importedV2.SchemaVersion.Should().Be(2);
        importedV2.AppVersion.Should().Be("2.1.10");
        importedV2.Settings.ThemePalette.Should().Be(ThemePalette.EmeraldTerminal);
        importedV2.Settings.ExperienceProfiles.Should().ContainSingle(p => p.PlaceId == 1818);
        importedV2.Settings.ModPacks.Should().ContainSingle(m => m.Id == "mp1");
        importedV2.Settings.Companion.HudCorner.Should().Be(HudCorner.BottomLeft);
    }

    [Fact]
    public void ExperienceProfileClone_And_ProfileTransferImport_PreserveInt64And64BitPrecision()
    {
        const long largeInt64 = 9007199254740993L; // 2^53 + 1 (loses precision if coerced to double)

        // 1. ExperienceProfile.Clone() from JsonElement values (both setter-normalized and raw JsonElement entries)
        using var fpsDoc = JsonDocument.Parse("144");
        using var largeDoc = JsonDocument.Parse("9007199254740993");
        using var floatDoc = JsonDocument.Parse("1.5");

        var profile = new ExperienceProfile
        {
            Id = "int64-prof",
            Name = "Int64 Precision"
        };
        profile.FastFlagOverrides["DFIntTargetFps"] = fpsDoc.RootElement.Clone();
        profile.FastFlagOverrides["DFIntLargeInt64"] = largeDoc.RootElement.Clone();
        profile.FastFlagOverrides["FFlagFloatRatio"] = floatDoc.RootElement.Clone();

        var cloned = profile.Clone();
        cloned.FastFlagOverrides["DFIntTargetFps"].Should().BeOfType<long>().And.Be(144L);
        cloned.FastFlagOverrides["DFIntLargeInt64"].Should().BeOfType<long>().And.Be(largeInt64);
        cloned.FastFlagOverrides["FFlagFloatRatio"].Should().BeOfType<double>().And.Be(1.5d);

        // Also verify JSON deserialization -> Clone() path
        string profileJson = """
            {
              "Id": "deser-prof",
              "Name": "Deserialized",
              "FastFlagOverrides": {
                "DFIntTargetFps": 144,
                "DFIntLargeInt64": 9007199254740993,
                "FFlagFloatRatio": 2.25
              }
            }
            """;
        var deserializedProfile = JsonSerializer.Deserialize<ExperienceProfile>(profileJson)!;
        var clonedFromDeserialized = deserializedProfile.Clone();
        clonedFromDeserialized.FastFlagOverrides["DFIntTargetFps"].Should().BeOfType<long>().And.Be(144L);
        clonedFromDeserialized.FastFlagOverrides["DFIntLargeInt64"].Should().BeOfType<long>().And.Be(largeInt64);
        clonedFromDeserialized.FastFlagOverrides["FFlagFloatRatio"].Should().BeOfType<double>().And.Be(2.25d);

        // 2. ProfileTransferService.ImportFromFile() preserves System.Int64 and 64-bit precision
        string bundlePath = Path.Combine(_tempDir, "int64_bundle.json");
        string bundleJson = """
            {
              "SchemaVersion": 2,
              "AppVersion": "2.0.0",
              "Settings": {
                "SettingsVersion": 2,
                "ExperienceProfiles": [
                  {
                    "Id": "exp-1",
                    "Name": "Precision Test",
                    "FastFlagOverrides": {
                      "DFIntTargetFps": 144,
                      "DFIntLargeInt64": 9007199254740993
                    }
                  }
                ]
              },
              "FastFlags": {
                "DFIntTargetFps": 144,
                "DFIntLargeInt64": 9007199254740993,
                "FFlagFloatRatio": 3.5
              },
              "SavedTargets": []
            }
            """;
        File.WriteAllText(bundlePath, bundleJson);

        var imported = ProfileTransferService.ImportFromFile(bundlePath);
        imported.FastFlags["DFIntTargetFps"].Should().BeOfType<long>().And.Be(144L);
        imported.FastFlags["DFIntLargeInt64"].Should().BeOfType<long>().And.Be(largeInt64);
        imported.FastFlags["FFlagFloatRatio"].Should().BeOfType<double>().And.Be(3.5d);

        imported.Settings.ExperienceProfiles.Should().ContainSingle();
        var importedProfile = imported.Settings.ExperienceProfiles[0];
        importedProfile.FastFlagOverrides["DFIntTargetFps"].Should().BeOfType<long>().And.Be(144L);
        importedProfile.FastFlagOverrides["DFIntLargeInt64"].Should().BeOfType<long>().And.Be(largeInt64);
    }

    [Fact]
    public void SettingsStore_MigratesNumericStringLegacyThemeAndChannelChangeMode()
    {
        // "Theme": "2" (Dark), "ChannelChangeMode": "0" (Automatic -> ForceSwitch)
        string darkPath = Path.Combine(_tempDir, "Settings_numeric_dark.json");
        File.WriteAllText(darkPath, """
            {
              "Theme": "2",
              "ChannelChangeMode": "0"
            }
            """);

        var darkStore = new SettingsStore(darkPath);
        darkStore.Load();
        darkStore.Prop.SettingsVersion.Should().Be(2);
        darkStore.Prop.ThemeMode.Should().Be(ThemeMode.Dark);
        darkStore.Prop.ChannelChangeMode.Should().Be(ChannelChangeMode.ForceSwitch);

        // "Theme": "1" (Light), "ChannelChangeMode": "1" (Prompt)
        string lightPath = Path.Combine(_tempDir, "Settings_numeric_light.json");
        File.WriteAllText(lightPath, """
            {
              "Theme": "1",
              "ChannelChangeMode": "1"
            }
            """);

        var lightStore = new SettingsStore(lightPath);
        lightStore.Load();
        lightStore.Prop.SettingsVersion.Should().Be(2);
        lightStore.Prop.ThemeMode.Should().Be(ThemeMode.Light);
        lightStore.Prop.ChannelChangeMode.Should().Be(ChannelChangeMode.Prompt);

        // "Theme": "0" (System), "ChannelChangeMode": "2" (Ignore)
        string systemPath = Path.Combine(_tempDir, "Settings_numeric_system.json");
        File.WriteAllText(systemPath, """
            {
              "Theme": "0",
              "ChannelChangeMode": "2"
            }
            """);

        var systemStore = new SettingsStore(systemPath);
        systemStore.Load();
        systemStore.Prop.SettingsVersion.Should().Be(2);
        systemStore.Prop.ThemeMode.Should().Be(ThemeMode.System);
        systemStore.Prop.ChannelChangeMode.Should().Be(ChannelChangeMode.Ignore);
    }

    private sealed class InMemoryFastFlagManager : IFastFlagManager
    {
        private readonly Dictionary<string, object> _flags = new(StringComparer.OrdinalIgnoreCase);
        public IReadOnlyDictionary<string, object> Flags => _flags;
        public void SetFlag(string name, object value) => _flags[name] = value;
        public bool RemoveFlag(string name) => _flags.Remove(name);
        public void Save() { }
        public void Load() { }
        public string ExportJson() => "{}";
        public void ImportJson(string json) { }
        public void ApplyPreset(string presetName, object value) => _flags[presetName] = value;
    }
}
