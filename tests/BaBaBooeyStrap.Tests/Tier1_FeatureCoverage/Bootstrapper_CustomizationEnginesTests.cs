using System.Xml.Linq;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Bootstrapper.Mods;
using BaBaBooeyStrap.Bootstrapper.Profiles;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core.FastFlags;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier1_FeatureCoverage;

[Trait("Tier", "Tier1")]
[Trait("Requirement", "R3")]
public sealed class Bootstrapper_CustomizationEnginesTests
{
    // =========================================================================
    // Feature #7: Typed FastFlags, Curated Gallery, Inspector, Diff & Snapshots
    // =========================================================================

    [Fact]
    [Trait("Feature", "F07")]
    public void F07_FastFlagManager_TypedExportAndImport_SerializesNativeJsonBooleansAndIntegers()
    {
        using var sandbox = new TestSandboxPaths();
        string flagsPath = sandbox.GetClientSettingsPath();
        var manager = new FastFlagManager(flagsPath);

        manager.SetFlag("FFlagDebugGraphicsPreferD3D11", "True");
        manager.SetFlag("FIntDebugForceMSAASamples", "4");
        manager.SetFlag("FStringCustomTag", "v2");
        manager.Save();
        manager.Changed.Should().BeFalse();

        string diskJson = File.ReadAllText(flagsPath);
        diskJson.Should().Contain("\"FFlagDebugGraphicsPreferD3D11\": true");
        diskJson.Should().Contain("\"FIntDebugForceMSAASamples\": 4");
        diskJson.Should().NotContain("\"FFlagDebugGraphicsPreferD3D11\": \"True\"");
        diskJson.Should().NotContain("\"FIntDebugForceMSAASamples\": \"4\"");

        using (var doc = JsonDocument.Parse(diskJson))
        {
            doc.RootElement.GetProperty("FFlagDebugGraphicsPreferD3D11").ValueKind.Should().Be(JsonValueKind.True);
            doc.RootElement.GetProperty("FIntDebugForceMSAASamples").ValueKind.Should().Be(JsonValueKind.Number);
            doc.RootElement.GetProperty("FIntDebugForceMSAASamples").GetInt64().Should().Be(4L);
            doc.RootElement.GetProperty("FStringCustomTag").GetString().Should().Be("v2");
        }

        string exported = manager.ExportJson();
        var imported = new FastFlagManager(flagsPath);
        imported.Load();
        imported.ImportJson(exported);
        imported.Changed.Should().BeFalse();

        var reloaded = new FastFlagManager(flagsPath);
        reloaded.Load();
        reloaded.Flags["FFlagDebugGraphicsPreferD3D11"].Should().Be(true);
        reloaded.Flags["FIntDebugForceMSAASamples"].Should().Be(4L);
        reloaded.Flags["FStringCustomTag"].Should().Be("v2");
        reloaded.Changed.Should().BeFalse();
    }

    [Fact]
    [Trait("Feature", "F07")]
    public void F07_FastFlagPresetCatalog_CuratedGalleryAndMutualExclusion_AppliesAndPreservesSiblings()
    {
        using var sandbox = new TestSandboxPaths();
        foreach (var category in Enum.GetValues<FastFlagPresetCategory>())
        {
            FastFlagPresetCatalog.GetByCategory(category).Should().NotBeEmpty($"category {category} must contain curated presets");
        }

        FastFlagPresetCatalog.TryGetEntry("Rendering.Mode.OpenGL", out var glEntry).Should().BeTrue();
        glEntry!.MutualExclusionGroup.Should().Be("RenderingApi");

        var manager = new FastFlagManager(sandbox.GetClientSettingsPath());
        manager.ApplyPreset("Rendering.Lighting.PauseVoxelizer", true);
        manager.ApplyPreset("Rendering.Lighting.DisablePostFX", true);
        manager.ApplyPreset("Rendering.Lighting.Voxel", true);
        manager.ApplyPreset("Rendering.Mode.D3D11", true);

        manager.SetPresetEnum("Rendering.Lighting", "Future", true);
        manager.SetPresetEnum("Rendering.Mode", "OpenGL", true);

        manager.Flags.Should().ContainKey("FFlagDebugForceFutureIsBrightPhase3");
        manager.Flags.Should().NotContainKey("DFFlagDebugRenderForceTechnologyVoxel");
        manager.Flags.Should().NotContainKey("DFFlagDebugForceFutureIsBrightPhase2");
        manager.Flags.Should().ContainKey("DFFlagDebugPauseVoxelizer");
        manager.Flags.Should().ContainKey("FFlagDisablePostFx");

        manager.Flags.Should().ContainKey("FFlagDebugGraphicsPreferOpenGL");
        manager.Flags.Should().NotContainKey("FFlagDebugGraphicsPreferD3D11");
        manager.Flags.Should().NotContainKey("FFlagDebugGraphicsPreferVulkan");
    }

    [Fact]
    [Trait("Feature", "F07")]
    public void F07_FastFlagInspectorService_InspectFlag_ClassifiesAllowlistVisualRiskyDeprecatedAndInvalid()
    {
        using var sandbox = new TestSandboxPaths();
        var manager = new FastFlagManager(sandbox.GetClientSettingsPath());
        var inspector = new FastFlagInspectorService(manager, sandbox.SavedFlagProfiles);

        var safeD3d11 = inspector.InspectFlag("FFlagDebugGraphicsPreferD3D11", "True");
        safeD3d11.SafetyLevel.Should().Be(FastFlagSafetyLevel.AllowlistSafe);
        safeD3d11.ExpectedType.Should().Be(FastFlagType.Boolean);

        var safeSkyOff = inspector.InspectFlag("FFlagDebugSkyGray", false);
        safeSkyOff.SafetyLevel.Should().Be(FastFlagSafetyLevel.AllowlistSafe);

        var riskyVoxel = inspector.InspectFlag("DFFlagDebugPauseVoxelizer", true);
        riskyVoxel.SafetyLevel.Should().Be(FastFlagSafetyLevel.VisualRisky);

        var riskySky = inspector.InspectFlag("FFlagDebugSkyGray", "true");
        riskySky.SafetyLevel.Should().Be(FastFlagSafetyLevel.VisualRisky);

        var deprecatedFps = inspector.InspectFlag("DFIntTaskSchedulerTargetFps", 144);
        deprecatedFps.SafetyLevel.Should().Be(FastFlagSafetyLevel.DeprecatedOrIgnored);

        var invalidUnknown = inspector.InspectFlag("UnknownFlag", true);
        invalidUnknown.SafetyLevel.Should().Be(FastFlagSafetyLevel.InvalidPrefixOrType);
    }

    [Fact]
    [Trait("Feature", "F07")]
    public void F07_FastFlagInspectorService_ComputeDiff_IdentifiesAddedModifiedRemovedAndCanonicalMatches()
    {
        using var sandbox = new TestSandboxPaths();
        var manager = new FastFlagManager(sandbox.GetClientSettingsPath());
        var inspector = new FastFlagInspectorService(manager, sandbox.SavedFlagProfiles);

        using var doc = JsonDocument.Parse("{\"v\": 4}");
        JsonElement jsonFour = doc.RootElement.GetProperty("v");

        var current = new Dictionary<string, object?>
        {
            ["FFlagDebugGraphicsPreferD3D11"] = true,
            ["FIntDebugForceMSAASamples"] = 4,
            ["DFIntTaskSchedulerTargetFps"] = 60L,
            ["FFlagRemovedFlag"] = false
        };
        var proposed = new Dictionary<string, object?>
        {
            ["FFlagDebugGraphicsPreferD3D11"] = "True",
            ["FIntDebugForceMSAASamples"] = jsonFour,
            ["DFIntTaskSchedulerTargetFps"] = 144L,
            ["FFlagAddedFlag"] = true
        };

        var diff = inspector.ComputeDiff(current, proposed);

        diff.Should().HaveCount(3);
        diff.Should().ContainSingle(d => d.Key == "DFIntTaskSchedulerTargetFps" && d.Kind == FastFlagDiffKind.Modified);
        diff.Should().ContainSingle(d => d.Key == "FFlagAddedFlag" && d.Kind == FastFlagDiffKind.Added);
        diff.Should().ContainSingle(d => d.Key == "FFlagRemovedFlag" && d.Kind == FastFlagDiffKind.Removed);
    }

    [Fact]
    [Trait("Feature", "F07")]
    public async Task F07_FastFlagInspectorService_Snapshots_CreateListRestoreAndDeleteRoundTripsDiskState()
    {
        using var sandbox = new TestSandboxPaths();
        string flagsPath = sandbox.GetClientSettingsPath();
        var manager = new FastFlagManager(flagsPath);
        manager.SetFlag("FFlagDebugGraphicsPreferD3D11", true);
        manager.SetFlag("FIntDebugForceMSAASamples", 4);
        manager.Save();

        var inspector = new FastFlagInspectorService(manager, sandbox.SavedFlagProfiles);
        var snap1 = await inspector.CreateSnapshotAsync("Baseline");
        await Task.Delay(25);

        manager.SetFlag("FIntDebugForceMSAASamples", 8);
        manager.SetFlag("FFlagDebugDisplayFPS", true);
        manager.Save();
        var snap2 = await inspector.CreateSnapshotAsync("Mutated");

        var listed = await inspector.ListSnapshotsAsync();
        listed.Select(s => s.SnapshotId).Should().Equal(snap2.SnapshotId, snap1.SnapshotId);

        await inspector.RestoreSnapshotAsync(snap1.SnapshotId);
        manager.Flags["FFlagDebugGraphicsPreferD3D11"].Should().Be(true);
        manager.Flags["FIntDebugForceMSAASamples"].Should().Be(4L);
        manager.Flags.Should().NotContainKey("FFlagDebugDisplayFPS");
        manager.Changed.Should().BeFalse();

        var diskReloaded = new FastFlagManager(flagsPath);
        diskReloaded.Load();
        diskReloaded.Flags["FIntDebugForceMSAASamples"].Should().Be(4L);
        diskReloaded.Flags.Should().NotContainKey("FFlagDebugDisplayFPS");

        (await inspector.DeleteSnapshotAsync(snap1.SnapshotId)).Should().BeTrue();
        (await inspector.DeleteSnapshotAsync(snap1.SnapshotId)).Should().BeFalse();
        (await inspector.ListSnapshotsAsync()).Select(s => s.SnapshotId).Should().Equal(snap2.SnapshotId);
    }

    // =========================================================================
    // Feature #8: ModOverlayEngine, Modular ModPackService & 4 Sound Packs
    // =========================================================================

    [Fact]
    [Trait("Feature", "F08")]
    public async Task F08_ModPackService_DiscoverPacksAsync_ReadsMetadataHashesAssetsAndExcludesNonAssets()
    {
        using var sandbox = new TestSandboxPaths();
        string packsDir = Path.Combine(sandbox.Base, "ModPacks");
        string overlayDir = Path.Combine(sandbox.Base, "PackOverlay");

        byte[] soundBytes = [1, 2, 3, 4];
        byte[] fontBytes = [0x00, 0x01, 0x00, 0x00];
        byte[] cursorBytes = [9, 8, 7];
        byte[] placeBytes = [11, 22];

        await WritePackFileAsync(packsDir, "alpha", "pack.json",
            Encoding.UTF8.GetBytes("""{"name":"Alpha Pack","version":"2.0","author":"Tester","description":"Curated"}"""));
        await WritePackFileAsync(packsDir, "alpha", "content/sounds/action_jump.mp3", soundBytes);
        await WritePackFileAsync(packsDir, "alpha", "content/fonts/ui.ttf", fontBytes);
        await WritePackFileAsync(packsDir, "alpha", "content/textures/Arrow.cur", cursorBytes);
        await WritePackFileAsync(packsDir, "alpha", "ExtraContent/places/avatar.rbxl", placeBytes);
        await WritePackFileAsync(packsDir, "alpha", "payload.exe", [0x4D, 0x5A]);
        await WritePackFileAsync(packsDir, "alpha", "run.ps1", Encoding.UTF8.GetBytes("echo bad"));

        await WritePackFileAsync(packsDir, "fallback-pack", "pack.json", Encoding.UTF8.GetBytes("{corrupt"));
        await WritePackFileAsync(packsDir, "fallback-pack", "content/textures/a.png", [5, 6]);

        var service = new ModPackService(packsDir, overlayDir);
        var packs = await service.DiscoverPacksAsync();

        packs.Should().HaveCount(2);
        var alpha = packs.Single(p => p.Id == "alpha");
        alpha.Name.Should().Be("Alpha Pack");
        alpha.Version.Should().Be("2.0");
        alpha.Author.Should().Be("Tester");
        alpha.Description.Should().Be("Curated");
        alpha.RelativeFiles.Should().BeEquivalentTo(new[]
        {
            "content/sounds/action_jump.mp3",
            "content/fonts/ui.ttf",
            "content/textures/Arrow.cur",
            "ExtraContent/places/avatar.rbxl"
        });
        alpha.FileHashes["content/sounds/action_jump.mp3"].Should().Be(Convert.ToHexString(MD5.HashData(soundBytes)));
        alpha.TotalBytes.Should().Be(soundBytes.Length + fontBytes.Length + cursorBytes.Length + placeBytes.Length);

        var fallback = packs.Single(p => p.Id == "fallback-pack");
        fallback.Name.Should().Be("fallback-pack");
        fallback.RelativeFiles.Should().Equal("content/textures/a.png");
    }

    [Fact]
    [Trait("Feature", "F08")]
    public async Task F08_ModPackService_DetectConflictsAndApplyOrderedPacks_ResolvesPriorityAndIdenticalHash()
    {
        using var sandbox = new TestSandboxPaths();
        string packsDir = Path.Combine(sandbox.Base, "ModPacks");
        string overlayDir = Path.Combine(sandbox.Base, "PackOverlay");
        byte[] sharedBytes = [10, 20, 30];

        await WritePackFileAsync(packsDir, "pack-1", "content/textures/sky.png", [1, 1, 1]);
        await WritePackFileAsync(packsDir, "pack-1", "content/textures/shared.png", sharedBytes);
        await WritePackFileAsync(packsDir, "pack-2", "content/textures/sky.png", [2, 2, 2]);
        await WritePackFileAsync(packsDir, "pack-2", "content/textures/shared.png", sharedBytes);

        var service = new ModPackService(packsDir, overlayDir);
        var configs = new[]
        {
            new ModPackConfig { Id = "pack-1", Name = "One", Priority = 1, Enabled = true },
            new ModPackConfig { Id = "pack-2", Name = "Two", Priority = 2, Enabled = true }
        };

        var conflicts = await service.DetectConflictsAsync(configs);
        conflicts.Should().HaveCount(2);

        var skyConflict = conflicts.Single(c => c.RelativePath == "content/textures/sky.png");
        skyConflict.WinningPackId.Should().Be("pack-2");
        skyConflict.ShadowedPackIds.Should().Equal("pack-1");
        skyConflict.IsIdenticalHash.Should().BeFalse();

        var sharedConflict = conflicts.Single(c => c.RelativePath == "content/textures/shared.png");
        sharedConflict.IsIdenticalHash.Should().BeTrue();

        await service.ApplyOrderedPacksAsync(configs, Array.Empty<int>());
        (await File.ReadAllBytesAsync(Path.Combine(overlayDir, "content", "textures", "sky.png"))).Should().Equal([2, 2, 2]);
        (await File.ReadAllBytesAsync(Path.Combine(overlayDir, "content", "textures", "shared.png"))).Should().Equal(sharedBytes);
    }

    [Fact]
    [Trait("Feature", "F08")]
    public void F08_SoundPackResources_AllFourEmbeddedPacks_ExposePreviewStreamsAndMaterializeTargets()
    {
        using var sandbox = new TestSandboxPaths();
        var all = SoundPackResources.GetAvailablePresets();
        all.Select(m => m.Preset).Should().BeEquivalentTo(Enum.GetValues<SoundPackPreset>());

        SoundPackResources.GetMetadata(SoundPackPreset.Default).HasPreviewAudio.Should().BeFalse();
        SoundPackResources.GetMetadata(SoundPackPreset.Custom).HasPreviewAudio.Should().BeFalse();

        var builtIns = new[]
        {
            SoundPackPreset.OldJump,
            SoundPackPreset.OldWalk,
            SoundPackPreset.OldGetUp,
            SoundPackPreset.Empty
        };

        foreach (var preset in builtIns)
        {
            var meta = SoundPackResources.GetMetadata(preset);
            meta.HasPreviewAudio.Should().BeTrue();
            meta.ByteLength.Should().BeGreaterThan(0);

            using var s1 = SoundPackResources.OpenPreview(preset);
            using var s2 = SoundPackResources.OpenPreview(preset);
            s1.CanSeek.Should().BeTrue();
            s1.Length.Should().Be(meta.ByteLength);
            s1.ReadByte().Should().NotBe(-1);
            s2.Position.Should().Be(0);

            string targetDir = Path.Combine(sandbox.RootPath, $"sound_{preset}");
            SoundPackResources.Materialize(preset, targetDir);

            using var expectedMs = new MemoryStream();
            s2.CopyTo(expectedMs);
            byte[] expectedBytes = expectedMs.ToArray();

            foreach (string rel in meta.TargetRelativePaths)
            {
                string fullTarget = Path.Combine(targetDir, rel.Replace('/', Path.DirectorySeparatorChar));
                File.Exists(fullTarget).Should().BeTrue();
                File.ReadAllBytes(fullTarget).Should().Equal(expectedBytes);
            }
        }
    }

    [Fact]
    [Trait("Feature", "F08")]
    public async Task F08_ModOverlayEngine_ApplyModificationsAsync_MergesPackOverlayExcludesClientSettingsAndWritesAppSettingsXml()
    {
        using var sandbox = new TestSandboxPaths();
        string versionDir = sandbox.GetVersionDirectory("version-f08-merge");
        Directory.CreateDirectory(versionDir);

        string packOverlay = Path.Combine(sandbox.Base, "PackOverlay");
        await WriteRelativeBytesAsync(packOverlay, "content/sounds/action_jump.mp3", [1, 2, 3]);
        await WriteRelativeBytesAsync(packOverlay, "ignored.exe", [0x4D, 0x5A]);

        await WriteRelativeBytesAsync(sandbox.Modifications, "content/textures/loose.png", [4, 5, 6]);
        await WriteRelativeBytesAsync(sandbox.Modifications, "ClientSettings/ClientAppSettings.json", Encoding.UTF8.GetBytes("{\"FFlagX\":true}"));

        var engine = new ModOverlayEngine();
        var result = await engine.ApplyModificationsAsync(
            sandbox.Modifications,
            versionDir,
            previousManifest: null,
            packageFileRestorerWithOutcome: null,
            excludeClientSettings: true,
            robloxDomain: "www.roblox.com",
            packOverlayFolder: packOverlay);

        result.Success.Should().BeTrue();
        result.ManifestedFiles.Should().Contain("content/sounds/action_jump.mp3");
        result.ManifestedFiles.Should().Contain("content/textures/loose.png");
        result.ManifestedFiles.Should().NotContain("ignored.exe");
        result.ManifestedFiles.Should().NotContain("ClientSettings/ClientAppSettings.json");

        File.Exists(Path.Combine(versionDir, "content", "sounds", "action_jump.mp3")).Should().BeTrue();
        File.Exists(Path.Combine(versionDir, "content", "textures", "loose.png")).Should().BeTrue();
        File.Exists(Path.Combine(versionDir, "ignored.exe")).Should().BeFalse();
        File.Exists(Path.Combine(versionDir, "ClientSettings", "ClientAppSettings.json")).Should().BeFalse();
        File.Exists(Path.Combine(versionDir, "AppSettings.xml")).Should().BeTrue();
    }

    [Fact]
    [Trait("Feature", "F08")]
    public async Task F08_ModOverlayEngine_RootPrefixZipCacheRecovery_RestoresWebView2AndNestedFiles()
    {
        using var sandbox = new TestSandboxPaths();
        string versionDir = sandbox.GetVersionDirectory("version-f08-root-recovery");
        Directory.CreateDirectory(versionDir);

        string webViewDll = Path.Combine(versionDir, "WebView2Loader.dll");
        string localePak = Path.Combine(versionDir, "locales", "en-US.pak");
        string playerExe = Path.Combine(versionDir, "RobloxPlayerBeta.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(localePak)!);

        await File.WriteAllBytesAsync(webViewDll, [9, 9]);
        await File.WriteAllBytesAsync(localePak, [8, 8]);
        await File.WriteAllBytesAsync(playerExe, [0x4D, 0x5A]);

        ModOverlayEngine.GetCandidatePackages("locales/en-US.pak")
            .Select(c => c.PackageName)
            .Should().Contain(new[] { "RobloxApp.zip", "redist.zip", "WebView2.zip" });

        var probed = new List<(string Package, string Rel)>();
        Task<PackageFileRestoreOutcome> Restorer(string pkg, string rel)
        {
            probed.Add((pkg, rel));
            if (pkg.Equals("WebView2.zip", StringComparison.OrdinalIgnoreCase) &&
                (rel.Equals("WebView2Loader.dll", StringComparison.OrdinalIgnoreCase) ||
                 rel.Equals("locales\\en-US.pak", StringComparison.OrdinalIgnoreCase)))
            {
                string dest = Path.Combine(versionDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.WriteAllText(dest, "restored:" + rel.Replace('\\', '/'));
                return Task.FromResult(PackageFileRestoreOutcome.Restored);
            }
            return Task.FromResult(PackageFileRestoreOutcome.NotInPackage);
        }

        var engine = new ModOverlayEngine();
        var result = await engine.ApplyModificationsAsync(
            sandbox.Modifications,
            versionDir,
            new[] { "WebView2Loader.dll", "locales/en-US.pak", "RobloxPlayerBeta.exe" },
            Restorer,
            excludeClientSettings: true);

        result.Success.Should().BeTrue();
        result.RestoredCount.Should().Be(2);
        probed.Should().Contain(("WebView2.zip", "WebView2Loader.dll"));
        probed.Should().Contain(("WebView2.zip", "locales\\en-US.pak"));
        (await File.ReadAllTextAsync(webViewDll)).Should().Be("restored:WebView2Loader.dll");
        (await File.ReadAllTextAsync(localePak)).Should().Be("restored:locales/en-US.pak");
        File.Exists(playerExe).Should().BeTrue();
    }

    // =========================================================================
    // Feature #9: Experience-Aware Auto-Profiles (ExperienceProfileService)
    // =========================================================================

    [Fact]
    [Trait("Feature", "F09")]
    public void F09_ExperienceProfileService_ResolveForPlace_FollowsPlaceUniverseDefaultPrecedenceAndClones()
    {
        var placeProfile = new ExperienceProfile { Id = "p-place", Name = "Place", PlaceId = 1001, UniverseId = 500 };
        var universeProfile = new ExperienceProfile { Id = "p-univ", Name = "Universe", PlaceId = 0, UniverseId = 500 };
        var otherPlaceSameUniv = new ExperienceProfile { Id = "p-other", Name = "Other", PlaceId = 7777, UniverseId = 600 };
        var defaultProfile = new ExperienceProfile { Id = "p-def", Name = "Default" };

        var settings = new Settings
        {
            ActiveDefaultProfileId = "P-DEF",
            ExperienceProfiles = [otherPlaceSameUniv, universeProfile, placeProfile, defaultProfile]
        };

        var service = new ExperienceProfileService(() => settings, @"C:\dummy\ClientAppSettings.json",
            new GlobalSettingsManager(@"C:\dummy\GlobalBasicSettings_13.xml"), @"C:\dummy");

        var byPlace = service.ResolveForPlace(1001, 500);
        byPlace!.Id.Should().Be("p-place");
        byPlace.Name = "Mutated";
        placeProfile.Name.Should().Be("Place");

        service.ResolveForPlace(9999, 500)!.Id.Should().Be("p-univ");
        service.ResolveForPlace(9999, 600)!.Id.Should().Be("p-def");

        settings.ActiveDefaultProfileId = null;
        service.ResolveForPlace(9999, 600).Should().BeNull();
    }

    [Fact]
    [Trait("Feature", "F09")]
    public async Task F09_ExperienceProfileService_ApplyPreLaunchAndDisposeAsync_OverridesAndRestoresFlagsAndXml()
    {
        using var sandbox = new TestSandboxPaths();
        string flagsPath = sandbox.GetClientSettingsPath("version-f09-apply");
        Directory.CreateDirectory(Path.GetDirectoryName(flagsPath)!);

        var baselineFlags = new FastFlagManager(flagsPath);
        baselineFlags.SetFlag("DFIntTaskSchedulerTargetFps", 60);
        baselineFlags.SetFlag("FFlagKeep", true);
        baselineFlags.Save();

        var global = new GlobalSettingsManager(sandbox.RobloxGlobalSettings);
        global.EnsureTemplateExists(60);
        global.FramerateCap = 60;
        global.Save();
        string baselineXml = await File.ReadAllTextAsync(sandbox.RobloxGlobalSettings);

        var service = new ExperienceProfileService(() => new Settings(), flagsPath, global, sandbox.Base);
        var profile = new ExperienceProfile
        {
            Id = "exp-1",
            Name = "Comp",
            FastFlagOverrides = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            {
                ["DFIntTaskSchedulerTargetFps"] = 240,
                ["FFlagTemp"] = true
            },
            ClientSettings = new RobloxClientSettingsProfile
            {
                MasterVolumePercent = 40,
                QualityLevel = 5,
                FramerateCap = 240,
                Fullscreen = true,
                CustomOverrides = [new CustomSettingOverride { Key = "ReducedMotion", Value = "true" }]
            }
        };

        var scope = await service.ApplyPreLaunchAsync(profile);
        scope.PreviousFastFlags["DFIntTaskSchedulerTargetFps"].Should().Be(60L);
        scope.PreviousFastFlags["FFlagTemp"].Should().BeNull();

        var activeFlags = new FastFlagManager(flagsPath);
        activeFlags.Load();
        activeFlags.GetFlag("DFIntTaskSchedulerTargetFps").Should().Be(240L);
        activeFlags.GetFlag("FFlagTemp").Should().Be(true);

        var activeXml = XDocument.Load(sandbox.RobloxGlobalSettings);
        activeXml.Descendants("int").First(e => (string?)e.Attribute("name") == "FramerateCap").Value.Should().Be("240");
        activeXml.Descendants("bool").First(e => (string?)e.Attribute("name") == "Fullscreen").Value.Should().Be("true");
        activeXml.Descendants("float").First(e => (string?)e.Attribute("name") == "MasterVolume").Value.Should().Be("0.4");

        await scope.DisposeAsync();
        scope.Dispose(); // idempotent

        var restoredFlags = new FastFlagManager(flagsPath);
        restoredFlags.Load();
        restoredFlags.GetFlag("DFIntTaskSchedulerTargetFps").Should().Be(60L);
        restoredFlags.GetFlag("FFlagTemp").Should().BeNull();
        (await File.ReadAllTextAsync(sandbox.RobloxGlobalSettings)).Should().Be(baselineXml);
    }

    [Fact]
    [Trait("Feature", "F09")]
    public async Task F09_ExperienceProfileService_WhenBaselineFilesMissing_DeletesOverridesAndClearsGlobalStateOnDispose()
    {
        using var sandbox = new TestSandboxPaths();
        string flagsPath = sandbox.GetClientSettingsPath("version-f09-missing");
        var global = new GlobalSettingsManager(sandbox.RobloxGlobalSettings);
        var service = new ExperienceProfileService(() => new Settings(), flagsPath, global, sandbox.Base);

        var profile = new ExperienceProfile
        {
            Id = "exp-missing",
            Name = "Fresh",
            FastFlagOverrides = new Dictionary<string, object> { ["FFlagNew"] = true },
            ClientSettings = new RobloxClientSettingsProfile { FramerateCap = 120 }
        };

        var scope = await service.ApplyPreLaunchAsync(profile);
        File.Exists(flagsPath).Should().BeTrue();
        File.Exists(sandbox.RobloxGlobalSettings).Should().BeTrue();
        global.Load();
        global.Loaded.Should().BeTrue();

        scope.Dispose();

        File.Exists(flagsPath).Should().BeFalse();
        File.Exists(sandbox.RobloxGlobalSettings).Should().BeFalse();
        global.Loaded.Should().BeFalse();
    }

    [Fact]
    [Trait("Feature", "F09")]
    public async Task F09_ExperienceProfileService_ReadOnlyAttributesAndUtf8Bom_PreservedAcrossApplyAndRestore()
    {
        using var sandbox = new TestSandboxPaths();
        string flagsPath = sandbox.GetClientSettingsPath("version-f09-bom");
        Directory.CreateDirectory(Path.GetDirectoryName(flagsPath)!);

        byte[] bomBytes = Encoding.UTF8.GetPreamble()
            .Concat(Encoding.UTF8.GetBytes("{\"FFlagKeepBom\":true,\"FIntBaseline\":75}"))
            .ToArray();
        await File.WriteAllBytesAsync(flagsPath, bomBytes);
        File.SetAttributes(flagsPath, File.GetAttributes(flagsPath) | FileAttributes.ReadOnly);

        var global = new GlobalSettingsManager(sandbox.RobloxGlobalSettings);
        global.EnsureTemplateExists(60);
        global.Save();
        byte[] xmlBytes = await File.ReadAllBytesAsync(sandbox.RobloxGlobalSettings);
        File.SetAttributes(sandbox.RobloxGlobalSettings, File.GetAttributes(sandbox.RobloxGlobalSettings) | FileAttributes.ReadOnly);

        var service = new ExperienceProfileService(() => new Settings(), flagsPath, global, sandbox.Base);
        var profile = new ExperienceProfile
        {
            Id = "exp-bom",
            Name = "Bom",
            FastFlagOverrides = new Dictionary<string, object> { ["FFlagOverride"] = true },
            ClientSettings = new RobloxClientSettingsProfile { FramerateCap = 144 }
        };

        using (var scope = await service.ApplyPreLaunchAsync(profile))
        {
            var active = new FastFlagManager(flagsPath);
            active.Load();
            active.GetFlag("FFlagKeepBom").Should().Be(true);
            active.GetFlag("FIntBaseline").Should().Be(75L);
            active.GetFlag("FFlagOverride").Should().Be(true);
        }

        (await File.ReadAllBytesAsync(flagsPath)).Should().Equal(bomBytes);
        File.GetAttributes(flagsPath).Should().HaveFlag(FileAttributes.ReadOnly);
        (await File.ReadAllBytesAsync(sandbox.RobloxGlobalSettings)).Should().Equal(xmlBytes);
        File.GetAttributes(sandbox.RobloxGlobalSettings).Should().HaveFlag(FileAttributes.ReadOnly);
    }

    [Fact]
    [Trait("Feature", "F09")]
    public async Task F09_ExperienceProfileService_RecoverAsync_ReplaysOrphanedJournalsAfterSimulatedCrash()
    {
        using var sandbox = new TestSandboxPaths();
        string flagsPath = sandbox.GetClientSettingsPath("version-f09-recover");
        Directory.CreateDirectory(Path.GetDirectoryName(flagsPath)!);

        byte[] originalFlags = Encoding.UTF8.GetBytes("{\"DFIntTaskSchedulerTargetFps\":60}");
        await File.WriteAllBytesAsync(flagsPath, Encoding.UTF8.GetBytes("{\"DFIntTaskSchedulerTargetFps\":240}"));

        byte[] originalXml = Encoding.UTF8.GetBytes("<roblox version=\"4\"><Item class=\"GlobalBasicSettings\"><Properties><int name=\"FramerateCap\">60</int></Properties></Item></roblox>");
        await File.WriteAllBytesAsync(sandbox.RobloxGlobalSettings, Encoding.UTF8.GetBytes("<roblox version=\"4\"><Item class=\"GlobalBasicSettings\"><Properties><int name=\"FramerateCap\">240</int></Properties></Item></roblox>"));

        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(flagsPath).ToUpperInvariant())));
        string flagsJournal = Path.Combine(sandbox.Base, $"profile-flags-{id}.json");
        string globalJournal = Path.Combine(sandbox.Base, "profile-global.json");

        await File.WriteAllTextAsync(flagsJournal, JsonSerializer.Serialize(new { Content = originalFlags, ReadOnly = true }));
        await File.WriteAllTextAsync(globalJournal, JsonSerializer.Serialize(new { Content = originalXml, ReadOnly = false }));

        var global = new GlobalSettingsManager(sandbox.RobloxGlobalSettings);
        var service = new ExperienceProfileService(() => new Settings(), flagsPath, global, sandbox.Base);
        await service.RecoverAsync();

        File.Exists(flagsJournal).Should().BeFalse();
        File.Exists(globalJournal).Should().BeFalse();
        (await File.ReadAllBytesAsync(flagsPath)).Should().Equal(originalFlags);
        File.GetAttributes(flagsPath).Should().HaveFlag(FileAttributes.ReadOnly);
        (await File.ReadAllBytesAsync(sandbox.RobloxGlobalSettings)).Should().Equal(originalXml);

        // Also verify static RecoverGlobalAsync restores global XML when orphaned
        await File.WriteAllBytesAsync(sandbox.RobloxGlobalSettings, Encoding.UTF8.GetBytes("<roblox version=\"4\"><Item class=\"GlobalBasicSettings\"><Properties><int name=\"FramerateCap\">360</int></Properties></Item></roblox>"));
        await File.WriteAllTextAsync(globalJournal, JsonSerializer.Serialize(new { Content = originalXml, ReadOnly = true }));
        await ExperienceProfileService.RecoverGlobalAsync(sandbox.RobloxGlobalSettings, sandbox.Base);
        File.Exists(globalJournal).Should().BeFalse();
        (await File.ReadAllBytesAsync(sandbox.RobloxGlobalSettings)).Should().Equal(originalXml);
        File.GetAttributes(sandbox.RobloxGlobalSettings).Should().HaveFlag(FileAttributes.ReadOnly);
    }

    private static async Task WritePackFileAsync(string packsDir, string packId, string relPath, byte[] bytes)
    {
        string path = Path.Combine(packsDir, packId, relPath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, bytes);
    }

    private static async Task WriteRelativeBytesAsync(string root, string relPath, byte[] bytes)
    {
        string path = Path.Combine(root, relPath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, bytes);
    }
}
