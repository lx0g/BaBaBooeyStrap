using System.Diagnostics;
using System.Xml;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Bootstrapper.Mods;
using BaBaBooeyStrap.Bootstrapper.Profiles;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core.FastFlags;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier2_BoundaryAndCorner;

[Trait("Tier", "Tier2")]
[Trait("Requirement", "R3")]
public sealed class M2_CustomizationEngines_BoundaryTests
{
    // =========================================================================
    // Feature #7: FastFlagManager, Inspector & PresetCatalog Boundaries
    // =========================================================================

    [Fact]
    [Trait("Feature", "F07")]
    public void F07_FastFlagInspectorService_InvalidPrefixTypeAndCasingMismatch_ClassifiedAccurately()
    {
        using var sandbox = new TestSandboxPaths();
        var manager = new FastFlagManager(sandbox.GetClientSettingsPath());
        var inspector = new FastFlagInspectorService(manager, sandbox.SavedFlagProfiles);

        inspector.InspectFlag("FFlagDebugDisplayFPS", "notabool").SafetyLevel.Should().Be(FastFlagSafetyLevel.InvalidPrefixOrType);
        inspector.InspectFlag("FIntDebugForceMSAASamples", "1.5").SafetyLevel.Should().Be(FastFlagSafetyLevel.InvalidPrefixOrType);
        inspector.InspectFlag("FStringCustom", 123).SafetyLevel.Should().Be(FastFlagSafetyLevel.InvalidPrefixOrType);
        inspector.InspectFlag("FLogNetwork", true).SafetyLevel.Should().Be(FastFlagSafetyLevel.InvalidPrefixOrType);
        inspector.InspectFlag("", true).SafetyLevel.Should().Be(FastFlagSafetyLevel.InvalidPrefixOrType);
        inspector.InspectFlag("UnknownPrefixKey", "val").SafetyLevel.Should().Be(FastFlagSafetyLevel.InvalidPrefixOrType);

        var casingMismatch = inspector.InspectFlag("fflagdebuggraphicspreferd3d11", true);
        casingMismatch.SafetyLevel.Should().Be(FastFlagSafetyLevel.DeprecatedOrIgnored);
        casingMismatch.AdvisoryNote.Should().Contain("FFlagDebugGraphicsPreferD3D11");
    }

    [Fact]
    [Trait("Feature", "F07")]
    public void F07_FastFlagManager_ImportJson_CommentsTrailingCommasUnbracedAndNullRemoval()
    {
        using var sandbox = new TestSandboxPaths();
        var manager = new FastFlagManager(sandbox.GetClientSettingsPath());
        manager.SetFlag("FFlagTarget", true);

        const string snippet = """
            // line comment
            "FFlagAdded": "True",
            /* block comment */
            "FIntSample": "16",
            "   ": "ignored",
            "FFlagTarget": null,
            """;

        manager.ImportJson(snippet);

        manager.Flags["FFlagAdded"].Should().Be(true);
        manager.Flags["FIntSample"].Should().Be(16L);
        manager.Flags.Should().NotContainKey("FFlagTarget");
        manager.Flags.Keys.Should().NotContain(k => string.IsNullOrWhiteSpace(k));
    }

    [Fact]
    [Trait("Feature", "F07")]
    public void F07_FastFlagPresetCatalog_ClampBoundariesAndTextureQualityStringBool_HandledSafely()
    {
        using var sandbox = new TestSandboxPaths();
        var manager = new FastFlagManager(sandbox.GetClientSettingsPath());

        manager.ApplyPreset("UI.FontSizePadding", -5);
        manager.Flags["FIntFontSizePadding"].Should().Be(0L);
        manager.ApplyPreset("UI.FontSizePadding", 100);
        manager.Flags["FIntFontSizePadding"].Should().Be(32L);

        manager.ApplyPreset("System.TargetFps", -10);
        manager.Flags["DFIntTaskSchedulerTargetFps"].Should().Be(0L);
        manager.ApplyPreset("System.TargetFps", 9999);
        manager.Flags["DFIntTaskSchedulerTargetFps"].Should().Be(1000L);

        manager.ApplyPreset("Rendering.FRMQualityOverride", 0);
        manager.Flags["DFIntDebugFRMQualityLevelOverride"].Should().Be(1L);
        manager.ApplyPreset("Rendering.FRMQualityOverride", 99);
        manager.Flags["DFIntDebugFRMQualityLevelOverride"].Should().Be(21L);

        manager.ApplyPreset("Geometry.MeshLOD", 9);
        manager.Flags["DFIntCSGLevelOfDetailSwitchingDistanceStatic"].Should().Be(3L);
        manager.Flags["DFIntCSGLevelOfDetailSwitchingDistanceL34"].Should().Be(250L);

        manager.ApplyPreset("Rendering.TextureQuality", "True");
        manager.Flags["DFFlagTextureQualityOverrideEnabled"].Should().Be(true);
        manager.Flags["DFIntTextureQualityOverride"].Should().Be(3L);

        manager.ApplyPreset("Rendering.TextureQuality", "false");
        manager.Flags.Should().NotContainKey("DFFlagTextureQualityOverrideEnabled");
        manager.Flags.Should().NotContainKey("DFIntTextureQualityOverride");

        manager.ApplyPreset("Rendering.TextureQuality", "true");
        manager.Flags["DFIntTextureQualityOverride"].Should().Be(3L);

        manager.ApplyPreset("Rendering.TextureQuality", 99);
        manager.Flags["DFIntTextureQualityOverride"].Should().Be(3L);

        manager.ApplyPreset("Rendering.TextureQuality", -1);
        manager.Flags.Should().NotContainKey("DFFlagTextureQualityOverrideEnabled");
        manager.Flags.Should().NotContainKey("DFIntTextureQualityOverride");
    }

    [Fact]
    [Trait("Feature", "F07")]
    public async Task F07_FastFlagInspectorService_SnapshotTraversalCorruptAndInvalidGuid_RejectedSafely()
    {
        using var sandbox = new TestSandboxPaths();
        var manager = new FastFlagManager(sandbox.GetClientSettingsPath());
        var inspector = new FastFlagInspectorService(manager, sandbox.SavedFlagProfiles);

        Func<Task> restoreTraversal = () => inspector.RestoreSnapshotAsync("../evil");
        Func<Task> restoreBadGuid = () => inspector.RestoreSnapshotAsync("bad-guid");
        Func<Task> deleteTraversal = () => inspector.DeleteSnapshotAsync("../evil");

        await restoreTraversal.Should().ThrowAsync<ArgumentException>();
        await restoreBadGuid.Should().ThrowAsync<ArgumentException>();
        await deleteTraversal.Should().ThrowAsync<ArgumentException>();

        // Seed ignored and corrupt snapshot files in SavedFlagProfiles
        string validGuid = Guid.NewGuid().ToString("N");
        await File.WriteAllBytesAsync(Path.Combine(sandbox.SavedFlagProfiles, $"{Guid.NewGuid():N}.json"), []);
        await File.WriteAllTextAsync(Path.Combine(sandbox.SavedFlagProfiles, $"{validGuid}.json"), "{corrupt json");
        await File.WriteAllTextAsync(Path.Combine(sandbox.SavedFlagProfiles, "not-a-guid.json"), "{\"Label\":\"X\",\"Flags\":{}}");
        await File.WriteAllTextAsync(Path.Combine(sandbox.SavedFlagProfiles, $"{Guid.NewGuid():N}.json"),
            "{\"Label\":\"Nested\",\"CreatedAtUtc\":\"2026-01-01T00:00:00Z\",\"Flags\":{\"Nested\":{\"a\":1}}}");

        var list = await inspector.ListSnapshotsAsync();
        list.Should().BeEmpty();

        Func<Task> restoreCorrupt = () => inspector.RestoreSnapshotAsync(validGuid);
        await restoreCorrupt.Should().ThrowAsync<JsonException>();
    }

    [Fact]
    [Trait("Feature", "F07")]
    public void F07_FastFlagManager_SaveOnReadOnlyTarget_ThrowsUnauthorizedAccessWithoutCorruptingDisk()
    {
        using var sandbox = new TestSandboxPaths();
        string flagsPath = sandbox.GetClientSettingsPath();
        Directory.CreateDirectory(Path.GetDirectoryName(flagsPath)!);

        byte[] original = Encoding.UTF8.GetBytes("{\n  \"FFlagOriginal\": true\n}");
        File.WriteAllBytes(flagsPath, original);
        File.SetAttributes(flagsPath, File.GetAttributes(flagsPath) | FileAttributes.ReadOnly);

        var manager = new FastFlagManager(flagsPath);
        manager.Load();
        manager.SetFlag("FFlagMutated", true);

        Action saveAct = () => manager.Save();
        saveAct.Should().Throw<UnauthorizedAccessException>();

        File.ReadAllBytes(flagsPath).Should().Equal(original);
        Directory.GetFiles(Path.GetDirectoryName(flagsPath)!, "*.tmp").Should().BeEmpty();
    }

    // =========================================================================
    // Feature #8: ModOverlayEngine, ModPackService & SoundPackResources Boundaries
    // =========================================================================

    [Fact]
    [Trait("Feature", "F08")]
    public async Task F08_ModOverlayEngine_ActiveRobloxPidsAndLockedTarget_AbortsAtomicallyWhileAllowingNoOp()
    {
        using var sandbox = new TestSandboxPaths();
        string versionDir = sandbox.GetVersionDirectory("version-f08-bva-pid-lock");
        Directory.CreateDirectory(versionDir);

        string mod1 = Path.Combine(sandbox.Modifications, "content", "textures", "a_first.png");
        string mod2 = Path.Combine(sandbox.Modifications, "content", "textures", "z_second.png");
        Directory.CreateDirectory(Path.GetDirectoryName(mod1)!);
        await File.WriteAllBytesAsync(mod1, [1, 2, 3]);
        await File.WriteAllBytesAsync(mod2, [4, 5, 6]);

        ModOverlayEngine.EnsureAppSettingsXml(versionDir, "www.roblox.com");
        string dst1 = Path.Combine(versionDir, "content", "textures", "a_first.png");
        string dst2 = Path.Combine(versionDir, "content", "textures", "z_second.png");
        Directory.CreateDirectory(Path.GetDirectoryName(dst1)!);
        await File.WriteAllBytesAsync(dst1, [1, 2, 3]);
        await File.WriteAllBytesAsync(dst2, [4, 5, 6]);

        var engine = new ModOverlayEngine();
        var manifest = new[] { "content/textures/a_first.png", "content/textures/z_second.png" };

        // Identical no-op succeeds even with active PID
        var noop = await engine.ApplyModificationsAsync(
            sandbox.Modifications, versionDir, manifest, packageFileRestorerWithOutcome: null, activeRobloxPids: [9999]);
        noop.Success.Should().BeTrue();
        noop.AppliedCount.Should().Be(0);

        // Mutating mod1 with active PID aborts
        await File.WriteAllBytesAsync(mod1, [9, 9, 9]);
        var pidBlocked = await engine.ApplyModificationsAsync(
            sandbox.Modifications, versionDir, manifest, packageFileRestorerWithOutcome: null, activeRobloxPids: [9999]);
        pidBlocked.Success.Should().BeFalse();
        pidBlocked.AppliedCount.Should().Be(0);
        (await File.ReadAllBytesAsync(dst1)).Should().Equal([1, 2, 3]);

        // Locking dst2 aborts before writing dst1 or creating .backups
        ModApplyResult lockBlocked;
        using (new FileStream(dst2, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            lockBlocked = await engine.ApplyModificationsAsync(
                sandbox.Modifications, versionDir, manifest, packageFileRestorerWithOutcome: null);
        }

        lockBlocked.Success.Should().BeFalse();
        lockBlocked.AppliedCount.Should().Be(0);
        (await File.ReadAllBytesAsync(dst1)).Should().Equal([1, 2, 3]);
        Directory.Exists(Path.Combine(sandbox.Modifications, ".backups")).Should().BeFalse();
    }

    [Fact]
    [Trait("Feature", "F08")]
    public async Task F08_ModPackService_ActiveRobloxPidsAndMissingEnabledPack_ThrowsExpectedExceptions()
    {
        using var sandbox = new TestSandboxPaths();
        string packsDir = Path.Combine(sandbox.Base, "ModPacks");
        string overlayDir = Path.Combine(sandbox.Base, "PackOverlay");
        string packTex = Path.Combine(packsDir, "pack-a", "content", "textures", "tex.png");
        Directory.CreateDirectory(Path.GetDirectoryName(packTex)!);
        await File.WriteAllBytesAsync(packTex, [1, 2, 3]);

        var sound = SoundPackPreset.OldJump;
        var service = new ModPackService(packsDir, overlayDir, () => sound);
        var configs = new[] { new ModPackConfig { Id = "pack-a", Priority = 0, Enabled = true } };

        await service.ApplyOrderedPacksAsync(configs, Array.Empty<int>());
        await service.ApplyOrderedPacksAsync(configs, [4242]); // identical no-op allowed

        sound = SoundPackPreset.OldWalk;
        Func<Task> changedSoundWithPid = () => service.ApplyOrderedPacksAsync(configs, [4242]);
        await changedSoundWithPid.Should().ThrowAsync<IOException>();

        Func<Task> missingPack = () => service.ApplyOrderedPacksAsync(
            [new ModPackConfig { Id = "nonexistent-pack", Priority = 0, Enabled = true }], Array.Empty<int>());
        await missingPack.Should().ThrowAsync<DirectoryNotFoundException>();
    }

    [Fact]
    [Trait("Feature", "F08")]
    public async Task F08_ModOverlayEngine_CacheUnavailableAndUntrustedDomain_PreservesManifestAndSanitizesXml()
    {
        using var sandbox = new TestSandboxPaths();
        string versionDir = sandbox.GetVersionDirectory("version-f08-cache-domain");
        Directory.CreateDirectory(versionDir);

        string target = Path.Combine(versionDir, "content", "textures", "keep.png");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await File.WriteAllBytesAsync(target, [7, 7, 7]);

        var engine = new ModOverlayEngine();
        var result = await engine.ApplyModificationsAsync(
            sandbox.Modifications,
            versionDir,
            new[] { "content/textures/keep.png" },
            (_, _) => Task.FromResult(PackageFileRestoreOutcome.CacheUnavailable),
            robloxDomain: "evil.com/<bad>");

        result.Success.Should().BeTrue();
        result.ManifestedFiles.Should().Contain("content/textures/keep.png");
        File.Exists(target).Should().BeTrue();

        string xml = await File.ReadAllTextAsync(Path.Combine(versionDir, "AppSettings.xml"));
        xml.Should().Contain("http://www.roblox.com");
        xml.Should().NotContain("evil.com");
    }

    [Fact]
    [Trait("Feature", "F08")]
    public async Task F08_ModPackService_PathTraversalAndReparsePointGuards_RejectUnsafePaths()
    {
        using var sandbox = new TestSandboxPaths();
        string versionDir = sandbox.GetVersionDirectory("version-f08-reparse");
        Directory.CreateDirectory(versionDir);

        ModOverlayEngine.TryMapToPackage("../outside", out _, out _).Should().BeFalse();
        ModOverlayEngine.TryMapToPackage(@"C:\rooted\file.png", out _, out _).Should().BeFalse();
        ModOverlayEngine.TryMapToPackage(@"D:\abs\file.png", out _, out _).Should().BeFalse();
        Action traversalVersion = () => sandbox.GetVersionDirectory("../outside");
        traversalVersion.Should().Throw<ArgumentException>();

        // CleanModificationsAsync rejects traversal and rooted entries in manifestedFiles
        string outsideTarget = Path.Combine(sandbox.RootPath, "outside_victim.txt");
        await File.WriteAllTextAsync(outsideTarget, "must-survive");
        await new ModOverlayEngine().CleanModificationsAsync(versionDir, ["../outside_victim.txt", @"\outside_victim.txt", outsideTarget]);
        File.Exists(outsideTarget).Should().BeTrue();

        string externalDir = Path.Combine(sandbox.RootPath, "external_target");
        Directory.CreateDirectory(externalDir);
        await File.WriteAllTextAsync(Path.Combine(externalDir, "secret.png"), "external");

        string junctionPath = Path.Combine(sandbox.Modifications, "junc");
        if (TryCreateNtfsJunction(junctionPath, externalDir))
        {
            var packService = new ModPackService(junctionPath, Path.Combine(sandbox.Base, "PackOverlay"));
            Func<Task> discoverOnJunction = () => packService.DiscoverPacksAsync();
            await discoverOnJunction.Should().ThrowAsync<InvalidDataException>();

            var engine = new ModOverlayEngine();
            var refused = await engine.ApplyModificationsAsync(junctionPath, versionDir);
            refused.Success.Should().BeFalse();
        }
    }

    [Fact]
    [Trait("Feature", "F08")]
    public void F08_SoundPackResources_InvalidEnumAndPreviewOnDefaultCustom_ThrowArgumentOutOfRange()
    {
        using var sandbox = new TestSandboxPaths();
        Action invalidMeta = () => SoundPackResources.GetMetadata((SoundPackPreset)999);
        Action openDefault = () => SoundPackResources.OpenPreview(SoundPackPreset.Default);
        Action openCustom = () => SoundPackResources.OpenPreview(SoundPackPreset.Custom);

        invalidMeta.Should().Throw<ArgumentOutOfRangeException>();
        openDefault.Should().Throw<ArgumentOutOfRangeException>();
        openCustom.Should().Throw<ArgumentOutOfRangeException>();

        SoundPackResources.TryOpenPreview(SoundPackPreset.Default, out var sDefault).Should().BeFalse();
        sDefault.Should().BeNull();
        SoundPackResources.TryOpenPreview(SoundPackPreset.Custom, out var sCustom).Should().BeFalse();
        sCustom.Should().BeNull();

        string jumpTarget = Path.Combine(sandbox.RootPath, "sound_ro", "content", "sounds", "action_jump.mp3");
        Directory.CreateDirectory(Path.GetDirectoryName(jumpTarget)!);
        File.WriteAllBytes(jumpTarget, [1, 2, 3]);
        File.SetAttributes(jumpTarget, FileAttributes.ReadOnly);

        SoundPackResources.Materialize(SoundPackPreset.OldJump, Path.Combine(sandbox.RootPath, "sound_ro"));
        File.ReadAllBytes(jumpTarget).Length.Should().Be((int)SoundPackResources.GetMetadata(SoundPackPreset.OldJump).ByteLength);
    }

    // =========================================================================
    // Feature #9: ExperienceProfileService & ExperienceProfile Boundaries
    // =========================================================================

    [Fact]
    [Trait("Feature", "F09")]
    public async Task F09_ExperienceProfileService_ConstructorAndNullProfile_ThrowsArgumentExceptions()
    {
        using var sandbox = new TestSandboxPaths();
        string flagsPath = sandbox.GetClientSettingsPath();
        var global = new GlobalSettingsManager(sandbox.RobloxGlobalSettings);

        Action a1 = () => new ExperienceProfileService(null!, flagsPath, global, sandbox.Base);
        Action a2 = () => new ExperienceProfileService(() => new Settings(), " ", global, sandbox.Base);
        Action a3 = () => new ExperienceProfileService(() => new Settings(), flagsPath, null!, sandbox.Base);
        Action a4 = () => new ExperienceProfileService(() => new Settings(), flagsPath, global, "");

        a1.Should().Throw<ArgumentNullException>();
        a2.Should().Throw<ArgumentException>();
        a3.Should().Throw<ArgumentNullException>();
        a4.Should().Throw<ArgumentException>();

        var service = new ExperienceProfileService(() => new Settings(), flagsPath, global, sandbox.Base);
        Func<Task> applyNull = () => service.ApplyPreLaunchAsync(null!);
        await applyNull.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    [Trait("Feature", "F09")]
    public async Task F09_ExperienceProfileService_CancelledTokenMidFlight_RollsBackAndReleasesGate()
    {
        using var sandbox = new TestSandboxPaths();
        string flagsPath = sandbox.GetClientSettingsPath("version-f09-cancel");
        var global = new GlobalSettingsManager(sandbox.RobloxGlobalSettings);
        var service = new ExperienceProfileService(() => new Settings(), flagsPath, global, sandbox.Base);

        var profile = new ExperienceProfile
        {
            Id = "p-cancel",
            Name = "Cancel",
            FastFlagOverrides = new Dictionary<string, object> { ["FFlagCancel"] = true }
        };

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Func<Task> act = () => service.ApplyPreLaunchAsync(profile, cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
        File.Exists(flagsPath).Should().BeFalse();

        // Gate must be free for subsequent calls
        using var scope = await service.ApplyPreLaunchAsync(profile);
        File.Exists(flagsPath).Should().BeTrue();
    }

    [Fact]
    [Trait("Feature", "F09")]
    public async Task F09_ExperienceProfileService_CorruptReadOnlyGlobalXmlMidFlight_RollsBackWithoutDestroyingBytesOrReadOnly()
    {
        using var sandbox = new TestSandboxPaths();
        string flagsPath = sandbox.GetClientSettingsPath("version-f09-corrupt-xml");
        Directory.CreateDirectory(Path.GetDirectoryName(flagsPath)!);

        byte[] origFlags = Encoding.UTF8.GetBytes("{\"FFlagKeep\":true}");
        await File.WriteAllBytesAsync(flagsPath, origFlags);
        File.SetAttributes(flagsPath, File.GetAttributes(flagsPath) | FileAttributes.ReadOnly);

        byte[] corruptXml = Encoding.UTF8.GetBytes("<broken xml");
        await File.WriteAllBytesAsync(sandbox.RobloxGlobalSettings, corruptXml);
        File.SetAttributes(sandbox.RobloxGlobalSettings, File.GetAttributes(sandbox.RobloxGlobalSettings) | FileAttributes.ReadOnly);

        var global = new GlobalSettingsManager(sandbox.RobloxGlobalSettings);
        var service = new ExperienceProfileService(() => new Settings(), flagsPath, global, sandbox.Base);
        var profile = new ExperienceProfile
        {
            Id = "p-corrupt-xml",
            Name = "CorruptXml",
            FastFlagOverrides = new Dictionary<string, object> { ["FFlagTemp"] = true },
            ClientSettings = new RobloxClientSettingsProfile { FramerateCap = 120 }
        };

        Func<Task> act = () => service.ApplyPreLaunchAsync(profile);
        await act.Should().ThrowAsync<XmlException>();

        (await File.ReadAllBytesAsync(sandbox.RobloxGlobalSettings)).Should().Equal(corruptXml);
        File.GetAttributes(sandbox.RobloxGlobalSettings).Should().HaveFlag(FileAttributes.ReadOnly);
        Directory.GetFiles(sandbox.Roblox, "*.corrupted.*.bak").Should().BeEmpty();

        (await File.ReadAllBytesAsync(flagsPath)).Should().Equal(origFlags);
        File.GetAttributes(flagsPath).Should().HaveFlag(FileAttributes.ReadOnly);
    }

    [Fact]
    [Trait("Feature", "F09")]
    public async Task F09_ExperienceProfileService_CorruptExistingFlagsAndCorruptOrphanedJournals_RecoverSafely()
    {
        using var sandbox = new TestSandboxPaths();
        string flagsPath = sandbox.GetClientSettingsPath("version-f09-corrupt-flags");
        Directory.CreateDirectory(Path.GetDirectoryName(flagsPath)!);
        await File.WriteAllTextAsync(flagsPath, "{not valid json");

        var global = new GlobalSettingsManager(sandbox.RobloxGlobalSettings);
        var service = new ExperienceProfileService(() => new Settings(), flagsPath, global, sandbox.Base);
        var profile = new ExperienceProfile
        {
            Id = "p-corrupt-flags",
            Name = "CorruptFlags",
            FastFlagOverrides = new Dictionary<string, object> { ["FFlagAdded"] = true }
        };

        using (var scope = await service.ApplyPreLaunchAsync(profile))
        {
            var mgr = new FastFlagManager(flagsPath);
            mgr.Load();
            mgr.GetFlag("FFlagAdded").Should().Be(true);
        }

        (await File.ReadAllTextAsync(flagsPath)).Should().Be("{not valid json");

        // Orphaned corrupt journal quarantined safely
        string globalJournal = Path.Combine(sandbox.Base, "profile-global.json");
        await File.WriteAllTextAsync(globalJournal, "{corrupt journal");
        await service.RecoverAsync();

        File.Exists(globalJournal).Should().BeFalse();
        Directory.GetFiles(sandbox.Base, "profile-global.json.corrupted.*.bak").Should().ContainSingle();
    }

    [Fact]
    [Trait("Feature", "F09")]
    public void F09_ExperienceProfile_Int64PrecisionAndGlobalSettingsClampBoundaries_Preserved()
    {
        using var sandbox = new TestSandboxPaths();
        const long largeInt = 9007199254740993L; // 2^53 + 1

        var store = new SettingsStore(sandbox.SettingsFile);
        store.Prop.ExperienceProfiles.Add(new ExperienceProfile
        {
            Id = "p-int64",
            Name = "Precision",
            FastFlagOverrides = new Dictionary<string, object>
            {
                ["FIntLarge"] = largeInt
            },
            ClientSettings = new RobloxClientSettingsProfile
            {
                MasterVolumePercent = 150,
                QualityLevel = 99,
                FramerateCap = -50
            }
        });
        store.Save();

        var reloaded = new SettingsStore(sandbox.SettingsFile);
        reloaded.Load();
        var loadedProfile = reloaded.Prop.ExperienceProfiles.Single();
        loadedProfile.FastFlagOverrides["FIntLarge"].Should().Be(largeInt);
        loadedProfile.Clone().FastFlagOverrides["FIntLarge"].Should().Be(largeInt);

        var global = new GlobalSettingsManager(sandbox.RobloxGlobalSettings);
        global.ApplyProfile(loadedProfile.ClientSettings!);
        global.Load();

        global.GetValue("//float[@name='MasterVolume']").Should().Be("1");
        global.GetValue("//token[@name='SavedQualityLevel']").Should().Be("10");
        global.GetValue("//int[@name='FramerateCap']").Should().Be("0");

        // Lower bounds
        global.ApplyProfile(new RobloxClientSettingsProfile
        {
            MasterVolumePercent = -20,
            QualityLevel = -5,
            FramerateCap = 0
        });
        global.Load();
        global.GetValue("//float[@name='MasterVolume']").Should().Be("0");
        global.GetValue("//token[@name='SavedQualityLevel']").Should().Be("0");
    }

    private static bool TryCreateNtfsJunction(string linkPath, string targetPath)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c mklink /J \"{linkPath}\" \"{targetPath}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            proc?.WaitForExit(3000);
            return proc?.ExitCode == 0 && Directory.Exists(linkPath);
        }
        catch
        {
            return false;
        }
    }
}
