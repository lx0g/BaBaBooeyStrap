using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.App.ViewModels.Accounts;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Launch;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Window;
using BaBaBooeyStrap.MultiInstance;
using BaBaBooeyStrap.MultiInstance.Abstractions;

namespace BaBaBooeyStrap.App.ViewModels.Sections;

public sealed class AccountsViewModel : ViewModelBase, IDisposable
{
    private readonly IPaths _paths;
    private readonly Action<string, object?[]> _setLocalizedStatus;
    private int _disposed;

    public AccountsViewModel(
        Settings settings,
        IPaths paths,
        IDpapiAccountStore? accountStore,
        IJoinTargetStore joinTargetStore,
        IMultiInstanceController? multiInstanceController,
        IProcessSupervisor? processSupervisor,
        IRobloxLauncher? launcher,
        IGlobalSettingsManager globalSettingsManager,
        IJsonManager<State>? stateManager,
        Action<string, object?[]> setLocalizedStatus,
        IRobloxAuthService? authService = null,
        IGlobalSettingsGuard? globalSettingsGuard = null,
        TimeSpan? settingsApplySettleDelay = null,
        WindowSwitcherCoordinator? switcherCoordinator = null,
        ILaunchCoordinator? launchCoordinator = null,
        bool loadSynchronously = true)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        ArgumentNullException.ThrowIfNull(joinTargetStore);
        ArgumentNullException.ThrowIfNull(globalSettingsManager);
        _setLocalizedStatus = setLocalizedStatus ?? throw new ArgumentNullException(nameof(setLocalizedStatus));

        var resolvedGuard = globalSettingsGuard ?? new GlobalSettingsGuard(globalSettingsManager, _paths.Base);
        var settleDelay = settingsApplySettleDelay ?? TimeSpan.Zero;

        AccountListViewModel? accountList = null;
        JoinTargetViewModel? joinTarget = null;
        MultiInstanceMonitorViewModel? monitor = null;
        AccountLaunchViewModel? launch = null;

        launch = new AccountLaunchViewModel(
            settings,
            accountStore,
            multiInstanceController,
            processSupervisor,
            launcher,
            resolvedGuard,
            settleDelay,
            _setLocalizedStatus,
            () => joinTarget!.ResolveEffectiveTargetInput(),
            () => joinTarget!.IsFollowUserTargetMode,
            () => monitor!.RefreshRunningInstances(),
            () => monitor!.RefreshMultiInstanceStatus(),
            () => monitor!.RefreshProtocolStatus(),
            launchCoordinator,
            onLaunchStateChanged: () =>
            {
                accountList?.NotifyLaunchStateChanged();
                joinTarget?.NotifyLaunchStateChanged();
                OnPropertyChanged(nameof(IsAccountReorderEnabled));
                OnPropertyChanged(nameof(CanDeleteTarget));
            });

        monitor = new MultiInstanceMonitorViewModel(
            settings,
            multiInstanceController,
            processSupervisor,
            switcherCoordinator,
            _setLocalizedStatus,
            msg => launch.AppendActivityLog(msg),
            instances => accountList?.SyncAccountRunningStates(instances));

        accountList = new AccountListViewModel(
            _paths,
            accountStore,
            _setLocalizedStatus,
            msg => launch.AppendActivityLog(msg),
            () => launch.IsLaunching,
            () => monitor.RunningInstances,
            authService);

        joinTarget = new JoinTargetViewModel(
            joinTargetStore,
            stateManager,
            _setLocalizedStatus,
            msg => launch.AppendActivityLog(msg),
            () => launch.IsLaunching,
            () => accountList.GetCookieCandidatesForPreview(),
            authService);

        AccountList = accountList;
        JoinTarget = joinTarget;
        MultiInstanceMonitor = monitor;
        Launch = launch;

        AccountList.PropertyChanged += OnSubViewModelPropertyChanged;
        JoinTarget.PropertyChanged += OnSubViewModelPropertyChanged;
        MultiInstanceMonitor.PropertyChanged += OnSubViewModelPropertyChanged;
        Launch.PropertyChanged += OnSubViewModelPropertyChanged;
        Launch.ActivityLogAppended += OnLaunchActivityLogAppended;

        if (loadSynchronously)
        {
            AccountList.ReloadAccounts();
            JoinTarget.ReloadSavedTargets();
            JoinTarget.RestoreSavedTargetState();
            MultiInstanceMonitor.RefreshProtocolStatus();
            MultiInstanceMonitor.RefreshMultiInstanceStatus();
            MultiInstanceMonitor.RefreshRunningInstances();
        }
    }

    public AccountListViewModel AccountList { get; }
    public JoinTargetViewModel JoinTarget { get; }
    public MultiInstanceMonitorViewModel MultiInstanceMonitor { get; }
    public AccountLaunchViewModel Launch { get; }

    public TimeSpan WindowWaitTimeout
    {
        get => Launch.WindowWaitTimeout;
        set => Launch.WindowWaitTimeout = value;
    }

    public WindowSwitcherCoordinator? SwitcherCoordinator => MultiInstanceMonitor.SwitcherCoordinator;
    public ObservableCollection<RunningRobloxInstance> RunningInstances => MultiInstanceMonitor.RunningInstances;
    public bool HasRunningInstances => MultiInstanceMonitor.HasRunningInstances;
    public IReadOnlyList<MonitorInfo> AvailableMonitors => MultiInstanceMonitor.AvailableMonitors;
    public bool HasMultipleMonitors => MultiInstanceMonitor.HasMultipleMonitors;

    public ObservableCollection<RobloxAccount> Accounts => AccountList.Accounts;
    public ObservableCollection<AccountItem> AccountItems => AccountList.AccountItems;
    public ICollectionView FilteredAccountItems => AccountList.FilteredAccountItems;
    public ObservableCollection<SavedJoinTarget> SavedTargets => JoinTarget.SavedTargets;
    public RobloxAccount? PrimaryAccount => AccountList.PrimaryAccount;

    public event EventHandler? ActivityLogAppended;

    public bool MultiInstanceEnabled
    {
        get => MultiInstanceMonitor.MultiInstanceEnabled;
        set => MultiInstanceMonitor.MultiInstanceEnabled = value;
    }

    public int MultiInstanceLaunchDelayMs
    {
        get => MultiInstanceMonitor.MultiInstanceLaunchDelayMs;
        set => MultiInstanceMonitor.MultiInstanceLaunchDelayMs = value;
    }

    public string MultiInstanceStatusText => MultiInstanceMonitor.MultiInstanceStatusText;
    public string RunningPidsText => MultiInstanceMonitor.RunningPidsText;
    public bool OwnsMutex => MultiInstanceMonitor.OwnsMutex;
    public bool WaitingForMutex => MultiInstanceMonitor.WaitingForMutex;
    public string MutexBadgeText => MultiInstanceMonitor.MutexBadgeText;
    public string MutexToolTip => MultiInstanceMonitor.MutexToolTip;
    public string MutexIndicatorHex => MultiInstanceMonitor.MutexIndicatorHex;
    public string RunningPidsToolTip => MultiInstanceMonitor.RunningPidsToolTip;
    public bool IsProtocolRegistered => MultiInstanceMonitor.IsProtocolRegistered;
    public string ProtocolStatusText => MultiInstanceMonitor.ProtocolStatusText;
    public string ProtocolToolTip => MultiInstanceMonitor.ProtocolToolTip;
    public string ProtocolIndicatorHex => MultiInstanceMonitor.ProtocolIndicatorHex;

    public RobloxAccount? SelectedAccount
    {
        get => AccountList.SelectedAccount;
        set => AccountList.SelectedAccount = value;
    }

    public AccountItem? SelectedAccountItem
    {
        get => AccountList.SelectedAccountItem;
        set => AccountList.SelectedAccountItem = value;
    }

    public string AccountSearchText
    {
        get => AccountList.AccountSearchText;
        set => AccountList.AccountSearchText = value;
    }

    public string AccountCountText => AccountList.AccountCountText;

    public SavedJoinTarget? SelectedSavedTarget
    {
        get => JoinTarget.SelectedSavedTarget;
        set => JoinTarget.SelectedSavedTarget = value;
    }

    public bool CanDeleteTarget => JoinTarget.CanDeleteTarget;
    public SavedJoinTarget? ResolveTargetForDelete() => JoinTarget.ResolveTargetForDelete();

    public bool IsFollowUserTargetMode
    {
        get => JoinTarget.IsFollowUserTargetMode;
        set => JoinTarget.IsFollowUserTargetMode = value;
    }

    public int TargetModeSelectedIndex
    {
        get => JoinTarget.TargetModeSelectedIndex;
        set => JoinTarget.TargetModeSelectedIndex = value;
    }

    public bool IsFollowUserModeSelected
    {
        get => JoinTarget.IsFollowUserModeSelected;
        set => JoinTarget.IsFollowUserModeSelected = value;
    }

    public bool IsGameServerTargetMode
    {
        get => JoinTarget.IsGameServerTargetMode;
        set => JoinTarget.IsGameServerTargetMode = value;
    }

    public bool IsJobIdInputVisible => JoinTarget.IsJobIdInputVisible;
    public string TargetInputLabelText => JoinTarget.TargetInputLabelText;
    public string TargetInputPlaceholderText => JoinTarget.TargetInputPlaceholderText;

    public string TargetName
    {
        get => JoinTarget.TargetName;
        set => JoinTarget.TargetName = value;
    }

    public string LaunchTargetInput
    {
        get => JoinTarget.LaunchTargetInput;
        set => JoinTarget.LaunchTargetInput = value;
    }

    public string ResolvedGameName => JoinTarget.ResolvedGameName;
    public string ResolvedGamePlaceIdText => JoinTarget.ResolvedGamePlaceIdText;
    public string? ResolvedGameThumbnailUrl => JoinTarget.ResolvedGameThumbnailUrl;
    public string? ResolvedOwnerAvatarUrl => JoinTarget.ResolvedOwnerAvatarUrl;
    public string ResolvedOwnerName => JoinTarget.ResolvedOwnerName;
    public bool HasResolvedOwnerAvatar => JoinTarget.HasResolvedOwnerAvatar;
    public bool HasResolvedGameInfo => JoinTarget.HasResolvedGameInfo;
    public bool IsResolvingGameInfo => JoinTarget.IsResolvingGameInfo;
    public bool IsResolvedPreviewCircular => JoinTarget.IsResolvedPreviewCircular;

    public string LaunchJobId
    {
        get => JoinTarget.LaunchJobId;
        set => JoinTarget.LaunchJobId = value;
    }

    public string LaunchPlaceIdText
    {
        get => JoinTarget.LaunchPlaceIdText;
        set => JoinTarget.LaunchPlaceIdText = value;
    }

    public string LaunchShareLink
    {
        get => JoinTarget.LaunchShareLink;
        set => JoinTarget.LaunchShareLink = value;
    }

    public bool IsLaunching => Launch.IsLaunching;
    public bool IsNotLaunching => Launch.IsNotLaunching;
    public bool IsAccountReorderEnabled => AccountList.IsAccountReorderEnabled;
    public bool CanCancelLaunch => Launch.CanCancelLaunch;
    public bool IsVerifyingCookies => AccountList.IsVerifyingCookies;
    public bool IsNotVerifyingCookies => AccountList.IsNotVerifyingCookies;
    public string? AccountLoadError => AccountList.AccountLoadError;
    public bool HasAccountLoadError => AccountList.HasAccountLoadError;
    public string ActivityLogText => Launch.ActivityLogText;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await AccountList.InitializeAsync(ct).ConfigureAwait(true);
        await JoinTarget.InitializeAsync(ct).ConfigureAwait(true);
        await MultiInstanceMonitor.InitializeAsync(ct).ConfigureAwait(true);
    }

    public void PersistLastTargetState() => JoinTarget.PersistLastTargetState();
    public void ReloadAccounts() => AccountList.ReloadAccounts();
    public void ReloadSavedTargets() => JoinTarget.ReloadSavedTargets();

    public void RefreshLocalizedProperties()
    {
        AccountList.RefreshLocalizedProperties();
        JoinTarget.RefreshLocalizedProperties();
        MultiInstanceMonitor.RefreshLocalizedProperties();
    }

    public void RefreshProtocolStatus() => MultiInstanceMonitor.RefreshProtocolStatus();
    public void RefreshMultiInstanceStatus() => MultiInstanceMonitor.RefreshMultiInstanceStatus();
    public void AddOrUpdateAccount(RobloxAccount account) => AccountList.AddOrUpdateAccount(account);
    public void RemoveSelectedAccount() => AccountList.RemoveSelectedAccount();
    public IReadOnlyList<AccountItem> GetCheckedAccounts() => AccountList.GetCheckedAccounts();
    public IReadOnlyList<AccountItem> GetRemovalCandidates() => AccountList.GetRemovalCandidates();
    public int RemoveCheckedOrSelectedAccounts() => AccountList.RemoveCheckedOrSelectedAccounts();
    public void ToggleSelectAllAccounts() => AccountList.ToggleSelectAllAccounts();

    public Task<(int ValidCount, int InvalidCount)> VerifyAccountsAsync(
        IReadOnlyList<AccountItem>? targets = null,
        Func<string, CancellationToken, Task<bool>>? verifierOverride = null,
        CancellationToken ct = default) =>
        AccountList.VerifyAccountsAsync(targets, verifierOverride, ct);

    public bool MoveSelectedAccount(int delta) => AccountList.MoveSelectedAccount(delta);
    public bool MoveAccount(Guid accountId, int delta) => AccountList.MoveAccount(accountId, delta);
    public void CommitAccountNotesEdit(AccountItem item) => AccountList.CommitAccountNotesEdit(item);

    public bool TogglePrimaryAccount(AccountItem? item, bool clearOverrides = false) =>
        AccountList.TogglePrimaryAccount(item, clearOverrides);

    public int ApplyBatchAfkPreset() => AccountList.ApplyBatchAfkPreset();

    public void UpdateAccountSettings(AccountItem item, RobloxClientSettingsProfile? profile) =>
        AccountList.UpdateAccountSettings(item, profile);

    public bool SaveCurrentJoinTarget() => JoinTarget.SaveCurrentJoinTarget();
    public bool DeleteSelectedJoinTarget() => JoinTarget.DeleteSelectedJoinTarget();
    internal void ScheduleResolveGameInfo(string rawInput) => JoinTarget.ScheduleResolveGameInfo(rawInput);
    internal IReadOnlyList<string> GetCookieCandidatesForPreview() => AccountList.GetCookieCandidatesForPreview();

    public Task BackfillMissingTargetThumbnailsAsync(CancellationToken ct = default) =>
        JoinTarget.BackfillMissingTargetThumbnailsAsync(ct);

    public (int ImportedAccounts, int ImportedTargets) ImportFromMultiRoblox(string? multiRobloxDataDir = null)
    {
        string sourceDir = string.IsNullOrWhiteSpace(multiRobloxDataDir)
            ? Path.Combine(_paths.LocalAppData, "MultiRoblox")
            : multiRobloxDataDir;

        int importedAccounts = 0;
        int importedTargets = 0;
        try
        {
            importedAccounts = AccountList.ImportAccountsFromMultiRoblox(sourceDir);
            importedTargets = JoinTarget.ImportTargetsFromMultiRoblox(sourceDir);

            if (importedAccounts > 0 || importedTargets > 0)
            {
                _setLocalizedStatus("Str_Accounts_StatusImportSuccessFormat", [importedAccounts, importedTargets]);
                AppendActivityLog(LocalizationService.Instance.Format("Str_Accounts_StatusImportSuccessFormat", importedAccounts, importedTargets));
            }
            else
            {
                _setLocalizedStatus("Str_Accounts_StatusImportNone", Array.Empty<object?>());
            }
        }
        catch (Exception ex)
        {
            _setLocalizedStatus("Str_Accounts_StatusImportNone", Array.Empty<object?>());
            AppendActivityLog(LocalizationService.Instance.Format("Str_Accounts_LogImportFailedFormat", ex.Message));
        }

        return (importedAccounts, importedTargets);
    }

    public Task<LaunchResult?> LaunchSelectedAccountAsync(CancellationToken ct = default, bool allowNativeFallback = true)
    {
        if (Launch.IsLaunching)
        {
            return Task.FromResult<LaunchResult?>(null);
        }

        AccountItem? targetItem = SelectedAccountItem
            ?? (SelectedAccount != null
                ? AccountItems.FirstOrDefault(i => ReferenceEquals(i.Account, SelectedAccount) || i.Id == SelectedAccount.Id)
                  ?? new AccountItem(SelectedAccount)
                : null);

        return Launch.LaunchSelectedAccountAsync(targetItem, ct, allowNativeFallback);
    }

    public async Task<LaunchResult?> LaunchSelectedFromUiAsync(CancellationToken ct = default)
    {
        if (Launch.IsLaunching) return null;

        if (SelectedAccountItem is not AccountItem selected)
        {
            _setLocalizedStatus("Str_Accounts_StatusSelectToLaunch", Array.Empty<object?>());
            AppendActivityLog(LocalizationService.Instance.GetString("Str_Accounts_LogCancelledNoSelection"));
            return null;
        }

        var batchResult = await Launch.LaunchAccountsSequentiallyCoreAsync([selected], ct).ConfigureAwait(false);
        return batchResult.LastResult;
    }

    public async Task<int> LaunchCheckedAccountsAsync(CancellationToken ct = default)
    {
        if (Launch.IsLaunching) return 0;

        var checkedAccounts = AccountItems.Where(a => a.IsChecked).ToList();
        if (checkedAccounts.Count == 0)
        {
            _setLocalizedStatus("Str_Accounts_StatusCheckToLaunch", Array.Empty<object?>());
            AppendActivityLog(LocalizationService.Instance.GetString("Str_Accounts_LogCancelledNoChecked"));
            return 0;
        }

        return await Launch.LaunchAccountsSequentiallyAsync(checkedAccounts, ct).ConfigureAwait(false);
    }

    public Task<int> LaunchAccountsSequentiallyAsync(IReadOnlyList<AccountItem> targets, CancellationToken ct = default) =>
        Launch.LaunchAccountsSequentiallyAsync(targets, ct);

    public void CancelActiveLaunch() => Launch.CancelActiveLaunch();
    public void ClearActivityLog() => Launch.ClearActivityLog();
    public void AppendActivityLog(string message) => Launch.AppendActivityLog(message);

    public void RefreshRunningInstances() => MultiInstanceMonitor.RefreshRunningInstances();
    public void ShowQuickSwitcher() => MultiInstanceMonitor.ShowQuickSwitcher();
    public void ToggleFloatingBar() => MultiInstanceMonitor.ToggleFloatingBar();
    public void FocusRunningInstance(int pid) => MultiInstanceMonitor.FocusRunningInstance(pid);
    public void MoveRunningInstanceToMonitor(int pid, string deviceName) => MultiInstanceMonitor.MoveRunningInstanceToMonitor(pid, deviceName);
    public void MoveRunningInstanceToNextMonitor(int pid) => MultiInstanceMonitor.MoveRunningInstanceToNextMonitor(pid);
    public void ToggleMinimizeRunningInstance(int pid) => MultiInstanceMonitor.ToggleMinimizeRunningInstance(pid);
    public void CloseRunningInstance(int pid) => MultiInstanceMonitor.CloseRunningInstance(pid);
    public void MinimizeAllRunningInstances() => MultiInstanceMonitor.MinimizeAllRunningInstances();

    public void TileRunningWindows(WindowTilingMode? mode = null, string? monitorDevice = null) =>
        MultiInstanceMonitor.TileRunningWindows(mode, monitorDevice);

    internal void SyncAccountRunningStates(IReadOnlyList<RunningRobloxInstance> instances) =>
        AccountList.SyncAccountRunningStates(instances);

    private void OnSubViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.PropertyName))
        {
            OnPropertyChanged(e.PropertyName);
        }
    }

    private void OnLaunchActivityLogAppended(object? sender, EventArgs e) =>
        ActivityLogAppended?.Invoke(this, e);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        AccountList.PropertyChanged -= OnSubViewModelPropertyChanged;
        JoinTarget.PropertyChanged -= OnSubViewModelPropertyChanged;
        MultiInstanceMonitor.PropertyChanged -= OnSubViewModelPropertyChanged;
        Launch.PropertyChanged -= OnSubViewModelPropertyChanged;
        Launch.ActivityLogAppended -= OnLaunchActivityLogAppended;

        Launch.Dispose();
        JoinTarget.Dispose();
        AccountList.Dispose();
        MultiInstanceMonitor.Dispose();
    }
}
