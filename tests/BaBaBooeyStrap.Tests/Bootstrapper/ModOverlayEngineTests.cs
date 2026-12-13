using System.Text;
using BaBaBooeyStrap.Bootstrapper.Mods;
using BaBaBooeyStrap.Bootstrapper.Mods.Presets;
using FluentAssertions;
using Xunit;

namespace BaBaBooeyStrap.Tests.Bootstrapper;

public sealed class ModOverlayEngineTests : IDisposable
{
    private readonly ModOverlayEngine _engine = new();
    private readonly string _tempDirectory;
    private readonly string _modificationsDir;
    private readonly string _versionDir;

    public ModOverlayEngineTests()
    {
        _tempDirectory = Path.Combine(Path.GetTempPath(), "ModOverlayTests_" + Guid.NewGuid().ToString("N"));
        _modificationsDir = Path.Combine(_tempDirectory, "Modifications");
        _versionDir = Path.Combine(_tempDirectory, "Versions", "version-test");

        Directory.CreateDirectory(_modificationsDir);
        Directory.CreateDirectory(_versionDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDirectory)) Directory.Delete(_tempDirectory, true); } catch { }
    }

    [Fact]
    public async Task ApplyModificationsAsync_MirrorsFilesAndExcludesSpecialFiles()
    {
        // Arrange
        // Valid mod file
        string textureDir = Path.Combine(_modificationsDir, "content", "textures");
        Directory.CreateDirectory(textureDir);
        File.WriteAllBytes(Path.Combine(textureDir, "custom.png"), new byte[] { 1, 2, 3 });

        // Excluded files: README.txt and .lock
        File.WriteAllText(Path.Combine(_modificationsDir, "README.txt"), "Help text");
        File.WriteAllText(Path.Combine(_modificationsDir, "temp.lock"), "Lock file");

        // Dangerous mesh file
        string headDir = Path.Combine(_modificationsDir, "content", "avatar", "heads");
        Directory.CreateDirectory(headDir);
        File.WriteAllText(Path.Combine(headDir, "head.mesh"), "DangerousMeshPayload");

        // Act
        var result = await _engine.ApplyModificationsAsync(_modificationsDir, _versionDir);

        // Assert
        result.Success.Should().BeTrue();
        result.ManifestedFiles.Should().Contain("content/textures/custom.png");
        result.ManifestedFiles.Should().NotContain("README.txt");
        result.ManifestedFiles.Should().NotContain("temp.lock");
        result.ManifestedFiles.Should().NotContain("content/avatar/heads/head.mesh");

        File.Exists(Path.Combine(_versionDir, "content", "textures", "custom.png")).Should().BeTrue();
        File.Exists(Path.Combine(_versionDir, "README.txt")).Should().BeFalse();
        File.Exists(Path.Combine(_versionDir, "temp.lock")).Should().BeFalse();
        File.Exists(Path.Combine(_versionDir, "content", "avatar", "heads", "head.mesh")).Should().BeFalse();

        // Default AppSettings.xml should have been generated
        File.Exists(Path.Combine(_versionDir, "AppSettings.xml")).Should().BeTrue();
    }

    [Fact]
    public async Task ApplyModificationsAsync_ModManifestReconciliation_CleansDeletedMods()
    {
        // Arrange: Previous run applied custom.png and old_mod.txt
        var previousManifest = new List<string> { "content/textures/custom.png", "old_mod.txt" };

        // In version dir, both files currently exist
        string destCustom = Path.Combine(_versionDir, "content", "textures", "custom.png");
        string destOld = Path.Combine(_versionDir, "old_mod.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(destCustom)!);
        File.WriteAllText(destCustom, "CustomTexture");
        File.WriteAllText(destOld, "OldModContent");

        // In modifications folder, user deleted old_mod.txt, only custom.png remains
        string srcCustom = Path.Combine(_modificationsDir, "content", "textures", "custom.png");
        Directory.CreateDirectory(Path.GetDirectoryName(srcCustom)!);
        File.WriteAllText(srcCustom, "CustomTexture");

        // Act
        var result = await _engine.ApplyModificationsAsync(_modificationsDir, _versionDir, previousManifest);

        // Assert: old_mod.txt was detected as removed and deleted
        result.Success.Should().BeTrue();
        File.Exists(destCustom).Should().BeTrue();
        File.Exists(destOld).Should().BeFalse();
    }

    [Fact]
    public void CursorPresetHandler_ApplyPresets_DeploysAndCleansCursors()
    {
        // Act: Apply 2006 preset
        CursorPresetHandler.ApplyCursorPreset(_modificationsDir, CursorPreset.Classic2006);

        // Assert: 2006 cursors deployed
        string arrow = Path.Combine(_modificationsDir, CursorPresetHandler.RelativeArrowCursor);
        string arrowFar = Path.Combine(_modificationsDir, CursorPresetHandler.RelativeArrowFarCursor);
        File.Exists(arrow).Should().BeTrue();
        File.Exists(arrowFar).Should().BeTrue();

        // Act: Reset to Default
        CursorPresetHandler.ApplyCursorPreset(_modificationsDir, CursorPreset.Default);

        // Assert: Cursors deleted to restore originals
        File.Exists(arrow).Should().BeFalse();
        File.Exists(arrowFar).Should().BeFalse();
    }

    [Fact]
    public void DeathSoundPresetHandler_ValidOgg_AppliesAndResetsDeathSound()
    {
        // Arrange: Valid Ogg header
        byte[] validOgg = new byte[] { 0x4F, 0x67, 0x67, 0x53, 0x00, 0x02, 0x00, 0x00 };
        byte[] invalidAudio = Encoding.UTF8.GetBytes("RIFF...WavAudioNotOgg");

        // Act & Assert: Invalid container format rejected
        Action badAct = () => DeathSoundPresetHandler.ApplyDeathSound(invalidAudio, _modificationsDir);
        badAct.Should().Throw<InvalidDataException>();

        // Act: Valid Ogg applied
        DeathSoundPresetHandler.ApplyDeathSound(validOgg, _modificationsDir);
        string oggFile = Path.Combine(_modificationsDir, DeathSoundPresetHandler.RelativeOuchPath);
        File.Exists(oggFile).Should().BeTrue();
        File.ReadAllBytes(oggFile).Should().BeEquivalentTo(validOgg);

        // Act: Reset
        DeathSoundPresetHandler.ResetDeathSound(_modificationsDir);
        File.Exists(oggFile).Should().BeFalse();
    }

    [Fact]
    public void AvatarBackgroundPresetHandler_SetOldAvatarBackground_EnablesAndDisables()
    {
        // Act: Enable
        AvatarBackgroundPresetHandler.SetOldAvatarBackground(true, _modificationsDir);
        string rbxlPath = Path.Combine(_modificationsDir, AvatarBackgroundPresetHandler.RelativeMobileRbxlPath);
        File.Exists(rbxlPath).Should().BeTrue();

        // Act: Disable
        AvatarBackgroundPresetHandler.SetOldAvatarBackground(false, _modificationsDir);
        File.Exists(rbxlPath).Should().BeFalse();
    }

    [Fact]
    public async Task ApplyModificationsAsync_RestoresRootPrefixFlatAndNestedFilesWithoutBackups()
    {
        // Arrange: previous manifest had root-level WebView2Loader.dll and nested locales/en-US.pak from WebView2.zip,
        // plus custom/extra.dll that is NotInPackage, and RobloxPlayerBeta.exe that is protected even if NotInPackage
        string webViewDll = Path.Combine(_versionDir, "WebView2Loader.dll");
        string localePak = Path.Combine(_versionDir, "locales", "en-US.pak");
        string extraDll = Path.Combine(_versionDir, "extra.dll");
        string playerExe = Path.Combine(_versionDir, "RobloxPlayerBeta.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(localePak)!);

        File.WriteAllText(webViewDll, "modded-wv");
        File.WriteAllText(localePak, "modded-locale");
        File.WriteAllText(extraDll, "mod-only-extra");
        File.WriteAllText(playerExe, "real-player-exe");

        var previousManifest = new List<string>
        {
            "WebView2Loader.dll",
            "locales/en-US.pak",
            "extra.dll",
            "RobloxPlayerBeta.exe"
        };

        var probedPackages = new List<(string Pkg, string Rel)>();
        Task<PackageFileRestoreOutcome> Restorer(string pkg, string rel)
        {
            probedPackages.Add((pkg, rel));
            if (pkg.Equals("WebView2.zip", StringComparison.OrdinalIgnoreCase) &&
                (rel.Equals("WebView2Loader.dll", StringComparison.OrdinalIgnoreCase) ||
                 rel.Equals("locales\\en-US.pak", StringComparison.OrdinalIgnoreCase)))
            {
                string dest = Path.Combine(_versionDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.WriteAllText(dest, "original-" + rel);
                return Task.FromResult(PackageFileRestoreOutcome.Restored);
            }
            return Task.FromResult(PackageFileRestoreOutcome.NotInPackage);
        }

        // Act
        var result = await _engine.ApplyModificationsAsync(
            _modificationsDir,
            _versionDir,
            previousManifest,
            Restorer);

        // Assert
        result.Success.Should().BeTrue();
        File.ReadAllText(webViewDll).Should().Be("original-WebView2Loader.dll");
        File.ReadAllText(localePak).Should().Be("original-locales\\en-US.pak");
        File.Exists(extraDll).Should().BeFalse();
        File.Exists(playerExe).Should().BeTrue();
        probedPackages.Should().Contain(("WebView2.zip", "locales\\en-US.pak"));

        // Verify TryMapToPackage & GetCandidatePackages
        ModOverlayEngine.TryMapToPackage("locales/en-US.pak", out string? pkgName, out string? sub).Should().BeTrue();
        pkgName.Should().Be("RobloxApp.zip");
        sub.Should().Be("locales\\en-US.pak");
        ModOverlayEngine.GetCandidatePackages("locales/en-US.pak").Select(c => c.PackageName)
            .Should().Contain(new[] { "RobloxApp.zip", "redist.zip", "WebView2.zip" });
    }

    [Fact]
    public async Task ApplyModificationsAsync_LegacyTwoArgRestorer_IteratesRootPrefixCandidatesSafely()
    {
        string localePak = Path.Combine(_versionDir, "locales", "en-US.pak");
        Directory.CreateDirectory(Path.GetDirectoryName(localePak)!);
        File.WriteAllText(localePak, "modded-locale");

        var calls = new List<(string Pkg, string Rel)>();
        Task LegacyRestorer(string pkg, string rel)
        {
            calls.Add((pkg, rel));
            if (pkg.Equals("WebView2.zip", StringComparison.OrdinalIgnoreCase))
            {
                File.WriteAllText(localePak, "restored-from-webview2");
            }
            return Task.CompletedTask;
        }

        var result = await _engine.ApplyModificationsAsync(
            _modificationsDir,
            _versionDir,
            new[] { "locales/en-US.pak" },
            LegacyRestorer);

        result.Success.Should().BeTrue();
        File.ReadAllText(localePak).Should().Be("restored-from-webview2");
        calls.Should().Contain(("WebView2.zip", "locales\\en-US.pak"));
        // Stops once restored rather than probing remaining root packages unnecessarily
        calls.Last().Pkg.Should().Be("WebView2.zip");
    }

    [Fact]
    public async Task ApplyModificationsAsync_LegacyTwoArgRestorer_DoesNotIncrementRestoredCountWhenNoCandidateRestores()
    {
        string localePak = Path.Combine(_versionDir, "locales", "en-US.pak");
        Directory.CreateDirectory(Path.GetDirectoryName(localePak)!);
        File.WriteAllText(localePak, "modded-locale");

        var calls = new List<(string Pkg, string Rel)>();
        Task NoOpLegacyRestorer(string pkg, string rel)
        {
            calls.Add((pkg, rel));
            return Task.CompletedTask;
        }

        var result = await _engine.ApplyModificationsAsync(
            _modificationsDir,
            _versionDir,
            new[] { "locales/en-US.pak" },
            NoOpLegacyRestorer);

        result.Success.Should().BeTrue();
        result.RestoredCount.Should().Be(0);
        calls.Should().NotBeEmpty();
        File.ReadAllText(localePak).Should().Be("modded-locale");
    }

    [Fact]
    public async Task ApplyModificationsAsync_CacheUnavailablePreservesManifestEntry()
    {
        string target = Path.Combine(_versionDir, "content", "textures", "keep.png");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "mod-bytes");

        var result = await _engine.ApplyModificationsAsync(
            _modificationsDir,
            _versionDir,
            new[] { "content/textures/keep.png" },
            (_, _) => Task.FromResult(PackageFileRestoreOutcome.CacheUnavailable));

        result.Success.Should().BeTrue();
        File.Exists(target).Should().BeTrue();
        result.ManifestedFiles.Should().Contain("content/textures/keep.png");
    }

    [Fact]
    public async Task ApplyModificationsAsync_LockedTargetFile_AbortsAtomicallyWithoutTouchingEarlierFilesOrBackups()
    {
        // Arrange: two mod files where the second target in versionDir is locked
        string mod1 = Path.Combine(_modificationsDir, "content", "textures", "a_first.png");
        string mod2 = Path.Combine(_modificationsDir, "content", "textures", "z_second.png");
        Directory.CreateDirectory(Path.GetDirectoryName(mod1)!);
        File.WriteAllText(mod1, "new-first");
        File.WriteAllText(mod2, "new-second");

        string dst1 = Path.Combine(_versionDir, "content", "textures", "a_first.png");
        string dst2 = Path.Combine(_versionDir, "content", "textures", "z_second.png");
        Directory.CreateDirectory(Path.GetDirectoryName(dst1)!);
        File.WriteAllText(dst1, "original-first");
        File.WriteAllText(dst2, "original-second");

        using (var lockHandle = new FileStream(dst2, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var result = await _engine.ApplyModificationsAsync(
                _modificationsDir,
                _versionDir,
                previousManifest: null,
                packageFileRestorerWithOutcome: null);

            result.Success.Should().BeFalse();
            result.AppliedCount.Should().Be(0);
            result.RestoredCount.Should().Be(0);
            result.ErrorMessage.Should().Contain("z_second.png");
        }

        // First file must be untouched and .backups must not have been created
        File.ReadAllText(dst1).Should().Be("original-first");
        File.ReadAllText(dst2).Should().Be("original-second");
        Directory.Exists(Path.Combine(_modificationsDir, ".backups")).Should().BeFalse();
    }

    [Fact]
    public async Task ApplyModificationsAsync_ActiveRobloxPids_AbortsWhenMutatingButAllowsNoOp()
    {
        string modFile = Path.Combine(_modificationsDir, "content", "textures", "a.png");
        Directory.CreateDirectory(Path.GetDirectoryName(modFile)!);
        File.WriteAllBytes(modFile, [1, 2, 3]);

        // Pre-write AppSettings.xml and matching mod file so first check is a no-op
        ModOverlayEngine.EnsureAppSettingsXml(_versionDir, "www.roblox.com");
        string dstFile = Path.Combine(_versionDir, "content", "textures", "a.png");
        Directory.CreateDirectory(Path.GetDirectoryName(dstFile)!);
        File.WriteAllBytes(dstFile, [1, 2, 3]);

        var noopResult = await _engine.ApplyModificationsAsync(
            _modificationsDir,
            _versionDir,
            new[] { "content/textures/a.png" },
            packageFileRestorerWithOutcome: null,
            activeRobloxPids: new[] { 9999 });

        noopResult.Success.Should().BeTrue();
        noopResult.AppliedCount.Should().Be(0);

        // Now modify the mod file -> mutation is required -> must abort when PID is active
        File.WriteAllBytes(modFile, [9, 9, 9]);
        var blockedResult = await _engine.ApplyModificationsAsync(
            _modificationsDir,
            _versionDir,
            new[] { "content/textures/a.png" },
            packageFileRestorerWithOutcome: null,
            activeRobloxPids: new[] { 9999 });

        blockedResult.Success.Should().BeFalse();
        blockedResult.AppliedCount.Should().Be(0);
        File.ReadAllBytes(dstFile).Should().Equal([1, 2, 3]);
    }

    [Fact]
    public async Task ApplyModificationsAsync_PackOverlayWithTrailingSeparator_MergesAndFiltersAssets()
    {
        string packOverlay = Path.Combine(_tempDirectory, "PackOverlay") + Path.DirectorySeparatorChar;
        string packSound = Path.Combine(packOverlay, "content", "sounds", "action_jump.mp3");
        string ignoredNonAsset = Path.Combine(packOverlay, "evil.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(packSound)!);
        File.WriteAllBytes(packSound, [10, 20]);
        File.WriteAllBytes(ignoredNonAsset, [0x4D, 0x5A]);

        var result = await _engine.ApplyModificationsAsync(
            _modificationsDir,
            _versionDir,
            previousManifest: null,
            packageFileRestorerWithOutcome: null,
            packOverlayFolder: packOverlay);

        result.Success.Should().BeTrue();
        result.ManifestedFiles.Should().Contain("content/sounds/action_jump.mp3");
        result.ManifestedFiles.Should().NotContain("evil.exe");
        File.Exists(Path.Combine(_versionDir, "content", "sounds", "action_jump.mp3")).Should().BeTrue();
        File.Exists(Path.Combine(_versionDir, "evil.exe")).Should().BeFalse();
    }
}
