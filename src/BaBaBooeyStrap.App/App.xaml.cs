using BaBaBooeyStrap.Integrations.Companion;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using BaBaBooeyStrap.App.DependencyInjection;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.App.Views;
using BaBaBooeyStrap.App.Views.Dialogs;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Core.Launch;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Window;
using BaBaBooeyStrap.MultiInstance;

namespace BaBaBooeyStrap.App;

public partial class App : Application
{
    private AppServices? _services;
    private MainWindow? _mainWindow;
    private bool _isQuietMode;
    private bool _isShuttingDown;
    private bool _hasCheckedAppUpdateThisSession;
    private int _handlingDispatcherException;
    private CompanionHudOverlayWindow? _hudWindow;
    private CommandBarOverlayWindow? _commandWindow;
    private bool _commandEcoQoSActive;
    internal AppServices? Services => _services;

    internal enum CliStartupAction
    {
        RunWatcherAndExit,
        RunUninstallAndExit,
        RunBackgroundUpdaterAndExit,
        RunInstall,
        ExitCleanly,
        EnableHold,
        LaunchAccount,
        ShowMenu,
        LaunchPlayer
    }

    internal static CliStartupAction ResolveCliStartupAction(LaunchSettings launchSettings)
    {
        ArgumentNullException.ThrowIfNull(launchSettings);

        if (launchSettings.WatcherFlag.Active) return CliStartupAction.RunWatcherAndExit;
        if (launchSettings.UninstallFlag.Active) return CliStartupAction.RunUninstallAndExit;
        if (launchSettings.BackgroundUpdaterFlag.Active) return CliStartupAction.RunBackgroundUpdaterAndExit;
        if (launchSettings.InstallFlag.Active && !launchSettings.TestModeFlag.Active) return CliStartupAction.RunInstall;

        if (launchSettings.NoLaunchFlag.Active &&
            !launchSettings.MenuFlag.Active &&
            launchSettings.RobloxLaunchMode == LaunchMode.None &&
            !launchSettings.AccountFlag.Active &&
            !launchSettings.HoldFlag.Active)
        {
            return CliStartupAction.ExitCleanly;
        }

        if (launchSettings.HoldFlag.Active) return CliStartupAction.EnableHold;
        if (launchSettings.AccountFlag.Active) return CliStartupAction.LaunchAccount;
        if (launchSettings.MenuFlag.Active) return CliStartupAction.ShowMenu;

        if (launchSettings.RobloxLaunchMode == LaunchMode.None)
        {
            return launchSettings.QuietFlag.Active ? CliStartupAction.ExitCleanly : CliStartupAction.ShowMenu;
        }

        return CliStartupAction.LaunchPlayer;
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        try
        {
            System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
        }
        catch (InvalidOperationException)
        {
            // HighDpiMode may already be set when hosted inside a unit test runner
        }

        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnCurrentDomainUnhandledException;

        try
        {
            _services = AppServiceConfiguration.CreateCoreServices(initializeGlobalEnvironment: true);
            ScheduleOldUpdateCleanup(e.Args, _services.Paths.Base);
            _ = Task.Run(() =>
            {
                try { AddAccountDialog.CleanupOrphanedWebViewProfiles(Path.GetTempPath()); } catch { }
            });
            var appSettings = _services.SettingsManager.Prop;
            var launchSettings = new LaunchSettings(e.Args);
            _isQuietMode = launchSettings.QuietFlag.Active;

            if (appSettings.WPFSoftwareRender || launchSettings.NoGPUFlag.Active)
            {
                RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            }

            LocalizationService.Instance.ApplyLanguage(appSettings.Language);
            var startupBackdrop = appSettings.UseAcrylicBackground
                ? Wpf.Ui.Controls.WindowBackdropType.Acrylic
                : Wpf.Ui.Controls.WindowBackdropType.Mica;
            ThemeService.ApplyTheme(appSettings.ThemeMode, startupBackdrop);
            var startupAppTheme = ThemeService.ResolveApplicationTheme(appSettings.ThemeMode);
            ThemeService.ApplyWorkspacePalette(
                Resources,
                appSettings.ThemePalette,
                startupAppTheme == Wpf.Ui.Appearance.ApplicationTheme.Light,
                appSettings.UseAcrylicBackground ? appSettings.AcrylicBackgroundOpacity : byte.MaxValue);

            // 1. Immediate dedicated modes (Watcher / Uninstall / BackgroundUpdater) bypass single-instance UI guard
            if (launchSettings.WatcherFlag.Active)
            {
                await RunDedicatedWatcherModeAsync(launchSettings);
                ShutdownApp(0);
                return;
            }

            if (launchSettings.UninstallFlag.Active)
            {
                RunUninstallMode(launchSettings);
                ShutdownApp(0);
                return;
            }

            if (launchSettings.BackgroundUpdaterFlag.Active)
            {
                if (_services.BackgroundPrefetchService != null)
                {
                    await _services.BackgroundPrefetchService.PrefetchOnceAsync(ignoreSettingsToggle: true);
                }
                ShutdownApp(0);
                return;
            }

            // 2. Single-instance App Mutex + Named Pipe forwarding (retry briefly across primary startup/exit races)
            var ipc = AppServiceConfiguration.CreateSingleInstanceIpc();
            _services.Ipc = ipc;
            bool acquiredPrimary = ipc.TryAcquirePrimary();
            if (!acquiredPrimary)
            {
                for (int attempt = 0; attempt < 2 && !acquiredPrimary; attempt++)
                {
                    if (await ipc.SendArgumentsToPrimaryAsync(e.Args))
                    {
                        ShutdownApp(0);
                        return;
                    }

                    await Task.Delay(150);
                    acquiredPrimary = ipc.TryAcquirePrimary();
                }

                if (!acquiredPrimary)
                {
                    Logger.WarnStatic("App.OnStartup", "Secondary instance could not connect to primary IPC pipe; exiting cleanly.");
                    ShutdownApp(0);
                    return;
                }
            }

            await BaBaBooeyStrap.Bootstrapper.Profiles.ExperienceProfileService.RecoverGlobalAsync(_services.Paths.RobloxGlobalSettings, _services.Paths.Base);
            _services.GlobalSettingsGuard?.RecoverOnStartup();
            ipc.ArgumentsReceived += (_, forwardedArgs) =>
            {
                Dispatcher.InvokeAsync(() => HandleForwardedCliArgs(forwardedArgs));
            };
            ipc.StartPipeServer();

            // 3. Initialize core orchestrator & Multi-Instance engine
            var orchestrator = AppServiceConfiguration.CreateBootstrapperOrchestrator(_services);
            if (appSettings.MultiInstanceEnabled && !launchSettings.NoHoldFlag.Active)
            {
                orchestrator.MultiInstanceController.Enable();
            }

            // 4. Initialize System Tray Keep-Alive
            var trayWrapper = AppServiceConfiguration.CreateNotifyIconWrapper(
                _services,
                onOpenSettings: ShowMainWindow,
                onLaunchRoblox: () => _ = LaunchPlayerFromTrayOrSettingsAsync(new LaunchSettings()),
                onToggleMultiInstance: ToggleMultiInstanceFromTray,
                onExitRequested: HandleTrayExitRequested,
                headlessMode: !appSettings.ShowLauncherTrayIcon,
                onQuickLaunchAccount: (acc, target) => _ = LaunchAccountFromTrayAsync(acc, target));

            orchestrator.ActiveServersChanged += (_, _) => _services?.TrayWrapper?.RefreshServerLocationStatus();
            orchestrator.ServerLocationResolved += (_, info) =>
            {
                _services?.TrayWrapper?.ShowServerJoinToast(info, 5000);
            };

            trayWrapper.Initialize(
                appSettings.BootstrapperIcon,
                appSettings.BootstrapperIconCustomLocation);

            var switcherCoordinator = AppServiceConfiguration.CreateWindowSwitcherCoordinator(_services);
            switcherCoordinator.Initialize();
            var audioController = _services.WasapiAudioController ?? new WasapiAudioController();
            var processErgonomics = _services.ProcessErgonomicsService ?? new ProcessErgonomicsService();
            _services.WasapiAudioController = audioController;
            _services.ProcessErgonomicsService = processErgonomics;
            _services.Hud = new CompanionHudStateService(
                switcherCoordinator.Tracker,
                _services.History,
                _services.Timers,
                audioController,
                processErgonomics,
                () =>
                {
                    var current = _services.SettingsManager.Prop;
                    return current.Companion.ComplianceAcknowledged ? current.Companion : new CompanionSettings();
                },
                matchmaking: _services.RoValraService);
            _services.Hud.SnapshotChanged += (_, snapshot) => Dispatcher.InvokeAsync(() =>
            {
                if (_isShuttingDown) return;
                var current = _services.SettingsManager.Prop;
                if (!current.Companion.ComplianceAcknowledged || !current.Companion.HudEnabled)
                {
                    _hudWindow?.Hide();
                    return;
                }

                var focused = switcherCoordinator.Tracker.GetFocusedInstance();
                if (focused != null)
                {
                    bool isLight = ThemeService.ResolveApplicationTheme(current.ThemeMode) == Wpf.Ui.Appearance.ApplicationTheme.Light;
                    _hudWindow ??= new CompanionHudOverlayWindow();
                    _hudWindow.Refresh(
                        focused.WindowHandle,
                        current.Companion,
                        snapshot,
                        current.UiStyle,
                        current.ThemePalette,
                        isLight,
                        current.AnimationIntensity);
                }
                else
                {
                    _hudWindow?.Hide();
                }
            });
            if (_services.GlobalHotkeyService is { } hotkeys)
            {
                hotkeys.ToggleHud += (_, _) => ToggleCompanionHudState(_services.SettingsManager.Prop, switcherCoordinator);
                hotkeys.OpenCommands += (_, _) =>
                {
                    var current = _services.SettingsManager.Prop;
                    if (!current.Companion.ComplianceAcknowledged) return;
                    if (_commandWindow?.IsVisible == true)
                    {
                        _commandWindow.CloseWithFocusRestore();
                        return;
                    }

                    nint targetHwnd = switcherCoordinator.Tracker.GetFocusedInstance()?.WindowHandle ?? User32.GetForegroundWindow();
                    var callbacks = new CommandBarActionCallbacks
                    {
                        QuickSwitcher = switcherCoordinator.ShowQuickSwitcher,
                        NextWindow = switcherCoordinator.CycleNextInstance,
                        TileGrid = () => switcherCoordinator.TileInstances(WindowTilingMode.SingleMonitorGrid),
                        ToggleMute = hwnd => _ = ToggleMuteForTargetAsync(hwnd, switcherCoordinator, audioController),
                        ToggleBorderless = hwnd => _ = ToggleBorderlessForTargetAsync(hwnd, processErgonomics),
                        ToggleEcoQoS = hwnd => _ = ToggleEcoQoSForTargetAsync(hwnd, _services.SettingsManager.Prop.Companion, switcherCoordinator, processErgonomics),
                        StartStopwatch = () => _services.Timers.StartStopwatch(LocalizationService.Instance["Str_V2_Stopwatch"]),
                        ToggleHud = () => ToggleCompanionHudState(_services.SettingsManager.Prop, switcherCoordinator)
                    };

                    bool isLight = ThemeService.ResolveApplicationTheme(current.ThemeMode) == Wpf.Ui.Appearance.ApplicationTheme.Light;
                    _commandWindow = new CommandBarOverlayWindow(
                        callbacks,
                        targetHwnd,
                        current.UiStyle,
                        current.ThemePalette,
                        isLight,
                        current.AnimationIntensity);
                    _commandWindow.Closed += (_, _) => _commandWindow = null;
                    _commandWindow.Show();
                    _commandWindow.Activate();
                };
            }
            if (appSettings.Companion.ComplianceAcknowledged) await _services.Hud.StartAsync();

            if (appSettings.BackgroundUpdatesEnabled &&
                !launchSettings.TestModeFlag.Active &&
                !launchSettings.InstallFlag.Active &&
                !launchSettings.BackgroundUpdaterFlag.Active)
            {
                _services.BackgroundPrefetchService?.StartIdlePrefetch(
                    TimeSpan.FromSeconds(15),
                    isLaunchActive: () => _services.GlobalSettingsGuard?.IsLaunchInProgress == true);
            }

            // 5. Route initial CLI command
            await RouteCliCommandAsync(launchSettings);
        }
        catch (Exception ex)
        {
            Logger.ExceptionStatic("App.OnStartup", ex);
            if (!_isQuietMode)
            {
                try
                {
                    FluentDialogService.ShowError(
                        LocalizationService.Instance.GetString("Str_Dialog_ErrorTitle"),
                        ex.Message);
                }
                catch { }
            }
            ShutdownApp(1);
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Logger.ExceptionStatic("App.DispatcherUnhandledException", e.Exception);
        e.Handled = true;

        if (Interlocked.Exchange(ref _handlingDispatcherException, 1) != 0)
        {
            return;
        }

        try
        {
            if (!_isQuietMode && !_isShuttingDown)
            {
                FluentDialogService.ShowWarning(
                    LocalizationService.Instance.GetString("Str_Dialog_ErrorTitle"),
                    e.Exception.Message);
            }
        }
        catch { }
        finally
        {
            Interlocked.Exchange(ref _handlingDispatcherException, 0);
        }
    }

    private static void OnCurrentDomainUnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            Logger.ExceptionStatic("App.CurrentDomainUnhandledException", ex);
        }
        else
        {
            Logger.ErrorStatic("App.CurrentDomainUnhandledException", $"Non-CLS unhandled exception: {e.ExceptionObject}");
        }
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Logger.ExceptionStatic("App.UnobservedTaskException", e.Exception);
        e.SetObserved();
    }

    private static void ScheduleOldUpdateCleanup(string[] args, string appBaseDir)
    {
        if (args == null || args.Length < 2) return;

        string? candidatePath = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "-cleanup-old", StringComparison.OrdinalIgnoreCase))
            {
                candidatePath = args[i + 1];
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(candidatePath)) return;

        try
        {
            string fullOldPath = Path.GetFullPath(candidatePath);
            string normalizedBase = Path.GetFullPath(appBaseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            string currentExeDir = (Path.GetDirectoryName(Environment.ProcessPath ?? string.Empty) ?? string.Empty);
            string? normalizedExeDir = string.IsNullOrWhiteSpace(currentExeDir)
                ? null
                : Path.GetFullPath(currentExeDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

            bool inAllowedDir = fullOldPath.StartsWith(normalizedBase, StringComparison.OrdinalIgnoreCase) ||
                (normalizedExeDir != null && fullOldPath.StartsWith(normalizedExeDir, StringComparison.OrdinalIgnoreCase));

            if (!inAllowedDir || !fullOldPath.EndsWith(".old", StringComparison.OrdinalIgnoreCase))
            {
                Logger.WarnStatic("App.UpdateCleanup", "Ignoring -cleanup-old argument outside allowed directories or without .old suffix.");
                return;
            }

            _ = Task.Run(async () =>
            {
                for (int attempt = 0; attempt < 10; attempt++)
                {
                    try
                    {
                        if (!File.Exists(fullOldPath))
                        {
                            return;
                        }
                        File.Delete(fullOldPath);
                        Logger.InfoStatic("App.UpdateCleanup", $"Removed previous binary backup '{Path.GetFileName(fullOldPath)}'.");
                        return;
                    }
                    catch
                    {
                        await Task.Delay(300).ConfigureAwait(false);
                    }
                }
            });
        }
        catch (Exception ex)
        {
            Logger.WarnStatic("App.UpdateCleanup", $"Failed to schedule old update cleanup: {ex.Message}");
        }
    }

    private async Task RouteCliCommandAsync(LaunchSettings launchSettings)
    {
        if (_services == null) return;

        var installer = _services.InstallerService;
        var settingsManager = _services.SettingsManager;
        var stateManager = _services.StateManager;
        var orchestrator = _services.Orchestrator;
        var trayWrapper = _services.TrayWrapper;

        if (launchSettings.TestModeFlag.Active)
        {
            Logger.InfoStatic("App.Cli", "TestMode active: Versions/, RobloxState.json, cleaner deletions, and registry writes are isolated.");
            if (!launchSettings.QuietFlag.Active && !stateManager.Prop.TestModeWarningShown)
            {
                FluentDialogService.ShowInfo(
                    "BaBaBooeyStrap — Test Mode",
                    "Test mode is active. Package deployment, cleanup, and Windows registry changes are running in dry-run isolation.");
                stateManager.Prop.TestModeWarningShown = true;
                stateManager.Save();
            }
        }

        if (launchSettings.UpgradeFlag.Active)
        {
            TriggerBackgroundAppUpdateCheckIfDue(forceBypassCooldown: true);
        }

        if (launchSettings.InstallFlag.Active && !launchSettings.TestModeFlag.Active)
        {
            installer.Install();
            trayWrapper?.ShowBalloonNotification(
                LocalizationService.Instance.GetString("Str_Tray_InstalledTitle"),
                LocalizationService.Instance.GetString("Str_Tray_InstalledMessage"));
            if (!launchSettings.QuietFlag.Active && launchSettings.RobloxLaunchMode == LaunchMode.None)
            {
                ShowMainWindow();
            }
            else if (launchSettings.QuietFlag.Active && !settingsManager.Prop.MultiInstanceEnabled)
            {
                ShutdownApp(0);
            }
            return;
        }

        if (!string.IsNullOrWhiteSpace(stateManager.Prop.InstallLocation) && !stateManager.Prop.OnboardingCompleted)
        {
            stateManager.Prop.OnboardingCompleted = true;
            stateManager.Save();
        }

        if (!launchSettings.QuietFlag.Active &&
            !stateManager.Prop.OnboardingCompleted &&
            string.IsNullOrWhiteSpace(stateManager.Prop.InstallLocation) &&
            launchSettings.RobloxLaunchMode == LaunchMode.None &&
            !launchSettings.AccountFlag.Active &&
            !launchSettings.HoldFlag.Active &&
            !launchSettings.NoLaunchFlag.Active)
        {
            ShowMainWindow();
            return;
        }
        else if (!launchSettings.QuietFlag.Active &&
            !launchSettings.TestModeFlag.Active &&
            (string.IsNullOrWhiteSpace(stateManager.Prop.InstallLocation) ||
             !installer.IsInstalledHere() ||
             installer.NeedsInstallSync() ||
             !RobloxLauncher.IsRobloxProtocolRegistered(_services.Paths.Application)))
        {
            installer.Install(createDesktopShortcut: false, createStartMenuShortcuts: true, registerProtocols: true);
        }

        var action = ResolveCliStartupAction(launchSettings);
        switch (action)
        {
            case CliStartupAction.ExitCleanly:
                ShutdownApp(0);
                return;
            case CliStartupAction.EnableHold:
                orchestrator?.MultiInstanceController.Enable();
                _mainWindow?.ViewModel.AccountManagement.RefreshMultiInstanceStatus();
                trayWrapper?.RefreshMultiInstanceMenuStatus();

                if (launchSettings.MenuFlag.Active)
                {
                    ShowMainWindow();
                }
                return;
            case CliStartupAction.LaunchAccount:
                await LaunchAccountFromCliAsync(launchSettings);
                return;
            case CliStartupAction.ShowMenu:
                ShowMainWindow();
                return;
            default:
                await LaunchPlayerFromTrayOrSettingsAsync(launchSettings);
                return;
        }
    }

    private async void HandleForwardedCliArgs(string[] args)
    {
        try
        {
            var forwarded = new LaunchSettings(args);
            if (forwarded.UninstallFlag.Active ||
                forwarded.WatcherFlag.Active ||
                args.Any(a => string.Equals(a, "-cleanup-old", StringComparison.OrdinalIgnoreCase)))
            {
                Logger.WarnStatic("App.Ipc", "Ignoring privileged/mode CLI flag forwarded over IPC.");
                return;
            }

            if (forwarded.UpgradeFlag.Active)
            {
                TriggerBackgroundAppUpdateCheckIfDue(forceBypassCooldown: true);
            }

            if (forwarded.NoHoldFlag.Active && _services?.Orchestrator != null)
            {
                _services.Orchestrator.MultiInstanceController.Disable();
                _mainWindow?.ViewModel.AccountManagement.RefreshMultiInstanceStatus();
                _services.TrayWrapper?.RefreshMultiInstanceMenuStatus();
            }

            if (forwarded.HoldFlag.Active && !forwarded.NoHoldFlag.Active)
            {
                _services?.Orchestrator?.MultiInstanceController.Enable();
                _mainWindow?.ViewModel.AccountManagement.RefreshMultiInstanceStatus();
                _services?.TrayWrapper?.RefreshMultiInstanceMenuStatus();
                if (forwarded.MenuFlag.Active && !forwarded.QuietFlag.Active)
                {
                    ShowMainWindow();
                }
                return;
            }

            if (forwarded.AccountFlag.Active)
            {
                if (!forwarded.NoLaunchFlag.Active)
                {
                    await LaunchAccountFromCliAsync(forwarded);
                }
                return;
            }

            if (forwarded.NoLaunchFlag.Active)
            {
                if (forwarded.MenuFlag.Active && !forwarded.QuietFlag.Active)
                {
                    ShowMainWindow();
                }
                return;
            }

            if (forwarded.MenuFlag.Active || forwarded.RobloxLaunchMode == LaunchMode.None)
            {
                if (!forwarded.QuietFlag.Active)
                {
                    ShowMainWindow();
                }
            }
            else
            {
                await LaunchPlayerFromTrayOrSettingsAsync(forwarded);
            }
        }
        catch (Exception ex)
        {
            Logger.ExceptionStatic("App.HandleForwardedCliArgs", ex);
        }
    }

    private async Task LaunchAccountFromCliAsync(LaunchSettings launchSettings)
    {
        if (_services?.Orchestrator == null) return;

        string? identifier = launchSettings.AccountFlag.Data;
        string? rawTarget = launchSettings.TargetFlag.Data;
        if (string.IsNullOrWhiteSpace(identifier) || string.IsNullOrWhiteSpace(rawTarget))
        {
            if (!launchSettings.QuietFlag.Active)
            {
                FluentDialogService.ShowWarning(
                    LocalizationService.Instance.GetString("Str_Dialog_LaunchErrorTitle"),
                    LocalizationService.Instance.GetString("Str_Cli_MissingAccountOrTarget"));
            }
            return;
        }

        var accounts = _services.AccountStore.LoadAll();
        RobloxAccount? account = Guid.TryParse(identifier, out var id)
            ? accounts.FirstOrDefault(a => a.Id == id)
            : accounts.FirstOrDefault(a => string.Equals(a.Username, identifier, StringComparison.OrdinalIgnoreCase));

        if (account == null)
        {
            Logger.WarnStatic("App.Cli", $"Account not found: '{identifier}'.");
            if (!launchSettings.QuietFlag.Active)
            {
                FluentDialogService.ShowWarning(
                    LocalizationService.Instance.GetString("Str_Dialog_LaunchErrorTitle"),
                    LocalizationService.Instance.Format("Str_Cli_AccountNotFoundFormat", identifier));
            }
            return;
        }

        await ExecuteAccountLaunchAsync(
            account,
            rawTarget,
            launchSettings.JobIdFlag.Data,
            launchSettings.QuietFlag.Active,
            launchSettings.NoHoldFlag.Active);

        if (launchSettings.DetachFlag.Active && (_mainWindow == null || !_mainWindow.IsVisible))
        {
            ShutdownApp(0);
        }
    }

    private async Task LaunchAccountFromTrayAsync(RobloxAccount account, SavedJoinTarget? savedTarget)
    {
        if (_services == null) return;

        var state = _services.StateManager.Prop;
        string? rawTarget = savedTarget != null ? savedTarget.TargetInput : state.LastTargetInput;
        string? jobId = savedTarget != null ? savedTarget.JobId : state.LastJobId;

        if (string.IsNullOrWhiteSpace(rawTarget))
        {
            FluentDialogService.ShowWarning(
                LocalizationService.Instance.GetString("Str_Tray_QuickLaunch"),
                LocalizationService.Instance.GetString("Str_Tray_QuickLaunchNoTarget"));
            ShowMainWindow();
            return;
        }

        await ExecuteAccountLaunchAsync(
            account,
            rawTarget,
            jobId,
            quietMode: false,
            forceDisableMultiInstance: false);
    }

    private async Task<LaunchResult?> ExecuteAccountLaunchAsync(
        RobloxAccount account,
        string rawTarget,
        string? jobId,
        bool quietMode,
        bool forceDisableMultiInstance,
        LaunchTarget? target = null,
        bool suppressAuthFailureDialog = false)
    {
        if (_services?.Orchestrator == null) return null;

        var orchestrator = _services.Orchestrator;
        var settingsManager = _services.SettingsManager;
        var accountStore = _services.AccountStore;
        var globalSettingsGuard = _services.GlobalSettingsGuard;

        bool effectiveMultiInstance = settingsManager.Prop.MultiInstanceEnabled && !forceDisableMultiInstance;
        if (effectiveMultiInstance)
        {
            orchestrator.MultiInstanceController.Enable();
        }

        using var cts = new CancellationTokenSource();
        IBootstrapperDialog? dialog = null;

        if (!quietMode)
        {
            dialog = BootstrapperDialogFactory.Create(settingsManager.Prop, cts, _services.Paths);
            dialog.ShowBootstrapper();
        }

        try
        {
            var parsedTarget = target ?? RobloxLauncher.ParseTargetInput(
                RobloxLauncher.BuildEffectiveTargetInput(rawTarget, jobId));

            var progress = dialog?.ViewModel;
            void UpdateStatus(string msg)
            {
                if (dialog == null) return;
                Dispatcher.InvokeAsync(() => dialog.Message = msg);
            }

            async Task<LaunchResult> RunGuardedAccountLaunchAsync(
                Func<CancellationToken, Task<LaunchResult>> launchAction,
                CancellationToken token)
            {
                IAsyncDisposable? guardSession = null;
                var pidsToProtect = new HashSet<int>();
                var primaryPids = new HashSet<int>();
                bool shouldProtect = false;

                try
                {
                    if (globalSettingsGuard != null)
                    {
                        guardSession = await globalSettingsGuard.BeginLaunchSessionAsync(token);
                    }

                    var previousPids = orchestrator.ProcessSupervisor.CaptureRunningClientPids();
                    bool isPrimary = account.IsPrimary;
                    bool hasOverride = !isPrimary && account.RobloxSettings?.HasOverrides == true;
                    shouldProtect = hasOverride ||
                                    isPrimary ||
                                    (effectiveMultiInstance && previousPids.Count > 0) ||
                                    (globalSettingsGuard?.IsProtectionActive == true);

                    if (shouldProtect && globalSettingsGuard != null)
                    {
                        globalSettingsGuard.EnsureBackupCaptured();
                        if (hasOverride)
                        {
                            globalSettingsGuard.ApplyProfileForLaunch(account.RobloxSettings!);
                        }
                    }

                    var innerResult = await launchAction(token);
                    if (dialog != null)
                    {
                        _ = Dispatcher.InvokeAsync(() => dialog.CloseBootstrapper());
                    }

                    if (innerResult.Success)
                    {
                        if (innerResult.ProcessId.HasValue)
                        {
                            if (isPrimary)
                            {
                                primaryPids.Add(innerResult.ProcessId.Value);
                            }
                            else
                            {
                                pidsToProtect.Add(innerResult.ProcessId.Value);
                            }
                        }

                        if (shouldProtect)
                        {
                            var waitResult = await orchestrator.ProcessSupervisor.WaitForNewClientMainWindowAsync(
                                previousPids,
                                ct: token);
                            if (waitResult.ProcessId.HasValue)
                            {
                                if (isPrimary)
                                {
                                    primaryPids.Add(waitResult.ProcessId.Value);
                                }
                                else
                                {
                                    pidsToProtect.Add(waitResult.ProcessId.Value);
                                }
                            }
                        }

                        if (effectiveMultiInstance)
                        {
                            foreach (int existingPid in previousPids)
                            {
                                pidsToProtect.Add(existingPid);
                            }
                        }
                    }

                    return innerResult;
                }
                finally
                {
                    if (guardSession != null && globalSettingsGuard != null)
                    {
                        try
                        {
                            globalSettingsGuard.RestoreOriginalAndProtect(
                                pidsToProtect,
                                enableReadOnlyProtection: shouldProtect && pidsToProtect.Count > 0,
                                primaryPids: primaryPids);
                        }
                        catch { }
                    }

                    if (guardSession != null)
                    {
                        try { await guardSession.DisposeAsync(); } catch { }
                    }
                }
            }

            var launchRequest = new LaunchRequest(
                Account: account,
                Target: parsedTarget,
                RawTargetInput: rawTarget,
                JobId: jobId,
                QuietMode: quietMode,
                ForceDisableMultiInstance: forceDisableMultiInstance);

            LaunchResult result;
            if (orchestrator.LaunchCoordinator is LaunchCoordinator concreteCoordinator)
            {
                var execution = await concreteCoordinator.LaunchAsync(
                    launchRequest,
                    async (queuedReq, token) =>
                    {
                        var innerResult = await RunGuardedAccountLaunchAsync(
                            innerToken => orchestrator.LaunchAccountDirectAsync(
                                queuedReq.Account ?? account,
                                queuedReq.Target ?? parsedTarget,
                                progress,
                                UpdateStatus,
                                queuedReq.SkipDeploymentCheck,
                                queuedReq.SkipBetterMatchmaking,
                                innerToken,
                                queuedReq.ForceDisableMultiInstance),
                            token);
                        return new LaunchExecutionResult(innerResult.Success, innerResult, innerResult.ProcessId, innerResult.ErrorMessage);
                    },
                    cts.Token);
                result = execution.LaunchResult ?? new LaunchResult(
                    execution.Success,
                    string.Empty,
                    parsedTarget,
                    DateTimeOffset.UtcNow,
                    execution.ProcessId,
                    execution.ErrorMessage);
            }
            else
            {
                result = await RunGuardedAccountLaunchAsync(
                    async innerToken =>
                    {
                        var execution = await orchestrator.LaunchCoordinator.LaunchAsync(launchRequest, innerToken);
                        return execution.LaunchResult ?? new LaunchResult(
                            execution.Success,
                            string.Empty,
                            parsedTarget,
                            DateTimeOffset.UtcNow,
                            execution.ProcessId,
                            execution.ErrorMessage);
                    },
                    cts.Token);
            }

            dialog?.CloseBootstrapper();

            if (result.Success)
            {
                var launchedAt = DateTimeOffset.UtcNow;
                account.LastLaunchedAt = launchedAt;
                accountStore.UpdateLastLaunchedAt(account.Id, launchedAt);
                _mainWindow?.ViewModel.AccountManagement.ReloadAccounts();
            }
            else if (!quietMode && !(suppressAuthFailureDialog && ShouldFallbackToNativeDirectLaunch(result)))
            {
                FluentDialogService.ShowWarning(
                    LocalizationService.Instance.GetString("Str_Dialog_LaunchErrorTitle"),
                    result.ErrorMessage ?? LocalizationService.Instance.GetString("Str_Dialog_LaunchFailedFallback"));
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            dialog?.CloseBootstrapper();
            Logger.InfoStatic("App.ExecuteAccountLaunchAsync", "Quick launch cancelled by user.");
            return null;
        }
        catch (Exception ex)
        {
            dialog?.CloseBootstrapper();
            Logger.ExceptionStatic("App.ExecuteAccountLaunchAsync", ex);
            if (!quietMode)
            {
                FluentDialogService.ShowError(
                    LocalizationService.Instance.GetString("Str_Dialog_LaunchErrorTitle"),
                    ex.Message);
            }
            return null;
        }
        finally
        {
            dialog?.CloseBootstrapper();
        }
    }

    private void ShowMainWindow()
    {
        if (_services == null) return;

        if (_mainWindow == null)
        {
            _mainWindow = AppServiceConfiguration.CreateMainWindow(
                _services,
                onLaunchRequested: () => _ = LaunchPlayerFromTrayOrSettingsAsync(new LaunchSettings()),
                needsOnboardingProvider: () => !_services.StateManager.Prop.OnboardingCompleted && string.IsNullOrWhiteSpace(_services.StateManager.Prop.InstallLocation),
                onCompleteOnboarding: (_, _, desktopShortcutFlag, registerProtocolsFlag, _) => CompleteOnboardingFromWebUi(
                    desktopShortcutFlag == 1,
                    registerProtocolsFlag == 1));

            _mainWindow.Closed += (_, _) =>
            {
                _mainWindow = null;
                if (!_isShuttingDown && _services?.SettingsManager.Prop.MinimizeToTray == false)
                {
                    ShutdownApp(0);
                }
            };
        }

        _mainWindow.Show();
        if (_mainWindow.WindowState == System.Windows.WindowState.Minimized)
            _mainWindow.WindowState = System.Windows.WindowState.Normal;
        _mainWindow.Activate();
        _mainWindow.ViewModel.AccountManagement.RefreshMultiInstanceStatus();
        _mainWindow.ViewModel.AccountManagement.RefreshProtocolStatus();

        TriggerBackgroundAppUpdateCheckIfDue();
    }

    private void CompleteOnboardingFromWebUi(bool createDesktopShortcut, bool registerProtocols)
    {
        if (_services == null) return;
        var installer = _services.InstallerService;
        var settingsManager = _services.SettingsManager;
        var stateManager = _services.StateManager;
        var orchestrator = _services.Orchestrator;

        installer.Install(
            createDesktopShortcut: createDesktopShortcut,
            createStartMenuShortcuts: true,
            registerProtocols: registerProtocols);

        if (settingsManager.Prop.MultiInstanceEnabled)
            orchestrator?.MultiInstanceController.Enable();
        else
            orchestrator?.MultiInstanceController.Disable();

        if (settingsManager.Prop.RunOnStartup)
        {
            string startupExe = File.Exists(_services.Paths.Application) ? _services.Paths.Application : _services.Paths.Process;
            WindowsRegistry.SetAppStartup(startupExe, true);
        }

        stateManager.Prop.OnboardingCompleted = true;
        settingsManager.Save();
        stateManager.Save();
    }

    private void TriggerBackgroundAppUpdateCheckIfDue(bool forceBypassCooldown = false)
    {
        if ((!forceBypassCooldown && _hasCheckedAppUpdateThisSession) || _isShuttingDown || _services?.AppUpdateService == null)
        {
            return;
        }

        var settings = _services.SettingsManager.Prop;
        var stateManager = _services.StateManager;
        if (!forceBypassCooldown && !settings.CheckForAppUpdates)
        {
            return;
        }

        if (!forceBypassCooldown &&
            stateManager.Prop.LastAppUpdateCheck is { } lastCheck &&
            DateTimeOffset.UtcNow - lastCheck < TimeSpan.FromHours(6))
        {
            return;
        }

        _hasCheckedAppUpdateThisSession = true;
        var updateService = _services.AppUpdateService;

        _ = Task.Run(async () =>
        {
            try
            {
                var info = await updateService.CheckForUpdateAsync().ConfigureAwait(false);
                stateManager.Prop.LastAppUpdateCheck = DateTimeOffset.UtcNow;
                stateManager.Save();

                if (!info.IsUpdateAvailable)
                {
                    return;
                }

                string latestStr = info.LatestVersion.ToString();
                if (!string.IsNullOrWhiteSpace(stateManager.Prop.SkippedAppVersion) &&
                    string.Equals(stateManager.Prop.SkippedAppVersion, latestStr, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                await Dispatcher.InvokeAsync(() =>
                {
                    if (_isShuttingDown) return;

                    var dlg = new UpdateAvailableDialog(info, updateService);
                    if (_mainWindow != null && _mainWindow.IsLoaded && _mainWindow.IsVisible)
                    {
                        dlg.Owner = _mainWindow;
                    }
                    dlg.ShowDialog();

                    if (!string.IsNullOrWhiteSpace(dlg.SkippedVersion))
                    {
                        stateManager.Prop.SkippedAppVersion = dlg.SkippedVersion;
                        stateManager.Save();
                    }

                    if (dlg.UpdateInstalledNeedsRestart)
                    {
                        ShutdownApp(0);
                    }
                });
            }
            catch (Exception ex)
            {
                Logger.WarnStatic("App.UpdateCheck", $"Background update check failed: {ex.Message}");
            }
        });
    }

    internal Settings? GetActiveSettingsOrDefault() => _services?.SettingsManager.Prop;

    internal void HideCompanionHud() => _hudWindow?.Hide();

    internal void RefreshCompanionHudNow()
    {
        if (_isShuttingDown || _services == null) return;
        var companion = _services.SettingsManager.Prop.Companion;
        if (!companion.ComplianceAcknowledged || !companion.HudEnabled)
        {
            _hudWindow?.Hide();
            return;
        }

        var focused = _services.WindowSwitcherCoordinator?.Tracker.GetFocusedInstance();
        if (focused != null && _services.Hud != null)
        {
            var appSettings = _services.SettingsManager.Prop;
            bool isLight = ThemeService.ResolveApplicationTheme(appSettings.ThemeMode) == Wpf.Ui.Appearance.ApplicationTheme.Light;
            _hudWindow ??= new CompanionHudOverlayWindow();
            _hudWindow.Refresh(
                focused.WindowHandle,
                companion,
                _services.Hud.CurrentSnapshot,
                appSettings.UiStyle,
                appSettings.ThemePalette,
                isLight,
                appSettings.AnimationIntensity);
        }
        else
        {
            _hudWindow?.Hide();
        }
    }

    private void ToggleCompanionHudState(Settings appSettings, WindowSwitcherCoordinator switcherCoordinator)
    {
        if (!appSettings.Companion.ComplianceAcknowledged) return;
        appSettings.Companion.HudEnabled = !appSettings.Companion.HudEnabled;
        _mainWindow?.ViewModel.Companion.RefreshFromSettings();

        if (!appSettings.Companion.HudEnabled)
        {
            _hudWindow?.Hide();
            return;
        }

        var focused = switcherCoordinator.Tracker.GetFocusedInstance();
        if (focused != null && _services?.Hud != null)
        {
            bool isLight = ThemeService.ResolveApplicationTheme(appSettings.ThemeMode) == Wpf.Ui.Appearance.ApplicationTheme.Light;
            _hudWindow ??= new CompanionHudOverlayWindow();
            _hudWindow.Refresh(
                focused.WindowHandle,
                appSettings.Companion,
                _services.Hud.CurrentSnapshot,
                appSettings.UiStyle,
                appSettings.ThemePalette,
                isLight,
                appSettings.AnimationIntensity);
        }
    }

    private static int ResolveTargetPid(nint targetHwnd, WindowSwitcherCoordinator switcherCoordinator)
    {
        if (targetHwnd != nint.Zero && User32.IsWindow(targetHwnd))
        {
            User32.GetWindowThreadProcessId(targetHwnd, out uint pid);
            if (pid > 0)
            {
                return (int)pid;
            }
        }

        return switcherCoordinator.Tracker.GetFocusedInstance()?.ProcessId
            ?? switcherCoordinator.GetRunningInstances().FirstOrDefault()?.ProcessId
            ?? 0;
    }

    private static async Task ToggleMuteForTargetAsync(
        nint targetHwnd,
        WindowSwitcherCoordinator switcherCoordinator,
        IWasapiAudioController audio)
    {
        try
        {
            int pid = ResolveTargetPid(targetHwnd, switcherCoordinator);
            if (pid <= 0) return;

            bool currentMuted = await audio.IsProcessMutedAsync(pid).ConfigureAwait(false) == true;
            await audio.SetProcessMutedAsync(pid, !currentMuted).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Current.Debug("App.CommandBar", $"ToggleMute failed: {ex.Message}");
        }
    }

    private static async Task ToggleBorderlessForTargetAsync(
        nint targetHwnd,
        IProcessErgonomicsService ergonomics)
    {
        try
        {
            if (targetHwnd == nint.Zero || !User32.IsWindow(targetHwnd) || ergonomics is not ProcessErgonomicsService concrete)
            {
                return;
            }

            uint style = unchecked((uint)User32.GetWindowLongPtr(targetHwnd, User32.GWL_STYLE).ToInt64());
            bool currentlyBorderless = (style & User32.WS_CAPTION) == 0 && (style & User32.WS_POPUP) != 0;
            await concrete.SetWindowBorderlessAsync(targetHwnd, !currentlyBorderless).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Current.Debug("App.CommandBar", $"ToggleBorderless failed: {ex.Message}");
        }
    }

    private async Task ToggleEcoQoSForTargetAsync(
        nint targetHwnd,
        CompanionSettings companion,
        WindowSwitcherCoordinator switcherCoordinator,
        IProcessErgonomicsService ergonomics)
    {
        try
        {
            int pid = ResolveTargetPid(targetHwnd, switcherCoordinator);
            if (pid <= 0) return;

            _commandEcoQoSActive = !_commandEcoQoSActive;
            var priority = _commandEcoQoSActive ? ProcessPriorityClass.BelowNormal : companion.ActiveInstancePriority;
            await ergonomics.ApplyProcessProfileAsync(pid, priority, _commandEcoQoSActive).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Current.Debug("App.CommandBar", $"ToggleEcoQoS failed: {ex.Message}");
        }
    }

    internal static bool ShouldFallbackToNativeDirectLaunch(LaunchResult? result) =>
        result is { Success: false, AuthHttpStatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden };

    internal static RobloxAccount? SelectPrimaryLaunchAccount(IReadOnlyList<RobloxAccount> accounts) =>
        accounts.FirstOrDefault(a => a.IsPrimary && !string.IsNullOrWhiteSpace(a.Cookie)) ??
        accounts.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.Cookie));

    internal static LaunchTarget? ResolveExternalLinkLaunchTarget(string uri)
    {
        if (!uri.StartsWith("roblox://", StringComparison.OrdinalIgnoreCase) &&
            !uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            return null;

        var target = RobloxLauncher.ParseTargetFromUri(uri);
        return target.PlaceId is > 0 || target.UserId is > 0 ||
               !string.IsNullOrWhiteSpace(target.ShareCode) || !string.IsNullOrWhiteSpace(target.JobId)
            ? target : null;
    }

    internal async Task LaunchPlayerFromTrayOrSettingsAsync(LaunchSettings launchSettings)
    {
        if (_services?.Orchestrator == null) return;

        var orchestrator = _services.Orchestrator;
        var settingsManager = _services.SettingsManager;

        if (!launchSettings.QuietFlag.Active && settingsManager.Prop.ConfirmLaunches)
        {
            bool confirmed = FluentDialogService.ShowConfirm(
                LocalizationService.Instance.GetString("Str_Dialog_ConfirmLaunchTitle"),
                LocalizationService.Instance.GetString("Str_Dialog_ConfirmLaunchGenericMessage"),
                confirmText: LocalizationService.Instance.GetString("Str_Common_Launch"));
            if (!confirmed)
            {
                return;
            }
        }

        if (!launchSettings.NoLaunchFlag.Active &&
            launchSettings.RobloxLaunchMode == LaunchMode.Player &&
            ResolveExternalLinkLaunchTarget(launchSettings.RobloxLaunchArgs) is { } target &&
            SelectPrimaryLaunchAccount(_services.AccountStore.LoadAll()) is { } account)
        {
            var accountResult = await ExecuteAccountLaunchAsync(account, launchSettings.RobloxLaunchArgs, target.JobId,
                launchSettings.QuietFlag.Active, launchSettings.NoHoldFlag.Active, target, suppressAuthFailureDialog: true);
            if (ShouldFallbackToNativeDirectLaunch(accountResult))
            {
                Logger.WarnStatic("App.ExternalLink",
                    $"Account '{account.Username}' auth rejected ({accountResult!.AuthHttpStatusCode}); falling back to native Roblox protocol launch.");
                _mainWindow?.ViewModel.AccountManagement.AccountItems
                    .FirstOrDefault(i => i.Id == account.Id)
                    ?.SetCookieHealth(ViewModels.AccountCookieHealth.Invalid, accountResult.ErrorMessage);
                if (!launchSettings.QuietFlag.Active)
                {
                    _services.TrayWrapper?.ShowBalloonNotification(
                        LocalizationService.Instance.GetString("Str_Dialog_LaunchErrorTitle"),
                        LocalizationService.Instance.Format(
                            "Str_Launch_AuthFallbackNoticeFormat",
                            account.Username,
                            accountResult.AuthHttpStatusCode));
                }

                await LaunchDirectWithDialogAsync(launchSettings);
            }
        }
        else
        {
            await LaunchDirectWithDialogAsync(launchSettings);
        }

        try
        {
            _services.InstallerService.EnsureProtocolsPreserved();
            _mainWindow?.ViewModel.AccountManagement.RefreshProtocolStatus();
        }
        catch { }

        if (!settingsManager.Prop.MultiInstanceEnabled &&
            !settingsManager.Prop.MinimizeToTray &&
            (_mainWindow == null || !_mainWindow.IsVisible) &&
            orchestrator.ProcessSupervisor.GetRunningRobloxPids().Count == 0)
        {
            ShutdownApp(0);
        }
    }

    private async Task LaunchDirectWithDialogAsync(LaunchSettings launchSettings)
    {
        if (_services?.Orchestrator == null) return;
        var orchestrator = _services.Orchestrator;
        var settingsManager = _services.SettingsManager;
        using var cts = new CancellationTokenSource();
        IBootstrapperDialog? dialog = null;

        if (!launchSettings.QuietFlag.Active)
        {
            dialog = BootstrapperDialogFactory.Create(settingsManager.Prop, cts, _services.Paths);
            dialog.ShowBootstrapper();
        }

        try
        {
            var progress = dialog?.ViewModel;
            void UpdateStatus(string msg)
            {
                if (dialog == null) return;
                Dispatcher.InvokeAsync(() => dialog.Message = msg);
            }

            var launchRequest = new LaunchRequest(LaunchSettings: launchSettings, QuietMode: launchSettings.QuietFlag.Active);
            LaunchResult result;
            if (orchestrator.LaunchCoordinator is LaunchCoordinator concreteCoordinator)
            {
                var execution = await concreteCoordinator.LaunchAsync(
                    launchRequest,
                    async (queuedReq, token) =>
                    {
                        await using var session = _services.GlobalSettingsGuard == null
                            ? null
                            : await _services.GlobalSettingsGuard.BeginLaunchSessionAsync(token);
                        var innerResult = await orchestrator.LaunchPlayerDirectAsync(
                            queuedReq.LaunchSettings ?? launchSettings,
                            progress,
                            UpdateStatus,
                            queuedReq.SkipDeploymentCheck,
                            token);
                        return new LaunchExecutionResult(innerResult.Success, innerResult, innerResult.ProcessId, innerResult.ErrorMessage);
                    },
                    cts.Token);
                result = execution.LaunchResult ?? new LaunchResult(
                    execution.Success,
                    launchSettings.RobloxLaunchArgs,
                    RobloxLauncher.ParseTargetFromUri(launchSettings.RobloxLaunchArgs),
                    DateTimeOffset.UtcNow,
                    execution.ProcessId,
                    execution.ErrorMessage);
            }
            else
            {
                await using var session = _services.GlobalSettingsGuard == null
                    ? null
                    : await _services.GlobalSettingsGuard.BeginLaunchSessionAsync(cts.Token);
                var execution = await orchestrator.LaunchCoordinator.LaunchAsync(launchRequest, cts.Token);
                result = execution.LaunchResult ?? new LaunchResult(
                    execution.Success,
                    launchSettings.RobloxLaunchArgs,
                    RobloxLauncher.ParseTargetFromUri(launchSettings.RobloxLaunchArgs),
                    DateTimeOffset.UtcNow,
                    execution.ProcessId,
                    execution.ErrorMessage);
            }
            dialog?.CloseBootstrapper();

            if (!result.Success && !launchSettings.QuietFlag.Active)
            {
                FluentDialogService.ShowWarning(
                    LocalizationService.Instance.GetString("Str_Dialog_LaunchErrorTitle"),
                    result.ErrorMessage ?? LocalizationService.Instance.GetString("Str_Dialog_LaunchFailedFallback"));
            }
        }
        catch (OperationCanceledException)
        {
            dialog?.CloseBootstrapper();
            Logger.InfoStatic("App", "Launch cancelled by user.");
        }
        catch (Exception ex)
        {
            dialog?.CloseBootstrapper();
            Logger.ExceptionStatic("App", ex);
            if (!launchSettings.QuietFlag.Active)
            {
                FluentDialogService.ShowError(
                    LocalizationService.Instance.GetString("Str_Dialog_ErrorTitle"),
                    ex.Message);
            }
        }
    }

    private async Task RunDedicatedWatcherModeAsync(LaunchSettings launchSettings)
    {
        if (_services == null) return;

        try
        {
            WatcherData? data = null;
            foreach (var arg in launchSettings.Args)
            {
                if (string.IsNullOrWhiteSpace(arg) || arg.StartsWith('-')) continue;
                if (File.Exists(arg))
                {
                    string json = await File.ReadAllTextAsync(arg);
                    data = JsonSerializer.Deserialize<WatcherData>(json);
                    break;
                }
                if (int.TryParse(arg, out int pid) && pid > 0)
                {
                    data = new WatcherData { ProcessId = pid, LogFile = _services.Paths.RobloxLogs };
                    break;
                }
            }

            if (data == null)
            {
                var runningProcesses = Process.GetProcessesByName("RobloxPlayerBeta");
                try
                {
                    var running = runningProcesses.FirstOrDefault();
                    if (running != null)
                    {
                        data = new WatcherData { ProcessId = running.Id, LogFile = _services.Paths.RobloxLogs };
                    }
                }
                finally
                {
                    foreach (var proc in runningProcesses)
                    {
                        proc.Dispose();
                    }
                }
            }

            if (data == null || data.ProcessId <= 0) return;

            using var scope = AppServiceConfiguration.CreateDedicatedWatcherScope(data, _services.SettingsManager.Prop, _services);
            scope.WindowManipulation?.StartHook();
            await scope.Session.RunAsync();
        }
        catch (Exception ex)
        {
            Logger.ExceptionStatic("App.Watcher", ex);
        }
    }

    private void RunUninstallMode(LaunchSettings launchSettings)
    {
        if (_services == null) return;

        if (!launchSettings.QuietFlag.Active)
        {
            bool confirmed = FluentDialogService.ShowConfirm(
                LocalizationService.Instance.GetString("Str_Dialog_UninstallTitle"),
                LocalizationService.Instance.GetString("Str_Dialog_UninstallConfirm"),
                isDestructive: true);

            if (!confirmed) return;
        }

        _services.InstallerService.Uninstall(removeDataDirectory: true, scheduleSelfDelete: true);
    }

    private void ToggleMultiInstanceFromTray()
    {
        if (_services?.Orchestrator == null) return;

        var settingsManager = _services.SettingsManager;
        var orchestrator = _services.Orchestrator;

        bool next = !settingsManager.Prop.MultiInstanceEnabled;
        settingsManager.Prop.MultiInstanceEnabled = next;
        settingsManager.Save();

        if (next)
            orchestrator.MultiInstanceController.Enable();
        else
            orchestrator.MultiInstanceController.Disable();

        _mainWindow?.ViewModel.AccountManagement.RefreshMultiInstanceStatus();
    }

    private void HandleTrayExitRequested()
    {
        if (_services?.Orchestrator != null)
        {
            var runningPids = _services.Orchestrator.MultiInstanceController.GetStatus().RunningRobloxPids;
            if (runningPids.Count > 0)
            {
                bool confirmed = FluentDialogService.ShowConfirm(
                    LocalizationService.Instance.GetString("Str_Dialog_ConfirmExitTitle"),
                    LocalizationService.Instance.Format("Str_Dialog_ConfirmExitMessageFormat", runningPids.Count),
                    isDestructive: true);

                if (!confirmed)
                    return;
            }
        }

        ShutdownApp(0);
    }

    internal void RequestShutdown(int exitCode = 0) => ShutdownApp(exitCode);

    private void ShutdownApp(int exitCode)
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;

        try { _commandWindow?.Close(); } catch { }
        try { _hudWindow?.ForceClose(); } catch { }
        _mainWindow?.ForceClose();
        _services?.Dispose();
        Shutdown(exitCode);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException -= OnCurrentDomainUnhandledException;

        _services?.Dispose();
        (Logger.Current as IDisposable)?.Dispose();
        base.OnExit(e);
    }
}
