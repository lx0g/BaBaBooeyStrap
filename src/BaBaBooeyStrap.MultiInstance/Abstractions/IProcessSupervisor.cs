namespace BaBaBooeyStrap.MultiInstance.Abstractions;

/// <summary>
/// Information about a detected client window.
/// </summary>
public sealed record ClientWindowInfo(
    int ProcessId,
    nint MainWindowHandle,
    bool IsVisible
);

/// <summary>
/// Outcome of probing for a newly launched client's visible main window.
/// </summary>
public sealed record ClientWindowWaitResult(
    bool WindowReady,
    int? ProcessId,
    nint MainWindowHandle,
    bool TimedOut
);

/// <summary>
/// Options controlling signal-driven client readiness probing.
/// </summary>
public sealed record ClientReadinessOptions(
    TimeSpan? Timeout = null,
    TimeSpan? PollInterval = null,
    uint MessageTimeoutMs = 200,
    bool RequireRobloxWindowClass = true,
    Func<nint, bool>? WindowValidator = null
);

/// <summary>
/// Outcome of probing for a responsive client main window.
/// </summary>
public sealed record ClientReadinessResult(
    bool Ready,
    nint MainWindowHandle,
    bool MessagePumpResponsive,
    TimeSpan Elapsed,
    bool TimedOut
);

/// <summary>
/// Abstraction for tracking Roblox client processes, window readiness probing, and launch throttling.
/// </summary>
public interface IProcessSupervisor
{
    /// <summary>
    /// Gets the normalized executable names tracked by this supervisor.
    /// </summary>
    IReadOnlyList<string> ProcessNames => ["RobloxPlayerBeta"];

    /// <summary>
    /// Gets a snapshot of currently tracked process IDs.
    /// </summary>
    IReadOnlyList<int> TrackedPids { get; }

    /// <summary>
    /// Registers a client process ID for tracking.
    /// </summary>
    void RegisterProcess(int pid);

    /// <summary>
    /// Unregisters a client process ID from tracking.
    /// </summary>
    bool UnregisterProcess(int pid);

    /// <summary>
    /// Clears all tracked process IDs.
    /// </summary>
    void ClearTrackedProcesses();

    /// <summary>
    /// Enumerates currently running client process IDs, sorted ascending.
    /// </summary>
    IReadOnlyList<int> GetRunningRobloxPids();

    /// <summary>
    /// Enumerates currently running client process IDs for the specified executable names (or configured names if null).
    /// </summary>
    IReadOnlyList<int> GetRunningClientPids(IEnumerable<string>? processNames = null) => GetRunningRobloxPids();

    /// <summary>
    /// Captures currently running client process IDs into a set.
    /// </summary>
    IReadOnlySet<int> CaptureRunningClientPids();

    /// <summary>
    /// Throttles successive client launches with a safety floor (minimum 500ms, default 1500ms).
    /// </summary>
    Task<TimeSpan> ThrottleLaunchAsync(TimeSpan? minDelay = null, CancellationToken ct = default);

    /// <summary>
    /// Probes for a specific process's visible main window within a timeout period.
    /// </summary>
    Task<nint> WaitForNewClientMainWindowAsync(
        int pid,
        TimeSpan timeout,
        Func<nint, bool>? windowValidator = null,
        CancellationToken ct = default);

    /// <summary>
    /// Probes for a newly spawned client's visible main window not in the previous PIDs set.
    /// </summary>
    Task<ClientWindowWaitResult> WaitForNewClientMainWindowAsync(
        IReadOnlySet<int> previousPids,
        TimeSpan? timeout = null,
        TimeSpan? pollInterval = null,
        CancellationToken ct = default);

    /// <summary>
    /// Probes for a newly spawned client's visible main window with an optional window validation predicate.
    /// </summary>
    Task<ClientWindowWaitResult> WaitForNewClientMainWindowAsync(
        IReadOnlySet<int> previousPids,
        TimeSpan? timeout,
        TimeSpan? pollInterval,
        Func<nint, bool>? windowValidator,
        CancellationToken ct = default) =>
        WaitForNewClientMainWindowAsync(previousPids, timeout, pollInterval, ct);

    /// <summary>
    /// Probes for a responsive client main window (visible and pumping Win32 messages).
    /// </summary>
    async Task<ClientReadinessResult> WaitForClientReadyAsync(
        int pid,
        ClientReadinessOptions? options = null,
        CancellationToken ct = default)
    {
        var timeout = options?.Timeout ?? TimeSpan.FromSeconds(45);
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var hwnd = await WaitForNewClientMainWindowAsync(pid, timeout, options?.WindowValidator, ct).ConfigureAwait(false);
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start);
        bool ready = hwnd != nint.Zero;
        return new ClientReadinessResult(ready, hwnd, ready, elapsed, !ready);
    }
}
