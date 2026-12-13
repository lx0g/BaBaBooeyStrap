using System.Diagnostics;

namespace BaBaBooeyStrap.Core.Companion;

public interface IWasapiAudioController
{
    Task SetProcessMutedAsync(int pid, bool muted, CancellationToken ct = default);

    Task<bool?> IsProcessMutedAsync(int pid, CancellationToken ct = default);

    Task EnforceFocusAutoMuteAsync(
        int? focusedRobloxPid,
        IReadOnlyCollection<int> allRobloxPids,
        bool autoMuteEnabled,
        CancellationToken ct = default);
}

public interface IProcessErgonomicsService
{
    Task ApplyProcessProfileAsync(
        int pid,
        ProcessPriorityClass priority,
        bool ecoQoS,
        CancellationToken ct = default);
}

public sealed record SessionTimerEntry(
    string TimerId,
    string Label,
    bool IsStopwatch,
    TimeSpan Duration,
    TimeSpan Remaining,
    bool IsRunning,
    DateTimeOffset? StartedAtUtc = null);

public sealed record CompanionHudSnapshot(
    long? PlaceId,
    string? GameName,
    string? JobId,
    string? ServerRegion,
    int? EstimatedPingMs,
    TimeSpan? ServerUptime,
    TimeSpan SessionDuration,
    string? AccountSlot,
    bool IsAutoMuted,
    bool IsEcoQoS,
    IReadOnlyList<SessionTimerEntry> Timers);

public interface ICompanionHudStateService
{
    CompanionHudSnapshot CurrentSnapshot { get; }

    event EventHandler<CompanionHudSnapshot>? SnapshotChanged;

    Task StartAsync(CancellationToken ct = default);

    Task StopAsync(CancellationToken ct = default);
}

public interface ISessionTimerService
{
    IReadOnlyList<SessionTimerEntry> GetTimers();

    SessionTimerEntry StartStopwatch(string label);

    SessionTimerEntry StartCountdown(string label, TimeSpan duration);

    bool PauseTimer(string timerId);

    bool ResumeTimer(string timerId);

    bool ResetTimer(string timerId);

    bool RemoveTimer(string timerId);

    string? GetPlaceNote(long placeId);

    void SetPlaceNote(long placeId, string? note);

    event EventHandler? TimersChanged;
}
