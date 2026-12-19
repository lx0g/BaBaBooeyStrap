using System.Diagnostics;
using System.Text;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core.Launch;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.MultiInstance;
using BaBaBooeyStrap.MultiInstance.Abstractions;

namespace BaBaBooeyStrap.App.ViewModels.Accounts;

public sealed class AccountLaunchViewModel : ViewModelBase, IDisposable
{
    private const int MaxActivityLogLines = 500;

    private readonly Settings _settings;
    private readonly IDpapiAccountStore? _accountStore;
    private readonly IMultiInstanceController? _multiInstanceController;
    private readonly IProcessSupervisor? _processSupervisor;
    private readonly IRobloxLauncher? _launcher;
    private readonly IGlobalSettingsGuard _globalSettingsGuard;
    private readonly TimeSpan _settingsApplySettleDelay;
    private readonly ILaunchCoordinator _launchCoordinator;
    private readonly LaunchCoordinator? _concreteCoordinator;
    private readonly Action<string, object?[]> _setLocalizedStatus;
    private readonly Func<string> _resolveEffectiveTargetInput;
    private readonly Func<bool> _isFollowUserTargetMode;
    private readonly Action _refreshRunningInstances;
    private readonly Action _refreshMultiInstanceStatus;
    private readonly Action _refreshProtocolStatus;
    private readonly Action? _onLaunchStateChanged;

    private readonly object _activityLogLock = new();
    private readonly Queue<string> _activityLogLines = new();
    private readonly StringBuilder _activityLogBuilder = new();

    private bool _isLaunching;
    private CancellationTokenSource? _launchCts;
    private int _disposed;

    public AccountLaunchViewModel(
        Settings settings,
        IDpapiAccountStore? accountStore,
        IMultiInstanceController? multiInstanceController,
        IProcessSupervisor? processSupervisor,
        IRobloxLauncher? launcher,
        IGlobalSettingsGuard globalSettingsGuard,
        TimeSpan settingsApplySettleDelay,
        Action<string, object?[]> setLocalizedStatus,
        Func<string> resolveEffectiveTargetInput,
        Func<bool> isFollowUserTargetMode,
        Action refreshRunningInstances,
        Action refreshMultiInstanceStatus,
        Action refreshProtocolStatus,
        ILaunchCoordinator? launchCoordinator = null,
        Action? onLaunchStateChanged = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _accountStore = accountStore;
        _multiInstanceController = multiInstanceController;
        _processSupervisor = processSupervisor;
        _launcher = launcher;
        _globalSettingsGuard = globalSettingsGuard ?? throw new ArgumentNullException(nameof(globalSettingsGuard));
        _settingsApplySettleDelay = settingsApplySettleDelay;
        _setLocalizedStatus = setLocalizedStatus ?? throw new ArgumentNullException(nameof(setLocalizedStatus));
        _resolveEffectiveTargetInput = resolveEffectiveTargetInput ?? throw new ArgumentNullException(nameof(resolveEffectiveTargetInput));
        _isFollowUserTargetMode = isFollowUserTargetMode ?? throw new ArgumentNullException(nameof(isFollowUserTargetMode));
        _refreshRunningInstances = refreshRunningInstances ?? throw new ArgumentNullException(nameof(refreshRunningInstances));
        _refreshMultiInstanceStatus = refreshMultiInstanceStatus ?? throw new ArgumentNullException(nameof(refreshMultiInstanceStatus));
        _refreshProtocolStatus = refreshProtocolStatus ?? throw new ArgumentNullException(nameof(refreshProtocolStatus));
        _onLaunchStateChanged = onLaunchStateChanged;

        _launchCoordinator = launchCoordinator
            ?? (launcher as BootstrapperOrchestrator)?.LaunchCoordinator
            ?? new LaunchCoordinator(ExecuteFallbackCoordinatorRequestAsync);
        _concreteCoordinator = _launchCoordinator as LaunchCoordinator;
    }

    public event EventHandler? ActivityLogAppended;

    internal Func<string, LaunchTarget, LaunchResult>? ProtocolUriLauncher { get; set; }

    public TimeSpan WindowWaitTimeout { get; set; } = ProcessSupervisor.DefaultWindowWaitTimeout;

    public bool IsLaunching
    {
        get => _isLaunching;
        private set
        {
            if (SetProperty(ref _isLaunching, value))
            {
                OnPropertyChanged(nameof(IsNotLaunching));
                OnPropertyChanged(nameof(CanCancelLaunch));
                _onLaunchStateChanged?.Invoke();
            }
        }
    }

    public bool IsNotLaunching => !IsLaunching;
    public bool CanCancelLaunch => IsLaunching && _launchCts != null;

    public string ActivityLogText
    {
        get
        {
            lock (_activityLogLock)
            {
                return _activityLogBuilder.ToString();
            }
        }
    }

    private async Task<LaunchExecutionResult> ExecuteFallbackCoordinatorRequestAsync(LaunchRequest request, CancellationToken ct)
    {
        if (_launcher == null)
        {
            return new LaunchExecutionResult(false, null, null, "No launcher configured.");
        }

        LaunchResult result = request.Account is { } account
            ? await _launcher.LaunchAccountAsync(
                account,
                request.Target ?? RobloxLauncher.ParseTargetInput(
                    RobloxLauncher.BuildEffectiveTargetInput(request.RawTargetInput ?? string.Empty, request.JobId)),
                ct).ConfigureAwait(false)
            : await _launcher.LaunchPlayerAsync(request.LaunchSettings ?? new LaunchSettings(), ct).ConfigureAwait(false);

        return new LaunchExecutionResult(result.Success, result, result.ProcessId, result.ErrorMessage);
    }

    public async Task<LaunchResult?> LaunchSelectedAccountAsync(
        AccountItem? targetItem,
        CancellationToken ct = default,
        bool allowNativeFallback = true)
    {
        if (_launcher == null && _concreteCoordinator != null && ProtocolUriLauncher == null)
        {
            return null;
        }

        if (targetItem == null)
        {
            string rawTarget = _resolveEffectiveTargetInput();
            if (!string.IsNullOrWhiteSpace(rawTarget))
            {
                LaunchTarget parsedTarget;
                try
                {
                    parsedTarget = RobloxLauncher.ParseTargetInput(rawTarget, _isFollowUserTargetMode());
                }
                catch (Exception ex)
                {
                    _setLocalizedStatus("Str_Accounts_StatusInvalidLaunchTarget", Array.Empty<object?>());
                    AppendActivityLog(LocalizationService.Instance.Format("Str_Accounts_LogInvalidLaunchTargetFormat", ex.Message));
                    return new LaunchResult(false, string.Empty, new LaunchTarget(LaunchTargetKind.Standard, null), DateTimeOffset.UtcNow, null, ex.Message);
                }

                if (_concreteCoordinator == null && ProtocolUriLauncher == null)
                {
                    IsLaunching = true;
                    try
                    {
                        var mockedTargetExec = await _launchCoordinator.LaunchAsync(
                            new LaunchRequest(Target: parsedTarget, RawTargetInput: rawTarget, JobId: parsedTarget.JobId),
                            ct).ConfigureAwait(false);
                        return mockedTargetExec.LaunchResult;
                    }
                    finally
                    {
                        IsLaunching = false;
                    }
                }

                if (!TryBuildRobloxProtocolJoinUri(parsedTarget, out string protocolUri, out string? uriError, rawTarget))
                {
                    AppendActivityLog(uriError ?? "Unable to build Roblox join URI.");
                    return new LaunchResult(false, string.Empty, parsedTarget, DateTimeOffset.UtcNow, null, uriError);
                }

                if (ProtocolUriLauncher != null)
                {
                    IsLaunching = true;
                    try
                    {
                        var protoResult = ProtocolUriLauncher(protocolUri, parsedTarget);
                        if (protoResult.Success)
                        {
                            AppendActivityLog($"Joined target via Roblox protocol ({parsedTarget.Kind}).");
                        }
                        else if (!string.IsNullOrWhiteSpace(protoResult.ErrorMessage))
                        {
                            AppendActivityLog(protoResult.ErrorMessage);
                        }
                        return protoResult;
                    }
                    finally
                    {
                        IsLaunching = false;
                        _refreshRunningInstances();
                        _refreshMultiInstanceStatus();
                    }
                }

                if (_concreteCoordinator != null && _launcher != null)
                {
                    var nativeSettings = new LaunchSettings([protocolUri]);
                    var execution = await _concreteCoordinator.LaunchAsync(
                        new LaunchRequest(LaunchSettings: nativeSettings, Target: parsedTarget, RawTargetInput: rawTarget, JobId: parsedTarget.JobId),
                        async (_, token) =>
                        {
                            IsLaunching = true;
                            try
                            {
                                await using var session = await _globalSettingsGuard.BeginLaunchSessionAsync(token).ConfigureAwait(false);
                                var nativeResult = await LaunchDirectNativeTargetAsync(parsedTarget, rawTarget, skipDeploymentCheck: false, token).ConfigureAwait(false);
                                if (nativeResult.Success)
                                {
                                    AppendActivityLog($"Joined target via Roblox protocol ({parsedTarget.Kind}).");
                                }
                                else if (!string.IsNullOrWhiteSpace(nativeResult.ErrorMessage))
                                {
                                    AppendActivityLog(nativeResult.ErrorMessage);
                                }
                                return new LaunchExecutionResult(nativeResult.Success, nativeResult, nativeResult.ProcessId, nativeResult.ErrorMessage);
                            }
                            finally
                            {
                                IsLaunching = false;
                                _refreshRunningInstances();
                                _refreshMultiInstanceStatus();
                            }
                        },
                        ct).ConfigureAwait(false);

                    return execution.LaunchResult;
                }

                IsLaunching = true;
                try
                {
                    var protoResult = await LaunchDirectNativeTargetAsync(parsedTarget, rawTarget, skipDeploymentCheck: false, ct).ConfigureAwait(false);
                    if (protoResult.Success)
                    {
                        AppendActivityLog($"Joined target via Roblox protocol ({parsedTarget.Kind}).");
                    }
                    else if (!string.IsNullOrWhiteSpace(protoResult.ErrorMessage))
                    {
                        AppendActivityLog(protoResult.ErrorMessage);
                    }
                    return protoResult;
                }
                finally
                {
                    IsLaunching = false;
                    _refreshRunningInstances();
                    _refreshMultiInstanceStatus();
                }
            }

            var settings = new LaunchSettings();
            if (_concreteCoordinator != null)
            {
                var execution = await _concreteCoordinator.LaunchAsync(
                    new LaunchRequest(LaunchSettings: settings),
                    async (_, token) =>
                    {
                        IsLaunching = true;
                        try
                        {
                            await using var session = await _globalSettingsGuard.BeginLaunchSessionAsync(token).ConfigureAwait(false);
                            LaunchResult result = _launcher is BootstrapperOrchestrator orch
                                ? await orch.LaunchPlayerDirectAsync(settings, null, null, skipDeploymentCheck: false, token).ConfigureAwait(false)
                                : await _launcher!.LaunchPlayerAsync(settings, token).ConfigureAwait(false);
                            return new LaunchExecutionResult(result.Success, result, result.ProcessId, result.ErrorMessage);
                        }
                        finally
                        {
                            IsLaunching = false;
                        }
                    },
                    ct).ConfigureAwait(false);

                return execution.LaunchResult;
            }

            IsLaunching = true;
            try
            {
                var mockedExecution = await _launchCoordinator.LaunchAsync(new LaunchRequest(LaunchSettings: settings), ct).ConfigureAwait(false);
                return mockedExecution.LaunchResult;
            }
            finally
            {
                IsLaunching = false;
            }
        }

        var batchResult = await LaunchAccountsSequentiallyCoreAsync([targetItem], ct, allowNativeFallback).ConfigureAwait(false);
        return batchResult.LastResult;
    }

    private async Task<LaunchResult> LaunchDirectNativeTargetAsync(
        LaunchTarget parsedTarget,
        string rawTarget,
        bool skipDeploymentCheck,
        CancellationToken ct)
    {
        if (!TryBuildRobloxProtocolJoinUri(parsedTarget, out string protocolUri, out string? uriError, rawTarget))
        {
            return new LaunchResult(false, string.Empty, parsedTarget, DateTimeOffset.UtcNow, null, uriError);
        }

        if (ProtocolUriLauncher != null)
        {
            return ProtocolUriLauncher(protocolUri, parsedTarget);
        }

        var nativeSettings = new LaunchSettings([protocolUri]);
        if (_launcher is BootstrapperOrchestrator orch)
        {
            return await orch.LaunchPlayerDirectAsync(nativeSettings, null, null, skipDeploymentCheck, ct).ConfigureAwait(false);
        }

        if (_launcher != null)
        {
            return await _launcher.LaunchPlayerAsync(nativeSettings, ct).ConfigureAwait(false);
        }

        return LaunchViaShellProtocolUri(protocolUri, parsedTarget);
    }

    private static bool IsAuthRejection(System.Net.HttpStatusCode? statusCode) =>
        statusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden;

    internal static bool TryBuildRobloxProtocolJoinUri(LaunchTarget target, out string uri, out string? error, string? rawTarget = null)
    {
        uri = string.Empty;
        error = null;

        switch (target.Kind)
        {
            case LaunchTargetKind.Standard when target.PlaceId is > 0:
                uri = $"roblox://experiences/start?placeId={target.PlaceId.Value}";
                if (!string.IsNullOrWhiteSpace(target.JobId))
                {
                    uri += $"&gameInstanceId={Uri.EscapeDataString(target.JobId)}";
                }
                if (!string.IsNullOrWhiteSpace(target.LaunchData))
                {
                    uri += $"&launchData={Uri.EscapeDataString(target.LaunchData)}";
                }
                return true;

            case LaunchTargetKind.PrivateServer when target.PlaceId is > 0:
                if (!string.IsNullOrWhiteSpace(target.LinkCode))
                {
                    uri = $"roblox://experiences/start?placeId={target.PlaceId.Value}&linkCode={Uri.EscapeDataString(target.LinkCode)}";
                    if (!string.IsNullOrWhiteSpace(target.LaunchData))
                    {
                        uri += $"&launchData={Uri.EscapeDataString(target.LaunchData)}";
                    }
                    return true;
                }
                if (!string.IsNullOrWhiteSpace(target.AccessCode))
                {
                    uri = $"roblox://experiences/start?placeId={target.PlaceId.Value}&accessCode={Uri.EscapeDataString(target.AccessCode)}";
                    if (!string.IsNullOrWhiteSpace(target.LaunchData))
                    {
                        uri += $"&launchData={Uri.EscapeDataString(target.LaunchData)}";
                    }
                    return true;
                }
                error = "Private server target is missing link or access code.";
                return false;

            case LaunchTargetKind.ShareLink:
                if (!string.IsNullOrWhiteSpace(target.ShareCode))
                {
                    uri = $"roblox://navigation/share_links?code={Uri.EscapeDataString(target.ShareCode)}&type=Server";
                    return true;
                }
                if (!string.IsNullOrWhiteSpace(rawTarget) &&
                    Uri.TryCreate(rawTarget, UriKind.Absolute, out var shareUri) &&
                    string.Equals(shareUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                {
                    uri = shareUri.AbsoluteUri;
                    return true;
                }
                error = "Share link target is invalid.";
                return false;

            case LaunchTargetKind.FollowUser when target.UserId is > 0:
                uri = $"roblox://experiences/start?userId={target.UserId.Value}";
                return true;

            case LaunchTargetKind.FollowUser:
                error = "Following a user by username requires a saved account or numeric UserId.";
                return false;

            default:
                error = "Unsupported or incomplete launch target.";
                return false;
        }
    }

    private static LaunchResult LaunchViaShellProtocolUri(string protocolUri, LaunchTarget parsedTarget)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo(protocolUri) { UseShellExecute = true });
            return new LaunchResult(true, protocolUri, parsedTarget, DateTimeOffset.UtcNow, proc?.Id, null);
        }
        catch (Exception ex)
        {
            return new LaunchResult(false, protocolUri, parsedTarget, DateTimeOffset.UtcNow, null, ex.Message);
        }
    }

    public async Task<int> LaunchAccountsSequentiallyAsync(IReadOnlyList<AccountItem> targets, CancellationToken ct = default)
    {
        var result = await LaunchAccountsSequentiallyCoreAsync(targets, ct).ConfigureAwait(false);
        return result.SuccessCount;
    }

    internal async Task<(int SuccessCount, LaunchResult? LastResult)> LaunchAccountsSequentiallyCoreAsync(
        IReadOnlyList<AccountItem> targets,
        CancellationToken externalCt,
        bool allowNativeFallback = false)
    {
        if (targets.Count == 0 || (_launcher == null && _concreteCoordinator != null))
        {
            return (0, null);
        }

        string effectiveTargetInput;
        LaunchTarget parsedTarget;
        try
        {
            effectiveTargetInput = _resolveEffectiveTargetInput();
            parsedTarget = RobloxLauncher.ParseTargetInput(effectiveTargetInput, _isFollowUserTargetMode());
        }
        catch (Exception ex)
        {
            _setLocalizedStatus("Str_Accounts_StatusInvalidLaunchTarget", Array.Empty<object?>());
            AppendActivityLog(LocalizationService.Instance.Format("Str_Accounts_LogInvalidLaunchTargetFormat", ex.Message));
            return (0, new LaunchResult(false, string.Empty, new LaunchTarget(LaunchTargetKind.Standard, null), DateTimeOffset.UtcNow, null, ex.Message));
        }

        if (_concreteCoordinator != null)
        {
            (int SuccessCount, LaunchResult? LastResult) batchOutcome = (0, null);
            var batchRequest = new LaunchRequest(
                Account: targets.Count == 1 ? targets[0].Account : null,
                Target: parsedTarget,
                RawTargetInput: effectiveTargetInput,
                JobId: parsedTarget.JobId,
                SkipDeploymentCheck: false);

            await _concreteCoordinator.LaunchAsync(
                batchRequest,
                async (_, token) =>
                {
                    batchOutcome = await ExecuteSequentiallyUnderCoordinatorAsync(targets, parsedTarget, effectiveTargetInput, allowNativeFallback, token).ConfigureAwait(false);
                    var lr = batchOutcome.LastResult;
                    return new LaunchExecutionResult(
                        batchOutcome.SuccessCount > 0,
                        lr,
                        lr?.ProcessId,
                        lr?.ErrorMessage);
                },
                externalCt).ConfigureAwait(false);

            return batchOutcome;
        }

        // Custom / mock ILaunchCoordinator path: route each account launch through _launchCoordinator.LaunchAsync
        return await ExecuteViaCustomCoordinatorAsync(targets, parsedTarget, effectiveTargetInput, allowNativeFallback, externalCt).ConfigureAwait(false);
    }

    private async Task<(int SuccessCount, LaunchResult? LastResult)> ExecuteViaCustomCoordinatorAsync(
        IReadOnlyList<AccountItem> targets,
        LaunchTarget parsedTarget,
        string effectiveTargetInput,
        bool allowNativeFallback,
        CancellationToken externalCt)
    {
        int successCount = 0;
        LaunchResult? lastResult = null;

        IsLaunching = true;
        try
        {
            _launchCts?.Dispose();
            _launchCts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
            OnPropertyChanged(nameof(CanCancelLaunch));
            var ct = _launchCts.Token;

            _setLocalizedStatus("Str_Accounts_StatusBatchLaunchingFormat", [targets.Count]);

            for (int i = 0; i < targets.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var item = targets[i];
                item.SetLaunching(true);
                try
                {
                    var req = new LaunchRequest(
                        Account: item.Account,
                        Target: parsedTarget,
                        RawTargetInput: effectiveTargetInput,
                        JobId: parsedTarget.JobId,
                        SkipDeploymentCheck: true);
                    var exec = await _launchCoordinator.LaunchAsync(req, ct).ConfigureAwait(false);
                    var result = exec.LaunchResult ?? new LaunchResult(
                        exec.Success,
                        string.Empty,
                        parsedTarget,
                        DateTimeOffset.UtcNow,
                        exec.ProcessId,
                        exec.ErrorMessage);
                    lastResult = result;
                    if (result.Success)
                    {
                        _accountStore?.Upsert(item.Account);
                        item.Refresh();
                        item.SetCookieHealth(AccountCookieHealth.Valid);
                        successCount++;
                    }
                    else
                    {
                        var statusCode = result.AuthHttpStatusCode;
                        if (IsAuthRejection(statusCode))
                        {
                            item.SetCookieHealth(AccountCookieHealth.Invalid, result.ErrorMessage);
                            if (targets.Count == 1 &&
                                allowNativeFallback &&
                                (ProtocolUriLauncher != null || _launcher != null) &&
                                TryBuildRobloxProtocolJoinUri(parsedTarget, out _, out _, effectiveTargetInput))
                            {
                                string fallbackNotice = LocalizationService.Instance.Format(
                                    "Str_Launch_AuthFallbackNoticeFormat",
                                    item.Username,
                                    statusCode);
                                AppendActivityLog(fallbackNotice);
                                var fallbackResult = await LaunchDirectNativeTargetAsync(
                                    parsedTarget,
                                    effectiveTargetInput,
                                    skipDeploymentCheck: true,
                                    ct).ConfigureAwait(false);
                                if (fallbackResult.Success)
                                {
                                    lastResult = fallbackResult with { Target = parsedTarget, WarningMessage = fallbackNotice };
                                    successCount++;
                                    continue;
                                }

                                lastResult = fallbackResult with { ErrorMessage = fallbackResult.ErrorMessage ?? fallbackNotice };
                            }
                            else
                            {
                                string hint = LocalizationService.Instance.Format(
                                    "Str_Launch_AuthRejectedHintFormat",
                                    item.Username,
                                    statusCode);
                                lastResult = result with { ErrorMessage = hint };
                                AppendActivityLog(hint);
                            }
                        }
                        else
                        {
                            AppendActivityLog(LocalizationService.Instance.Format(
                                "Str_Accounts_LogLaunchItemFailedFormat",
                                item.Username,
                                result.ErrorMessage ?? LocalizationService.Instance.GetString("Str_Dialog_LaunchFailedFallback")));
                        }
                    }
                }
                finally
                {
                    item.SetLaunching(false);
                }
            }

            _setLocalizedStatus("Str_Accounts_StatusBatchCompletedFormat", [successCount, targets.Count]);
        }
        catch (OperationCanceledException)
        {
            _setLocalizedStatus("Str_Accounts_StatusBatchCancelledFormat", [successCount, targets.Count]);
            AppendActivityLog(LocalizationService.Instance.GetString("Str_Accounts_LogBatchCancelled"));
        }
        finally
        {
            _launchCts?.Dispose();
            _launchCts = null;
            IsLaunching = false;
            _refreshMultiInstanceStatus();
            _refreshProtocolStatus();
        }

        return (successCount, lastResult);
    }

    private async Task<(int SuccessCount, LaunchResult? LastResult)> ExecuteSequentiallyUnderCoordinatorAsync(
        IReadOnlyList<AccountItem> targets,
        LaunchTarget parsedTarget,
        string effectiveTargetInput,
        bool allowNativeFallback,
        CancellationToken externalCt)
    {
        int successCount = 0;
        LaunchResult? lastResult = null;
        bool lastAppliedOverride = false;
        bool shouldProtectSettings = false;
        var pidsToProtect = new HashSet<int>();
        var primaryPids = new HashSet<int>();
        IAsyncDisposable? guardSession = null;

        IsLaunching = true;
        try
        {
            if (_settings.MultiInstanceEnabled && _multiInstanceController != null)
            {
                var gateResult = LaunchGate.VerifyLaunchReadiness(_multiInstanceController, true);
                if (!gateResult.CanLaunch)
                {
                    string reason = gateResult.WarningMessage ?? LaunchGate.BuildDiagnosticBlockedMessage(gateResult.Status);
                    _setLocalizedStatus("Str_Accounts_StatusBlockedNoMutex", Array.Empty<object?>());
                    AppendActivityLog(LocalizationService.Instance.Format("Str_Accounts_LogBlockedNoMutexFormat", reason));
                    _refreshMultiInstanceStatus();
                    return (0, new LaunchResult(false, string.Empty, parsedTarget, DateTimeOffset.UtcNow, null, reason));
                }
            }

            _launchCts?.Dispose();
            _launchCts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
            OnPropertyChanged(nameof(CanCancelLaunch));
            var ct = _launchCts.Token;

            bool hasPrimaryTarget = targets.Any(t => t.Account.IsPrimary);
            bool hasAnySettingsOverride = targets.Any(t => !t.Account.IsPrimary && t.Account.RobloxSettings?.HasOverrides == true);
            var initialRunningPids = _processSupervisor?.CaptureRunningClientPids() ?? new HashSet<int>();
            shouldProtectSettings = hasAnySettingsOverride ||
                                    hasPrimaryTarget ||
                                    (_settings.MultiInstanceEnabled && (targets.Count > 1 || initialRunningPids.Count > 0)) ||
                                    _globalSettingsGuard.IsProtectionActive;
            foreach (int p in initialRunningPids)
            {
                pidsToProtect.Add(p);
            }

            try
            {
                guardSession = await _globalSettingsGuard.BeginLaunchSessionAsync(ct).ConfigureAwait(false);

                if (shouldProtectSettings)
                {
                    try
                    {
                        _globalSettingsGuard.EnsureBackupCaptured();
                        AppendActivityLog(LocalizationService.Instance.GetString("Str_Accounts_LogSettingsBackedUp"));
                    }
                    catch (Exception ex)
                    {
                        AppendActivityLog(LocalizationService.Instance.Format("Str_Accounts_LogSettingsBackupFailedFormat", ex.Message));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return (0, new LaunchResult(false, string.Empty, parsedTarget, DateTimeOffset.UtcNow, null, "Operation canceled."));
            }

            _setLocalizedStatus("Str_Accounts_StatusBatchLaunchingFormat", [targets.Count]);

            if (_launcher is BootstrapperOrchestrator orchestrator)
            {
                _setLocalizedStatus("Str_Accounts_StatusPreparingBatch", Array.Empty<object?>());
                var prep = await orchestrator.PrepareForBatchLaunchAsync(ct).ConfigureAwait(false);
                if (!prep.Success)
                {
                    string reason = prep.ErrorMessage ?? "Roblox deployment preparation failed.";
                    AppendActivityLog(reason);
                    return (0, new LaunchResult(false, string.Empty, parsedTarget, DateTimeOffset.UtcNow, null, reason));
                }
            }

            IReadOnlyList<string?>? allocatedJobIds = null;
            if (targets.Count > 1 &&
                _settings.EnableBetterMatchmaking &&
                parsedTarget.Kind == LaunchTargetKind.Standard &&
                parsedTarget.PlaceId is > 0 &&
                string.IsNullOrWhiteSpace(parsedTarget.JobId) &&
                string.IsNullOrWhiteSpace(parsedTarget.LinkCode) &&
                _launcher is BootstrapperOrchestrator batchMatchmakingOrchestrator)
            {
                allocatedJobIds = await batchMatchmakingOrchestrator.AllocateBatchMatchmakingServersAsync(
                    parsedTarget.PlaceId.Value,
                    targets.Count,
                    ct).ConfigureAwait(false);

                int matchedCount = allocatedJobIds.Count(id => !string.IsNullOrWhiteSpace(id));
                AppendActivityLog(matchedCount > 0
                    ? LocalizationService.Instance.Format("Str_Accounts_LogBatchMatchmakingAllocatedFormat", matchedCount, targets.Count)
                    : LocalizationService.Instance.GetString("Str_Accounts_LogBatchMatchmakingFallbackNative"));
            }

            for (int i = 0; i < targets.Count; i++)
            {
                ct.ThrowIfCancellationRequested();

                var item = targets[i];
                item.SetLaunching(true);
                try
                {
                    _setLocalizedStatus("Str_Accounts_StatusLaunchingItemFormat", [item.Username, i + 1, targets.Count]);
                    AppendActivityLog(LocalizationService.Instance.Format("Str_Accounts_StatusLaunchingItemFormat", item.Username, i + 1, targets.Count));

                    bool isPrimaryItem = item.Account.IsPrimary;
                    bool hasOverrideForItem = !isPrimaryItem && item.Account.RobloxSettings?.HasOverrides == true;

                    if (hasOverrideForItem)
                    {
                        try
                        {
                            if (lastAppliedOverride)
                            {
                                _globalSettingsGuard.RestoreOriginalAndProtect(Array.Empty<int>(), enableReadOnlyProtection: false);
                            }

                            _globalSettingsGuard.ApplyProfileForLaunch(item.Account.RobloxSettings!);
                            lastAppliedOverride = true;
                            AppendActivityLog(LocalizationService.Instance.Format("Str_Accounts_LogAppliedSettingsFormat", item.Username, item.SettingsSummary));
                        }
                        catch (Exception ex)
                        {
                            AppendActivityLog(LocalizationService.Instance.Format("Str_Accounts_LogApplySettingsFailedFormat", item.Username, ex.Message));
                        }
                    }
                    else if (lastAppliedOverride)
                    {
                        try
                        {
                            _globalSettingsGuard.RestoreOriginalAndProtect(Array.Empty<int>(), enableReadOnlyProtection: false);
                            lastAppliedOverride = false;
                        }
                        catch (Exception ex)
                        {
                            AppendActivityLog(LocalizationService.Instance.Format("Str_Accounts_LogSettingsRestoreFailedFormat", ex.Message));
                        }
                    }

                    var previousPids = _processSupervisor?.CaptureRunningClientPids() ?? new HashSet<int>();
                    bool launchSucceeded = false;

                    var itemTarget = allocatedJobIds != null &&
                                     i < allocatedJobIds.Count &&
                                     !string.IsNullOrWhiteSpace(allocatedJobIds[i])
                        ? parsedTarget with { JobId = allocatedJobIds[i] }
                        : parsedTarget;
                    bool skipMatchmakingForItem = allocatedJobIds != null;

                    try
                    {
                        LaunchResult result = _launcher is BootstrapperOrchestrator orch
                            ? await orch.LaunchAccountDirectAsync(
                                item.Account,
                                itemTarget,
                                null,
                                null,
                                skipDeploymentCheck: true,
                                skipBetterMatchmaking: skipMatchmakingForItem,
                                ct).ConfigureAwait(false)
                            : await _launcher!.LaunchAccountAsync(item.Account, itemTarget, ct).ConfigureAwait(false);

                        lastResult = result;
                        if (result.Success)
                        {
                            _accountStore?.Upsert(item.Account);
                            item.Refresh();
                            item.SetCookieHealth(AccountCookieHealth.Valid);
                            successCount++;
                            launchSucceeded = true;

                            if (result.ProcessId.HasValue)
                            {
                                if (isPrimaryItem)
                                {
                                    primaryPids.Add(result.ProcessId.Value);
                                }
                                else
                                {
                                    pidsToProtect.Add(result.ProcessId.Value);
                                }
                            }

                            AppendActivityLog(LocalizationService.Instance.Format(
                                "Str_Accounts_LogLaunchedItemFormat",
                                item.Username,
                                result.Target.PlaceId?.ToString() ?? (result.Target.UserId?.ToString() ?? "-"),
                                result.Target.Kind));
                        }
                        else
                        {
                            var statusCode = result.AuthHttpStatusCode;
                            if (IsAuthRejection(statusCode))
                            {
                                item.SetCookieHealth(AccountCookieHealth.Invalid, result.ErrorMessage);
                                if (targets.Count == 1 &&
                                    allowNativeFallback &&
                                    TryBuildRobloxProtocolJoinUri(itemTarget, out _, out _, effectiveTargetInput))
                                {
                                    string fallbackNotice = LocalizationService.Instance.Format(
                                        "Str_Launch_AuthFallbackNoticeFormat",
                                        item.Username,
                                        statusCode);
                                    AppendActivityLog(fallbackNotice);
                                    var fallbackResult = await LaunchDirectNativeTargetAsync(
                                        itemTarget,
                                        effectiveTargetInput,
                                        skipDeploymentCheck: true,
                                        ct).ConfigureAwait(false);
                                    if (fallbackResult.Success)
                                    {
                                        lastResult = fallbackResult with { Target = itemTarget, WarningMessage = fallbackNotice };
                                        successCount++;
                                        launchSucceeded = true;
                                        if (fallbackResult.ProcessId.HasValue)
                                        {
                                            if (isPrimaryItem)
                                            {
                                                primaryPids.Add(fallbackResult.ProcessId.Value);
                                            }
                                            else
                                            {
                                                pidsToProtect.Add(fallbackResult.ProcessId.Value);
                                            }
                                        }
                                    }
                                    else
                                    {
                                        lastResult = fallbackResult with { ErrorMessage = fallbackResult.ErrorMessage ?? fallbackNotice };
                                    }
                                }
                                else
                                {
                                    string hint = LocalizationService.Instance.Format(
                                        "Str_Launch_AuthRejectedHintFormat",
                                        item.Username,
                                        statusCode);
                                    lastResult = result with { ErrorMessage = hint };
                                    AppendActivityLog(hint);
                                }
                            }
                            else
                            {
                                AppendActivityLog(LocalizationService.Instance.Format(
                                    "Str_Accounts_LogLaunchItemFailedFormat",
                                    item.Username,
                                    result.ErrorMessage ?? LocalizationService.Instance.GetString("Str_Dialog_LaunchFailedFallback")));
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (RobloxApiException ex)
                    {
                        string detail = $"{ex.StatusCode}: {ex.Message}";
                        if (IsAuthRejection(ex.StatusCode))
                        {
                            item.SetCookieHealth(AccountCookieHealth.Invalid, detail);
                            if (targets.Count == 1 &&
                                allowNativeFallback &&
                                TryBuildRobloxProtocolJoinUri(itemTarget, out _, out _, effectiveTargetInput))
                            {
                                string fallbackNotice = LocalizationService.Instance.Format(
                                    "Str_Launch_AuthFallbackNoticeFormat",
                                    item.Username,
                                    ex.StatusCode);
                                AppendActivityLog(fallbackNotice);
                                var fallbackResult = await LaunchDirectNativeTargetAsync(
                                    itemTarget,
                                    effectiveTargetInput,
                                    skipDeploymentCheck: true,
                                    ct).ConfigureAwait(false);
                                if (fallbackResult.Success)
                                {
                                    lastResult = fallbackResult with { Target = itemTarget, WarningMessage = fallbackNotice };
                                    successCount++;
                                    launchSucceeded = true;
                                    if (fallbackResult.ProcessId.HasValue)
                                    {
                                        if (isPrimaryItem)
                                        {
                                            primaryPids.Add(fallbackResult.ProcessId.Value);
                                        }
                                        else
                                        {
                                            pidsToProtect.Add(fallbackResult.ProcessId.Value);
                                        }
                                    }
                                }
                                else
                                {
                                    lastResult = fallbackResult with { ErrorMessage = fallbackResult.ErrorMessage ?? fallbackNotice };
                                }
                            }
                            else
                            {
                                string hint = LocalizationService.Instance.Format(
                                    "Str_Launch_AuthRejectedHintFormat",
                                    item.Username,
                                    ex.StatusCode);
                                lastResult = new LaunchResult(false, string.Empty, itemTarget, DateTimeOffset.UtcNow, null, hint, ex.StatusCode);
                                AppendActivityLog(hint);
                            }
                        }
                        else
                        {
                            lastResult = new LaunchResult(false, string.Empty, itemTarget, DateTimeOffset.UtcNow, null, ex.Message, ex.StatusCode);
                            AppendActivityLog(LocalizationService.Instance.Format("Str_Accounts_LogLaunchItemFailedFormat", item.Username, detail));
                        }
                    }
                    catch (Exception ex)
                    {
                        lastResult = new LaunchResult(false, string.Empty, itemTarget, DateTimeOffset.UtcNow, null, ex.Message);
                        AppendActivityLog(LocalizationService.Instance.Format("Str_Accounts_LogLaunchItemFailedFormat", item.Username, ex.Message));
                    }

                    bool shouldWaitForWindow = launchSucceeded &&
                                               _processSupervisor != null &&
                                               (i < targets.Count - 1 || hasOverrideForItem || (isPrimaryItem && !lastResult?.ProcessId.HasValue == true));
                    if (shouldWaitForWindow)
                    {
                        int timeoutSeconds = Math.Max(1, (int)Math.Ceiling(WindowWaitTimeout.TotalSeconds));
                        _setLocalizedStatus("Str_Accounts_StatusWaitingWindowFormat", [item.Username, timeoutSeconds]);
                        AppendActivityLog(LocalizationService.Instance.Format("Str_Accounts_LogWaitingWindowFormat", item.Username));

                        var waitResult = await _processSupervisor!.WaitForNewClientMainWindowAsync(
                            previousPids,
                            WindowWaitTimeout,
                            ProcessSupervisor.DefaultWindowPollInterval,
                            ct).ConfigureAwait(false);

                        if (waitResult.ProcessId.HasValue)
                        {
                            if (isPrimaryItem)
                            {
                                primaryPids.Add(waitResult.ProcessId.Value);
                            }
                            else
                            {
                                pidsToProtect.Add(waitResult.ProcessId.Value);
                            }
                        }

                        if (waitResult.WindowReady)
                        {
                            AppendActivityLog(i < targets.Count - 1
                                ? LocalizationService.Instance.Format("Str_Accounts_LogWindowReadyNextFormat", item.Username, waitResult.ProcessId)
                                : LocalizationService.Instance.Format("Str_Accounts_LogWindowReadySingleFormat", item.Username, waitResult.ProcessId));

                            if (hasOverrideForItem && _settingsApplySettleDelay > TimeSpan.Zero)
                            {
                                await Task.Delay(_settingsApplySettleDelay, ct).ConfigureAwait(false);
                            }
                        }
                        else if (waitResult.TimedOut)
                        {
                            AppendActivityLog(i < targets.Count - 1
                                ? LocalizationService.Instance.Format("Str_Accounts_LogWindowTimeoutNextFormat", item.Username, timeoutSeconds)
                                : LocalizationService.Instance.Format("Str_Accounts_LogWindowTimeoutSingleFormat", item.Username, timeoutSeconds));
                        }
                    }
                }
                finally
                {
                    try
                    {
                        _refreshRunningInstances();
                    }
                    catch
                    {
                    }
                    item.SetLaunching(false);
                }
            }

            _setLocalizedStatus("Str_Accounts_StatusBatchCompletedFormat", [successCount, targets.Count]);
        }
        catch (OperationCanceledException)
        {
            _setLocalizedStatus("Str_Accounts_StatusBatchCancelledFormat", [successCount, targets.Count]);
            AppendActivityLog(LocalizationService.Instance.GetString("Str_Accounts_LogBatchCancelled"));
        }
        finally
        {
            if (shouldProtectSettings)
            {
                try
                {
                    bool enableReadOnly = pidsToProtect.Count > 0;
                    _globalSettingsGuard.RestoreOriginalAndProtect(
                        pidsToProtect,
                        enableReadOnlyProtection: enableReadOnly,
                        primaryPids: primaryPids);
                    if (_globalSettingsGuard.IsPrimaryAccountActive)
                    {
                        AppendActivityLog(LocalizationService.Instance.GetString("Str_Accounts_LogPrimarySettingsWritable"));
                    }
                    else
                    {
                        AppendActivityLog(LocalizationService.Instance.GetString(
                            enableReadOnly && _globalSettingsGuard.IsProtectionActive
                                ? "Str_Accounts_LogSettingsProtectedReadOnly"
                                : "Str_Accounts_LogSettingsRestored"));
                    }
                }
                catch (Exception ex)
                {
                    AppendActivityLog(LocalizationService.Instance.Format("Str_Accounts_LogSettingsRestoreFailedFormat", ex.Message));
                }
            }

            if (guardSession != null)
            {
                try { await guardSession.DisposeAsync().ConfigureAwait(false); } catch { }
            }

            _launchCts?.Dispose();
            _launchCts = null;
            IsLaunching = false;
            _refreshMultiInstanceStatus();
            _refreshProtocolStatus();
        }

        return (successCount, lastResult);
    }

    public void CancelActiveLaunch()
    {
        if (_launchCts == null) return;

        _setLocalizedStatus("Str_Accounts_StatusCancelling", Array.Empty<object?>());
        try
        {
            _launchCts.Cancel();
        }
        catch (ObjectDisposedException) { }
    }

    public void ClearActivityLog()
    {
        lock (_activityLogLock)
        {
            _activityLogLines.Clear();
            _activityLogBuilder.Clear();
        }
        OnPropertyChanged(nameof(ActivityLogText));
    }

    public void AppendActivityLog(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        string formatted = $"[{DateTime.Now:HH:mm:ss}] {message}";
        lock (_activityLogLock)
        {
            if (_activityLogLines.Count >= MaxActivityLogLines)
            {
                while (_activityLogLines.Count >= MaxActivityLogLines)
                {
                    _activityLogLines.Dequeue();
                }

                _activityLogLines.Enqueue(formatted);
                _activityLogBuilder.Clear();
                foreach (string line in _activityLogLines)
                {
                    _activityLogBuilder.AppendLine(line);
                }
            }
            else
            {
                _activityLogLines.Enqueue(formatted);
                _activityLogBuilder.AppendLine(formatted);
            }
        }

        OnPropertyChanged(nameof(ActivityLogText));
        ActivityLogAppended?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try { _launchCts?.Cancel(); } catch { }
    }
}
