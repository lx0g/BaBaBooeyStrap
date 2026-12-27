using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.Bootstrapper.Deployment;
using BaBaBooeyStrap.Bootstrapper.Deployment.Abstractions;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Networking;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;

namespace BaBaBooeyStrap.App.ViewModels.Sections;

public sealed class LaunchSettingsViewModel : ViewModelBase
{
    private readonly Settings _settings;
    private readonly IPaths _paths;
    private readonly IGlobalSettingsManager _globalSettingsManager;
    private readonly IJsonManager<State>? _stateManager;
    private readonly IJsonManager<RobloxState>? _robloxStateManager;
    private readonly InstallerService _installerService;
    private readonly IGlobalSettingsGuard? _globalSettingsGuard;
    private ICdnMirrorSelector? _mirrorSelector;
    private readonly ILogger _logger;
    private readonly Action<string, object?[]> _setLocalizedStatus;

    private string _cdnTestResult = LocalizationService.Instance.GetString("Str_Common_NotTestedYet");
    private string _cdnTestResultKey = "Str_Common_NotTestedYet";
    private object?[] _cdnTestResultArgs = Array.Empty<object?>();
    private string _appUpdateStatusText = string.Empty;
    private string? _appUpdateStatusKey;
    private object?[] _appUpdateStatusArgs = Array.Empty<object?>();
    private bool _isCheckingAppUpdate;
    private bool _forceReinstall;
    private bool _isTestingCdn;
    private bool _hasUnsavedGlobalSettings;
    private bool _isReloadingGlobalSettings;

    public LaunchSettingsViewModel(
        Settings settings,
        IPaths paths,
        IGlobalSettingsManager globalSettingsManager,
        IJsonManager<State>? stateManager,
        IJsonManager<RobloxState>? robloxStateManager,
        InstallerService installerService,
        Action<string, object?[]> setLocalizedStatus,
        IGlobalSettingsGuard? globalSettingsGuard = null,
        ICdnMirrorSelector? mirrorSelector = null,
        ILogger? logger = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _globalSettingsManager = globalSettingsManager ?? throw new ArgumentNullException(nameof(globalSettingsManager));
        _stateManager = stateManager;
        _robloxStateManager = robloxStateManager;
        _installerService = installerService ?? throw new ArgumentNullException(nameof(installerService));
        _setLocalizedStatus = setLocalizedStatus ?? throw new ArgumentNullException(nameof(setLocalizedStatus));
        _globalSettingsGuard = globalSettingsGuard;
        _mirrorSelector = mirrorSelector;
        _logger = logger ?? Logger.Current;

        if (_stateManager != null)
        {
            _forceReinstall = _stateManager.Prop.ForceReinstall;
        }

        if (_settings.DeveloperMode)
        {
            _logger.MinLevel = LogLevel.Debug;
            RefreshLiveLogs();
        }

        LoadGlobalSettingsSafe();
    }

    // --- Launcher Behaviour ---
    public bool CheckForUpdates { get => _settings.CheckForUpdates; set => SetModelProperty(_settings.CheckForUpdates, value, v => _settings.CheckForUpdates = v); }
    public bool CheckForAppUpdates
    {
        get => _settings.CheckForAppUpdates;
        set
        {
            if (SetModelProperty(_settings.CheckForAppUpdates, value, v => _settings.CheckForAppUpdates = v))
            {
                OnPropertyChanged(nameof(CheckAppUpdates));
            }
        }
    }
    public bool CheckAppUpdates
    {
        get => CheckForAppUpdates;
        set => CheckForAppUpdates = value;
    }
    public bool ShowLauncherTrayIcon { get => _settings.ShowLauncherTrayIcon; set => SetModelProperty(_settings.ShowLauncherTrayIcon, value, v => _settings.ShowLauncherTrayIcon = v); }
    public bool RunOnStartup
    {
        get => _settings.RunOnStartup;
        set => SetModelProperty(_settings.RunOnStartup, value, v => _settings.RunOnStartup = v);
    }
    public bool BackgroundUpdatesEnabled { get => _settings.BackgroundUpdatesEnabled; set => SetModelProperty(_settings.BackgroundUpdatesEnabled, value, v => _settings.BackgroundUpdatesEnabled = v); }
    public bool ConfirmLaunches { get => _settings.ConfirmLaunches; set => SetModelProperty(_settings.ConfirmLaunches, value, v => _settings.ConfirmLaunches = v); }
    public bool WPFSoftwareRender { get => _settings.WPFSoftwareRender; set => SetModelProperty(_settings.WPFSoftwareRender, value, v => _settings.WPFSoftwareRender = v); }
    public bool DeveloperMode
    {
        get => _settings.DeveloperMode;
        set
        {
            if (SetModelProperty(_settings.DeveloperMode, value, v => _settings.DeveloperMode = v))
            {
                _logger.MinLevel = value ? LogLevel.Debug : LogLevel.Info;
                if (value)
                {
                    RefreshLiveLogs();
                }
            }
        }
    }
    public bool DebugDisableVersionPackageCleanup { get => _settings.DebugDisableVersionPackageCleanup; set => SetModelProperty(_settings.DebugDisableVersionPackageCleanup, value, v => _settings.DebugDisableVersionPackageCleanup = v); }

    public ObservableCollection<string> LiveLogEntries { get; } = new();
    public string LiveLogText => string.Join(Environment.NewLine, LiveLogEntries);

    public void RefreshLiveLogs()
    {
        LiveLogEntries.Clear();
        foreach (string line in _logger.History)
        {
            LiveLogEntries.Add(line);
        }
        OnPropertyChanged(nameof(LiveLogText));
    }

    public void ClearLiveLogs()
    {
        LiveLogEntries.Clear();
        OnPropertyChanged(nameof(LiveLogText));
    }

    // --- Channel & CDN ---
    public IReadOnlyList<ChannelChangeMode> AvailableChannelChangeModes { get; } = [ChannelChangeMode.Ignore, ChannelChangeMode.Prompt, ChannelChangeMode.ForceSwitch];
    public IReadOnlyList<string> GlobalMirrors => CdnMirrorSelectorDefaults.GlobalMirrors;

    public string Channel { get => _settings.Channel; set => SetModelProperty(_settings.Channel, value, v => _settings.Channel = v); }
    public ChannelChangeMode SelectedChannelChangeMode { get => _settings.ChannelChangeMode; set => SetModelProperty(_settings.ChannelChangeMode, value, v => _settings.ChannelChangeMode = v); }
    public string RobloxDomain { get => _settings.RobloxDomain; set => SetModelProperty(_settings.RobloxDomain, value, v => _settings.RobloxDomain = v); }
    public string Locale
    {
        get => _settings.Locale;
        set
        {
            if (SetModelProperty(_settings.Locale, value, v => _settings.Locale = v))
            {
                OnPropertyChanged(nameof(EffectiveRobloxLocalePreview));
            }
        }
    }
    public bool ForceRobloxLanguage
    {
        get => _settings.ForceRobloxLanguage;
        set
        {
            if (SetModelProperty(_settings.ForceRobloxLanguage, value, v => _settings.ForceRobloxLanguage = v))
            {
                OnPropertyChanged(nameof(EffectiveRobloxLocalePreview));
            }
        }
    }
    public string EffectiveRobloxLocalePreview => RobloxLocaleResolver.ResolveEffectiveLocale(_settings) ?? "auto";

    public bool ForceReinstall
    {
        get => _forceReinstall;
        set
        {
            if (SetProperty(ref _forceReinstall, value) && _stateManager != null)
            {
                _stateManager.Prop.ForceReinstall = value;
            }
        }
    }

    public string InstalledPlayerVersion =>
        _robloxStateManager?.Prop.Player.VersionGuid is { Length: > 0 } guid
            ? $"{guid} ({_robloxStateManager.Prop.Player.Version})"
            : LocalizationService.Instance.GetString("Str_Common_NotInstalledYet");

    public string CdnTestResult
    {
        get => _cdnTestResult;
        private set => SetProperty(ref _cdnTestResult, value);
    }

    public bool IsTestingCdn
    {
        get => _isTestingCdn;
        private set
        {
            if (SetProperty(ref _isTestingCdn, value))
            {
                OnPropertyChanged(nameof(IsNotTestingCdn));
            }
        }
    }

    public bool IsNotTestingCdn => !IsTestingCdn;

    public bool HasUnsavedGlobalSettings
    {
        get => _hasUnsavedGlobalSettings;
        private set => SetProperty(ref _hasUnsavedGlobalSettings, value);
    }

    internal bool IsReloadingGlobalSettings => _isReloadingGlobalSettings;

    // --- Global Settings ---
    public int FramerateCap
    {
        get => _globalSettingsManager.FramerateCap;
        set
        {
            if (_globalSettingsManager.FramerateCap != value)
            {
                _globalSettingsManager.FramerateCap = value;
                OnPropertyChanged();
                if (!_isReloadingGlobalSettings) HasUnsavedGlobalSettings = true;
            }
        }
    }

    public bool ReadOnlyLocked
    {
        get => _globalSettingsManager.ReadOnlyLocked;
        set
        {
            if (_globalSettingsManager.ReadOnlyLocked != value)
            {
                _globalSettingsManager.ReadOnlyLocked = value;
                OnPropertyChanged();
                if (!_isReloadingGlobalSettings) HasUnsavedGlobalSettings = true;
            }
        }
    }

    public float MouseSensitivity
    {
        get => _globalSettingsManager.MouseSensitivity;
        set
        {
            if (Math.Abs(_globalSettingsManager.MouseSensitivity - value) > 0.0001f)
            {
                _globalSettingsManager.MouseSensitivity = value;
                OnPropertyChanged();
                if (!_isReloadingGlobalSettings) HasUnsavedGlobalSettings = true;
            }
        }
    }

    public int SavedQualityLevel
    {
        get => _globalSettingsManager.SavedQualityLevel;
        set
        {
            if (_globalSettingsManager.SavedQualityLevel != value)
            {
                _globalSettingsManager.SavedQualityLevel = value;
                OnPropertyChanged();
                if (!_isReloadingGlobalSettings) HasUnsavedGlobalSettings = true;
            }
        }
    }

    public bool VREnabled
    {
        get => _globalSettingsManager.VREnabled;
        set
        {
            if (_globalSettingsManager.VREnabled != value)
            {
                _globalSettingsManager.VREnabled = value;
                OnPropertyChanged();
                if (!_isReloadingGlobalSettings) HasUnsavedGlobalSettings = true;
            }
        }
    }

    public float PreferredTransparency
    {
        get => _globalSettingsManager.PreferredTransparency;
        set
        {
            if (Math.Abs(_globalSettingsManager.PreferredTransparency - value) > 0.0001f)
            {
                _globalSettingsManager.PreferredTransparency = value;
                OnPropertyChanged();
                if (!_isReloadingGlobalSettings) HasUnsavedGlobalSettings = true;
            }
        }
    }

    public bool ReducedMotion
    {
        get => _globalSettingsManager.ReducedMotion;
        set
        {
            if (_globalSettingsManager.ReducedMotion != value)
            {
                _globalSettingsManager.ReducedMotion = value;
                OnPropertyChanged();
                if (!_isReloadingGlobalSettings) HasUnsavedGlobalSettings = true;
            }
        }
    }

    public int PreferredTextSize
    {
        get => _globalSettingsManager.PreferredTextSize;
        set
        {
            if (_globalSettingsManager.PreferredTextSize != value)
            {
                _globalSettingsManager.PreferredTextSize = value;
                OnPropertyChanged();
                if (!_isReloadingGlobalSettings) HasUnsavedGlobalSettings = true;
            }
        }
    }

    // --- Shortcuts & Paths ---
    public string BasePath => _paths.Base;
    public string VersionsPath => _paths.Versions;
    public string LogsPath => _paths.Logs;

    // --- About ---
    public string AppVersion => typeof(MainWindowViewModel).Assembly.GetName().Version?.ToString()
        ?? Assembly.GetEntryAssembly()?.GetName().Version?.ToString()
        ?? "2.1.10.0";

    public string RuntimeInfo => $".NET {Environment.Version} | {(Environment.Is64BitProcess ? "win-x64" : "win-x86")} | {Environment.OSVersion}";

    public string AppUpdateStatusText
    {
        get => _appUpdateStatusText;
        private set => SetProperty(ref _appUpdateStatusText, value);
    }

    public bool IsCheckingAppUpdate
    {
        get => _isCheckingAppUpdate;
        set
        {
            if (SetProperty(ref _isCheckingAppUpdate, value))
            {
                OnPropertyChanged(nameof(IsNotCheckingAppUpdate));
            }
        }
    }

    public bool IsNotCheckingAppUpdate => !IsCheckingAppUpdate;

    public void SetAppUpdateStatus(string key, params object?[] args)
    {
        _appUpdateStatusKey = key;
        _appUpdateStatusArgs = args ?? Array.Empty<object?>();
        AppUpdateStatusText = LocalizedFormatHelper.Format(_appUpdateStatusKey, _appUpdateStatusArgs);
    }

    public void ResetChannelDefaults()
    {
        Channel = "production";
        SelectedChannelChangeMode = ChannelChangeMode.ForceSwitch;
        RobloxDomain = "roblox.com";
        Locale = "nil";
        ForceRobloxLanguage = false;
        _setLocalizedStatus("Str_Channel_StatusResetDefaults", Array.Empty<object?>());
    }

    public void SyncRunOnStartupRegistry()
    {
        string exe = File.Exists(_paths.Application) ? _paths.Application : _paths.Process;
        WindowsRegistry.SetAppStartup(exe, _settings.RunOnStartup);
    }

    public void RefreshFromSettings()
    {
        OnPropertyChanged(nameof(CheckForUpdates));
        OnPropertyChanged(nameof(CheckForAppUpdates));
        OnPropertyChanged(nameof(CheckAppUpdates));
        OnPropertyChanged(nameof(ShowLauncherTrayIcon));
        OnPropertyChanged(nameof(RunOnStartup));
        OnPropertyChanged(nameof(BackgroundUpdatesEnabled));
        OnPropertyChanged(nameof(ConfirmLaunches));
        OnPropertyChanged(nameof(WPFSoftwareRender));
        OnPropertyChanged(nameof(DeveloperMode));
        OnPropertyChanged(nameof(DebugDisableVersionPackageCleanup));
        OnPropertyChanged(nameof(Channel));
        OnPropertyChanged(nameof(SelectedChannelChangeMode));
        OnPropertyChanged(nameof(RobloxDomain));
        OnPropertyChanged(nameof(Locale));
        OnPropertyChanged(nameof(ForceRobloxLanguage));
        OnPropertyChanged(nameof(EffectiveRobloxLocalePreview));
        _logger.MinLevel = _settings.DeveloperMode ? LogLevel.Debug : LogLevel.Info;
        if (_settings.DeveloperMode)
        {
            RefreshLiveLogs();
        }
    }

    public async Task TestFastestCdnMirrorAsync()
    {
        if (IsTestingCdn) return;

        IsTestingCdn = true;
        _cdnTestResultKey = "Str_Channel_TestingMirrors";
        _cdnTestResultArgs = Array.Empty<object?>();
        CdnTestResult = LocalizedFormatHelper.Format(_cdnTestResultKey, _cdnTestResultArgs);
        try
        {
            var selector = _mirrorSelector ??= new CdnMirrorSelector(AppHttpClientFactory.Shared);
            var sw = Stopwatch.StartNew();
            string optimal = selector is CdnMirrorSelector concreteSelector
                ? await concreteSelector.ResolveOptimalCdnUrlAsync(forceRefresh: true)
                : (await selector.ResolveOrderedCdnUrlsAsync(forceRefresh: true)).FirstOrDefault()
                  ?? await selector.ResolveOptimalCdnUrlAsync();
            sw.Stop();
            _cdnTestResultKey = "Str_Channel_MirrorOptimalFormat";
            _cdnTestResultArgs = [optimal, sw.ElapsedMilliseconds];
            CdnTestResult = LocalizedFormatHelper.Format(_cdnTestResultKey, _cdnTestResultArgs);
        }
        catch (Exception ex)
        {
            _cdnTestResultKey = "Str_Channel_MirrorFailedFormat";
            _cdnTestResultArgs = [ex.Message];
            CdnTestResult = LocalizedFormatHelper.Format(_cdnTestResultKey, _cdnTestResultArgs);
        }
        finally
        {
            IsTestingCdn = false;
        }
    }

    public void LoadGlobalSettingsSafe()
    {
        _isReloadingGlobalSettings = true;
        try
        {
            _globalSettingsManager.Load();
            OnPropertyChanged(nameof(FramerateCap));
            OnPropertyChanged(nameof(ReadOnlyLocked));
            OnPropertyChanged(nameof(MouseSensitivity));
            OnPropertyChanged(nameof(SavedQualityLevel));
            OnPropertyChanged(nameof(VREnabled));
            OnPropertyChanged(nameof(PreferredTransparency));
            OnPropertyChanged(nameof(ReducedMotion));
            OnPropertyChanged(nameof(PreferredTextSize));
            HasUnsavedGlobalSettings = false;
        }
        catch { }
        finally
        {
            _isReloadingGlobalSettings = false;
        }
    }

    public void SaveGlobalSettings()
    {
        _globalSettingsManager.Save();
        _globalSettingsGuard?.UpdateOriginalContentFromCurrentFile();
        HasUnsavedGlobalSettings = false;
        _setLocalizedStatus("Str_GlobalSettings_StatusSaved", Array.Empty<object?>());
    }

    public void CreateDesktopShortcut()
    {
        _installerService.CreateDesktopShortcut();
        _setLocalizedStatus("Str_Shortcuts_StatusDesktopCreated", Array.Empty<object?>());
    }

    public void CreateStartMenuShortcuts()
    {
        _installerService.CreateStartMenuShortcuts();
        _setLocalizedStatus("Str_Shortcuts_StatusStartMenuCreated", Array.Empty<object?>());
    }

    public void RegisterPlayerProtocols()
    {
        _installerService.RegisterPlayerProtocols();
        _setLocalizedStatus("Str_Shortcuts_StatusPlayerRegistered", Array.Empty<object?>());
    }

    public void RegisterStudioProtocols()
    {
        _installerService.RegisterStudioProtocols();
        _setLocalizedStatus("Str_Shortcuts_StatusStudioRegistered", Array.Empty<object?>());
    }

    public void UnregisterAllProtocols()
    {
        WindowsRegistry.UnregisterAll();
        _setLocalizedStatus("Str_Shortcuts_StatusUnregistered", Array.Empty<object?>());
    }

    public void RemoveRobloxStartup()
    {
        WindowsRegistry.RemoveRobloxStartupEntry();
        _setLocalizedStatus("Str_Shortcuts_StatusStartupRemoved", Array.Empty<object?>());
    }

    public void RefreshLocalizedProperties()
    {
        CdnTestResult = LocalizedFormatHelper.Format(_cdnTestResultKey, _cdnTestResultArgs);
        if (!string.IsNullOrEmpty(_appUpdateStatusKey))
        {
            AppUpdateStatusText = LocalizedFormatHelper.Format(_appUpdateStatusKey, _appUpdateStatusArgs);
        }
        OnPropertyChanged(nameof(InstalledPlayerVersion));
        OnPropertyChanged(nameof(EffectiveRobloxLocalePreview));
    }
}
