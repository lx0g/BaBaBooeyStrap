using System.Net;
using System.Net.Http;
using System.Text.Json;
using BaBaBooeyStrap.Bootstrapper.Deployment.Abstractions;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Networking;
using BaBaBooeyStrap.Core.Storage;

namespace BaBaBooeyStrap.Bootstrapper.Deployment;

public sealed class BackgroundPrefetchService : IBackgroundPrefetchService
{
    private static readonly string[] ClientVersionHosts =
    [
        "https://clientsettings.roblox.com",
        "https://clientsettingscdn.roblox.com"
    ];

    private static readonly HashSet<string> StudioOnlyPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "RobloxStudio.zip",
        "ApplicationConfig.zip",
        "BuiltInPlugins.zip",
        "BuiltInStandalonePlugins.zip",
        "content-qt_translations.zip",
        "content-api-docs.zip",
        "extracontent-scripts.zip",
        "Libraries.zip",
        "LibrariesQt5.zip",
        "Plugins.zip",
        "Qml.zip",
        "StudioFonts.zip"
    };

    private readonly IPaths _paths;
    private readonly IJsonManager<Core.Models.Settings> _settingsManager;
    private readonly IJsonManager<RobloxState> _robloxStateManager;
    private readonly HttpClient _httpClient;
    private readonly ICdnMirrorSelector _mirrorSelector;
    private readonly IDeploymentManifestParser _manifestParser;
    private readonly IPackageDownloader _packageDownloader;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _prefetchLock = new(1, 1);
    private CancellationTokenSource? _idleCts;
    private bool _disposed;

    public BackgroundPrefetchService(
        IPaths paths,
        IJsonManager<Core.Models.Settings> settingsManager,
        IJsonManager<RobloxState> robloxStateManager,
        HttpClient? httpClient = null,
        ICdnMirrorSelector? mirrorSelector = null,
        IDeploymentManifestParser? manifestParser = null,
        IPackageDownloader? packageDownloader = null,
        ILogger? logger = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        _robloxStateManager = robloxStateManager ?? throw new ArgumentNullException(nameof(robloxStateManager));
        _httpClient = httpClient ?? AppHttpClientFactory.Shared.CreateClient(AppHttpClientNames.Download);
        _mirrorSelector = mirrorSelector ?? new CdnMirrorSelector(_httpClient);
        _manifestParser = manifestParser ?? new DeploymentManifestParser();
        _packageDownloader = packageDownloader ?? new PackageDownloader();
        _logger = logger ?? Logger.Current;
    }

    public async Task<PrefetchResult> PrefetchOnceAsync(bool ignoreSettingsToggle = false, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();

        await _prefetchLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var settings = _settingsManager.Prop;
            if (!ignoreSettingsToggle && !settings.BackgroundUpdatesEnabled)
            {
                return new PrefetchResult(PrefetchStatus.SkippedDisabled, Message: "Background updates are disabled.");
            }

            string channel = string.IsNullOrWhiteSpace(settings.Channel) ? "production" : settings.Channel.Trim();
            var (latestGuid, effectiveChannel, error) = await FetchLatestPlayerVersionAsync(channel, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(latestGuid))
            {
                return new PrefetchResult(PrefetchStatus.Failed, Message: error ?? "Unable to resolve latest Roblox version.");
            }

            string installedGuid = _robloxStateManager.Prop.Player.VersionGuid;
            if (string.Equals(installedGuid, latestGuid, StringComparison.OrdinalIgnoreCase))
            {
                string installedDir = _paths.GetVersionDirectory(latestGuid);
                if (File.Exists(Path.Combine(installedDir, "RobloxPlayerBeta.exe")))
                {
                    return new PrefetchResult(PrefetchStatus.UpToDate, latestGuid, Message: "Installed player is already up to date.");
                }
            }

            IReadOnlyList<string> mirrors = await _mirrorSelector.ResolveOrderedCdnUrlsAsync(forceRefresh: false, ct).ConfigureAwait(false);
            var packages = await _manifestParser.FetchAndParseWithFallbackAsync(
                mirrors,
                latestGuid,
                _httpClient,
                effectiveChannel,
                ct: ct).ConfigureAwait(false);

            var playerPackages = packages
                .Where(p => !StudioOnlyPackages.Contains(p.Name))
                .ToList();

            string versionDownloadsDir = Path.Combine(_paths.Downloads, latestGuid);
            var downloaded = await _packageDownloader.DownloadPackagesWithFallbackAsync(
                _httpClient,
                mirrors,
                latestGuid,
                playerPackages,
                versionDownloadsDir,
                progress: null,
                maxDegreeOfParallelism: 2,
                channel: effectiveChannel,
                ct: ct).ConfigureAwait(false);

            _logger.Info("BackgroundPrefetchService", $"Prefetched {downloaded.Count} package(s) for '{latestGuid}' into '{versionDownloadsDir}'.");
            return new PrefetchResult(PrefetchStatus.Prefetched, latestGuid, downloaded.Count);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Warn("BackgroundPrefetchService", $"Background prefetch failed: {ex.Message}");
            return new PrefetchResult(PrefetchStatus.Failed, Message: ex.Message);
        }
        finally
        {
            _prefetchLock.Release();
        }
    }

    public void StartIdlePrefetch(
        TimeSpan? initialDelay = null,
        Func<bool>? isLaunchActive = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _idleCts?.Cancel();
        _idleCts?.Dispose();
        _idleCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        CancellationToken token = _idleCts.Token;
        TimeSpan delay = initialDelay ?? TimeSpan.FromSeconds(15);

        _ = Task.Run(async () =>
        {
            try
            {
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, token).ConfigureAwait(false);
                }

                if (isLaunchActive?.Invoke() == true)
                {
                    return;
                }

                await PrefetchOnceAsync(ignoreSettingsToggle: false, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected on shutdown
            }
            catch (Exception ex)
            {
                _logger.Debug("BackgroundPrefetchService", $"Idle prefetch task ended with error: {ex.Message}");
            }
        }, token);
    }

    public void StopIdlePrefetch()
    {
        if (_disposed) return;
        try { _idleCts?.Cancel(); } catch { }
        try { _idleCts?.Dispose(); } catch { }
        _idleCts = null;
    }

    private async Task<(string? VersionGuid, string EffectiveChannel, string? Error)> FetchLatestPlayerVersionAsync(
        string requestedChannel,
        CancellationToken ct)
    {
        bool isProduction = IsDefaultChannel(requestedChannel);
        string[] channelsToTry = isProduction
            ? ["production"]
            : [requestedChannel, "production"];

        string? lastError = null;
        foreach (string candidateChannel in channelsToTry)
        {
            bool channelRestricted = false;
            string suffix = IsDefaultChannel(candidateChannel)
                ? string.Empty
                : $"/channel/{Uri.EscapeDataString(candidateChannel)}";

            foreach (string host in ClientVersionHosts)
            {
                ct.ThrowIfCancellationRequested();
                string url = $"{host}/v2/client-version/WindowsPlayer{suffix}";
                try
                {
                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
                    using var resp = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);

                    if (!resp.IsSuccessStatusCode)
                    {
                        lastError = $"HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase})";
                        if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound &&
                            !IsDefaultChannel(candidateChannel))
                        {
                            channelRestricted = true;
                            break;
                        }
                        continue;
                    }

                    string json = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("clientVersionUpload", out var guidProp) &&
                        guidProp.ValueKind == JsonValueKind.String)
                    {
                        string rawGuid = guidProp.GetString() ?? string.Empty;
                        if (PathProvider.TryValidateVersionGuid(rawGuid, out string safeGuid))
                        {
                            return (safeGuid, candidateChannel, null);
                        }
                    }

                    lastError = "Version response did not contain a valid 'clientVersionUpload' GUID.";
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                }
            }

            if (channelRestricted && channelsToTry.Length > 1)
            {
                continue;
            }
        }

        return (null, requestedChannel, lastError);
    }

    private static bool IsDefaultChannel(string channel) =>
        string.IsNullOrWhiteSpace(channel) ||
        string.Equals(channel, "production", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(channel, "live", StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try { _idleCts?.Cancel(); } catch { }
        try { _idleCts?.Dispose(); } catch { }
        try { _prefetchLock.Dispose(); } catch { }
    }
}
