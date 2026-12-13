using System.Collections.ObjectModel;
using System.Windows;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.Core.Launch;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Integrations.Window;
using BaBaBooeyStrap.MultiInstance.Abstractions;

namespace BaBaBooeyStrap.App.ViewModels.Accounts;

public sealed class MultiInstanceMonitorViewModel : ViewModelBase, IDisposable
{
    private const string HexSuccess = "#FF10B981";
    private const string HexWarning = "#FFF59E0B";
    private const string HexDanger = "#FFEF4444";
    private const string HexMuted = "#FF9CA3AF";

    private readonly Settings _settings;
    private readonly IMultiInstanceController? _multiInstanceController;
    private readonly IProcessSupervisor? _processSupervisor;
    private readonly WindowSwitcherCoordinator? _switcherCoordinator;
    private readonly Action<string, object?[]> _setLocalizedStatus;
    private readonly Action<string> _appendActivityLog;
    private readonly Action<IReadOnlyList<RunningRobloxInstance>>? _onInstancesUpdated;
    private readonly EventHandler<IReadOnlyList<RunningRobloxInstance>>? _instancesChangedHandler;

    private string _multiInstanceStatusText = LocalizationService.Instance.Format(
        "Str_Accounts_MultiInstanceStatusFormat",
        LocalizationService.Instance.GetString("Str_Common_Unknown"));
    private string _runningPidsText = LocalizationService.Instance.Format("Str_Accounts_RunningClientsSimpleFormat", 0);
    private string _runningPidsToolTip = string.Empty;
    private bool _ownsMutex;
    private bool _waitingForMutex;
    private string _mutexBadgeText = string.Empty;
    private string _mutexToolTip = string.Empty;
    private string _mutexIndicatorHex = HexMuted;
    private bool _isProtocolRegistered;
    private string _protocolStatusText = string.Empty;
    private string _protocolToolTip = string.Empty;
    private string _protocolIndicatorHex = HexMuted;
    private string? _lastLoggedMutexState;
    private string? _lastLoggedMutexError;
    private int _disposed;

    public MultiInstanceMonitorViewModel(
        Settings settings,
        IMultiInstanceController? multiInstanceController,
        IProcessSupervisor? processSupervisor,
        WindowSwitcherCoordinator? switcherCoordinator,
        Action<string, object?[]> setLocalizedStatus,
        Action<string> appendActivityLog,
        Action<IReadOnlyList<RunningRobloxInstance>>? onInstancesUpdated = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _multiInstanceController = multiInstanceController;
        _processSupervisor = processSupervisor;
        _switcherCoordinator = switcherCoordinator;
        _setLocalizedStatus = setLocalizedStatus ?? throw new ArgumentNullException(nameof(setLocalizedStatus));
        _appendActivityLog = appendActivityLog ?? throw new ArgumentNullException(nameof(appendActivityLog));
        _onInstancesUpdated = onInstancesUpdated;

        if (_switcherCoordinator != null)
        {
            _instancesChangedHandler = (_, instances) => UpdateRunningInstancesOnDispatcher(instances);
            _switcherCoordinator.InstancesChanged += _instancesChangedHandler;
        }
    }

    public WindowSwitcherCoordinator? SwitcherCoordinator => _switcherCoordinator;
    public ObservableCollection<RunningRobloxInstance> RunningInstances { get; } = new();
    public bool HasRunningInstances => RunningInstances.Count > 0;
    public IReadOnlyList<MonitorInfo> AvailableMonitors => _switcherCoordinator?.GetMonitors() ?? Array.Empty<MonitorInfo>();
    public bool HasMultipleMonitors => AvailableMonitors.Count > 1;

    public bool MultiInstanceEnabled
    {
        get => _settings.MultiInstanceEnabled;
        set
        {
            if (_settings.MultiInstanceEnabled != value)
            {
                _settings.MultiInstanceEnabled = value;
                OnPropertyChanged();
                ApplyMultiInstanceSetting();
            }
        }
    }

    public int MultiInstanceLaunchDelayMs
    {
        get => _settings.MultiInstanceLaunchDelayMs;
        set
        {
            int clamped = Math.Max(500, value);
            if (_settings.MultiInstanceLaunchDelayMs != clamped)
            {
                _settings.MultiInstanceLaunchDelayMs = clamped;
                OnPropertyChanged();
            }
        }
    }

    public string MultiInstanceStatusText
    {
        get => _multiInstanceStatusText;
        private set => SetProperty(ref _multiInstanceStatusText, value);
    }

    public string RunningPidsText
    {
        get => _runningPidsText;
        private set => SetProperty(ref _runningPidsText, value);
    }

    public bool OwnsMutex
    {
        get => _ownsMutex;
        private set => SetProperty(ref _ownsMutex, value);
    }

    public bool WaitingForMutex
    {
        get => _waitingForMutex;
        private set => SetProperty(ref _waitingForMutex, value);
    }

    public string MutexBadgeText
    {
        get => _mutexBadgeText;
        private set => SetProperty(ref _mutexBadgeText, value);
    }

    public string MutexToolTip
    {
        get => _mutexToolTip;
        private set => SetProperty(ref _mutexToolTip, value);
    }

    public string MutexIndicatorHex
    {
        get => _mutexIndicatorHex;
        private set => SetProperty(ref _mutexIndicatorHex, value);
    }

    public string RunningPidsToolTip
    {
        get => _runningPidsToolTip;
        private set => SetProperty(ref _runningPidsToolTip, value);
    }

    public bool IsProtocolRegistered
    {
        get => _isProtocolRegistered;
        private set => SetProperty(ref _isProtocolRegistered, value);
    }

    public string ProtocolStatusText
    {
        get => _protocolStatusText;
        private set => SetProperty(ref _protocolStatusText, value);
    }

    public string ProtocolToolTip
    {
        get => _protocolToolTip;
        private set => SetProperty(ref _protocolToolTip, value);
    }

    public string ProtocolIndicatorHex
    {
        get => _protocolIndicatorHex;
        private set => SetProperty(ref _protocolIndicatorHex, value);
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        (bool registered, string? protocolError) = await Task.Run(() =>
        {
            try
            {
                return (RobloxLauncher.IsRobloxProtocolRegistered(), (string?)null);
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }, ct).ConfigureAwait(true);

        ApplyProtocolStatus(registered, protocolError);
        RefreshMultiInstanceStatus();

        if (_switcherCoordinator != null)
        {
            var instances = await Task.Run(() =>
            {
                _switcherCoordinator.Tracker.RefreshNow();
                return _switcherCoordinator.GetRunningInstances();
            }, ct).ConfigureAwait(true);

            UpdateRunningInstancesOnDispatcher(instances);
        }
    }

    public void RefreshLocalizedProperties()
    {
        RefreshProtocolStatus();
        RefreshMultiInstanceStatus();
    }

    public void RefreshProtocolStatus()
    {
        try
        {
            bool registered = RobloxLauncher.IsRobloxProtocolRegistered();
            ApplyProtocolStatus(registered, null);
        }
        catch (Exception ex)
        {
            ApplyProtocolStatus(false, ex.Message);
        }
    }

    private void ApplyProtocolStatus(bool registered, string? errorMessage)
    {
        if (errorMessage != null)
        {
            IsProtocolRegistered = false;
            ProtocolIndicatorHex = HexWarning;
            ProtocolStatusText = LocalizationService.Instance.GetString("Str_Accounts_ProtocolUnknown");
            ProtocolToolTip = errorMessage;
            return;
        }

        IsProtocolRegistered = registered;
        ProtocolIndicatorHex = registered ? HexSuccess : HexDanger;
        ProtocolStatusText = LocalizationService.Instance.GetString(
            registered ? "Str_Accounts_ProtocolRegistered" : "Str_Accounts_ProtocolMissing");
        ProtocolToolTip = LocalizationService.Instance.GetString(
            registered ? "Str_Accounts_ProtocolRegisteredTip" : "Str_Accounts_ProtocolMissingTip");
    }

    public void RefreshMultiInstanceStatus()
    {
        if (_multiInstanceController != null)
        {
            var status = _multiInstanceController.GetStatus();
            OwnsMutex = status.OwnsMutex;
            WaitingForMutex = status.WaitingForMutex;

            string mutexLabel = status.OwnsMutex
                ? LocalizationService.Instance.GetString("Str_Accounts_MutexHeldActive")
                : (status.WaitingForMutex
                    ? LocalizationService.Instance.GetString("Str_Accounts_MutexBlocked")
                    : (status.Enabled
                        ? LocalizationService.Instance.GetString("Str_Accounts_MutexNotAcquired")
                        : LocalizationService.Instance.GetString("Str_Common_Disabled")));
            MultiInstanceStatusText = LocalizationService.Instance.Format("Str_Accounts_MultiInstanceStatusFormat", mutexLabel);
            RunningPidsText = LocalizationService.Instance.Format("Str_Accounts_RunningClientsFormat", status.RunningRobloxPids.Count);
            RunningPidsToolTip = status.RunningRobloxPids.Count > 0
                ? LocalizationService.Instance.Format("Str_Accounts_RunningPidsTipFormat", string.Join(", ", status.RunningRobloxPids))
                : LocalizationService.Instance.GetString("Str_Accounts_NoRunningPidsTip");

            string badgeLabel;
            string badgeHex;
            if (!status.Enabled)
            {
                badgeLabel = LocalizationService.Instance.GetString("Str_Accounts_MutexLabelDisabled");
                badgeHex = HexMuted;
            }
            else if (status.OwnsMutex)
            {
                badgeLabel = LocalizationService.Instance.GetString("Str_Accounts_MutexLabelHeld");
                badgeHex = HexSuccess;
            }
            else if (status.WaitingForMutex)
            {
                badgeLabel = LocalizationService.Instance.GetString("Str_Accounts_MutexLabelWaiting");
                badgeHex = HexWarning;
            }
            else
            {
                badgeLabel = LocalizationService.Instance.GetString("Str_Accounts_MutexLabelEnabled");
                badgeHex = HexWarning;
            }

            MutexBadgeText = badgeLabel;
            MutexIndicatorHex = badgeHex;
            MutexToolTip = string.IsNullOrWhiteSpace(status.LastError)
                ? badgeLabel
                : LocalizationService.Instance.Format("Str_Accounts_MutexLabelErrorFormat", badgeLabel, status.LastError);

            bool stateChanged = !string.Equals(_lastLoggedMutexState, badgeLabel, StringComparison.Ordinal);
            if (stateChanged)
            {
                if (_lastLoggedMutexState is not null)
                {
                    _appendActivityLog(FormatMultiInstanceStatusLog(
                        LocalizationService.Instance.Format("Str_Accounts_LogMutexChangedFormat", badgeLabel),
                        status));
                }

                _lastLoggedMutexState = badgeLabel;
            }

            if (!string.IsNullOrWhiteSpace(status.LastError) &&
                !string.Equals(_lastLoggedMutexError, status.LastError, StringComparison.Ordinal))
            {
                if (!stateChanged)
                {
                    _appendActivityLog(LocalizationService.Instance.Format("Str_Accounts_LogMutexErrorFormat", status.LastError));
                }
            }

            _lastLoggedMutexError = status.LastError;
        }
        else
        {
            var pids = _processSupervisor?.GetRunningRobloxPids() ?? Array.Empty<int>();
            OwnsMutex = false;
            WaitingForMutex = false;
            string stateLabel = LocalizationService.Instance.GetString(_settings.MultiInstanceEnabled ? "Str_Common_Enabled" : "Str_Common_Disabled");
            MultiInstanceStatusText = LocalizationService.Instance.Format("Str_Accounts_MultiInstanceStatusFormat", stateLabel);
            RunningPidsText = LocalizationService.Instance.Format("Str_Accounts_RunningClientsFormat", pids.Count);
            RunningPidsToolTip = pids.Count > 0
                ? LocalizationService.Instance.Format("Str_Accounts_RunningPidsTipFormat", string.Join(", ", pids))
                : LocalizationService.Instance.GetString("Str_Accounts_NoRunningPidsTip");
            MutexBadgeText = stateLabel;
            MutexIndicatorHex = _settings.MultiInstanceEnabled ? HexWarning : HexMuted;
            MutexToolTip = stateLabel;
        }
    }

    private void ApplyMultiInstanceSetting()
    {
        if (_multiInstanceController == null) return;
        if (_settings.MultiInstanceEnabled)
        {
            var status = _multiInstanceController.Enable();
            _lastLoggedMutexError = status.LastError;
            _appendActivityLog(FormatMultiInstanceStatusLog(
                LocalizationService.Instance.GetString("Str_Accounts_LogMutexEnabledPrefix"),
                status));
        }
        else
        {
            _multiInstanceController.Disable();
            _appendActivityLog(LocalizationService.Instance.GetString("Str_Accounts_LogMutexDisabled"));
        }

        RefreshMultiInstanceStatus();
    }

    private static string FormatMultiInstanceStatusLog(string prefix, MultiInstanceStatus status)
    {
        string pidsText = status.RunningRobloxPids.Count > 0
            ? string.Join(", ", status.RunningRobloxPids)
            : LocalizationService.Instance.GetString("Str_Common_None");
        string errorPart = string.IsNullOrWhiteSpace(status.LastError)
            ? string.Empty
            : LocalizationService.Instance.Format("Str_Accounts_LogLastErrorPartFormat", status.LastError);
        return LocalizationService.Instance.Format(
            "Str_Accounts_LogEnabledFormat",
            prefix,
            status.OwnsMutex,
            status.WaitingForMutex,
            pidsText,
            errorPart);
    }

    public void RefreshRunningInstances()
    {
        if (_switcherCoordinator == null) return;
        _switcherCoordinator.Tracker.RefreshNow();
        UpdateRunningInstancesOnDispatcher(_switcherCoordinator.GetRunningInstances());
    }

    public void ShowQuickSwitcher() => _switcherCoordinator?.ShowQuickSwitcher();
    public void ToggleFloatingBar() => _switcherCoordinator?.ToggleFloatingBar();
    public void FocusRunningInstance(int pid) => _switcherCoordinator?.FocusProcess(pid);
    public void MoveRunningInstanceToMonitor(int pid, string deviceName) => _switcherCoordinator?.MoveProcessToMonitor(pid, deviceName);
    public void MoveRunningInstanceToNextMonitor(int pid) => _switcherCoordinator?.MoveProcessToNextMonitor(pid);
    public void ToggleMinimizeRunningInstance(int pid) => _switcherCoordinator?.ToggleMinimizeProcess(pid);
    public void CloseRunningInstance(int pid) => _switcherCoordinator?.CloseProcess(pid);
    public void MinimizeAllRunningInstances() => _switcherCoordinator?.MinimizeAll();

    public void TileRunningWindows(WindowTilingMode? mode = null, string? monitorDevice = null)
    {
        if (_switcherCoordinator == null) return;
        int count = _switcherCoordinator.TileInstances(mode, monitorDevice);
        _setLocalizedStatus("Str_Accounts_StatusTiledFormat", [count]);
    }

    private void UpdateRunningInstancesOnDispatcher(IReadOnlyList<RunningRobloxInstance> instances)
    {
        void Apply()
        {
            RunningInstances.Clear();
            foreach (var inst in instances)
            {
                RunningInstances.Add(inst);
            }
            _onInstancesUpdated?.Invoke(instances);
            OnPropertyChanged(nameof(HasRunningInstances));
            OnPropertyChanged(nameof(AvailableMonitors));
            OnPropertyChanged(nameof(HasMultipleMonitors));
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(Apply);
        }
        else
        {
            Apply();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_switcherCoordinator != null && _instancesChangedHandler != null)
        {
            _switcherCoordinator.InstancesChanged -= _instancesChangedHandler;
        }
    }
}
