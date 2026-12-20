using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Data;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Networking;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Window;

namespace BaBaBooeyStrap.App.ViewModels.Accounts;

public sealed class AccountListViewModel : ViewModelBase, IDisposable
{
    private readonly IPaths _paths;
    private readonly IDpapiAccountStore? _accountStore;
    private readonly IRobloxAuthService? _injectedAuthService;
    private readonly Action<string, object?[]> _setLocalizedStatus;
    private readonly Action<string> _appendActivityLog;
    private readonly Func<bool> _isLaunching;
    private readonly Func<IReadOnlyList<RunningRobloxInstance>> _getRunningInstances;

    private readonly ConcurrentDictionary<long, string> _avatarUrlCache = new();
    private CancellationTokenSource? _avatarLoadCts;
    private RobloxAccount? _selectedAccount;
    private AccountItem? _selectedAccountItem;
    private string _accountSearchText = string.Empty;
    private bool _isVerifyingCookies;
    private string? _accountLoadError;
    private int _disposed;

    public AccountListViewModel(
        IPaths paths,
        IDpapiAccountStore? accountStore,
        Action<string, object?[]> setLocalizedStatus,
        Action<string> appendActivityLog,
        Func<bool> isLaunching,
        Func<IReadOnlyList<RunningRobloxInstance>> getRunningInstances,
        IRobloxAuthService? authService = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _accountStore = accountStore;
        _setLocalizedStatus = setLocalizedStatus ?? throw new ArgumentNullException(nameof(setLocalizedStatus));
        _appendActivityLog = appendActivityLog ?? throw new ArgumentNullException(nameof(appendActivityLog));
        _isLaunching = isLaunching ?? throw new ArgumentNullException(nameof(isLaunching));
        _getRunningInstances = getRunningInstances ?? throw new ArgumentNullException(nameof(getRunningInstances));
        _injectedAuthService = authService;

        FilteredAccountItems = CollectionViewSource.GetDefaultView(AccountItems);
        FilteredAccountItems.Filter = FilterAccountItem;
    }

    public ObservableCollection<RobloxAccount> Accounts { get; } = new();
    public ObservableCollection<AccountItem> AccountItems { get; } = new();
    public ICollectionView FilteredAccountItems { get; }
    public RobloxAccount? PrimaryAccount => Accounts.FirstOrDefault(a => a.IsPrimary);

    public RobloxAccount? SelectedAccount
    {
        get => _selectedAccount;
        set
        {
            if (SetProperty(ref _selectedAccount, value))
            {
                var matchingItem = value is null
                    ? null
                    : AccountItems.FirstOrDefault(i => ReferenceEquals(i.Account, value) || i.Id == value.Id);
                if (!ReferenceEquals(_selectedAccountItem, matchingItem))
                {
                    _selectedAccountItem = matchingItem;
                    OnPropertyChanged(nameof(SelectedAccountItem));
                }
            }
        }
    }

    public AccountItem? SelectedAccountItem
    {
        get => _selectedAccountItem;
        set
        {
            if (SetProperty(ref _selectedAccountItem, value))
            {
                var account = value?.Account;
                if (!ReferenceEquals(_selectedAccount, account))
                {
                    _selectedAccount = account;
                    OnPropertyChanged(nameof(SelectedAccount));
                }
            }
        }
    }

    public string AccountSearchText
    {
        get => _accountSearchText;
        set
        {
            if (SetProperty(ref _accountSearchText, value ?? string.Empty))
            {
                FilteredAccountItems.Refresh();
                OnPropertyChanged(nameof(IsAccountReorderEnabled));
            }
        }
    }

    public string AccountCountText => $"({AccountItems.Count})";
    public bool IsAccountReorderEnabled => !_isLaunching() && string.IsNullOrWhiteSpace(AccountSearchText);

    public bool IsVerifyingCookies
    {
        get => _isVerifyingCookies;
        private set
        {
            if (SetProperty(ref _isVerifyingCookies, value))
            {
                OnPropertyChanged(nameof(IsNotVerifyingCookies));
            }
        }
    }

    public bool IsNotVerifyingCookies => !IsVerifyingCookies;

    public string? AccountLoadError
    {
        get => _accountLoadError;
        private set
        {
            if (SetProperty(ref _accountLoadError, value))
            {
                OnPropertyChanged(nameof(HasAccountLoadError));
            }
        }
    }

    public bool HasAccountLoadError => !string.IsNullOrWhiteSpace(_accountLoadError);

    public void NotifyLaunchStateChanged()
    {
        OnPropertyChanged(nameof(IsAccountReorderEnabled));
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        var checkedIds = AccountItems.Where(i => i.IsChecked).Select(i => i.Id).ToHashSet();
        var selectedId = _selectedAccountItem?.Id ?? _selectedAccount?.Id;

        IReadOnlyList<RobloxAccount> loaded = Array.Empty<RobloxAccount>();
        string? loadError = null;
        if (_accountStore != null)
        {
            try
            {
                loaded = await _accountStore.LoadAllAsync(ct).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Core.Logging.Logger.WarnStatic("AccountListViewModel", $"Failed to load accounts from store: {ex.Message}");
                loadError = ex.Message;
                _appendActivityLog($"Failed to load accounts: {ex.Message}");
            }
        }

        ApplyLoadedAccounts(loaded, loadError, checkedIds, selectedId);
    }

    public void ReloadAccounts()
    {
        var checkedIds = AccountItems.Where(i => i.IsChecked).Select(i => i.Id).ToHashSet();
        var selectedId = _selectedAccountItem?.Id ?? _selectedAccount?.Id;

        IReadOnlyList<RobloxAccount> loaded = Array.Empty<RobloxAccount>();
        string? loadError = null;
        if (_accountStore != null)
        {
            try
            {
                loaded = _accountStore.LoadAll();
            }
            catch (Exception ex)
            {
                Core.Logging.Logger.WarnStatic("AccountListViewModel", $"Failed to load accounts from store: {ex.Message}");
                loadError = ex.Message;
                _appendActivityLog($"Failed to load accounts: {ex.Message}");
            }
        }

        ApplyLoadedAccounts(loaded, loadError, checkedIds, selectedId);
    }

    private void ApplyLoadedAccounts(
        IReadOnlyList<RobloxAccount> loaded,
        string? loadError,
        HashSet<Guid> checkedIds,
        Guid? selectedId)
    {
        Accounts.Clear();
        AccountItems.Clear();
        AccountLoadError = loadError;

        foreach (var acc in loaded)
        {
            Accounts.Add(acc);
            var item = new AccountItem(acc)
            {
                IsChecked = checkedIds.Contains(acc.Id)
            };
            AccountItems.Add(item);
        }

        if (selectedId.HasValue)
        {
            SelectedAccountItem = AccountItems.FirstOrDefault(i => i.Id == selectedId.Value)
                ?? AccountItems.FirstOrDefault(i => i.IsPrimary)
                ?? AccountItems.FirstOrDefault();
        }
        else if (AccountItems.Count > 0)
        {
            SelectedAccountItem = AccountItems.FirstOrDefault(i => i.IsPrimary) ?? AccountItems[0];
        }
        else if (_selectedAccountItem != null || _selectedAccount != null)
        {
            SelectedAccountItem = null;
        }

        FilteredAccountItems.Refresh();
        SyncAccountRunningStates(_getRunningInstances());
        OnPropertyChanged(nameof(AccountCountText));
        OnPropertyChanged(nameof(PrimaryAccount));
        ScheduleLoadAccountAvatars(AccountItems.ToList());
    }

    private bool FilterAccountItem(object obj)
    {
        if (obj is not AccountItem item) return false;

        var query = _accountSearchText.Trim();
        if (string.IsNullOrWhiteSpace(query)) return true;

        return item.Username.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               item.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               item.UserId.ToString().Contains(query, StringComparison.OrdinalIgnoreCase) ||
               item.Notes.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    public void RefreshLocalizedProperties()
    {
        foreach (var item in AccountItems)
        {
            item.Refresh();
        }
        OnPropertyChanged(nameof(AccountCountText));
    }

    public void AddOrUpdateAccount(RobloxAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);

        var existingItem = AccountItems.FirstOrDefault(a =>
            (account.UserId > 0 && a.UserId == account.UserId) || a.Id == account.Id);

        if (existingItem != null)
        {
            var existing = existingItem.Account;
            existing.Username = account.Username;
            existing.DisplayName = string.IsNullOrWhiteSpace(account.DisplayName) ? account.Username : account.DisplayName;
            existing.UserId = account.UserId;
            existing.Cookie = account.Cookie;
            if (!string.IsNullOrWhiteSpace(account.Notes))
            {
                existing.Notes = account.Notes;
            }
            if (account.RobloxSettings != null)
            {
                existing.RobloxSettings = account.RobloxSettings;
            }

            if (account.IsPrimary)
            {
                foreach (var other in AccountItems)
                {
                    if (!ReferenceEquals(other, existingItem))
                    {
                        other.Account.IsPrimary = false;
                    }
                }
                existing.IsPrimary = true;
            }

            if (_accountStore != null)
            {
                if (account.IsPrimary)
                {
                    _accountStore.SaveAll(AccountItems.Select(a => a.Account));
                }
                else
                {
                    _accountStore.Upsert(existing);
                }
            }
            foreach (var accItem in AccountItems)
            {
                accItem.Refresh();
            }
            OnPropertyChanged(nameof(PrimaryAccount));
            SyncAccountRunningStates(_getRunningInstances());
            SelectedAccountItem = existingItem;
            _setLocalizedStatus("Str_Accounts_StatusAdded", [existing.Username]);
            _appendActivityLog(LocalizationService.Instance.Format("Str_Accounts_StatusAdded", existing.Username));
            return;
        }

        _accountStore?.Upsert(account);
        if (_accountStore != null)
        {
            ReloadAccounts();
            SelectedAccountItem = AccountItems.FirstOrDefault(a =>
                (account.UserId > 0 && a.UserId == account.UserId) || a.Id == account.Id);
        }
        else
        {
            Accounts.Add(account);
            var newItem = new AccountItem(account);
            AccountItems.Add(newItem);
            SelectedAccountItem = newItem;
            FilteredAccountItems.Refresh();
            SyncAccountRunningStates(_getRunningInstances());
            OnPropertyChanged(nameof(AccountCountText));
            ScheduleLoadAccountAvatars([newItem]);
        }

        _setLocalizedStatus("Str_Accounts_StatusAdded", [account.Username]);
        _appendActivityLog(LocalizationService.Instance.Format("Str_Accounts_StatusAdded", account.Username));
    }

    public void RemoveSelectedAccount()
    {
        if (_selectedAccount == null) return;
        _accountStore?.Delete(_selectedAccount.Id);
        string name = _selectedAccount.Username;
        if (_accountStore != null)
        {
            ReloadAccounts();
        }
        else
        {
            var item = AccountItems.FirstOrDefault(i => i.Id == _selectedAccount.Id);
            if (item != null) AccountItems.Remove(item);
            Accounts.Remove(_selectedAccount);
            SelectedAccountItem = null;
            OnPropertyChanged(nameof(AccountCountText));
        }
        _setLocalizedStatus("Str_Accounts_StatusRemoved", [name]);
    }

    public IReadOnlyList<AccountItem> GetCheckedAccounts() =>
        AccountItems.Where(a => a.IsChecked).ToList();

    public IReadOnlyList<AccountItem> GetRemovalCandidates()
    {
        var checkedItems = AccountItems.Where(a => a.IsChecked).ToList();
        if (checkedItems.Count > 0)
        {
            return checkedItems;
        }

        return SelectedAccountItem != null ? [SelectedAccountItem] : Array.Empty<AccountItem>();
    }

    public int RemoveCheckedOrSelectedAccounts()
    {
        if (_isLaunching()) return 0;

        var toRemove = GetRemovalCandidates().ToList();

        if (toRemove.Count == 0)
        {
            _setLocalizedStatus("Str_Accounts_StatusSelectToRemove", Array.Empty<object?>());
            return 0;
        }

        int removedCount = 0;
        foreach (var item in toRemove)
        {
            if (_accountStore == null || _accountStore.Delete(item.Id))
            {
                removedCount++;
            }

            Accounts.Remove(item.Account);
            AccountItems.Remove(item);
        }

        if (SelectedAccountItem != null && toRemove.Contains(SelectedAccountItem))
        {
            SelectedAccountItem = null;
        }

        FilteredAccountItems.Refresh();
        OnPropertyChanged(nameof(AccountCountText));

        _setLocalizedStatus("Str_Accounts_StatusRemovedCountFormat", [removedCount]);
        _appendActivityLog(LocalizationService.Instance.Format(
            "Str_Accounts_LogRemovedCountFormat",
            removedCount,
            string.Join(", ", toRemove.Select(a => a.Username))));
        return removedCount;
    }

    public void ToggleSelectAllAccounts()
    {
        var visibleItems = FilteredAccountItems.Cast<AccountItem>().ToList();
        if (visibleItems.Count == 0) return;

        bool allChecked = visibleItems.All(a => a.IsChecked);
        foreach (var item in visibleItems)
        {
            item.IsChecked = !allChecked;
        }
    }

    public async Task<(int ValidCount, int InvalidCount)> VerifyAccountsAsync(
        IReadOnlyList<AccountItem>? targets = null,
        Func<string, CancellationToken, Task<bool>>? verifierOverride = null,
        CancellationToken ct = default)
    {
        if (IsVerifyingCookies) return (0, 0);

        List<AccountItem> targetList;
        if (targets != null)
        {
            targetList = targets.ToList();
        }
        else
        {
            var checkedItems = AccountItems.Where(a => a.IsChecked).ToList();
            targetList = checkedItems.Count > 0
                ? checkedItems
                : FilteredAccountItems.Cast<AccountItem>().ToList();
        }

        if (targetList.Count == 0)
        {
            _setLocalizedStatus("Str_Accounts_StatusNoAccountsToVerify", Array.Empty<object?>());
            return (0, 0);
        }

        IsVerifyingCookies = true;
        _setLocalizedStatus("Str_Accounts_StatusVerifyingCookiesFormat", [targetList.Count]);
        foreach (var item in targetList)
        {
            item.SetCookieHealth(AccountCookieHealth.Verifying);
        }

        int validCount = 0;
        int invalidCount = 0;
        object storeLock = new();
        using var semaphore = new SemaphoreSlim(3, 3);
        using var ownedAuth = verifierOverride == null && _injectedAuthService == null
            ? new RobloxAuthService(AppHttpClientFactory.Shared)
            : null;
        var authService = _injectedAuthService ?? ownedAuth;

        try
        {
            var tasks = targetList.Select(async item =>
            {
                await semaphore.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    string cookie = item.Account.Cookie;
                    if (string.IsNullOrWhiteSpace(cookie))
                    {
                        item.SetCookieHealth(
                            AccountCookieHealth.Invalid,
                            LocalizationService.Instance.GetString("Str_Accounts_CookieEmptyDetail"));
                        Interlocked.Increment(ref invalidCount);
                        return;
                    }

                    if (verifierOverride != null)
                    {
                        bool ok = await verifierOverride(cookie, ct).ConfigureAwait(false);
                        if (ok)
                        {
                            item.SetCookieHealth(AccountCookieHealth.Valid);
                            Interlocked.Increment(ref validCount);
                        }
                        else
                        {
                            item.SetCookieHealth(AccountCookieHealth.Invalid);
                            Interlocked.Increment(ref invalidCount);
                        }
                    }
                    else
                    {
                        var user = await authService!.GetAuthenticatedUserAsync(cookie, ct).ConfigureAwait(false);
                        item.Account.UserId = user.Id;
                        item.Account.Username = user.Name;
                        item.Account.DisplayName = user.DisplayName;
                        lock (storeLock)
                        {
                            _accountStore?.Upsert(item.Account);
                        }
                        item.Refresh();
                        item.SetCookieHealth(AccountCookieHealth.Valid, $"{user.DisplayName} (@{user.Name})");
                        Interlocked.Increment(ref validCount);
                    }
                }
                catch (OperationCanceledException)
                {
                    item.SetCookieHealth(AccountCookieHealth.Unknown);
                    throw;
                }
                catch (Exception ex)
                {
                    item.SetCookieHealth(AccountCookieHealth.Invalid, ex.Message);
                    Interlocked.Increment(ref invalidCount);
                }
                finally
                {
                    semaphore.Release();
                }
            });

            await Task.WhenAll(tasks).ConfigureAwait(false);

            _setLocalizedStatus("Str_Accounts_StatusVerifiedCookiesFormat", [validCount, invalidCount]);
            _appendActivityLog(LocalizationService.Instance.Format(
                "Str_Accounts_LogVerifiedCookiesFormat",
                validCount,
                invalidCount));
        }
        catch (OperationCanceledException)
        {
            _setLocalizedStatus("Str_Accounts_StatusVerifyCancelled", Array.Empty<object?>());
        }
        finally
        {
            IsVerifyingCookies = false;
        }

        return (validCount, invalidCount);
    }

    public bool MoveSelectedAccount(int delta) =>
        SelectedAccountItem is AccountItem selected && MoveAccount(selected.Id, delta);

    public bool MoveAccount(Guid accountId, int delta)
    {
        if (_isLaunching() || delta == 0) return false;

        var item = AccountItems.FirstOrDefault(a => a.Id == accountId);
        if (item is null) return false;

        int index = AccountItems.IndexOf(item);
        int targetIndex = index + delta;
        if (index < 0 || targetIndex < 0 || targetIndex >= AccountItems.Count) return false;

        var previousSelected = SelectedAccountItem;
        AccountItems.Move(index, targetIndex);
        int accIndex = Accounts.IndexOf(item.Account);
        if (accIndex >= 0)
        {
            int clampedTarget = Math.Clamp(targetIndex, 0, Accounts.Count - 1);
            if (accIndex != clampedTarget)
            {
                Accounts.Move(accIndex, clampedTarget);
            }
        }

        if (previousSelected is not null)
        {
            SelectedAccountItem = previousSelected;
        }

        FilteredAccountItems.Refresh();
        _accountStore?.SaveAll(AccountItems.Select(a => a.Account));
        return true;
    }

    public void CommitAccountNotesEdit(AccountItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        try
        {
            _accountStore?.Upsert(item.Account);
            _setLocalizedStatus("Str_Accounts_StatusUpdatedNotesFormat", [item.Username]);
        }
        catch (Exception ex)
        {
            _appendActivityLog(LocalizationService.Instance.Format("Str_Accounts_LogNotesSaveFailedFormat", ex.Message));
        }
    }

    public bool TogglePrimaryAccount(AccountItem? item, bool clearOverrides = false)
    {
        if (_isLaunching()) return false;

        if (item == null)
        {
            _setLocalizedStatus("Str_Accounts_StatusSelectForPrimary", Array.Empty<object?>());
            return false;
        }

        if (item.IsPrimary)
        {
            item.Account.IsPrimary = false;
            _accountStore?.SaveAll(AccountItems.Select(a => a.Account));
            item.Refresh();
            OnPropertyChanged(nameof(PrimaryAccount));
            _setLocalizedStatus("Str_Accounts_StatusPrimaryClearedFormat", [item.Username]);
            _appendActivityLog(LocalizationService.Instance.Format("Str_Accounts_StatusPrimaryClearedFormat", item.Username));
            return true;
        }

        foreach (var accItem in AccountItems)
        {
            accItem.Account.IsPrimary = ReferenceEquals(accItem, item) || accItem.Id == item.Id;
        }

        if (clearOverrides)
        {
            item.Account.RobloxSettings = null;
        }

        _accountStore?.SaveAll(AccountItems.Select(a => a.Account));
        foreach (var accItem in AccountItems)
        {
            accItem.Refresh();
        }
        OnPropertyChanged(nameof(PrimaryAccount));

        _setLocalizedStatus("Str_Accounts_StatusPrimarySetFormat", [item.Username]);
        _appendActivityLog(LocalizationService.Instance.Format("Str_Accounts_StatusPrimarySetFormat", item.Username));
        return true;
    }

    public int ApplyBatchAfkPreset()
    {
        if (_isLaunching()) return 0;

        var selectedTargets = AccountItems.Where(a => a.IsChecked).ToList();
        if (selectedTargets.Count == 0 && SelectedAccountItem is AccountItem selected)
        {
            selectedTargets.Add(selected);
        }

        if (selectedTargets.Count == 0)
        {
            _setLocalizedStatus("Str_Accounts_StatusSelectForAfk", Array.Empty<object?>());
            return 0;
        }

        var targets = new List<AccountItem>();
        foreach (var item in selectedTargets)
        {
            if (item.IsPrimary)
            {
                _appendActivityLog(LocalizationService.Instance.Format("Str_Accounts_LogBatchAfkSkippedPrimaryFormat", item.Username));
                continue;
            }
            targets.Add(item);
        }

        if (targets.Count == 0)
        {
            _setLocalizedStatus("Str_Accounts_StatusBatchAfkSkippedPrimary", Array.Empty<object?>());
            return 0;
        }

        foreach (var item in targets)
        {
            item.Account.RobloxSettings = RobloxClientSettingsProfile.CreateAfkLowPerfPreset();
            _accountStore?.Upsert(item.Account);
            item.Refresh();
        }

        _setLocalizedStatus("Str_Accounts_StatusBatchAfkAppliedFormat", [targets.Count]);
        _appendActivityLog(LocalizationService.Instance.Format("Str_Accounts_LogBatchAfkAppliedFormat", targets.Count));
        return targets.Count;
    }

    public void UpdateAccountSettings(AccountItem item, RobloxClientSettingsProfile? profile)
    {
        ArgumentNullException.ThrowIfNull(item);

        item.Account.RobloxSettings = profile is { HasOverrides: true }
            ? profile.Clone()
            : null;
        _accountStore?.Upsert(item.Account);
        item.Refresh();

        _setLocalizedStatus("Str_Accounts_StatusSavedAccountSettingsFormat", [item.Username, item.SettingsSummary]);
        _appendActivityLog(LocalizationService.Instance.Format("Str_Accounts_LogSavedAccountSettingsFormat", item.Username, item.SettingsSummary));
    }

    public int ImportAccountsFromMultiRoblox(string sourceDir)
    {
        int importedAccounts = 0;
        string accountsPath = Path.Combine(sourceDir, "accounts.dat");
        if (!File.Exists(accountsPath)) return 0;

        var sourceStore = new DpapiAccountStore(accountsPath);
        var existingUserIds = AccountItems.Where(a => a.UserId > 0).Select(a => a.UserId).ToHashSet();
        var existingIds = AccountItems.Select(a => a.Id).ToHashSet();

        foreach (var src in sourceStore.LoadAll())
        {
            if ((src.UserId > 0 && existingUserIds.Contains(src.UserId)) || existingIds.Contains(src.Id))
            {
                continue;
            }

            var imported = new RobloxAccount
            {
                Id = src.Id,
                Username = src.Username,
                DisplayName = string.IsNullOrWhiteSpace(src.DisplayName) ? src.Username : src.DisplayName,
                UserId = src.UserId,
                Cookie = src.Cookie,
                Notes = src.Notes,
                CreatedAt = src.CreatedAt,
                LastLaunchedAt = src.LastLaunchedAt,
                RobloxSettings = src.RobloxSettings?.Clone()
            };

            _accountStore?.Upsert(imported);
            Accounts.Add(imported);
            AccountItems.Add(new AccountItem(imported));
            if (imported.UserId > 0) existingUserIds.Add(imported.UserId);
            existingIds.Add(imported.Id);
            importedAccounts++;
        }

        if (importedAccounts > 0)
        {
            FilteredAccountItems.Refresh();
            SyncAccountRunningStates(_getRunningInstances());
            OnPropertyChanged(nameof(AccountCountText));
            ScheduleLoadAccountAvatars(AccountItems.ToList());
        }

        return importedAccounts;
    }

    public IReadOnlyList<string> GetCookieCandidatesForPreview()
    {
        var candidates = new List<string>();
        var seenIds = new HashSet<Guid>();

        void TryAdd(RobloxAccount? account)
        {
            if (account != null && seenIds.Add(account.Id) && !string.IsNullOrWhiteSpace(account.Cookie))
            {
                candidates.Add(account.Cookie);
            }
        }

        TryAdd(Accounts.FirstOrDefault(a => a.IsPrimary));
        TryAdd(_selectedAccountItem?.Account ?? _selectedAccount);
        foreach (var acc in Accounts)
        {
            TryAdd(acc);
        }

        return candidates;
    }

    public void SyncAccountRunningStates(IReadOnlyList<RunningRobloxInstance> instances)
    {
        foreach (var item in AccountItems)
        {
            RunningRobloxInstance? matched = instances
                .Where(inst =>
                    (inst.AccountId.HasValue && inst.AccountId.Value == item.Id) ||
                    (item.UserId > 0 && inst.UserId.HasValue && inst.UserId.Value == item.UserId) ||
                    (!string.IsNullOrWhiteSpace(inst.Username) &&
                     string.Equals(inst.Username, item.Username, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(inst =>
                    inst.AccountId.HasValue && inst.AccountId.Value == item.Id ? 0 :
                    (item.UserId > 0 && inst.UserId.HasValue && inst.UserId.Value == item.UserId ? 1 : 2))
                .ThenByDescending(inst => inst.IsFocused)
                .ThenBy(inst => inst.SlotIndex)
                .FirstOrDefault();

            item.UpdateRunningState(matched);
        }
    }

    private void ScheduleLoadAccountAvatars(IReadOnlyList<AccountItem> items)
    {
        if (Volatile.Read(ref _disposed) != 0 || items.Count == 0)
        {
            return;
        }

        var missingUserIds = new List<long>();
        var seen = new HashSet<long>();
        foreach (var item in items)
        {
            if (item.UserId <= 0)
            {
                continue;
            }

            if (_avatarUrlCache.TryGetValue(item.UserId, out string? cachedUrl))
            {
                item.AvatarUrl = cachedUrl;
                continue;
            }

            if (string.IsNullOrWhiteSpace(item.AvatarUrl) && seen.Add(item.UserId))
            {
                missingUserIds.Add(item.UserId);
            }
        }

        if (missingUserIds.Count == 0)
        {
            return;
        }

        try { _avatarLoadCts?.Cancel(); } catch { }
        try { _avatarLoadCts?.Dispose(); } catch { }
        var cts = new CancellationTokenSource();
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        _avatarLoadCts = cts;

        _ = FetchAccountAvatarsAsync(missingUserIds, cts.Token);
    }

    private async Task FetchAccountAvatarsAsync(IReadOnlyList<long> userIds, CancellationToken ct)
    {
        try
        {
            using IRobloxAuthService? ownedAuth = _injectedAuthService == null
                ? new RobloxAuthService(AppHttpClientFactory.Shared)
                : null;
            var auth = _injectedAuthService ?? ownedAuth!;

            var urls = await auth.GetAvatarThumbnailUrlsAsync(userIds, size: "150x150", isCircular: true, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested || Volatile.Read(ref _disposed) != 0 || urls.Count == 0)
            {
                return;
            }

            foreach (var (uid, url) in urls)
            {
                if (uid > 0 && !string.IsNullOrWhiteSpace(url))
                {
                    _avatarUrlCache[uid] = url;
                }
            }

            void Apply()
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                foreach (var item in AccountItems)
                {
                    if (item.UserId > 0 && urls.TryGetValue(item.UserId, out string? url))
                    {
                        item.AvatarUrl = url;
                    }
                }
            }

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                await dispatcher.InvokeAsync(Apply);
            }
            else
            {
                Apply();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Core.Logging.Logger.WarnStatic("AccountListViewModel", $"Failed to fetch account avatars: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try { _avatarLoadCts?.Cancel(); } catch { }
        try { _avatarLoadCts?.Dispose(); } catch { }
        _avatarLoadCts = null;
    }
}
