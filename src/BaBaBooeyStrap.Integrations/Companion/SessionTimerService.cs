using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.Storage;

namespace BaBaBooeyStrap.Integrations.Companion;

public sealed class SessionTimerService(TimeProvider? clock = null, string? notesDirectory = null) : ISessionTimerService
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _sync = new();
    private readonly Dictionary<string, TimerState> _timers = [];
    private sealed record TimerState(SessionTimerEntry Entry, long Tick);
    public sealed class PlaceNote { public string? Text { get; set; } }

    public event EventHandler? TimersChanged;

    public IReadOnlyList<SessionTimerEntry> GetTimers()
    {
        lock (_sync) return _timers.Values.Select(Snapshot).ToList();
    }

    public SessionTimerEntry StartStopwatch(string label) => Add(label, true, TimeSpan.Zero);

    public SessionTimerEntry StartCountdown(string label, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        return Add(label, false, duration);
    }

    private SessionTimerEntry Add(string label, bool stopwatch, TimeSpan duration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        var entry = new SessionTimerEntry(Guid.NewGuid().ToString("N"), label.Trim(), stopwatch, duration, duration,
            true, _clock.GetUtcNow());
        lock (_sync) _timers.Add(entry.TimerId, new(entry, _clock.GetTimestamp()));
        RaiseTimersChanged();
        return entry;
    }

    private SessionTimerEntry Snapshot(TimerState state)
    {
        var entry = state.Entry;
        if (!entry.IsRunning) return entry;
        var elapsed = _clock.GetElapsedTime(state.Tick);
        var remaining = entry.IsStopwatch ? entry.Remaining + elapsed : entry.Remaining - elapsed;
        return remaining <= TimeSpan.Zero && !entry.IsStopwatch
            ? entry with { Remaining = TimeSpan.Zero, IsRunning = false, StartedAtUtc = null }
            : entry with { Remaining = remaining };
    }

    private bool Change(string id, Func<SessionTimerEntry, SessionTimerEntry?> update)
    {
        lock (_sync)
        {
            if (!_timers.TryGetValue(id, out var state)) return false;
            var next = update(Snapshot(state));
            if (next is null) return false;
            _timers[id] = new(next, _clock.GetTimestamp());
        }
        RaiseTimersChanged();
        return true;
    }

    public bool PauseTimer(string timerId) => Change(timerId, e =>
        e.IsRunning ? e with { IsRunning = false, StartedAtUtc = null } : null);

    public bool ResumeTimer(string timerId) => Change(timerId, e =>
        !e.IsRunning && (e.IsStopwatch || e.Remaining > TimeSpan.Zero)
            ? e with { IsRunning = true, StartedAtUtc = _clock.GetUtcNow() } : null);

    public bool ResetTimer(string timerId) => Change(timerId, e =>
        e with { Remaining = e.Duration, IsRunning = false, StartedAtUtc = null });

    public bool RemoveTimer(string timerId)
    {
        lock (_sync) if (!_timers.Remove(timerId)) return false;
        RaiseTimersChanged();
        return true;
    }

    private JsonManager<PlaceNote> GetNoteStore(long placeId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(placeId);
        return new(Path.Combine(notesDirectory ?? Path.Combine(Paths.Base, "PlaceNotes"), $"{placeId}.json"));
    }

    public string? GetPlaceNote(long placeId)
    {
        var store = GetNoteStore(placeId);
        if (!File.Exists(store.FileLocation)) return null;
        store.Load();
        return store.Prop.Text;
    }

    public void SetPlaceNote(long placeId, string? note)
    {
        var store = GetNoteStore(placeId);
        if (string.IsNullOrWhiteSpace(note))
        {
            if (File.Exists(store.FileLocation))
            {
                try { File.Delete(store.FileLocation); } catch { }
            }
            return;
        }

        store.Prop.Text = note.Trim();
        store.Save();
    }

    private void RaiseTimersChanged()
    {
        var handlers = TimersChanged;
        if (handlers == null) return;

        foreach (EventHandler handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch
            {
            }
        }
    }
}
