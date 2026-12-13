using System.Diagnostics;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Matchmaking;
using BaBaBooeyStrap.Integrations.Window;

namespace BaBaBooeyStrap.Integrations.Companion;

public sealed class CompanionHudStateService : ICompanionHudStateService, IAsyncDisposable
{
    private static readonly TimeSpan HistoryCacheRefreshInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FallbackPingCacheTtl = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LateDiscoverySessionWindow = TimeSpan.FromHours(24);

    private readonly IRunningInstanceTracker _instances;
    private readonly ISessionHistoryStore _history;
    private readonly ISessionTimerService _timers;
    private readonly IWasapiAudioController _audio;
    private readonly IProcessErgonomicsService _ergonomics;
    private readonly Func<CompanionSettings> _getSettings;
    private readonly TimeProvider _clock;
    private readonly IRoValraService? _matchmaking;

    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Dictionary<(int Pid, DateTimeOffset Start), (ProcessPriorityClass Priority, bool Eco)> _applied = [];
    private readonly Dictionary<(long PlaceId, string JobId), (int? PingMs, DateTimeOffset FetchedUtc)> _fallbackPingCache = [];
    private CancellationTokenSource? _stop;
    private Task? _loop;
    private CompanionHudSnapshot _snapshot = new(null, null, null, null, null, null, TimeSpan.Zero, null, false, false, []);
    private int _disposed;

    private IReadOnlyList<SessionHistoryEntry> _cachedHistory = [];
    private DateTimeOffset _lastHistoryFetchUtc = DateTimeOffset.MinValue;
    private int? _lastHistoryDisplayPid;
    private DateTimeOffset? _lastHistoryDisplayStart;

    public CompanionHudStateService(
        IRunningInstanceTracker instances,
        ISessionHistoryStore history,
        ISessionTimerService timers,
        IWasapiAudioController audio,
        IProcessErgonomicsService ergonomics,
        Func<CompanionSettings> getSettings)
        : this(instances, history, timers, audio, ergonomics, getSettings, clock: null, matchmaking: null)
    {
    }

    public CompanionHudStateService(
        IRunningInstanceTracker instances,
        ISessionHistoryStore history,
        ISessionTimerService timers,
        IWasapiAudioController audio,
        IProcessErgonomicsService ergonomics,
        Func<CompanionSettings> getSettings,
        TimeProvider? clock = null,
        IRoValraService? matchmaking = null)
    {
        _instances = instances ?? throw new ArgumentNullException(nameof(instances));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _timers = timers ?? throw new ArgumentNullException(nameof(timers));
        _audio = audio ?? throw new ArgumentNullException(nameof(audio));
        _ergonomics = ergonomics ?? throw new ArgumentNullException(nameof(ergonomics));
        _getSettings = getSettings ?? throw new ArgumentNullException(nameof(getSettings));
        _clock = clock ?? TimeProvider.System;
        _matchmaking = matchmaking;
    }

    public CompanionHudSnapshot CurrentSnapshot => Volatile.Read(ref _snapshot);
    public event EventHandler<CompanionHudSnapshot>? SnapshotChanged;

    public async Task StartAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_loop is not null) return;
            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            _loop = Task.Run(() => PollAsync(token), CancellationToken.None);
        }
        finally
        {
            try { _lifecycle.Release(); } catch (ObjectDisposedException) { }
        }
    }

    public Task RefreshOnceAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return RefreshAsync(ct);
    }

    private async Task PollAsync(CancellationToken ct)
    {
        using var ticks = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await RefreshAsync(ct).ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Logger.Current.Debug("CompanionHUD", $"Could not refresh HUD: {ex.Message}");
            }
        }
        while (await ticks.WaitForNextTickAsync(ct).ConfigureAwait(false));
    }

    private async Task RefreshAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        CancellationTokenSource linkedCts;
        try
        {
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token);
        }
        catch (ObjectDisposedException)
        {
            throw new ObjectDisposedException(nameof(CompanionHudStateService));
        }

        CompanionHudSnapshot next;
        using (linkedCts)
        {
            var effectiveCt = linkedCts.Token;
            try
            {
                await _refreshLock.WaitAsync(effectiveCt).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (Volatile.Read(ref _disposed) != 0 && !ct.IsCancellationRequested)
            {
                throw new ObjectDisposedException(nameof(CompanionHudStateService));
            }
            catch (ObjectDisposedException)
            {
                throw new ObjectDisposedException(nameof(CompanionHudStateService));
            }

            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

                var settings = _getSettings();
                var running = _instances.GetRunningInstances();
                var focused = running.FirstOrDefault(i => i.IsFocused);
                var display = focused ?? running.FirstOrDefault();
                var pids = running.Select(i => i.ProcessId).ToArray();

                try
                {
                    await _audio.EnforceFocusAutoMuteAsync(focused?.ProcessId, pids, settings.AutoMuteBackgroundInstances, effectiveCt)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (!effectiveCt.IsCancellationRequested)
                {
                    Logger.Current.Debug("CompanionHUD", $"Focus auto-mute update failed: {ex.Message}");
                }

                var liveKeys = running.Select(i => (i.ProcessId, i.StartedAtUtc)).ToHashSet();
                foreach (var key in _applied.Keys.Where(k => !liveKeys.Contains(k)).ToArray())
                {
                    _applied.Remove(key);
                }

                foreach (var instance in running)
                {
                    bool eco = settings.BackgroundInstanceEcoQoS && !instance.IsFocused;
                    var priority = instance.IsFocused ? settings.ActiveInstancePriority : ProcessPriorityClass.Normal;
                    var key = (instance.ProcessId, instance.StartedAtUtc);
                    bool managed = _applied.TryGetValue(key, out var previous);
                    if ((!managed && !eco && priority == ProcessPriorityClass.Normal) || (managed && previous == (priority, eco)))
                    {
                        continue;
                    }

                    try
                    {
                        await _ergonomics.ApplyProcessProfileAsync(instance.ProcessId, priority, eco, effectiveCt).ConfigureAwait(false);
                        _applied[key] = (priority, eco);
                    }
                    catch (Exception ex) when (!effectiveCt.IsCancellationRequested)
                    {
                        Logger.Current.Debug("CompanionHUD", $"Could not update PID {instance.ProcessId}: {ex.Message}");
                    }
                }

                DateTimeOffset nowUtc = _clock.GetUtcNow();
                SessionHistoryEntry? entry = null;
                if (display is not null)
                {
                    bool displayChanged = _lastHistoryDisplayPid != display.ProcessId ||
                                          _lastHistoryDisplayStart != display.StartedAtUtc;
                    bool cacheStale = (nowUtc - _lastHistoryFetchUtc) >= HistoryCacheRefreshInterval;

                    if (_cachedHistory.Count == 0 || displayChanged || cacheStale)
                    {
                        try
                        {
                            _cachedHistory = await _history.GetRecentAsync(500, effectiveCt).ConfigureAwait(false);
                            _lastHistoryFetchUtc = nowUtc;
                            _lastHistoryDisplayPid = display.ProcessId;
                            _lastHistoryDisplayStart = display.StartedAtUtc;
                        }
                        catch (OperationCanceledException) when (effectiveCt.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception ex) when (!effectiveCt.IsCancellationRequested)
                        {
                            Logger.Current.Debug("CompanionHUD", $"Failed to read recent session history: {ex.Message}");
                        }
                    }

                    entry = FindMatchingHistoryEntry(_cachedHistory, display);
                    if (entry is null && !displayChanged && !cacheStale)
                    {
                        // Refresh once if active instance just joined a game since last poll
                        try
                        {
                            _cachedHistory = await _history.GetRecentAsync(500, effectiveCt).ConfigureAwait(false);
                            _lastHistoryFetchUtc = nowUtc;
                            entry = FindMatchingHistoryEntry(_cachedHistory, display);
                        }
                        catch (OperationCanceledException) when (effectiveCt.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception ex) when (!effectiveCt.IsCancellationRequested)
                        {
                            Logger.Current.Debug("CompanionHUD", $"Failed to refresh session history: {ex.Message}");
                        }
                    }
                }

                var elapsed = nowUtc - (entry?.StartedAtUtc ?? display?.StartedAtUtc ?? nowUtc);
                bool muted = false;
                if (display is not null && settings.AutoMuteBackgroundInstances)
                {
                    try
                    {
                        muted = await _audio.IsProcessMutedAsync(display.ProcessId, effectiveCt).ConfigureAwait(false) == true;
                    }
                    catch (Exception ex) when (!effectiveCt.IsCancellationRequested)
                    {
                        Logger.Current.Debug("CompanionHUD", $"Failed to query mute state for PID {display.ProcessId}: {ex.Message}");
                    }
                }

                bool ecoActive = display is not null &&
                                 _applied.TryGetValue((display.ProcessId, display.StartedAtUtc), out var profile) &&
                                 profile.Eco;

                TimeSpan? serverUptime = entry?.ServerStartedAtUtc is { } serverStart
                    ? nowUtc - serverStart
                    : null;
                if (serverUptime < TimeSpan.Zero)
                {
                    serverUptime = TimeSpan.Zero;
                }

                int? pingMs = entry?.EstimatedPingMs;
                if (pingMs is null && entry?.PlaceId is > 0 && !string.IsNullOrWhiteSpace(entry.JobId) && _matchmaking is not null)
                {
                    var pingCacheKey = (entry.PlaceId, entry.JobId.Trim().ToUpperInvariant());
                    if (_fallbackPingCache.TryGetValue(pingCacheKey, out var cachedPing) &&
                        nowUtc >= cachedPing.FetchedUtc &&
                        (nowUtc - cachedPing.FetchedUtc) < FallbackPingCacheTtl)
                    {
                        pingMs = cachedPing.PingMs;
                    }
                    else
                    {
                        try
                        {
                            var servers = await _matchmaking.GetPublicServersAsync(entry.PlaceId, effectiveCt).ConfigureAwait(false);
                            pingMs = servers.FirstOrDefault(s => string.Equals(s.Id, entry.JobId, StringComparison.OrdinalIgnoreCase))?.PingMs;
                        }
                        catch (OperationCanceledException) when (effectiveCt.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch
                        {
                            pingMs = null;
                        }

                        if (_fallbackPingCache.Count >= 64)
                        {
                            _fallbackPingCache.Clear();
                        }

                        _fallbackPingCache[pingCacheKey] = (pingMs, nowUtc);
                    }
                }

                next = new CompanionHudSnapshot(
                    entry?.PlaceId,
                    entry?.GameName,
                    entry?.JobId,
                    entry?.ServerRegion,
                    pingMs,
                    serverUptime,
                    elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed,
                    display?.ShortLabel,
                    muted,
                    ecoActive,
                    _timers.GetTimers());

                Volatile.Write(ref _snapshot, next);
            }
            catch (OperationCanceledException) when (Volatile.Read(ref _disposed) != 0 && !ct.IsCancellationRequested)
            {
                throw new ObjectDisposedException(nameof(CompanionHudStateService));
            }
            finally
            {
                try { _refreshLock.Release(); } catch (ObjectDisposedException) { }
            }
        }

        if (Volatile.Read(ref _disposed) == 0)
        {
            RaiseSnapshotChanged(next);
        }
    }

    private static SessionHistoryEntry? FindMatchingHistoryEntry(
        IReadOnlyList<SessionHistoryEntry> recent,
        RunningRobloxInstance display)
    {
        var accurateCutoff = display.StartedAtUtc > DateTimeOffset.MinValue.AddSeconds(10)
            ? display.StartedAtUtc.AddSeconds(-10)
            : DateTimeOffset.MinValue;
        var lateDiscoveryCutoff = display.StartedAtUtc > DateTimeOffset.MinValue + LateDiscoverySessionWindow
            ? display.StartedAtUtc - LateDiscoverySessionWindow
            : DateTimeOffset.MinValue;

        var orderedActive = recent
            .Where(e => e.EndedAtUtc is null)
            .OrderByDescending(e => e.StartedAtUtc)
            .ToArray();

        // 1. Prefer accurate matches within [-10s, +inf) of tracker/launch timestamp
        var pidAccurate = orderedActive.FirstOrDefault(e =>
            e.ProcessId == display.ProcessId &&
            e.StartedAtUtc >= accurateCutoff);
        if (pidAccurate is not null)
        {
            return pidAccurate;
        }

        if (display.AccountId.HasValue)
        {
            var accountIdAccurate = orderedActive.FirstOrDefault(e =>
                e.AccountId == display.AccountId &&
                e.StartedAtUtc >= accurateCutoff);
            if (accountIdAccurate is not null)
            {
                return accountIdAccurate;
            }
        }

        if (!string.IsNullOrWhiteSpace(display.Username))
        {
            var usernameAccurate = orderedActive.FirstOrDefault(e =>
                string.Equals(e.AccountUsername, display.Username, StringComparison.OrdinalIgnoreCase) &&
                e.StartedAtUtc >= accurateCutoff);
            if (usernameAccurate is not null)
            {
                return usernameAccurate;
            }
        }

        // 2. Late-tracker-discovery fallback when _firstSeenUtc is >10s after actual game join
        var pidFallback = orderedActive.FirstOrDefault(e =>
            e.ProcessId == display.ProcessId &&
            e.StartedAtUtc >= lateDiscoveryCutoff);
        if (pidFallback is not null)
        {
            return pidFallback;
        }

        if (display.AccountId.HasValue)
        {
            var accountIdFallback = orderedActive
                .Where(e => e.AccountId == display.AccountId && e.StartedAtUtc >= lateDiscoveryCutoff)
                .OrderByDescending(e => e.ProcessId is null || e.ProcessId == display.ProcessId)
                .ThenByDescending(e => e.StartedAtUtc)
                .FirstOrDefault();
            if (accountIdFallback is not null)
            {
                return accountIdFallback;
            }
        }

        if (!string.IsNullOrWhiteSpace(display.Username))
        {
            return orderedActive
                .Where(e =>
                    string.Equals(e.AccountUsername, display.Username, StringComparison.OrdinalIgnoreCase) &&
                    e.StartedAtUtc >= lateDiscoveryCutoff)
                .OrderByDescending(e => e.ProcessId is null || e.ProcessId == display.ProcessId)
                .ThenByDescending(e => e.StartedAtUtc)
                .FirstOrDefault();
        }

        return null;
    }

    private void RaiseSnapshotChanged(CompanionHudSnapshot snapshot)
    {
        var handlers = SnapshotChanged;
        if (handlers == null) return;

        foreach (EventHandler<CompanionHudSnapshot> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, snapshot);
            }
            catch (Exception ex)
            {
                Logger.Current.Debug("CompanionHUD", $"SnapshotChanged handler failed: {ex.Message}");
            }
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            await StopCoreAsync(ct).ConfigureAwait(false);
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposed) != 0)
        {
            // Concurrent DisposeAsync tore down lifecycle/refresh semaphores; treat StopAsync as idempotent.
        }
    }

    private async Task StopCoreAsync(CancellationToken ct)
    {
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_loop is not null)
            {
                _stop!.Cancel();
                try { await _loop.ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                finally
                {
                    _stop.Dispose();
                    _stop = null;
                    _loop = null;
                }
            }

            await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                try
                {
                    await _audio.EnforceFocusAutoMuteAsync(null, [], false).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Logger.Current.Debug("CompanionHUD", $"Could not restore audio mute state: {ex.Message}");
                }

                try
                {
                    foreach (var instance in _instances.GetRunningInstances())
                    {
                        if (!_applied.ContainsKey((instance.ProcessId, instance.StartedAtUtc))) continue;
                        try
                        {
                            await _ergonomics.ApplyProcessProfileAsync(instance.ProcessId, ProcessPriorityClass.Normal, false)
                                .ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            Logger.Current.Debug("CompanionHUD", $"Could not restore PID {instance.ProcessId}: {ex.Message}");
                        }
                    }
                }
                finally
                {
                    _applied.Clear();
                    _fallbackPingCache.Clear();
                }
            }
            finally
            {
                try { _refreshLock.Release(); } catch (ObjectDisposedException) { }
            }
        }
        finally
        {
            try { _lifecycle.Release(); } catch (ObjectDisposedException) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try { _disposeCts.Cancel(); } catch (ObjectDisposedException) { }
        await StopCoreAsync(CancellationToken.None).ConfigureAwait(false);
        _disposeCts.Dispose();
        _refreshLock.Dispose();
        _lifecycle.Dispose();
    }
}
