using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Pipes;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Networking;

namespace BaBaBooeyStrap.Integrations.Discord;

public sealed class DiscordRpcService : IDiscordRpcService, IAsyncDisposable
{
    public const int MaxFrameLength = DiscordIpcProtocol.MaxFrameLength;
    public const uint OpcodeHandshake = DiscordIpcProtocol.OpcodeHandshake;
    public const uint OpcodeFrame = DiscordIpcProtocol.OpcodeFrame;
    public const uint OpcodeClose = DiscordIpcProtocol.OpcodeClose;
    public const uint OpcodePing = DiscordIpcProtocol.OpcodePing;
    public const uint OpcodePong = DiscordIpcProtocol.OpcodePong;

    private const int MaxObservedReconnectDelays = 100;
    private const int MaxMetadataJsonBytes = 512 * 1024;
    private static readonly TimeSpan PositiveMetadataCacheTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan NegativeMetadataCacheTtl = TimeSpan.FromMinutes(1);

    private readonly record struct MetadataCacheEntry(RobloxPlaceMetadata? Value, DateTime ExpiresUtc);

    private readonly DiscordRpcOptions _options;
    private readonly ILogger _logger;
    private readonly IAppHttpClientFactory? _httpClientFactory;
    private HttpClient? _httpClient;
    private readonly ConcurrentDictionary<long, MetadataCacheEntry> _metadataCache = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly object _stateLock = new();
    private readonly List<TimeSpan> _reconnectDelaysObserved = new();

    private NamedPipeClientStream? _pipe;
    private CancellationTokenSource? _sessionCts;
    private CancellationTokenSource? _reconnectCts;
    private CancellationTokenSource? _deferredFlushCts;
    private Task? _readerTask;
    private Task? _reconnectTask;
    private DiscordActivity? _lastActivity;
    private DiscordActivity? _pendingDeferredActivity;
    private DateTime _lastPresenceUpdateUtc = DateTime.MinValue;
    private bool _isConnected;
    private bool _explicitDisconnect;
    private int _disposed;

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public event EventHandler<bool>? ConnectionStateChanged;

    public bool IsConnected
    {
        get
        {
            lock (_stateLock)
            {
                return _isConnected && _pipe is { IsConnected: true } && !IsDisposed;
            }
        }
    }

    public IReadOnlyList<TimeSpan> ReconnectDelaysObserved
    {
        get
        {
            lock (_stateLock)
            {
                return _reconnectDelaysObserved.ToList();
            }
        }
    }

    public DiscordRpcService(DiscordRpcOptions? options = null, ILogger? logger = null)
    {
        _options = options ?? new DiscordRpcOptions();
        _logger = logger ?? Logger.Current;
    }

    public DiscordRpcService(DiscordRpcOptions? options, IAppHttpClientFactory httpClientFactory, ILogger? logger = null)
        : this(options, logger)
    {
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
    }

    public DiscordRpcService(DiscordRpcOptions? options, HttpClient httpClient, ILogger? logger = null)
        : this(options, logger)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public async Task<bool> ConnectAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        try
        {
            await _connectLock.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return false;
        }

        try
        {
            if (IsDisposed || IsConnected) return IsConnected;

            lock (_stateLock)
            {
                _explicitDisconnect = false;
            }

            string[] candidatePipes = GetCandidatePipeNames();
            TimeSpan timeoutPerPipe = !string.IsNullOrWhiteSpace(_options.PipeNameOverride)
                ? _options.DirectPipeConnectTimeout
                : _options.PerPipeConnectTimeout;

            foreach (string pipeName in candidatePipes)
            {
                if (ct.IsCancellationRequested || IsDisposed) break;

                NamedPipeClientStream? candidate = null;
                try
                {
                    candidate = new NamedPipeClientStream(
                        ".",
                        pipeName,
                        PipeDirection.InOut,
                        PipeOptions.Asynchronous,
                        TokenImpersonationLevel.Anonymous);
                    using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    connectCts.CancelAfter(timeoutPerPipe);

                    await candidate.ConnectAsync(connectCts.Token).ConfigureAwait(false);

                    TimeSpan handshakeTimeout = _options.DirectPipeConnectTimeout > timeoutPerPipe
                        ? _options.DirectPipeConnectTimeout
                        : timeoutPerPipe;
                    using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    handshakeCts.CancelAfter(handshakeTimeout);

                    string handshakeJson = DiscordIpcProtocol.BuildHandshakeJson(_options.EffectiveClientId);
                    await DiscordIpcProtocol.WriteFrameAsync(candidate, OpcodeHandshake, handshakeJson, handshakeCts.Token).ConfigureAwait(false);

                    var (respOpcode, respJson) = await DiscordIpcProtocol.ReadFrameAsync(candidate, handshakeCts.Token).ConfigureAwait(false);
                    if (respOpcode == OpcodeFrame && DiscordIpcProtocol.IsReadyDispatch(respJson))
                    {
                        if (ActivatePipe(candidate))
                        {
                            candidate = null;
                            return true;
                        }
                        return false;
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Per-pipe timeout; try next slot
                }
                catch (ObjectDisposedException)
                {
                    // Linked token source or service disposed during shutdown
                    return false;
                }
                catch (IOException)
                {
                    // Pipe unavailable or broken; try next slot
                }
                catch (UnauthorizedAccessException)
                {
                    // Pipe permission denied; try next slot
                }
                catch (InvalidDataException ex)
                {
                    _logger.Warn("DiscordRpcService", $"Malformed handshake response on {pipeName}: {ex.Message}");
                }
                finally
                {
                    candidate?.Dispose();
                }
            }

            return false;
        }
        finally
        {
            try { _connectLock.Release(); } catch (ObjectDisposedException) { }
        }
    }

    public async Task UpdatePresenceAsync(DiscordActivity activity, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(activity);
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        CancellationTokenSource? ctsToCancel = null;
        CancellationTokenSource? deferredCts = null;
        TimeSpan remainingDelay = TimeSpan.Zero;
        bool throttled = false;

        lock (_stateLock)
        {
            _lastActivity = activity;

            if (_options.UpdateThrottle > TimeSpan.Zero)
            {
                DateTime now = DateTime.UtcNow;
                TimeSpan elapsed = now - _lastPresenceUpdateUtc;
                if (elapsed < _options.UpdateThrottle)
                {
                    throttled = true;
                    _pendingDeferredActivity = activity;
                    if (_deferredFlushCts == null)
                    {
                        remainingDelay = _options.UpdateThrottle - elapsed;
                        deferredCts = new CancellationTokenSource();
                        _deferredFlushCts = deferredCts;
                    }
                }
                else
                {
                    _lastPresenceUpdateUtc = now;
                    ctsToCancel = CancelDeferredFlushLocked();
                }
            }
            else
            {
                ctsToCancel = CancelDeferredFlushLocked();
            }
        }

        if (ctsToCancel != null)
        {
            try { ctsToCancel.Cancel(); } catch { }
            try { ctsToCancel.Dispose(); } catch { }
        }

        if (throttled)
        {
            if (deferredCts != null)
            {
                _ = FlushDeferredPresenceAsync(deferredCts, remainingDelay);
            }
            return;
        }

        string json = BuildSetActivityJson(activity);
        await SendFrameSafeAsync(OpcodeFrame, json, ct).ConfigureAwait(false);
    }

    private CancellationTokenSource? CancelDeferredFlushLocked()
    {
        _pendingDeferredActivity = null;
        var cts = _deferredFlushCts;
        _deferredFlushCts = null;
        return cts;
    }

    private async Task FlushDeferredPresenceAsync(CancellationTokenSource flushCts, TimeSpan delay)
    {
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, flushCts.Token).ConfigureAwait(false);
            }

            DiscordActivity? toSend = null;
            lock (_stateLock)
            {
                if (IsDisposed || !ReferenceEquals(_deferredFlushCts, flushCts) || flushCts.IsCancellationRequested)
                {
                    return;
                }

                _deferredFlushCts = null;
                toSend = _pendingDeferredActivity;
                _pendingDeferredActivity = null;
                if (toSend != null)
                {
                    _lastPresenceUpdateUtc = DateTime.UtcNow;
                }
            }

            if (toSend != null)
            {
                string json = BuildSetActivityJson(toSend);
                await SendFrameSafeAsync(OpcodeFrame, json, flushCts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            _logger.Debug("DiscordRpcService", $"Deferred presence flush failed: {ex.Message}");
        }
        finally
        {
            lock (_stateLock)
            {
                if (ReferenceEquals(_deferredFlushCts, flushCts))
                {
                    _deferredFlushCts = null;
                }
            }
            try { flushCts.Dispose(); } catch { }
        }
    }

    public async Task ClearPresenceAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        CancellationTokenSource? ctsToCancel;
        lock (_stateLock)
        {
            _lastActivity = null;
            ctsToCancel = CancelDeferredFlushLocked();
        }

        if (ctsToCancel != null)
        {
            try { ctsToCancel.Cancel(); } catch { }
            try { ctsToCancel.Dispose(); } catch { }
        }

        string json = DiscordIpcProtocol.BuildClearActivityJson(Environment.ProcessId);
        await SendFrameSafeAsync(OpcodeFrame, json, ct).ConfigureAwait(false);
    }

    public async Task SendPingAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        await SendFrameSafeAsync(OpcodePing, "{}", ct).ConfigureAwait(false);
    }

    public void Disconnect() => _ = DisconnectAsync();

    public async Task DisconnectAsync()
    {
        CancellationTokenSource? reconnectCts;
        CancellationTokenSource? deferredFlushCts;
        NamedPipeClientStream? pipeToClose;
        CancellationTokenSource? sessionCts;
        bool wasConnected;

        lock (_stateLock)
        {
            _explicitDisconnect = true;
            wasConnected = _isConnected;
            _isConnected = false;
            pipeToClose = _pipe;
            _pipe = null;
            sessionCts = _sessionCts;
            _sessionCts = null;
            reconnectCts = _reconnectCts;
            _reconnectCts = null;
            deferredFlushCts = CancelDeferredFlushLocked();
        }

        try { deferredFlushCts?.Cancel(); } catch { }
        try { deferredFlushCts?.Dispose(); } catch { }
        try { reconnectCts?.Cancel(); } catch { }
        try { reconnectCts?.Dispose(); } catch { }

        if (pipeToClose is { IsConnected: true })
        {
            try
            {
                string closeJson = DiscordIpcProtocol.BuildCloseJson();
                if (await _writeLock.WaitAsync(TimeSpan.FromMilliseconds(200)).ConfigureAwait(false))
                {
                    try
                    {
                        using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
                        await DiscordIpcProtocol.WriteFrameAsync(pipeToClose, OpcodeClose, closeJson, closeCts.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        _writeLock.Release();
                    }
                }
            }
            catch { }
        }

        try { sessionCts?.Cancel(); } catch { }
        try { pipeToClose?.Dispose(); } catch { }
        try { sessionCts?.Dispose(); } catch { }

        if (wasConnected)
        {
            RaiseConnectionStateChanged(false);
        }
    }

    public async Task<RobloxPlaceMetadata?> ResolveGameMetadataAsync(long placeId, CancellationToken ct = default)
    {
        if (placeId <= 0 || IsDisposed)
        {
            return null;
        }

        DateTime now = DateTime.UtcNow;
        if (_metadataCache.TryGetValue(placeId, out var cached) && cached.ExpiresUtc > now)
        {
            return cached.Value;
        }

        RobloxPlaceMetadata? resolved = null;
        try
        {
            HttpClient client = GetApiHttpClient();
            long? universeId = null;

            using (var uniReq = CreateAnonymousGetRequest($"https://apis.roblox.com/universes/v1/places/{placeId}/universe"))
            using (var uniRes = await client.SendAsync(uniReq, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                if (uniRes.IsSuccessStatusCode)
                {
                    string? uniJson = await ReadBoundedStringAsync(uniRes.Content, ct).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(uniJson))
                    {
                        using var uniDoc = JsonDocument.Parse(uniJson);
                        if (uniDoc.RootElement.ValueKind == JsonValueKind.Object &&
                            uniDoc.RootElement.TryGetProperty("universeId", out var uniProp) &&
                            uniProp.TryGetInt64(out long parsedUni) &&
                            parsedUni > 0)
                        {
                            universeId = parsedUni;
                        }
                    }
                }
            }

            if (universeId.HasValue)
            {
                string? gameName = null;
                using (var gameReq = CreateAnonymousGetRequest($"https://games.roblox.com/v1/games?universeIds={universeId.Value}"))
                using (var gameRes = await client.SendAsync(gameReq, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    if (gameRes.IsSuccessStatusCode)
                    {
                        string? gameJson = await ReadBoundedStringAsync(gameRes.Content, ct).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(gameJson))
                        {
                            using var gameDoc = JsonDocument.Parse(gameJson);
                            if (gameDoc.RootElement.ValueKind == JsonValueKind.Object &&
                                gameDoc.RootElement.TryGetProperty("data", out var dataArr) &&
                                dataArr.ValueKind == JsonValueKind.Array &&
                                dataArr.GetArrayLength() > 0 &&
                                dataArr[0].ValueKind == JsonValueKind.Object &&
                                dataArr[0].TryGetProperty("name", out var nameProp) &&
                                nameProp.ValueKind == JsonValueKind.String)
                            {
                                string? fetched = nameProp.GetString();
                                if (!string.IsNullOrWhiteSpace(fetched))
                                {
                                    gameName = fetched.Trim();
                                }
                            }
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(gameName))
                {
                    string? iconUrl = null;
                    try
                    {
                        using var thumbReq = CreateAnonymousGetRequest(
                            $"https://thumbnails.roblox.com/v1/games/icons?universeIds={universeId.Value}&returnPolicy=PlaceHolder&size=150x150&format=Png&isCircular=false");
                        using var thumbRes = await client.SendAsync(thumbReq, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                        if (thumbRes.IsSuccessStatusCode)
                        {
                            string? thumbJson = await ReadBoundedStringAsync(thumbRes.Content, ct).ConfigureAwait(false);
                            if (!string.IsNullOrWhiteSpace(thumbJson))
                            {
                                using var thumbDoc = JsonDocument.Parse(thumbJson);
                                if (thumbDoc.RootElement.ValueKind == JsonValueKind.Object &&
                                    thumbDoc.RootElement.TryGetProperty("data", out var thumbArr) &&
                                    thumbArr.ValueKind == JsonValueKind.Array &&
                                    thumbArr.GetArrayLength() > 0 &&
                                    thumbArr[0].ValueKind == JsonValueKind.Object &&
                                    thumbArr[0].TryGetProperty("imageUrl", out var imgProp) &&
                                    imgProp.ValueKind == JsonValueKind.String)
                                {
                                    string? fetchedUrl = imgProp.GetString();
                                    if (!string.IsNullOrWhiteSpace(fetchedUrl))
                                    {
                                        iconUrl = fetchedUrl.Trim();
                                    }
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _logger.Debug("DiscordRpcService", $"Failed to resolve thumbnail for place {placeId} (universe {universeId.Value}): {ex.Message}");
                    }

                    resolved = new RobloxPlaceMetadata(placeId, universeId.Value, gameName, iconUrl);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Debug("DiscordRpcService", $"Failed to resolve game metadata for place {placeId}: {ex.Message}");
        }

        TimeSpan ttl = resolved != null ? PositiveMetadataCacheTtl : NegativeMetadataCacheTtl;
        _metadataCache[placeId] = new MetadataCacheEntry(resolved, DateTime.UtcNow.Add(ttl));
        return resolved;
    }

    public async Task UpdatePresenceForPlaceAsync(
        long placeId,
        string? jobId = null,
        string? serverDetails = null,
        string? accountName = null,
        long? startTimestamp = null,
        string? accessCode = null,
        string? launchData = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        RobloxPlaceMetadata? metadata = _options.ResolveGameTitlesViaApi && placeId > 0
            ? await ResolveGameMetadataAsync(placeId, ct).ConfigureAwait(false)
            : null;

        string baseDetails = !string.IsNullOrWhiteSpace(metadata?.Name)
            ? $"Playing {metadata.Name}"
            : $"Playing Place {placeId}";

        string details = !string.IsNullOrWhiteSpace(accountName)
            ? $"{baseDetails} ({accountName.Trim()})"
            : baseDetails;

        string state = !string.IsNullOrWhiteSpace(serverDetails)
            ? serverDetails.Trim()
            : "In Game";

        string deepLink = BuildRobloxDeepLink(
            placeId.ToString(CultureInfo.InvariantCulture),
            jobId,
            accessCode,
            launchData);

        var activity = new DiscordActivity(
            Details: details,
            State: state,
            LargeImageKey: metadata?.IconUrl,
            LargeImageText: metadata?.Name,
            SmallImageKey: null,
            SmallImageText: null,
            StartTimestamps: startTimestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            JoinSecret: jobId,
            DeepLinkUrl: deepLink);

        await UpdatePresenceAsync(activity, ct).ConfigureAwait(false);
    }

    private HttpClient GetApiHttpClient()
    {
        if (_httpClient != null) return _httpClient;

        HttpClient resolved = (_httpClientFactory ?? AppHttpClientFactory.Shared).CreateClient(AppHttpClientNames.RobloxApi);
        Interlocked.CompareExchange(ref _httpClient, resolved, null);
        return _httpClient;
    }

    private static HttpRequestMessage CreateAnonymousGetRequest(string url)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("User-Agent", "BaBaBooeyStrap/2.0");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return req;
    }

    private static async Task<string?> ReadBoundedStringAsync(HttpContent content, CancellationToken ct)
    {
        if (content.Headers.ContentLength > MaxMetadataJsonBytes)
        {
            return null;
        }

        await using Stream stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        byte[] buffer = new byte[8192];
        int totalRead = 0;

        while (true)
        {
            int read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0) break;

            totalRead += read;
            if (totalRead > MaxMetadataJsonBytes)
            {
                return null;
            }

            ms.Write(buffer, 0, read);
        }

        return ms.Length == 0 ? null : Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    public static string BuildRobloxDeepLink(
        string placeId,
        string? jobId = null,
        string? accessCode = null,
        string? launchData = null) =>
        DiscordIpcProtocol.BuildRobloxDeepLink(placeId, jobId, accessCode, launchData);

    public static string FormatPresenceText(string? text, bool padSingleChar = false) =>
        DiscordIpcProtocol.FormatPresenceText(text, padSingleChar);

    public string BuildSetActivityJson(DiscordActivity activity) =>
        DiscordIpcProtocol.BuildSetActivityJson(activity, _options, Environment.ProcessId);

    public static Task WriteFrameAsync(Stream stream, uint opcode, string json, CancellationToken ct) =>
        DiscordIpcProtocol.WriteFrameAsync(stream, opcode, json, ct);

    public static Task<(uint Opcode, string Json)> ReadFrameAsync(Stream stream, CancellationToken ct) =>
        DiscordIpcProtocol.ReadFrameAsync(stream, ct);

    private string[] GetCandidatePipeNames()
    {
        if (!string.IsNullOrWhiteSpace(_options.PipeNameOverride))
        {
            return new[] { _options.PipeNameOverride };
        }

        var list = new List<string>();
        for (int i = _options.PipeScanStart; i <= _options.PipeScanEnd; i++)
        {
            list.Add($"{_options.PipeNamePrefix}-{i}");
        }
        return list.ToArray();
    }

    private bool ActivatePipe(NamedPipeClientStream pipe)
    {
        NamedPipeClientStream? oldPipe;
        CancellationTokenSource? oldSessionCts;

        lock (_stateLock)
        {
            if (IsDisposed || _explicitDisconnect)
            {
                return false;
            }

            oldPipe = _pipe;
            oldSessionCts = _sessionCts;
            _pipe = pipe;
            _isConnected = true;

            var sessionCts = new CancellationTokenSource();
            _sessionCts = sessionCts;
            _readerTask = Task.Run(() => RunReaderLoopAsync(pipe, sessionCts.Token), sessionCts.Token);
        }

        try { oldSessionCts?.Cancel(); } catch { }
        try { oldPipe?.Dispose(); } catch { }
        try { oldSessionCts?.Dispose(); } catch { }

        RaiseConnectionStateChanged(true);
        return true;
    }

    private async Task SendFrameSafeAsync(uint opcode, string json, CancellationToken ct)
    {
        NamedPipeClientStream? pipe;
        lock (_stateLock)
        {
            pipe = _pipe;
        }

        if (pipe == null || !pipe.IsConnected)
        {
            HandleUnexpectedDisconnect();
            return;
        }

        try
        {
            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            lock (_stateLock)
            {
                pipe = _pipe;
            }

            if (pipe == null || !pipe.IsConnected)
            {
                HandleUnexpectedDisconnect();
                return;
            }

            await DiscordIpcProtocol.WriteFrameAsync(pipe, opcode, json, ct).ConfigureAwait(false);
        }
        catch (InvalidDataException ex)
        {
            _logger.Warn("DiscordRpcService", $"Dropping invalid outbound Discord IPC frame: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _logger.Debug("DiscordRpcService", $"Pipe write failed ({ex.GetType().Name}); marking disconnected.");
            HandleUnexpectedDisconnect();
        }
        finally
        {
            try { _writeLock.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private async Task RunReaderLoopAsync(NamedPipeClientStream pipe, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && pipe.IsConnected)
            {
                var (opcode, json) = await DiscordIpcProtocol.ReadFrameAsync(pipe, ct).ConfigureAwait(false);

                if (opcode == OpcodePing)
                {
                    await SendFrameSafeAsync(OpcodePong, string.IsNullOrEmpty(json) ? "{}" : json, ct).ConfigureAwait(false);
                }
                else if (opcode == OpcodeClose)
                {
                    _logger.Debug("DiscordRpcService", $"Received CLOSE frame from Discord IPC: {json}");
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is EndOfStreamException or IOException or ObjectDisposedException or InvalidDataException)
        {
            _logger.Debug("DiscordRpcService", $"Discord IPC reader loop ended: {ex.Message}");
        }

        if (!ct.IsCancellationRequested)
        {
            HandleUnexpectedDisconnect();
        }
    }

    private void HandleUnexpectedDisconnect()
    {
        bool shouldReconnect;
        bool wasConnected;
        NamedPipeClientStream? pipeToDispose;
        CancellationTokenSource? sessionCts;

        lock (_stateLock)
        {
            wasConnected = _isConnected;
            _isConnected = false;
            pipeToDispose = _pipe;
            _pipe = null;
            sessionCts = _sessionCts;
            _sessionCts = null;

            shouldReconnect = _options.AutoReconnect && !_explicitDisconnect && !IsDisposed &&
                              (_reconnectTask == null || _reconnectTask.IsCompleted);
            if (shouldReconnect)
            {
                try { _reconnectCts?.Cancel(); } catch (ObjectDisposedException) { }
                try { _reconnectCts?.Dispose(); } catch (ObjectDisposedException) { }
                _reconnectCts = new CancellationTokenSource();
                var token = _reconnectCts.Token;
                _reconnectTask = Task.Run(() => RunReconnectLoopAsync(token), token);
            }
        }

        try { sessionCts?.Cancel(); } catch { }
        try { pipeToDispose?.Dispose(); } catch { }
        try { sessionCts?.Dispose(); } catch { }

        if (wasConnected)
        {
            RaiseConnectionStateChanged(false);
        }
    }

    private async Task RunReconnectLoopAsync(CancellationToken ct)
    {
        TimeSpan delay = _options.InitialReconnectDelay;
        if (delay <= TimeSpan.Zero) delay = TimeSpan.FromMilliseconds(50);

        while (!ct.IsCancellationRequested && !_explicitDisconnect && !IsDisposed)
        {
            lock (_stateLock)
            {
                if (_reconnectDelaysObserved.Count >= MaxObservedReconnectDelays)
                {
                    _reconnectDelaysObserved.RemoveAt(0);
                }
                _reconnectDelaysObserved.Add(delay);
            }

            try
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (ct.IsCancellationRequested || _explicitDisconnect || IsDisposed) break;

            bool reconnected;
            try
            {
                reconnected = await ConnectAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            if (reconnected)
            {
                DiscordActivity? cached;
                CancellationTokenSource? staleDeferredCts;
                lock (_stateLock)
                {
                    cached = _lastActivity;
                    _lastPresenceUpdateUtc = DateTime.MinValue;
                    staleDeferredCts = CancelDeferredFlushLocked();
                }

                try { staleDeferredCts?.Cancel(); } catch { }
                try { staleDeferredCts?.Dispose(); } catch { }

                if (cached != null)
                {
                    await UpdatePresenceAsync(cached, ct).ConfigureAwait(false);
                }

                lock (_stateLock)
                {
                    if (_isConnected && !IsDisposed)
                    {
                        _reconnectTask = null;
                        break;
                    }
                }
            }

            long nextMs = Math.Min((long)(delay.TotalMilliseconds * 2), (long)_options.MaxReconnectDelay.TotalMilliseconds);
            delay = TimeSpan.FromMilliseconds(Math.Max(1, nextMs));
        }
    }

    private void RaiseConnectionStateChanged(bool connected)
    {
        var handlers = ConnectionStateChanged;
        if (handlers == null) return;

        foreach (EventHandler<bool> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, connected);
            }
            catch (Exception ex)
            {
                _logger.Debug("DiscordRpcService", $"ConnectionStateChanged handler failed: {ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Disconnect();

        // In-flight operations still release these managed gates during cancellation.
        // Neither gate uses AvailableWaitHandle, so no kernel handle needs disposal.
        GC.SuppressFinalize(this);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await DisconnectAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}
