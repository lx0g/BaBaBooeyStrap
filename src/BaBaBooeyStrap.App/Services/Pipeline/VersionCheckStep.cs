using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using BaBaBooeyStrap.Bootstrapper.Deployment;
using BaBaBooeyStrap.Bootstrapper.Deployment.Abstractions;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Storage;

namespace BaBaBooeyStrap.App.Services.Pipeline;

public sealed class VersionCheckStep : IBootstrapPipelineStep
{
    private static readonly string[] ClientVersionHosts =
    [
        "https://clientsettings.roblox.com",
        "https://clientsettingscdn.roblox.com"
    ];

    private readonly IPaths _paths;
    private readonly IJsonManager<Settings> _settingsManager;
    private readonly IJsonManager<State> _stateManager;
    private readonly IJsonManager<RobloxState> _robloxStateManager;
    private readonly HttpClient _httpClient;
    private readonly ILogger _logger;
    private readonly ICdnMirrorSelector? _mirrorSelector;

    public string StepName => "VersionCheck";

    public VersionCheckStep(
        IPaths paths,
        IJsonManager<Settings> settingsManager,
        IJsonManager<State> stateManager,
        IJsonManager<RobloxState> robloxStateManager,
        HttpClient httpClient,
        ILogger logger,
        ICdnMirrorSelector? mirrorSelector = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        _stateManager = stateManager ?? throw new ArgumentNullException(nameof(stateManager));
        _robloxStateManager = robloxStateManager ?? throw new ArgumentNullException(nameof(robloxStateManager));
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _mirrorSelector = mirrorSelector;
    }

    public async Task ExecuteAsync(BootstrapPipelineContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        bool isStudio = context.IsStudio;
        var launchSettings = context.LaunchSettings;
        string exeName = isStudio ? "RobloxStudioBeta.exe" : "RobloxPlayerBeta.exe";
        string existingGuid = isStudio
            ? _robloxStateManager.Prop.Studio.VersionGuid
            : _robloxStateManager.Prop.Player.VersionGuid;

        context.ExistingVersionGuid = existingGuid;
        context.ResolvedVersionGuid = existingGuid;
        context.RequiresDownload = false;

        bool force = launchSettings.ForceFlag.Active || _stateManager.Prop.ForceReinstall;
        if (!force && PathProvider.TryValidateVersionGuid(existingGuid, out string safeExistingGuid))
        {
            existingGuid = safeExistingGuid;
            string existingDir = _paths.GetVersionDirectory(existingGuid);
            string existingExe = Path.Combine(existingDir, exeName);
            if (launchSettings.BypassUpdateCheck && File.Exists(existingExe))
            {
                return;
            }

            if (!_settingsManager.Prop.CheckForUpdates &&
                VersionInstallationValidator.IsVersionInstallationComplete(existingDir, isStudio))
            {
                return;
            }
        }
        else if (!string.IsNullOrWhiteSpace(existingGuid))
        {
            _logger.Warn("VersionCheckStep", $"Ignoring invalid persisted version GUID '{existingGuid}'.");
            existingGuid = string.Empty;
            context.ExistingVersionGuid = string.Empty;
            context.ResolvedVersionGuid = string.Empty;
        }

        if (launchSettings.BypassUpdateCheck)
        {
            return;
        }

        try
        {
            string persistedChannel = string.IsNullOrWhiteSpace(_settingsManager.Prop.Channel)
                ? "production"
                : _settingsManager.Prop.Channel.Trim();
            string? requestedCliChannel = !string.IsNullOrWhiteSpace(launchSettings.ChannelFlag.Data)
                ? launchSettings.ChannelFlag.Data.Trim()
                : null;
            context.RequestedChannel = requestedCliChannel;

            string channel = await ResolveInitialChannelAsync(context, persistedChannel, requestedCliChannel, ct).ConfigureAwait(false);
            string binaryType = isStudio ? "WindowsStudio64" : "WindowsPlayer";

            context.ReportStatus(LocalizationService.Instance.Format("Str_Bootstrapper_StatusCheckingVersionFormat", binaryType));

            var queryResult = await QueryClientVersionWithHostFallbackAsync(binaryType, channel, ct).ConfigureAwait(false);

            if (!queryResult.Success &&
                !IsDefaultChannel(channel) &&
                queryResult.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            {
                bool shouldFallbackToProduction = await HandleRestrictedChannelAsync(context, channel, existingGuid, queryResult.StatusCode, ct).ConfigureAwait(false);
                if (!shouldFallbackToProduction)
                {
                    return;
                }

                channel = "production";
                queryResult = await QueryClientVersionWithHostFallbackAsync(binaryType, channel, ct).ConfigureAwait(false);
            }

            if (!queryResult.Success)
            {
                if (string.IsNullOrWhiteSpace(existingGuid))
                {
                    context.FailureReason = queryResult.ErrorMessage
                        ?? $"Version check returned HTTP {(int?)queryResult.StatusCode ?? 0}.";
                }
                return;
            }

            string rawLatestGuid = queryResult.ClientVersionUpload!;
            string latestVersion = queryResult.Version ?? string.Empty;

            if (!PathProvider.TryValidateVersionGuid(rawLatestGuid, out string latestGuid))
            {
                _logger.Warn("VersionCheckStep", $"Rejected unsafe remote version GUID '{rawLatestGuid}'.");
                if (string.IsNullOrWhiteSpace(existingGuid))
                {
                    context.FailureReason = $"Invalid remote version GUID '{rawLatestGuid}'.";
                }
                return;
            }

            string targetVersionDir = _paths.GetVersionDirectory(latestGuid);
            if (!force &&
                string.Equals(existingGuid, latestGuid, StringComparison.OrdinalIgnoreCase) &&
                VersionInstallationValidator.IsVersionInstallationComplete(targetVersionDir, isStudio))
            {
                context.ResolvedVersionGuid = latestGuid;
                context.Channel = channel;
                return;
            }

            context.ReportStatus(LocalizationService.Instance.GetString("Str_Bootstrapper_StatusFindingCdn"));
            var selector = _mirrorSelector ?? new CdnMirrorSelector(_httpClient);
            IReadOnlyList<string> orderedMirrors = await selector.ResolveOrderedCdnUrlsAsync(forceRefresh: false, ct).ConfigureAwait(false);
            string cdnBaseUrl = orderedMirrors.FirstOrDefault(u => !string.IsNullOrWhiteSpace(u))
                ?? CdnMirrorSelectorDefaults.GlobalMirrors[0];

            context.ResolvedVersionGuid = latestGuid;
            context.LatestVersion = latestVersion;
            context.CdnBaseUrl = cdnBaseUrl;
            context.CdnMirrors = orderedMirrors;
            context.Channel = channel;
            context.RequiresDownload = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Warn("VersionCheckStep", $"Update/deploy step fell back to local version: {ex.Message}");
            context.ResolvedVersionGuid = existingGuid;
            context.RequiresDownload = false;
            if (string.IsNullOrWhiteSpace(existingGuid))
            {
                context.FailureReason = $"Failed to check Roblox version: {ex.Message}";
            }
        }
    }

    private async Task<string> ResolveInitialChannelAsync(
        BootstrapPipelineContext context,
        string persistedChannel,
        string? requestedCliChannel,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(requestedCliChannel) ||
            string.Equals(requestedCliChannel, persistedChannel, StringComparison.OrdinalIgnoreCase))
        {
            return persistedChannel;
        }

        switch (_settingsManager.Prop.ChannelChangeMode)
        {
            case ChannelChangeMode.Ignore:
                _logger.Info("VersionCheckStep", $"Ignoring CLI channel switch request '{requestedCliChannel}' (ChannelChangeMode=Ignore).");
                return persistedChannel;

            case ChannelChangeMode.Prompt:
                if (context.ChannelChangePromptAsync != null && !context.LaunchSettings.QuietFlag.Active)
                {
                    var decision = await context.ChannelChangePromptAsync(
                        new ChannelChangePromptRequest(persistedChannel, requestedCliChannel, IsChannelRestrictedFallback: false),
                        ct).ConfigureAwait(false);
                    if (decision == ChannelChangeDecision.SwitchToChannel)
                    {
                        PersistChannelIfNotTestMode(context, requestedCliChannel);
                        return requestedCliChannel;
                    }
                }
                return persistedChannel;

            case ChannelChangeMode.Automatic:
            case ChannelChangeMode.ForceSwitch:
            default:
                PersistChannelIfNotTestMode(context, requestedCliChannel);
                return requestedCliChannel;
        }
    }

    private async Task<bool> HandleRestrictedChannelAsync(
        BootstrapPipelineContext context,
        string restrictedChannel,
        string existingGuid,
        HttpStatusCode? statusCode,
        CancellationToken ct)
    {
        _logger.Warn("VersionCheckStep", $"Channel '{restrictedChannel}' returned HTTP {(int?)statusCode ?? 0}; evaluating ChannelChangeMode={_settingsManager.Prop.ChannelChangeMode}.");

        switch (_settingsManager.Prop.ChannelChangeMode)
        {
            case ChannelChangeMode.Ignore:
                if (string.IsNullOrWhiteSpace(existingGuid))
                {
                    context.FailureReason = $"Channel '{restrictedChannel}' returned HTTP {(int?)statusCode ?? 0} and ChannelChangeMode is set to Ignore.";
                }
                return false;

            case ChannelChangeMode.Prompt:
                if (_stateManager.Prop.IgnoreOutdatedChannel)
                {
                    if (string.IsNullOrWhiteSpace(existingGuid))
                    {
                        context.FailureReason = $"Channel '{restrictedChannel}' returned HTTP {(int?)statusCode ?? 0} (outdated channel ignored).";
                    }
                    return false;
                }

                if (context.ChannelChangePromptAsync != null && !context.LaunchSettings.QuietFlag.Active)
                {
                    var decision = await context.ChannelChangePromptAsync(
                        new ChannelChangePromptRequest(restrictedChannel, "production", IsChannelRestrictedFallback: true),
                        ct).ConfigureAwait(false);
                    if (decision == ChannelChangeDecision.SwitchToChannel)
                    {
                        PersistChannelIfNotTestMode(context, "production");
                        return true;
                    }

                    if (!context.IsTestMode)
                    {
                        _stateManager.Prop.IgnoreOutdatedChannel = true;
                        _stateManager.Save();
                    }
                }

                if (string.IsNullOrWhiteSpace(existingGuid))
                {
                    context.FailureReason = $"Channel '{restrictedChannel}' returned HTTP {(int?)statusCode ?? 0}.";
                }
                return false;

            case ChannelChangeMode.Automatic:
            case ChannelChangeMode.ForceSwitch:
            default:
                _logger.Info("VersionCheckStep", $"Falling back from restricted channel '{restrictedChannel}' to 'production'.");
                PersistChannelIfNotTestMode(context, "production");
                return true;
        }
    }

    private void PersistChannelIfNotTestMode(BootstrapPipelineContext context, string newChannel)
    {
        if (context.IsTestMode)
        {
            return;
        }

        _settingsManager.Prop.Channel = newChannel;
        _settingsManager.Save();
        if (_stateManager.Prop.IgnoreOutdatedChannel)
        {
            _stateManager.Prop.IgnoreOutdatedChannel = false;
            _stateManager.Save();
        }
    }

    private async Task<ClientVersionQueryResult> QueryClientVersionWithHostFallbackAsync(
        string binaryType,
        string channel,
        CancellationToken ct)
    {
        string channelSuffix = !IsDefaultChannel(channel)
            ? $"/channel/{Uri.EscapeDataString(channel)}"
            : string.Empty;

        HttpStatusCode? lastStatus = null;
        string? lastError = null;

        foreach (string host in ClientVersionHosts)
        {
            ct.ThrowIfCancellationRequested();
            string url = $"{host}/v2/client-version/{binaryType}{channelSuffix}";

            try
            {
                using var checkTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                checkTimeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
                using var resp = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, checkTimeoutCts.Token).ConfigureAwait(false);

                if (!resp.IsSuccessStatusCode)
                {
                    lastStatus = resp.StatusCode;
                    lastError = $"Version check returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).";

                    // Restricted/non-existent custom channel: return immediately so caller can apply ChannelChangeMode policy
                    if (!IsDefaultChannel(channel) &&
                        resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                    {
                        return new ClientVersionQueryResult(false, null, null, resp.StatusCode, lastError);
                    }

                    continue;
                }

                string json = await resp.Content.ReadAsStringAsync(checkTimeoutCts.Token).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("clientVersionUpload", out var guidProp) ||
                    guidProp.ValueKind != JsonValueKind.String)
                {
                    lastStatus = resp.StatusCode;
                    lastError = "Version check response did not contain 'clientVersionUpload'.";
                    continue;
                }

                string rawLatestGuid = guidProp.GetString() ?? string.Empty;
                string latestVersion = doc.RootElement.TryGetProperty("version", out var vProp) && vProp.ValueKind == JsonValueKind.String
                    ? vProp.GetString() ?? string.Empty
                    : string.Empty;

                return new ClientVersionQueryResult(true, rawLatestGuid, latestVersion, resp.StatusCode, null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = $"Failed to check Roblox version: {ex.Message}";
            }
        }

        return new ClientVersionQueryResult(false, null, null, lastStatus, lastError);
    }

    private static bool IsDefaultChannel(string? channel) =>
        string.IsNullOrWhiteSpace(channel) ||
        string.Equals(channel, "production", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(channel, "live", StringComparison.OrdinalIgnoreCase);

    private readonly record struct ClientVersionQueryResult(
        bool Success,
        string? ClientVersionUpload,
        string? Version,
        HttpStatusCode? StatusCode,
        string? ErrorMessage);
}
