using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using BaBaBooeyStrap.Bootstrapper.Deployment.Abstractions;
using BaBaBooeyStrap.Core.Networking;

namespace BaBaBooeyStrap.Bootstrapper.Deployment;

public class CdnMirrorSelector : ICdnMirrorSelector
{
    private const int MaxProbeResponseBytes = 64 * 1024;
    private static readonly TimeSpan MirrorCacheTtl = TimeSpan.FromMinutes(10);

    private readonly HttpClient _httpClient;
    private readonly object _cacheLock = new();
    private string? _cachedMirror;
    private IReadOnlyList<string>? _cachedOrderedMirrors;
    private DateTimeOffset _cacheExpiresUtc;

    public CdnMirrorSelector(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? AppHttpClientFactory.Shared.CreateClient(AppHttpClientNames.Probe);
    }

    public CdnMirrorSelector(IAppHttpClientFactory httpClientFactory)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        _httpClient = httpClientFactory.CreateClient(AppHttpClientNames.Probe);
    }

    public async Task<string> SelectFastestMirrorAsync(
        IEnumerable<string> mirrorUrls,
        HttpClient? client = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        return await SelectFastestMirrorInternalAsync(mirrorUrls, client ?? _httpClient, timeout, ct).ConfigureAwait(false);
    }

    public Task<string> ResolveOptimalCdnUrlAsync(CancellationToken ct = default)
    {
        return ResolveOptimalCdnUrlAsync(forceRefresh: false, ct);
    }

    public async Task<string> ResolveOptimalCdnUrlAsync(bool forceRefresh, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!forceRefresh)
        {
            lock (_cacheLock)
            {
                if (!string.IsNullOrWhiteSpace(_cachedMirror) && DateTimeOffset.UtcNow < _cacheExpiresUtc)
                {
                    return _cachedMirror;
                }
            }
        }

        var candidates = CdnMirrorSelectorDefaults.GlobalMirrors;
        var client = _httpClient;

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linkedCts.CancelAfter(TimeSpan.FromSeconds(4));

        var pending = candidates.Select(mirror => ProbeMirrorAsync(client, mirror, linkedCts.Token)).ToList();
        while (pending.Count > 0)
        {
            var completed = await Task.WhenAny(pending).ConfigureAwait(false);
            pending.Remove(completed);

            var result = await completed.ConfigureAwait(false);
            if (result.IsHealthy && !string.IsNullOrWhiteSpace(result.Mirror))
            {
                linkedCts.Cancel();
                lock (_cacheLock)
                {
                    _cachedMirror = result.Mirror;
                    _cachedOrderedMirrors = BuildOrderedList([result.Mirror], candidates);
                    _cacheExpiresUtc = DateTimeOffset.UtcNow.Add(MirrorCacheTtl);
                }
                return result.Mirror;
            }
        }

        ct.ThrowIfCancellationRequested();
        return candidates[0];
    }

    public async Task<IReadOnlyList<string>> ResolveOrderedCdnUrlsAsync(
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!forceRefresh)
        {
            lock (_cacheLock)
            {
                if (_cachedOrderedMirrors != null &&
                    _cachedOrderedMirrors.Count > 0 &&
                    DateTimeOffset.UtcNow < _cacheExpiresUtc)
                {
                    return _cachedOrderedMirrors;
                }
            }
        }

        var candidates = CdnMirrorSelectorDefaults.GlobalMirrors;
        var client = _httpClient;

        using var overallCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        overallCts.CancelAfter(TimeSpan.FromSeconds(4));

        var pending = candidates.Select(mirror => ProbeMirrorAsync(client, mirror, overallCts.Token)).ToList();
        var healthy = new List<(string Mirror, long ElapsedMs)>();
        bool firstWinnerSeen = false;

        while (pending.Count > 0)
        {
            Task<ProbeResult> completed;
            if (!firstWinnerSeen)
            {
                completed = await Task.WhenAny(pending).ConfigureAwait(false);
            }
            else
            {
                var allPending = Task.WhenAny(pending);
                var graceDelay = Task.Delay(250, overallCts.Token);
                var finished = await Task.WhenAny(allPending, graceDelay).ConfigureAwait(false);
                if (ReferenceEquals(finished, graceDelay))
                {
                    break;
                }
                completed = await allPending.ConfigureAwait(false);
            }

            pending.Remove(completed);
            var probe = await completed.ConfigureAwait(false);
            if (probe.IsHealthy && !string.IsNullOrWhiteSpace(probe.Mirror))
            {
                healthy.Add((probe.Mirror, probe.ElapsedMs));
                if (!firstWinnerSeen)
                {
                    firstWinnerSeen = true;
                    overallCts.CancelAfter(TimeSpan.FromMilliseconds(300));
                }
            }
        }

        overallCts.Cancel();
        ct.ThrowIfCancellationRequested();

        var rankedHealthy = healthy
            .OrderBy(h => h.ElapsedMs)
            .Select(h => h.Mirror)
            .ToList();

        var ordered = BuildOrderedList(rankedHealthy, candidates);
        lock (_cacheLock)
        {
            _cachedMirror = ordered[0];
            _cachedOrderedMirrors = ordered;
            _cacheExpiresUtc = DateTimeOffset.UtcNow.Add(MirrorCacheTtl);
        }

        return ordered;
    }

    public static async Task<string> SelectFastestMirrorInternalAsync(
        IEnumerable<string> mirrorUrls,
        HttpClient? client,
        TimeSpan? timeout,
        CancellationToken ct = default)
    {
        var mirrors = mirrorUrls?.ToList() ?? throw new ArgumentNullException(nameof(mirrorUrls));
        if (mirrors.Count == 0)
        {
            throw new ArgumentException("No mirrors provided.", nameof(mirrorUrls));
        }

        using HttpClient? ownedClient = client == null
            ? AppHttpClientFactory.Shared.CreateClient(AppHttpClientNames.Probe)
            : null;
        HttpClient httpClient = client ?? ownedClient!;
        TimeSpan pingTimeout = timeout ?? TimeSpan.FromSeconds(3);

        var probeTasks = mirrors.Select(mirror => PingSingleMirrorAsync(httpClient, mirror, pingTimeout, ct)).ToList();
        var results = await Task.WhenAll(probeTasks).ConfigureAwait(false);

        ct.ThrowIfCancellationRequested();

        string? fastestUrl = null;
        double lowestElapsedMs = double.MaxValue;
        Exception? lastException = null;

        foreach (var r in results)
        {
            if (r.IsSuccess && r.MirrorUrl != null)
            {
                if (r.ElapsedMs < lowestElapsedMs)
                {
                    lowestElapsedMs = r.ElapsedMs;
                    fastestUrl = r.MirrorUrl;
                }
            }
            else if (r.Error != null)
            {
                lastException = r.Error;
            }
        }

        if (fastestUrl == null)
        {
            throw new HttpRequestException("All CDN mirrors failed or timed out.", lastException);
        }

        return fastestUrl;
    }

    private static async Task<(bool IsSuccess, string? MirrorUrl, double ElapsedMs, Exception? Error)> PingSingleMirrorAsync(
        HttpClient httpClient,
        string mirror,
        TimeSpan pingTimeout,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!TryValidateHttpsUrl(mirror, out Uri? mirrorUri) || mirrorUri == null)
        {
            return (false, null, double.MaxValue, new ArgumentException($"Mirror URL must be an absolute HTTPS URI: '{mirror}'."));
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(pingTimeout);

            long startTimestamp = Stopwatch.GetTimestamp();
            using var resp = await httpClient.GetAsync(mirrorUri, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            double elapsedMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;

            if (resp.IsSuccessStatusCode)
            {
                return (true, mirror, elapsedMs, null);
            }

            return (false, null, double.MaxValue,
                new HttpRequestException($"Mirror '{mirror}' returned HTTP {(int)resp.StatusCode} ({resp.StatusCode})."));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (false, null, double.MaxValue, ex);
        }
    }

    private static async Task<ProbeResult> ProbeMirrorAsync(HttpClient httpClient, string mirror, CancellationToken token)
    {
        if (!TryValidateHttpsUrl(mirror, out _))
        {
            return default;
        }

        string trimmed = mirror.TrimEnd('/');
        long startTimestamp = Stopwatch.GetTimestamp();

        try
        {
            // Primary probe: /versionStudio
            var (studioOk, _, _) = await TryProbeVersionTextEndpointAsync(
                httpClient,
                $"{trimmed}/versionStudio",
                allowStudioHash: true,
                token).ConfigureAwait(false);

            if (studioOk)
            {
                return new ProbeResult(true, mirror, (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);
            }

            // Fallback probe whenever /versionStudio fails validation (e.g. 404/410/403/405/5xx, 200 text/html soft-404, or non-matching payload)
            var (versionOk, versionStatus, versionIsHtml) = await TryProbeVersionTextEndpointAsync(
                httpClient,
                $"{trimmed}/version",
                allowStudioHash: false,
                token).ConfigureAwait(false);

            if (versionOk)
            {
                return new ProbeResult(true, mirror, (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);
            }

            // Last-resort HEAD / only when /version was absent/rejected with a non-HTML response (never rescue a 200 text/html captive portal)
            if (!versionIsHtml &&
                versionStatus is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Forbidden or HttpStatusCode.MethodNotAllowed)
            {
                using var headReq = new HttpRequestMessage(HttpMethod.Head, $"{trimmed}/");
                using var headResp = await httpClient.SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if (headResp.IsSuccessStatusCode)
                {
                    string? headMedia = headResp.Content.Headers.ContentType?.MediaType;
                    if (!IsHtmlMediaType(headMedia))
                    {
                        return new ProbeResult(true, mirror, (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);
                    }
                }
            }
        }
        catch
        {
            // Ignore individual candidate failures/cancellation
        }

        return default;
    }

    private static async Task<(bool IsHealthy, HttpStatusCode? StatusCode, bool IsHtml)> TryProbeVersionTextEndpointAsync(
        HttpClient httpClient,
        string endpoint,
        bool allowStudioHash,
        CancellationToken token)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, endpoint);
        using var resp = await httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);

        string? mediaType = resp.Content.Headers.ContentType?.MediaType;
        bool isHtml = IsHtmlMediaType(mediaType);

        if (!resp.IsSuccessStatusCode)
        {
            return (false, resp.StatusCode, isHtml);
        }

        if (isHtml || resp.Content.Headers.ContentLength > MaxProbeResponseBytes)
        {
            return (false, resp.StatusCode, isHtml);
        }

        using Stream stream = await resp.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        byte[] buffer = new byte[MaxProbeResponseBytes + 1];
        int totalRead = 0;
        while (totalRead < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(totalRead, buffer.Length - totalRead), token).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }
            totalRead += read;
        }

        if (totalRead > MaxProbeResponseBytes)
        {
            return (false, resp.StatusCode, false);
        }

        string content = Encoding.UTF8.GetString(buffer, 0, totalRead).Trim();
        bool valid = (allowStudioHash && content == CdnMirrorSelectorDefaults.VersionStudioHash) ||
                     content.StartsWith("version-", StringComparison.OrdinalIgnoreCase);
        return (valid, resp.StatusCode, false);
    }

    private static bool IsHtmlMediaType(string? mediaType)
    {
        return string.Equals(mediaType, "text/html", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(mediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<string> BuildOrderedList(IEnumerable<string> rankedHealthy, IReadOnlyList<string> allCandidates)
    {
        var list = new List<string>();
        foreach (string mirror in rankedHealthy)
        {
            if (!string.IsNullOrWhiteSpace(mirror) && !list.Contains(mirror, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(mirror);
            }
        }

        foreach (string mirror in allCandidates)
        {
            if (!string.IsNullOrWhiteSpace(mirror) && !list.Contains(mirror, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(mirror);
            }
        }

        return list;
    }

    private static bool TryValidateHttpsUrl(string? url, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? parsed))
        {
            return false;
        }

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(parsed.Host))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    private readonly record struct ProbeResult(bool IsHealthy, string? Mirror, long ElapsedMs);
}
