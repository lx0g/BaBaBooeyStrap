using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Xml;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.App.ViewModels;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Bootstrapper.Mods;
using BaBaBooeyStrap.Bootstrapper.Mods.Presets;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.FastFlags;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Matchmaking;
using BaBaBooeyStrap.Integrations.Window;
using BaBaBooeyStrap.MultiInstance;
using Wpf.Ui.Appearance;

namespace BaBaBooeyStrap.App.Bridge;

public sealed class UiBridgeDispatcher : IDisposable
{
    private const int MaxUndoDepth = 32;

    private readonly MainWindowViewModel _vm;
    private readonly IJsonManager<Settings> _settingsManager;
    private readonly IJsonManager<State> _stateManager;
    private readonly IPaths _paths;
    private readonly Func<bool> _needsOnboardingProvider;
    private readonly Action? _onLaunchRequested;
    private readonly Action<string>? _onWindowAction;
    private readonly Func<string, string, string?>? _onPickFile;
    private readonly Func<RobloxAccount?>? _onOpenAddAccount;
    private readonly Func<string?, RobloxAccount?>? _onOpenUpdateCookie;
    private readonly Func<AccountItem, bool>? _onOpenAccountSettings;
    private readonly Action<string, string, int?, long?, string?>? _onCompleteOnboarding;
    private readonly Action? _onSyncHostVisuals;
    private readonly Action? _onUiReady;
    private readonly Func<bool, Task>? _onSyncCompanionHud;
    private readonly Action<bool>? _onSetTrayIconVisible;
    private readonly Action<bool>? _onSetBackgroundPrefetchEnabled;
    private readonly Action<bool>? _onSetDeveloperMode;
    private readonly Action<AppUpdateInfo>? _onOpenUpdateDialog;
    private readonly IWasapiAudioController? _audioController;

    private sealed record UndoField(JsonElement Before, JsonElement After);
    private readonly List<(string UndoId, Dictionary<string, UndoField> Fields)> _undoStack = [];
    private readonly object _undoLock = new();
    private readonly ConcurrentDictionary<int, bool> _mutedPids = new();
    private readonly System.Threading.Timer? _liveTickTimer;
    private readonly object _syncDebounceLock = new();
    private CancellationTokenSource? _syncDebounceCts;
    private AppUpdateInfo? _latestUpdateInfo;
    private bool _disposed;

    public event EventHandler<RpcEvent>? EventRaised;

    public UiBridgeDispatcher(
        MainWindowViewModel viewModel,
        IJsonManager<Settings> settingsManager,
        IJsonManager<State> stateManager,
        IPaths? paths = null,
        Func<bool>? needsOnboardingProvider = null,
        Action? onLaunchRequested = null,
        Action<string>? onWindowAction = null,
        Func<string, string, string?>? onPickFile = null,
        Func<RobloxAccount?>? onOpenAddAccount = null,
        Func<string?, RobloxAccount?>? onOpenUpdateCookie = null,
        Func<AccountItem, bool>? onOpenAccountSettings = null,
        Action<string, string, int?, long?, string?>? onCompleteOnboarding = null,
        Action? onSyncHostVisuals = null,
        Action? onUiReady = null,
        Func<bool, Task>? onSyncCompanionHud = null,
        Action<bool>? onSetTrayIconVisible = null,
        Action<bool>? onSetBackgroundPrefetchEnabled = null,
        Action<bool>? onSetDeveloperMode = null,
        Action<AppUpdateInfo>? onOpenUpdateDialog = null,
        IWasapiAudioController? audioController = null)
    {
        _vm = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        _stateManager = stateManager ?? throw new ArgumentNullException(nameof(stateManager));
        _paths = paths ?? Paths.Current;
        _needsOnboardingProvider = needsOnboardingProvider ?? DefaultNeedsOnboarding;
        _onLaunchRequested = onLaunchRequested;
        _onWindowAction = onWindowAction;
        _onPickFile = onPickFile;
        _onOpenAddAccount = onOpenAddAccount;
        _onOpenUpdateCookie = onOpenUpdateCookie;
        _onOpenAccountSettings = onOpenAccountSettings;
        _onCompleteOnboarding = onCompleteOnboarding;
        _onSyncHostVisuals = onSyncHostVisuals;
        _onUiReady = onUiReady;
        _onSyncCompanionHud = onSyncCompanionHud;
        _onSetTrayIconVisible = onSetTrayIconVisible;
        _onSetBackgroundPrefetchEnabled = onSetBackgroundPrefetchEnabled;
        _onSetDeveloperMode = onSetDeveloperMode;
        _onOpenUpdateDialog = onOpenUpdateDialog;
        _audioController = audioController;

        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.Companion.PropertyChanged += OnCompanionPropertyChanged;
        _vm.AccountManagement.PropertyChanged += OnAccountManagementPropertyChanged;
        _vm.AccountManagement.RunningInstances.CollectionChanged += OnRunningInstancesCollectionChanged;
        _vm.AccountManagement.SavedTargets.CollectionChanged += OnSavedTargetsCollectionChanged;
        _liveTickTimer = new System.Threading.Timer(OnLiveTick, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    private bool DefaultNeedsOnboarding() =>
        !_stateManager.Prop.OnboardingCompleted && string.IsNullOrWhiteSpace(_stateManager.Prop.InstallLocation);

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_disposed) return;
        if (e.PropertyName is nameof(MainWindowViewModel.StatusMessage) or nameof(MainWindowViewModel.HasUnsavedChanges))
        {
            EmitEvent("status:changed", new StatusDto
            {
                Message = _vm.StatusMessage,
                HasUnsavedChanges = _vm.HasUnsavedChanges,
                SelectedWorkspace = _vm.SelectedWorkspace
            });
        }
    }

    private void OnCompanionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed) return;
        if (e.PropertyName == nameof(CompanionViewModel.CurrentSnapshot))
        {
            EmitEvent("hud:snapshot", MapSnapshot(_vm.Companion.CurrentSnapshot));
        }
    }

    private void OnAccountManagementPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed) return;
        if (e.PropertyName is
            nameof(ViewModels.Sections.AccountsViewModel.ResolvedGameName) or
            nameof(ViewModels.Sections.AccountsViewModel.ResolvedGamePlaceIdText) or
            nameof(ViewModels.Sections.AccountsViewModel.ResolvedGameThumbnailUrl) or
            nameof(ViewModels.Sections.AccountsViewModel.ResolvedOwnerName) or
            nameof(ViewModels.Sections.AccountsViewModel.ResolvedOwnerAvatarUrl) or
            nameof(ViewModels.Sections.AccountsViewModel.IsLaunching) or
            nameof(ViewModels.Sections.AccountsViewModel.IsVerifyingCookies) or
            nameof(ViewModels.Sections.AccountsViewModel.ActivityLogText) or
            nameof(ViewModels.Sections.AccountsViewModel.SelectedAccountItem) or
            nameof(ViewModels.Sections.AccountsViewModel.SelectedAccount) or
            nameof(ViewModels.Sections.AccountsViewModel.SavedTargets) or
            nameof(ViewModels.Sections.AccountsViewModel.MultiInstanceStatusText) or
            nameof(ViewModels.Sections.AccountsViewModel.RunningPidsText) or
            nameof(ViewModels.Sections.AccountsViewModel.OwnsMutex) or
            nameof(ViewModels.Sections.AccountsViewModel.WaitingForMutex) or
            nameof(ViewModels.Sections.AccountsViewModel.LaunchTargetInput) or
            nameof(ViewModels.Sections.AccountsViewModel.LaunchJobId) or
            nameof(ViewModels.Sections.AccountsViewModel.IsFollowUserTargetMode) or
            nameof(ViewModels.Sections.AccountsViewModel.TargetName))
        {
            ScheduleDebouncedStateSync();
        }
    }

    private void OnRunningInstancesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_disposed) return;
        EmitEvent("instances:updated", new { count = _vm.AccountManagement.RunningInstances.Count });
        ScheduleDebouncedStateSync();
    }

    private void OnSavedTargetsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_disposed) ScheduleDebouncedStateSync();
    }

    private async Task BackfillSavedTargetsAsync()
    {
        if (_disposed) return;
        try
        {
            await _vm.AccountManagement.BackfillMissingTargetThumbnailsAsync();
        }
        catch (ObjectDisposedException) when (_disposed) { }
        catch (Exception ex)
        {
            Logger.DebugStatic("UiBridge.SavedTargets", $"Thumbnail backfill failed: {ex.Message}");
        }
    }

    private void ScheduleDebouncedStateSync()
    {
        if (_disposed || EventRaised == null) return;
        try
        {
            CancellationTokenSource cts;
            CancellationToken token;
            lock (_syncDebounceLock)
            {
                if (_disposed) return;
                _syncDebounceCts?.Cancel();
                _syncDebounceCts?.Dispose();
                cts = new CancellationTokenSource();
                _syncDebounceCts = cts;
                token = cts.Token;
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(90, token).ConfigureAwait(false);
                    if (_disposed || token.IsCancellationRequested) return;
                    var dispatcher = System.Windows.Application.Current?.Dispatcher;
                    if (dispatcher != null && !dispatcher.HasShutdownStarted)
                    {
                        await dispatcher.InvokeAsync(() =>
                        {
                            if (!_disposed && !token.IsCancellationRequested)
                            {
                                EmitEvent("state:sync", BuildStateSnapshot());
                            }
                        });
                    }
                    else
                    {
                        EmitEvent("state:sync", BuildStateSnapshot());
                    }
                }
                catch (OperationCanceledException) { }
                catch { }
            }, token);
        }
        catch { }
    }

    private void OnLiveTick(object? state)
    {
        if (_disposed || EventRaised == null) return;
        try
        {
            if (!_vm.Companion.Timers.Any(t => t.IsRunning)) return;
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.HasShutdownStarted)
            {
                _ = dispatcher.BeginInvoke(() =>
                {
                    if (_disposed) return;
                    _vm.Companion.RefreshTimers();
                    EmitEvent("companion:timers", MapTimers());
                });
            }
        }
        catch { }
    }

    public void EmitEvent(string eventName, object? payload = null)
    {
        if (_disposed) return;
        EventRaised?.Invoke(this, new RpcEvent
        {
            Type = "event",
            Event = eventName,
            Payload = payload
        });
    }

    public async Task<string> HandleMessageAsync(string rawJson, CancellationToken ct = default)
    {
        RpcRequest? req = null;
        try
        {
            req = JsonSerializer.Deserialize<RpcRequest>(rawJson, UiBridgeJson.Options);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new RpcResponse
            {
                Id = string.Empty,
                Ok = false,
                Error = $"Malformed RPC JSON: {ex.Message}"
            }, UiBridgeJson.Options);
        }

        if (req == null || string.IsNullOrWhiteSpace(req.Method))
        {
            return JsonSerializer.Serialize(new RpcResponse
            {
                Id = req?.Id ?? string.Empty,
                Ok = false,
                Error = "Missing RPC method."
            }, UiBridgeJson.Options);
        }

        try
        {
            object? result = await DispatchMethodAsync(req.Method, req.Params, ct).ConfigureAwait(true);
            return JsonSerializer.Serialize(new RpcResponse
            {
                Id = req.Id,
                Ok = true,
                Result = result
            }, UiBridgeJson.Options);
        }
        catch (Exception ex)
        {
            Logger.ExceptionStatic($"UiBridge.{req.Method}", ex);
            return JsonSerializer.Serialize(new RpcResponse
            {
                Id = req.Id,
                Ok = false,
                Error = ex.Message
            }, UiBridgeJson.Options);
        }
    }

    internal async Task<object?> DispatchMethodAsync(string method, JsonElement? parameters, CancellationToken ct)
    {
        switch (method)
        {
            case "app.getBootstrap":
                return BuildBootstrap();

            case "ui:ready":
                _onUiReady?.Invoke();
                return true;

            case "app.getState":
                return BuildStateSnapshot();

            case "settings.patch":
                return ApplySettingsPatch(parameters, recordUndo: true);

            case "settings.undo":
                return UndoSettingsPatch(GetString(parameters, "undoId"));

            case "settings.save":
                _vm.SaveSettings(_settingsManager, applyFastFlagPresets: false);
                _onSyncHostVisuals?.Invoke();
                return BuildStateSnapshot();

            case "settings.discard":
                _vm.DiscardChanges(_settingsManager);
                _onSyncHostVisuals?.Invoke();
                return BuildStateSnapshot();

            case "onboarding.complete":
                return CompleteOnboarding(parameters);

            case "window.drag":
                _onWindowAction?.Invoke("drag");
                return true;

            case "window.minimize":
                _onWindowAction?.Invoke("minimize");
                return true;

            case "window.toggleMaximize":
                _onWindowAction?.Invoke("toggleMaximize");
                return true;

            case "window.close":
                _onWindowAction?.Invoke("close");
                return true;

            case "launch.roblox":
            {
                bool forceHome = GetBool(parameters, "forceHome") ?? false;
                if (!forceHome && !string.IsNullOrWhiteSpace(_vm.AccountManagement.LaunchTargetInput))
                {
                    var acc = ResolveLaunchAccount();
                    if (acc != null)
                    {
                        _vm.AccountManagement.SelectedAccountItem = acc;
                    }
                    var res = await _vm.AccountManagement.LaunchSelectedAccountAsync(ct, allowNativeFallback: true).ConfigureAwait(true);
                    return new
                    {
                        launched = res?.Success == true,
                        error = res?.Success == true ? null : res?.ErrorMessage,
                        warning = res?.WarningMessage,
                        fallbackUsed = !string.IsNullOrWhiteSpace(res?.WarningMessage),
                        state = BuildStateSnapshot()
                    };
                }

                _vm.SaveSettings(_settingsManager, applyFastFlagPresets: false);
                _onLaunchRequested?.Invoke();
                return new { launched = true, error = (string?)null, state = BuildStateSnapshot() };
            }

            case "launch.primary":
            {
                if (string.IsNullOrWhiteSpace(_vm.AccountManagement.LaunchTargetInput))
                {
                    return new
                    {
                        launched = false,
                        needsTarget = true,
                        error = LocalizationService.Instance.GetString("Str_V2_SelectTargetFirst"),
                        state = BuildStateSnapshot()
                    };
                }

                var primaryItem = _vm.AccountManagement.AccountItems.FirstOrDefault(i => i.IsPrimary)
                    ?? _vm.AccountManagement.AccountItems.FirstOrDefault();
                if (primaryItem != null)
                {
                    _vm.AccountManagement.SelectedAccountItem = primaryItem;
                }

                var res = await _vm.AccountManagement.LaunchSelectedAccountAsync(ct, allowNativeFallback: true).ConfigureAwait(true);
                return new
                {
                    launched = res?.Success == true,
                    error = res?.Success == true ? null : res?.ErrorMessage,
                    warning = res?.WarningMessage,
                    fallbackUsed = !string.IsNullOrWhiteSpace(res?.WarningMessage),
                    state = BuildStateSnapshot()
                };
            }

            case "launch.target":
            {
                string? targetInput = GetString(parameters, "targetInput");
                long? placeId = GetLong(parameters, "placeId");
                if (string.IsNullOrWhiteSpace(targetInput) && placeId is > 0)
                {
                    targetInput = placeId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                string? jobId = GetString(parameters, "jobId");
                bool? followUserMode = GetBool(parameters, "followUserMode");
                bool replaceExisting = GetBool(parameters, "replaceExisting") ?? false;

                if (!string.IsNullOrWhiteSpace(targetInput))
                {
                    _vm.AccountManagement.IsFollowUserTargetMode = followUserMode ?? false;
                    _vm.AccountManagement.LaunchTargetInput = targetInput.Trim();
                    _vm.AccountManagement.LaunchJobId = jobId?.Trim() ?? string.Empty;
                }

                var resolvedAcc = ResolveLaunchAccount();
                if (resolvedAcc != null)
                {
                    _vm.AccountManagement.SelectedAccountItem = resolvedAcc;
                }

                if (replaceExisting)
                {
                    await CloseExistingInstanceForHopAsync(resolvedAcc, ct).ConfigureAwait(true);
                }

                var res = await _vm.AccountManagement.LaunchSelectedAccountAsync(ct, allowNativeFallback: true).ConfigureAwait(true);
                return new
                {
                    launched = res?.Success == true,
                    error = res?.Success == true ? null : res?.ErrorMessage,
                    warning = res?.WarningMessage,
                    fallbackUsed = !string.IsNullOrWhiteSpace(res?.WarningMessage),
                    state = BuildStateSnapshot()
                };
            }

            case "launch.account":
            {
                if (string.IsNullOrWhiteSpace(_vm.AccountManagement.LaunchTargetInput))
                {
                    return new
                    {
                        launched = 0,
                        needsTarget = true,
                        error = LocalizationService.Instance.GetString("Str_V2_SelectTargetFirst"),
                        state = BuildStateSnapshot()
                    };
                }

                AccountItem? item = null;
                if (TryGetGuid(parameters, "accountId", out var accountId))
                {
                    item = _vm.AccountManagement.AccountItems.FirstOrDefault(a => a.Id == accountId);
                    if (item != null)
                    {
                        _vm.AccountManagement.SelectedAccountItem = item;
                    }
                }
                item ??= ResolveLaunchAccount();
                if (item == null)
                {
                    return new
                    {
                        launched = 0,
                        error = LocalizationService.Instance.GetString("Str_Accounts_StatusSelectToLaunch"),
                        state = BuildStateSnapshot()
                    };
                }

                bool allowFallback = item.IsPrimary || _vm.AccountManagement.AccountItems.Count == 1;
                var (successCount, lastResult) = await _vm.AccountManagement.Launch
                    .LaunchAccountsSequentiallyCoreAsync([item], ct, allowNativeFallback: allowFallback)
                    .ConfigureAwait(true);
                return new
                {
                    launched = successCount,
                    error = successCount > 0 ? null : (lastResult?.ErrorMessage ?? LocalizationService.Instance.GetString("Str_Dialog_LaunchFailedFallback")),
                    warning = lastResult?.WarningMessage,
                    fallbackUsed = !string.IsNullOrWhiteSpace(lastResult?.WarningMessage),
                    state = BuildStateSnapshot()
                };
            }

            case "launch.selectedAccounts":
            {
                if (string.IsNullOrWhiteSpace(_vm.AccountManagement.LaunchTargetInput))
                {
                    return new
                    {
                        launched = 0,
                        needsTarget = true,
                        error = LocalizationService.Instance.GetString("Str_V2_SelectTargetFirst"),
                        state = BuildStateSnapshot()
                    };
                }

                var ids = GetGuidList(parameters, "accountIds");
                var targets = ids.Count > 0
                    ? _vm.AccountManagement.AccountItems.Where(a => ids.Contains(a.Id)).ToList()
                    : _vm.AccountManagement.GetCheckedAccounts().ToList();
                if (targets.Count == 0)
                {
                    return new
                    {
                        launched = 0,
                        error = LocalizationService.Instance.GetString("Str_Accounts_StatusCheckToLaunch"),
                        state = BuildStateSnapshot()
                    };
                }

                var (launched, lastResult) = await _vm.AccountManagement.Launch
                    .LaunchAccountsSequentiallyCoreAsync(targets, ct)
                    .ConfigureAwait(true);
                return new
                {
                    launched,
                    error = launched > 0 ? null : (lastResult?.ErrorMessage ?? LocalizationService.Instance.GetString("Str_Dialog_LaunchFailedFallback")),
                    warning = (string?)null,
                    fallbackUsed = false,
                    state = BuildStateSnapshot()
                };
            }

            case "launch.cancel":
                _vm.AccountManagement.CancelActiveLaunch();
                return BuildStateSnapshot();

            case "accounts.add":
            {
                var created = _onOpenAddAccount?.Invoke();
                if (created != null)
                {
                    _vm.AccountManagement.AddOrUpdateAccount(created);
                }
                return BuildStateSnapshot();
            }

            case "accounts.updateCookie":
            {
                if (TryGetGuid(parameters, "accountId", out var id))
                {
                    var existing = _vm.AccountManagement.AccountItems.FirstOrDefault(a => a.Id == id);
                    var updated = _onOpenUpdateCookie?.Invoke(existing?.Username);
                    if (updated != null)
                    {
                        _vm.AccountManagement.AddOrUpdateAccount(updated);
                    }
                }
                return BuildStateSnapshot();
            }

            case "accounts.remove":
                if (TryGetGuid(parameters, "accountId", out var removeId))
                {
                    var target = _vm.AccountManagement.AccountItems.FirstOrDefault(a => a.Id == removeId);
                    if (target != null)
                    {
                        _vm.AccountManagement.SelectedAccountItem = target;
                        _vm.AccountManagement.RemoveSelectedAccount();
                    }
                }
                return BuildStateSnapshot();

            case "accounts.setPrimary":
                if (TryGetGuid(parameters, "accountId", out var primaryId))
                {
                    var target = _vm.AccountManagement.AccountItems.FirstOrDefault(a => a.Id == primaryId);
                    if (target != null)
                    {
                        _vm.AccountManagement.TogglePrimaryAccount(target);
                    }
                }
                return BuildStateSnapshot();

            case "accounts.selectActive":
                if (TryGetGuid(parameters, "accountId", out var selectId))
                {
                    var target = _vm.AccountManagement.AccountItems.FirstOrDefault(a => a.Id == selectId);
                    if (target != null)
                    {
                        _vm.AccountManagement.SelectedAccountItem = target;
                    }
                }
                return BuildStateSnapshot();

            case "accounts.move":
                if (TryGetGuid(parameters, "accountId", out var moveAccountId))
                {
                    int delta = GetInt(parameters, "delta") ?? 0;
                    _vm.AccountManagement.MoveAccount(moveAccountId, delta);
                }
                return BuildStateSnapshot();

            case "accounts.getSettings":
            {
                if (!TryGetGuid(parameters, "accountId", out var settingsAccId))
                {
                    throw new ArgumentException("Valid accountId is required.");
                }
                var target = _vm.AccountManagement.AccountItems.FirstOrDefault(a => a.Id == settingsAccId)
                    ?? throw new InvalidOperationException("Account not found.");
                var rs = target.Account.RobloxSettings;
                return new
                {
                    accountId = target.Id,
                    username = target.Username,
                    profile = new AccountSettingsProfileDto
                    {
                        MasterVolumePercent = rs?.MasterVolumePercent,
                        QualityLevel = rs?.QualityLevel,
                        FramerateCap = rs?.FramerateCap,
                        Fullscreen = rs?.Fullscreen,
                        CustomOverrides = rs?.CustomOverrides
                            .Select(o => new CustomSettingOverrideDto { Key = o.Key, Value = o.Value })
                            .ToList() ?? []
                    }
                };
            }

            case "accounts.saveSettings":
                return SaveAccountSettings(parameters);

            case "accounts.addCookie":
                return await AddAccountByCookieAsync(parameters, ct).ConfigureAwait(true);

            case "accounts.editSettings":
                if (TryGetGuid(parameters, "accountId", out var editId))
                {
                    var target = _vm.AccountManagement.AccountItems.FirstOrDefault(a => a.Id == editId);
                    if (target != null && _onOpenAccountSettings != null && _onOpenAccountSettings(target))
                    {
                        _vm.AccountManagement.ReloadAccounts();
                    }
                }
                return BuildStateSnapshot();

            case "accounts.updateNotes":
                if (TryGetGuid(parameters, "accountId", out var noteId))
                {
                    var target = _vm.AccountManagement.AccountItems.FirstOrDefault(a => a.Id == noteId);
                    if (target != null)
                    {
                        target.Notes = GetString(parameters, "notes") ?? string.Empty;
                        _vm.AccountManagement.CommitAccountNotesEdit(target);
                    }
                }
                return BuildStateSnapshot();

            case "accounts.toggleSelect":
                if (TryGetGuid(parameters, "accountId", out var checkId))
                {
                    var target = _vm.AccountManagement.AccountItems.FirstOrDefault(a => a.Id == checkId);
                    if (target != null)
                    {
                        target.IsChecked = GetBool(parameters, "isChecked") ?? !target.IsChecked;
                    }
                }
                return BuildStateSnapshot();

            case "accounts.verifyAll":
            {
                var (valid, invalid) = await _vm.AccountManagement.VerifyAccountsAsync(ct: ct).ConfigureAwait(true);
                return new { valid, invalid, state = BuildStateSnapshot() };
            }

            case "accounts.importMultiRoblox":
            {
                var (accCount, targetCount) = _vm.AccountManagement.ImportFromMultiRoblox();
                return new { accCount, targetCount, state = BuildStateSnapshot() };
            }

            case "accounts.repairProtocol":
                _vm.LaunchSettings.RegisterPlayerProtocols();
                _vm.LaunchSettings.RegisterStudioProtocols();
                _vm.AccountManagement.RefreshProtocolStatus();
                return BuildStateSnapshot();

            case "instances.refresh":
                _vm.AccountManagement.MultiInstanceMonitor.RefreshMultiInstanceStatus();
                _vm.AccountManagement.MultiInstanceMonitor.RefreshRunningInstances();
                if (_audioController != null)
                {
                    foreach (var inst in _vm.AccountManagement.RunningInstances.ToList())
                    {
                        try
                        {
                            bool? muted = await _audioController.IsProcessMutedAsync(inst.ProcessId, ct).ConfigureAwait(true);
                            if (muted.HasValue)
                            {
                                _mutedPids[inst.ProcessId] = muted.Value;
                            }
                        }
                        catch { }
                    }
                }
                return BuildStateSnapshot();

            case "instances.focus":
                if (TryGetInt(parameters, "pid", out int focusPid))
                {
                    _vm.AccountManagement.MultiInstanceMonitor.FocusRunningInstance(focusPid);
                }
                return BuildStateSnapshot();

            case "instances.muteToggle":
                if (TryGetInt(parameters, "pid", out int mutePid))
                {
                    bool currentlyMuted = await _vm.Companion.IsProcessMutedAsync(mutePid, ct).ConfigureAwait(true) == true;
                    bool nextMuted = !currentlyMuted;
                    await _vm.Companion.SetProcessMutedAsync(mutePid, nextMuted, ct).ConfigureAwait(true);
                    _mutedPids[mutePid] = nextMuted;
                }
                return BuildStateSnapshot();

            case "instances.borderlessToggle":
                if (TryGetInt(parameters, "pid", out int bPid))
                {
                    var inst = _vm.AccountManagement.RunningInstances.FirstOrDefault(r => r.ProcessId == bPid);
                    if (inst != null && inst.WindowHandle != nint.Zero)
                    {
                        uint style = unchecked((uint)Core.Interop.User32.GetWindowLongPtr(inst.WindowHandle, Core.Interop.User32.GWL_STYLE).ToInt64());
                        bool isBorderless = (style & Core.Interop.User32.WS_CAPTION) == 0 && (style & Core.Interop.User32.WS_POPUP) != 0;
                        await _vm.Companion.SetWindowBorderlessAsync(inst.WindowHandle, !isBorderless, ct).ConfigureAwait(true);
                    }
                }
                return BuildStateSnapshot();

            case "instances.minimizeToggle":
                if (TryGetInt(parameters, "pid", out int minPid))
                {
                    _vm.AccountManagement.MultiInstanceMonitor.ToggleMinimizeRunningInstance(minPid);
                }
                return BuildStateSnapshot();

            case "instances.close":
                if (TryGetInt(parameters, "pid", out int closePid))
                {
                    _vm.AccountManagement.MultiInstanceMonitor.CloseRunningInstance(closePid);
                }
                return BuildStateSnapshot();

            case "instances.minimizeAll":
                _vm.AccountManagement.MultiInstanceMonitor.MinimizeAllRunningInstances();
                return BuildStateSnapshot();

            case "instances.tile":
            {
                WindowTilingMode? mode = Enum.TryParse<WindowTilingMode>(GetString(parameters, "mode"), true, out var parsedMode) &&
                                         Enum.IsDefined(parsedMode)
                    ? parsedMode
                    : null;
                _vm.AccountManagement.MultiInstanceMonitor.TileRunningWindows(mode, GetString(parameters, "monitorDevice"));
                return BuildStateSnapshot();
            }

            case "instances.toggleFloatingBar":
                _vm.AccountManagement.MultiInstanceMonitor.ToggleFloatingBar();
                return true;

            case "instances.showQuickSwitcher":
                _vm.AccountManagement.MultiInstanceMonitor.ShowQuickSwitcher();
                return true;

            case "instances.moveToMonitor":
                if (TryGetInt(parameters, "pid", out int movePid))
                {
                    string? dev = GetString(parameters, "deviceName");
                    if (!string.IsNullOrWhiteSpace(dev))
                    {
                        _vm.AccountManagement.MultiInstanceMonitor.MoveRunningInstanceToMonitor(movePid, dev);
                    }
                    else
                    {
                        _vm.AccountManagement.MultiInstanceMonitor.MoveRunningInstanceToNextMonitor(movePid);
                    }
                }
                return BuildStateSnapshot();

            case "targets.setDraft":
            {
                bool? followUser = GetBool(parameters, "followUserMode");
                string? targetName = GetString(parameters, "targetName");
                string? targetInput = GetString(parameters, "targetInput");
                string? jobId = GetString(parameters, "jobId");

                if (followUser.HasValue)
                    _vm.AccountManagement.IsFollowUserTargetMode = followUser.Value;
                if (targetName != null)
                    _vm.AccountManagement.TargetName = targetName;
                if (targetInput != null)
                    _vm.AccountManagement.LaunchTargetInput = targetInput;
                if (jobId != null)
                    _vm.AccountManagement.LaunchJobId = jobId;

                return BuildStateSnapshot();
            }

            case "targets.addOrSave":
            {
                string name = GetString(parameters, "name") ?? string.Empty;
                string input = GetString(parameters, "targetInput") ?? string.Empty;
                string jobId = GetString(parameters, "jobId") ?? string.Empty;
                bool followUser = GetBool(parameters, "isFollowUser") ?? false;
                _vm.AccountManagement.IsFollowUserTargetMode = followUser;
                _vm.AccountManagement.TargetName = name;
                _vm.AccountManagement.LaunchTargetInput = input;
                _vm.AccountManagement.LaunchJobId = jobId;
                bool saved = _vm.AccountManagement.SaveCurrentJoinTarget();
                if (saved) _ = BackfillSavedTargetsAsync();
                return new { saved, state = BuildStateSnapshot() };
            }

            case "targets.remove":
                if (TryGetGuid(parameters, "targetId", out var targetId))
                {
                    var t = _vm.AccountManagement.SavedTargets.FirstOrDefault(x => x.Id == targetId);
                    if (t != null)
                    {
                        _vm.AccountManagement.SelectedSavedTarget = t;
                        _vm.AccountManagement.DeleteSelectedJoinTarget();
                    }
                }
                return BuildStateSnapshot();

            case "targets.setActive":
                if (TryGetGuid(parameters, "targetId", out var activeTargetId))
                {
                    var t = _vm.AccountManagement.SavedTargets.FirstOrDefault(x => x.Id == activeTargetId);
                    if (t != null)
                    {
                        _vm.AccountManagement.SelectedSavedTarget = t;
                    }
                }
                return BuildStateSnapshot();

            case "studio.profiles.save":
                return SaveExperienceProfile(parameters);

            case "studio.profiles.delete":
            {
                string? id = GetString(parameters, "profileId");
                var target = _vm.Studio.ExperienceProfiles.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
                bool deleted = _vm.Studio.DeleteExperienceProfile(target);
                if (deleted)
                {
                    _vm.SaveSettings(_settingsManager, applyFastFlagPresets: false);
                }
                return new { deleted, state = BuildStateSnapshot() };
            }

            case "studio.profiles.setDefault":
                _vm.Studio.SetDefaultExperienceProfile(GetString(parameters, "profileId"));
                _vm.SaveSettings(_settingsManager, applyFastFlagPresets: false);
                return BuildStateSnapshot();

            case "studio.fastflags.getAll":
                await _vm.Studio.RefreshSnapshotsAsync(ct).ConfigureAwait(true);
                return BuildFastFlagWorkspacePayload();

            case "studio.fastflags.previewDiff":
                return PreviewFastFlagDiff(parameters);

            case "studio.fastflags.applyBatch":
                return await ApplyFastFlagBatchAsync(parameters, ct).ConfigureAwait(true);

            case "studio.fastflags.createSnapshot":
            {
                string label = GetString(parameters, "label") ?? DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                var snap = await _vm.Studio.CreateSnapshotAsync(label, ct).ConfigureAwait(true);
                return new { snapshot = MapSnapshotDto(snap), payload = BuildFastFlagWorkspacePayload() };
            }

            case "studio.fastflags.restoreSnapshot":
            {
                string? snapshotId = GetString(parameters, "snapshotId");
                if (!string.IsNullOrWhiteSpace(snapshotId))
                {
                    await _vm.Studio.RestoreSnapshotAsync(snapshotId, ct).ConfigureAwait(true);
                    _vm.FastFlags.LoadFastFlagPresets();
                }
                return BuildFastFlagWorkspacePayload();
            }

            case "studio.fastflags.deleteSnapshot":
            {
                string? snapshotId = GetString(parameters, "snapshotId");
                if (!string.IsNullOrWhiteSpace(snapshotId))
                {
                    await _vm.Studio.DeleteSnapshotAsync(snapshotId, ct).ConfigureAwait(true);
                }
                return BuildFastFlagWorkspacePayload();
            }

            case "studio.mods.refresh":
                await _vm.Studio.RefreshModPacksAsync(ct).ConfigureAwait(true);
                _vm.Mods.RefreshModStatus();
                return BuildStateSnapshot();

            case "studio.mods.toggle":
            {
                string? id = GetString(parameters, "packId");
                var pack = _vm.Studio.ModPacks.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
                if (pack != null)
                {
                    bool next = GetBool(parameters, "enabled") ?? !pack.Enabled;
                    await _vm.Studio.SetModPackEnabledAsync(pack, next, ct).ConfigureAwait(true);
                    _vm.SaveSettings(_settingsManager, applyFastFlagPresets: false);
                }
                return BuildStateSnapshot();
            }

            case "studio.mods.movePriority":
            {
                string? id = GetString(parameters, "packId");
                int delta = GetInt(parameters, "delta") ?? 0;
                int index = -1;
                for (int i = 0; i < _vm.Studio.ModPacks.Count; i++)
                {
                    if (string.Equals(_vm.Studio.ModPacks[i].Id, id, StringComparison.OrdinalIgnoreCase))
                    {
                        index = i;
                        break;
                    }
                }
                if (index >= 0 && await _vm.Studio.MoveModPackAsync(index, delta, ct).ConfigureAwait(true))
                {
                    _vm.SaveSettings(_settingsManager, applyFastFlagPresets: false);
                }
                return BuildStateSnapshot();
            }

            case "studio.mods.apply":
            {
                var pids = _vm.AccountManagement.RunningInstances.Select(r => r.ProcessId).ToArray();
                await _vm.Studio.ApplyOrderedModPacksAsync(pids, ct).ConfigureAwait(true);
                _vm.Mods.RefreshModStatus();
                return BuildStateSnapshot();
            }

            case "studio.mods.openFolder":
                OpenLocalFolder(Path.Combine(_paths.Base, "ModPacks"));
                return true;

            case "studio.mods.setCursor":
            {
                string rawCursor = GetString(parameters, "preset")?.Trim() ?? string.Empty;
                string normalized = rawCursor switch
                {
                    "2006" => nameof(CursorPreset.Classic2006),
                    "2013" => nameof(CursorPreset.Classic2013),
                    _ => rawCursor
                };
                if (Enum.TryParse<CursorPreset>(normalized, true, out var cursorPreset) && Enum.IsDefined(cursorPreset))
                {
                    _vm.Mods.SelectedCursorPreset = cursorPreset;
                }
                return BuildStateSnapshot();
            }

            case "studio.mods.setOldAvatarBg":
            {
                bool enabled = GetBool(parameters, "enabled") ?? !_vm.Mods.OldAvatarBackgroundEnabled;
                _vm.Mods.OldAvatarBackgroundEnabled = enabled;
                _vm.SaveSettings(_settingsManager, applyFastFlagPresets: false);
                return BuildStateSnapshot();
            }

            case "studio.mods.applyFont":
            {
                string? path = GetString(parameters, "filePath") ?? _onPickFile?.Invoke("Fonts (*.ttf;*.otf)|*.ttf;*.otf", "Select Font");
                bool applied = !string.IsNullOrWhiteSpace(path) && _vm.Mods.ApplyCustomFont(path);
                return new { applied, state = BuildStateSnapshot() };
            }

            case "studio.mods.resetFont":
                _vm.Mods.ResetCustomFont();
                return BuildStateSnapshot();

            case "studio.mods.applyDeathSound":
            {
                string? path = GetString(parameters, "filePath") ?? _onPickFile?.Invoke("Audio (*.ogg;*.wav)|*.ogg;*.wav", "Select Death Sound");
                bool applied = !string.IsNullOrWhiteSpace(path) && _vm.Mods.ApplyCustomDeathSound(path);
                return new { applied, state = BuildStateSnapshot() };
            }

            case "studio.mods.resetDeathSound":
                _vm.Mods.ResetDeathSound();
                return BuildStateSnapshot();

            case "studio.sounds.preview":
                if (Enum.TryParse<SoundPackPreset>(GetString(parameters, "preset"), true, out var soundPreset))
                {
                    string? audioDataUrl = BuildSoundPreviewDataUrl(soundPreset);
                    return new { played = !string.IsNullOrWhiteSpace(audioDataUrl), audioDataUrl };
                }
                return new { played = false, audioDataUrl = (string?)null };

            case "companion.games.resolve":
            {
                long placeId = RequirePlaceId(parameters);
                var info = await _vm.Companion.ResolveGameInfoAsync(placeId, ct).ConfigureAwait(true);
                return new { gameInfo = MapBrowserGameInfo(info) };
            }

            case "companion.games.save":
            {
                long placeId = RequirePlaceId(parameters);
                string? name = GetString(parameters, "name");
                string? thumbnailUrl = GetString(parameters, "thumbnailUrl");
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(thumbnailUrl))
                {
                    var info = await _vm.Companion.ResolveGameInfoAsync(placeId, ct).ConfigureAwait(true);
                    if (string.IsNullOrWhiteSpace(name)) name = info?.Name;
                    if (string.IsNullOrWhiteSpace(thumbnailUrl)) thumbnailUrl = info?.ThumbnailUrl;
                }

                ct.ThrowIfCancellationRequested();
                var saved = _vm.Companion.SaveBrowserGame(placeId, name, thumbnailUrl);
                _vm.SaveSettings(_settingsManager, applyFastFlagPresets: false);
                return new { saved = true, game = MapSavedBrowserGame(saved), state = BuildStateSnapshot() };
            }

            case "companion.games.remove":
            {
                long placeId = RequirePlaceId(parameters);
                ct.ThrowIfCancellationRequested();
                bool removed = _vm.Companion.RemoveBrowserGame(placeId);
                if (removed) _vm.SaveSettings(_settingsManager, applyFastFlagPresets: false);
                return new { removed, state = BuildStateSnapshot() };
            }

            case "companion.servers.browse":
            {
                long placeId = RequirePlaceId(parameters);
                string? cursor = GetString(parameters, "cursor");
                bool append = GetBool(parameters, "append") ?? false;
                bool sortByPing = GetBool(parameters, "sortByPing") ?? false;
                var pageTask = _vm.Companion.BrowsePublicServersBatchAsync(
                    placeId,
                    cursor: cursor,
                    append: append,
                    sortByPing: sortByPing,
                    ct: ct);
                var infoTask = _vm.Companion.ResolveGameInfoAsync(placeId, ct);
                await Task.WhenAll(pageTask, infoTask).ConfigureAwait(true);
                var page = await pageTask.ConfigureAwait(true);
                var gameInfo = await infoTask.ConfigureAwait(true);
                var flagIcons = await GetBrowserFlagsAsync(page.Servers, ct).ConfigureAwait(true);

                ct.ThrowIfCancellationRequested();
                var saved = _vm.Companion.GetSavedBrowserGames().FirstOrDefault(g => g.PlaceId == placeId);
                if (saved != null && gameInfo != null)
                {
                    string? name = gameInfo.Name.Trim();
                    if (name == $"Place {placeId}") name = null;
                    string? thumbnail = gameInfo.ThumbnailUrl?.Trim();
                    if ((!string.IsNullOrWhiteSpace(name) && name != saved.Name) ||
                        (!string.IsNullOrWhiteSpace(thumbnail) && thumbnail != saved.ThumbnailUrl))
                    {
                        _vm.Companion.SaveBrowserGame(placeId, name, thumbnail);
                        _vm.SaveSettings(_settingsManager, applyFastFlagPresets: false);
                    }
                }

                return new
                {
                    servers = page.Servers.Select(MapPublicServer).ToList(),
                    nextCursor = page.NextCursor,
                    gameInfo = MapBrowserGameInfo(gameInfo),
                    flagIcons,
                    errorCode = page.ErrorCode,
                    state = BuildStateSnapshot()
                };
            }

            case "companion.servers.findLowestPing":
            {
                long placeId = GetLong(parameters, "placeId") ?? 0;
                if (placeId <= 0) throw new ArgumentException("Valid PlaceId is required.");
                var hop = await _vm.Companion.FindLowestPingServerAsync(placeId, GetString(parameters, "currentJobId"), ct: ct).ConfigureAwait(true);
                return new
                {
                    hop = hop == null
                        ? (object)new
                        {
                            found = false,
                            jobId = (string?)null,
                            pingMs = (int?)null,
                            region = (string?)null,
                            reason = LocalizationService.Instance.GetString("Str_V2_NoHopServerFound")
                        }
                        : new
                        {
                            found = true,
                            jobId = hop.ServerId,
                            pingMs = (int?)hop.PingMs,
                            region = (string?)hop.RegionCode,
                            reason = hop.SelectionSource
                        },
                    state = BuildStateSnapshot()
                };
            }

            case "companion.history.refresh":
                await _vm.Companion.RefreshHistoryAsync(ct: ct).ConfigureAwait(true);
                return BuildStateSnapshot();

            case "companion.timers.startStopwatch":
                _vm.Companion.StartStopwatch(GetString(parameters, "label") ?? "Session");
                return BuildStateSnapshot();

            case "companion.timers.startCountdown":
            {
                int seconds = Math.Clamp(GetInt(parameters, "seconds") ?? 300, 5, 86400);
                _vm.Companion.StartCountdown(GetString(parameters, "label") ?? "Reminder", TimeSpan.FromSeconds(seconds));
                return BuildStateSnapshot();
            }

            case "companion.timers.togglePause":
            {
                string? timerId = GetString(parameters, "timerId");
                if (!string.IsNullOrWhiteSpace(timerId))
                {
                    var timer = _vm.Companion.Timers.FirstOrDefault(t => t.TimerId == timerId);
                    if (timer != null)
                    {
                        if (!timer.IsRunning) _vm.Companion.ResumeTimer(timerId);
                        else _vm.Companion.PauseTimer(timerId);
                    }
                }
                return BuildStateSnapshot();
            }

            case "companion.timers.remove":
            {
                string? timerId = GetString(parameters, "timerId");
                if (!string.IsNullOrWhiteSpace(timerId))
                {
                    _vm.Companion.RemoveTimer(timerId);
                }
                return BuildStateSnapshot();
            }

            case "companion.notes.get":
            {
                long placeId = GetLong(parameters, "placeId") ?? 0;
                return new { placeId, note = placeId > 0 ? (_vm.Companion.GetPlaceNote(placeId) ?? string.Empty) : string.Empty };
            }

            case "companion.notes.save":
            {
                long placeId = GetLong(parameters, "placeId") ?? 0;
                if (placeId > 0)
                {
                    _vm.Companion.SetPlaceNote(placeId, GetString(parameters, "note"));
                }
                return true;
            }

            case "system.cdn.testFastest":
                await _vm.LaunchSettings.TestFastestCdnMirrorAsync().ConfigureAwait(true);
                return BuildStateSnapshot();

            case "system.cleaner.run":
                await _vm.WindowIntegrations.RunCleanerNowAsync().ConfigureAwait(true);
                return BuildStateSnapshot();

            case "system.shortcuts.desktop":
                _vm.LaunchSettings.CreateDesktopShortcut();
                return BuildStateSnapshot();

            case "system.shortcuts.startMenu":
                _vm.LaunchSettings.CreateStartMenuShortcuts();
                return BuildStateSnapshot();

            case "system.shortcuts.removeStartup":
                _vm.LaunchSettings.RemoveRobloxStartup();
                return BuildStateSnapshot();

            case "system.updates.check":
                if (!_vm.LaunchSettings.IsCheckingAppUpdate)
                {
                    _vm.LaunchSettings.IsCheckingAppUpdate = true;
                    _vm.LaunchSettings.SetAppUpdateStatus("Str_About_CheckingUpdates");
                    try
                    {
                        var updateInfo = await _vm.AppUpdateService.CheckForUpdateAsync(ct).ConfigureAwait(true);
                        _latestUpdateInfo = updateInfo;
                        if (updateInfo.IsUpdateAvailable)
                        {
                            _vm.LaunchSettings.SetAppUpdateStatus("Str_About_UpdateAvailableFormat", updateInfo.LatestVersion);
                        }
                        else
                        {
                            _vm.LaunchSettings.SetAppUpdateStatus("Str_About_UpToDateFormat", updateInfo.CurrentVersion);
                        }
                    }
                    catch (Exception ex)
                    {
                        _vm.LaunchSettings.SetAppUpdateStatus("Str_About_UpdateCheckFailedFormat", ex.Message);
                    }
                    finally
                    {
                        _vm.LaunchSettings.IsCheckingAppUpdate = false;
                    }
                }
                return new
                {
                    state = BuildStateSnapshot(),
                    update = _latestUpdateInfo == null ? null : new
                    {
                        available = _latestUpdateInfo.IsUpdateAvailable,
                        latestVersion = _latestUpdateInfo.LatestVersion.ToString(),
                        currentVersion = _latestUpdateInfo.CurrentVersion.ToString(),
                        releaseNotes = _latestUpdateInfo.ReleaseNotes,
                        downloadUrl = _latestUpdateInfo.AssetDownloadUrl ?? _latestUpdateInfo.HtmlUrl
                    }
                };

            case "system.updates.openDialog":
                if (_latestUpdateInfo?.IsUpdateAvailable == true)
                {
                    _onOpenUpdateDialog?.Invoke(_latestUpdateInfo);
                    return true;
                }
                return false;

            case "system.logs.refresh":
                _vm.LaunchSettings.RefreshLiveLogs();
                return BuildStateSnapshot();

            case "system.logs.clear":
                _vm.LaunchSettings.ClearLiveLogs();
                return BuildStateSnapshot();

            case "system.logs.openFolder":
                OpenLocalFolder(_paths.Logs);
                return true;

            case "system.base.openFolder":
                OpenLocalFolder(_paths.Base);
                return true;

            case "system.integrations.add":
            {
                string name = GetString(parameters, "name") ?? string.Empty;
                string loc = GetString(parameters, "location") ?? string.Empty;
                string args = GetString(parameters, "launchArgs") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(loc))
                    throw new ArgumentException("Integration name and location are required.");
                _vm.WindowIntegrations.AddCustomIntegration(new CustomIntegration
                {
                    Name = name.Trim(),
                    Location = loc.Trim(),
                    LaunchArgs = args.Trim(),
                    Delay = Math.Clamp(GetInt(parameters, "delay") ?? 0, 0, 60000),
                    PreLaunch = GetBool(parameters, "preLaunch") ?? false,
                    AutoClose = GetBool(parameters, "autoClose") ?? false
                });
                _vm.SaveSettings(_settingsManager, applyFastFlagPresets: false);
                return BuildStateSnapshot();
            }

            case "system.integrations.remove":
                if (TryGetInt(parameters, "index", out int idx) && idx >= 0 && idx < _vm.WindowIntegrations.CustomIntegrations.Count)
                {
                    _vm.WindowIntegrations.RemoveCustomIntegration(_vm.WindowIntegrations.CustomIntegrations[idx]);
                    _vm.SaveSettings(_settingsManager, applyFastFlagPresets: false);
                }
                return BuildStateSnapshot();

            case "system.profile.export":
            {
                string? path = GetString(parameters, "filePath") ?? _onPickFile?.Invoke("Profile JSON (*.json)|*.json", "save");
                if (string.IsNullOrWhiteSpace(path)) return new { cancelled = true };
                _vm.ExportProfileToFile(path);
                return new { cancelled = false, filePath = path };
            }

            case "system.profile.import":
            {
                string? path = GetString(parameters, "filePath") ?? _onPickFile?.Invoke("Profile JSON (*.json)|*.json", "open");
                if (string.IsNullOrWhiteSpace(path)) return new { cancelled = true };
                _vm.ImportProfileFromFile(path, _settingsManager, replaceSavedTargets: GetBool(parameters, "replaceSavedTargets") ?? false);
                _onSyncHostVisuals?.Invoke();
                return new { cancelled = false, state = BuildStateSnapshot() };
            }

            case "system.pickFile":
            {
                string filter = GetString(parameters, "filter") ?? "All Files (*.*)|*.*";
                string mode = GetString(parameters, "mode") ?? "open";
                return new { filePath = _onPickFile?.Invoke(filter, mode) };
            }

            case "system.openExternalUrl":
            {
                string? url = GetString(parameters, "url");
                if (!string.IsNullOrWhiteSpace(url) &&
                    Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                    string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                    return true;
                }
                return false;
            }

            default:
                throw new MissingMethodException(nameof(UiBridgeDispatcher), method);
        }
    }

    private PatchSettingsResult ApplySettingsPatch(JsonElement? patchElement, bool recordUndo)
    {
        if (patchElement is not { ValueKind: JsonValueKind.Object } obj)
        {
            return new PatchSettingsResult { State = BuildStateSnapshot() };
        }

        var reversePatch = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        string summaryKey = "Str_Ui_ToastSaved";
        bool? syncHudState = null;
        bool? syncTrayVisible = null;
        bool? syncBackgroundPrefetch = null;
        bool? syncDevMode = null;

        foreach (var prop in obj.EnumerateObject())
        {
            if (recordUndo && TryCaptureCurrentField(prop.Name, out var prevEl))
            {
                reversePatch[prop.Name] = prevEl;
            }

            ApplySingleField(prop.Name, prop.Value);
            if (prop.Name.Equals("uiStyle", StringComparison.OrdinalIgnoreCase))
                summaryKey = "Str_Ui_ToastSkinApplied";
            else if (prop.Name.Equals("language", StringComparison.OrdinalIgnoreCase))
                summaryKey = "Str_Ui_ToastLanguageApplied";
            else if (prop.Name.Equals("complianceAcknowledged", StringComparison.OrdinalIgnoreCase) ||
                     prop.Name.Equals("hudEnabled", StringComparison.OrdinalIgnoreCase))
                syncHudState = _vm.Companion.ComplianceAcknowledged;
            else if (prop.Name.Equals("showLauncherTrayIcon", StringComparison.OrdinalIgnoreCase))
                syncTrayVisible = _vm.LaunchSettings.ShowLauncherTrayIcon;
            else if (prop.Name.Equals("backgroundUpdatesEnabled", StringComparison.OrdinalIgnoreCase))
                syncBackgroundPrefetch = _vm.LaunchSettings.BackgroundUpdatesEnabled;
            else if (prop.Name.Equals("developerMode", StringComparison.OrdinalIgnoreCase))
                syncDevMode = _vm.LaunchSettings.DeveloperMode;
        }

        _vm.SaveSettings(_settingsManager, applyFastFlagPresets: false);
        _onSyncHostVisuals?.Invoke();
        ApplyRuntimeSettingSideEffects(syncHudState, syncTrayVisible, syncBackgroundPrefetch, syncDevMode);

        string? undoId = null;
        if (recordUndo && reversePatch.Count > 0)
        {
            undoId = Guid.NewGuid().ToString("N")[..10];
            lock (_undoLock)
            {
                var fields = new Dictionary<string, UndoField>(StringComparer.OrdinalIgnoreCase);
                foreach (var (key, before) in reversePatch)
                {
                    if (TryCaptureCurrentField(key, out var after))
                        fields[key] = new UndoField(before, after);
                }
                _undoStack.Add((undoId, fields));
                if (_undoStack.Count > MaxUndoDepth)
                {
                    _undoStack.RemoveAt(0);
                }
            }
        }

        return new PatchSettingsResult
        {
            UndoId = undoId,
            SummaryKey = summaryKey,
            State = BuildStateSnapshot()
        };
    }

    private object UndoSettingsPatch(string? undoId)
    {
        Dictionary<string, JsonElement>? reverse = null;
        lock (_undoLock)
        {
            int idx = string.IsNullOrWhiteSpace(undoId)
                ? _undoStack.Count - 1
                : _undoStack.FindLastIndex(u => string.Equals(u.UndoId, undoId, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                reverse = new(StringComparer.OrdinalIgnoreCase);
                foreach (var (key, field) in _undoStack[idx].Fields)
                {
                    if (_undoStack.Skip(idx + 1).Any(entry => entry.Fields.ContainsKey(key))) continue;
                    if (TryCaptureCurrentField(key, out var current) &&
                        current.GetRawText() == field.After.GetRawText())
                        reverse[key] = field.Before;
                }
                _undoStack.RemoveAt(idx);
            }
        }

        if (reverse is { Count: > 0 })
        {
            bool? syncHudState = null;
            bool? syncTrayVisible = null;
            bool? syncBackgroundPrefetch = null;
            bool? syncDevMode = null;

            foreach (var kvp in reverse)
            {
                ApplySingleField(kvp.Key, kvp.Value);
                if (kvp.Key.Equals("complianceAcknowledged", StringComparison.OrdinalIgnoreCase) ||
                    kvp.Key.Equals("hudEnabled", StringComparison.OrdinalIgnoreCase))
                    syncHudState = _vm.Companion.ComplianceAcknowledged;
                else if (kvp.Key.Equals("showLauncherTrayIcon", StringComparison.OrdinalIgnoreCase))
                    syncTrayVisible = _vm.LaunchSettings.ShowLauncherTrayIcon;
                else if (kvp.Key.Equals("backgroundUpdatesEnabled", StringComparison.OrdinalIgnoreCase))
                    syncBackgroundPrefetch = _vm.LaunchSettings.BackgroundUpdatesEnabled;
                else if (kvp.Key.Equals("developerMode", StringComparison.OrdinalIgnoreCase))
                    syncDevMode = _vm.LaunchSettings.DeveloperMode;
            }
            _vm.SaveSettings(_settingsManager, applyFastFlagPresets: false);
            _onSyncHostVisuals?.Invoke();
            ApplyRuntimeSettingSideEffects(syncHudState, syncTrayVisible, syncBackgroundPrefetch, syncDevMode);
        }

        return new { undone = reverse is { Count: > 0 }, state = BuildStateSnapshot() };
    }

    private object CompleteOnboarding(JsonElement? parameters)
    {
        string language = GetString(parameters, "language") ?? _vm.WindowIntegrations.CurrentLanguage.ToString();
        string uiStyle = GetString(parameters, "uiStyle") ?? _vm.WindowIntegrations.CurrentUiStyle.ToString();
        string palette = GetString(parameters, "themePalette") ?? _vm.WindowIntegrations.CurrentPalette.ToString();
        bool desktopShortcut = GetBool(parameters, "createDesktopShortcut") ?? true;
        bool registerProtocols = GetBool(parameters, "registerProtocols") ?? true;
        bool multiInstance = GetBool(parameters, "multiInstanceEnabled") ?? _vm.AccountManagement.MultiInstanceEnabled;
        bool runOnStartup = GetBool(parameters, "runOnStartup") ?? _vm.LaunchSettings.RunOnStartup;

        if (Enum.TryParse<AppLanguage>(language, true, out var lang))
            _vm.WindowIntegrations.CurrentLanguage = lang;
        if (Enum.TryParse<UiStyle>(uiStyle, true, out var skin))
            _vm.WindowIntegrations.CurrentUiStyle = skin;
        if (Enum.TryParse<ThemePalette>(palette, true, out var pal))
            _vm.WindowIntegrations.CurrentPalette = pal;

        _vm.AccountManagement.MultiInstanceEnabled = multiInstance;
        _vm.LaunchSettings.RunOnStartup = runOnStartup;

        if (_onCompleteOnboarding != null)
        {
            _onCompleteOnboarding(
                language,
                uiStyle,
                desktopShortcut ? 1 : 0,
                registerProtocols ? 1 : 0,
                palette);
        }
        else
        {
            _stateManager.Prop.OnboardingCompleted = true;
            _vm.SaveSettings(_settingsManager);
            _stateManager.Save();
        }

        _onSyncHostVisuals?.Invoke();
        return new { completed = true, state = BuildStateSnapshot() };
    }

    private bool TryCaptureCurrentField(string key, out JsonElement value)
    {
        object? raw = key.ToLowerInvariant() switch
        {
            "uistyle" => _vm.WindowIntegrations.CurrentUiStyle.ToString(),
            "animationintensity" => _vm.WindowIntegrations.CurrentAnimationIntensity.ToString(),
            "thememode" => _vm.WindowIntegrations.CurrentThemeMode.ToString(),
            "themepalette" => _vm.WindowIntegrations.CurrentPalette.ToString(),
            "language" => _vm.WindowIntegrations.CurrentLanguage.ToString(),
            "useacrylicbackground" => _vm.WindowIntegrations.UseAcrylicBackground,
            "acrylicbackgroundopacity" => (int)_vm.WindowIntegrations.AcrylicBackgroundOpacity,
            "reducedmotion" => _vm.WindowIntegrations.ReducedMotion,
            "bootstrapperstyle" => _vm.WindowIntegrations.SelectedBootstrapperStyle.ToString(),
            "bootstrappertitle" => _vm.WindowIntegrations.BootstrapperTitle,
            "bootstrappericon" => _vm.WindowIntegrations.SelectedBootstrapperIcon.ToString(),
            "bootstrappericoncustomlocation" => _vm.WindowIntegrations.BootstrapperIconCustomLocation,
            "robloxicon" => _vm.WindowIntegrations.SelectedRobloxIcon.ToString(),
            "robloxtitle" => _vm.WindowIntegrations.RobloxTitle,
            "robloxiconcustomlocation" => _vm.WindowIntegrations.RobloxIconCustomLocation,
            "customthemename" => _vm.WindowIntegrations.CustomThemeName,
            "showlaunchertrayicon" => _vm.LaunchSettings.ShowLauncherTrayIcon,
            "minimizetotray" => _vm.WindowIntegrations.MinimizeToTray,
            "checkforupdates" => _vm.LaunchSettings.CheckForUpdates,
            "checkforappupdates" => _vm.LaunchSettings.CheckForAppUpdates,
            "runonstartup" => _vm.LaunchSettings.RunOnStartup,
            "backgroundupdatesenabled" => _vm.LaunchSettings.BackgroundUpdatesEnabled,
            "confirmlaunches" => _vm.LaunchSettings.ConfirmLaunches,
            "forcereinstall" => _vm.LaunchSettings.ForceReinstall,
            "wpfsoftwarerender" => _vm.LaunchSettings.WPFSoftwareRender,
            "developermode" => _vm.LaunchSettings.DeveloperMode,
            "debugdisableversionpackagecleanup" => _vm.LaunchSettings.DebugDisableVersionPackageCleanup,
            "channel" => _vm.LaunchSettings.Channel,
            "channelchangemode" => _vm.LaunchSettings.SelectedChannelChangeMode.ToString(),
            "robloxdomain" => _vm.LaunchSettings.RobloxDomain,
            "locale" => _vm.LaunchSettings.Locale,
            "forcerobloxlanguage" => _vm.LaunchSettings.ForceRobloxLanguage,
            "frameratecap" => _vm.LaunchSettings.FramerateCap,
            "readonlylocked" => _vm.LaunchSettings.ReadOnlyLocked,
            "mousesensitivity" => _vm.LaunchSettings.MouseSensitivity,
            "savedqualitylevel" => _vm.LaunchSettings.SavedQualityLevel,
            "vrenabled" => _vm.LaunchSettings.VREnabled,
            "preferredtransparency" => _vm.LaunchSettings.PreferredTransparency,
            "globalreducedmotion" => _vm.LaunchSettings.ReducedMotion,
            "preferredtextsize" => _vm.LaunchSettings.PreferredTextSize,
            "cleaneroptions" => _vm.WindowIntegrations.SelectedCleanerOption.ToString(),
            "cleanrobloxcache" => _vm.WindowIntegrations.CleanRobloxCache,
            "cleanrobloxstudiocache" => _vm.WindowIntegrations.CleanRobloxStudioCache,
            "cleanrobloxlogs" => _vm.WindowIntegrations.CleanRobloxLogs,
            "cleanbababooeystraplogs" => _vm.WindowIntegrations.CleanBaBaBooeyStrapLogs,
            "cleanrobloxcrashdumps" => _vm.WindowIntegrations.CleanRobloxCrashDumps,
            "usefastflagmanager" => _vm.FastFlags.UseFastFlagManager,
            "selectedsoundpack" => _vm.Studio.SelectedSoundPack.ToString(),
            "oldavatarbackgroundenabled" => _vm.Mods.OldAvatarBackgroundEnabled,
            "multiinstanceenabled" => _vm.AccountManagement.MultiInstanceEnabled,
            "multiinstancelaunchdelayms" => _vm.AccountManagement.MultiInstanceLaunchDelayMs,
            "enablewindowmanipulation" => _vm.WindowIntegrations.EnableWindowManipulation,
            "fakeborderlessfullscreen" => _vm.WindowIntegrations.FakeBorderlessFullscreen,
            "enableactivitytracking" => _vm.WindowIntegrations.EnableActivityTracking,
            "usediscordrichpresence" => _vm.WindowIntegrations.UseDiscordRichPresence,
            "discordclientid" => _vm.WindowIntegrations.DiscordClientId,
            "richpresencestatusdisplaytype" => _vm.WindowIntegrations.RichPresenceStatusDisplayType.ToString(),
            "hiderpcbuttons" => _vm.WindowIntegrations.HideRPCButtons,
            "showaccountonrichpresence" => _vm.WindowIntegrations.ShowAccountOnRichPresence,
            "showserverdetails" => _vm.WindowIntegrations.ShowServerDetails,
            "enablebettermatchmaking" => _vm.WindowIntegrations.EnableBetterMatchmaking,
            "enablebettermatchmakingrandomization" => _vm.WindowIntegrations.EnableBetterMatchmakingRandomization,
            "hudenabled" => _vm.Companion.HudEnabled,
            "hudhotkey" => _vm.Companion.HudHotkey,
            "commandbarhotkey" => _vm.Companion.CommandBarHotkey,
            "hudopacity" => _vm.Companion.HudOpacity,
            "hudcorner" => _vm.Companion.HudCorner.ToString(),
            "automutebackgroundinstances" => _vm.Companion.AutoMuteBackgroundInstances,
            "activeinstancepriority" => _vm.Companion.ActiveInstancePriority.ToString(),
            "backgroundinstanceecoqos" => _vm.Companion.BackgroundInstanceEcoQoS,
            "autoborderlessonlaunch" => _vm.Companion.AutoBorderlessOnLaunch,
            "complianceacknowledged" => _vm.Companion.ComplianceAcknowledged,
            "defaultwindowtilingmode" => _settingsManager.Prop.DefaultWindowTilingMode.ToString(),
            "floatingswitcherbarenabled" => _settingsManager.Prop.FloatingSwitcherBarEnabled,
            "floatingswitcherbarautoshow" => _settingsManager.Prop.FloatingSwitcherBarAutoShow,
            "enablequickswitcherhotkey" => _settingsManager.Prop.EnableQuickSwitcherHotkey,
            "quickswitcherhotkey" => _settingsManager.Prop.QuickSwitcherHotkey,
            "enablecyclewindowhotkey" => _settingsManager.Prop.EnableCycleWindowHotkey,
            "cyclewindowhotkey" => _settingsManager.Prop.CycleWindowHotkey,
            "enablecyclepreviouswindowhotkey" => _settingsManager.Prop.EnableCyclePreviousWindowHotkey,
            "cyclepreviouswindowhotkey" => _settingsManager.Prop.CyclePreviousWindowHotkey,
            "enabledirectslothotkeys" => _settingsManager.Prop.EnableDirectSlotHotkeys,
            "directslothotkeymodifier" => _settingsManager.Prop.DirectSlotHotkeyModifier,
            "enablewindowswitchhighlight" => _settingsManager.Prop.EnableWindowSwitchHighlight,
            "restoreaccountwindowbounds" => _settingsManager.Prop.RestoreAccountWindowBounds,
            "autotagmultiinstancewindowtitle" => _settingsManager.Prop.AutoTagMultiInstanceWindowTitle,
            "multiinstancewindowtitletemplate" => _settingsManager.Prop.MultiInstanceWindowTitleTemplate,
            "preferredtilingmonitordevice" => _settingsManager.Prop.PreferredTilingMonitorDevice,
            "mainsideprimarymonitordevice" => _settingsManager.Prop.MainSidePrimaryMonitorDevice,
            "mainsidesecondarymonitordevice" => _settingsManager.Prop.MainSideSecondaryMonitorDevice,
            _ => null
        };

        if (raw == null && !key.Equals("customThemeName", StringComparison.OrdinalIgnoreCase) &&
            !key.EndsWith("MonitorDevice", StringComparison.OrdinalIgnoreCase))
        {
            value = default;
            return false;
        }

        value = JsonSerializer.SerializeToElement(raw, UiBridgeJson.Options);
        return true;
    }

    private void ApplySingleField(string key, JsonElement value)
    {
        switch (key.ToLowerInvariant())
        {
            case "uistyle":
                if (Enum.TryParse<UiStyle>(value.GetString(), true, out var uiStyle))
                    _vm.WindowIntegrations.CurrentUiStyle = uiStyle;
                break;
            case "animationintensity":
                if (Enum.TryParse<AnimationIntensity>(value.GetString(), true, out var intensity))
                    _vm.WindowIntegrations.CurrentAnimationIntensity = intensity;
                break;
            case "thememode":
                if (Enum.TryParse<ThemeMode>(value.GetString(), true, out var themeMode))
                    _vm.WindowIntegrations.CurrentThemeMode = themeMode;
                break;
            case "themepalette":
                if (Enum.TryParse<ThemePalette>(value.GetString(), true, out var palette))
                    _vm.WindowIntegrations.CurrentPalette = palette;
                break;
            case "language":
                if (Enum.TryParse<AppLanguage>(value.GetString(), true, out var lang))
                    _vm.WindowIntegrations.CurrentLanguage = lang;
                break;
            case "useacrylicbackground":
                _vm.WindowIntegrations.UseAcrylicBackground = value.GetBoolean();
                break;
            case "acrylicbackgroundopacity":
                _vm.WindowIntegrations.AcrylicBackgroundOpacity = (byte)Math.Clamp(value.GetInt32(), 0, 255);
                break;
            case "reducedmotion":
                _vm.WindowIntegrations.ReducedMotion = value.GetBoolean();
                break;
            case "bootstrapperstyle":
                if (Enum.TryParse<BootstrapperStyle>(value.GetString(), true, out var bStyle))
                    _vm.WindowIntegrations.SelectedBootstrapperStyle = bStyle;
                break;
            case "bootstrappertitle":
                _vm.WindowIntegrations.BootstrapperTitle = value.GetString() ?? "BaBaBooeyStrap";
                break;
            case "bootstrappericon":
                if (Enum.TryParse<BootstrapperIcon>(value.GetString(), true, out var bIcon))
                    _vm.WindowIntegrations.SelectedBootstrapperIcon = bIcon;
                break;
            case "bootstrappericoncustomlocation":
                _vm.WindowIntegrations.BootstrapperIconCustomLocation = value.GetString() ?? string.Empty;
                break;
            case "robloxicon":
                if (Enum.TryParse<RobloxIcon>(value.GetString(), true, out var rIcon))
                    _vm.WindowIntegrations.SelectedRobloxIcon = rIcon;
                break;
            case "robloxtitle":
                _vm.WindowIntegrations.RobloxTitle = value.GetString() ?? "Roblox";
                break;
            case "robloxiconcustomlocation":
                _vm.WindowIntegrations.RobloxIconCustomLocation = value.GetString() ?? string.Empty;
                break;
            case "customthemename":
                _vm.WindowIntegrations.CustomThemeName = value.ValueKind == JsonValueKind.Null ? null : value.GetString();
                break;
            case "showlaunchertrayicon":
                _vm.LaunchSettings.ShowLauncherTrayIcon = value.GetBoolean();
                break;
            case "minimizetotray":
                _vm.WindowIntegrations.MinimizeToTray = value.GetBoolean();
                break;
            case "checkforupdates":
                _vm.LaunchSettings.CheckForUpdates = value.GetBoolean();
                break;
            case "checkforappupdates":
                _vm.LaunchSettings.CheckForAppUpdates = value.GetBoolean();
                break;
            case "runonstartup":
                _vm.LaunchSettings.RunOnStartup = value.GetBoolean();
                break;
            case "backgroundupdatesenabled":
                _vm.LaunchSettings.BackgroundUpdatesEnabled = value.GetBoolean();
                break;
            case "confirmlaunches":
                _vm.LaunchSettings.ConfirmLaunches = value.GetBoolean();
                break;
            case "forcereinstall":
                _vm.LaunchSettings.ForceReinstall = value.GetBoolean();
                break;
            case "wpfsoftwarerender":
                _vm.LaunchSettings.WPFSoftwareRender = value.GetBoolean();
                break;
            case "developermode":
                _vm.LaunchSettings.DeveloperMode = value.GetBoolean();
                break;
            case "debugdisableversionpackagecleanup":
                _vm.LaunchSettings.DebugDisableVersionPackageCleanup = value.GetBoolean();
                break;
            case "channel":
                _vm.LaunchSettings.Channel = value.GetString() ?? "production";
                break;
            case "channelchangemode":
                if (Enum.TryParse<ChannelChangeMode>(value.GetString(), true, out var cMode))
                    _vm.LaunchSettings.SelectedChannelChangeMode = cMode;
                break;
            case "robloxdomain":
                _vm.LaunchSettings.RobloxDomain = value.GetString() ?? "roblox.com";
                break;
            case "locale":
                _vm.LaunchSettings.Locale = value.GetString() ?? "nil";
                break;
            case "forcerobloxlanguage":
                _vm.LaunchSettings.ForceRobloxLanguage = value.GetBoolean();
                break;
            case "frameratecap":
                _vm.LaunchSettings.FramerateCap = value.GetInt32();
                break;
            case "readonlylocked":
                _vm.LaunchSettings.ReadOnlyLocked = value.GetBoolean();
                break;
            case "mousesensitivity":
                _vm.LaunchSettings.MouseSensitivity = (float)value.GetDouble();
                break;
            case "savedqualitylevel":
                _vm.LaunchSettings.SavedQualityLevel = value.GetInt32();
                break;
            case "vrenabled":
                _vm.LaunchSettings.VREnabled = value.GetBoolean();
                break;
            case "preferredtransparency":
                _vm.LaunchSettings.PreferredTransparency = (float)value.GetDouble();
                break;
            case "globalreducedmotion":
                _vm.LaunchSettings.ReducedMotion = value.GetBoolean();
                break;
            case "preferredtextsize":
                _vm.LaunchSettings.PreferredTextSize = value.GetInt32();
                break;
            case "cleaneroptions":
                if (Enum.TryParse<CleanerOptions>(value.GetString(), true, out var cleanOpt))
                    _vm.WindowIntegrations.SelectedCleanerOption = cleanOpt;
                break;
            case "cleanrobloxcache":
                _vm.WindowIntegrations.CleanRobloxCache = value.GetBoolean();
                break;
            case "cleanrobloxstudiocache":
                _vm.WindowIntegrations.CleanRobloxStudioCache = value.GetBoolean();
                break;
            case "cleanrobloxlogs":
                _vm.WindowIntegrations.CleanRobloxLogs = value.GetBoolean();
                break;
            case "cleanbababooeystraplogs":
                _vm.WindowIntegrations.CleanBaBaBooeyStrapLogs = value.GetBoolean();
                break;
            case "cleanrobloxcrashdumps":
                _vm.WindowIntegrations.CleanRobloxCrashDumps = value.GetBoolean();
                break;
            case "usefastflagmanager":
                _vm.FastFlags.UseFastFlagManager = value.GetBoolean();
                break;
            case "selectedsoundpack":
                if (Enum.TryParse<SoundPackPreset>(value.GetString(), true, out var soundPack))
                    _vm.Studio.SelectedSoundPack = soundPack;
                break;
            case "oldavatarbackgroundenabled":
                _vm.Mods.OldAvatarBackgroundEnabled = value.GetBoolean();
                break;
            case "multiinstanceenabled":
                _vm.AccountManagement.MultiInstanceEnabled = value.GetBoolean();
                break;
            case "multiinstancelaunchdelayms":
                _vm.AccountManagement.MultiInstanceLaunchDelayMs = value.GetInt32();
                break;
            case "enablewindowmanipulation":
                _vm.WindowIntegrations.EnableWindowManipulation = value.GetBoolean();
                break;
            case "fakeborderlessfullscreen":
                _vm.WindowIntegrations.FakeBorderlessFullscreen = value.GetBoolean();
                break;
            case "enableactivitytracking":
                _vm.WindowIntegrations.EnableActivityTracking = value.GetBoolean();
                break;
            case "usediscordrichpresence":
                _vm.WindowIntegrations.UseDiscordRichPresence = value.GetBoolean();
                break;
            case "discordclientid":
                _vm.WindowIntegrations.DiscordClientId = value.GetString() ?? string.Empty;
                break;
            case "richpresencestatusdisplaytype":
                if (Enum.TryParse<DiscordRPCStatusDisplay>(value.GetString(), true, out var rpcDisp))
                    _vm.WindowIntegrations.RichPresenceStatusDisplayType = rpcDisp;
                break;
            case "hiderpcbuttons":
                _vm.WindowIntegrations.HideRPCButtons = value.GetBoolean();
                break;
            case "showaccountonrichpresence":
                _vm.WindowIntegrations.ShowAccountOnRichPresence = value.GetBoolean();
                break;
            case "showserverdetails":
                _vm.WindowIntegrations.ShowServerDetails = value.GetBoolean();
                break;
            case "enablebettermatchmaking":
                _vm.WindowIntegrations.EnableBetterMatchmaking = value.GetBoolean();
                break;
            case "enablebettermatchmakingrandomization":
                _vm.WindowIntegrations.EnableBetterMatchmakingRandomization = value.GetBoolean();
                break;
            case "hudenabled":
                _vm.Companion.HudEnabled = value.GetBoolean();
                break;
            case "hudhotkey":
                _vm.Companion.HudHotkey = value.GetString() ?? string.Empty;
                break;
            case "commandbarhotkey":
                _vm.Companion.CommandBarHotkey = value.GetString() ?? string.Empty;
                break;
            case "hudopacity":
                _vm.Companion.HudOpacity = value.GetDouble();
                break;
            case "hudcorner":
                if (Enum.TryParse<HudCorner>(value.GetString(), true, out var corner))
                    _vm.Companion.HudCorner = corner;
                break;
            case "automutebackgroundinstances":
                _vm.Companion.AutoMuteBackgroundInstances = value.GetBoolean();
                break;
            case "activeinstancepriority":
                if (Enum.TryParse<ProcessPriorityClass>(value.GetString(), true, out var prio))
                    _vm.Companion.ActiveInstancePriority = prio;
                break;
            case "backgroundinstanceecoqos":
                _vm.Companion.BackgroundInstanceEcoQoS = value.GetBoolean();
                break;
            case "autoborderlessonlaunch":
                _vm.Companion.AutoBorderlessOnLaunch = value.GetBoolean();
                break;
            case "complianceacknowledged":
                _vm.Companion.ComplianceAcknowledged = value.GetBoolean();
                break;
            case "defaultwindowtilingmode":
                if (Enum.TryParse<WindowTilingMode>(value.GetString(), true, out var tileMode) && Enum.IsDefined(tileMode))
                    _settingsManager.Prop.DefaultWindowTilingMode = tileMode;
                break;
            case "floatingswitcherbarenabled":
                _settingsManager.Prop.FloatingSwitcherBarEnabled = value.GetBoolean();
                break;
            case "floatingswitcherbarautoshow":
                _settingsManager.Prop.FloatingSwitcherBarAutoShow = value.GetBoolean();
                break;
            case "enablequickswitcherhotkey":
                _settingsManager.Prop.EnableQuickSwitcherHotkey = value.GetBoolean();
                break;
            case "quickswitcherhotkey":
                _settingsManager.Prop.QuickSwitcherHotkey = value.GetString() ?? string.Empty;
                break;
            case "enablecyclewindowhotkey":
                _settingsManager.Prop.EnableCycleWindowHotkey = value.GetBoolean();
                break;
            case "cyclewindowhotkey":
                _settingsManager.Prop.CycleWindowHotkey = value.GetString() ?? string.Empty;
                break;
            case "enablecyclepreviouswindowhotkey":
                _settingsManager.Prop.EnableCyclePreviousWindowHotkey = value.GetBoolean();
                break;
            case "cyclepreviouswindowhotkey":
                _settingsManager.Prop.CyclePreviousWindowHotkey = value.GetString() ?? string.Empty;
                break;
            case "enabledirectslothotkeys":
                _settingsManager.Prop.EnableDirectSlotHotkeys = value.GetBoolean();
                break;
            case "directslothotkeymodifier":
                _settingsManager.Prop.DirectSlotHotkeyModifier = value.GetString() ?? "Ctrl+Alt";
                break;
            case "enablewindowswitchhighlight":
                _settingsManager.Prop.EnableWindowSwitchHighlight = value.GetBoolean();
                break;
            case "restoreaccountwindowbounds":
                _settingsManager.Prop.RestoreAccountWindowBounds = value.GetBoolean();
                break;
            case "autotagmultiinstancewindowtitle":
                _settingsManager.Prop.AutoTagMultiInstanceWindowTitle = value.GetBoolean();
                break;
            case "multiinstancewindowtitletemplate":
                _settingsManager.Prop.MultiInstanceWindowTitleTemplate = value.GetString() ?? Settings.DefaultMultiInstanceWindowTitleTemplate;
                break;
            case "preferredtilingmonitordevice":
                _settingsManager.Prop.PreferredTilingMonitorDevice = value.ValueKind == JsonValueKind.Null ? null : value.GetString();
                break;
            case "mainsideprimarymonitordevice":
                _settingsManager.Prop.MainSidePrimaryMonitorDevice = value.ValueKind == JsonValueKind.Null ? null : value.GetString();
                break;
            case "mainsidesecondarymonitordevice":
                _settingsManager.Prop.MainSideSecondaryMonitorDevice = value.ValueKind == JsonValueKind.Null ? null : value.GetString();
                break;
        }
    }

    private object SaveExperienceProfile(JsonElement? parameters)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } obj)
            throw new ArgumentException("Missing profile payload.");

        int? framerateCap = GetInt(obj, "framerateCap");
        int? graphicsQuality = GetInt(obj, "graphicsQualityLevel");
        RobloxClientSettingsProfile? clientSettings = framerateCap.HasValue || graphicsQuality.HasValue
            ? new RobloxClientSettingsProfile
            {
                FramerateCap = framerateCap,
                QualityLevel = graphicsQuality
            }
            : null;

        var profile = new ExperienceProfile
        {
            Id = GetString(obj, "id") is { Length: > 0 } existingId ? existingId : Guid.NewGuid().ToString("N")[..12],
            Name = GetString(obj, "name") ?? string.Empty,
            PlaceId = GetLong(obj, "placeId"),
            UniverseId = GetLong(obj, "universeId"),
            ClientSettings = clientSettings,
            WindowLayoutPreset = GetString(obj, "windowTilingMode") ?? GetString(obj, "windowLayoutPreset"),
            CompanionHudEnabled = GetBool(obj, "companionHudEnabled"),
            Notes = GetString(obj, "notes")?.Trim() ?? string.Empty
        };

        if (obj.TryGetProperty("fastFlagOverrides", out var overridesEl) && overridesEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var kv in overridesEl.EnumerateObject())
            {
                if (!string.IsNullOrWhiteSpace(kv.Name))
                {
                    profile.FastFlagOverrides[kv.Name.Trim()] = kv.Value.ValueKind == JsonValueKind.String
                        ? kv.Value.GetString() ?? string.Empty
                        : kv.Value.GetRawText();
                }
            }
        }

        bool saved = _vm.Studio.SaveExperienceProfile(profile, out string? error);
        if (saved)
        {
            _vm.SaveSettings(_settingsManager, applyFastFlagPresets: false);
        }

        return new { saved, error, state = BuildStateSnapshot() };
    }

    private object PreviewFastFlagDiff(JsonElement? parameters)
    {
        var proposed = ParseProposedFlags(parameters);
        var current = _vm.FastFlags.FastFlagManager.Flags.ToDictionary(
            kv => kv.Key,
            kv => (object?)kv.Value,
            StringComparer.OrdinalIgnoreCase);

        var diffs = _vm.Studio.ComputeDiff(current, proposed)
            .Select(d => new FastFlagDiffDto
            {
                Kind = d.Kind.ToString(),
                Key = d.Key,
                OldValue = d.OldValue?.ToString(),
                NewValue = d.NewValue?.ToString()
            })
            .ToList();

        return new { diffs };
    }

    private async Task<object> ApplyFastFlagBatchAsync(JsonElement? parameters, CancellationToken ct)
    {
        bool createSnapshot = GetBool(parameters, "createSnapshot") ?? true;
        string snapshotLabel = GetString(parameters, "snapshotLabel") ?? $"Studio {DateTime.Now:HH:mm:ss}";

        if (createSnapshot)
        {
            await _vm.Studio.CreateSnapshotAsync(snapshotLabel, ct).ConfigureAwait(true);
        }

        if (parameters is { ValueKind: JsonValueKind.Object } obj &&
            obj.TryGetProperty("useFastFlagManager", out var useEl) &&
            useEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            _vm.FastFlags.UseFastFlagManager = useEl.GetBoolean();
        }

        var proposed = ParseProposedFlags(parameters);
        var manager = _vm.FastFlags.FastFlagManager;
        foreach (string key in manager.Flags.Keys.ToList())
        {
            if (!proposed.ContainsKey(key))
            {
                manager.RemoveFlag(key);
            }
        }

        foreach (var kv in proposed)
        {
            manager.SetFlag(kv.Key, kv.Value ?? string.Empty);
        }

        manager.Save();
        _vm.FastFlags.LoadFastFlagPresets();
        _vm.SaveSettings(_settingsManager, applyFastFlagPresets: false);
        await _vm.Studio.RefreshSnapshotsAsync(ct).ConfigureAwait(true);

        return new
        {
            applied = true,
            payload = BuildFastFlagWorkspacePayload(),
            state = BuildStateSnapshot()
        };
    }

    private Dictionary<string, object?> ParseProposedFlags(JsonElement? parameters)
    {
        var proposed = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (parameters is not { ValueKind: JsonValueKind.Object } obj)
            return proposed;

        if (obj.TryGetProperty("rawJson", out var rawEl) && rawEl.ValueKind == JsonValueKind.String)
        {
            string raw = rawEl.GetString() ?? "{}";
            var parsed = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(raw);
            if (parsed != null)
            {
                foreach (var kv in parsed)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key))
                    {
                        proposed[kv.Key.Trim()] = ConvertJsonValue(kv.Value);
                    }
                }
            }
            return proposed;
        }

        if (obj.TryGetProperty("flags", out var flagsEl) && flagsEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var kv in flagsEl.EnumerateObject())
            {
                if (!string.IsNullOrWhiteSpace(kv.Name))
                {
                    proposed[kv.Name.Trim()] = ConvertJsonValue(kv.Value);
                }
            }
        }

        return proposed;
    }

    private static object ConvertJsonValue(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => el.TryGetInt64(out long l) ? l : el.GetDouble(),
        JsonValueKind.String => ParseTypedString(el.GetString() ?? string.Empty),
        _ => el.GetRawText()
    };

    private static object ParseTypedString(string raw)
    {
        if (bool.TryParse(raw, out bool b)) return b;
        if (long.TryParse(raw, out long l)) return l;
        if (double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d)) return d;
        return raw;
    }

    private FastFlagWorkspacePayload BuildFastFlagWorkspacePayload()
    {
        var manager = _vm.FastFlags.FastFlagManager;
        manager.Load();
        var entries = new List<FastFlagEntryDto>();
        foreach (var kv in manager.Flags.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            var inspection = _vm.Studio.InspectFlag(kv.Key, kv.Value);
            entries.Add(new FastFlagEntryDto
            {
                Name = kv.Key,
                Value = kv.Value?.ToString() ?? string.Empty,
                RawType = kv.Value is bool ? "bool" : kv.Value is int or long or double or float ? "number" : "string",
                SafetyLevel = inspection.SafetyLevel.ToString(),
                ExpectedType = inspection.ExpectedType.ToString(),
                AdvisoryNote = inspection.AdvisoryNote ?? string.Empty
            });
        }

        string rawJson = JsonSerializer.Serialize(manager.Flags, new JsonSerializerOptions { WriteIndented = true });
        return new FastFlagWorkspacePayload
        {
            UseFastFlagManager = _vm.FastFlags.UseFastFlagManager,
            Entries = entries,
            Presets = BuildFastFlagPresets(),
            Snapshots = _vm.Studio.Snapshots.Select(MapSnapshotDto).ToList(),
            RawJson = rawJson
        };
    }

    private string? BuildSoundPreviewDataUrl(SoundPackPreset preset)
    {
        try
        {
            using var stream = _vm.Studio.OpenSoundPreview(preset);
            if (stream == null) return null;

            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            if (ms.Length == 0) return null;
            return "data:audio/mpeg;base64," + Convert.ToBase64String(ms.ToArray());
        }
        catch (Exception ex)
        {
            Logger.DebugStatic("UiBridge.SoundPreview", $"Sound preview skipped: {ex.Message}");
            return null;
        }
    }

    private static void OpenLocalFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    public AppBootstrapDto BuildBootstrap() => new()
    {
        State = BuildStateSnapshot(),
        Strings = LocalizationService.Instance.GetCatalog(LocalizationService.Instance.CurrentLanguageTag)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
        EnStrings = LocalizationService.Instance.GetCatalog(LocalizationService.EnglishTag)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
        ZhStrings = LocalizationService.Instance.GetCatalog(LocalizationService.TraditionalChineseTag)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
        NeedsOnboarding = _needsOnboardingProvider(),
        AppVersion = _vm.LaunchSettings.AppVersion,
        RuntimeInfo = _vm.LaunchSettings.RuntimeInfo,
        Paths = new UiPathsDto
        {
            Base = _paths.Base,
            Versions = _paths.Versions,
            Logs = _paths.Logs,
            Modifications = _paths.Modifications
        },
        Monitors = _vm.AccountManagement.AvailableMonitors.Select(m => new MonitorDto
        {
            DeviceName = m.DeviceName,
            DisplayName = m.DisplayLabel,
            IsPrimary = m.IsPrimary,
            Width = m.WorkArea.Width,
            Height = m.WorkArea.Height
        }).ToList(),
        GlobalMirrors = _vm.LaunchSettings.GlobalMirrors.ToList(),
        CustomThemes = _vm.WindowIntegrations.AvailableCustomThemes.ToList(),
        ActiveTheme = _vm.WindowIntegrations.CustomThemeName
    };

    public AppStateSnapshotDto BuildStateSnapshot()
    {
        var resolvedTheme = ThemeService.ResolveApplicationTheme(_vm.WindowIntegrations.CurrentThemeMode) == ApplicationTheme.Light
            ? "Light"
            : "Dark";

        return new AppStateSnapshotDto
        {
            Appearance = new AppearanceStateDto
            {
                UiStyle = _vm.WindowIntegrations.CurrentUiStyle.ToString(),
                AnimationIntensity = _vm.WindowIntegrations.CurrentAnimationIntensity.ToString(),
                ThemeMode = _vm.WindowIntegrations.CurrentThemeMode.ToString(),
                ResolvedTheme = resolvedTheme,
                ThemePalette = _vm.WindowIntegrations.CurrentPalette.ToString(),
                Language = _vm.WindowIntegrations.CurrentLanguage.ToString(),
                ResolvedLanguageTag = LocalizationService.Instance.CurrentLanguageTag,
                UseAcrylicBackground = _vm.WindowIntegrations.UseAcrylicBackground,
                AcrylicBackgroundOpacity = _vm.WindowIntegrations.AcrylicBackgroundOpacity,
                ReducedMotion = _vm.WindowIntegrations.ReducedMotion,
                BootstrapperStyle = _vm.WindowIntegrations.SelectedBootstrapperStyle.ToString(),
                BootstrapperTitle = _vm.WindowIntegrations.BootstrapperTitle,
                BootstrapperIcon = _vm.WindowIntegrations.SelectedBootstrapperIcon.ToString(),
                BootstrapperIconCustomLocation = _vm.WindowIntegrations.BootstrapperIconCustomLocation,
                RobloxIcon = _vm.WindowIntegrations.SelectedRobloxIcon.ToString(),
                RobloxTitle = _vm.WindowIntegrations.RobloxTitle,
                RobloxIconCustomLocation = _vm.WindowIntegrations.RobloxIconCustomLocation,
                CustomThemeName = _vm.WindowIntegrations.CustomThemeName,
                ShowLauncherTrayIcon = _vm.LaunchSettings.ShowLauncherTrayIcon,
                MinimizeToTray = _vm.WindowIntegrations.MinimizeToTray
            },
            Behaviour = new BehaviourStateDto
            {
                CheckForUpdates = _vm.LaunchSettings.CheckForUpdates,
                CheckForAppUpdates = _vm.LaunchSettings.CheckForAppUpdates,
                RunOnStartup = _vm.LaunchSettings.RunOnStartup,
                BackgroundUpdatesEnabled = _vm.LaunchSettings.BackgroundUpdatesEnabled,
                ConfirmLaunches = _vm.LaunchSettings.ConfirmLaunches,
                ForceReinstall = _vm.LaunchSettings.ForceReinstall,
                WpfSoftwareRender = _vm.LaunchSettings.WPFSoftwareRender,
                DeveloperMode = _vm.LaunchSettings.DeveloperMode,
                DebugDisableVersionPackageCleanup = _vm.LaunchSettings.DebugDisableVersionPackageCleanup,
                CleanerOptions = _vm.WindowIntegrations.SelectedCleanerOption.ToString(),
                CleanRobloxCache = _vm.WindowIntegrations.CleanRobloxCache,
                CleanRobloxStudioCache = _vm.WindowIntegrations.CleanRobloxStudioCache,
                CleanRobloxLogs = _vm.WindowIntegrations.CleanRobloxLogs,
                CleanBaBaBooeyStrapLogs = _vm.WindowIntegrations.CleanBaBaBooeyStrapLogs,
                CleanRobloxCrashDumps = _vm.WindowIntegrations.CleanRobloxCrashDumps,
                CleanerStatusText = _vm.WindowIntegrations.CleanerStatusText,
                IsCleaning = _vm.WindowIntegrations.IsCleaning,
                AppUpdateStatusText = _vm.LaunchSettings.AppUpdateStatusText,
                IsCheckingAppUpdate = _vm.LaunchSettings.IsCheckingAppUpdate,
                LiveLogs = _vm.LaunchSettings.LiveLogEntries.TakeLast(150).ToList()
            },
            Channel = new ChannelStateDto
            {
                Channel = _vm.LaunchSettings.Channel,
                ChannelChangeMode = _vm.LaunchSettings.SelectedChannelChangeMode.ToString(),
                RobloxDomain = _vm.LaunchSettings.RobloxDomain,
                Locale = _vm.LaunchSettings.Locale,
                ForceRobloxLanguage = _vm.LaunchSettings.ForceRobloxLanguage,
                EffectiveLocalePreview = _vm.LaunchSettings.EffectiveRobloxLocalePreview,
                InstalledPlayerVersion = _vm.LaunchSettings.InstalledPlayerVersion,
                CdnTestResult = _vm.LaunchSettings.CdnTestResult,
                IsTestingCdn = _vm.LaunchSettings.IsTestingCdn
            },
            GlobalRoblox = new GlobalRobloxStateDto
            {
                FramerateCap = _vm.LaunchSettings.FramerateCap,
                ReadOnlyLocked = _vm.LaunchSettings.ReadOnlyLocked,
                MouseSensitivity = _vm.LaunchSettings.MouseSensitivity,
                SavedQualityLevel = _vm.LaunchSettings.SavedQualityLevel,
                VrEnabled = _vm.LaunchSettings.VREnabled,
                PreferredTransparency = _vm.LaunchSettings.PreferredTransparency,
                ReducedMotion = _vm.LaunchSettings.ReducedMotion,
                PreferredTextSize = _vm.LaunchSettings.PreferredTextSize
            },
            Integrations = new IntegrationsStateDto
            {
                EnableWindowManipulation = _vm.WindowIntegrations.EnableWindowManipulation,
                FakeBorderlessFullscreen = _vm.WindowIntegrations.FakeBorderlessFullscreen,
                EnableActivityTracking = _vm.WindowIntegrations.EnableActivityTracking,
                UseDiscordRichPresence = _vm.WindowIntegrations.UseDiscordRichPresence,
                DiscordClientId = _vm.WindowIntegrations.DiscordClientId,
                RichPresenceStatusDisplayType = _vm.WindowIntegrations.RichPresenceStatusDisplayType.ToString(),
                HideRpcButtons = _vm.WindowIntegrations.HideRPCButtons,
                ShowAccountOnRichPresence = _vm.WindowIntegrations.ShowAccountOnRichPresence,
                ShowServerDetails = _vm.WindowIntegrations.ShowServerDetails,
                EnableBetterMatchmaking = _vm.WindowIntegrations.EnableBetterMatchmaking,
                EnableBetterMatchmakingRandomization = _vm.WindowIntegrations.EnableBetterMatchmakingRandomization,
                CustomIntegrations = _vm.WindowIntegrations.CustomIntegrations.Select(c => new CustomIntegrationDto
                {
                    Name = c.Name,
                    Location = c.Location,
                    LaunchArgs = c.LaunchArgs,
                    Delay = c.Delay,
                    PreLaunch = c.PreLaunch,
                    AutoClose = c.AutoClose
                }).ToList()
            },
            MultiInstance = new MultiInstanceStateDto
            {
                MultiInstanceEnabled = _vm.AccountManagement.MultiInstanceEnabled,
                MultiInstanceLaunchDelayMs = _vm.AccountManagement.MultiInstanceLaunchDelayMs,
                OwnsMutex = _vm.AccountManagement.OwnsMutex,
                WaitingForMutex = _vm.AccountManagement.WaitingForMutex,
                MutexBadgeText = _vm.AccountManagement.MutexBadgeText,
                IsProtocolRegistered = _vm.AccountManagement.IsProtocolRegistered,
                ProtocolStatusText = _vm.AccountManagement.ProtocolStatusText,
                RunningPidsText = _vm.AccountManagement.RunningPidsText,
                RestoreAccountWindowBounds = _settingsManager.Prop.RestoreAccountWindowBounds,
                AutoTagMultiInstanceWindowTitle = _settingsManager.Prop.AutoTagMultiInstanceWindowTitle,
                MultiInstanceWindowTitleTemplate = _settingsManager.Prop.MultiInstanceWindowTitleTemplate,
                EnableQuickSwitcherHotkey = _settingsManager.Prop.EnableQuickSwitcherHotkey,
                QuickSwitcherHotkey = _settingsManager.Prop.QuickSwitcherHotkey,
                EnableCycleWindowHotkey = _settingsManager.Prop.EnableCycleWindowHotkey,
                CycleWindowHotkey = _settingsManager.Prop.CycleWindowHotkey,
                EnableCyclePreviousWindowHotkey = _settingsManager.Prop.EnableCyclePreviousWindowHotkey,
                CyclePreviousWindowHotkey = _settingsManager.Prop.CyclePreviousWindowHotkey,
                EnableDirectSlotHotkeys = _settingsManager.Prop.EnableDirectSlotHotkeys,
                DirectSlotHotkeyModifier = _settingsManager.Prop.DirectSlotHotkeyModifier,
                EnableWindowSwitchHighlight = _settingsManager.Prop.EnableWindowSwitchHighlight,
                FloatingSwitcherBarEnabled = _settingsManager.Prop.FloatingSwitcherBarEnabled,
                FloatingSwitcherBarAutoShow = _settingsManager.Prop.FloatingSwitcherBarAutoShow,
                DefaultWindowTilingMode = _settingsManager.Prop.DefaultWindowTilingMode.ToString(),
                PreferredTilingMonitorDevice = _settingsManager.Prop.PreferredTilingMonitorDevice,
                MainSidePrimaryMonitorDevice = _settingsManager.Prop.MainSidePrimaryMonitorDevice,
                MainSideSecondaryMonitorDevice = _settingsManager.Prop.MainSideSecondaryMonitorDevice,
                RunningInstances = _vm.AccountManagement.RunningInstances.Select(r => new RunningInstanceDto
                {
                    ProcessId = r.ProcessId,
                    WindowHandleHex = $"0x{r.WindowHandle.ToInt64():X}",
                    Title = r.ShortLabel,
                    AccountUsername = r.Username,
                    SlotIndex = r.SlotIndex,
                    MonitorIndex = r.MonitorIndex,
                    IsMinimized = r.IsMinimized,
                    IsFocused = r.IsFocused,
                    IsMuted = _mutedPids.TryGetValue(r.ProcessId, out bool muted) && muted
                }).ToList()
            },
            Accounts = new AccountsOverviewDto
            {
                IsLaunching = _vm.AccountManagement.IsLaunching,
                IsVerifyingCookies = _vm.AccountManagement.IsVerifyingCookies,
                PrimaryAccountId = _vm.AccountManagement.PrimaryAccount?.Id,
                SelectedAccountId = _vm.AccountManagement.SelectedAccount?.Id,
                IsFollowUserTargetMode = _vm.AccountManagement.IsFollowUserTargetMode,
                TargetName = _vm.AccountManagement.TargetName,
                LaunchTargetInput = _vm.AccountManagement.LaunchTargetInput,
                LaunchJobId = _vm.AccountManagement.LaunchJobId,
                ResolvedGameName = _vm.AccountManagement.ResolvedGameName,
                ResolvedGamePlaceIdText = _vm.AccountManagement.ResolvedGamePlaceIdText,
                ResolvedGameThumbnailUrl = _vm.AccountManagement.ResolvedGameThumbnailUrl,
                ResolvedOwnerAvatarUrl = _vm.AccountManagement.ResolvedOwnerAvatarUrl,
                ResolvedOwnerName = _vm.AccountManagement.ResolvedOwnerName,
                ActivityLogText = _vm.AccountManagement.ActivityLogText,
                Items = _vm.AccountManagement.AccountItems.Select(a => new AccountDto
                {
                    Id = a.Id,
                    Username = a.Username,
                    DisplayName = a.DisplayName,
                    UserId = a.UserId,
                    IsPrimary = a.IsPrimary,
                    IsChecked = a.IsChecked,
                    Notes = a.Notes,
                    AvatarUrl = a.AvatarUrl,
                    AvatarInitial = a.AvatarInitial,
                    SettingsSummary = a.SettingsSummary,
                    CookieHealth = a.CookieHealth.ToString(),
                    RunState = a.RunState.ToString(),
                    RunningProcessId = a.RunningProcessId,
                    RunningSlotIndex = a.RunningSlotIndex,
                    LastLaunchedAt = a.Account.LastLaunchedAt?.ToLocalTime().ToString("g")
                }).ToList(),
                SavedTargets = _vm.AccountManagement.SavedTargets.Select(t => new SavedTargetDto
                {
                    Id = t.Id,
                    Name = t.Name,
                    TargetInput = t.TargetInput,
                    JobId = t.JobId,
                    PlaceId = t.PlaceId,
                    UserId = t.UserId,
                    GameName = t.GameName,
                    ThumbnailUrl = t.ThumbnailUrl
                }).ToList()
            },
            Studio = new StudioOverviewDto
            {
                UseFastFlagManager = _vm.FastFlags.UseFastFlagManager,
                FastFlagCount = _vm.FastFlags.FastFlagManager.Flags.Count,
                ActiveModFileCount = _vm.Mods.ActiveModFileCount,
                CurrentFontStatus = _vm.Mods.CurrentFontStatus,
                SelectedCursorPreset = _vm.Mods.SelectedCursorPreset.ToString(),
                HasCustomDeathSound = _vm.Mods.HasCustomDeathSound,
                OldAvatarBackgroundEnabled = _vm.Mods.OldAvatarBackgroundEnabled,
                ActiveDefaultProfileId = _vm.Studio.ActiveDefaultProfileId,
                SelectedSoundPack = _vm.Studio.SelectedSoundPack.ToString(),
                ModConflictsSummary = _vm.Studio.ModConflictsSummary,
                ExperienceProfiles = _vm.Studio.ExperienceProfiles.Select(p => new ExperienceProfileDto
                {
                    Id = p.Id,
                    Name = p.Name,
                    PlaceId = p.PlaceId,
                    UniverseId = p.UniverseId,
                    Enabled = true,
                    FramerateCap = p.ClientSettings?.FramerateCap,
                    GraphicsQualityLevel = p.ClientSettings?.QualityLevel,
                    WindowTilingMode = p.WindowLayoutPreset,
                    CompanionHudCorner = p.CompanionHudEnabled == true ? "Enabled" : null,
                    CompanionHudEnabled = p.CompanionHudEnabled,
                    AutoMuteBackground = null,
                    FastFlagOverrides = p.FastFlagOverrides.ToDictionary(
                        kv => kv.Key,
                        kv => kv.Value?.ToString() ?? string.Empty,
                        StringComparer.OrdinalIgnoreCase),
                    Notes = p.Notes ?? string.Empty
                }).ToList(),
                ModPacks = _vm.Studio.ModPacks.Select(m =>
                {
                    var info = _vm.Studio.DiscoveredModPacks.FirstOrDefault(d => string.Equals(d.Id, m.Id, StringComparison.OrdinalIgnoreCase));
                    return new ModPackDto
                    {
                        Id = m.Id,
                        Name = m.Name,
                        Priority = m.Priority,
                        Enabled = m.Enabled,
                        Description = info?.Description,
                        FileCount = info?.RelativeFiles.Count ?? 0
                    };
                }).ToList(),
                ModConflicts = _vm.Studio.ModConflicts.Select(c => new ModConflictDto
                {
                    RelativePath = c.RelativePath,
                    WinningPackName = c.WinningPackName,
                    OverriddenPackNames = c.ShadowedPackIds.ToList(),
                    IsIdenticalHash = c.IsIdenticalHash
                }).ToList(),
                SoundPacks = _vm.Studio.AvailableSoundPacks.Select(s =>
                {
                    string localizedName = LocalizationService.Instance.GetString($"Enum_SoundPackPreset_{s.Preset}");
                    string localizedDesc = LocalizationService.Instance.GetString($"Str_SoundPack_{s.Preset}_Desc");
                    return new SoundPackDto
                    {
                        Preset = s.Preset.ToString(),
                        DisplayName = string.IsNullOrWhiteSpace(localizedName) ? s.DisplayName : localizedName,
                        Description = string.IsNullOrWhiteSpace(localizedDesc) ? s.Description : localizedDesc,
                        HasPreview = s.Preset != SoundPackPreset.Default && s.Preset != SoundPackPreset.Custom
                    };
                }).ToList(),
                FastFlagPresets = BuildFastFlagPresets(),
                Snapshots = _vm.Studio.Snapshots.Select(MapSnapshotDto).ToList()
            },
            Companion = new CompanionStateDto
            {
                ComplianceAcknowledged = _vm.Companion.ComplianceAcknowledged,
                HudEnabled = _vm.Companion.HudEnabled,
                HudHotkey = _vm.Companion.HudHotkey,
                CommandBarHotkey = _vm.Companion.CommandBarHotkey,
                HudOpacity = _vm.Companion.HudOpacity,
                HudCorner = _vm.Companion.HudCorner.ToString(),
                AutoMuteBackgroundInstances = _vm.Companion.AutoMuteBackgroundInstances,
                ActiveInstancePriority = _vm.Companion.ActiveInstancePriority.ToString(),
                BackgroundInstanceEcoQoS = _vm.Companion.BackgroundInstanceEcoQoS,
                AutoBorderlessOnLaunch = _vm.Companion.AutoBorderlessOnLaunch,
                Snapshot = MapSnapshot(_vm.Companion.CurrentSnapshot),
                Timers = MapTimers(),
                RecentSessions = _vm.Companion.RecentSessions.Select(s => new SessionHistoryDto
                {
                    SessionId = s.SessionId,
                    PlaceId = s.PlaceId,
                    GameName = s.GameName,
                    JobId = s.JobId,
                    ServerRegion = s.ServerRegion,
                    EstimatedPingMs = s.EstimatedPingMs,
                    AccountUsername = s.AccountUsername,
                    StartedAtUtc = s.StartedAtUtc.ToLocalTime().ToString("g"),
                    EndedAtUtc = s.EndedAtUtc?.ToLocalTime().ToString("g"),
                    Duration = s.EndedAtUtc.HasValue ? (s.EndedAtUtc.Value - s.StartedAtUtc).ToString(@"hh\:mm\:ss") : null
                }).ToList(),
                SavedBrowserGames = _vm.Companion.GetSavedBrowserGames().Select(MapSavedBrowserGame).ToList(),
                PublicServers = _vm.Companion.PublicServers.Select(MapPublicServer).ToList(),
                IsLoadingServers = _vm.Companion.IsLoadingServers,
                StatusMessage = _vm.Companion.StatusMessage
            },
            Status = new StatusDto
            {
                Message = _vm.StatusMessage,
                HasUnsavedChanges = _vm.HasUnsavedChanges,
                SelectedWorkspace = _vm.SelectedWorkspace
            }
        };
    }

    private List<SessionTimerDto> MapTimers() =>
        _vm.Companion.Timers.Select(t => new SessionTimerDto
        {
            Id = t.TimerId,
            Label = t.Label,
            Kind = t.IsStopwatch ? "Stopwatch" : "Countdown",
            IsPaused = !t.IsRunning,
            Remaining = t.Remaining.ToString(@"hh\:mm\:ss"),
            Elapsed = (t.IsStopwatch ? t.Remaining : (t.Duration - t.Remaining)).ToString(@"hh\:mm\:ss")
        }).ToList();

    private AccountItem? ResolveLaunchAccount() =>
        _vm.AccountManagement.SelectedAccountItem
        ?? _vm.AccountManagement.AccountItems.FirstOrDefault(i => i.IsPrimary)
        ?? _vm.AccountManagement.AccountItems.FirstOrDefault();

    internal static RunningRobloxInstance? FindHopInstance(
        AccountItem? account, IEnumerable<RunningRobloxInstance> instances)
    {
        if (account == null) return null;

        return instances.FirstOrDefault(instance =>
        {
            if (instance.AccountId is Guid id && id != Guid.Empty)
                return id == account.Id;
            if (instance.UserId is > 0 && account.Account.UserId > 0)
                return instance.UserId == account.Account.UserId;
            return !string.IsNullOrWhiteSpace(account.Username) &&
                string.Equals(instance.Username, account.Username, StringComparison.OrdinalIgnoreCase);
        });
    }

    private async Task CloseExistingInstanceForHopAsync(AccountItem? resolvedAcc, CancellationToken ct)
    {
        var targetInst = FindHopInstance(resolvedAcc, _vm.AccountManagement.RunningInstances);
        if (targetInst == null) return;

        try
        {
            using var proc = Process.GetProcessById(targetInst.ProcessId);
            if (!proc.HasExited)
            {
                if (!proc.CloseMainWindow())
                {
                    proc.Kill(entireProcessTree: true);
                }
                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                waitCts.CancelAfter(TimeSpan.FromMilliseconds(2000));
                try
                {
                    await proc.WaitForExitAsync(waitCts.Token).ConfigureAwait(true);
                }
                catch
                {
                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                }
            }
        }
        catch { }

        await Task.Delay(250, ct).ConfigureAwait(true);
        _vm.AccountManagement.MultiInstanceMonitor.RefreshRunningInstances();
    }

    private void ApplyRuntimeSettingSideEffects(
        bool? syncHudState,
        bool? syncTrayVisible,
        bool? syncBackgroundPrefetch,
        bool? syncDevMode)
    {
        if (syncHudState.HasValue && _onSyncCompanionHud != null)
        {
            _ = _onSyncCompanionHud(syncHudState.Value);
        }
        if (syncTrayVisible.HasValue)
        {
            _onSetTrayIconVisible?.Invoke(syncTrayVisible.Value);
        }
        if (syncBackgroundPrefetch.HasValue)
        {
            _onSetBackgroundPrefetchEnabled?.Invoke(syncBackgroundPrefetch.Value);
        }
        if (syncDevMode.HasValue)
        {
            _onSetDeveloperMode?.Invoke(syncDevMode.Value);
        }
    }

    private object SaveAccountSettings(JsonElement? parameters)
    {
        if (!TryGetGuid(parameters, "accountId", out var accountId))
        {
            return new { saved = false, error = "Invalid accountId.", state = BuildStateSnapshot() };
        }

        var item = _vm.AccountManagement.AccountItems.FirstOrDefault(a => a.Id == accountId);
        if (item == null)
        {
            return new { saved = false, error = "Account not found.", state = BuildStateSnapshot() };
        }

        if (parameters is not { ValueKind: JsonValueKind.Object } obj ||
            !obj.TryGetProperty("profile", out var profileEl) ||
            profileEl.ValueKind != JsonValueKind.Object)
        {
            return new { saved = false, error = "Missing profile payload.", state = BuildStateSnapshot() };
        }

        int? volume = GetInt(profileEl, "masterVolumePercent");
        if (volume.HasValue) volume = Math.Clamp(volume.Value, 0, 100);

        int? quality = GetInt(profileEl, "qualityLevel");
        if (quality.HasValue) quality = Math.Clamp(quality.Value, 0, 10);

        int? fpsCap = GetInt(profileEl, "framerateCap");
        if (fpsCap.HasValue && fpsCap.Value < 0)
        {
            return new
            {
                saved = false,
                error = LocalizationService.Instance.GetString("Str_AccountSettings_InvalidFpsMessage"),
                state = BuildStateSnapshot()
            };
        }

        bool? fullscreen = GetBool(profileEl, "fullscreen");
        var deduped = new Dictionary<string, CustomSettingOverride>(StringComparer.OrdinalIgnoreCase);

        if (profileEl.TryGetProperty("customOverrides", out var overridesEl) && overridesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in overridesEl.EnumerateArray())
            {
                string key = GetString(row, "key")?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(key)) continue;
                try
                {
                    XmlConvert.VerifyName(key);
                }
                catch (XmlException)
                {
                    return new
                    {
                        saved = false,
                        error = LocalizationService.Instance.Format("Str_AccountSettings_InvalidOverrideMessageFormat", key),
                        state = BuildStateSnapshot()
                    };
                }

                deduped[key] = new CustomSettingOverride
                {
                    Key = key,
                    Value = GetString(row, "value")?.Trim() ?? string.Empty
                };
            }
        }

        var resultProfile = new RobloxClientSettingsProfile
        {
            MasterVolumePercent = volume,
            QualityLevel = quality,
            FramerateCap = fpsCap,
            Fullscreen = fullscreen,
            CustomOverrides = deduped.Values.ToList()
        };

        _vm.AccountManagement.UpdateAccountSettings(item, resultProfile);
        _vm.AccountManagement.ReloadAccounts();
        return new { saved = true, error = (string?)null, state = BuildStateSnapshot() };
    }

    private async Task<object> AddAccountByCookieAsync(JsonElement? parameters, CancellationToken ct)
    {
        string rawCookie = GetString(parameters, "cookie") ?? string.Empty;
        string notes = GetString(parameters, "notes")?.Trim() ?? string.Empty;
        string cookie = RobloxAuthService.NormalizeCookie(rawCookie);
        if (string.IsNullOrWhiteSpace(cookie))
        {
            return new
            {
                saved = false,
                error = LocalizationService.Instance.GetString("Str_AddAccount_EmptyCookieError"),
                state = BuildStateSnapshot()
            };
        }

        try
        {
            using var auth = new RobloxAuthService();
            var user = await auth.GetAuthenticatedUserAsync(cookie, ct).ConfigureAwait(true);

            AccountItem? existing = null;
            if (TryGetGuid(parameters, "accountId", out var accountId))
            {
                existing = _vm.AccountManagement.AccountItems.FirstOrDefault(a => a.Id == accountId);
            }
            existing ??= _vm.AccountManagement.AccountItems.FirstOrDefault(a => a.UserId == user.Id);

            var account = new RobloxAccount
            {
                Id = existing?.Id ?? Guid.NewGuid(),
                UserId = user.Id,
                Username = user.Name,
                DisplayName = user.DisplayName,
                Cookie = cookie,
                Notes = !string.IsNullOrWhiteSpace(notes) ? notes : (existing?.Notes ?? string.Empty),
                IsPrimary = existing?.IsPrimary ?? false,
                RobloxSettings = existing?.Account.RobloxSettings?.Clone(),
                CreatedAt = existing?.Account.CreatedAt ?? DateTimeOffset.UtcNow,
                LastLaunchedAt = existing?.Account.LastLaunchedAt
            };

            _vm.AccountManagement.AddOrUpdateAccount(account);
            return new
            {
                saved = true,
                username = user.Name,
                error = (string?)null,
                state = BuildStateSnapshot()
            };
        }
        catch (Exception ex)
        {
            return new
            {
                saved = false,
                error = LocalizationService.Instance.Format("Str_AddAccount_FailedFormat", ex.Message),
                state = BuildStateSnapshot()
            };
        }
    }

    private List<FastFlagPresetDto> BuildFastFlagPresets()
    {
        bool isZh = LocalizationService.Instance.CurrentLanguageTag.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        return _vm.Studio.PresetCatalog.Select(p =>
        {
            var inspection = _vm.Studio.InspectFlag(p.FlagName, p.DefaultValue);
            var (zhTitle, zhDesc, enTitle) = GetLocalizedPresetCopy(p.PresetKey, p.FlagName);
            string catLabel = LocalizationService.Instance.GetString($"Enum_FastFlagPresetCategory_{p.Category}");
            string safetyLabel = LocalizationService.Instance.GetString($"Enum_FastFlagSafetyLevel_{inspection.SafetyLevel}");

            return new FastFlagPresetDto
            {
                Id = p.PresetKey,
                Category = p.Category.ToString(),
                CategoryLabel = string.IsNullOrWhiteSpace(catLabel) ? p.Category.ToString() : catLabel,
                Title = isZh ? zhTitle : enTitle,
                Description = isZh ? zhDesc : (p.Description ?? string.Empty),
                FlagName = p.FlagName,
                ValueType = p.ExpectedType.ToString(),
                DefaultValue = p.DefaultValue?.ToString() ?? string.Empty,
                MutualExclusionGroup = p.MutualExclusionGroup,
                SafetyLevel = inspection.SafetyLevel.ToString(),
                SafetyLevelLabel = string.IsNullOrWhiteSpace(safetyLabel) ? inspection.SafetyLevel.ToString() : safetyLabel
            };
        }).ToList();
    }

    private static (string ZhTitle, string ZhDesc, string EnTitle) GetLocalizedPresetCopy(string presetKey, string fallbackFlag) => presetKey switch
    {
        "Rendering.Mode.D3D11" => ("優先使用 Direct3D 11", "穩定性高、相容多數顯示卡的標準 Windows 渲染模式。", "Prefer Direct3D 11"),
        "Rendering.Mode.Vulkan" => ("優先使用 Vulkan 渲染", "部分新顯示卡與 AMD 顯示卡可獲得更高幀率與更低延遲。", "Prefer Vulkan"),
        "Rendering.Mode.OpenGL" => ("優先使用 OpenGL 渲染", "相容模式，適合特定舊款顯示卡驅動。", "Prefer OpenGL"),
        "Rendering.MSAA" => ("MSAA 反鋸齒倍數", "平滑 3D 物件邊緣鋸齒（0 = 關閉效能最高，4 = 畫質清晰）。", "MSAA Antialiasing"),
        "Rendering.FRMQualityOverride" => ("強制指定畫質等級 (FRM)", "手動鎖定渲染引擎畫質（1 最低順暢 ～ 21 最高細緻）。", "FRM Quality Override"),
        "Geometry.MeshLOD.Static" => ("靜態模型細節層級 (LOD)", "調整靜態網格的簡化距離（0 = 最遠距離簡化）。", "Static Mesh LOD Tier"),
        "Geometry.MeshLOD.L0" => ("LOD 0 切換距離", "最高精細模型切換至下一層級的距離（0–1000）。", "Mesh LOD 0 Distance"),
        "Geometry.MeshLOD.L12" => ("LOD 1-2 切換距離", "中高距離模型切換點（數值越大細節保留越遠）。", "Mesh LOD 1-2 Distance"),
        "Geometry.MeshLOD.L23" => ("LOD 2-3 切換距離", "中遠距離模型細節切換點（0–1000）。", "Mesh LOD 2-3 Distance"),
        "Geometry.MeshLOD.L34" => ("LOD 3-4 切換距離", "最遠距離模型簡化切換點（0–1000）。", "Mesh LOD 3-4 Distance"),
        "Rendering.DisableScaling" => ("停用 Windows 高 DPI 縮放", "讓 4K / 高解析度螢幕保持原生銳利像素，不再模糊。", "Disable High-DPI Scaling"),
        "Rendering.ManualFullscreen" => ("手動 Alt+Enter 全螢幕", "關閉自動攔截，允許原生切換無邊框/獨佔全螢幕。", "Manual Alt+Enter Fullscreen"),
        "Rendering.Texture.Enabled" => ("啟用貼圖品質覆寫", "開啟後才可透過下方貼圖等級調整材質解析度。", "Enable Texture Quality Override"),
        "Rendering.TextureQuality" => ("貼圖材質解析度 (0–3)", "0 = 極低省效能，3 = 原生高畫質材質。", "Texture Quality Level (0-3)"),
        "Rendering.Lighting.PauseVoxelizer" => ("暫停光照體素更新", "大幅減少動態光影計算，適合低階電腦衝高 FPS。", "Pause Lighting Voxelizer"),
        "Rendering.Lighting.Voxel" => ("強制 Voxel 體素光照", "最輕量、復古且高幀率的光照模式。", "Force Voxel Lighting"),
        "Rendering.Lighting.ShadowMap" => ("強制 ShadowMap 陰影光照", "平衡畫質與幀率的中階陰影照明（Phase 2）。", "Force ShadowMap Lighting"),
        "Rendering.Lighting.Future" => ("強制 Future 未來照明", "擬真即時動態陰影與反射光影（Phase 3，較吃效能）。", "Force Future Lighting"),
        "Rendering.Lighting.DisablePostFX" => ("關閉後製畫面特效", "移除泛光、景深與色偏等後製濾鏡，畫面更乾淨且更省資源。", "Disable Post-Processing FX"),
        "UI.FontSizePadding" => ("介面文字內距 (0–32)", "微調遊戲內介面字型間距與行高。", "UI Font Size Padding"),
        "Rendering.Sky.Gray" => ("簡化純灰天空盒", "將天空盒替換為純灰色以降低 GPU 負擔。", "Flat Gray Skybox"),
        "Rendering.Clouds.Disable" => ("關閉動態雲層", "隱藏天空動態雲朵以提升幀率。", "Disable Dynamic Clouds"),
        "Rendering.Grass.MaxDistance" => ("草地最大顯示距離", "限制遠處草地渲染半徑以節省效能。", "Max Grass Render Distance"),
        "Rendering.Grass.MinDistance" => ("草地最小顯示距離", "控制近處草地開始縮減細節的距離。", "Min Grass Render Distance"),
        "System.TargetFps" => ("FPS 幀率上限目標", "設定 Roblox 任務排程器目標幀率（例如 144 / 240 / 0 不限）。", "Target FPS Cap"),
        "System.DisplayFps" => ("顯示內建除錯 FPS", "在遊戲左上角顯示 Roblox 原生即時 FPS 數據。", "Display Debug FPS"),
        "Telemetry.DisableV2Counter" => ("停用 V2 計數器遙測", "停止回傳 V2 效能統計資料，減少背景封包。", "Disable V2 Counter Telemetry"),
        "Telemetry.DisableEventIngest" => ("停用事件收集遙測", "停止傳送客戶端事件日誌至 Roblox 遙測伺服器。", "Disable Event Ingest Telemetry"),
        "Telemetry.DisablePoint" => ("停用點位遙測回傳", "停用分析點位回報以提升隱私與降低背景網路消耗。", "Disable Point Telemetry"),
        "Accessibility.GrassMotion" => ("降低草地風動幅度", "減少草地搖晃動畫強度（0 = 完全靜止，100 = 正常）。", "Reduce Grass Wind Motion"),
        _ => (fallbackFlag, string.Empty, fallbackFlag)
    };

    private static FastFlagSnapshotDto MapSnapshotDto(FastFlagSnapshot snap) => new()
    {
        SnapshotId = snap.SnapshotId,
        Label = snap.Label,
        CreatedAtUtc = snap.CreatedAtUtc.ToLocalTime().ToString("g"),
        FlagCount = snap.FlagCount
    };

    private static CompanionHudSnapshotDto MapSnapshot(BaBaBooeyStrap.Core.Companion.CompanionHudSnapshot s) => new()
    {
        PlaceId = s.PlaceId,
        GameName = s.GameName,
        JobId = s.JobId,
        ServerRegion = s.ServerRegion,
        EstimatedPingMs = s.EstimatedPingMs,
        ServerUptime = s.ServerUptime?.ToString(@"hh\:mm\:ss"),
        SessionDuration = s.SessionDuration.ToString(@"hh\:mm\:ss"),
        AccountSlot = s.AccountSlot,
        IsAutoMuted = s.IsAutoMuted,
        IsEcoQoS = s.IsEcoQoS
    };

    private static long RequirePlaceId(JsonElement? parameters)
    {
        long placeId = GetLong(parameters, "placeId") ?? 0;
        return placeId > 0 ? placeId : throw new ArgumentException("Valid PlaceId is required.");
    }

    private static SavedBrowserGameDto MapSavedBrowserGame(SavedBrowserGame game) => new()
    {
        PlaceId = game.PlaceId,
        Name = game.Name,
        ThumbnailUrl = game.ThumbnailUrl
    };

    private static BrowserGameInfoDto? MapBrowserGameInfo(RobloxGameInfo? info) => info == null ? null : new()
    {
        PlaceId = info.PlaceId,
        UniverseId = info.UniverseId,
        GameName = info.Name,
        ThumbnailUrl = info.ThumbnailUrl
    };

    private static async Task<Dictionary<string, string>> GetBrowserFlagsAsync(
        IReadOnlyList<PublicServerBrowserEntry> servers, CancellationToken ct)
    {
        using var flagCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        flagCts.CancelAfter(TimeSpan.FromMilliseconds(2500));
        var codes = servers.Select(s => s.CountryCode)
            .Where(code => code is { Length: 2 } && char.IsAsciiLetter(code[0]) && char.IsAsciiLetter(code[1]))
            .Select(code => code!.ToUpperInvariant())
            .Distinct(StringComparer.Ordinal);
        var flags = await Task.WhenAll(codes.Select(async iso =>
        {
            try
            {
                var bytes = await FlagImageService.GetFlagPngBytesAsync(iso, flagCts.Token).ConfigureAwait(false);
                return (iso, bytes);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                return (iso, bytes: (byte[]?)null);
            }
        })).ConfigureAwait(false);

        return flags.Where(f => f.bytes is { Length: > 0 })
            .ToDictionary(f => f.iso, f => "data:image/png;base64," + Convert.ToBase64String(f.bytes!));
    }

    private static PublicServerDto MapPublicServer(PublicServerBrowserEntry s) => new()
    {
        JobId = s.Id,
        Playing = s.Playing,
        MaxPlayers = s.MaxPlayers,
        PingMs = s.PingMs,
        Fps = s.Fps,
        Region = s.RegionCode,
        CountryCode = s.CountryCode
    };

    private static string? GetString(JsonElement? el, string name) =>
        el is { ValueKind: JsonValueKind.Object } obj ? GetString(obj, name) : null;

    private static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static bool? GetBool(JsonElement? el, string name) =>
        el is { ValueKind: JsonValueKind.Object } obj ? GetBool(obj, name) : null;

    private static bool? GetBool(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False ? p.GetBoolean() : null;

    private static int? GetInt(JsonElement? el, string name) =>
        el is { ValueKind: JsonValueKind.Object } obj ? GetInt(obj, name) : null;

    private static int? GetInt(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int v) ? v : null;

    private static long? GetLong(JsonElement? el, string name) =>
        el is { ValueKind: JsonValueKind.Object } obj ? GetLong(obj, name) : null;

    private static long? GetLong(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt64(out long v) ? v : null;

    private static bool TryGetInt(JsonElement? el, string name, out int value)
    {
        value = 0;
        if (el is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty(name, out var p) && p.TryGetInt32(out value))
            return true;
        return false;
    }

    private static bool TryGetGuid(JsonElement? el, string name, out Guid value)
    {
        value = Guid.Empty;
        string? str = GetString(el, name);
        return !string.IsNullOrWhiteSpace(str) && Guid.TryParse(str, out value);
    }

    private static List<Guid> GetGuidList(JsonElement? el, string name)
    {
        var list = new List<Guid>();
        if (el is { ValueKind: JsonValueKind.Object } obj &&
            obj.TryGetProperty(name, out var arr) &&
            arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && Guid.TryParse(item.GetString(), out var g))
                {
                    list.Add(g);
                }
            }
        }
        return list;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.Companion.PropertyChanged -= OnCompanionPropertyChanged;
        _vm.AccountManagement.PropertyChanged -= OnAccountManagementPropertyChanged;
        _vm.AccountManagement.RunningInstances.CollectionChanged -= OnRunningInstancesCollectionChanged;
        _vm.AccountManagement.SavedTargets.CollectionChanged -= OnSavedTargetsCollectionChanged;
        try { _liveTickTimer?.Dispose(); } catch { }
        lock (_syncDebounceLock)
        {
            try { _syncDebounceCts?.Cancel(); } catch { }
            try { _syncDebounceCts?.Dispose(); } catch { }
            _syncDebounceCts = null;
        }
    }
}
