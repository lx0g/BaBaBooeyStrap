using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using BaBaBooeyStrap.App.Bridge;
using BaBaBooeyStrap.App.DependencyInjection;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.App.ViewModels;
using BaBaBooeyStrap.App.ViewModels.Sections;
using BaBaBooeyStrap.App.Views.Dialogs;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Storage;
using Microsoft.Web.WebView2.Core;
using Wpf.Ui.Appearance;

namespace BaBaBooeyStrap.App.Views;

public partial class MainWindow : Window
{
    public const string EmbeddedWebUiResourceName = "BaBaBooeyStrap.WebUI.index.html";
    public const string VirtualHostOrigin = "https://app.bababooeystrap.local";
    private const string VirtualIndexUrl = VirtualHostOrigin + "/index.html";
    private const string WebView2DownloadUrl = "https://developer.microsoft.com/en-us/microsoft-edge/webview2/";

    private readonly IJsonManager<Settings> _settingsManager;
    private readonly IJsonManager<State> _stateManager;
    private readonly IPaths _paths;
    private readonly NotifyIconWrapper? _trayWrapper;
    private readonly AppServices? _services;
    private readonly Action? _onLaunchRequested;
    private readonly Action<string, string, int?, long?, string?>? _onCompleteOnboarding;
    private readonly bool _skipWebViewInit;
    private readonly CancellationTokenSource _initCts = new();
    private bool _allowRealClose;
    private bool _shownTrayBalloon;
    private volatile bool _webViewReady;
    private (UiStyle Style, ThemePalette Palette, bool IsLight, bool UseAcrylic,
        byte AcrylicOpacity, bool WebViewReady, bool HasHwnd)? _lastHostChrome;

    public MainWindowViewModel ViewModel { get; }
    public UiBridgeDispatcher Bridge { get; }

    internal void SetWebViewReadyForTest(bool ready) => _webViewReady = ready;

    public MainWindow(
        MainWindowViewModel viewModel,
        IJsonManager<Settings> settingsManager,
        IJsonManager<State> stateManager,
        NotifyIconWrapper? trayWrapper = null,
        Action? onLaunchRequested = null,
        IPaths? paths = null,
        Func<bool>? needsOnboardingProvider = null,
        Action<string, string, int?, long?, string?>? onCompleteOnboarding = null,
        bool skipWebViewInit = false,
        AppServices? services = null)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        _stateManager = stateManager ?? throw new ArgumentNullException(nameof(stateManager));
        _paths = paths ?? viewModel.AppPaths ?? Paths.Current;
        _trayWrapper = trayWrapper;
        _services = services;
        _onLaunchRequested = onLaunchRequested;
        _onCompleteOnboarding = onCompleteOnboarding;
        _skipWebViewInit = skipWebViewInit;

        Bridge = new UiBridgeDispatcher(
            ViewModel,
            _settingsManager,
            _stateManager,
            _paths,
            needsOnboardingProvider: needsOnboardingProvider,
            onLaunchRequested: HandleBridgeLaunchRequested,
            onWindowAction: HandleWindowAction,
            onPickFile: PickFileDialog,
            onOpenAddAccount: OpenAddAccountDialog,
            onOpenUpdateCookie: OpenUpdateCookieDialog,
            onCompleteOnboarding: _onCompleteOnboarding,
            onSyncHostVisuals: SyncHostChromeVisuals,
            onUiReady: OnWebUiReady,
            onSyncCompanionHud: SyncCompanionHudRuntimeAsync,
            onSetTrayIconVisible: visible => _trayWrapper?.SetTrayIconVisible(visible),
            onSetBackgroundPrefetchEnabled: ToggleBackgroundPrefetch,
            onSetDeveloperMode: UpdateDeveloperModeRuntime,
            onOpenUpdateDialog: OpenAppUpdateDialog,
            audioController: _services?.WasapiAudioController);

        Bridge.EventRaised += OnBridgeEventRaised;
        DataContext = ViewModel;
        InitializeComponent();

        RestoreWindowBounds();
        SyncHostChromeVisuals();

        ApplicationThemeManager.Changed += OnApplicationThemeChanged;
        ViewModel.WindowIntegrations.ThemeModeChanged += OnWindowThemeModeChanged;
        ViewModel.WindowIntegrations.UiStyleChanged += OnWindowUiStyleChanged;
        ViewModel.WindowIntegrations.PropertyChanged += OnWindowIntegrationsPropertyChanged;

        SourceInitialized += (_, _) => SyncHostChromeVisuals();

        Loaded += (_, _) =>
        {
            SyncHostChromeVisuals();
            _trayWrapper?.AttachWindow(this);
            _ = InitializeHostAndWebViewAsync();
        };

        StateChanged += (_, _) =>
        {
            RootHostGrid.Margin = WindowState == System.Windows.WindowState.Maximized
                ? new Thickness(7)
                : new Thickness(0);
        };

        Closed += (_, _) =>
        {
            _webViewReady = false;
            try { _initCts.Cancel(); } catch { }
            try { _initCts.Dispose(); } catch { }
            Bridge.EventRaised -= OnBridgeEventRaised;
            Bridge.Dispose();
            ViewModel.WindowIntegrations.ThemeModeChanged -= OnWindowThemeModeChanged;
            ViewModel.WindowIntegrations.UiStyleChanged -= OnWindowUiStyleChanged;
            ViewModel.WindowIntegrations.PropertyChanged -= OnWindowIntegrationsPropertyChanged;
            ApplicationThemeManager.Changed -= OnApplicationThemeChanged;
            ThemeService.UnwatchWindow(this);
            ViewModel.Dispose();
        };
    }

    internal static bool IsWebUiEmbeddedResourceAvailable()
    {
        using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream(EmbeddedWebUiResourceName);
        return stream != null && stream.Length > 0;
    }

    internal static Stream? OpenWebUiEmbeddedResourceStream() =>
        typeof(MainWindow).Assembly.GetManifestResourceStream(EmbeddedWebUiResourceName);

    private async Task InitializeHostAndWebViewAsync()
    {
        try
        {
            await ViewModel.InitializeAsync(_initCts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            Logger.ExceptionStatic("MainWindow.InitializeViewModelAsync", ex);
        }

        if (_skipWebViewInit || _initCts.IsCancellationRequested)
        {
            return;
        }

        await InitializeWebViewAsync();
    }

    private static readonly Uri WebUiOrigin = new(VirtualHostOrigin);

    internal static bool IsWebUiSource(string? source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri) &&
        uri.Scheme == WebUiOrigin.Scheme &&
        uri.IdnHost.Equals(WebUiOrigin.IdnHost, StringComparison.OrdinalIgnoreCase) &&
        uri.Port == WebUiOrigin.Port &&
        uri.UserInfo.Length == 0;

    private async Task InitializeWebViewAsync()
    {
        try
        {
            string cacheDir = Path.Combine(_paths.Base, "WebView2Cache");
            Directory.CreateDirectory(cacheDir);

            var tokens = ResolveActiveTokens();
            UiWebView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(
                255,
                tokens.CanvasColor.R,
                tokens.CanvasColor.G,
                tokens.CanvasColor.B);

            var env = await CoreWebView2Environment.CreateAsync(null, cacheDir);
            await UiWebView.EnsureCoreWebView2Async(env);

            var core = UiWebView.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = ViewModel.LaunchSettings.DeveloperMode;
            core.Settings.AreDevToolsEnabled = ViewModel.LaunchSettings.DeveloperMode;
            core.Settings.IsBuiltInErrorPageEnabled = true;

            core.AddWebResourceRequestedFilter(VirtualHostOrigin + "/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, args) =>
            {
                if (!IsWebUiSource(args.Request.Uri))
                {
                    return;
                }

                if (args.Request.Uri.EndsWith("/favicon.ico", StringComparison.OrdinalIgnoreCase))
                {
                    args.Response = core.Environment.CreateWebResourceResponse(
                        Stream.Null,
                        204,
                        "No Content",
                        string.Empty);
                    return;
                }

                var stream = OpenWebUiEmbeddedResourceStream();
                if (stream == null)
                {
                    return;
                }

                args.Response = core.Environment.CreateWebResourceResponse(
                    stream,
                    200,
                    "OK",
                    "Content-Type: text/html; charset=utf-8");
            };

            core.NavigationStarting += (_, args) =>
            {
                if (IsWebUiSource(args.Uri))
                {
                    return;
                }

                args.Cancel = true;
                if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var externalUri) &&
                    string.Equals(externalUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo(externalUri.AbsoluteUri) { UseShellExecute = true });
                    }
                    catch { }
                }
            };

            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var externalUri) &&
                    string.Equals(externalUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo(externalUri.AbsoluteUri) { UseShellExecute = true });
                    }
                    catch { }
                }
            };

            core.NavigationCompleted += (_, args) =>
            {
                if (args.IsSuccess && IsWebUiSource(core.Source)) OnWebUiReady();
            };

            core.WebMessageReceived += (_, args) =>
            {
                if (!IsWebUiSource(args.Source)) return;

                string raw;
                try
                {
                    raw = args.TryGetWebMessageAsString();
                }
                catch (Exception ex)
                {
                    Logger.ExceptionStatic("MainWindow.WebMessageReceived", ex);
                    return;
                }

                if (!_webViewReady || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                {
                    return;
                }

                // Defer RPC handling outside WebMessageReceived so modal dialogs (e.g. AddAccountDialog
                // hosting a nested WebView2) do not run inside CoreWebView2's COM callback frame.
                _ = Dispatcher.BeginInvoke(new Action(async () =>
                {
                    if (!_webViewReady || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                    {
                        return;
                    }

                    try
                    {
                        string response = await Bridge.HandleMessageAsync(raw, _initCts.Token).ConfigureAwait(true);
                        if (_webViewReady && UiWebView.CoreWebView2 != null)
                        {
                            UiWebView.CoreWebView2.PostWebMessageAsJson(response);
                        }
                    }
                    catch (ObjectDisposedException) when (!_webViewReady)
                    {
                        // Window closed while dispatching message
                    }
                    catch (Exception ex)
                    {
                        Logger.ExceptionStatic("MainWindow.WebMessageReceived", ex);
                    }
                }));
            };

            _webViewReady = true;
            SyncHostChromeVisuals();
            core.Navigate(VirtualIndexUrl);
        }
        catch (Exception ex)
        {
            Logger.ExceptionStatic("MainWindow.InitializeWebViewAsync", ex);
            LoadingVeil.Visibility = Visibility.Collapsed;
            UiWebView.Visibility = Visibility.Collapsed;
            WebViewFallbackPanel.Visibility = Visibility.Visible;
        }
    }

    private void OnWebUiReady()
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                _ = Dispatcher.BeginInvoke(OnWebUiReady);
            }
            return;
        }

        if (LoadingVeil.Visibility != Visibility.Visible) return;

        if (ViewModel.WindowIntegrations.ReducedMotion || !SystemParameters.ClientAreaAnimation)
        {
            LoadingVeil.Visibility = Visibility.Collapsed;
            return;
        }

        var anim = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        anim.Completed += (_, _) => LoadingVeil.Visibility = Visibility.Collapsed;
        LoadingVeil.BeginAnimation(OpacityProperty, anim);
    }

    private void OnBridgeEventRaised(object? sender, RpcEvent rpcEvent)
    {
        if (!_webViewReady) return;

        try
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            string json = JsonSerializer.Serialize(rpcEvent, UiBridgeJson.Options);
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    if (_webViewReady)
                    {
                        UiWebView.CoreWebView2?.PostWebMessageAsJson(json);
                    }
                }
                catch { }
            });
        }
        catch { }
    }

    private void SuspendWebViewForTray()
    {
        if (!_webViewReady || UiWebView.CoreWebView2 == null) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Dispatcher.InvokeAsync(async () =>
                {
                    if (UiWebView.CoreWebView2 != null)
                    {
                        await UiWebView.CoreWebView2.TrySuspendAsync();
                    }
                });
            }
            catch { }
        });
    }

    private UiSkinPaletteTokens ResolveActiveTokens()
    {
        bool isLight = ThemeService.ResolveApplicationTheme(ViewModel.WindowIntegrations.CurrentThemeMode) == ApplicationTheme.Light;
        return UiSkinVisualTokens.Resolve(
            ViewModel.WindowIntegrations.CurrentUiStyle,
            ViewModel.WindowIntegrations.CurrentPalette,
            isLight);
    }

    internal void SyncHostChromeVisuals()
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                _ = Dispatcher.BeginInvoke(SyncHostChromeVisuals);
            }
            return;
        }

        ApplyHostChromeIfChanged();
        (Application.Current as App)?.RefreshCompanionHudNow();
    }

    private void ApplyHostChromeIfChanged()
    {
        var settings = ViewModel.WindowIntegrations;
        var signature = (
            Style: settings.CurrentUiStyle,
            Palette: settings.CurrentPalette,
            IsLight: ThemeService.ResolveApplicationTheme(settings.CurrentThemeMode) == ApplicationTheme.Light,
            UseAcrylic: settings.UseAcrylicBackground,
            AcrylicOpacity: settings.AcrylicBackgroundOpacity,
            WebViewReady: _webViewReady && UiWebView.CoreWebView2 != null,
            HasHwnd: new WindowInteropHelper(this).Handle != nint.Zero);
        if (_lastHostChrome == signature) return;

        var tokens = UiSkinVisualTokens.Resolve(signature.Style, signature.Palette, signature.IsLight);

        Background = tokens.CanvasBrush;
        RootHostGrid.Background = tokens.CanvasBrush;
        LoadingVeil.Background = tokens.CanvasBrush;
        LoadingBadge.Background = tokens.AccentBrush;
        LoadingTitle.Foreground = tokens.TextPrimaryBrush;
        LoadingSubtitle.Foreground = tokens.TextMutedBrush;

        byte tint = signature.UseAcrylic ? signature.AcrylicOpacity : byte.MaxValue;
        ThemeService.ApplyWorkspacePalette(Resources, signature.Palette, signature.IsLight, tint);

        if (signature.WebViewReady)
        {
            try
            {
                UiWebView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(
                    255,
                    tokens.CanvasColor.R,
                    tokens.CanvasColor.G,
                    tokens.CanvasColor.B);
            }
            catch { }
        }

        UiSkinVisualTokens.ApplyWindowFrameChrome(this, signature.Style, signature.Palette, signature.IsLight);
        _lastHostChrome = signature;
    }

    private void OnApplicationThemeChanged(ApplicationTheme current, Color accent) => SyncHostChromeVisuals();

    private void OnWindowThemeModeChanged(object? sender, ThemeMode themeMode) => SyncHostChromeVisuals();

    private void OnWindowUiStyleChanged(object? sender, UiStyle uiStyle) => SyncHostChromeVisuals();

    private void OnWindowIntegrationsPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(WindowAndIntegrationsViewModel.CurrentPalette)
            or nameof(WindowAndIntegrationsViewModel.AcrylicBackgroundOpacity)
            or nameof(WindowAndIntegrationsViewModel.UseAcrylicBackground)
            or nameof(WindowAndIntegrationsViewModel.CurrentAnimationIntensity))
        {
            SyncHostChromeVisuals();
        }
    }

    private void HandleBridgeLaunchRequested() => _onLaunchRequested?.Invoke();

    private void HandleWindowAction(string action)
    {
        switch (action)
        {
            case "drag":
                try
                {
                    nint hwnd = new WindowInteropHelper(this).Handle;
                    if (hwnd != nint.Zero)
                    {
                        User32.ReleaseCapture();
                        _ = User32.SendMessageW(hwnd, User32.WM_NCLBUTTONDOWN, (nint)User32.HTCAPTION, nint.Zero);
                    }
                }
                catch { }
                break;
            case "minimize":
                WindowState = System.Windows.WindowState.Minimized;
                break;
            case "toggleMaximize":
                WindowState = WindowState == System.Windows.WindowState.Maximized
                    ? System.Windows.WindowState.Normal
                    : System.Windows.WindowState.Maximized;
                break;
            case "close":
                Close();
                break;
        }
    }

    private string? PickFileDialog(string filter, string modeOrTitle)
    {
        if (string.Equals(modeOrTitle, "save", StringComparison.OrdinalIgnoreCase))
        {
            var dlg = new Microsoft.Win32.SaveFileDialog { Filter = filter, FileName = "bababooeystrap-profile.json" };
            return dlg.ShowDialog(this) == true ? dlg.FileName : null;
        }
        else
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = filter };
            if (!string.Equals(modeOrTitle, "open", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(modeOrTitle))
            {
                dlg.Title = modeOrTitle;
            }
            return dlg.ShowDialog(this) == true ? dlg.FileName : null;
        }
    }

    private RobloxAccount? OpenAddAccountDialog()
    {
        var dlg = new AddAccountDialog { Owner = this };
        return dlg.ShowDialog() == true ? dlg.CreatedAccount : null;
    }

    private RobloxAccount? OpenUpdateCookieDialog(string? username)
    {
        var dlg = new AddAccountDialog(username) { Owner = this };
        return dlg.ShowDialog() == true ? dlg.CreatedAccount : null;
    }

    private async Task SyncCompanionHudRuntimeAsync(bool enabled)
    {
        if (_services?.Hud == null) return;
        try
        {
            if (enabled)
            {
                await _services.Hud.StartAsync().ConfigureAwait(true);
                (Application.Current as App)?.RefreshCompanionHudNow();
            }
            else
            {
                await _services.Hud.StopAsync().ConfigureAwait(true);
                (Application.Current as App)?.HideCompanionHud();
            }
        }
        catch (Exception ex)
        {
            Logger.WarnStatic("MainWindow.SyncCompanionHud", ex.Message);
        }
    }

    private void ToggleBackgroundPrefetch(bool enabled)
    {
        var prefetch = _services?.BackgroundPrefetchService;
        if (prefetch == null) return;
        try
        {
            if (enabled)
            {
                prefetch.StartIdlePrefetch(
                    TimeSpan.FromSeconds(15),
                    isLaunchActive: () => _services?.GlobalSettingsGuard?.IsLaunchInProgress == true);
            }
            else
            {
                prefetch.StopIdlePrefetch();
            }
        }
        catch (Exception ex)
        {
            Logger.WarnStatic("MainWindow.TogglePrefetch", ex.Message);
        }
    }

    private void UpdateDeveloperModeRuntime(bool enabled)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                _ = Dispatcher.BeginInvoke(() => UpdateDeveloperModeRuntime(enabled));
            }
            return;
        }

        if (!_webViewReady || UiWebView.CoreWebView2 == null) return;
        try
        {
            UiWebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = enabled;
            UiWebView.CoreWebView2.Settings.AreDevToolsEnabled = enabled;
        }
        catch { }
    }

    private void OpenAppUpdateDialog(AppUpdateInfo info)
    {
        var updateService = _services?.AppUpdateService ?? ViewModel.AppUpdateService;
        Dispatcher.BeginInvoke(() =>
        {
            var dlg = new UpdateAvailableDialog(info, updateService) { Owner = this };
            dlg.ShowDialog();
            if (!string.IsNullOrWhiteSpace(dlg.SkippedVersion))
            {
                _stateManager.Prop.SkippedAppVersion = dlg.SkippedVersion;
                _stateManager.Save();
            }
            if (dlg.UpdateInstalledNeedsRestart)
            {
                ForceClose();
                Application.Current?.Shutdown(0);
            }
        });
    }

    private void DownloadWebView2_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(WebView2DownloadUrl) { UseShellExecute = true });
        }
        catch { }
    }

    public void ForceClose()
    {
        _allowRealClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        PersistWindowBounds();
        if (_stateManager != null)
        {
            try
            {
                ViewModel.AccountManagement.PersistLastTargetState();
                _stateManager.Save();
            }
            catch (Exception ex)
            {
                Logger.ExceptionStatic("MainWindow.PersistState", ex);
            }
        }

        if (!_allowRealClose && _trayWrapper != null && ViewModel.WindowIntegrations.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            SuspendWebViewForTray();
            _trayWrapper.MinimizeToTray();
            if (!_shownTrayBalloon)
            {
                _shownTrayBalloon = true;
                _trayWrapper.ShowBalloonNotification(
                    LocalizationService.Instance.GetString("Str_Tray_MinimizedTitle"),
                    LocalizationService.Instance.GetString("Str_Tray_MinimizedMessage"));
            }
            return;
        }

        ViewModel.AccountManagement.CancelActiveLaunch();
        base.OnClosing(e);
    }

    private void RestoreWindowBounds()
    {
        var clamped = MainWindowViewModel.ClampWindowBounds(
            _stateManager.Prop.SettingsWindow,
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);

        Width = Math.Max(680, clamped.Width);
        Height = Math.Max(500, clamped.Height);
        Left = clamped.Left;
        Top = clamped.Top;
    }

    private void PersistWindowBounds()
    {
        if (_stateManager == null) return;

        if (WindowState == System.Windows.WindowState.Normal)
        {
            _stateManager.Prop.SettingsWindow = new Core.Models.WindowState
            {
                Width = Width,
                Height = Height,
                Left = Left,
                Top = Top
            };
        }
        else if (!RestoreBounds.IsEmpty &&
                 double.IsFinite(RestoreBounds.Width) && RestoreBounds.Width >= 680 &&
                 double.IsFinite(RestoreBounds.Height) && RestoreBounds.Height >= 500)
        {
            _stateManager.Prop.SettingsWindow = new Core.Models.WindowState
            {
                Width = RestoreBounds.Width,
                Height = RestoreBounds.Height,
                Left = RestoreBounds.Left,
                Top = RestoreBounds.Top
            };
        }
    }
}
