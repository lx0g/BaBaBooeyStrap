using BaBaBooeyStrap.Core.Models.Enums;

namespace BaBaBooeyStrap.Core.FastFlags;

public enum FastFlagSafetyLevel
{
    AllowlistSafe,
    DeprecatedOrIgnored,
    VisualRisky,
    InvalidPrefixOrType
}

public sealed record FastFlagInspectionResult(
    string Key,
    object? Value,
    FastFlagSafetyLevel SafetyLevel,
    FastFlagType ExpectedType,
    string? AdvisoryNote = null);

public enum FastFlagDiffKind
{
    Added,
    Modified,
    Removed
}

public sealed record FastFlagDiffEntry(
    string Key,
    FastFlagDiffKind Kind,
    object? OldValue,
    object? NewValue);

public sealed record FastFlagSnapshot(
    string SnapshotId,
    string Label,
    DateTimeOffset CreatedAtUtc,
    int FlagCount,
    string FilePath);

public interface IFastFlagInspectorService
{
    FastFlagInspectionResult InspectFlag(string key, object? value);

    IReadOnlyList<FastFlagDiffEntry> ComputeDiff(
        IReadOnlyDictionary<string, object?> current,
        IReadOnlyDictionary<string, object?> proposed);

    Task<FastFlagSnapshot> CreateSnapshotAsync(string label, CancellationToken ct = default);

    Task RestoreSnapshotAsync(string snapshotId, CancellationToken ct = default);

    Task<IReadOnlyList<FastFlagSnapshot>> ListSnapshotsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<FastFlagSnapshot>>([]);
}
