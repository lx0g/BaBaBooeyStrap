using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.Core.Launch;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Networking;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;

namespace BaBaBooeyStrap.App.ViewModels.Accounts;

public sealed class JoinTargetViewModel : ViewModelBase, IDisposable
{
    private sealed record UserPreviewInfo(
        long UserId,
        string Username,
        string DisplayName,
        string? AvatarUrl,
        string? FormattedLabel = null);

    private sealed record PrivateServerPreviewInfo(
        RobloxGameInfo GameInfo,
        long? OwnerUserId,
        string? OwnerName,
        string? OwnerAvatarUrl);

    private readonly IJoinTargetStore _joinTargetStore;
    private readonly IJsonManager<State>? _stateManager;
    private readonly IRobloxAuthService? _injectedAuthService;
    private readonly Action<string, object?[]> _setLocalizedStatus;
    private readonly Action<string> _appendActivityLog;
    private readonly Func<bool> _isLaunching;
    private readonly Func<IReadOnlyList<string>> _getCookieCandidates;

    private readonly ConcurrentDictionary<long, RobloxGameInfo?> _gameInfoCache = new();
    private readonly ConcurrentDictionary<string, PrivateServerPreviewInfo> _shareLinkPreviewCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, UserPreviewInfo> _userPreviewCache = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? _gameInfoCts;
    private SavedJoinTarget? _selectedSavedTarget;
    private string _targetName = string.Empty;
    private string _launchTargetInput = string.Empty;
    private string _launchJobId = string.Empty;
    private bool _isFollowUserTargetMode;
    private string _launchPlaceIdText = string.Empty;
    private string _launchShareLink = string.Empty;
    private string _resolvedGameName = string.Empty;
    private string _resolvedGamePlaceIdText = string.Empty;
    private string? _resolvedGameThumbnailUrl;
    private string? _resolvedOwnerAvatarUrl;
    private string _resolvedOwnerName = string.Empty;
    private bool _hasResolvedGameInfo;
    private bool _isResolvingGameInfo;
    private bool _isResolvedPreviewCircular;
    private long? _resolvedPlaceId;
    private long? _resolvedUserId;
    private long? _resolvedOwnerUserId;
    private int _isBackfillingTargets;
    private int _disposed;

    public JoinTargetViewModel(
        IJoinTargetStore joinTargetStore,
        IJsonManager<State>? stateManager,
        Action<string, object?[]> setLocalizedStatus,
        Action<string> appendActivityLog,
        Func<bool> isLaunching,
        Func<IReadOnlyList<string>> getCookieCandidates,
        IRobloxAuthService? authService = null)
    {
        _joinTargetStore = joinTargetStore ?? throw new ArgumentNullException(nameof(joinTargetStore));
        _stateManager = stateManager;
        _setLocalizedStatus = setLocalizedStatus ?? throw new ArgumentNullException(nameof(setLocalizedStatus));
        _appendActivityLog = appendActivityLog ?? throw new ArgumentNullException(nameof(appendActivityLog));
        _isLaunching = isLaunching ?? throw new ArgumentNullException(nameof(isLaunching));
        _getCookieCandidates = getCookieCandidates ?? throw new ArgumentNullException(nameof(getCookieCandidates));
        _injectedAuthService = authService;
    }

    public ObservableCollection<SavedJoinTarget> SavedTargets { get; } = new();

    public SavedJoinTarget? SelectedSavedTarget
    {
        get => _selectedSavedTarget;
        set
        {
            if (SetProperty(ref _selectedSavedTarget, value))
            {
                if (value is not null)
                {
                    TargetName = value.Name;
                    LaunchTargetInput = value.TargetInput;
                    LaunchJobId = value.JobId ?? string.Empty;
                    try
                    {
                        var parsed = RobloxLauncher.ParseTargetInput(value.TargetInput);
                        IsFollowUserTargetMode = parsed.Kind == LaunchTargetKind.FollowUser;
                    }
                    catch
                    {
                        IsFollowUserTargetMode = false;
                    }

                    if (value.PlaceId is > 0 && !string.IsNullOrWhiteSpace(value.GameName))
                    {
                        bool needsShareLinkRefresh = string.IsNullOrWhiteSpace(value.ThumbnailUrl) ||
                            (value.TargetInput.Contains("/share", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(value.OwnerAvatarUrl));
                        if (!needsShareLinkRefresh)
                        {
                            _gameInfoCts?.Cancel();
                            _gameInfoCts?.Dispose();
                            _gameInfoCts = null;
                        }

                        var info = new RobloxGameInfo(value.PlaceId.Value, 0, value.GameName, value.ThumbnailUrl);
                        if (!string.IsNullOrWhiteSpace(value.ThumbnailUrl) &&
                            string.IsNullOrWhiteSpace(value.OwnerName) &&
                            string.IsNullOrWhiteSpace(value.OwnerAvatarUrl))
                        {
                            _gameInfoCache.TryAdd(value.PlaceId.Value, info);
                        }
                        ApplyResolvedGameInfo(info, value.OwnerUserId, value.OwnerName, value.OwnerAvatarUrl);
                    }
                    else if (value.UserId is > 0 &&
                             !string.IsNullOrWhiteSpace(value.GameName) &&
                             !string.IsNullOrWhiteSpace(value.ThumbnailUrl))
                    {
                        _gameInfoCts?.Cancel();
                        _gameInfoCts?.Dispose();
                        _gameInfoCts = null;

                        var userInfo = new UserPreviewInfo(
                            value.UserId.Value,
                            value.Name,
                            value.GameName,
                            value.ThumbnailUrl,
                            FormattedLabel: value.GameName);
                        ApplyResolvedUserInfo(userInfo);
                    }
                }

                OnPropertyChanged(nameof(CanDeleteTarget));
            }
        }
    }

    public bool CanDeleteTarget => !_isLaunching() && ResolveTargetForDelete() != null;

    public bool IsFollowUserTargetMode
    {
        get => _isFollowUserTargetMode;
        set
        {
            if (SetProperty(ref _isFollowUserTargetMode, value))
            {
                OnPropertyChanged(nameof(TargetModeSelectedIndex));
                OnPropertyChanged(nameof(IsFollowUserModeSelected));
                OnPropertyChanged(nameof(IsGameServerTargetMode));
                OnPropertyChanged(nameof(IsJobIdInputVisible));
                OnPropertyChanged(nameof(TargetInputLabelText));
                OnPropertyChanged(nameof(TargetInputPlaceholderText));
                ScheduleResolveGameInfo(_launchTargetInput);
            }
        }
    }

    public int TargetModeSelectedIndex
    {
        get => _isFollowUserTargetMode ? 1 : 0;
        set => IsFollowUserTargetMode = value == 1;
    }

    public bool IsFollowUserModeSelected
    {
        get => _isFollowUserTargetMode;
        set
        {
            if (value)
            {
                IsFollowUserTargetMode = true;
            }
        }
    }

    public bool IsGameServerTargetMode
    {
        get => !_isFollowUserTargetMode;
        set
        {
            if (value)
            {
                IsFollowUserTargetMode = false;
            }
        }
    }

    public bool IsJobIdInputVisible => !_isFollowUserTargetMode;

    public string TargetInputLabelText => LocalizationService.Instance.GetString(
        _isFollowUserTargetMode ? "Str_Accounts_FollowUserInputLabel" : "Str_Accounts_TargetInputLabel");

    public string TargetInputPlaceholderText => LocalizationService.Instance.GetString(
        _isFollowUserTargetMode ? "Str_Accounts_FollowUserInputPlaceholder" : "Str_Accounts_TargetInputPlaceholder");

    public string TargetName
    {
        get => _targetName;
        set
        {
            if (SetProperty(ref _targetName, value ?? string.Empty))
            {
                if (_stateManager != null)
                {
                    _stateManager.Prop.LastTargetName = _targetName.Trim();
                }
                OnPropertyChanged(nameof(CanDeleteTarget));
            }
        }
    }

    public string LaunchTargetInput
    {
        get => _launchTargetInput;
        set
        {
            if (SetProperty(ref _launchTargetInput, value ?? string.Empty))
            {
                if (_stateManager != null)
                {
                    _stateManager.Prop.LastTargetInput = _launchTargetInput.Trim();
                }
                ScheduleResolveGameInfo(_launchTargetInput);
            }
        }
    }

    public string ResolvedGameName
    {
        get => _resolvedGameName;
        private set => SetProperty(ref _resolvedGameName, value);
    }

    public string ResolvedGamePlaceIdText
    {
        get => _resolvedGamePlaceIdText;
        private set => SetProperty(ref _resolvedGamePlaceIdText, value);
    }

    public string? ResolvedGameThumbnailUrl
    {
        get => _resolvedGameThumbnailUrl;
        private set => SetProperty(ref _resolvedGameThumbnailUrl, value);
    }

    public string? ResolvedOwnerAvatarUrl
    {
        get => _resolvedOwnerAvatarUrl;
        private set
        {
            if (SetProperty(ref _resolvedOwnerAvatarUrl, value))
            {
                OnPropertyChanged(nameof(HasResolvedOwnerAvatar));
            }
        }
    }

    public string ResolvedOwnerName
    {
        get => _resolvedOwnerName;
        private set => SetProperty(ref _resolvedOwnerName, value);
    }

    public bool HasResolvedOwnerAvatar => !string.IsNullOrWhiteSpace(_resolvedOwnerAvatarUrl);

    public bool HasResolvedGameInfo
    {
        get => _hasResolvedGameInfo;
        private set => SetProperty(ref _hasResolvedGameInfo, value);
    }

    public bool IsResolvingGameInfo
    {
        get => _isResolvingGameInfo;
        private set => SetProperty(ref _isResolvingGameInfo, value);
    }

    public bool IsResolvedPreviewCircular
    {
        get => _isResolvedPreviewCircular;
        private set => SetProperty(ref _isResolvedPreviewCircular, value);
    }

    public string LaunchJobId
    {
        get => _launchJobId;
        set
        {
            if (SetProperty(ref _launchJobId, value ?? string.Empty) && _stateManager != null)
            {
                _stateManager.Prop.LastJobId = _launchJobId.Trim();
            }
        }
    }

    public string LaunchPlaceIdText
    {
        get => _launchPlaceIdText;
        set => SetProperty(ref _launchPlaceIdText, value);
    }

    public string LaunchShareLink
    {
        get => _launchShareLink;
        set => SetProperty(ref _launchShareLink, value);
    }

    public void NotifyLaunchStateChanged()
    {
        OnPropertyChanged(nameof(CanDeleteTarget));
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        IReadOnlyList<SavedJoinTarget> targets = Array.Empty<SavedJoinTarget>();
        try
        {
            targets = await _joinTargetStore.LoadAllAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Core.Logging.Logger.WarnStatic("JoinTargetViewModel", $"Failed to load saved join targets: {ex.Message}");
            _appendActivityLog($"Failed to load saved join targets: {ex.Message}");
        }

        SavedTargets.Clear();
        foreach (var target in targets)
        {
            SavedTargets.Add(target);
        }
        OnPropertyChanged(nameof(CanDeleteTarget));
        RestoreSavedTargetState();
    }

    public void ReloadSavedTargets()
    {
        SavedTargets.Clear();
        try
        {
            foreach (var target in _joinTargetStore.LoadAll())
            {
                SavedTargets.Add(target);
            }
        }
        catch (Exception ex)
        {
            Core.Logging.Logger.WarnStatic("JoinTargetViewModel", $"Failed to load saved join targets: {ex.Message}");
            _appendActivityLog($"Failed to load saved join targets: {ex.Message}");
        }
        OnPropertyChanged(nameof(CanDeleteTarget));
    }

    public void RestoreSavedTargetState()
    {
        if (_stateManager == null) return;

        if (!string.IsNullOrWhiteSpace(_stateManager.Prop.LastTargetName))
        {
            _targetName = _stateManager.Prop.LastTargetName;
            OnPropertyChanged(nameof(TargetName));
        }

        if (!string.IsNullOrWhiteSpace(_stateManager.Prop.LastTargetInput))
        {
            _launchTargetInput = _stateManager.Prop.LastTargetInput;
            OnPropertyChanged(nameof(LaunchTargetInput));
            try
            {
                var parsed = RobloxLauncher.ParseTargetInput(_launchTargetInput);
                if (parsed.Kind == LaunchTargetKind.FollowUser)
                {
                    IsFollowUserTargetMode = true;
                }
            }
            catch { }
            ScheduleResolveGameInfo(_launchTargetInput);
        }

        if (!string.IsNullOrWhiteSpace(_stateManager.Prop.LastJobId))
        {
            _launchJobId = _stateManager.Prop.LastJobId;
            OnPropertyChanged(nameof(LaunchJobId));
        }
    }

    public void PersistLastTargetState()
    {
        if (_stateManager == null) return;
        _stateManager.Prop.LastTargetName = _targetName.Trim();
        _stateManager.Prop.LastTargetInput = _launchTargetInput.Trim();
        _stateManager.Prop.LastJobId = _launchJobId.Trim();
    }

    public void RefreshLocalizedProperties()
    {
        OnPropertyChanged(nameof(TargetInputLabelText));
        OnPropertyChanged(nameof(TargetInputPlaceholderText));
    }

    public SavedJoinTarget? ResolveTargetForDelete()
    {
        if (SelectedSavedTarget != null)
        {
            return SelectedSavedTarget;
        }

        string trimmed = _targetName.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return null;
        }

        return SavedTargets.FirstOrDefault(t =>
            string.Equals(t.Name, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    public bool SaveCurrentJoinTarget()
    {
        string name = TargetName.Trim();
        string targetInput = LaunchTargetInput.Trim();
        string? jobId = string.IsNullOrWhiteSpace(LaunchJobId) ? null : LaunchJobId.Trim();

        if (string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(ResolvedGameName))
        {
            name = ResolvedGameName.Trim();
            TargetName = name;
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            _setLocalizedStatus("Str_Accounts_StatusSelectTargetName", Array.Empty<object?>());
            return false;
        }

        string savedTargetInput;
        string? savedJobId;
        LaunchTarget parsedSaved;
        try
        {
            if (_isFollowUserTargetMode)
            {
                savedTargetInput = RobloxLauncher.BuildEffectiveTargetInput(targetInput, null, followUserMode: true);
                parsedSaved = RobloxLauncher.ParseTargetInput(savedTargetInput, followUserMode: true);
                savedJobId = null;
            }
            else
            {
                parsedSaved = RobloxLauncher.ParseTargetInput(targetInput, followUserMode: false);
                savedTargetInput = targetInput;
                savedJobId = parsedSaved.Kind == LaunchTargetKind.FollowUser ? null : jobId;
            }
        }
        catch (Exception ex)
        {
            _setLocalizedStatus("Str_Accounts_StatusInvalidTarget", Array.Empty<object?>());
            _appendActivityLog(LocalizationService.Instance.Format("Str_Accounts_LogSaveTargetFailedFormat", ex.Message));
            return false;
        }

        bool isUserTarget = parsedSaved.Kind == LaunchTargetKind.FollowUser;
        long? resolvedPlaceForSave = isUserTarget ? null : (_resolvedPlaceId ?? parsedSaved.PlaceId);
        long? resolvedUserForSave = isUserTarget ? (_resolvedUserId ?? parsedSaved.UserId) : null;
        long? resolvedOwnerUserForSave = isUserTarget ? null : _resolvedOwnerUserId;
        string? resolvedOwnerNameForSave = isUserTarget || string.IsNullOrWhiteSpace(_resolvedOwnerName) ? null : _resolvedOwnerName;
        string? resolvedOwnerAvatarForSave = isUserTarget || string.IsNullOrWhiteSpace(_resolvedOwnerAvatarUrl) ? null : _resolvedOwnerAvatarUrl;

        var existing = SavedTargets.FirstOrDefault(t =>
            string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

        SavedJoinTarget saved;
        if (existing != null)
        {
            existing.Name = name;
            existing.TargetInput = savedTargetInput;
            existing.JobId = savedJobId;
            existing.PlaceId = isUserTarget ? null : (resolvedPlaceForSave ?? existing.PlaceId);
            existing.UserId = isUserTarget ? (resolvedUserForSave ?? existing.UserId) : null;
            existing.GameName = !string.IsNullOrWhiteSpace(_resolvedGameName) ? _resolvedGameName : existing.GameName;
            existing.ThumbnailUrl = !string.IsNullOrWhiteSpace(_resolvedGameThumbnailUrl) ? _resolvedGameThumbnailUrl : existing.ThumbnailUrl;
            existing.OwnerUserId = isUserTarget ? null : (resolvedOwnerUserForSave ?? existing.OwnerUserId);
            existing.OwnerName = isUserTarget ? null : (resolvedOwnerNameForSave ?? existing.OwnerName);
            existing.OwnerAvatarUrl = isUserTarget ? null : (resolvedOwnerAvatarForSave ?? existing.OwnerAvatarUrl);
            existing.UpdatedAt = DateTimeOffset.UtcNow;
            saved = existing;
            int idx = SavedTargets.IndexOf(existing);
            if (idx >= 0)
            {
                SavedTargets[idx] = existing;
            }
        }
        else
        {
            saved = new SavedJoinTarget
            {
                Name = name,
                TargetInput = savedTargetInput,
                JobId = savedJobId,
                PlaceId = resolvedPlaceForSave,
                UserId = resolvedUserForSave,
                GameName = string.IsNullOrWhiteSpace(_resolvedGameName) ? null : _resolvedGameName,
                ThumbnailUrl = string.IsNullOrWhiteSpace(_resolvedGameThumbnailUrl) ? null : _resolvedGameThumbnailUrl,
                OwnerUserId = resolvedOwnerUserForSave,
                OwnerName = resolvedOwnerNameForSave,
                OwnerAvatarUrl = resolvedOwnerAvatarForSave,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            SavedTargets.Add(saved);
        }

        _joinTargetStore.Upsert(saved);
        SelectedSavedTarget = saved;
        OnPropertyChanged(nameof(CanDeleteTarget));

        _setLocalizedStatus("Str_Accounts_StatusSavedTargetFormat", [saved.Name]);
        _appendActivityLog(LocalizationService.Instance.Format("Str_Accounts_LogSavedTargetFormat", saved.Name, saved.TargetInput));
        return true;
    }

    public bool DeleteSelectedJoinTarget()
    {
        if (ResolveTargetForDelete() is not SavedJoinTarget selected)
        {
            _setLocalizedStatus("Str_Accounts_StatusSelectTargetToDelete", Array.Empty<object?>());
            return false;
        }

        _joinTargetStore.Delete(selected.Id);
        string deletedName = selected.Name;
        SavedTargets.Remove(selected);
        if (ReferenceEquals(SelectedSavedTarget, selected))
        {
            SelectedSavedTarget = null;
        }

        if (string.Equals(_targetName.Trim(), deletedName, StringComparison.OrdinalIgnoreCase))
        {
            TargetName = string.Empty;
        }

        OnPropertyChanged(nameof(CanDeleteTarget));
        _setLocalizedStatus("Str_Accounts_StatusDeletedTargetFormat", [deletedName]);
        _appendActivityLog(LocalizationService.Instance.Format("Str_Accounts_LogDeletedTargetFormat", deletedName));
        return true;
    }

    public int ImportTargetsFromMultiRoblox(string sourceDir)
    {
        int importedTargets = 0;
        string targetsPath = Path.Combine(sourceDir, "targets.json");
        if (!File.Exists(targetsPath)) return 0;

        var sourceTargets = new JoinTargetStore(targetsPath).LoadAll();
        var existingNames = SavedTargets.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingIds = SavedTargets.Select(t => t.Id).ToHashSet();

        foreach (var target in sourceTargets)
        {
            if (existingNames.Contains(target.Name) || existingIds.Contains(target.Id))
            {
                continue;
            }

            var importedTarget = new SavedJoinTarget
            {
                Id = target.Id,
                Name = target.Name,
                TargetInput = target.TargetInput,
                JobId = target.JobId,
                UpdatedAt = target.UpdatedAt
            };
            _joinTargetStore.Upsert(importedTarget);
            SavedTargets.Add(importedTarget);
            existingNames.Add(importedTarget.Name);
            existingIds.Add(importedTarget.Id);
            importedTargets++;
        }

        if (importedTargets > 0)
        {
            OnPropertyChanged(nameof(CanDeleteTarget));
        }

        return importedTargets;
    }

    public string ResolveEffectiveTargetInput()
    {
        if (!string.IsNullOrWhiteSpace(_launchTargetInput))
        {
            return RobloxLauncher.BuildEffectiveTargetInput(_launchTargetInput, _launchJobId, _isFollowUserTargetMode);
        }

        if (!string.IsNullOrWhiteSpace(_launchShareLink))
        {
            string share = _launchShareLink.Trim();
            string normalizedShare = share.Contains("/share", StringComparison.OrdinalIgnoreCase) || share.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? share
                : $"https://www.roblox.com/share?code={Uri.EscapeDataString(share)}&type=Server";
            return RobloxLauncher.BuildEffectiveTargetInput(normalizedShare, null);
        }

        if (!string.IsNullOrWhiteSpace(_launchPlaceIdText))
        {
            return RobloxLauncher.BuildEffectiveTargetInput(_launchPlaceIdText, _launchJobId);
        }

        return RobloxLauncher.BuildEffectiveTargetInput(string.Empty, _launchJobId, _isFollowUserTargetMode);
    }

    internal void ScheduleResolveGameInfo(string rawInput)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _gameInfoCts?.Cancel();
        _gameInfoCts?.Dispose();
        _gameInfoCts = null;

        if (string.IsNullOrWhiteSpace(rawInput))
        {
            ClearResolvedGameInfo();
            return;
        }

        LaunchTarget? parsed = null;
        try
        {
            parsed = RobloxLauncher.ParseTargetInput(rawInput.Trim(), followUserMode: _isFollowUserTargetMode);
        }
        catch
        {
            parsed = null;
        }

        if (parsed == null)
        {
            ClearResolvedGameInfo();
            return;
        }

        if (parsed.Kind == LaunchTargetKind.FollowUser)
        {
            long? targetUid = parsed.UserId is > 0 ? parsed.UserId : null;
            string? targetUsername = !string.IsNullOrWhiteSpace(parsed.Username) ? parsed.Username.Trim().TrimStart('@') : null;
            if (!targetUid.HasValue && string.IsNullOrWhiteSpace(targetUsername))
            {
                ClearResolvedGameInfo();
                return;
            }

            string cacheKey = targetUid.HasValue ? $"id:{targetUid.Value}" : $"name:{targetUsername}";
            if (_userPreviewCache.TryGetValue(cacheKey, out var cachedUser))
            {
                ApplyResolvedUserInfo(cachedUser);
                return;
            }

            var userCts = new CancellationTokenSource();
            _gameInfoCts = userCts;
            var userSyncContext = SynchronizationContext.Current;
            _ = ResolveUserPreviewDebouncedAsync(targetUid, targetUsername, cacheKey, userSyncContext, userCts.Token);
            return;
        }

        if (parsed.Kind == LaunchTargetKind.ShareLink && !string.IsNullOrWhiteSpace(parsed.ShareCode))
        {
            string shareCode = parsed.ShareCode.Trim();
            if (_shareLinkPreviewCache.TryGetValue(shareCode, out var cachedShare))
            {
                ApplyResolvedGameInfo(
                    cachedShare.GameInfo,
                    cachedShare.OwnerUserId,
                    cachedShare.OwnerName,
                    cachedShare.OwnerAvatarUrl);
                return;
            }

            var cookies = _getCookieCandidates();
            if (cookies.Count == 0)
            {
                ClearResolvedGameInfo();
                return;
            }

            var shareCts = new CancellationTokenSource();
            _gameInfoCts = shareCts;
            var shareSyncContext = SynchronizationContext.Current;
            _ = ResolveShareLinkPreviewDebouncedAsync(shareCode, cookies, shareSyncContext, shareCts.Token);
            return;
        }

        if (parsed.PlaceId is not > 0)
        {
            ClearResolvedGameInfo();
            return;
        }

        long placeId = parsed.PlaceId.Value;
        if (_gameInfoCache.TryGetValue(placeId, out var cached))
        {
            ApplyResolvedGameInfo(cached);
            return;
        }

        var cts = new CancellationTokenSource();
        _gameInfoCts = cts;
        var syncContext = SynchronizationContext.Current;
        _ = ResolveGameInfoDebouncedAsync(placeId, syncContext, cts.Token);
    }

    private async Task ResolveShareLinkPreviewDebouncedAsync(
        string shareCode,
        IReadOnlyList<string> cookies,
        SynchronizationContext? syncContext,
        CancellationToken ct)
    {
        void PostToCaller(Action action)
        {
            if (syncContext != null)
            {
                syncContext.Post(_ => action(), null);
            }
            else
            {
                action();
            }
        }

        try
        {
            await Task.Delay(350, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;
            PostToCaller(() =>
            {
                if (!ct.IsCancellationRequested)
                {
                    IsResolvingGameInfo = true;
                }
            });

            PrivateServerPreviewInfo? preview;
            if (_injectedAuthService != null)
            {
                preview = await ResolveShareLinkPreviewCoreAsync(_injectedAuthService, shareCode, cookies, ct).ConfigureAwait(false);
            }
            else
            {
                using var auth = new RobloxAuthService(AppHttpClientFactory.Shared);
                preview = await ResolveShareLinkPreviewCoreAsync(auth, shareCode, cookies, ct).ConfigureAwait(false);
            }

            if (ct.IsCancellationRequested) return;

            if (preview != null)
            {
                _shareLinkPreviewCache[shareCode] = preview;
            }

            PostToCaller(() =>
            {
                if (!ct.IsCancellationRequested)
                {
                    if (preview != null)
                    {
                        ApplyResolvedGameInfo(
                            preview.GameInfo,
                            preview.OwnerUserId,
                            preview.OwnerName,
                            preview.OwnerAvatarUrl);
                    }
                    else
                    {
                        ClearResolvedGameInfo();
                    }
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            PostToCaller(() =>
            {
                if (!ct.IsCancellationRequested)
                {
                    ClearResolvedGameInfo();
                }
            });
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                PostToCaller(() =>
                {
                    if (!ct.IsCancellationRequested)
                    {
                        IsResolvingGameInfo = false;
                    }
                });
            }
        }
    }

    private static async Task<PrivateServerPreviewInfo?> ResolveShareLinkPreviewCoreAsync(
        IRobloxAuthService auth,
        string shareCode,
        IReadOnlyList<string> cookies,
        CancellationToken ct)
    {
        ResolvedShareLink? resolved = null;
        foreach (string cookie in cookies)
        {
            if (string.IsNullOrWhiteSpace(cookie)) continue;
            try
            {
                resolved = await auth.ResolveShareLinkAsync(cookie, shareCode, ct).ConfigureAwait(false);
                if (resolved.PlaceId > 0)
                {
                    break;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Try next candidate cookie
            }
        }

        if (resolved == null || resolved.PlaceId <= 0)
        {
            return null;
        }

        var gameInfoTask = auth.GetGameInfoByPlaceIdAsync(resolved.PlaceId, ct);
        Task<string?> avatarTask = resolved.OwnerUserId is > 0
            ? auth.GetAvatarThumbnailUrlAsync(resolved.OwnerUserId.Value, "150x150", isCircular: true, ct)
            : Task.FromResult<string?>(null);
        Task<AuthenticatedUser?> ownerUserTask = resolved.OwnerUserId is > 0 && string.IsNullOrWhiteSpace(resolved.OwnerName)
            ? auth.GetUserByIdAsync(resolved.OwnerUserId.Value, ct)
            : Task.FromResult<AuthenticatedUser?>(null);

        await Task.WhenAll(gameInfoTask, avatarTask, ownerUserTask).ConfigureAwait(false);

        var gameInfo = (await gameInfoTask.ConfigureAwait(false))
            ?? new RobloxGameInfo(resolved.PlaceId, resolved.UniverseId ?? 0, $"Place {resolved.PlaceId}", null);
        var ownerUser = await ownerUserTask.ConfigureAwait(false);
        string? ownerName = !string.IsNullOrWhiteSpace(resolved.OwnerName)
            ? resolved.OwnerName
            : FormatOwnerDisplayName(ownerUser);
        string? avatarUrl = await avatarTask.ConfigureAwait(false);

        return new PrivateServerPreviewInfo(gameInfo, resolved.OwnerUserId, ownerName, avatarUrl);
    }

    private static string? FormatOwnerDisplayName(AuthenticatedUser? user)
    {
        if (user == null) return null;
        if (!string.IsNullOrWhiteSpace(user.DisplayName) &&
            !string.IsNullOrWhiteSpace(user.Name) &&
            !string.Equals(user.DisplayName, user.Name, StringComparison.OrdinalIgnoreCase))
        {
            return $"{user.DisplayName} (@{user.Name})";
        }
        return !string.IsNullOrWhiteSpace(user.Name) ? $"@{user.Name}" : user.DisplayName;
    }

    private async Task ResolveUserPreviewDebouncedAsync(
        long? userId,
        string? username,
        string cacheKey,
        SynchronizationContext? syncContext,
        CancellationToken ct)
    {
        void PostToCaller(Action action)
        {
            if (syncContext != null)
            {
                syncContext.Post(_ => action(), null);
            }
            else
            {
                action();
            }
        }

        try
        {
            await Task.Delay(350, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;
            PostToCaller(() =>
            {
                if (!ct.IsCancellationRequested)
                {
                    IsResolvingGameInfo = true;
                }
            });

            UserPreviewInfo? info;
            if (_injectedAuthService != null)
            {
                info = await ResolveUserPreviewCoreAsync(_injectedAuthService, userId, username, ct).ConfigureAwait(false);
            }
            else
            {
                using var auth = new RobloxAuthService(AppHttpClientFactory.Shared);
                info = await ResolveUserPreviewCoreAsync(auth, userId, username, ct).ConfigureAwait(false);
            }

            if (ct.IsCancellationRequested) return;

            if (info != null)
            {
                _userPreviewCache[cacheKey] = info;
                _userPreviewCache[$"id:{info.UserId}"] = info;
                if (!string.IsNullOrWhiteSpace(info.Username))
                {
                    _userPreviewCache[$"name:{info.Username}"] = info;
                }
            }

            PostToCaller(() =>
            {
                if (!ct.IsCancellationRequested)
                {
                    ApplyResolvedUserInfo(info);
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            PostToCaller(() =>
            {
                if (!ct.IsCancellationRequested)
                {
                    ClearResolvedGameInfo();
                }
            });
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                PostToCaller(() =>
                {
                    if (!ct.IsCancellationRequested)
                    {
                        IsResolvingGameInfo = false;
                    }
                });
            }
        }
    }

    private static async Task<UserPreviewInfo?> ResolveUserPreviewCoreAsync(
        IRobloxAuthService auth,
        long? userId,
        string? username,
        CancellationToken ct)
    {
        long resolvedUid = userId ?? 0;
        if (resolvedUid <= 0)
        {
            if (string.IsNullOrWhiteSpace(username)) return null;
            resolvedUid = await auth.ResolveUserIdByUsernameAsync(username, ct).ConfigureAwait(false);
        }

        if (resolvedUid <= 0) return null;

        var userTask = auth.GetUserByIdAsync(resolvedUid, ct);
        var avatarTask = auth.GetAvatarThumbnailUrlAsync(resolvedUid, "150x150", isCircular: true, ct);
        await Task.WhenAll(userTask, avatarTask).ConfigureAwait(false);

        AuthenticatedUser? user = await userTask.ConfigureAwait(false);
        string? avatarUrl = await avatarTask.ConfigureAwait(false);

        string finalUsername = !string.IsNullOrWhiteSpace(user?.Name)
            ? user!.Name
            : (!string.IsNullOrWhiteSpace(username) ? username.Trim() : $"User{resolvedUid}");
        string finalDisplayName = !string.IsNullOrWhiteSpace(user?.DisplayName)
            ? user!.DisplayName
            : finalUsername;

        return new UserPreviewInfo(resolvedUid, finalUsername, finalDisplayName, avatarUrl);
    }

    public async Task BackfillMissingTargetThumbnailsAsync(CancellationToken ct = default)
    {
        if (Interlocked.CompareExchange(ref _isBackfillingTargets, 1, 0) != 0)
        {
            return;
        }

        var syncContext = SynchronizationContext.Current;
        void PostToUi(Action action)
        {
            if (syncContext != null)
            {
                syncContext.Post(_ => action(), null);
            }
            else if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
            {
                Application.Current.Dispatcher.BeginInvoke(action);
            }
            else
            {
                action();
            }
        }

        try
        {
            var candidates = SavedTargets
                .Where(t => string.IsNullOrWhiteSpace(t.ThumbnailUrl) ||
                            (!t.UserId.HasValue && !t.PlaceId.HasValue) ||
                            (t.TargetInput.Contains("/share", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(t.OwnerAvatarUrl)))
                .ToList();

            if (candidates.Count == 0)
            {
                return;
            }

            IRobloxAuthService? ownedAuth = _injectedAuthService == null
                ? new RobloxAuthService(AppHttpClientFactory.Shared)
                : null;
            var auth = _injectedAuthService ?? ownedAuth!;

            try
            {
                foreach (var target in candidates)
                {
                    if (ct.IsCancellationRequested) break;

                    LaunchTarget parsed;
                    try
                    {
                        parsed = RobloxLauncher.ParseTargetInput(target.TargetInput, followUserMode: false);
                    }
                    catch
                    {
                        continue;
                    }

                    bool changed = false;
                    if (parsed.Kind == LaunchTargetKind.FollowUser)
                    {
                        try
                        {
                            var info = await ResolveUserPreviewCoreAsync(auth, parsed.UserId, parsed.Username, ct).ConfigureAwait(false);
                            if (info != null)
                            {
                                string formattedName = FormatUserPreviewName(info);
                                target.UserId = info.UserId;
                                target.PlaceId = null;
                                if (string.IsNullOrWhiteSpace(target.GameName))
                                {
                                    target.GameName = formattedName;
                                }
                                if (!string.IsNullOrWhiteSpace(info.AvatarUrl))
                                {
                                    target.ThumbnailUrl = info.AvatarUrl;
                                }
                                changed = true;
                            }
                        }
                        catch { }
                    }
                    else if (parsed.Kind == LaunchTargetKind.ShareLink && !string.IsNullOrWhiteSpace(parsed.ShareCode))
                    {
                        var cookies = _getCookieCandidates();
                        if (cookies.Count > 0)
                        {
                            try
                            {
                                var preview = await ResolveShareLinkPreviewCoreAsync(auth, parsed.ShareCode, cookies, ct).ConfigureAwait(false);
                                if (preview != null)
                                {
                                    target.PlaceId = preview.GameInfo.PlaceId;
                                    if (string.IsNullOrWhiteSpace(target.GameName))
                                    {
                                        target.GameName = preview.GameInfo.Name;
                                    }
                                    if (!string.IsNullOrWhiteSpace(preview.GameInfo.ThumbnailUrl))
                                    {
                                        target.ThumbnailUrl = preview.GameInfo.ThumbnailUrl;
                                    }
                                    if (preview.OwnerUserId is > 0)
                                    {
                                        target.OwnerUserId = preview.OwnerUserId;
                                    }
                                    if (!string.IsNullOrWhiteSpace(preview.OwnerName))
                                    {
                                        target.OwnerName = preview.OwnerName;
                                    }
                                    if (!string.IsNullOrWhiteSpace(preview.OwnerAvatarUrl))
                                    {
                                        target.OwnerAvatarUrl = preview.OwnerAvatarUrl;
                                    }
                                    changed = true;
                                }
                            }
                            catch { }
                        }
                    }
                    else if (parsed.PlaceId is > 0 && string.IsNullOrWhiteSpace(target.ThumbnailUrl))
                    {
                        try
                        {
                            var gameInfo = await auth.GetGameInfoByPlaceIdAsync(parsed.PlaceId.Value, ct).ConfigureAwait(false);
                            if (gameInfo != null)
                            {
                                target.PlaceId = gameInfo.PlaceId;
                                if (string.IsNullOrWhiteSpace(target.GameName))
                                {
                                    target.GameName = gameInfo.Name;
                                }
                                if (!string.IsNullOrWhiteSpace(gameInfo.ThumbnailUrl))
                                {
                                    target.ThumbnailUrl = gameInfo.ThumbnailUrl;
                                }
                                changed = true;
                            }
                        }
                        catch { }
                    }

                    if (changed)
                    {
                        _joinTargetStore.Upsert(target);
                        var captured = target;
                        PostToUi(() =>
                        {
                            int idx = SavedTargets.IndexOf(captured);
                            if (idx >= 0)
                            {
                                SavedTargets[idx] = captured;
                            }

                            if (SelectedSavedTarget?.Id == captured.Id)
                            {
                                _selectedSavedTarget = captured;
                                OnPropertyChanged(nameof(SelectedSavedTarget));
                                if (captured.UserId is > 0 && !string.IsNullOrWhiteSpace(captured.GameName))
                                {
                                    ApplyResolvedUserInfo(new UserPreviewInfo(
                                        captured.UserId.Value,
                                        captured.Name,
                                        captured.GameName,
                                        captured.ThumbnailUrl,
                                        FormattedLabel: captured.GameName));
                                }
                                else if (captured.PlaceId is > 0 && !string.IsNullOrWhiteSpace(captured.GameName))
                                {
                                    ApplyResolvedGameInfo(
                                        new RobloxGameInfo(captured.PlaceId.Value, 0, captured.GameName, captured.ThumbnailUrl),
                                        captured.OwnerUserId,
                                        captured.OwnerName,
                                        captured.OwnerAvatarUrl);
                                }
                            }
                        });
                    }
                }
            }
            finally
            {
                ownedAuth?.Dispose();
            }
        }
        finally
        {
            Interlocked.Exchange(ref _isBackfillingTargets, 0);
        }
    }

    private async Task ResolveGameInfoDebouncedAsync(long placeId, SynchronizationContext? syncContext, CancellationToken ct)
    {
        void PostToCaller(Action action)
        {
            if (syncContext != null)
            {
                syncContext.Post(_ => action(), null);
            }
            else
            {
                action();
            }
        }

        try
        {
            await Task.Delay(350, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;
            PostToCaller(() =>
            {
                if (!ct.IsCancellationRequested)
                {
                    IsResolvingGameInfo = true;
                }
            });

            RobloxGameInfo? info;
            if (_injectedAuthService != null)
            {
                info = await _injectedAuthService.GetGameInfoByPlaceIdAsync(placeId, ct).ConfigureAwait(false);
            }
            else
            {
                using var auth = new RobloxAuthService(AppHttpClientFactory.Shared);
                info = await auth.GetGameInfoByPlaceIdAsync(placeId, ct).ConfigureAwait(false);
            }

            if (ct.IsCancellationRequested) return;

            if (info != null)
            {
                _gameInfoCache[placeId] = info;
            }

            PostToCaller(() =>
            {
                if (!ct.IsCancellationRequested)
                {
                    ApplyResolvedGameInfo(info);
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            PostToCaller(() =>
            {
                if (!ct.IsCancellationRequested)
                {
                    ClearResolvedGameInfo();
                }
            });
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                PostToCaller(() =>
                {
                    if (!ct.IsCancellationRequested)
                    {
                        IsResolvingGameInfo = false;
                    }
                });
            }
        }
    }

    private void ApplyResolvedGameInfo(
        RobloxGameInfo? info,
        long? ownerUserId = null,
        string? ownerName = null,
        string? ownerAvatarUrl = null)
    {
        if (info == null)
        {
            ClearResolvedGameInfo();
            return;
        }

        _resolvedPlaceId = info.PlaceId;
        _resolvedUserId = null;
        _resolvedOwnerUserId = ownerUserId;
        IsResolvedPreviewCircular = false;
        ResolvedGameName = info.Name;
        ResolvedOwnerName = ownerName ?? string.Empty;
        ResolvedOwnerAvatarUrl = string.IsNullOrWhiteSpace(ownerAvatarUrl) ? null : ownerAvatarUrl;
        ResolvedGamePlaceIdText = !string.IsNullOrWhiteSpace(ownerName)
            ? LocalizationService.Instance.Format("Str_Accounts_PrivateServerSubtitleFormat", ownerName, info.PlaceId)
            : LocalizationService.Instance.Format("Str_Accounts_PlaceIdFormat", info.PlaceId);
        ResolvedGameThumbnailUrl = info.ThumbnailUrl;
        HasResolvedGameInfo = true;
    }

    private void ApplyResolvedUserInfo(UserPreviewInfo? info)
    {
        if (info == null)
        {
            ClearResolvedGameInfo();
            return;
        }

        _resolvedPlaceId = null;
        _resolvedUserId = info.UserId;
        _resolvedOwnerUserId = null;
        ResolvedOwnerName = string.Empty;
        ResolvedOwnerAvatarUrl = null;
        IsResolvedPreviewCircular = true;
        ResolvedGameName = !string.IsNullOrWhiteSpace(info.FormattedLabel)
            ? info.FormattedLabel!
            : FormatUserPreviewName(info);
        ResolvedGamePlaceIdText = LocalizationService.Instance.Format("Str_Accounts_UserIdFormat", info.UserId);
        ResolvedGameThumbnailUrl = info.AvatarUrl;
        HasResolvedGameInfo = true;
    }

    private static string FormatUserPreviewName(UserPreviewInfo info) =>
        !string.IsNullOrWhiteSpace(info.DisplayName) &&
        !string.Equals(info.DisplayName, info.Username, StringComparison.OrdinalIgnoreCase)
            ? $"{info.DisplayName} (@{info.Username})"
            : $"@{info.Username}";

    private void ClearResolvedGameInfo()
    {
        _resolvedPlaceId = null;
        _resolvedUserId = null;
        _resolvedOwnerUserId = null;
        IsResolvedPreviewCircular = false;
        ResolvedGameName = string.Empty;
        ResolvedGamePlaceIdText = string.Empty;
        ResolvedGameThumbnailUrl = null;
        ResolvedOwnerName = string.Empty;
        ResolvedOwnerAvatarUrl = null;
        HasResolvedGameInfo = false;
        IsResolvingGameInfo = false;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try { _gameInfoCts?.Cancel(); } catch { }
        try { _gameInfoCts?.Dispose(); } catch { }
        _gameInfoCts = null;
    }
}
