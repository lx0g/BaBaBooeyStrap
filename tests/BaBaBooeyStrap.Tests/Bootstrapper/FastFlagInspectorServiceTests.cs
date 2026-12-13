using System.Text.Json;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Core.FastFlags;
using BaBaBooeyStrap.Core.Models.Enums;
using FluentAssertions;
using Xunit;

namespace BaBaBooeyStrap.Tests.Bootstrapper;

public sealed class FastFlagInspectorServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _settingsPath;
    private readonly string _snapshotsDir;
    private readonly FastFlagManager _manager;
    private readonly FastFlagInspectorService _inspector;

    public FastFlagInspectorServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "FFlagInspectorTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _settingsPath = Path.Combine(_tempDir, "ClientAppSettings.json");
        _snapshotsDir = Path.Combine(_tempDir, "FlagSnapshots");
        _manager = new FastFlagManager(_settingsPath);
        _inspector = new FastFlagInspectorService(_manager, _snapshotsDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
    }

    [Fact]
    public void InspectFlag_ClassifiesAllowlistSafeAndVisualRiskyAndDeprecatedAndInvalid()
    {
        var allowlisted = _inspector.InspectFlag(" FFlagDebugGraphicsPreferD3D11 ", "True");
        allowlisted.Key.Should().Be("FFlagDebugGraphicsPreferD3D11");
        allowlisted.SafetyLevel.Should().Be(FastFlagSafetyLevel.AllowlistSafe);
        allowlisted.ExpectedType.Should().Be(FastFlagType.Boolean);

        var msaa = _inspector.InspectFlag("FIntDebugForceMSAASamples", " 4 ");
        msaa.SafetyLevel.Should().Be(FastFlagSafetyLevel.AllowlistSafe);
        msaa.ExpectedType.Should().Be(FastFlagType.Integer);

        var voxelizerOn = _inspector.InspectFlag("DFFlagDebugPauseVoxelizer", true);
        voxelizerOn.SafetyLevel.Should().Be(FastFlagSafetyLevel.VisualRisky);

        var skyGrayOn = _inspector.InspectFlag("FFlagDebugSkyGray", "True");
        skyGrayOn.SafetyLevel.Should().Be(FastFlagSafetyLevel.VisualRisky);

        var skyGrayOff = _inspector.InspectFlag("FFlagDebugSkyGray", false);
        skyGrayOff.SafetyLevel.Should().Be(FastFlagSafetyLevel.AllowlistSafe);

        var deprecated = _inspector.InspectFlag("DFIntTaskSchedulerTargetFps", 144);
        deprecated.SafetyLevel.Should().Be(FastFlagSafetyLevel.DeprecatedOrIgnored);
        deprecated.ExpectedType.Should().Be(FastFlagType.Integer);

        var stringFlag = _inspector.InspectFlag("SFStringCustomTag", "abc");
        stringFlag.SafetyLevel.Should().Be(FastFlagSafetyLevel.DeprecatedOrIgnored);
        stringFlag.ExpectedType.Should().Be(FastFlagType.String);

        var logFlag = _inspector.InspectFlag("DFLogNetwork", 3);
        logFlag.SafetyLevel.Should().Be(FastFlagSafetyLevel.DeprecatedOrIgnored);
        logFlag.ExpectedType.Should().Be(FastFlagType.Log);

        var casingMismatch = _inspector.InspectFlag("fflagdebuggraphicspreferd3d11", true);
        casingMismatch.SafetyLevel.Should().Be(FastFlagSafetyLevel.DeprecatedOrIgnored);
        casingMismatch.AdvisoryNote.Should().Contain("FFlagDebugGraphicsPreferD3D11");

        _inspector.InspectFlag("CustomUnknownFlag", true).SafetyLevel.Should().Be(FastFlagSafetyLevel.InvalidPrefixOrType);
        _inspector.InspectFlag("", true).SafetyLevel.Should().Be(FastFlagSafetyLevel.InvalidPrefixOrType);
        _inspector.InspectFlag("FFlagDebugDisplayFPS", "notabool").SafetyLevel.Should().Be(FastFlagSafetyLevel.InvalidPrefixOrType);
        _inspector.InspectFlag("FIntDebugForceMSAASamples", "1.5").SafetyLevel.Should().Be(FastFlagSafetyLevel.InvalidPrefixOrType);
        _inspector.InspectFlag("FStringExample", 123).SafetyLevel.Should().Be(FastFlagSafetyLevel.InvalidPrefixOrType);
        _inspector.InspectFlag("FLogExample", true).SafetyLevel.Should().Be(FastFlagSafetyLevel.InvalidPrefixOrType);
    }

    [Fact]
    public void ComputeDiff_DetectsAddedModifiedRemovedAndCanonicalMatches()
    {
        using var jsonDoc = JsonDocument.Parse("{\"v\": 4}");
        var jsonFour = jsonDoc.RootElement.GetProperty("v");

        var current = new Dictionary<string, object?>
        {
            ["FFlagDebugGraphicsPreferD3D11"] = true,
            ["FIntDebugForceMSAASamples"] = 4,
            ["DFIntTaskSchedulerTargetFps"] = 120L,
            ["FFlagRemoved"] = false
        };

        var proposed = new Dictionary<string, object?>
        {
            ["FFlagDebugGraphicsPreferD3D11"] = "True", // canonical match -> no diff
            ["FIntDebugForceMSAASamples"] = jsonFour, // int 4 vs JsonElement 4 -> no diff
            ["DFIntTaskSchedulerTargetFps"] = 144UL, // modified (ulong <= long.MaxValue)
            ["FFlagAdded"] = true // added
        };

        var diff = _inspector.ComputeDiff(current, proposed);
        diff.Should().HaveCount(3);
        diff.Should().ContainEquivalentOf(new FastFlagDiffEntry("DFIntTaskSchedulerTargetFps", FastFlagDiffKind.Modified, 120L, 144UL));
        diff.Should().ContainEquivalentOf(new FastFlagDiffEntry("FFlagAdded", FastFlagDiffKind.Added, null, true));
        diff.Should().ContainEquivalentOf(new FastFlagDiffEntry("FFlagRemoved", FastFlagDiffKind.Removed, false, null));

        Action nullAct1 = () => _inspector.ComputeDiff(null!, proposed);
        Action nullAct2 = () => _inspector.ComputeDiff(current, null!);
        nullAct1.Should().Throw<ArgumentNullException>();
        nullAct2.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task Snapshots_CreateListRestoreDelete_AndIgnoreCorruptFiles()
    {
        _manager.SetFlag("FFlagDebugGraphicsPreferD3D11", true);
        _manager.SetFlag("FIntDebugForceMSAASamples", 4);
        _manager.Save();

        var snapshot = await _inspector.CreateSnapshotAsync("Baseline");
        snapshot.Label.Should().Be("Baseline");
        snapshot.FlagCount.Should().Be(2);
        File.Exists(snapshot.FilePath).Should().BeTrue();

        // Corrupt, 0-byte, nested-object, and non-GUID files in snapshots dir
        string corruptId = Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(Path.Combine(_snapshotsDir, corruptId + ".json"), "{bad json");
        await File.WriteAllTextAsync(Path.Combine(_snapshotsDir, Guid.NewGuid().ToString("N") + ".json"), "");
        await File.WriteAllTextAsync(Path.Combine(_snapshotsDir, Guid.NewGuid().ToString("N") + ".json"),
            "{\"Label\":\"Nested\",\"CreatedAtUtc\":\"2026-01-01T00:00:00Z\",\"Flags\":{\"F\":{\"nested\":1}}}");
        await File.WriteAllTextAsync(Path.Combine(_snapshotsDir, "not-a-guid.json"), "{}");

        var list = await _inspector.ListSnapshotsAsync();
        list.Should().ContainSingle(s => s.SnapshotId == snapshot.SnapshotId);

        // Mutate manager, then restore
        _manager.Clear();
        _manager.SetFlag("FFlagDebugGraphicsPreferVulkan", true);
        _manager.Save();

        await _inspector.RestoreSnapshotAsync(snapshot.SnapshotId);
        _manager.Flags.Should().ContainKey("FFlagDebugGraphicsPreferD3D11");
        _manager.Flags.Should().ContainKey("FIntDebugForceMSAASamples");
        _manager.Flags.Should().NotContainKey("FFlagDebugGraphicsPreferVulkan");

        var reloaded = new FastFlagManager(_settingsPath);
        reloaded.Load();
        reloaded.Flags.Should().ContainKey("FFlagDebugGraphicsPreferD3D11");

        // Path traversal / invalid IDs rejected
        Func<Task> badRestore = () => _inspector.RestoreSnapshotAsync("../evil");
        Func<Task> badDelete = () => _inspector.DeleteSnapshotAsync("not-a-guid");
        await badRestore.Should().ThrowAsync<ArgumentException>();
        await badDelete.Should().ThrowAsync<ArgumentException>();

        // Restoring corrupt snapshot throws JsonException
        Func<Task> corruptRestore = () => _inspector.RestoreSnapshotAsync(corruptId);
        await corruptRestore.Should().ThrowAsync<JsonException>();

        // Delete valid snapshot
        (await _inspector.DeleteSnapshotAsync(snapshot.SnapshotId)).Should().BeTrue();
        (await _inspector.DeleteSnapshotAsync(snapshot.SnapshotId)).Should().BeFalse();
        (await _inspector.ListSnapshotsAsync()).Should().BeEmpty();
    }
}
