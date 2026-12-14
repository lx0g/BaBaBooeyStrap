using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Networking;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Companion;
using BaBaBooeyStrap.Integrations.Matchmaking;
using BaBaBooeyStrap.Integrations.Window;

namespace BaBaBooeyStrap.App.ViewModels;

public sealed class CompanionViewModel : ViewModelBase, IDisposable
{
    private readonly Settings _settings;
    private readonly IRobloxAuthService? _injectedAuthService;
    private readonly ConcurrentDictionary<long, RobloxGameInfo> _gameInfoCache = new();
    private readonly ICompanionHudStateService? _hudStateService;
    private readonly ISessionTimerService _timerService;
    private readonly ISessionHistoryStore _historyStore;
    private readonly IRoValraService _roValraService;
    private readonly IWasapiAudioController _wasapiAudioController;
    private readonly IProcessErgonomicsService _processErgonomicsService;
    private readonly WindowManipulationService? _windowManipulationService;
    private readonly WindowTilingService? _windowTilingService;
    private readonly Action<string, object?[]> _setLocalizedStatus;

    private CompanionHudSnapshot _currentSnapshot;
    private ServerHopResult? _lastServerHopResult;
    private bool _isLoadingServers;
    private string _statusMessage = string.Empty;
    private int _disposed;

    public CompanionViewModel(
        Settings settings,
        ICompanionHudStateService? hudStateService,
        ISessionTimerService timerService,
        ISessionHistoryStore historyStore,
        IRoValraService roValraService,
        IWasapiAudioController wasapiAudioController,
        IProcessErgonomicsService processErgonomicsService,
        WindowManipulationService? windowManipulationService = null,
        WindowTilingService? windowTilingService = null,
        Action<string, object?[]>? setLocalizedStatus = null,
        IRobloxAuthService? authService = null)
    {
        _injectedAuthService = authService;
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _hudStateService = hudStateService;
        _timerService = timerService ?? throw new ArgumentNullException(nameof(timerService));
        _historyStore = historyStore ?? throw new ArgumentNullException(nameof(historyStore));
        _roValraService = roValraService ?? throw new ArgumentNullException(nameof(roValraService));
        _wasapiAudioController = wasapiAudioController ?? throw new ArgumentNullException(nameof(wasapiAudioController));
        _processErgonomicsService = processErgonomicsService ?? throw new ArgumentNullException(nameof(processErgonomicsService));
        _windowManipulationService = windowManipulationService;
        _windowTilingService = windowTilingService;
        _setLocalizedStatus = setLocalizedStatus ?? ((_, _) => { });

        _currentSnapshot = _hudStateService?.CurrentSnapshot
            ?? new CompanionHudSnapshot(null, null, null, null, null, null, TimeSpan.Zero, null, false, false, Array.Empty<SessionTimerEntry>());

        if (_hudStateService != null)
        {
            _hudStateService.SnapshotChanged += OnHudSnapshotChanged;
        }
        _timerService.TimersChanged += OnTimersChanged;
    }

    public ObservableCollection<SessionTimerEntry> Timers { get; } = new();
    public ObservableCollection<SessionHistoryEntry> RecentSessions { get; } = new();
    public ObservableCollection<PublicServerBrowserEntry> PublicServers { get; } = new();

    public IReadOnlyList<HudCorner> AvailableHudCorners { get; } = Enum.GetValues<HudCorner>();
    public IReadOnlyList<ProcessPriorityClass> AvailableProcessPriorities { get; } =
    [
        ProcessPriorityClass.Idle,
        ProcessPriorityClass.BelowNormal,
        ProcessPriorityClass.Normal,
        ProcessPriorityClass.AboveNormal,
        ProcessPriorityClass.High
    ];

    public WindowManipulationService? WindowManipulation => _windowManipulationService;
    public WindowTilingService? WindowTiling => _windowTilingService;

    private CompanionSettings Companion => _settings.Companion;

    public bool HudEnabled
    {
        get => Companion.HudEnabled;
        set => SetModelProperty(Companion.HudEnabled, value, v => Companion.HudEnabled = v);
    }

    public string HudHotkey
    {
        get => Companion.HudHotkey;
        set => SetModelProperty(Companion.HudHotkey, value ?? string.Empty, v => Companion.HudHotkey = v);
    }

    public string CommandBarHotkey
    {
        get => Companion.CommandBarHotkey;
        set => SetModelProperty(Companion.CommandBarHotkey, value ?? string.Empty, v => Companion.CommandBarHotkey = v);
    }

    public double HudOpacity
    {
        get => Companion.HudOpacity;
        set
        {
            double clamped = Math.Clamp(double.IsFinite(value) ? value : 0.88, 0.1, 1.0);
            if (Math.Abs(Companion.HudOpacity - clamped) > 0.0001)
            {
                Companion.HudOpacity = clamped;
                OnPropertyChanged();
            }
        }
    }

    public HudCorner HudCorner
    {
        get => Companion.HudCorner;
        set => SetModelProperty(Companion.HudCorner, value, v => Companion.HudCorner = v);
    }

    public bool AutoMuteBackgroundInstances
    {
        get => Companion.AutoMuteBackgroundInstances;
        set => SetModelProperty(Companion.AutoMuteBackgroundInstances, value, v => Companion.AutoMuteBackgroundInstances = v);
    }

    public ProcessPriorityClass ActiveInstancePriority
    {
        get => Companion.ActiveInstancePriority;
        set => SetModelProperty(Companion.ActiveInstancePriority, value, v => Companion.ActiveInstancePriority = v);
    }

    public bool BackgroundInstanceEcoQoS
    {
        get => Companion.BackgroundInstanceEcoQoS;
        set => SetModelProperty(Companion.BackgroundInstanceEcoQoS, value, v => Companion.BackgroundInstanceEcoQoS = v);
    }

    public bool AutoBorderlessOnLaunch
    {
        get => Companion.AutoBorderlessOnLaunch;
        set => SetModelProperty(Companion.AutoBorderlessOnLaunch, value, v => Companion.AutoBorderlessOnLaunch = v);
    }

    public bool ComplianceAcknowledged
    {
        get => Companion.ComplianceAcknowledged;
        set => SetModelProperty(Companion.ComplianceAcknowledged, value, v => Companion.ComplianceAcknowledged = v);
    }

    public CompanionHudSnapshot CurrentSnapshot
    {
        get => _currentSnapshot;
        private set => SetProperty(ref _currentSnapshot, value);
    }

    public ServerHopResult? LastServerHopResult
    {
        get => _lastServerHopResult;
        private set => SetProperty(ref _lastServerHopResult, value);
    }

    public bool IsLoadingServers
    {
        get => _isLoadingServers;
        private set => SetProperty(ref _isLoadingServers, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        RefreshTimers();
        if (_hudStateService != null)
        {
            CurrentSnapshot = _hudStateService.CurrentSnapshot;
        }
        await RefreshHistoryAsync(ct: ct).ConfigureAwait(true);
    }

    public void RefreshFromSettings()
    {
        OnPropertyChanged(nameof(HudEnabled));
        OnPropertyChanged(nameof(HudHotkey));
        OnPropertyChanged(nameof(CommandBarHotkey));
        OnPropertyChanged(nameof(HudOpacity));
        OnPropertyChanged(nameof(HudCorner));
        OnPropertyChanged(nameof(AutoMuteBackgroundInstances));
        OnPropertyChanged(nameof(ActiveInstancePriority));
        OnPropertyChanged(nameof(BackgroundInstanceEcoQoS));
        OnPropertyChanged(nameof(AutoBorderlessOnLaunch));
        OnPropertyChanged(nameof(ComplianceAcknowledged));
    }

    public void RefreshLocalizedProperties()
    {
        OnPropertyChanged(nameof(CurrentSnapshot));
    }

    public Task StartHudAsync(CancellationToken ct = default) =>
        _hudStateService != null ? _hudStateService.StartAsync(ct) : Task.CompletedTask;

    public Task StopHudAsync(CancellationToken ct = default) =>
        _hudStateService != null ? _hudStateService.StopAsync(ct) : Task.CompletedTask;

    public SessionTimerEntry StartStopwatch(string label)
    {
        var entry = _timerService.StartStopwatch(label);
        RefreshTimers();
        return entry;
    }

    public SessionTimerEntry StartCountdown(string label, TimeSpan duration)
    {
        var entry = _timerService.StartCountdown(label, duration);
        RefreshTimers();
        return entry;
    }

    public bool PauseTimer(string timerId)
    {
        bool ok = _timerService.PauseTimer(timerId);
        RefreshTimers();
        return ok;
    }

    public bool ResumeTimer(string timerId)
    {
        bool ok = _timerService.ResumeTimer(timerId);
        RefreshTimers();
        return ok;
    }

    public bool ResetTimer(string timerId)
    {
        bool ok = _timerService.ResetTimer(timerId);
        RefreshTimers();
        return ok;
    }

    public bool RemoveTimer(string timerId)
    {
        bool ok = _timerService.RemoveTimer(timerId);
        RefreshTimers();
        return ok;
    }

    public void RefreshTimers()
    {
        var list = _timerService.GetTimers();
        Timers.Clear();
        foreach (var entry in list)
        {
            Timers.Add(entry);
        }
    }

    public string? GetPlaceNote(long placeId) => _timerService.GetPlaceNote(placeId);

    public void SetPlaceNote(long placeId, string? note) => _timerService.SetPlaceNote(placeId, note);

    public async Task RefreshHistoryAsync(int limit = 50, CancellationToken ct = default)
    {
        var sessions = await _historyStore.GetRecentAsync(limit, ct).ConfigureAwait(true);
        RecentSessions.Clear();
        foreach (var session in sessions)
        {
            RecentSessions.Add(session);
        }
    }

    public async Task<RobloxGameInfo?> ResolveGameInfoAsync(long placeId, CancellationToken ct = default)
    {
        if (placeId <= 0) return null;
        ct.ThrowIfCancellationRequested();
        if (_gameInfoCache.TryGetValue(placeId, out var cached)) return cached;

        using var auth = _injectedAuthService == null ? new RobloxAuthService(AppHttpClientFactory.Shared) : null;
        var info = await (_injectedAuthService ?? auth!).GetGameInfoByPlaceIdAsync(placeId, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (info != null) _gameInfoCache[placeId] = info;
        return info;
    }

    public IReadOnlyList<SavedBrowserGame> SavedBrowserGames => GetSavedBrowserGames();

    public IReadOnlyList<SavedBrowserGame> GetSavedBrowserGames() =>
        (Companion.SavedBrowserGames ?? []).Select(g => g.Clone()).ToList();

    public SavedBrowserGame SaveBrowserGame(long placeId, string? name, string? thumbnailUrl)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(placeId);
        var games = Companion.SavedBrowserGames ??= [];
        var game = games.FirstOrDefault(g => g.PlaceId == placeId);
        if (game == null)
        {
            game = new SavedBrowserGame { PlaceId = placeId };
            games.Add(game);
        }

        if (!string.IsNullOrWhiteSpace(name)) game.Name = name.Trim();
        if (string.IsNullOrWhiteSpace(game.Name)) game.Name = $"Place {placeId}";
        if (!string.IsNullOrWhiteSpace(thumbnailUrl)) game.ThumbnailUrl = thumbnailUrl.Trim();
        game.SavedAtUtc = DateTimeOffset.UtcNow;
        OnPropertyChanged(nameof(SavedBrowserGames));
        return game.Clone();
    }

    public bool RemoveBrowserGame(long placeId)
    {
        if (!(Companion.SavedBrowserGames?.RemoveAll(g => g.PlaceId == placeId) > 0)) return false;
        OnPropertyChanged(nameof(SavedBrowserGames));
        return true;
    }

    public Task<ServerBrowserPage> BrowsePublicServersAsync(
        long placeId, ServerBrowserQuery? query, CancellationToken cancellationToken) =>
        BrowsePublicServersAsync(placeId, query, append: false, ct: cancellationToken);

    public async Task<ServerBrowserPage> BrowsePublicServersAsync(
        long placeId,
        ServerBrowserQuery? query = null,
        bool append = false,
        CancellationToken ct = default)
    {
        IsLoadingServers = true;
        try
        {
            var page = await _roValraService.BrowsePublicServersAsync(placeId, query, ct).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();
            var ids = append ? PublicServers.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
            if (!append) PublicServers.Clear();
            foreach (var server in page.Servers)
            {
                if (ids == null || ids.Add(server.Id)) PublicServers.Add(server);
            }
            return page;
        }
        finally
        {
            IsLoadingServers = false;
        }
    }

    public Task<int?> ProbeEndpointRttAsync(
        string hostOrIp,
        int port = 443,
        int timeoutMs = 1000,
        CancellationToken ct = default) =>
        _roValraService.ProbeEndpointRttAsync(hostOrIp, port, timeoutMs, ct);

    public async Task<ServerHopResult?> FindLowestPingServerAsync(
        long placeId,
        string? currentJobId = null,
        int minAvailableSlots = 1,
        CancellationToken ct = default)
    {
        IsLoadingServers = true;
        try
        {
            var result = await _roValraService.FindLowestPingServerAsync(placeId, currentJobId, minAvailableSlots, ct).ConfigureAwait(true);
            LastServerHopResult = result;
            return result;
        }
        finally
        {
            IsLoadingServers = false;
        }
    }

    public Task SetProcessMutedAsync(int pid, bool muted, CancellationToken ct = default) =>
        _wasapiAudioController.SetProcessMutedAsync(pid, muted, ct);

    public Task<bool?> IsProcessMutedAsync(int pid, CancellationToken ct = default) =>
        _wasapiAudioController.IsProcessMutedAsync(pid, ct);

    public Task EnforceFocusAutoMuteAsync(
        int? focusedRobloxPid,
        IReadOnlyCollection<int> allRobloxPids,
        CancellationToken ct = default) =>
        _wasapiAudioController.EnforceFocusAutoMuteAsync(focusedRobloxPid, allRobloxPids, AutoMuteBackgroundInstances, ct);

    public Task ApplyProcessProfileAsync(
        int pid,
        ProcessPriorityClass priority,
        bool ecoQoS,
        CancellationToken ct = default) =>
        _processErgonomicsService.ApplyProcessProfileAsync(pid, priority, ecoQoS, ct);

    public Task ApplyProcessProfileFromSettingsAsync(int pid, bool isFocused, CancellationToken ct = default)
    {
        var priority = isFocused ? ActiveInstancePriority : ProcessPriorityClass.BelowNormal;
        bool ecoQoS = !isFocused && BackgroundInstanceEcoQoS;
        return _processErgonomicsService.ApplyProcessProfileAsync(pid, priority, ecoQoS, ct);
    }

    public Task<bool> SetWindowTopmostAsync(nint hWnd, bool topmost, CancellationToken ct = default) =>
        _processErgonomicsService is ProcessErgonomicsService concrete
            ? concrete.SetWindowTopmostAsync(hWnd, topmost, ct)
            : Task.FromResult(false);

    public Task<bool> SetWindowBorderlessAsync(nint hWnd, bool borderless, CancellationToken ct = default) =>
        _processErgonomicsService is ProcessErgonomicsService concrete
            ? concrete.SetWindowBorderlessAsync(hWnd, borderless, ct)
            : Task.FromResult(false);

    private void OnHudSnapshotChanged(object? sender, CompanionHudSnapshot snapshot)
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() =>
            {
                if (Volatile.Read(ref _disposed) == 0)
                {
                    CurrentSnapshot = snapshot;
                }
            });
        }
        else
        {
            CurrentSnapshot = snapshot;
        }
    }

    private void OnTimersChanged(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() =>
            {
                if (Volatile.Read(ref _disposed) == 0)
                {
                    RefreshTimers();
                }
            });
        }
        else
        {
            RefreshTimers();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_hudStateService != null)
        {
            _hudStateService.SnapshotChanged -= OnHudSnapshotChanged;
        }
        _timerService.TimersChanged -= OnTimersChanged;
    }
}
