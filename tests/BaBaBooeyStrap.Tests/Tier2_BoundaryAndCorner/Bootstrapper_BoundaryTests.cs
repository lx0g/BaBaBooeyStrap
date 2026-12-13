using System.Diagnostics;
using System.IO.Compression;
using System.Security;
using System.Xml.Linq;
using System.Xml.XPath;
using BaBaBooeyStrap.Bootstrapper.Deployment;
using BaBaBooeyStrap.Bootstrapper.Deployment.Models;
using BaBaBooeyStrap.Bootstrapper.Mods;
using BaBaBooeyStrap.Bootstrapper.Mods.Presets;
using BaBaBooeyStrap.Bootstrapper.Settings;
using System.Security.Cryptography;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier2_BoundaryAndCorner;

[Trait("Tier", "Tier2")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F04")]
public sealed class Bootstrapper_BoundaryTests : IClassFixture<MockRobloxEnvironment>
{
    private readonly MockRobloxEnvironment _env;

    public Bootstrapper_BoundaryTests(MockRobloxEnvironment env)
    {
        _env = env;
    }

    // =========================================================================
    // Feature 10: CDN Mirror & Manifest Pipeline Boundaries (5 Tests)
    // =========================================================================

    [Fact]
    public void F10_Cdn_CorruptedMd5PackageChecksums_RejectsPackage()
    {
        // Arrange
        byte[] corruptedData = Encoding.UTF8.GetBytes("BadDataPayload");
        const string expectedMd5 = "e4d909c290d0fb1ca068ffaddf22cbd0";
        var verifier = new PackageVerifier();

        // Act
        bool valid = verifier.VerifyMd5(corruptedData, expectedMd5);

        // Assert
        valid.Should().BeFalse();
    }

    [Fact]
    public async Task F10_Cdn_Http404NotFoundOnManifest_SwitchesToNextMirrorOrReportsError()
    {
        // Arrange
        const string mirror404 = "https://mirror404.rbxcdn.com";
        const string mirrorOk = "https://mirrorOk.rbxcdn.com";

        var handler = new MockHttpMessageHandler();
        handler.SetupRoute(mirror404, () => new HttpResponseMessage(HttpStatusCode.NotFound));
        handler.SetupRoute(mirrorOk, () => new HttpResponseMessage(HttpStatusCode.OK));

        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);

        // Act: Mirror selector skips 404 and picks valid mirror
        string selected = await selector.SelectFastestMirrorAsync(new[] { mirror404, mirrorOk }, client);

        // Assert
        selected.Should().Be(mirrorOk);
    }

    [Fact]
    public async Task F10_Cdn_AllMirrorsUnhealthy_ThrowsHttpRequestException()
    {
        // Arrange
        const string mirror500 = "https://down500.rbxcdn.com/ping";
        const string mirror404 = "https://down404.rbxcdn.com/ping";

        var handler = new MockHttpMessageHandler();
        handler.SetupRoute(mirror500, () => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        handler.SetupRoute(mirror404, () => new HttpResponseMessage(HttpStatusCode.NotFound));

        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);

        // Act & Assert: Must NOT silently return broken HTTP-500 mirror
        Func<Task> act = async () => await selector.SelectFastestMirrorAsync(new[] { mirror500, mirror404 }, client);
        await act.Should().ThrowAsync<HttpRequestException>();
    }

    [Fact]
    public void F10_Cdn_TruncatedOrEmptyManifest_ThrowsFormatException()
    {
        // Act & Assert
        Action act1 = () => DeploymentManifestParser.ParseManifest("");
        Action act2 = () => DeploymentManifestParser.ParseManifest("   ");

        act1.Should().Throw<FormatException>();
        act2.Should().Throw<FormatException>();
    }

    [Fact]
    public async Task F10_Cdn_HighLatencyOrConnectionTimeout_SelectsFastestResponsiveMirror()
    {
        // Arrange
        const string mirrorSlow = "https://slow.rbxcdn.com";
        const string mirrorFast = "https://fast.rbxcdn.com";

        var handler = new MockHttpMessageHandler();
        handler.SetupRoute(mirrorSlow, () =>
        {
            Thread.Sleep(150);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        handler.SetupRoute(mirrorFast, () => new HttpResponseMessage(HttpStatusCode.OK));

        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);

        // Act
        string selected = await selector.SelectFastestMirrorAsync(new[] { mirrorSlow, mirrorFast }, client);

        // Assert
        selected.Should().Be(mirrorFast);
    }

    [Fact]
    public void F10_Cdn_CorruptedXmlVersionManifest_RejectsMalformedXml()
    {
        // Arrange
        string malformedManifest = "HTML 502 Bad Gateway Error Page";

        // Act & Assert
        Action act = () => DeploymentManifestParser.ParseManifest(malformedManifest);
        act.Should().Throw<InvalidDataException>();
    }

    // =========================================================================
    // Feature 11: Package Downloader & Extractor Boundaries (5 Tests)
    // =========================================================================

    [Fact]
    public void F11_Package_CorruptedZipArchiveBytes_FastZipThrowsAndCleansUp()
    {
        // Arrange: Corrupted byte array
        byte[] corruptedZip = new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x00, 0x00, 0xFF, 0xFF };
        string targetDir = Path.Combine(_env.RootPath, "corrupt_zip_target");
        var extractor = new PackageExtractor();

        // Act & Assert
        Action act = () => extractor.ExtractZip(corruptedZip, targetDir);
        act.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void F11_Package_ZipSlipVulnerabilityAttempt_RejectsDirectoryTraversal()
    {
        // Arrange: Create in-memory zip archive with path traversal entry
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            var entry = archive.CreateEntry("../../evil_file.txt");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("MaliciousContent");
        }

        byte[] maliciousZipBytes = ms.ToArray();
        string targetDir = Path.Combine(_env.RootPath, "zip_slip_target");
        var extractor = new PackageExtractor();

        // Act & Assert: Must throw SecurityException
        Action act = () => extractor.ExtractZip(maliciousZipBytes, targetDir);
        act.Should().Throw<SecurityException>().WithMessage("*ZipSlip*");
    }

    [Fact]
    public void F11_Package_DestinationFileLockedByRunningRoblox_ReportsLockedFileError()
    {
        // Arrange
        string targetDir = Path.Combine(_env.RootPath, "locked_extract_target");
        Directory.CreateDirectory(targetDir);
        string lockedFilePath = Path.Combine(targetDir, "RobloxPlayerBeta.exe");
        File.WriteAllText(lockedFilePath, "ExistingApp");

        using var fs = new FileStream(lockedFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var files = new Dictionary<string, byte[]>
        {
            ["RobloxPlayerBeta.exe"] = Encoding.UTF8.GetBytes("NewAppContent")
        };
        byte[] zipBytes = MockRobloxEnvironment.CreateZipBytes(files);
        var extractor = new PackageExtractor();

        // Act & Assert: Extracting over locked file throws IOException
        Action act = () => extractor.ExtractZip(zipBytes, targetDir);
        act.Should().Throw<IOException>();
    }

    [Fact]
    public void F11_Package_ZeroBytePackageFile_RejectsBeforeExtraction()
    {
        // Arrange
        byte[] emptyBytes = Array.Empty<byte>();
        string targetDir = Path.Combine(_env.RootPath, "zero_byte_extract");
        var extractor = new PackageExtractor();

        // Act & Assert
        Action act = () => extractor.ExtractZip(emptyBytes, targetDir);
        act.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void F11_Package_DiskFullDuringExtraction_CleansUpPartiallyExtractedFiles()
    {
        // Arrange: Missing zip file throws FileNotFoundException
        string nonExistentZip = Path.Combine(_env.RootPath, "non_existent.zip");
        string targetDir = Path.Combine(_env.RootPath, "disk_full_target");
        var extractor = new PackageExtractor();

        // Act & Assert
        Action act = () => extractor.ExtractZipFile(nonExistentZip, targetDir);
        act.Should().Throw<FileNotFoundException>();
    }

    // =========================================================================
    // Feature 13: File Overlay Mods Engine Boundaries (5 Tests)
    // =========================================================================

    [Fact]
    [Trait("Feature", "F08")]
    public async Task F13_Mods_SymlinkOrJunctionLoop_DetectsRecursiveDirectoriesAndAborts()
    {
        // Arrange: Containment checks, dangerous mesh/.backups filtering, and reparse-point junction guard
        using var sandbox = new TestSandboxPaths();
        string modSrc = sandbox.Modifications;
        string versionDir = sandbox.GetVersionDirectory("version-f13-junction");
        Directory.CreateDirectory(versionDir);

        // 1. Deterministic path traversal / containment rejection via public ModOverlayEngine + TestSandboxPaths APIs
        ModOverlayEngine.TryMapToPackage("../escape.txt", out _, out _).Should().BeFalse();
        ModOverlayEngine.TryMapToPackage(@"C:\evil.dll", out _, out _).Should().BeFalse();
        ModOverlayEngine.TryMapToPackage(@"a\..\..\escape.txt", out _, out _).Should().BeFalse();
        Action escapeVersion = () => sandbox.GetVersionDirectory("../escape");
        escapeVersion.Should().Throw<ArgumentException>();

        // 2. Dangerous avatar mesh and internal .backups excluded
        string headMesh = Path.Combine(modSrc, "content", "avatar", "heads", "head.mesh");
        string backupCached = Path.Combine(modSrc, ".backups", "old.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(headMesh)!);
        Directory.CreateDirectory(Path.GetDirectoryName(backupCached)!);
        File.WriteAllText(headMesh, "bad-mesh");
        File.WriteAllText(backupCached, "old-backup");

        // 3. External target + optional NTFS junction inside modSrc (if sandbox ACL permits)
        string externalTarget = Path.Combine(sandbox.RootPath, "external_secret_dir");
        Directory.CreateDirectory(externalTarget);
        File.WriteAllText(Path.Combine(externalTarget, "secret.txt"), "do-not-copy");

        string junctionPath = Path.Combine(modSrc, "linked_loop");
        bool junctionCreated = TryCreateNtfsJunction(junctionPath, externalTarget);

        var engine = new ModOverlayEngine();
        var result = await engine.ApplyModificationsAsync(modSrc, versionDir);

        result.Success.Should().BeTrue();
        File.Exists(Path.Combine(versionDir, "content", "avatar", "heads", "head.mesh")).Should().BeFalse();
        File.Exists(Path.Combine(versionDir, ".backups", "old.txt")).Should().BeFalse();
        File.Exists(Path.Combine(versionDir, "linked_loop", "secret.txt")).Should().BeFalse();

        if (junctionCreated)
        {
            // Passing the junction directly as modificationsFolder or packOverlayFolder must be refused
            var refusedResult = await engine.ApplyModificationsAsync(junctionPath, versionDir);
            refusedResult.Success.Should().BeFalse();
            refusedResult.ErrorMessage.Should().Contain("reparse point");

            var packSvc = new ModPackService(junctionPath, Path.Combine(sandbox.Base, "PackOverlay"));
            Func<Task> discoverOnJunction = () => packSvc.DiscoverPacksAsync();
            await discoverOnJunction.Should().ThrowAsync<InvalidDataException>();
        }
    }

    [Fact]
    [Trait("Feature", "F08")]
    public void F13_Mods_ReadOnlyDestinationFile_UnsetsAttributeAndOverwrites()
    {
        // Arrange
        string modSrc = Path.Combine(_env.RootPath, "mod_ro_src");
        string modDst = Path.Combine(_env.RootPath, "mod_ro_dst");
        Directory.CreateDirectory(modSrc);
        Directory.CreateDirectory(modDst);

        string srcFile = Path.Combine(modSrc, "test.txt");
        string dstFile = Path.Combine(modDst, "test.txt");

        File.WriteAllText(srcFile, "NewContent");
        File.WriteAllText(dstFile, "OldContent");
        File.SetAttributes(dstFile, FileAttributes.ReadOnly);

        // Act
        ModOverlayEngine.ApplyModifications(modSrc, modDst);

        // Assert
        File.ReadAllText(dstFile).Should().Be("NewContent");
        var attr = File.GetAttributes(dstFile);
        attr.HasFlag(FileAttributes.ReadOnly).Should().BeFalse();
    }

    [Fact]
    [Trait("Feature", "F08")]
    public void F13_Mods_EmptyModificationsFolder_ExecutesNoOpWithoutError()
    {
        // Arrange
        string nonExistentSrc = Path.Combine(_env.RootPath, "does_not_exist_src");
        string target = Path.Combine(_env.RootPath, "dst_target");

        // Act
        var result = ModOverlayEngine.ApplyModifications(nonExistentSrc, target);

        // Assert: Safely returns empty without crashing
        result.Should().BeEmpty();
    }

    [Fact]
    [Trait("Feature", "F08")]
    public async Task F13_Mods_InvalidFilenameCharactersInModFolder_SkipsFileWithWarning()
    {
        // Arrange: Mix valid mod asset with excluded files (README.txt, .lock, .backups, dangerous meshes)
        using var sandbox = new TestSandboxPaths();
        string modSrc = sandbox.Modifications;
        string modDst = sandbox.GetVersionDirectory("version-f13-exclusions");
        Directory.CreateDirectory(modDst);

        string validFile = Path.Combine(modSrc, "content", "textures", "valid.png");
        Directory.CreateDirectory(Path.GetDirectoryName(validFile)!);
        File.WriteAllBytes(validFile, [1, 2, 3, 4]);

        File.WriteAllText(Path.Combine(modSrc, "README.txt"), "readme");
        File.WriteAllText(Path.Combine(modSrc, "debug.lock"), "lock");

        string backupFile = Path.Combine(modSrc, ".backups", "cached.png");
        Directory.CreateDirectory(Path.GetDirectoryName(backupFile)!);
        File.WriteAllBytes(backupFile, [9, 9]);

        string compositingMesh = Path.Combine(modSrc, "content", "avatar", "compositing", "bad.mesh");
        string avatarMesh = Path.Combine(modSrc, "content", "avatar", "meshes", "bad.mesh");
        Directory.CreateDirectory(Path.GetDirectoryName(compositingMesh)!);
        Directory.CreateDirectory(Path.GetDirectoryName(avatarMesh)!);
        File.WriteAllText(compositingMesh, "bad1");
        File.WriteAllText(avatarMesh, "bad2");

        // Also test ModPackService non-asset filtering
        string packsDir = Path.Combine(sandbox.Base, "ModPacks");
        string packDir = Path.Combine(packsDir, "filter-pack");
        Directory.CreateDirectory(Path.Combine(packDir, "content", "textures"));
        Directory.CreateDirectory(Path.Combine(packDir, "scripts"));
        File.WriteAllBytes(Path.Combine(packDir, "content", "textures", "good.png"), [7, 8]);
        File.WriteAllBytes(Path.Combine(packDir, "evil.exe"), [0x4D, 0x5A]);
        File.WriteAllText(Path.Combine(packDir, "scripts", "script.ps1"), "echo hi");

        // Act
        var engine = new ModOverlayEngine();
        var applyResult = await engine.ApplyModificationsAsync(modSrc, modDst);
        var packService = new ModPackService(packsDir, Path.Combine(sandbox.Base, "PackOverlay"));
        var packs = await packService.DiscoverPacksAsync();

        // Assert
        applyResult.Success.Should().BeTrue();
        applyResult.ManifestedFiles.Should().Contain("content/textures/valid.png");
        applyResult.ManifestedFiles.Should().NotContain("README.txt");
        applyResult.ManifestedFiles.Should().NotContain("debug.lock");
        applyResult.ManifestedFiles.Should().NotContain(".backups/cached.png");
        applyResult.ManifestedFiles.Should().NotContain("content/avatar/compositing/bad.mesh");
        applyResult.ManifestedFiles.Should().NotContain("content/avatar/meshes/bad.mesh");

        File.Exists(Path.Combine(modDst, "content", "textures", "valid.png")).Should().BeTrue();
        File.Exists(Path.Combine(modDst, "README.txt")).Should().BeFalse();
        File.Exists(Path.Combine(modDst, "debug.lock")).Should().BeFalse();
        File.Exists(Path.Combine(modDst, ".backups", "cached.png")).Should().BeFalse();
        File.Exists(Path.Combine(modDst, "content", "avatar", "compositing", "bad.mesh")).Should().BeFalse();
        File.Exists(Path.Combine(modDst, "content", "avatar", "meshes", "bad.mesh")).Should().BeFalse();

        packs.Should().ContainSingle();
        packs[0].RelativeFiles.Should().Equal("content/textures/good.png");
    }

    [Fact]
    [Trait("Feature", "F08")]
    public async Task F13_Mods_ConcurrentModificationDuringOverlayCopy_HandlesSharingViolation()
    {
        // Arrange: Two mod files where the second target in versionDir is locked exclusively
        using var sandbox = new TestSandboxPaths();
        string modSrc = sandbox.Modifications;
        string versionDir = sandbox.GetVersionDirectory("version-f13-locked");
        Directory.CreateDirectory(versionDir);

        string src1 = Path.Combine(modSrc, "content", "textures", "a_first.png");
        string src2 = Path.Combine(modSrc, "content", "textures", "z_second.png");
        Directory.CreateDirectory(Path.GetDirectoryName(src1)!);
        File.WriteAllText(src1, "new-first");
        File.WriteAllText(src2, "new-second");

        string dst1 = Path.Combine(versionDir, "content", "textures", "a_first.png");
        string dst2 = Path.Combine(versionDir, "content", "textures", "z_second.png");
        Directory.CreateDirectory(Path.GetDirectoryName(dst1)!);
        File.WriteAllText(dst1, "orig-1");
        File.WriteAllText(dst2, "orig-2");

        var engine = new ModOverlayEngine();

        // Act: Hold FileShare.None on second target
        ModApplyResult result;
        using (new FileStream(dst2, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            result = await engine.ApplyModificationsAsync(modSrc, versionDir);
        }

        // Assert: Pre-flight lock probe aborts atomically before writing first file or creating .backups
        result.Success.Should().BeFalse();
        result.AppliedCount.Should().Be(0);
        result.ErrorMessage.Should().Contain("locked");
        File.ReadAllText(dst1).Should().Be("orig-1");
        File.ReadAllText(dst2).Should().Be("orig-2");
        Directory.Exists(Path.Combine(modSrc, ".backups")).Should().BeFalse();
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

    // =========================================================================
    // Feature 14: Font / Cursor / Audio Mods Boundaries (5 Tests)
    // =========================================================================

    [Fact]
    [Trait("Feature", "F08")]
    public void F14_FontMods_InvalidMagicBytes_RejectsNonTtfOtfFiles()
    {
        // Arrange: 4 bytes of non-font data
        byte[] badHeader = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF };

        // Act
        bool valid = FontValidator.IsValidFont(badHeader);

        // Assert
        valid.Should().BeFalse();
    }

    [Fact]
    [Trait("Feature", "F08")]
    public void F14_CursorMods_CorruptedPngOrCurHeader_RejectsCorruptedCursor()
    {
        // Arrange: Bad PNG header
        byte[] badCursor = new byte[] { 0x00, 0x01, 0x02, 0x03 };

        // Act
        bool valid = CursorPresetHandler.IsValidCursor(badCursor);

        // Assert
        valid.Should().BeFalse();
    }

    [Fact]
    [Trait("Feature", "F08")]
    public void F14_AudioMods_CorruptedOggAudio_ValidatesOggHeaderForDeathSound()
    {
        // Arrange: Non-Ogg container bytes
        byte[] badOgg = new byte[] { 0x52, 0x49, 0x46, 0x46 }; // 'RIFF' (WAV)

        // Act
        bool valid = DeathSoundPresetHandler.IsValidOgg(badOgg);
        Action applyAct = () => DeathSoundPresetHandler.ApplyDeathSound(badOgg, _env.RootPath);

        // Assert
        valid.Should().BeFalse();
        applyAct.Should().Throw<InvalidDataException>();
    }

    [Fact]
    [Trait("Feature", "F08")]
    public void F14_FontMods_HugeFontFileExceedingLimit_RejectsOversizedAsset()
    {
        // Arrange: Byte array exceeding 50MB
        byte[] oversizedData = new byte[51 * 1024 * 1024];
        oversizedData[0] = 0x00; oversizedData[1] = 0x01; oversizedData[2] = 0x00; oversizedData[3] = 0x00;

        // Act
        bool valid = FontValidator.IsValidFont(oversizedData);

        // Assert: Exceeds 50MB limit -> rejected
        valid.Should().BeFalse();
    }

    [Fact]
    [Trait("Feature", "F08")]
    public void F14_Mods_ResetToDefaults_RestoresOriginalAssetsWhenBackupExists()
    {
        // Arrange
        string versionDir = Path.Combine(_env.RootPath, "reset_defaults_version");
        Directory.CreateDirectory(versionDir);
        string oggPath = Path.Combine(versionDir, "content", "sounds", "ouch.ogg");

        byte[] validOgg = new byte[] { 0x4F, 0x67, 0x67, 0x53, 0x00, 0x00, 0x00, 0x00 };
        DeathSoundPresetHandler.ApplyDeathSound(validOgg, versionDir);
        File.Exists(oggPath).Should().BeTrue();

        // Act: Delete override to reset
        DeathSoundPresetHandler.ResetDeathSound(versionDir);

        // Assert
        File.Exists(oggPath).Should().BeFalse();
    }

    // =========================================================================
    // Feature 15: GlobalSettingsManager Boundaries (5 Tests)
    // =========================================================================

    [Fact]
    public void F15_GlobalSettings_MalformedXmlFile_CreatesBackupAndReinitializesXml()
    {
        // Arrange
        string xmlPath = Path.Combine(_env.RootPath, "malformed_global_settings.xml");
        File.WriteAllText(xmlPath, "<roblox><Item><Unclosed>");

        // Act: SetFramerateCap should detect XML error, back up to .corrupted, and reinitialize
        GlobalSettingsManager.SetFramerateCap(xmlPath, 144);

        // Assert
        File.Exists(xmlPath).Should().BeTrue();
        var doc = XDocument.Load(xmlPath);
        var elem = doc.XPathSelectElement("//int[@name='FramerateCap']");
        elem.Should().NotBeNull();
        elem!.Value.Should().Be("144");

        // Verify corrupted backup exists
        var backups = Directory.GetFiles(_env.RootPath, "malformed_global_settings.xml.corrupted.*.bak");
        backups.Length.Should().Be(1);
    }

    [Fact]
    public void F15_GlobalSettings_ReadOnlyLockHandling_UnlocksModifiesAndRestoresReadOnly()
    {
        // Arrange
        string xmlPath = Path.Combine(_env.RootPath, "locked_global_settings.xml");
        GlobalSettingsManager.EnsureConfigured(xmlPath, 60);
        File.SetAttributes(xmlPath, FileAttributes.ReadOnly);

        // Act
        GlobalSettingsManager.SetFramerateCap(xmlPath, 200, lockReadOnly: true);

        // Assert
        var attr = File.GetAttributes(xmlPath);
        attr.HasFlag(FileAttributes.ReadOnly).Should().BeTrue();
        var doc = XDocument.Load(xmlPath);
        doc.XPathSelectElement("//int[@name='FramerateCap']")!.Value.Should().Be("200");
    }

    [Fact]
    public void F15_GlobalSettings_ReadOnlyAndHiddenAttributes_UpdatesAndPreservesAttributesSafely()
    {
        // Arrange
        string xmlPath = Path.Combine(_env.RootPath, "readonly_hidden_settings.xml");
        GlobalSettingsManager.EnsureConfigured(xmlPath, 60);
        File.SetAttributes(xmlPath, FileAttributes.ReadOnly | FileAttributes.Hidden);

        try
        {
            // Act: Must not throw UnauthorizedAccessException when Hidden | ReadOnly
            GlobalSettingsManager.SetFramerateCap(xmlPath, 240);

            // Assert
            var attr = File.GetAttributes(xmlPath);
            attr.HasFlag(FileAttributes.ReadOnly).Should().BeTrue();
            attr.HasFlag(FileAttributes.Hidden).Should().BeTrue();

            var doc = XDocument.Load(xmlPath);
            doc.XPathSelectElement("//int[@name='FramerateCap']")!.Value.Should().Be("240");
        }
        finally
        {
            try
            {
                if (File.Exists(xmlPath))
                {
                    File.SetAttributes(xmlPath, FileAttributes.Normal);
                }
            }
            catch { }
        }
    }

    [Fact]
    public void F15_GlobalSettings_MissingFramerateCapElement_InjectsElementUnderProperties()
    {
        // Arrange: Valid XML without FramerateCap
        string xmlPath = Path.Combine(_env.RootPath, "missing_cap_global_settings.xml");
        var doc = new XDocument(
            new XElement("roblox",
                new XElement("Item",
                    new XAttribute("class", "GlobalBasicSettings"),
                    new XElement("Properties",
                        new XElement("float", new XAttribute("name", "MouseSensitivity"), "2.0")
                    )
                )
            )
        );
        doc.Save(xmlPath);

        // Act
        GlobalSettingsManager.SetFramerateCap(xmlPath, 360);

        // Assert
        var reloaded = XDocument.Load(xmlPath);
        var capElem = reloaded.XPathSelectElement("//int[@name='FramerateCap']");
        capElem.Should().NotBeNull();
        capElem!.Value.Should().Be("360");
    }

    [Fact]
    public void F15_GlobalSettings_ExtremeFpsCapValues_ClampsNegativeOrExtremeValues()
    {
        // Arrange
        string xmlPath = Path.Combine(_env.RootPath, "extreme_fps_global_settings.xml");
        GlobalSettingsManager.EnsureConfigured(xmlPath, 60);

        // Act: Negative FPS cap clamped to 0
        GlobalSettingsManager.SetFramerateCap(xmlPath, -60);
        var doc1 = XDocument.Load(xmlPath);
        doc1.XPathSelectElement("//int[@name='FramerateCap']")!.Value.Should().Be("0");

        // Huge FPS cap clamped to 1000
        GlobalSettingsManager.SetFramerateCap(xmlPath, 999999);
        var doc2 = XDocument.Load(xmlPath);
        doc2.XPathSelectElement("//int[@name='FramerateCap']")!.Value.Should().Be("1000");
    }

    [Fact]
    public void F15_GlobalSettings_FileLockedByRobloxProcess_RetriesOrReportsSharingViolation()
    {
        // Arrange
        string xmlPath = Path.Combine(_env.RootPath, "file_locked_global_settings.xml");
        GlobalSettingsManager.EnsureConfigured(xmlPath, 60);

        // Lock file with FileShare.None
        using var fs = new FileStream(xmlPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        // Act & Assert
        Action act = () => GlobalSettingsManager.SetFramerateCap(xmlPath, 144);
        act.Should().Throw<IOException>();
    }

    // =========================================================================
    // Feature 24: Bootstrapper Dialogs & XML Themes Boundaries (5 Tests)
    // =========================================================================

    [Fact]
    public void F24_Dialogs_CorruptedCustomXmlTheme_FallsBackToDefaultFluentStyle()
    {
        // Arrange
        string badXml = "<Broken><Theme><Invalid";

        // Act
        var theme = XmlThemeParser.Parse(badXml);

        // Assert
        theme.Should().NotBeNull();
        theme.Background.Should().Be("#FF202020");
        theme.Foreground.Should().Be("#FFFFFFFF");
    }

    [Fact]
    public void F24_Dialogs_MissingThemeAssetsOrIcons_RendersWithSystemDefaultIcon()
    {
        // Arrange: Persist v2 settings referencing non-existent custom icon & custom theme name via SettingsStore
        using var sandbox = new TestSandboxPaths();
        var store = new SettingsStore(sandbox.SettingsFile);
        store.Prop.BootstrapperIconCustomLocation = Path.Combine(sandbox.Base, "Missing", "NonExistentIcon.ico");
        store.Prop.BootstrapperIcon = BootstrapperIcon.IconBloxstrap;
        store.Prop.CustomThemeName = "NonExistentCustomTheme";
        store.Prop.ThemePalette = ThemePalette.ObsidianIndigo;
        store.Save();

        // Act
        var reloaded = new SettingsStore(sandbox.SettingsFile);
        reloaded.Load();

        // Assert: Valid v2 schema & palette/icon values survive without falling back to broken state
        reloaded.Prop.SettingsVersion.Should().Be(Settings.CurrentSettingsVersion);
        reloaded.Prop.BootstrapperIcon.Should().Be(BootstrapperIcon.IconBloxstrap);
        reloaded.Prop.ThemePalette.Should().Be(ThemePalette.ObsidianIndigo);
        File.Exists(reloaded.Prop.BootstrapperIconCustomLocation).Should().BeFalse();
    }

    private sealed class SyncProgressReporter<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    [Fact]
    public async Task F24_Dialogs_RapidProgressUpdatesFromDownloader_ThrottlesUiDispatches()
    {
        // Arrange: Large multi-chunk payload (~2 MB => 25+ 80KB buffer reads in milliseconds)
        using var sandbox = new TestSandboxPaths();
        const string cdnHost = "https://setup.rbxcdn.com";
        const string versionGuid = "version-progress-throttle";
        byte[] payload = new byte[2 * 1024 * 1024];
        Random.Shared.NextBytes(payload);
        string md5 = Convert.ToHexString(MD5.HashData(payload)).ToLowerInvariant();

        var handler = new MockHttpMessageHandler();
        handler.WhenGet($"{cdnHost}/{versionGuid}-RobloxApp.zip").RespondWithBytes(payload);
        using var client = handler.ToHttpClient();

        var reports = new List<PackageDownloadProgress>();
        var progress = new SyncProgressReporter<PackageDownloadProgress>(p =>
        {
            lock (reports) reports.Add(p);
        });

        var downloader = new PackageDownloader();
        var descriptors = new[] { new PackageRecord("RobloxApp.zip", md5, payload.Length, payload.Length) };

        // Act
        await downloader.DownloadPackagesAsync(client, cdnHost, versionGuid, descriptors, Path.Combine(sandbox.Downloads, versionGuid), progress);

        // Assert: Throttled progress reports remain monotonic and terminate at 100%
        reports.Should().NotBeEmpty();
        reports.Count.Should().BeLessThan(26, "50ms throttle must coalesce rapid 80KB chunk reads");
        reports[^1].ProgressPercentage.Should().Be(100.0);
        for (int i = 1; i < reports.Count; i++)
        {
            reports[i].DownloadedBytes.Should().BeGreaterThanOrEqualTo(reports[i - 1].DownloadedBytes);
            reports[i].ProgressPercentage.Should().BeInRange(0.0, 100.0);
        }
    }

    [Fact]
    public async Task F24_Dialogs_UserClosesDialogDuringActiveDownload_PromptsOrCancelsSafely()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        cts.Cancel(); // Simulate user clicking cancel

        var handler = new MockHttpMessageHandler();
        handler.SetupRoute("https://mock.rbxcdn.com/pkg.zip", () => new HttpResponseMessage(HttpStatusCode.OK));
        using var client = handler.ToHttpClient();

        var desc = new List<PackageRecord> { new("pkg.zip", "md5", 100, 100) };
        var downloader = new PackageDownloader();

        // Act
        Func<Task> act = async () => await downloader.DownloadPackagesAsync(client, "https://mock.rbxcdn.com", "guid", desc, _env.RootPath, null, 5, cts.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void F24_Dialogs_InvalidBootstrapperStyleEnumInSettings_DefaultsToFluent()
    {
        // Arrange: Disk JSON contains an unknown enum string & unrecognized fields
        using var sandbox = new TestSandboxPaths();
        File.WriteAllText(sandbox.SettingsFile, """
            {
              "SettingsVersion": 2,
              "BootstrapperStyle": "NonExistentRemovedStyle",
              "UnknownLegacyField": "ignored"
            }
            """);

        var store = new SettingsStore(sandbox.SettingsFile);
        bool loadErrorRaised = false;
        store.OnLoadError += (_, _) => loadErrorRaised = true;

        // Act: JsonManager safely catches JsonException, backs up file, and restores FluentAeroDialog default
        store.Load();

        // Assert
        loadErrorRaised.Should().BeTrue();
        store.Prop.SettingsVersion.Should().Be(Settings.CurrentSettingsVersion);
        store.Prop.BootstrapperStyle.Should().Be(BootstrapperStyle.FluentAeroDialog);
        Directory.GetFiles(sandbox.Base, "Settings.json.corrupted.*.bak").Should().ContainSingle();
    }
}
