using System.Xml.Linq;
using System.Xml.XPath;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Bootstrapper.Profiles;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;
using FluentAssertions;
using Xunit;

namespace BaBaBooeyStrap.Tests.Tier3_CrossFeatureCombinations;

[Trait("Tier", "Tier3")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F07")]
[Trait("Feature", "F09")]
public sealed class GlobalSettings_With_FastFlagsTests : IClassFixture<MockRobloxEnvironment>
{
    private readonly MockRobloxEnvironment _env;

    public GlobalSettings_With_FastFlagsTests(MockRobloxEnvironment env)
    {
        _env = env;
    }

    [Fact]
    public void T3_GlobalSettings_FastFlags_NativeFpsUncap_SynchronizesWithTaskSchedulerTargetFps()
    {
        _env.CreateSampleGlobalBasicSettingsXml(fpsCap: 60);

        string ffPath = Path.Combine(_env.RobloxVersionsPath, "t3_ff_sync", "ClientSettings", "ClientAppSettings.json");
        var ffm = new FastFlagManager(ffPath);

        GlobalSettingsManager.SetFramerateCap(_env.GlobalSettingsXmlPath, 144, lockReadOnly: false);
        ffm.SetFlag("DFIntTaskSchedulerTargetFps", 144);
        ffm.Save();

        var doc = XDocument.Load(_env.GlobalSettingsXmlPath);
        var capElem = doc.XPathSelectElement("//int[@name='FramerateCap']");
        capElem.Should().NotBeNull();
        capElem!.Value.Should().Be("144");

        ffm.Load();
        ffm.Flags["DFIntTaskSchedulerTargetFps"].ToString().Should().Be("144");
    }

    [Fact]
    public void T3_GlobalSettings_FastFlags_ReadOnlyXmlLock_FastFlagManagerStillSavesIndependently()
    {
        _env.CreateSampleGlobalBasicSettingsXml(fpsCap: 60);
        GlobalSettingsManager.SetFramerateCap(_env.GlobalSettingsXmlPath, 240, lockReadOnly: true);

        File.GetAttributes(_env.GlobalSettingsXmlPath).HasFlag(FileAttributes.ReadOnly).Should().BeTrue();

        string ffPath = Path.Combine(_env.RobloxVersionsPath, "t3_ff_readonly", "ClientSettings", "ClientAppSettings.json");
        var ffm = new FastFlagManager(ffPath);

        Action saveAct = () =>
        {
            ffm.SetFlag("FFlagDebugGraphicsPreferD3D11", "True");
            ffm.Save();
        };

        saveAct.Should().NotThrow();
        File.GetAttributes(_env.GlobalSettingsXmlPath).HasFlag(FileAttributes.ReadOnly).Should().BeTrue();
        using var doc = JsonDocument.Parse(File.ReadAllText(ffPath));
        doc.RootElement.GetProperty("FFlagDebugGraphicsPreferD3D11").ValueKind.Should().Be(JsonValueKind.True);
    }

    [Fact]
    public void T3_GlobalSettings_FastFlags_CorruptedXmlRecreation_PreservesFastFlagIntegrity()
    {
        _env.CreateSampleGlobalBasicSettingsXml(fpsCap: 60);

        string ffPath = Path.Combine(_env.RobloxVersionsPath, "t3_ff_corrupt", "ClientSettings", "ClientAppSettings.json");
        var ffm = new FastFlagManager(ffPath);
        ffm.SetFlag("FFlagTestPersist", "True");
        ffm.Save();

        if (File.GetAttributes(_env.GlobalSettingsXmlPath).HasFlag(FileAttributes.ReadOnly))
        {
            File.SetAttributes(_env.GlobalSettingsXmlPath, FileAttributes.Normal);
        }
        File.WriteAllText(_env.GlobalSettingsXmlPath, "<<<NOT_VALID_XML>>>");

        GlobalSettingsManager.SetFramerateCap(_env.GlobalSettingsXmlPath, 165);

        var doc = XDocument.Load(_env.GlobalSettingsXmlPath);
        doc.XPathSelectElement("//int[@name='FramerateCap']")!.Value.Should().Be("165");

        string? xmlDir = Path.GetDirectoryName(_env.GlobalSettingsXmlPath);
        var backups = Directory.GetFiles(xmlDir!, "*.bak");
        backups.Length.Should().BeGreaterThanOrEqualTo(1);

        ffm.Load();
        ffm.Flags["FFlagTestPersist"].Should().Be(true);
        using var jsonDoc = JsonDocument.Parse(File.ReadAllText(ffPath));
        jsonDoc.RootElement.GetProperty("FFlagTestPersist").ValueKind.Should().Be(JsonValueKind.True);
    }

    [Fact]
    public async Task T3_GlobalSettings_With_ExperienceProfileAndFastFlags_AppliesAndRestoresReadOnlyXmlAndFlags()
    {
        using var sandbox = new TestSandboxPaths();
        string flagsPath = sandbox.GetClientSettingsPath("version-t3-profile");
        Directory.CreateDirectory(Path.GetDirectoryName(flagsPath)!);

        var baselineFlags = new FastFlagManager(flagsPath);
        baselineFlags.SetFlag("FFlagDebugGraphicsPreferD3D11", true);
        baselineFlags.SetFlag("DFIntTaskSchedulerTargetFps", 60);
        baselineFlags.Save();
        File.SetAttributes(flagsPath, File.GetAttributes(flagsPath) | FileAttributes.ReadOnly);

        var global = new GlobalSettingsManager(sandbox.RobloxGlobalSettings);
        global.EnsureTemplateExists(60);
        global.FramerateCap = 60;
        global.Save();
        string baselineXml = await File.ReadAllTextAsync(sandbox.RobloxGlobalSettings);
        File.SetAttributes(sandbox.RobloxGlobalSettings, File.GetAttributes(sandbox.RobloxGlobalSettings) | FileAttributes.ReadOnly);

        var profile = new ExperienceProfile
        {
            Id = "comp-fps",
            Name = "Competitive",
            PlaceId = 1818,
            FastFlagOverrides = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            {
                ["DFIntTaskSchedulerTargetFps"] = 240,
                ["FFlagDebugDisplayFPS"] = true
            },
            ClientSettings = new RobloxClientSettingsProfile
            {
                FramerateCap = 240,
                MasterVolumePercent = 25,
                QualityLevel = 8,
                Fullscreen = false
            }
        };

        var service = new ExperienceProfileService(() => new Settings(), flagsPath, global, sandbox.Base);
        await using (var scope = await service.ApplyPreLaunchAsync(profile))
        {
            var activeFlags = new FastFlagManager(flagsPath);
            activeFlags.Load();
            activeFlags.Flags["DFIntTaskSchedulerTargetFps"].Should().Be(240L);
            activeFlags.Flags["FFlagDebugDisplayFPS"].Should().Be(true);

            global.FramerateCap.Should().Be(240);
            global.SavedQualityLevel.Should().Be(8);
        }

        // Restored exact baseline + ReadOnly attributes preserved
        var restoredFlags = new FastFlagManager(flagsPath);
        restoredFlags.Load();
        restoredFlags.Flags["DFIntTaskSchedulerTargetFps"].Should().Be(60L);
        restoredFlags.Flags.Should().NotContainKey("FFlagDebugDisplayFPS");
        File.GetAttributes(flagsPath).Should().HaveFlag(FileAttributes.ReadOnly);

        (await File.ReadAllTextAsync(sandbox.RobloxGlobalSettings)).Should().Be(baselineXml);
        File.GetAttributes(sandbox.RobloxGlobalSettings).Should().HaveFlag(FileAttributes.ReadOnly);
    }

    [Fact]
    public void T3_GlobalSettings_FastFlags_SettingsManager_PersistsBothConfigurations()
    {
        string settingsFile = Path.Combine(_env.BaBaBooeyStrapPath, "t3_settings_fps.json");
        var mgr = new JsonManager<Settings>(settingsFile);

        mgr.Prop.AcrylicBackgroundOpacity = 165;
        mgr.Prop.BootstrapperTitle = "BaBaBooeyStrap FPS Uncapped";
        mgr.Save();

        var reloaded = new JsonManager<Settings>(settingsFile);
        reloaded.Load();
        reloaded.Prop.AcrylicBackgroundOpacity.Should().Be(165);
        reloaded.Prop.BootstrapperTitle.Should().Be("BaBaBooeyStrap FPS Uncapped");
    }
}
