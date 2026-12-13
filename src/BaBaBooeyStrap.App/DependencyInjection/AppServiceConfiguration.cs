using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.App.Services.Pipeline;
using BaBaBooeyStrap.App.ViewModels;
using BaBaBooeyStrap.App.Views;
using BaBaBooeyStrap.Bootstrapper.Deployment;
using BaBaBooeyStrap.Bootstrapper.Deployment.Abstractions;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Bootstrapper.Mods;
using BaBaBooeyStrap.Bootstrapper.Profiles;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Networking;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Companion;
using BaBaBooeyStrap.Integrations.Discord;
using BaBaBooeyStrap.Integrations.Matchmaking;
using BaBaBooeyStrap.Integrations.Watcher;
using BaBaBooeyStrap.Integrations.Window;

namespace BaBaBooeyStrap.App.DependencyInjection;

public static class AppServiceConfiguration
{
    public static AppServices CreateCoreServices(IPaths? paths = null, bool initializeGlobalEnvironment = false)
    {
        if (initializeGlobalEnvironment)
        {
            Paths.Initialize();
            Paths.EnsureDirectoriesExist();
            Logger.InitializeStatic();
        }

        IPaths resolvedPaths = paths ?? Paths.Current;

        var settingsManager = new SettingsStore(resolvedPaths.SettingsFile);
        settingsManager.Load(alertFailure: false);
        if (string.Equals(
            settingsManager.Prop.MultiInstanceWindowTitleTemplate?.Trim(),
            Settings.LegacyMultiInstanceWindowTitleTemplate,
            StringComparison.Ordinal))
        {
            settingsManager.Prop.MultiInstanceWindowTitleTemplate = Settings.DefaultMultiInstanceWindowTitleTemplate;
            try { settingsManager.Save(); } catch { }
        }

        var stateManager = new JsonManager<State>(resolvedPaths.StateFile);
        stateManager.Load(alertFailure: false);

        var robloxStateManager = new JsonManager<RobloxState>(resolvedPaths.RobloxStateFile);
        robloxStateManager.Load(alertFailure: false);

        var accountStore = new DpapiAccountStore(resolvedPaths.AccountsFile);
        var joinTargetStore = new JoinTargetStore(resolvedPaths.TargetsFile);
        var installerService = new InstallerService(resolvedPaths, stateManager);
        var globalSettingsManager = new GlobalSettingsManager(resolvedPaths.RobloxGlobalSettings);
        var globalSettingsGuard = new GlobalSettingsGuard(globalSettingsManager, resolvedPaths.Base, logger: Logger.Current);
        var httpClientFactory = new AppHttpClientFactory();
        FlagImageService.ConfigureHttpClientFactory(httpClientFactory);
        var httpClient = httpClientFactory.CreateClient(AppHttpClientNames.Download);
        var authService = new RobloxAuthService(httpClientFactory);
        var mirrorSelector = new CdnMirrorSelector(httpClientFactory);
        var appUpdateService = new AppUpdateService(resolvedPaths, httpClientFactory, Logger.Current);
        var prefetchService = new BackgroundPrefetchService(
            resolvedPaths,
            settingsManager,
            robloxStateManager,
            httpClient,
            mirrorSelector,
            logger: Logger.Current);
        var windowInterop = new Win32WindowInterop();
        var monitorProvider = new Win32MonitorProvider();
        var runningInstanceTracker = new RunningInstanceTracker(
            () => settingsManager.Prop,
            windowInterop,
            monitorProvider,
            accountLookupByUserId: uid => accountStore.GetMetadataByUserId(uid),
            logger: Logger.Current);
        var windowFocusHelper = new WindowFocusHelper(windowInterop);
        var windowTilingService = new WindowTilingService(windowInterop, monitorProvider);
        var wasapiAudioController = new WasapiAudioController();
        var processErgonomicsService = new ProcessErgonomicsService();
        var fastFlagManager = new FastFlagManager(resolvedPaths.GetClientSettingsPath());
        var fastFlagInspector = new FastFlagInspectorService(fastFlagManager, Path.Combine(resolvedPaths.Base, "FlagSnapshots"));
        var modPackService = new ModPackService(
            Path.Combine(resolvedPaths.Base, "ModPacks"),
            Path.Combine(resolvedPaths.Base, "PackOverlay"),
            () => settingsManager.Prop.SelectedSoundPack);
        var experienceProfileService = new ExperienceProfileService(
            () => settingsManager.Prop,
            resolvedPaths.GetClientSettingsPath(),
            globalSettingsManager,
            resolvedPaths.Base);
        var roValraService = new RoValraService(httpClientFactory, new SystemPingProbe(), Logger.Current);

        return new AppServices(
            resolvedPaths,
            settingsManager,
            stateManager,
            robloxStateManager,
            accountStore,
            joinTargetStore,
            installerService,
            globalSettingsManager,
            httpClient)
        {
            HttpClientFactory = httpClientFactory,
            AuthService = authService,
            CdnMirrorSelector = mirrorSelector,
            BackgroundPrefetchService = prefetchService,
            AppUpdateService = appUpdateService,
            GlobalSettingsGuard = globalSettingsGuard,
            MonitorProvider = monitorProvider,
            RunningInstanceTracker = runningInstanceTracker,
            WindowFocusHelper = windowFocusHelper,
            WindowTilingService = windowTilingService,
            WasapiAudioController = wasapiAudioController,
            ProcessErgonomicsService = processErgonomicsService,
            FastFlagManager = fastFlagManager,
            FastFlagInspectorService = fastFlagInspector,
            ModPackService = modPackService,
            ExperienceProfileService = experienceProfileService,
            RoValraService = roValraService
        };
    }

    public static SingleInstanceIpc CreateSingleInstanceIpc() => new();

    public static IReadOnlyList<IBootstrapPipelineStep> CreateDefaultBootstrapPipeline(
        IPaths paths,
        IJsonManager<Settings> settingsManager,
        IJsonManager<State> stateManager,
        IJsonManager<RobloxState> robloxStateManager,
        HttpClient httpClient,
        ILogger logger,
        ICdnMirrorSelector? mirrorSelector = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(settingsManager);
        ArgumentNullException.ThrowIfNull(stateManager);
        ArgumentNullException.ThrowIfNull(robloxStateManager);
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(logger);

        return
        [
            new VersionCheckStep(paths, settingsManager, stateManager, robloxStateManager, httpClient, logger, mirrorSelector),
            new PackageDeploymentStep(paths, stateManager, robloxStateManager, httpClient, logger),
            new ModsApplicationStep(paths, robloxStateManager, logger),
            new PreLaunchCleanupStep(paths, logger)
        ];
    }

    public static BootstrapperOrchestrator CreateBootstrapperOrchestrator(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var logger = Logger.Current;
        var pipeline = CreateDefaultBootstrapPipeline(
            services.Paths,
            services.SettingsManager,
            services.StateManager,
            services.RobloxStateManager,
            services.HttpClient,
            logger,
            services.CdnMirrorSelector);

        var orchestrator = new BootstrapperOrchestrator(
            services.Paths,
            services.SettingsManager,
            services.StateManager,
            services.RobloxStateManager,
            authService: services.AuthService,
            logger: logger,
            roValraService: services.RoValraService ?? (services.HttpClientFactory != null
                ? new RoValraService(services.HttpClientFactory, new SystemPingProbe(), logger)
                : null),
            pipelineSteps: pipeline,
            httpClient: services.HttpClient,
            runningInstanceTracker: services.RunningInstanceTracker,
            channelChangePromptAsync: PromptChannelChangeAsync,
            history: services.History,
            httpClientFactory: services.HttpClientFactory);

        services.Orchestrator = orchestrator;
        return orchestrator;
    }

    private static Task<ChannelChangeDecision> PromptChannelChangeAsync(ChannelChangePromptRequest request, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || Application.Current?.Dispatcher == null)
        {
            return Task.FromResult(ChannelChangeDecision.KeepCurrentAndIgnore);
        }

        string title = LocalizationService.Instance.GetString("Str_Bootstrapper_ChannelPromptTitle");
        if (string.IsNullOrWhiteSpace(title) || title == "Str_Bootstrapper_ChannelPromptTitle")
        {
            title = "Roblox Channel Notice";
        }

        string message = request.IsChannelRestrictedFallback
            ? $"Channel '{request.CurrentChannel}' is restricted or unavailable. Switch to '{request.TargetChannel}'?"
            : $"Switch Roblox channel from '{request.CurrentChannel}' to '{request.TargetChannel}'?";

        bool confirmed = FluentDialogService.ShowConfirm(title, message);
        return Task.FromResult(confirmed ? ChannelChangeDecision.SwitchToChannel : ChannelChangeDecision.KeepCurrentAndIgnore);
    }

    public static NotifyIconWrapper CreateNotifyIconWrapper(
        AppServices services,
        Action onOpenSettings,
        Action onLaunchRoblox,
        Action onToggleMultiInstance,
        Action onExitRequested,
        bool headlessMode = false,
        Action<RobloxAccount, SavedJoinTarget?>? onQuickLaunchAccount = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var orchestrator = services.Orchestrator
            ?? throw new InvalidOperationException("Orchestrator must be initialized before creating NotifyIconWrapper.");

        var tray = new NotifyIconWrapper(
            headlessMode: headlessMode,
            onOpenSettings: onOpenSettings,
            onLaunchRoblox: onLaunchRoblox,
            getMultiInstanceStatus: () => orchestrator.MultiInstanceController.GetStatus(),
            onToggleMultiInstance: onToggleMultiInstance,
            onExitRequested: onExitRequested,
            getActiveServers: () => orchestrator.GetActiveServers(),
            getAccounts: () => services.AccountStore.LoadAll(),
            getSavedTargets: () => services.JoinTargetStore.LoadAll(),
            onQuickLaunchAccount: onQuickLaunchAccount,
            getRunningInstances: () => services.WindowSwitcherCoordinator?.GetRunningInstances() ?? Array.Empty<RunningRobloxInstance>(),
            onFocusRunningInstance: pid => services.WindowSwitcherCoordinator?.FocusProcess(pid),
            onMinimizeAllInstances: () => services.WindowSwitcherCoordinator?.MinimizeAll(),
            onTileRunningInstances: mode => services.WindowSwitcherCoordinator?.TileInstances(mode),
            onToggleFloatingBar: () => services.WindowSwitcherCoordinator?.ToggleFloatingBar(),
            isFloatingBarVisible: () => services.WindowSwitcherCoordinator?.IsFloatingBarVisible == true);

        services.TrayWrapper = tray;
        return tray;
    }

    public static WindowSwitcherCoordinator CreateWindowSwitcherCoordinator(AppServices services, bool headlessMode = false)
    {
        ArgumentNullException.ThrowIfNull(services);

        var windowInterop = new Win32WindowInterop();
        var monitorProvider = services.MonitorProvider ?? new Win32MonitorProvider();
        var tracker = services.RunningInstanceTracker ?? new RunningInstanceTracker(
            () => services.SettingsManager.Prop,
            windowInterop,
            monitorProvider,
            accountLookupByUserId: uid => services.AccountStore.GetMetadataByUserId(uid),
            logger: Logger.Current);
        var focusHelper = services.WindowFocusHelper ?? new WindowFocusHelper(windowInterop);
        var tilingService = services.WindowTilingService ?? new WindowTilingService(windowInterop, monitorProvider);

        services.MonitorProvider = monitorProvider;
        services.RunningInstanceTracker = tracker;
        services.WindowFocusHelper = focusHelper;
        services.WindowTilingService = tilingService;

        if (!headlessMode && services.GlobalHotkeyService == null)
        {
            services.GlobalHotkeyService = new GlobalHotkeyService(Logger.Current);
        }

        var coordinator = new WindowSwitcherCoordinator(
            tracker,
            focusHelper,
            tilingService,
            monitorProvider,
            services.SettingsManager,
            services.StateManager,
            headlessMode ? null : services.GlobalHotkeyService,
            services.TrayWrapper,
            enableFloatingWindows: !headlessMode,
            accountLayoutService: new AccountWindowLayoutService(windowInterop, monitorProvider, Logger.Current));

        services.WindowSwitcherCoordinator = coordinator;
        return coordinator;
    }

    public static MainWindowViewModel CreateMainWindowViewModel(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var orchestrator = services.Orchestrator
            ?? throw new InvalidOperationException("Orchestrator must be initialized before creating MainWindowViewModel.");

        return new MainWindowViewModel(
            services.SettingsManager.Prop,
            services.AccountStore,
            orchestrator.MultiInstanceController,
            orchestrator.ProcessSupervisor,
            orchestrator,
            services.Paths,
            globalSettingsManager: services.GlobalSettingsManager,
            stateManager: services.StateManager,
            robloxStateManager: services.RobloxStateManager,
            joinTargetStore: services.JoinTargetStore,
            settingsManager: services.SettingsManager,
            appUpdateService: services.AppUpdateService,
            globalSettingsGuard: services.GlobalSettingsGuard,
            switcherCoordinator: services.WindowSwitcherCoordinator,
            authService: services.AuthService,
            mirrorSelector: services.CdnMirrorSelector,
            launchCoordinator: orchestrator.LaunchCoordinator,
            fastFlagManager: services.FastFlagManager,
            fastFlagInspector: services.FastFlagInspectorService,
            modPackService: services.ModPackService,
            experienceProfileService: services.ExperienceProfileService,
            companionHud: services.Hud,
            sessionTimerService: services.Timers,
            sessionHistoryStore: services.History,
            roValraService: services.RoValraService ?? orchestrator.Matchmaking,
            wasapiAudioController: services.WasapiAudioController,
            processErgonomicsService: services.ProcessErgonomicsService,
            windowTilingService: services.WindowTilingService,
            logger: Logger.Current);
    }

    public static MainWindow CreateMainWindow(
        AppServices services,
        Action onLaunchRequested,
        Func<bool>? needsOnboardingProvider = null,
        Action<string, string, int?, long?, string?>? onCompleteOnboarding = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(onLaunchRequested);

        var vm = CreateMainWindowViewModel(services);
        return new MainWindow(
            vm,
            services.SettingsManager,
            services.StateManager,
            services.TrayWrapper,
            onLaunchRequested: onLaunchRequested,
            paths: services.Paths,
            needsOnboardingProvider: needsOnboardingProvider,
            onCompleteOnboarding: onCompleteOnboarding,
            services: services);
    }

    public static DedicatedWatcherScope CreateDedicatedWatcherScope(WatcherData data, Settings settings, AppServices? services = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(settings);

        var processMonitor = new ProcessLifecycleMonitor();
        var watcher = new ActivityWatcher(options: new ActivityWatcherOptions
        {
            ProcessId = data.ProcessId,
            ProcessStartedUtc = processMonitor.TryGetProcessStartTimeUtc(data.ProcessId, out var start) ? start : null,
            LockToFirstSelectedLogFile = true
        });
        var discord = settings.UseDiscordRichPresence ? new DiscordRpcService(new DiscordRpcOptions { ClientId = settings.DiscordClientId }) : null;
        var windowManip = settings.EnableWindowManipulation
            ? new WindowManipulationService(new Win32WindowInterop(), new WindowManipulationOptions
            {
                TargetProcessId = (uint)data.ProcessId,
                CustomTitleTemplate = settings.RobloxTitle,
                CustomIconPath = settings.RobloxIcon == Core.Models.Enums.RobloxIcon.IconCustom
                    ? settings.RobloxIconCustomLocation
                    : null,
                BorderlessFullscreen = settings.FakeBorderlessFullscreen
            })
            : null;

        var session = new WatcherSession(data, watcher, processMonitor, discord, windowManip,
            historyStore: services?.History, authService: services?.AuthService, matchmaking: services?.Orchestrator?.Matchmaking);
        return new DedicatedWatcherScope(watcher, discord, windowManip, session);
    }
}
