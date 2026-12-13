using System.Text;
using System.Text.Json;
using System.Xml;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Bootstrapper.Profiles;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core.Models;
using FluentAssertions;
using Xunit;
using CoreSettings = BaBaBooeyStrap.Core.Models.Settings;

namespace BaBaBooeyStrap.Tests.Bootstrapper;

public sealed class ExperienceProfileServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _flagsPath;
    private readonly string _globalPath;
    private readonly string _stateDir;

    public ExperienceProfileServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "ExpProfileTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _flagsPath = Path.Combine(_tempDir, "ClientSettings", "ClientAppSettings.json");
        _globalPath = Path.Combine(_tempDir, "GlobalBasicSettings_13.xml");
        _stateDir = Path.Combine(_tempDir, "State");
        Directory.CreateDirectory(_stateDir);
    }

    public void Dispose()
    {
        try
        {
            ClearReadOnlyRecursive(_tempDir);
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
        }
        catch { }
    }

    private static void ClearReadOnlyRecursive(string dir)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            var attrs = File.GetAttributes(file);
            if (attrs.HasFlag(FileAttributes.ReadOnly))
                File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
        }
    }

    [Fact]
    public void Constructor_InvalidArgs_Throws()
    {
        var global = new GlobalSettingsManager(_globalPath);
        Action a1 = () => new ExperienceProfileService(null!, _flagsPath, global, _stateDir);
        Action a2 = () => new ExperienceProfileService(() => new CoreSettings(), " ", global, _stateDir);
        Action a3 = () => new ExperienceProfileService(() => new CoreSettings(), _flagsPath, null!, _stateDir);
        Action a4 = () => new ExperienceProfileService(() => new CoreSettings(), _flagsPath, global, "");

        a1.Should().Throw<ArgumentNullException>();
        a2.Should().Throw<ArgumentException>();
        a3.Should().Throw<ArgumentNullException>();
        a4.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ResolveForPlace_AppliesPrecedenceAndReturnsClone()
    {
        var placeProfile = new ExperienceProfile
        {
            Id = "place-1",
            Name = "Place Specific",
            PlaceId = 1001,
            UniverseId = 500
        };
        var universeWithZeroPlace = new ExperienceProfile
        {
            Id = "univ-0",
            Name = "Universe Zero Place",
            PlaceId = 0,
            UniverseId = 500
        };
        var universeWithOtherPlace = new ExperienceProfile
        {
            Id = "univ-other",
            Name = "Other Place Same Universe",
            PlaceId = 9999,
            UniverseId = 600
        };
        var defaultProfile = new ExperienceProfile
        {
            Id = "default-id",
            Name = "Default",
            PlaceId = null,
            UniverseId = null
        };

        var settings = new CoreSettings
        {
            ActiveDefaultProfileId = "default-id",
            ExperienceProfiles = [universeWithOtherPlace, universeWithZeroPlace, placeProfile, defaultProfile]
        };

        // 1. PlaceId wins over UniverseId and Default
        var resolvedPlace = ExperienceProfileService.ResolveForPlace(settings, 1001, 500);
        resolvedPlace.Should().NotBeNull();
        resolvedPlace!.Id.Should().Be("place-1");
        resolvedPlace.Name = "Mutated";
        placeProfile.Name.Should().Be("Place Specific"); // Cloned isolation

        // 2. UniverseId matches when PlaceId is null or <= 0
        var resolvedUniv = ExperienceProfileService.ResolveForPlace(settings, 2002, 500);
        resolvedUniv!.Id.Should().Be("univ-0");

        // 3. UniverseId does NOT match profile bound to a different PlaceId > 0 -> falls back to default
        var resolvedFallback = ExperienceProfileService.ResolveForPlace(settings, 2002, 600);
        resolvedFallback!.Id.Should().Be("default-id");

        // 4. Null default returns null
        settings.ActiveDefaultProfileId = null;
        ExperienceProfileService.ResolveForPlace(settings, 2002, 600).Should().BeNull();
    }

    [Fact]
    public async Task ApplyPreLaunchAsync_RestoresExistingReadOnlyFilesOnDisposeAndDisposeAsync()
    {
        // Arrange pre-existing ReadOnly ClientAppSettings.json and GlobalBasicSettings_13.xml
        Directory.CreateDirectory(Path.GetDirectoryName(_flagsPath)!);
        var baselineManager = new FastFlagManager(_flagsPath);
        baselineManager.SetFlag("FFlagExisting", true);
        baselineManager.SetFlag("DFIntTaskSchedulerTargetFps", 60);
        baselineManager.Save();
        File.SetAttributes(_flagsPath, File.GetAttributes(_flagsPath) | FileAttributes.ReadOnly);

        var global = new GlobalSettingsManager(_globalPath);
        global.EnsureTemplateExists(60);
        global.FramerateCap = 60;
        global.Save();
        string originalGlobalXml = File.ReadAllText(_globalPath);
        File.SetAttributes(_globalPath, File.GetAttributes(_globalPath) | FileAttributes.ReadOnly);

        var service = new ExperienceProfileService(() => new CoreSettings(), _flagsPath, global, _stateDir);
        var profile = new ExperienceProfile
        {
            Id = "p1",
            Name = "HighFPS",
            FastFlagOverrides = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            {
                ["DFIntTaskSchedulerTargetFps"] = 240,
                ["FFlagTempOverride"] = true
            },
            ClientSettings = new RobloxClientSettingsProfile { FramerateCap = 240, MasterVolumePercent = 50 }
        };

        // Act
        var scope = await service.ApplyPreLaunchAsync(profile);

        // Assert overrides active
        scope.PreviousFastFlags["DFIntTaskSchedulerTargetFps"].Should().Be(60L);
        scope.PreviousFastFlags["FFlagTempOverride"].Should().BeNull();

        var activeFlags = new FastFlagManager(_flagsPath);
        activeFlags.Load();
        activeFlags.GetFlag("DFIntTaskSchedulerTargetFps").Should().Be(240L);
        activeFlags.GetFlag("FFlagTempOverride").Should().Be(true);
        global.FramerateCap.Should().Be(240);

        // Act: DisposeAsync restores exact baseline + ReadOnly attributes (and is idempotent)
        await scope.DisposeAsync();
        scope.Dispose();

        var restoredFlags = new FastFlagManager(_flagsPath);
        restoredFlags.Load();
        restoredFlags.GetFlag("DFIntTaskSchedulerTargetFps").Should().Be(60L);
        restoredFlags.GetFlag("FFlagTempOverride").Should().BeNull();
        File.GetAttributes(_flagsPath).Should().HaveFlag(FileAttributes.ReadOnly);

        File.ReadAllText(_globalPath).Should().Be(originalGlobalXml);
        File.GetAttributes(_globalPath).Should().HaveFlag(FileAttributes.ReadOnly);
    }

    [Fact]
    public async Task ApplyPreLaunchAsync_WhenFilesDidNotExist_DeletesOnDisposeAndClearsGlobalDocument()
    {
        var global = new GlobalSettingsManager(_globalPath);
        var service = new ExperienceProfileService(() => new CoreSettings(), _flagsPath, global, _stateDir);
        var profile = new ExperienceProfile
        {
            Id = "p2",
            Name = "Fresh",
            FastFlagOverrides = new Dictionary<string, object> { ["FFlagNew"] = true },
            ClientSettings = new RobloxClientSettingsProfile { FramerateCap = 120 }
        };

        var scope = await service.ApplyPreLaunchAsync(profile);
        File.Exists(_flagsPath).Should().BeTrue();
        File.Exists(_globalPath).Should().BeTrue();

        global.Load();
        global.Loaded.Should().BeTrue();
        global.FramerateCap.Should().Be(120);

        scope.Dispose();

        File.Exists(_flagsPath).Should().BeFalse();
        File.Exists(_globalPath).Should().BeFalse();
        global.Loaded.Should().BeFalse();
    }

    [Fact]
    public async Task ApplyPreLaunchAsync_EmptyOrCorruptExistingFlags_SucceedsAndRestoresOriginalBytes()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_flagsPath)!);
        await File.WriteAllTextAsync(_flagsPath, "   ");

        var global = new GlobalSettingsManager(_globalPath);
        var service = new ExperienceProfileService(() => new CoreSettings(), _flagsPath, global, _stateDir);
        var profile = new ExperienceProfile
        {
            Id = "p3",
            Name = "EmptyExisting",
            FastFlagOverrides = new Dictionary<string, object> { ["FFlagTest"] = true }
        };

        using (var scope = await service.ApplyPreLaunchAsync(profile))
        {
            var mgr = new FastFlagManager(_flagsPath);
            mgr.Load();
            mgr.GetFlag("FFlagTest").Should().Be(true);
        }

        (await File.ReadAllTextAsync(_flagsPath)).Should().Be("   ");
    }

    [Fact]
    public async Task ApplyPreLaunchAsync_CancelledToken_RollsBackAndReleasesGate()
    {
        var global = new GlobalSettingsManager(_globalPath);
        var service = new ExperienceProfileService(() => new CoreSettings(), _flagsPath, global, _stateDir);
        var profile = new ExperienceProfile
        {
            Id = "p-cancel",
            Name = "CancelTest",
            FastFlagOverrides = new Dictionary<string, object> { ["FFlagCancelled"] = true }
        };

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Func<Task> act = () => service.ApplyPreLaunchAsync(profile, cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
        File.Exists(_flagsPath).Should().BeFalse();

        // Gate must be released so subsequent ApplyPreLaunchAsync succeeds
        using var scope = await service.ApplyPreLaunchAsync(profile);
        File.Exists(_flagsPath).Should().BeTrue();
    }

    [Fact]
    public async Task RecoverAsync_HandlesMissingTargetDirectoryAndCorruptJournalsWithoutBricking()
    {
        var global = new GlobalSettingsManager(_globalPath);
        var service = new ExperienceProfileService(() => new CoreSettings(), _flagsPath, global, _stateDir);

        // 1. Simulate crash where journal recorded Content == null AND ClientSettings dir was later deleted
        var profile = new ExperienceProfile
        {
            Id = "p-crash",
            Name = "Crash",
            FastFlagOverrides = new Dictionary<string, object> { ["FFlagCrash"] = true }
        };
        var scope = await service.ApplyPreLaunchAsync(profile);
        // Simulate process kill without calling scope.Dispose(): delete ClientSettings dir externally
        Directory.Delete(Path.GetDirectoryName(_flagsPath)!, recursive: true);

        // Dispose/RecoverAsync in a fresh service instance (first release gate by disposing scope or calling Recover on fresh path?
        // Actually in-process SemaphoreSlim in CrossProcessFileLock would deadlock same process if scope isn't disposed;
        // simulate fresh process recovery after scope release by creating orphaned journal directly!)
        scope.Dispose();

        string flagsFull = Path.GetFullPath(_flagsPath);
        string id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(flagsFull.ToUpperInvariant())));
        string flagsJournal = Path.Combine(_stateDir, $"profile-flags-{id}.json");
        await File.WriteAllTextAsync(flagsJournal, "{\"Content\":null,\"ReadOnly\":false}");

        await service.RecoverAsync(); // Should NOT throw DirectoryNotFoundException
        File.Exists(flagsJournal).Should().BeFalse();

        // 2. Corrupt journal quarantine
        string globalJournal = Path.Combine(_stateDir, "profile-global.json");
        await File.WriteAllTextAsync(globalJournal, "{corrupt json");
        await service.RecoverAsync();

        File.Exists(globalJournal).Should().BeFalse();
        Directory.GetFiles(_stateDir, "profile-global.json.corrupted.*.bak").Should().HaveCount(1);
    }

    [Fact]
    public async Task ApplyPreLaunchAsync_WithUtf8BomClientAppSettings_PreservesExistingFlagsAndRestoresExactBomBytes()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_flagsPath)!);
        byte[] bomBytes = Encoding.UTF8.GetPreamble()
            .Concat(Encoding.UTF8.GetBytes("{\"FFlagKeep\":true,\"FIntBaseline\":75}"))
            .ToArray();
        await File.WriteAllBytesAsync(_flagsPath, bomBytes);

        var global = new GlobalSettingsManager(_globalPath);
        var service = new ExperienceProfileService(() => new CoreSettings(), _flagsPath, global, _stateDir);
        var profile = new ExperienceProfile
        {
            Id = "p-bom",
            Name = "BomPreserve",
            FastFlagOverrides = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            {
                ["FFlagOverride"] = true
            }
        };

        using (var scope = await service.ApplyPreLaunchAsync(profile))
        {
            var activeFlags = new FastFlagManager(_flagsPath);
            activeFlags.Load();
            activeFlags.GetFlag("FFlagKeep").Should().Be(true);
            activeFlags.GetFlag("FIntBaseline").Should().Be(75L);
            activeFlags.GetFlag("FFlagOverride").Should().Be(true);
        }

        byte[] restoredBytes = await File.ReadAllBytesAsync(_flagsPath);
        restoredBytes.Should().Equal(bomBytes);
    }

    [Fact]
    public async Task ApplyPreLaunchAsync_MidFlightFailureWithCorruptReadOnlyGlobalXml_PreservesOriginalBytesAndReadOnly()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_flagsPath)!);
        const string originalFlagsJson = "{\"FFlagBeforeCrash\":true}";
        await File.WriteAllTextAsync(_flagsPath, originalFlagsJson);
        File.SetAttributes(_flagsPath, File.GetAttributes(_flagsPath) | FileAttributes.ReadOnly);

        byte[] corruptXmlBytes = Encoding.UTF8.GetBytes("<broken xml");
        await File.WriteAllBytesAsync(_globalPath, corruptXmlBytes);
        File.SetAttributes(_globalPath, File.GetAttributes(_globalPath) | FileAttributes.ReadOnly);

        var global = new GlobalSettingsManager(_globalPath);
        var service = new ExperienceProfileService(() => new CoreSettings(), _flagsPath, global, _stateDir);
        var profile = new ExperienceProfile
        {
            Id = "p-corrupt-xml",
            Name = "CorruptXmlRollback",
            FastFlagOverrides = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            {
                ["FFlagTempBeforeFailure"] = true
            },
            ClientSettings = new RobloxClientSettingsProfile { FramerateCap = 120 }
        };

        Func<Task> act = () => service.ApplyPreLaunchAsync(profile);
        await act.Should().ThrowAsync<XmlException>();

        (await File.ReadAllBytesAsync(_globalPath)).Should().Equal(corruptXmlBytes);
        File.GetAttributes(_globalPath).Should().HaveFlag(FileAttributes.ReadOnly);
        Directory.GetFiles(_tempDir, "*.corrupted.*.bak").Should().BeEmpty();

        (await File.ReadAllTextAsync(_flagsPath)).Should().Be(originalFlagsJson);
        File.GetAttributes(_flagsPath).Should().HaveFlag(FileAttributes.ReadOnly);
    }

    [Fact]
    public async Task RecoverAsync_OrphanedGlobalJournalWithCorruptReadOnlyXml_RestoresExactBytesAndReadOnly()
    {
        byte[] corruptXmlBytes = Encoding.UTF8.GetBytes("<broken xml");
        await File.WriteAllBytesAsync(_globalPath, Encoding.UTF8.GetBytes("<roblox version=\"4\"><Item class=\"GlobalBasicSettings\"><Properties/></Item></roblox>"));

        string globalJournal = Path.Combine(_stateDir, "profile-global.json");
        string journalJson = JsonSerializer.Serialize(new { Content = corruptXmlBytes, ReadOnly = true });
        await File.WriteAllTextAsync(globalJournal, journalJson);

        var global = new GlobalSettingsManager(_globalPath);
        var service = new ExperienceProfileService(() => new CoreSettings(), _flagsPath, global, _stateDir);

        await service.RecoverAsync();

        File.Exists(globalJournal).Should().BeFalse();
        (await File.ReadAllBytesAsync(_globalPath)).Should().Equal(corruptXmlBytes);
        File.GetAttributes(_globalPath).Should().HaveFlag(FileAttributes.ReadOnly);
        Directory.GetFiles(_tempDir, "*.corrupted.*.bak").Should().BeEmpty();
    }
}
