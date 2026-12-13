using System.IO;
using System.Net.Http;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.Bootstrapper.Deployment.Abstractions;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.FastFlags;
using BaBaBooeyStrap.Core.Launch;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Mods;
using BaBaBooeyStrap.Core.Networking;
using BaBaBooeyStrap.Core.Profiles;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Companion;
using BaBaBooeyStrap.Integrations.Discord;
using BaBaBooeyStrap.Integrations.Matchmaking;
using BaBaBooeyStrap.Integrations.Watcher;
using BaBaBooeyStrap.Integrations.Window;

namespace BaBaBooeyStrap.App.DependencyInjection;

public sealed class AppServices : IDisposable, IAsyncDisposable
{
    private int _disposed;

    public AppServices(
        IPaths paths,
        JsonManager<Settings> settingsManager,
        JsonManager<State> stateManager,
        JsonManager<RobloxState> robloxStateManager,
        DpapiAccountStore accountStore,
        JoinTargetStore joinTargetStore,
        InstallerService installerService,
        GlobalSettingsManager globalSettingsManager,
        HttpClient httpClient)
    {
        Paths = paths ?? throw new ArgumentNullException(nameof(paths));
        SettingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        StateManager = stateManager ?? throw new ArgumentNullException(nameof(stateManager));
        RobloxStateManager = robloxStateManager ?? throw new ArgumentNullException(nameof(robloxStateManager));
        AccountStore = accountStore ?? throw new ArgumentNullException(nameof(accountStore));
        JoinTargetStore = joinTargetStore ?? throw new ArgumentNullException(nameof(joinTargetStore));
        InstallerService = installerService ?? throw new ArgumentNullException(nameof(installerService));
        GlobalSettingsManager = globalSettingsManager ?? throw new ArgumentNullException(nameof(globalSettingsManager));
        History = new SessionHistoryStore(Path.Combine(paths.Base, "SessionHistory.json"));
        Timers = new SessionTimerService(notesDirectory: Path.Combine(paths.Base, "PlaceNotes"));
        HttpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public IPaths Paths { get; }
    public JsonManager<Settings> SettingsManager { get; }
    public JsonManager<State> StateManager { get; }
    public JsonManager<RobloxState> RobloxStateManager { get; }
    public DpapiAccountStore AccountStore { get; }
    public JoinTargetStore JoinTargetStore { get; }
    public InstallerService InstallerService { get; }
    public GlobalSettingsManager GlobalSettingsManager { get; }
    public HttpClient HttpClient { get; }

    public ISessionHistoryStore History { get; }
    public SessionTimerService Timers { get; }
    public CompanionHudStateService? Hud { get; set; }
    public SingleInstanceIpc? Ipc { get; set; }
    public IAppHttpClientFactory? HttpClientFactory { get; set; }
    public IRobloxAuthService? AuthService { get; set; }
    public ICdnMirrorSelector? CdnMirrorSelector { get; set; }
    public IBackgroundPrefetchService? BackgroundPrefetchService { get; set; }
    public BootstrapperOrchestrator? Orchestrator { get; set; }
    public NotifyIconWrapper? TrayWrapper { get; set; }
    public AppUpdateService? AppUpdateService { get; set; }
    public IGlobalSettingsGuard? GlobalSettingsGuard { get; set; }
    public IMonitorProvider? MonitorProvider { get; set; }
    public IRunningInstanceTracker? RunningInstanceTracker { get; set; }
    public WindowFocusHelper? WindowFocusHelper { get; set; }
    public WindowTilingService? WindowTilingService { get; set; }
    public GlobalHotkeyService? GlobalHotkeyService { get; set; }
    public WindowSwitcherCoordinator? WindowSwitcherCoordinator { get; set; }
    public IWasapiAudioController? WasapiAudioController { get; set; }
    public IProcessErgonomicsService? ProcessErgonomicsService { get; set; }
    public FastFlagManager? FastFlagManager { get; set; }
    public IFastFlagInspectorService? FastFlagInspectorService { get; set; }
    public IModPackService? ModPackService { get; set; }
    public IExperienceProfileService? ExperienceProfileService { get; set; }
    public IRoValraService? RoValraService { get; set; }
    public ILaunchCoordinator? LaunchCoordinator => Orchestrator?.LaunchCoordinator;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        if (Hud is { } hud)
        {
            _ = Task.Run(async () =>
            {
                try { await hud.StopAsync().ConfigureAwait(false); } catch { }
                try { await hud.DisposeAsync().ConfigureAwait(false); } catch { }
            });
        }

        DisposeSharedSyncResources(skipIpc: false);
        GC.SuppressFinalize(this);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        if (Hud is { } hud)
        {
            try { await hud.StopAsync().ConfigureAwait(false); } catch { }
            try { await hud.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        if (Ipc is { } ipc)
        {
            try { await ipc.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        DisposeSharedSyncResources(skipIpc: true);
        GC.SuppressFinalize(this);
    }

    private void DisposeSharedSyncResources(bool skipIpc)
    {
        try { BackgroundPrefetchService?.Dispose(); } catch { }
        try { WindowSwitcherCoordinator?.Dispose(); } catch { }
        try { GlobalHotkeyService?.Dispose(); } catch { }
        try { RunningInstanceTracker?.Dispose(); } catch { }
        try { GlobalSettingsGuard?.Dispose(); } catch { }
        try { TrayWrapper?.Dispose(); } catch { }
        try { Orchestrator?.MultiInstanceController.Dispose(); } catch { }
        try { Orchestrator?.Dispose(); } catch { }
        try { (RoValraService as IDisposable)?.Dispose(); } catch { }
        try { AuthService?.Dispose(); } catch { }
        if (!skipIpc)
        {
            try { Ipc?.Dispose(); } catch { }
        }
        try { HttpClient.Dispose(); } catch { }
        try { (HttpClientFactory as IDisposable)?.Dispose(); } catch { }
    }
}

public sealed class DedicatedWatcherScope : IDisposable
{
    private bool _disposed;

    public DedicatedWatcherScope(
        ActivityWatcher activityWatcher,
        DiscordRpcService? discordRpc,
        WindowManipulationService? windowManipulation,
        WatcherSession session)
    {
        ActivityWatcher = activityWatcher ?? throw new ArgumentNullException(nameof(activityWatcher));
        DiscordRpc = discordRpc;
        WindowManipulation = windowManipulation;
        Session = session ?? throw new ArgumentNullException(nameof(session));
    }

    public ActivityWatcher ActivityWatcher { get; }
    public DiscordRpcService? DiscordRpc { get; }
    public WindowManipulationService? WindowManipulation { get; }
    public WatcherSession Session { get; }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { Session.Dispose(); } catch { }
        try { WindowManipulation?.Dispose(); } catch { }
        try { DiscordRpc?.Dispose(); } catch { }
        try { ActivityWatcher.Dispose(); } catch { }
    }
}
