namespace BaBaBooeyStrap.Bootstrapper.Deployment.Abstractions;

public enum PrefetchStatus
{
    SkippedDisabled,
    SkippedActiveLaunch,
    UpToDate,
    Prefetched,
    Failed
}

public sealed record PrefetchResult(
    PrefetchStatus Status,
    string? VersionGuid = null,
    int PackageCount = 0,
    string? Message = null);

public interface IBackgroundPrefetchService : IDisposable
{
    Task<PrefetchResult> PrefetchOnceAsync(bool ignoreSettingsToggle = false, CancellationToken ct = default);

    void StartIdlePrefetch(
        TimeSpan? initialDelay = null,
        Func<bool>? isLaunchActive = null,
        CancellationToken ct = default);

    void StopIdlePrefetch();
}
