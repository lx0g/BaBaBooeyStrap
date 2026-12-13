namespace BaBaBooeyStrap.MultiInstance.Abstractions;

/// <summary>
/// Probes whether a launched Roblox client process has a visible, responsive main window ready to receive input/events.
/// </summary>
public interface IClientReadinessProbe
{
    Task<ClientReadinessResult> WaitForReadyAsync(
        int pid,
        ClientReadinessOptions? options = null,
        CancellationToken ct = default);
}

/// <summary>
/// Signal-driven readiness barrier replacing blind fixed settle delays (e.g., 1200ms sleeps) during launch handoff.
/// </summary>
public interface ILaunchReadinessBarrier
{
    /// <summary>
    /// Signals that the client process identified by <paramref name="pid"/> has completed startup/settings ingestion.
    /// </summary>
    void SignalClientReady(int pid);

    /// <summary>
    /// Signals that launch readiness for <paramref name="pid"/> failed or aborted.
    /// </summary>
    void SignalLaunchFailed(int pid, string? reason = null);

    /// <summary>
    /// Waits deterministically for either an explicit readiness signal or a responsive client window probe.
    /// </summary>
    Task<ClientReadinessResult> WaitForClientReadyAsync(
        int pid,
        ClientReadinessOptions? options = null,
        CancellationToken ct = default);

    /// <summary>
    /// Clears any cached readiness signal for <paramref name="pid"/>.
    /// </summary>
    void Reset(int pid);
}
