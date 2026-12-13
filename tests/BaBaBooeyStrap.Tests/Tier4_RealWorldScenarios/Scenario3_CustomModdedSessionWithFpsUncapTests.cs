using System.IO;
using System.Text;
using BaBaBooeyStrap.App.Services.Pipeline;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Bootstrapper.Mods;
using BaBaBooeyStrap.Bootstrapper.Mods.Presets;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core.FastFlags;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Window;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;
using FluentAssertions;
using Xunit;

namespace BaBaBooeyStrap.Tests.Tier4_RealWorldScenarios;

[Trait("Tier", "Tier4")]
[Trait("Requirement", "R3")]
[Trait("Feature", "F07")]
[Trait("Feature", "F08")]
public sealed class Scenario3_CustomModdedSessionWithFpsUncapTests
{
    [Fact]
    public void Scenario3_FullAssetModdingAndOverlay_MirrorsFontsAudioAndCursorsSafely()
    {
        // 1. Arrange Base Installation
        using var env = new MockRobloxEnvironment();
        string versionDir = env.CreateDummyRobloxInstallation("version-mod-test");
        env.CreateSampleGlobalBasicSettingsXml(fpsCap: 60);

        // 2. Validate & Write Mod Assets
        byte[] ttfBytes = new byte[] { 0x00, 0x01, 0x00, 0x00, 0x11, 0x22, 0x33, 0x44 };
        FontValidator.IsValidFont(ttfBytes).Should().BeTrue();
        string fontDest = Path.Combine(env.ModificationsPath, "content", "fonts", "CustomFont.ttf");
        Directory.CreateDirectory(Path.GetDirectoryName(fontDest)!);
        File.WriteAllBytes(fontDest, ttfBytes);

        byte[] oggBytes = new byte[] { 0x4F, 0x67, 0x67, 0x53, 0x00, 0x02, 0x00, 0x00 };
        DeathSoundPresetHandler.IsValidOgg(oggBytes).Should().BeTrue();
        DeathSoundPresetHandler.ApplyDeathSound(oggBytes, env.ModificationsPath);

        CursorPresetHandler.ApplyCursorPreset(env.ModificationsPath, CursorPreset.Classic2006);

        // 3. Mirror Modifications Overlay into Version Folder (F13)
        var manifest = ModOverlayEngine.ApplyModifications(env.ModificationsPath, versionDir);
        manifest.Count.Should().BeGreaterThanOrEqualTo(3);

        File.Exists(Path.Combine(versionDir, "content", "fonts", "CustomFont.ttf")).Should().BeTrue();
        File.Exists(Path.Combine(versionDir, "content", "sounds", "ouch.ogg")).Should().BeTrue();
        File.Exists(Path.Combine(versionDir, "content", "textures", "Cursors", "KeyboardMouse", "ArrowCursor.png")).Should().BeTrue();

        // 4. Configure FastFlags (F12)
        string clientSettingsJson = Path.Combine(versionDir, "ClientSettings", "ClientAppSettings.json");
        var ffManager = new FastFlagManager(clientSettingsJson);
        ffManager.ApplyPreset("MSAA", 8);
        ffManager.ApplyPreset("Vulkan", true);
        ffManager.Save();

        // 5. Global Settings FPS Uncap & Read-Only Lock (F15)
        GlobalSettingsManager.SetFramerateCap(env.GlobalSettingsXmlPath, 240, lockReadOnly: true);
        var attr = File.GetAttributes(env.GlobalSettingsXmlPath);
        attr.HasFlag(FileAttributes.ReadOnly).Should().BeTrue();

        // Verify Read-Only prevents direct write
        var writeAction = () => File.WriteAllText(env.GlobalSettingsXmlPath, "corrupted");
        writeAction.Should().Throw<UnauthorizedAccessException>();

        // 6. Window Manipulation Hooks (F18)
        using var testWin = new E2eNativeTestWindow("OriginalRobloxTitle", visible: true);
        using var winService = new WindowManipulationService(new Win32WindowInterop());
        winService.SetCustomTitle(testWin.Hwnd, "BaBaBooeyStrap [FPS: 240] [Mods: Active]", new Dictionary<string, string>()).Should().BeTrue();
        winService.SetBorderlessFullscreen(testWin.Hwnd, true, 0, 0, 1920, 1080).Should().BeTrue();
        testWin.GetTitle().Should().Be("BaBaBooeyStrap [FPS: 240] [Mods: Active]");

        // 7. Mod Cleanup Reversion (F13)
        ModOverlayEngine.CleanModifications(versionDir, manifest);
        File.Exists(Path.Combine(versionDir, "content", "fonts", "CustomFont.ttf")).Should().BeFalse();
        File.Exists(Path.Combine(versionDir, "RobloxPlayerBeta.exe")).Should().BeTrue(); // Base binary preserved!
    }

    [Fact]
    public void Scenario3_NativeFpsUncap_EditsXmlAndEnforcesReadOnlyProtectionAgainstReset()
    {
        using var env = new MockRobloxEnvironment();
        env.CreateSampleGlobalBasicSettingsXml(fpsCap: 60);

        // 1. Set Framerate cap to 240 and lock read-only
        GlobalSettingsManager.SetFramerateCap(env.GlobalSettingsXmlPath, 240, lockReadOnly: true);

        File.Exists(env.GlobalSettingsXmlPath).Should().BeTrue();
        var attr = File.GetAttributes(env.GlobalSettingsXmlPath);
        attr.HasFlag(FileAttributes.ReadOnly).Should().BeTrue();

        string content = File.ReadAllText(env.GlobalSettingsXmlPath);
        content.Should().Contain("240");

        // Direct overwrite fails while locked
        var writeAttempt = () => File.WriteAllText(env.GlobalSettingsXmlPath, "overwrite");
        writeAttempt.Should().Throw<UnauthorizedAccessException>();

        // 2. GlobalSettingsManager unlocks, modifies, and restores read-only protection seamlessly
        GlobalSettingsManager.SetFramerateCap(env.GlobalSettingsXmlPath, 165);

        var attrRestored = File.GetAttributes(env.GlobalSettingsXmlPath);
        attrRestored.HasFlag(FileAttributes.ReadOnly).Should().BeTrue();

        string updatedContent = File.ReadAllText(env.GlobalSettingsXmlPath);
        updatedContent.Should().Contain("165");

        // 3. Explicit removal of read-only allows external direct write
        File.SetAttributes(env.GlobalSettingsXmlPath, attrRestored & ~FileAttributes.ReadOnly);
        File.WriteAllText(env.GlobalSettingsXmlPath, "<roblox><Item class=\"GlobalBasicSettings\"><Properties><int name=\"FramerateCap\">120</int></Properties></Item></roblox>");
        File.ReadAllText(env.GlobalSettingsXmlPath).Should().Contain("120");
    }

    [Fact]
    public void Scenario3_WindowManipulation_AppliesCustomTitleAndBorderlessFullscreenState()
    {
        using var testWindow = new E2eNativeTestWindow("BaBaBooeyStrap_BaseWin", x: 50, y: 50, width: 1024, height: 768, visible: true);
        using var winService = new WindowManipulationService(new Win32WindowInterop());

        string customTitle = "BaBaBooeyStrap - Client Instance #1 [Target FPS: 240]";
        bool titleResult = winService.SetCustomTitle(testWindow.Hwnd, customTitle, new Dictionary<string, string>());
        titleResult.Should().BeTrue();
        testWindow.GetTitle().Should().Be(customTitle);

        // Apply borderless fullscreen state
        bool borderlessApplied = winService.SetBorderlessFullscreen(testWindow.Hwnd, true, 0, 0, 1920, 1080);
        borderlessApplied.Should().BeTrue();
        testWindow.GetWindowRect().Width.Should().Be(1920);
        testWindow.GetWindowRect().Height.Should().Be(1080);
        uint borderlessStyle = unchecked((uint)User32.GetWindowLongPtr(testWindow.Hwnd, User32.GWL_STYLE).ToInt64());
        (borderlessStyle & User32.WS_POPUP).Should().Be(User32.WS_POPUP);
        (borderlessStyle & User32.WS_CAPTION).Should().Be(0u);

        // Restore windowed state
        bool windowedRestored = winService.SetBorderlessFullscreen(testWindow.Hwnd, false);
        windowedRestored.Should().BeTrue();
        testWindow.GetWindowRect().Width.Should().Be(1024);
        testWindow.GetWindowRect().Height.Should().Be(768);
        uint restoredStyle = unchecked((uint)User32.GetWindowLongPtr(testWindow.Hwnd, User32.GWL_STYLE).ToInt64());
        (restoredStyle & User32.WS_CAPTION).Should().Be(User32.WS_CAPTION);
    }

    [Fact]
    public void Scenario3_ModCleanReversion_RemovesOverlayFilesWithoutDamagingBaseBinaries()
    {
        using var env = new MockRobloxEnvironment();
        string versionDir = env.CreateDummyRobloxInstallation("version-clean-reversion");

        // Base binary and texture
        string baseExe = Path.Combine(versionDir, "RobloxPlayerBeta.exe");
        string baseTexture = Path.Combine(versionDir, "content", "textures", "default_icon.png");
        Directory.CreateDirectory(Path.GetDirectoryName(baseTexture)!);
        File.WriteAllText(baseTexture, "base_texture_data");

        // Mod overlay files in Modifications folder
        string modTexture = Path.Combine(env.ModificationsPath, "content", "textures", "custom_cursor.png");
        string modFont = Path.Combine(env.ModificationsPath, "content", "fonts", "custom_hud.ttf");
        Directory.CreateDirectory(Path.GetDirectoryName(modTexture)!);
        Directory.CreateDirectory(Path.GetDirectoryName(modFont)!);
        File.WriteAllText(modTexture, "mod_cursor_data");
        File.WriteAllText(modFont, "mod_font_data");

        // Apply mods
        var manifest = ModOverlayEngine.ApplyModifications(env.ModificationsPath, versionDir);
        manifest.Should().HaveCount(2);

        string deployedModTexture = Path.Combine(versionDir, "content", "textures", "custom_cursor.png");
        string deployedModFont = Path.Combine(versionDir, "content", "fonts", "custom_hud.ttf");
        File.Exists(deployedModTexture).Should().BeTrue();
        File.Exists(deployedModFont).Should().BeTrue();

        // Clean mods
        ModOverlayEngine.CleanModifications(versionDir, manifest);

        // Mod files removed
        File.Exists(deployedModTexture).Should().BeFalse();
        File.Exists(deployedModFont).Should().BeFalse();

        // Base binary and base texture remain intact
        File.Exists(baseExe).Should().BeTrue();
        File.Exists(baseTexture).Should().BeTrue();
        File.ReadAllText(baseTexture).Should().Be("base_texture_data");
    }

    [Fact]
    public async Task Scenario3_ModularModPacks_SoundPack_FastFlagSnapshotAndModsApplicationStep_EndToEnd()
    {
        using var sandbox = new TestSandboxPaths();
        const string versionGuid = "version-s3-modular-e2e";
        string versionDir = sandbox.GetVersionDirectory(versionGuid);
        Directory.CreateDirectory(versionDir);

        // 1. Configure FastFlags via Catalog + Inspector + Snapshot Rollback (F07)
        string modFlagsPath = sandbox.GetClientSettingsPath();
        var ffManager = new FastFlagManager(modFlagsPath);
        ffManager.ApplyPreset("Rendering.Mode.D3D11", true);
        ffManager.ApplyPreset("Rendering.MSAA", 4);
        ffManager.Save();

        var inspector = new FastFlagInspectorService(ffManager, sandbox.SavedFlagProfiles);
        var baselineSnapshot = await inspector.CreateSnapshotAsync("S3-Baseline");

        var proposed = new Dictionary<string, object?>
        {
            ["FFlagDebugGraphicsPreferVulkan"] = true,
            ["DFFlagDebugPauseVoxelizer"] = true,
            ["FIntDebugForceMSAASamples"] = 8
        };
        var diff = inspector.ComputeDiff(ffManager.Flags.ToDictionary(k => k.Key, v => (object?)v.Value), proposed);
        diff.Should().Contain(d => d.Key == "FFlagDebugGraphicsPreferVulkan" && d.Kind == FastFlagDiffKind.Added);
        diff.Should().Contain(d => d.Key == "FIntDebugForceMSAASamples" && d.Kind == FastFlagDiffKind.Modified);
        inspector.InspectFlag("DFFlagDebugPauseVoxelizer", true).SafetyLevel.Should().Be(FastFlagSafetyLevel.VisualRisky);

        // Mutate flags, save, then restore snapshot back to D3D11 + MSAA=4
        ffManager.SetPresetEnum("Rendering.Mode", "Vulkan", true);
        ffManager.ApplyPreset("Rendering.MSAA", 8);
        ffManager.Save();

        await inspector.RestoreSnapshotAsync(baselineSnapshot.SnapshotId);
        ffManager.Save();
        ffManager.Flags.Should().ContainKey("FFlagDebugGraphicsPreferD3D11");
        ffManager.Flags.Should().NotContainKey("FFlagDebugGraphicsPreferVulkan");
        ffManager.Flags["FIntDebugForceMSAASamples"].Should().Be(4L);

        // 2. Seed two conflicting ModPacks + a loose user mod in Modifications (F08)
        string packsDir = Path.Combine(sandbox.Base, "ModPacks");
        string packLow = Path.Combine(packsDir, "pack-low");
        string packHigh = Path.Combine(packsDir, "pack-high");
        Directory.CreateDirectory(Path.Combine(packLow, "content", "textures"));
        Directory.CreateDirectory(Path.Combine(packHigh, "content", "textures"));
        await File.WriteAllBytesAsync(Path.Combine(packLow, "content", "textures", "sky.png"), [1, 1, 1]);
        await File.WriteAllBytesAsync(Path.Combine(packHigh, "content", "textures", "sky.png"), [9, 9, 9]);

        string looseFont = Path.Combine(sandbox.Modifications, "content", "fonts", "Custom.ttf");
        Directory.CreateDirectory(Path.GetDirectoryName(looseFont)!);
        await File.WriteAllBytesAsync(looseFont, [0x00, 0x01, 0x00, 0x00, 0x01, 0x02]);

        var appSettings = new Settings
        {
            UseFastFlagManager = true,
            SelectedSoundPack = SoundPackPreset.OldJump,
            ModPacks =
            [
                new ModPackConfig { Id = "pack-low", Priority = 1, Enabled = true },
                new ModPackConfig { Id = "pack-high", Priority = 10, Enabled = true }
            ]
        };

        var packService = new ModPackService(packsDir, Path.Combine(sandbox.Base, "PackOverlay"), () => appSettings.SelectedSoundPack);
        var conflicts = await packService.DetectConflictsAsync(appSettings.ModPacks);
        conflicts.Should().ContainSingle(c => c.RelativePath == "content/textures/sky.png" && c.WinningPackId == "pack-high");

        // 3. Execute ModsApplicationStep into versionDir
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);
        var step = new ModsApplicationStep(sandbox, robloxStateMgr, Logger.Current);
        var ctx = new BootstrapPipelineContext(new LaunchSettings(), appSettings, isStudio: false)
        {
            TargetVersionDirectory = versionDir
        };
        await step.ExecuteAsync(ctx);
        ctx.FailureReason.Should().BeNull();

        // 4. Verify PackOverlay winner, OldJump sound pack, loose font, and typed ClientAppSettings.json (excluded from ModManifest)
        (await File.ReadAllBytesAsync(Path.Combine(versionDir, "content", "textures", "sky.png"))).Should().Equal([9, 9, 9]);
        File.Exists(Path.Combine(versionDir, "content", "sounds", "action_jump.mp3")).Should().BeTrue();
        File.Exists(Path.Combine(versionDir, "content", "fonts", "Custom.ttf")).Should().BeTrue();

        string deployedFlagsPath = sandbox.GetClientSettingsPath(versionGuid);
        using var deployedDoc = JsonDocument.Parse(await File.ReadAllTextAsync(deployedFlagsPath));
        deployedDoc.RootElement.GetProperty("FFlagDebugGraphicsPreferD3D11").ValueKind.Should().Be(JsonValueKind.True);
        deployedDoc.RootElement.GetProperty("FIntDebugForceMSAASamples").GetInt64().Should().Be(4L);

        robloxStateMgr.Prop.ModManifest.Should().Contain("content/textures/sky.png");
        robloxStateMgr.Prop.ModManifest.Should().Contain("content/sounds/action_jump.mp3");
        robloxStateMgr.Prop.ModManifest.Should().Contain("content/fonts/Custom.ttf");
        robloxStateMgr.Prop.ModManifest.Should().NotContain("ClientSettings/ClientAppSettings.json");
    }
}
