using System.Diagnostics;
using System.Threading.Channels;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Discord;
using BaBaBooeyStrap.Integrations.Matchmaking;
using BaBaBooeyStrap.Integrations.Window;

namespace BaBaBooeyStrap.Integrations.Watcher;

public sealed class WatcherSession : IDisposable
{
    private readonly WatcherData _data;
    private readonly IActivityWatcher _activityWatcher;
    private readonly IProcessLifecycleMonitor _processMonitor;
    private readonly IDiscordRpcService? _discordRpc;
    private readonly IWindowManipulation? _windowManipulation;
    private readonly ILogger _logger;
    private readonly Dictionary<int, DateTime> _registeredAutocloseStartTimes = new();
    private readonly TimeSpan _gracefulCloseTimeout;
    private readonly bool _ownsIntegrations;
    private readonly ISessionHistoryStore? _historyStore;
    private readonly IRobloxAuthService? _authService;
    private readonly IRoValraService? _matchmaking;
    private readonly IReadOnlyList<string> _processNames;
    private readonly Func<int, bool> _isRobloxPlayerProcess;
    private readonly record struct HistoryEvent(GameJoinEventArgs? Join = null, DateTime? End = null, DateTime? ServerStart = null);
    private int _activeRobloxPid;
    private int _disposed;

    public IReadOnlyList<string> ProcessNames => _processNames;

    public WatcherSession(
        WatcherData data,
        IActivityWatcher activityWatcher,
        IProcessLifecycleMonitor? processMonitor = null,
        IDiscordRpcService? discordRpc = null,
        IWindowManipulation? windowManipulation = null,
        ILogger? logger = null,
        TimeSpan? gracefulCloseTimeout = null,
        bool ownsIntegrations = false,
        ISessionHistoryStore? historyStore = null,
        IRobloxAuthService? authService = null,
        IRoValraService? matchmaking = null)
        : this(data, activityWatcher, processMonitor, discordRpc, windowManipulation, logger,
            gracefulCloseTimeout, ownsIntegrations, historyStore, authService, matchmaking, null, null)
    {
    }

    public WatcherSession(
        WatcherData data,
        IActivityWatcher activityWatcher,
        IEnumerable<string>? processNames,
        IProcessLifecycleMonitor? processMonitor = null,
        IDiscordRpcService? discordRpc = null,
        IWindowManipulation? windowManipulation = null,
        ILogger? logger = null,
        TimeSpan? gracefulCloseTimeout = null,
        bool ownsIntegrations = false,
        ISessionHistoryStore? historyStore = null,
        IRobloxAuthService? authService = null,
        IRoValraService? matchmaking = null)
        : this(data, activityWatcher, processMonitor, discordRpc, windowManipulation, logger,
            gracefulCloseTimeout, ownsIntegrations, historyStore, authService, matchmaking, processNames, null)
    {
    }

    internal WatcherSession(
        WatcherData data,
        IActivityWatcher activityWatcher,
        IProcessLifecycleMonitor? processMonitor,
        IDiscordRpcService? discordRpc,
        IWindowManipulation? windowManipulation,
        ILogger? logger,
        TimeSpan? gracefulCloseTimeout,
        bool ownsIntegrations,
        ISessionHistoryStore? historyStore,
        IRobloxAuthService? authService,
        IRoValraService? matchmaking,
        Func<int, bool>? isRobloxPlayerProcess)
        : this(data, activityWatcher, processMonitor, discordRpc, windowManipulation, logger,
            gracefulCloseTimeout, ownsIntegrations, historyStore, authService, matchmaking, null, isRobloxPlayerProcess)
    {
    }

    private WatcherSession(
        WatcherData data,
        IActivityWatcher activityWatcher,
        IProcessLifecycleMonitor? processMonitor,
        IDiscordRpcService? discordRpc,
        IWindowManipulation? windowManipulation,
        ILogger? logger,
        TimeSpan? gracefulCloseTimeout,
        bool ownsIntegrations,
        ISessionHistoryStore? historyStore,
        IRobloxAuthService? authService,
        IRoValraService? matchmaking,
        IEnumerable<string>? processNames,
        Func<int, bool>? isRobloxPlayerProcess)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _activityWatcher = activityWatcher ?? throw new ArgumentNullException(nameof(activityWatcher));
        _processMonitor = processMonitor ?? new ProcessLifecycleMonitor();
        _discordRpc = discordRpc;
        _windowManipulation = windowManipulation;
        _logger = logger ?? Logger.Current;
        _gracefulCloseTimeout = gracefulCloseTimeout ?? TimeSpan.FromSeconds(2);
        _ownsIntegrations = ownsIntegrations;
        _historyStore = historyStore;
        _authService = authService;
        _matchmaking = matchmaking;
        _processNames = NormalizeProcessNames(processNames);
        _isRobloxPlayerProcess = isRobloxPlayerProcess ?? (pid => IsRunningRobloxPlayerProcess(pid, _processNames));
        _activeRobloxPid = _data.ProcessId;
    }

    private static IReadOnlyList<string> NormalizeProcessNames(IEnumerable<string>? processNames)
    {
        if (processNames == null)
        {
            return ["RobloxPlayerBeta"];
        }

        var normalized = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string raw in processNames)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                throw new ArgumentException("Process name cannot be null, empty, or whitespace.", nameof(processNames));
            }

            string name = Path.GetFileNameWithoutExtension(raw.Trim());
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException($"Invalid process name '{raw}'.", nameof(processNames));
            }

            if (seen.Add(name))
            {
                normalized.Add(name);
            }
        }

        if (normalized.Count == 0)
        {
            throw new ArgumentException("At least one process name must be provided.", nameof(processNames));
        }

        return normalized.AsReadOnly();
    }

    public async Task RunAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        DateTime? mainStartTime = null;
        if (_processMonitor.TryGetProcessStartTimeUtc(_data.ProcessId, out var startUtc))
        {
            mainStartTime = startUtc;
        }

        if (_data.AutoclosePids != null)
        {
            foreach (int pid in _data.AutoclosePids)
            {
                if (_processMonitor.TryGetProcessStartTimeUtc(pid, out var autoStart))
                {
                    _registeredAutocloseStartTimes[pid] = autoStart;
                }
            }
        }

        var events = Channel.CreateUnbounded<HistoryEvent>(
            new UnboundedChannelOptions { SingleReader = true });
        var concreteWatcher = _activityWatcher as ActivityWatcher;
        void Joined(object? sender, GameJoinEventArgs join) =>
            events.Writer.TryWrite(new(Join: join, ServerStart: concreteWatcher?.CurrentActivity?.ServerStartTime));
        void Left(object? sender, GameLeaveEventArgs leave) => events.Writer.TryWrite(new(End: leave.Timestamp));
        void ServerStarted(object? sender, DateTime start)
        {
            if (concreteWatcher?.CurrentActivity?.ServerStartTime == start)
                events.Writer.TryWrite(new(ServerStart: start));
        }
        using var metadataCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var historyTask = Task.CompletedTask;
        if (_historyStore is not null)
        {
            _activityWatcher.GameJoined += Joined;
            _activityWatcher.GameLeft += Left;
            if (concreteWatcher is not null) concreteWatcher.ServerStartTimeParsed += ServerStarted;
            historyTask = PersistHistoryAsync(events.Reader, _historyStore, metadataCts.Token);
        }

        try
        {
            Volatile.Write(ref _activeRobloxPid, _data.ProcessId);
            if (!string.IsNullOrWhiteSpace(_data.LogFile)) _activityWatcher.StartWatching(_data.LogFile);
            var visitedPids = new HashSet<int> { _data.ProcessId };
            int currentPid = _data.ProcessId;
            DateTime? currentStartTime = mainStartTime;

            while (true)
            {
                await _processMonitor.WaitForProcessExitAsync(currentPid, currentStartTime, ct).ConfigureAwait(false);

                int nextRobloxChildPid = FindRunningRobloxChildPid(currentPid, currentStartTime, visitedPids);
                if (nextRobloxChildPid <= 0)
                {
                    break;
                }

                visitedPids.Add(nextRobloxChildPid);
                currentPid = nextRobloxChildPid;
                Volatile.Write(ref _activeRobloxPid, nextRobloxChildPid);
                currentStartTime = _processMonitor.TryGetProcessStartTimeUtc(nextRobloxChildPid, out var childStart)
                    ? childStart
                    : null;
            }
        }
        finally
        {
            try
            {
                await CleanupOnExitAsync(mainStartTime).ConfigureAwait(false);
            }
            finally
            {
                _activityWatcher.GameJoined -= Joined;
                _activityWatcher.GameLeft -= Left;
                if (concreteWatcher is not null) concreteWatcher.ServerStartTimeParsed -= ServerStarted;
                metadataCts.Cancel();
                events.Writer.TryComplete();
                await historyTask.ConfigureAwait(false);
            }
        }
    }

    private async Task PersistHistoryAsync(ChannelReader<HistoryEvent> events, ISessionHistoryStore store, CancellationToken ct)
    {
        string? activeId = null;
        async Task CloseAsync(DateTime end)
        {
            if (activeId is null) return;
            await store.RecordSessionEndAsync(activeId, end.ToUniversalTime()).ConfigureAwait(false);
            activeId = null;
        }

        await foreach (var item in events.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                if (item.Join is not { } join)
                {
                    if (item.End is { } end) await CloseAsync(end).ConfigureAwait(false);
                    else if (item.ServerStart is { } start && activeId is not null)
                        await store.RecordServerStartAsync(activeId, start.ToUniversalTime()).ConfigureAwait(false);
                    continue;
                }
                if (!long.TryParse(join.PlaceId, out var place) || place <= 0) continue;
                await CloseAsync(join.Timestamp).ConfigureAwait(false);
                var entry = new SessionHistoryEntry
                {
                    PlaceId = place,
                    UniverseId = long.TryParse(join.UniverseId, out var universe) ? universe : null,
                    JobId = join.JobId,
                    StartedAtUtc = join.Timestamp.ToUniversalTime(),
                    ServerStartedAtUtc = item.ServerStart?.ToUniversalTime(),
                    ProcessId = Volatile.Read(ref _activeRobloxPid) is > 0 and int activePid ? activePid : _data.ProcessId,
                    AccountUsername = _data.AccountUsername,
                    AccountId = _data.AccountId
                };
                if (!ct.IsCancellationRequested)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    try
                    {
                        var info = _authService?.GetGameInfoByPlaceIdAsync(place, timeout.Token) ?? Task.FromResult<RobloxGameInfo?>(null);
                        var location = _matchmaking?.ResolveServerLocationAsync(join.ServerIp, timeout.Token) ?? Task.FromResult<ServerLocationInfo?>(null);
                        await Task.WhenAll(info, location).ConfigureAwait(false);
                        var game = await info.ConfigureAwait(false);
                        var region = await location.ConfigureAwait(false);
                        entry.GameName = game?.Name;
                        entry.UniverseId ??= game?.UniverseId;
                        entry.ServerRegion = region?.RegionCode;
                        entry.EstimatedPingMs = region?.EstimatedPingMs;
                    }
                    catch (Exception ex) { _logger.Debug("WatcherSession", $"Session metadata unavailable: {ex.Message}"); }
                }
                await store.RecordSessionStartAsync(entry).ConfigureAwait(false);
                activeId = entry.SessionId;
            }
            catch (Exception ex) { _logger.Warn("WatcherSession", $"Could not record play history: {ex.Message}"); }
        }
        try { await CloseAsync(DateTime.UtcNow).ConfigureAwait(false); }
        catch (Exception ex) { _logger.Warn("WatcherSession", $"Could not close play history: {ex.Message}"); }
    }

    private int FindRunningRobloxChildPid(int parentPid, DateTime? parentStartTimeUtc, HashSet<int> visitedPids)
    {
        foreach (int childPid in _processMonitor.GetChildProcessIds(parentPid))
        {
            if (visitedPids.Contains(childPid))
            {
                continue;
            }

            if (parentStartTimeUtc.HasValue &&
                _processMonitor.TryGetProcessStartTimeUtc(childPid, out DateTime childStartTimeUtc) &&
                childStartTimeUtc < parentStartTimeUtc.Value - TimeSpan.FromSeconds(1))
            {
                continue;
            }

            if (_isRobloxPlayerProcess(childPid))
            {
                return childPid;
            }
        }

        return 0;
    }

    internal static bool IsProcessNameMatch(string? processName, IReadOnlyList<string> processNames)
    {
        if (string.IsNullOrWhiteSpace(processName)) return false;

        for (int i = 0; i < processNames.Count; i++)
        {
            if (processName.Equals(processNames[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsRunningRobloxPlayerProcess(int pid, IReadOnlyList<string> processNames)
    {
        if (pid <= 0) return false;

        try
        {
            using var proc = Process.GetProcessById(pid);
            return !proc.HasExited && IsProcessNameMatch(proc.ProcessName, processNames);
        }
        catch
        {
            return false;
        }
    }

    private async Task CleanupOnExitAsync(DateTime? parentStartTimeUtc)
    {
        try { await _activityWatcher.StopWatchingAsync().ConfigureAwait(false); } catch { }
        if (_windowManipulation != null)
        {
            try { await _windowManipulation.StopHookAsync().ConfigureAwait(false); } catch { }
        }

        if (_discordRpc != null)
        {
            try
            {
                await _discordRpc.ClearPresenceAsync().WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
            catch { }
            try { await _discordRpc.DisconnectAsync().ConfigureAwait(false); } catch { }
        }

        var pidsToClose = new Dictionary<int, DateTime?>();

        if (_data.AutoclosePids != null)
        {
            foreach (int pid in _data.AutoclosePids)
            {
                _registeredAutocloseStartTimes.TryGetValue(pid, out var recordedStart);
                pidsToClose[pid] = recordedStart == default ? null : recordedStart;
            }
        }

        foreach (int childPid in _processMonitor.GetChildProcessIds(_data.ProcessId))
        {
            if (_isRobloxPlayerProcess(childPid))
            {
                continue;
            }

            if (!pidsToClose.ContainsKey(childPid))
            {
                DateTime? childStartTimeUtc = _processMonitor.TryGetProcessStartTimeUtc(childPid, out var childStart)
                    ? childStart
                    : null;

                if (parentStartTimeUtc.HasValue &&
                    childStartTimeUtc.HasValue &&
                    childStartTimeUtc.Value < parentStartTimeUtc.Value - TimeSpan.FromSeconds(1))
                {
                    continue;
                }

                pidsToClose[childPid] = childStartTimeUtc;
            }
        }

        foreach (var (pid, expectedStart) in pidsToClose)
        {
            try
            {
                _processMonitor.TerminateProcessSafely(pid, expectedStart, _gracefulCloseTimeout);
            }
            catch (Exception ex)
            {
                _logger.Debug("WatcherSession", $"Failed to close PID {pid}: {ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        try { _activityWatcher.Dispose(); } catch { }
        if (_ownsIntegrations)
        {
            try { (_windowManipulation as IDisposable)?.Dispose(); } catch { }
            try { (_discordRpc as IDisposable)?.Dispose(); } catch { }
        }
        GC.SuppressFinalize(this);
    }
}
