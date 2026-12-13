namespace BaBaBooeyStrap.Core.Models;

public sealed record ModConflict(
    string RelativePath,
    string WinningPackId,
    string WinningPackName,
    IReadOnlyList<string> ShadowedPackIds,
    bool IsIdenticalHash);
