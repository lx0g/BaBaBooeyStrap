using BaBaBooeyStrap.Core.Models;

namespace BaBaBooeyStrap.Core.Mods;

public interface IModPackService
{
    Task<IReadOnlyList<ModPackInfo>> DiscoverPacksAsync(CancellationToken ct = default);

    Task<IReadOnlyList<ModConflict>> DetectConflictsAsync(
        IEnumerable<ModPackConfig> orderedEnabledPacks,
        CancellationToken ct = default);

    Task ApplyOrderedPacksAsync(
        IEnumerable<ModPackConfig> orderedEnabledPacks,
        IEnumerable<int> activeRobloxPids,
        CancellationToken ct = default);
}
