using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Networking;

namespace BaBaBooeyStrap.Integrations.Matchmaking;

public sealed class RoValraService : IRoValraService, IDisposable
{
    private const double EarthRadiusKm = 6371.0;
    private const int LockStripeCount = 64;
    private const int MaxBestRegionsToQuery = 6;
    private const int MaxBrowserRegionsToQuery = 20;
    private const int MaxConcurrentRegionQueries = 3;
    private const int MaxJsonResponseBytes = 512 * 1024;
    private const int MaxServerLocationCacheEntries = 1024;
    private static readonly TimeSpan MaxRetryAfterCooldown = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan PositiveCacheTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan NegativeCacheTtl = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan BrowserCountryCacheTtl = TimeSpan.FromSeconds(90);
    private static readonly string[] BrowserHubCountries =
    [
        "US", "SG", "JP", "PH", "HK", "KR", "TW", "AU", "IN",
        "GB", "DE", "NL", "FR", "PL", "IE", "SE", "FI", "CA", "BR", "MX"
    ];

    private readonly record struct CacheEntry<T>(T Value, DateTime ExpiresUtc);
    private readonly record struct IpInfoLookup(bool Success, bool IsBogon, string City, string Region, string Country, double Latitude, double Longitude);
    private readonly record struct DataCenterEndpoint(string Country, double Latitude, double Longitude);

    private static readonly Dictionary<string, string> CountryNameToIso = BuildCountryNameToIsoMap();

    private static Dictionary<string, string> BuildCountryNameToIsoMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            try
            {
                var region = new RegionInfo(culture.Name);
                string iso = region.TwoLetterISORegionName;
                if (iso.Length != 2 || !char.IsAsciiLetter(iso[0]) || !char.IsAsciiLetter(iso[1]))
                {
                    continue;
                }

                string normalizedIso = iso.ToUpperInvariant();
                if (!string.IsNullOrWhiteSpace(region.EnglishName)) map.TryAdd(region.EnglishName.Trim(), normalizedIso);
                if (!string.IsNullOrWhiteSpace(region.DisplayName)) map.TryAdd(region.DisplayName.Trim(), normalizedIso);
                if (!string.IsNullOrWhiteSpace(region.NativeName)) map.TryAdd(region.NativeName.Trim(), normalizedIso);
                if (!string.IsNullOrWhiteSpace(region.ThreeLetterISORegionName)) map.TryAdd(region.ThreeLetterISORegionName.Trim(), normalizedIso);
            }
            catch
            {
            }
        }

        // Explicit canonical names and common geolocation API aliases
        (string Name, string Iso)[] aliases =
        [
            ("Philippines", "PH"),
            ("Republic of the Philippines", "PH"),
            ("United States", "US"),
            ("United States of America", "US"),
            ("USA", "US"),
            ("United Kingdom", "GB"),
            ("Great Britain", "GB"),
            ("UK", "GB"),
            ("Germany", "DE"),
            ("Japan", "JP"),
            ("France", "FR"),
            ("Canada", "CA"),
            ("Australia", "AU"),
            ("Singapore", "SG"),
            ("Netherlands", "NL"),
            ("The Netherlands", "NL"),
            ("Brazil", "BR"),
            ("South Korea", "KR"),
            ("Republic of Korea", "KR"),
            ("Korea, Republic of", "KR"),
            ("Korea", "KR"),
            ("Hong Kong", "HK"),
            ("Hong Kong SAR", "HK"),
            ("Hong Kong SAR China", "HK"),
            ("Taiwan", "TW"),
            ("Taiwan, Province of China", "TW"),
            ("Ireland", "IE"),
            ("Poland", "PL"),
            ("Sweden", "SE"),
            ("Finland", "FI"),
            ("India", "IN"),
            ("Indonesia", "ID"),
            ("Malaysia", "MY"),
            ("Thailand", "TH"),
            ("Vietnam", "VN"),
            ("Viet Nam", "VN"),
            ("New Zealand", "NZ"),
            ("Czechia", "CZ"),
            ("Czech Republic", "CZ"),
            ("United Arab Emirates", "AE"),
            ("UAE", "AE"),
            ("Türkiye", "TR"),
            ("Turkiye", "TR"),
            ("Turkey", "TR"),
            ("Russian Federation", "RU"),
            ("Russia", "RU"),
            ("Spain", "ES"),
            ("Italy", "IT"),
            ("Switzerland", "CH"),
            ("Austria", "AT"),
            ("Belgium", "BE"),
            ("Norway", "NO"),
            ("Denmark", "DK"),
            ("Portugal", "PT"),
            ("Romania", "RO"),
            ("Hungary", "HU"),
            ("Argentina", "AR"),
            ("Chile", "CL"),
            ("Colombia", "CO"),
            ("Peru", "PE"),
            ("Mexico", "MX"),
            ("Saudi Arabia", "SA"),
            ("Israel", "IL"),
            ("South Africa", "ZA"),
            ("China", "CN"),
            ("Ukraine", "UA")
        ];

        foreach (var (name, iso) in aliases)
        {
            map[name] = iso;
        }

        return map;
    }

    private static readonly HashSet<string> UsEastRegions = new(StringComparer.OrdinalIgnoreCase)
    {
        "Virginia", "New York", "New Jersey", "Florida", "Georgia", "North Carolina",
        "South Carolina", "Massachusetts", "Pennsylvania", "Maryland", "District of Columbia",
        "Connecticut", "Delaware", "Maine", "New Hampshire", "Rhode Island", "Vermont",
        "VA", "NY", "NJ", "FL", "GA", "NC", "SC", "MA", "PA", "MD", "DC"
    };

    private static readonly HashSet<string> UsWestRegions = new(StringComparer.OrdinalIgnoreCase)
    {
        "California", "Washington", "Oregon", "Nevada", "Arizona", "Utah", "Idaho",
        "Montana", "Alaska", "Hawaii",
        "CA", "WA", "OR", "NV", "AZ", "UT"
    };

    private static readonly HashSet<string> UsCentralRegions = new(StringComparer.OrdinalIgnoreCase)
    {
        "Texas", "Illinois", "Ohio", "Missouri", "Minnesota", "Colorado", "Michigan",
        "Wisconsin", "Indiana", "Tennessee", "Louisiana", "Kansas", "Iowa", "Oklahoma",
        "TX", "IL", "OH", "MO", "MN", "CO", "MI", "WI", "IN", "TN", "LA"
    };

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly IPingProbe? _pingProbe;
    private readonly Func<string, int, int, CancellationToken, Task<int?>>? _tcpRttProbe;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>>? _dnsResolver;
    private readonly ILogger _logger;
    private readonly double? _clientLatitude;
    private readonly double? _clientLongitude;
    private readonly ConcurrentDictionary<string, CacheEntry<ServerLocationInfo?>> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CacheEntry<IpInfoLookup>> _ipInfoCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CacheEntry<IReadOnlyList<DataCenterEndpoint>>> _dataCenterCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim[] _stripedLocks = Enumerable.Range(0, LockStripeCount)
        .Select(_ => new SemaphoreSlim(1, 1))
        .ToArray();
    private readonly ConcurrentDictionary<string, long> _hostRateLimitUntilUtcTicks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<long, CacheEntry<IReadOnlyDictionary<string, string>>> _browserCountryCache = new();
    private int _disposed;

    public RoValraService(
        IAppHttpClientFactory httpClientFactory,
        IPingProbe? pingProbe = null,
        ILogger? logger = null,
        double? clientLatitude = null,
        double? clientLongitude = null)
        : this(
            (httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory))).CreateClient(AppHttpClientNames.RobloxApi),
            pingProbe,
            logger,
            clientLatitude,
            clientLongitude)
    {
    }

    public RoValraService(
        HttpClient? httpClient = null,
        IPingProbe? pingProbe = null,
        ILogger? logger = null,
        double? clientLatitude = null,
        double? clientLongitude = null)
        : this(httpClient, pingProbe, logger, clientLatitude, clientLongitude, tcpRttProbe: null, dnsResolver: null)
    {
    }

    internal RoValraService(
        HttpClient? httpClient,
        IPingProbe? pingProbe,
        ILogger? logger,
        double? clientLatitude,
        double? clientLongitude,
        Func<string, int, int, CancellationToken, Task<int?>>? tcpRttProbe,
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver = null)
    {
        _httpClient = httpClient ?? AppHttpClientFactory.Shared.CreateClient(AppHttpClientNames.RobloxApi);
        _ownsHttpClient = false;
        _pingProbe = pingProbe;
        _tcpRttProbe = tcpRttProbe;
        _dnsResolver = dnsResolver;
        _logger = logger ?? Logger.Current;
        _clientLatitude = clientLatitude;
        _clientLongitude = clientLongitude;
    }

    internal HttpClient HttpClientForTest => _httpClient;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_ownsHttpClient)
        {
            try { _httpClient.Dispose(); } catch { }
        }

        foreach (var stripe in _stripedLocks)
        {
            try { stripe.Dispose(); } catch { }
        }
    }

    private SemaphoreSlim GetStripedLock(string key)
    {
        int index = (StringComparer.OrdinalIgnoreCase.GetHashCode(key) & 0x7FFFFFFF) % LockStripeCount;
        return _stripedLocks[index];
    }

    public async Task<ServerLocationInfo?> ResolveServerLocationAsync(string ip, CancellationToken ct = default)
    {
        if (!IsPublicRoutableIp(ip, out IPAddress? parsedIp) || parsedIp == null)
        {
            return null;
        }

        string normalizedIp = parsedIp.ToString();
        DateTime now = DateTime.UtcNow;
        if (_cache.TryGetValue(normalizedIp, out var cached) && cached.ExpiresUtc > now)
        {
            return cached.Value;
        }

        var ipLock = GetStripedLock(normalizedIp);
        await ipLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            now = DateTime.UtcNow;
            if (_cache.TryGetValue(normalizedIp, out cached) && cached.ExpiresUtc > now)
            {
                return cached.Value;
            }

            ServerLocationInfo? resolved = await FetchLocationInternalAsync(normalizedIp, ct).ConfigureAwait(false);
            TimeSpan ttl = resolved != null ? PositiveCacheTtl : NegativeCacheTtl;
            SetCappedServerCacheEntry(normalizedIp, new CacheEntry<ServerLocationInfo?>(resolved, DateTime.UtcNow.Add(ttl)));
            return resolved;
        }
        finally
        {
            ipLock.Release();
        }
    }

    private void SetCappedServerCacheEntry(string key, CacheEntry<ServerLocationInfo?> entry)
    {
        if (_cache.Count >= MaxServerLocationCacheEntries && !_cache.ContainsKey(key))
        {
            DateTime now = DateTime.UtcNow;
            foreach (var kvp in _cache)
            {
                if (kvp.Value.ExpiresUtc <= now)
                {
                    _cache.TryRemove(kvp.Key, out _);
                }
            }

            if (_cache.Count >= MaxServerLocationCacheEntries)
            {
                int removeCount = Math.Max(1, _cache.Count - MaxServerLocationCacheEntries + 1);
                foreach (var oldest in _cache.OrderBy(kvp => kvp.Value.ExpiresUtc).Take(removeCount).ToList())
                {
                    _cache.TryRemove(oldest.Key, out _);
                }
            }
        }

        _cache[key] = entry;
    }

    private async Task<ServerLocationInfo?> FetchLocationInternalAsync(string ip, CancellationToken ct)
    {
        string city = string.Empty;
        string region = string.Empty;
        string country = string.Empty;
        double lat = 0;
        double lon = 0;
        bool hasAnyData = false;

        // 1. Prefer RoValra (https://apis.rovalra.com/v1/geolocation?ip={ip}) because Roblox's
        //    128.116.x.x (AS22697) ranges are ARIN-registered in the US, causing generic GeoIP
        //    providers like IPInfo to mislabel newer regional servers (e.g. Manila/PH) as US.
        var roValraResult = await QueryRoValraGeolocationAsync(ip, ct).ConfigureAwait(false);
        if (roValraResult.Success)
        {
            city = roValraResult.City;
            region = roValraResult.Region;
            country = roValraResult.CountryCode;
            lat = roValraResult.Latitude;
            lon = roValraResult.Longitude;
            hasAnyData = true;
        }

        // 2. Fall back to or enrich via IPInfo (https://ipinfo.io/{ip}/json), guarding against
        //    cross-country pollution when RoValra already identified the server's country.
        if (!hasAnyData || string.IsNullOrWhiteSpace(country) || string.IsNullOrWhiteSpace(city))
        {
            var ipInfoResult = await QueryIpInfoAsync($"https://ipinfo.io/{Uri.EscapeDataString(ip)}/json", ct).ConfigureAwait(false);
            if (!hasAnyData && ipInfoResult.IsBogon)
            {
                return null;
            }

            if (ipInfoResult.Success)
            {
                string ipInfoCountryIso = NormalizeCountryToIso(ipInfoResult.Country);
                string normalizedIpInfoCountry = !string.IsNullOrEmpty(ipInfoCountryIso)
                    ? ipInfoCountryIso
                    : ipInfoResult.Country.Trim();

                bool canMerge = !hasAnyData ||
                                string.IsNullOrWhiteSpace(country) ||
                                (!string.IsNullOrEmpty(ipInfoCountryIso) &&
                                 string.Equals(ipInfoCountryIso, country, StringComparison.OrdinalIgnoreCase));

                if (canMerge)
                {
                    if (string.IsNullOrWhiteSpace(city)) city = ipInfoResult.City;
                    if (string.IsNullOrWhiteSpace(region)) region = ipInfoResult.Region;
                    if (string.IsNullOrWhiteSpace(country)) country = normalizedIpInfoCountry;
                    if (lat == 0 && lon == 0 && (ipInfoResult.Latitude != 0 || ipInfoResult.Longitude != 0))
                    {
                        lat = ipInfoResult.Latitude;
                        lon = ipInfoResult.Longitude;
                    }
                    hasAnyData = true;
                }
            }
        }

        if (!hasAnyData)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(city)) city = "Unknown";
        if (string.IsNullOrWhiteSpace(region)) region = "Unknown";
        if (string.IsNullOrWhiteSpace(country)) country = "Unknown";

        string regionCode = ResolveRegionCode(country, region, lat, lon);
        int estimatedPingMs = await EstimateServerPingAsync(ip, lat, lon, ct).ConfigureAwait(false);

        return new ServerLocationInfo(
            ip,
            city,
            region,
            country,
            regionCode,
            lat,
            lon,
            estimatedPingMs);
    }

    private async Task<(bool Success, bool IsBogon, string City, string Region, string Country, double Latitude, double Longitude)> QueryIpInfoAsync(
        string url,
        CancellationToken ct)
    {
        try
        {
            var (ok, json) = await FetchJsonCappedAsync(url, ct).ConfigureAwait(false);
            if (!ok || json == null)
            {
                return default;
            }

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return default;
            }

            if (root.TryGetProperty("bogon", out var bogonProp) && bogonProp.ValueKind == JsonValueKind.True)
            {
                return (false, true, string.Empty, string.Empty, string.Empty, 0, 0);
            }

            string city = ReadJsonString(root, "city");
            string region = ReadJsonString(root, "region");
            string country = ReadJsonString(root, "country");

            double lat = 0;
            double lon = 0;
            if (root.TryGetProperty("loc", out var locProp) && locProp.ValueKind == JsonValueKind.String)
            {
                ParseLatLong(locProp.GetString(), out lat, out lon);
            }

            bool hasFields = !string.IsNullOrWhiteSpace(city) ||
                             !string.IsNullOrWhiteSpace(region) ||
                             !string.IsNullOrWhiteSpace(country);

            return (hasFields, false, city, region, country, lat, lon);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Debug("RoValraService", $"IPInfo query failed for '{url}': {ex.Message}");
            return default;
        }
    }

    private async Task<(bool Success, string City, string Region, string CountryCode, double Latitude, double Longitude)> QueryRoValraGeolocationAsync(
        string ip,
        CancellationToken ct)
    {
        try
        {
            string url = $"https://apis.rovalra.com/v1/geolocation?ip={Uri.EscapeDataString(ip)}";
            var (ok, json) = await FetchJsonCappedAsync(url, ct).ConfigureAwait(false);
            if (!ok || json == null)
            {
                return default;
            }

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return default;
            }

            if (root.TryGetProperty("status", out var statusProp) &&
                statusProp.ValueKind == JsonValueKind.String &&
                !string.Equals(statusProp.GetString(), "success", StringComparison.OrdinalIgnoreCase))
            {
                return default;
            }

            if (!root.TryGetProperty("location", out var loc) || loc.ValueKind != JsonValueKind.Object)
            {
                return default;
            }

            string city = ReadJsonString(loc, "city");
            string region = ReadJsonString(loc, "region");
            string countryCode = NormalizeCountryToIso(ReadJsonString(loc, "country_code"));
            if (string.IsNullOrEmpty(countryCode))
            {
                countryCode = NormalizeCountryToIso(ReadJsonString(loc, "country"));
            }
            if (string.IsNullOrEmpty(countryCode))
            {
                countryCode = NormalizeCountryToIso(ReadJsonString(loc, "country_name"));
            }

            double lat = 0;
            double lon = 0;
            bool hasLat = loc.TryGetProperty("latitude", out var latProp) && TryReadJsonDouble(latProp, out lat);
            bool hasLon = loc.TryGetProperty("longitude", out var lonProp) && TryReadJsonDouble(lonProp, out lon);
            if ((!hasLat || !hasLon) &&
                loc.TryGetProperty("latLong", out var llProp) &&
                llProp.ValueKind == JsonValueKind.Array &&
                llProp.GetArrayLength() >= 2)
            {
                TryReadJsonDouble(llProp[0], out lat);
                TryReadJsonDouble(llProp[1], out lon);
            }

            bool hasFields = !string.IsNullOrWhiteSpace(city) ||
                             !string.IsNullOrWhiteSpace(region) ||
                             !string.IsNullOrWhiteSpace(countryCode);

            return (hasFields, city, region, countryCode, lat, lon);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Debug("RoValraService", $"RoValra geolocation query failed for '{ip}': {ex.Message}");
            return default;
        }
    }

    public Task<string?> GetBetterMatchmakingServerIdAsync(
        long placeId,
        bool randomize = false,
        CancellationToken ct = default) =>
        GetBetterMatchmakingServerIdAsync(placeId, randomize, requiredSlots: 1, excludedServerIds: null, ct);

    public async Task<string?> GetBetterMatchmakingServerIdAsync(
        long placeId,
        bool randomize,
        int requiredSlots,
        IReadOnlySet<string>? excludedServerIds = null,
        CancellationToken ct = default)
    {
        if (placeId <= 0) return null;

        try
        {
            int effectiveRequiredSlots = Math.Max(1, requiredSlots);
            var liveServersTask = GetLivePublicServersAsync(placeId, ct);
            var orderedRegions = await GetOrderedBestRegionsAsync(ct).ConfigureAwait(false);
            if (orderedRegions.Count == 0)
            {
                await liveServersTask.ConfigureAwait(false);
                return null;
            }

            var regionServersTask = QueryOrderedRegionsServerIdsAsync(placeId, orderedRegions, ct);
            await Task.WhenAll(liveServersTask, regionServersTask).ConfigureAwait(false);

            var liveServers = await liveServersTask.ConfigureAwait(false);
            if (liveServers.Count == 0)
            {
                return null;
            }

            var regionServerLists = await regionServersTask.ConfigureAwait(false);

            foreach (var regionServers in regionServerLists)
            {
                var verifiedCandidates = new List<string>();
                foreach (string serverId in regionServers)
                {
                    if (excludedServerIds != null && excludedServerIds.Contains(serverId))
                    {
                        continue;
                    }

                    if (liveServers.TryGetValue(serverId, out var liveInfo) &&
                        liveInfo.AvailableSlots >= effectiveRequiredSlots)
                    {
                        verifiedCandidates.Add(serverId);
                    }
                }

                if (verifiedCandidates.Count > 0)
                {
                    int index = randomize ? Random.Shared.Next(0, verifiedCandidates.Count) : 0;
                    return verifiedCandidates[index];
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Debug("RoValraService", $"Better matchmaking failed for place {placeId}: {ex.Message}");
        }

        return null;
    }

    public async Task<IReadOnlyList<string?>> AllocateBetterMatchmakingServersAsync(
        long placeId,
        int accountCount,
        bool randomize = false,
        CancellationToken ct = default)
    {
        if (accountCount <= 0)
        {
            return Array.Empty<string?>();
        }

        if (accountCount == 1)
        {
            string? single = await GetBetterMatchmakingServerIdAsync(placeId, randomize, requiredSlots: 1, excludedServerIds: null, ct).ConfigureAwait(false);
            return [single];
        }

        var allocations = new string?[accountCount];
        if (placeId <= 0)
        {
            return allocations;
        }

        try
        {
            var liveServers = await GetLivePublicServersAsync(placeId, ct).ConfigureAwait(false);
            if (liveServers.Count == 0)
            {
                return allocations;
            }

            var orderedRegions = await GetOrderedBestRegionsAsync(ct).ConfigureAwait(false);
            if (orderedRegions.Count == 0)
            {
                return allocations;
            }

            var regionServerLists = await QueryOrderedRegionsServerIdsAsync(placeId, orderedRegions, ct).ConfigureAwait(false);

            var verifiedByRegion = new List<List<(string ServerId, int AvailableSlots)>>(regionServerLists.Count);
            var remainingSlots = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var regionServers in regionServerLists)
            {
                var regionVerified = new List<(string ServerId, int AvailableSlots)>();
                foreach (string serverId in regionServers)
                {
                    if (!liveServers.TryGetValue(serverId, out var liveInfo) || liveInfo.AvailableSlots <= 0)
                    {
                        continue;
                    }

                    if (remainingSlots.TryAdd(serverId, liveInfo.AvailableSlots))
                    {
                        regionVerified.Add((serverId, liveInfo.AvailableSlots));
                    }
                }

                if (regionVerified.Count > 0)
                {
                    verifiedByRegion.Add(regionVerified);
                }
            }

            if (verifiedByRegion.Count == 0)
            {
                return allocations;
            }

            // Step 1: Prefer a single verified server in the best region that can fit all accounts together
            foreach (var regionVerified in verifiedByRegion)
            {
                var fullBatchCandidates = regionVerified
                    .Where(s => s.AvailableSlots >= accountCount)
                    .Select(s => s.ServerId)
                    .ToList();

                if (fullBatchCandidates.Count > 0)
                {
                    string chosen = fullBatchCandidates[randomize ? Random.Shared.Next(0, fullBatchCandidates.Count) : 0];
                    Array.Fill(allocations, chosen);
                    return allocations;
                }
            }

            // Step 2: Split across verified servers in region order, decrementing reserved slots
            for (int i = 0; i < accountCount; i++)
            {
                string? assigned = null;
                foreach (var regionVerified in verifiedByRegion)
                {
                    var available = regionVerified
                        .Where(s => remainingSlots.TryGetValue(s.ServerId, out int rem) && rem > 0)
                        .Select(s => s.ServerId)
                        .ToList();

                    if (available.Count > 0)
                    {
                        assigned = available[randomize ? Random.Shared.Next(0, available.Count) : 0];
                        remainingSlots[assigned]--;
                        break;
                    }
                }

                // Step 3: Remaining accounts get null to safely fall back to native RequestGame
                allocations[i] = assigned;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Debug("RoValraService", $"Batch better matchmaking failed for place {placeId}: {ex.Message}");
        }

        return allocations;
    }

    private async Task<List<string>> GetOrderedBestRegionsAsync(
        CancellationToken ct, int maxRegions = MaxBestRegionsToQuery, bool allowFallbackWithoutClientGeo = false)
    {
        double clientLat = _clientLatitude ?? 0;
        double clientLon = _clientLongitude ?? 0;
        bool hasClientCoords = _clientLatitude.HasValue && _clientLongitude.HasValue;
        string selfCountry = string.Empty;

        if (!hasClientCoords)
        {
            var selfInfo = await GetCachedSelfIpInfoAsync(ct).ConfigureAwait(false);
            if (!selfInfo.Success || string.IsNullOrWhiteSpace(selfInfo.Country))
            {
                if (!allowFallbackWithoutClientGeo) return [];

                var centers = await GetCachedDataCentersAsync(ct).ConfigureAwait(false);
                if (centers.Count == 0) return BrowserHubCountries.Take(maxRegions).ToList();

                return centers.Select(dc => dc.Country)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(country =>
                    {
                        int rank = Array.IndexOf(BrowserHubCountries, NormalizeCountryToIso(country));
                        return rank < 0 ? int.MaxValue : rank;
                    })
                    .Take(maxRegions)
                    .ToList();
            }

            clientLat = selfInfo.Latitude;
            clientLon = selfInfo.Longitude;
            selfCountry = selfInfo.Country;
        }

        var dataCenters = await GetCachedDataCentersAsync(ct).ConfigureAwait(false);
        if (dataCenters.Count == 0) return [];

        var candidates = new List<(string Country, double DistanceKm)>(dataCenters.Count);
        foreach (var dc in dataCenters)
        {
            double dist = CalculateHaversineKm(clientLat, clientLon, dc.Latitude, dc.Longitude);
            candidates.Add((dc.Country, dist));
        }

        string selfCountryIso = NormalizeCountryToIso(selfCountry);
        return candidates
            .OrderByDescending(c =>
            {
                if (string.IsNullOrWhiteSpace(selfCountry)) return false;
                if (string.Equals(c.Country, selfCountry, StringComparison.OrdinalIgnoreCase)) return true;
                string dcIso = NormalizeCountryToIso(c.Country);
                return !string.IsNullOrEmpty(selfCountryIso) &&
                       !string.IsNullOrEmpty(dcIso) &&
                       string.Equals(dcIso, selfCountryIso, StringComparison.OrdinalIgnoreCase);
            })
            .ThenBy(c => c.DistanceKm)
            .Select(c => c.Country)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(maxRegions)
            .ToList();
    }

    private async Task<IReadOnlyList<IReadOnlyList<string>>> QueryOrderedRegionsServerIdsAsync(
        long placeId,
        IReadOnlyList<string> orderedRegions,
        CancellationToken ct,
        int maxConcurrency = MaxConcurrentRegionQueries,
        bool preservePartialResults = false)
    {
        var results = new IReadOnlyList<string>[orderedRegions.Count];
        using var concurrencyGate = new SemaphoreSlim(maxConcurrency, maxConcurrency);

        var tasks = orderedRegions.Select(async (region, index) =>
        {
            await concurrencyGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                results[index] = await QueryRegionServerIdsAsync(placeId, region, ct).ConfigureAwait(false);
            }
            finally
            {
                concurrencyGate.Release();
            }
        }).ToArray();

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (Exception ex) when (preservePartialResults)
        {
            // WhenAll has settled every task. Keep completed slots in closest-first order.
            _logger.Debug("RoValraService", $"Incomplete region lookup for place {placeId}: {ex.Message}");
            for (int i = 0; i < results.Length; i++)
                results[i] ??= Array.Empty<string>();
        }
        return results;
    }

    public async Task<IReadOnlyList<PublicServerInfo>> GetPublicServersAsync(long placeId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(placeId);
        var servers = await GetLivePublicServersAsync(placeId, ct).ConfigureAwait(false);
        return servers.Values.ToArray();
    }

    private async Task<IReadOnlyDictionary<string, string>> GetBrowserCountriesAsync(long placeId, CancellationToken ct)
    {
        if (_browserCountryCache.TryGetValue(placeId, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
            return cached.Value;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var serverIdToIso = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var regions = await GetOrderedBestRegionsAsync(timeout.Token, MaxBrowserRegionsToQuery, allowFallbackWithoutClientGeo: true)
                .ConfigureAwait(false);
            var lists = await QueryOrderedRegionsServerIdsAsync(placeId, regions, timeout.Token, maxConcurrency: 4, preservePartialResults: true)
                .ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            for (int i = 0; i < regions.Count; i++)
            {
                string iso = NormalizeCountryToIso(regions[i]);
                if (iso.Length != 2 || !char.IsAsciiLetter(iso[0]) || !char.IsAsciiLetter(iso[1])) continue;

                foreach (string id in lists[i])
                    serverIdToIso.TryAdd(id, iso.ToUpperInvariant());
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.Debug("RoValraService", $"Browser country lookup failed for place {placeId}: {ex.Message}");
        }
        if (serverIdToIso.Count > 0)
        {
            var now = DateTime.UtcNow;
            foreach (var entry in _browserCountryCache)
            {
                if (entry.Value.ExpiresUtc <= now)
                    _browserCountryCache.TryRemove(entry);
            }
            _browserCountryCache[placeId] = new(serverIdToIso, now.Add(BrowserCountryCacheTtl));
        }
        return serverIdToIso;
    }

    public async Task<ServerBrowserPage> BrowsePublicServersAsync(
        long placeId,
        ServerBrowserQuery? query = null,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(placeId);
        ct.ThrowIfCancellationRequested();

        var effective = query ?? new ServerBrowserQuery();
        int limit = Math.Clamp(effective.LimitPerPage, 10, 100);
        int maxPages = Math.Clamp(effective.MaxPages, 1, 10);
        int minSlots = Math.Max(0, effective.MinAvailableSlots);
        string sortOrder = effective.SortOrder == ServerBrowserSortOrder.Asc ? "Asc" : "Desc";
        string excludeFull = effective.ExcludeFullGames ? "true" : "false";

        var seen = new Dictionary<string, PublicServerBrowserEntry>(StringComparer.OrdinalIgnoreCase);
        var countriesTask = effective.EnrichRegions ? GetBrowserCountriesAsync(placeId, ct) : null;
        string? cursor = effective.Cursor;
        int pagesFetched = 0;
        bool sawRateLimit = false;
        bool sawFailure = false;

        try
        {
            for (int page = 0; page < maxPages; page++)
            {
                ct.ThrowIfCancellationRequested();

                string url = $"https://games.roblox.com/v1/games/{placeId}/servers/0?sortOrder={sortOrder}&excludeFullGames={excludeFull}&limit={limit}";
                if (!string.IsNullOrWhiteSpace(cursor))
                {
                    url += $"&cursor={Uri.EscapeDataString(cursor)}";
                }

                var (ok, json, rateLimited) = await FetchJsonDetailedAsync(url, ct).ConfigureAwait(false);
                if (!ok || json == null)
                {
                    sawRateLimit = rateLimited;
                    sawFailure = true;
                    break;
                }

                using var doc = JsonDocument.Parse(json);
                pagesFetched++;
                var root = doc.RootElement;

                if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                {
                    foreach (var entry in data.EnumerateArray())
                    {
                        string? id = entry.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
                        if (string.IsNullOrWhiteSpace(id)) continue;

                        int playing = entry.TryGetProperty("playing", out var playingProp) && playingProp.TryGetInt32(out int p) ? p : 0;
                        int maxPlayers = entry.TryGetProperty("maxPlayers", out var maxProp) && maxProp.TryGetInt32(out int m) ? m : 0;
                        if (maxPlayers <= 0) continue;

                        int availableSlots = Math.Max(0, maxPlayers - playing);
                        if (effective.ExcludeFullGames && availableSlots <= 0) continue;
                        if (availableSlots < minSlots) continue;

                        int? ping = entry.TryGetProperty("ping", out var pingProp) && pingProp.ValueKind == JsonValueKind.Number &&
                            pingProp.TryGetInt32(out int ms) && ms >= 0 ? ms : null;

                        double? fps = entry.TryGetProperty("fps", out var fpsProp) && TryReadJsonDouble(fpsProp, out double parsedFps) && parsedFps >= 0
                            ? parsedFps
                            : null;

                        seen[id] = new PublicServerBrowserEntry(id, playing, maxPlayers, ping, fps);
                    }
                }

                string? nextCursor = root.TryGetProperty("nextPageCursor", out var nextProp) && nextProp.ValueKind == JsonValueKind.String
                    ? nextProp.GetString()
                    : null;

                cursor = string.IsNullOrWhiteSpace(nextCursor) ? null : nextCursor;
                if (cursor == null)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            sawFailure = true;
            _logger.Debug("RoValraService", $"BrowsePublicServersAsync failed for place {placeId}: {ex.Message}");
        }

        if (countriesTask != null)
        {
            var serverIdToIso = await countriesTask.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            foreach (var entry in seen.Values)
            {
                if (serverIdToIso.TryGetValue(entry.Id, out string? iso))
                    seen[entry.Id] = entry with { CountryCode = iso, RegionCode = ResolveRegionCode(iso, string.Empty) };
            }
        }

        IEnumerable<PublicServerBrowserEntry> ordered = seen.Values;
        if (effective.SortByPing)
        {
            ordered = ordered
                .OrderBy(s => s.PingMs ?? int.MaxValue)
                .ThenByDescending(s => s.AvailableSlots)
                .ThenBy(s => s.Id, StringComparer.OrdinalIgnoreCase);
        }

        string? errorCode = pagesFetched == 0 ? (sawRateLimit ? "RateLimited" : sawFailure ? "FetchFailed" : null) : null;
        return new ServerBrowserPage(ordered.ToList().AsReadOnly(), cursor, pagesFetched, errorCode);
    }

    public async Task<int?> ProbeEndpointRttAsync(
        string hostOrIp,
        int port = 443,
        int timeoutMs = 1000,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(hostOrIp))
        {
            return null;
        }

        string trimmed = hostOrIp.Trim().Trim('[', ']').TrimEnd('.');
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return null;
        }
        int effectiveTimeout = Math.Clamp(timeoutMs, 50, 10_000);

        IPAddress? resolvedIp = null;
        if (IPAddress.TryParse(trimmed, out _))
        {
            if (!IsPublicRoutableIp(trimmed, out resolvedIp) || resolvedIp == null)
            {
                return null;
            }
        }
        else
        {
            if (trimmed.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                trimmed.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("local", StringComparison.OrdinalIgnoreCase) ||
                trimmed.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("internal", StringComparison.OrdinalIgnoreCase) ||
                trimmed.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            try
            {
                IPAddress[] addresses = _dnsResolver != null
                    ? await _dnsResolver(trimmed, ct).ConfigureAwait(false)
                    : await Dns.GetHostAddressesAsync(trimmed, ct).ConfigureAwait(false);
                if (addresses.Length == 0 || addresses.Any(a => !IsPublicRoutableIp(a.ToString(), out _)))
                {
                    return null;
                }
                resolvedIp = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addresses[0];
                if (resolvedIp.IsIPv4MappedToIPv6)
                {
                    resolvedIp = resolvedIp.MapToIPv4();
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return null;
            }
        }

        string targetIp = resolvedIp.ToString();

        if (_pingProbe != null)
        {
            int? icmpMs = await _pingProbe.PingAsync(targetIp, effectiveTimeout, ct).ConfigureAwait(false);
            if (icmpMs.HasValue && icmpMs.Value >= 0)
            {
                return icmpMs.Value;
            }
        }

        if (port <= 0 || port > 65535)
        {
            return null;
        }

        if (_tcpRttProbe != null)
        {
            return await _tcpRttProbe(targetIp, port, effectiveTimeout, ct).ConfigureAwait(false);
        }

        try
        {
            using var tcp = new TcpClient(resolvedIp.AddressFamily);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(effectiveTimeout);

            var sw = Stopwatch.StartNew();
            await tcp.ConnectAsync(resolvedIp, port, timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();
            return Math.Max(0, (int)Math.Round(sw.Elapsed.TotalMilliseconds));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    public async Task<ServerHopResult?> FindLowestPingServerAsync(
        long placeId,
        string? currentJobId = null,
        int minAvailableSlots = 1,
        CancellationToken ct = default)
    {
        if (placeId <= 0)
        {
            return null;
        }

        int requiredSlots = Math.Max(1, minAvailableSlots);
        var browserTask = BrowsePublicServersAsync(
            placeId,
            new ServerBrowserQuery(
                LimitPerPage: 100,
                MaxPages: 2,
                MinAvailableSlots: requiredSlots,
                ExcludeFullGames: true,
                SortByPing: true),
            ct);

        List<string> orderedRegions = [];
        try
        {
            orderedRegions = await GetOrderedBestRegionsAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
        }

        IReadOnlyList<IReadOnlyList<string>> regionServerLists = Array.Empty<IReadOnlyList<string>>();
        if (orderedRegions.Count > 0)
        {
            try
            {
                regionServerLists = await QueryOrderedRegionsServerIdsAsync(placeId, orderedRegions, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
            }
        }

        var browserPage = await browserTask.ConfigureAwait(false);
        if (browserPage.Servers.Count == 0)
        {
            return null;
        }

        var liveById = browserPage.Servers.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        var regionalCandidates = new List<(PublicServerBrowserEntry Server, string Region, int RegionRank)>();
        var addedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int regionIdx = 0; regionIdx < regionServerLists.Count; regionIdx++)
        {
            string region = orderedRegions[regionIdx];
            foreach (string serverId in regionServerLists[regionIdx])
            {
                if (!string.IsNullOrWhiteSpace(currentJobId) &&
                    string.Equals(serverId, currentJobId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (liveById.TryGetValue(serverId, out var liveEntry) &&
                    liveEntry.AvailableSlots >= requiredSlots &&
                    addedIds.Add(serverId))
                {
                    regionalCandidates.Add((liveEntry, region, regionIdx));
                }
            }
        }

        if (regionalCandidates.Count > 0)
        {
            var bestRegional = regionalCandidates
                .OrderBy(c => c.Server.PingMs ?? int.MaxValue)
                .ThenBy(c => c.RegionRank)
                .ThenByDescending(c => c.Server.AvailableSlots)
                .First();

            return new ServerHopResult(
                bestRegional.Server.Id,
                bestRegional.Server.Playing,
                bestRegional.Server.MaxPlayers,
                bestRegional.Server.PingMs,
                bestRegional.Region,
                "RoValra+Roblox");
        }

        var fallback = browserPage.Servers
            .Where(s => s.AvailableSlots >= requiredSlots &&
                        (string.IsNullOrWhiteSpace(currentJobId) ||
                         !string.Equals(s.Id, currentJobId, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(s => s.PingMs ?? int.MaxValue)
            .ThenByDescending(s => s.AvailableSlots)
            .FirstOrDefault();

        return fallback == null
            ? null
            : new ServerHopResult(
                fallback.Id,
                fallback.Playing,
                fallback.MaxPlayers,
                fallback.PingMs,
                fallback.RegionCode,
                "RobloxPublicFallback");
    }

    private async Task<Dictionary<string, PublicServerInfo>> GetLivePublicServersAsync(long placeId, CancellationToken ct)
    {
        var liveServers = new Dictionary<string, PublicServerInfo>(StringComparer.OrdinalIgnoreCase);

        try
        {
            string url = $"https://games.roblox.com/v1/games/{placeId}/servers/0?sortOrder=Desc&excludeFullGames=true&limit=100";
            var (ok, json) = await FetchJsonCappedAsync(url, ct).ConfigureAwait(false);
            if (!ok || json == null)
            {
                return liveServers;
            }

            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            {
                return liveServers;
            }

            foreach (var entry in data.EnumerateArray())
            {
                string? id = entry.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(id)) continue;

                int playing = entry.TryGetProperty("playing", out var playingProp) && playingProp.TryGetInt32(out int p) ? p : 0;
                int maxPlayers = entry.TryGetProperty("maxPlayers", out var maxProp) && maxProp.TryGetInt32(out int m) ? m : 0;

                if (maxPlayers <= 0 || playing >= maxPlayers)
                {
                    continue;
                }

                int? ping = entry.TryGetProperty("ping", out var pingProp) && pingProp.ValueKind == JsonValueKind.Number &&
                    pingProp.TryGetInt32(out int ms) && ms >= 0 ? ms : null;
                liveServers[id] = new PublicServerInfo(id, playing, maxPlayers, ping);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Debug("RoValraService", $"Live server verification query failed for place {placeId}: {ex.Message}");
        }

        return liveServers;
    }

    private async Task<IpInfoLookup> GetCachedSelfIpInfoAsync(CancellationToken ct)
    {
        const string key = "ipinfo:self";
        DateTime now = DateTime.UtcNow;
        if (_ipInfoCache.TryGetValue(key, out var cached) && cached.ExpiresUtc > now)
        {
            return cached.Value;
        }

        var stripe = GetStripedLock(key);
        await stripe.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            now = DateTime.UtcNow;
            if (_ipInfoCache.TryGetValue(key, out cached) && cached.ExpiresUtc > now)
            {
                return cached.Value;
            }

            var raw = await QueryIpInfoAsync("https://ipinfo.io/json", ct).ConfigureAwait(false);
            var lookup = new IpInfoLookup(raw.Success, raw.IsBogon, raw.City, raw.Region, raw.Country, raw.Latitude, raw.Longitude);
            TimeSpan ttl = lookup.Success ? PositiveCacheTtl : NegativeCacheTtl;
            _ipInfoCache[key] = new CacheEntry<IpInfoLookup>(lookup, DateTime.UtcNow.Add(ttl));
            return lookup;
        }
        finally
        {
            stripe.Release();
        }
    }

    private async Task<IReadOnlyList<DataCenterEndpoint>> GetCachedDataCentersAsync(CancellationToken ct)
    {
        const string key = "rovalra:datacenters";
        DateTime now = DateTime.UtcNow;
        if (_dataCenterCache.TryGetValue(key, out var cached) && cached.ExpiresUtc > now)
        {
            return cached.Value;
        }

        var stripe = GetStripedLock(key);
        await stripe.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            now = DateTime.UtcNow;
            if (_dataCenterCache.TryGetValue(key, out cached) && cached.ExpiresUtc > now)
            {
                return cached.Value;
            }

            var list = new List<DataCenterEndpoint>();
            try
            {
                var (ok, dcJson) = await FetchJsonCappedAsync("https://apis.rovalra.com/v1/datacenters/list", ct).ConfigureAwait(false);
                if (ok && dcJson != null)
                {
                    using var dcDoc = JsonDocument.Parse(dcJson);
                    if (dcDoc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var dc in dcDoc.RootElement.EnumerateArray())
                        {
                            if (!dc.TryGetProperty("location", out var loc) || loc.ValueKind != JsonValueKind.Object) continue;
                            string rawCountry = ReadJsonString(loc, "country");
                            if (string.IsNullOrWhiteSpace(rawCountry))
                            {
                                rawCountry = ReadJsonString(loc, "country_code");
                            }
                            if (string.IsNullOrWhiteSpace(rawCountry))
                            {
                                rawCountry = ReadJsonString(loc, "country_name");
                            }
                            if (string.IsNullOrWhiteSpace(rawCountry)) continue;

                            string normalizedCountry = NormalizeCountryToIso(rawCountry);
                            string dcCountry = !string.IsNullOrEmpty(normalizedCountry) ? normalizedCountry : rawCountry.Trim();

                            double dcLat = 0;
                            double dcLon = 0;
                            if (loc.TryGetProperty("latLong", out var llProp) && llProp.ValueKind == JsonValueKind.Array && llProp.GetArrayLength() >= 2)
                            {
                                TryReadJsonDouble(llProp[0], out dcLat);
                                TryReadJsonDouble(llProp[1], out dcLon);
                            }
                            else
                            {
                                if (loc.TryGetProperty("latitude", out var latProp))
                                {
                                    TryReadJsonDouble(latProp, out dcLat);
                                }
                                if (loc.TryGetProperty("longitude", out var lonProp))
                                {
                                    TryReadJsonDouble(lonProp, out dcLon);
                                }
                            }

                            list.Add(new DataCenterEndpoint(dcCountry, dcLat, dcLon));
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
                _logger.Debug("RoValraService", $"Datacenters list query failed: {ex.Message}");
            }

            TimeSpan ttl = list.Count > 0 ? PositiveCacheTtl : NegativeCacheTtl;
            IReadOnlyList<DataCenterEndpoint> result = list;
            _dataCenterCache[key] = new CacheEntry<IReadOnlyList<DataCenterEndpoint>>(result, DateTime.UtcNow.Add(ttl));
            return result;
        }
        finally
        {
            stripe.Release();
        }
    }

    private async Task<IReadOnlyList<string>> QueryRegionServerIdsAsync(long placeId, string region, CancellationToken ct)
    {
        var result = new List<string>();
        try
        {
            string serversUrl = $"https://apis.rovalra.com/v1/servers/region?place_id={placeId}&region={Uri.EscapeDataString(region)}";
            var (ok, srvJson) = await FetchJsonCappedAsync(serversUrl, ct).ConfigureAwait(false);
            if (!ok || srvJson == null) return result;

            using var srvDoc = JsonDocument.Parse(srvJson);
            if (!srvDoc.RootElement.TryGetProperty("servers", out var servers) ||
                servers.ValueKind != JsonValueKind.Array ||
                servers.GetArrayLength() == 0)
            {
                return result;
            }

            foreach (var chosen in servers.EnumerateArray())
            {
                if (chosen.TryGetProperty("server_id", out var idProp))
                {
                    string? serverId = idProp.GetString();
                    if (!string.IsNullOrWhiteSpace(serverId))
                    {
                        result.Add(serverId);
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
            _logger.Debug("RoValraService", $"Region query failed for {region}: {ex.Message}");
        }

        return result;
    }

    public async Task<Dictionary<string, int>> GetRegionLatenciesAsync(string endpoint, CancellationToken ct = default)
    {
        var latencies = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (!TryValidateExternalHttpsEndpoint(endpoint, out string? validatedHost))
        {
            return latencies;
        }

        if (_dnsResolver != null && !string.IsNullOrWhiteSpace(validatedHost) && !IPAddress.TryParse(validatedHost, out _))
        {
            try
            {
                IPAddress[] addresses = await _dnsResolver(validatedHost, ct).ConfigureAwait(false);
                if (addresses.Length == 0 || addresses.Any(a => !IsPublicRoutableIp(a.ToString(), out _)))
                {
                    return latencies;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return latencies;
            }
        }

        try
        {
            var (ok, json) = await FetchJsonCappedAsync(endpoint.Trim(), ct).ConfigureAwait(false);
            if (!ok || json == null) return latencies;

            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return latencies;

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.TryGetInt32(out int ms) && ms >= 0 && ms < 5000)
                {
                    latencies[prop.Name] = ms;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Debug("RoValraService", $"Failed to fetch region latencies: {ex.Message}");
        }

        return latencies;
    }

    private async Task<(bool Ok, string? Json)> FetchJsonCappedAsync(string url, CancellationToken ct)
    {
        var (ok, json, _) = await FetchJsonDetailedAsync(url, ct).ConfigureAwait(false);
        return (ok, json);
    }

    private async Task<(bool Ok, string? Json, bool RateLimited)> FetchJsonDetailedAsync(string url, CancellationToken ct)
    {
        string host = Uri.TryCreate(url, UriKind.Absolute, out var parsedUri) ? parsedUri.Host : string.Empty;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (_hostRateLimitUntilUtcTicks.TryGetValue(host, out long until) && until > DateTimeOffset.UtcNow.UtcTicks)
            {
                return (false, null, true);
            }

            using var resp = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (resp.RequestMessage?.RequestUri is { } finalUri &&
                !TryValidateExternalHttpsEndpoint(finalUri.OriginalString))
            {
                _logger.Warn("RoValraService", $"Rejected response redirected to non-public or non-HTTPS URI '{finalUri}'.");
                return (false, null, false);
            }

            if (resp.StatusCode == HttpStatusCode.TooManyRequests)
            {
                TimeSpan? retryAfter = resp.Headers.RetryAfter?.Delta;
                if (retryAfter == null && resp.Headers.RetryAfter?.Date is DateTimeOffset retryDate)
                {
                    retryAfter = retryDate - DateTimeOffset.UtcNow;
                }

                if (retryAfter.HasValue && retryAfter.Value > TimeSpan.Zero)
                {
                    if (attempt == 0 && retryAfter.Value <= TimeSpan.FromSeconds(5))
                    {
                        await Task.Delay(retryAfter.Value, ct).ConfigureAwait(false);
                        continue;
                    }

                    TimeSpan capped = retryAfter.Value <= MaxRetryAfterCooldown ? retryAfter.Value : MaxRetryAfterCooldown;
                    long untilTicks = DateTimeOffset.UtcNow.Add(capped).UtcTicks;
                    _hostRateLimitUntilUtcTicks.AddOrUpdate(host, untilTicks, (_, existing) => Math.Max(existing, untilTicks));
                }

                return (false, null, true);
            }

            if (!resp.IsSuccessStatusCode)
            {
                return (false, null, false);
            }

            if (resp.Content.Headers.ContentLength > MaxJsonResponseBytes)
            {
                _logger.Warn("RoValraService", $"Rejected oversized JSON response ({resp.Content.Headers.ContentLength} bytes) from '{url}'.");
                return (false, null, false);
            }

            using Stream stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var ms = new MemoryStream();
            byte[] buffer = new byte[16 * 1024];
            int totalRead = 0;
            while (true)
            {
                int read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read == 0) break;
                totalRead += read;
                if (totalRead > MaxJsonResponseBytes)
                {
                    _logger.Warn("RoValraService", $"Aborted streaming JSON response exceeding {MaxJsonResponseBytes} bytes from '{url}'.");
                    return (false, null, false);
                }
                ms.Write(buffer, 0, read);
            }

            string json = Encoding.UTF8.GetString(ms.ToArray());
            return (true, json, false);
        }

        return (false, null, false);
    }

    private static bool TryValidateExternalHttpsEndpoint(string? endpoint) =>
        TryValidateExternalHttpsEndpoint(endpoint, out _);

    private static bool TryValidateExternalHttpsEndpoint(string? endpoint, out string? normalizedHost)
    {
        normalizedHost = null;
        if (string.IsNullOrWhiteSpace(endpoint)) return false;
        string trimmed = endpoint.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.Authority.Contains('%', StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            uri.IsLoopback)
        {
            return false;
        }

        // System.Uri strips RFC 6874 IPv6 zone IDs (%25...) from Host and Authority; inspect the raw authority span too.
        int schemeIdx = trimmed.IndexOf("://", StringComparison.Ordinal);
        if (schemeIdx != 5)
        {
            return false;
        }

        int authStart = schemeIdx + 3;
        int authEnd = trimmed.IndexOfAny(['/', '?', '#'], authStart);
        ReadOnlySpan<char> rawAuthority = authEnd >= 0
            ? trimmed.AsSpan(authStart, authEnd - authStart)
            : trimmed.AsSpan(authStart);
        if (rawAuthority.IndexOf('%') >= 0)
        {
            return false;
        }

        string host = uri.Host.Trim('[', ']').TrimEnd('.');
        if (string.IsNullOrWhiteSpace(host) ||
            host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            host.Equals("local", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            host.Equals("internal", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (IPAddress.TryParse(host, out _))
        {
            if (!IsPublicRoutableIp(host, out _))
            {
                return false;
            }
        }

        normalizedHost = host;
        return true;
    }

    public static bool IsPublicRoutableIp(string? ip, out IPAddress? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(ip)) return false;
        if (ip.Contains('%', StringComparison.Ordinal)) return false;
        if (!IPAddress.TryParse(ip.Trim(), out parsed)) return false;

        if (parsed.AddressFamily == AddressFamily.InterNetworkV6 && parsed.ScopeId != 0)
        {
            return false;
        }

        if (parsed.IsIPv4MappedToIPv6)
        {
            parsed = parsed.MapToIPv4();
        }

        if (parsed.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = parsed.GetAddressBytes();
            return IsPublicRoutableIpv4Bytes(b[0], b[1], b[2], b[3]);
        }

        if (parsed.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (IPAddress.IsLoopback(parsed) ||
                parsed.Equals(IPAddress.IPv6Any) ||
                parsed.Equals(IPAddress.IPv6None) ||
                parsed.IsIPv6LinkLocal ||
                parsed.IsIPv6SiteLocal ||
                parsed.IsIPv6Multicast ||
                parsed.IsIPv6Teredo)
            {
                return false;
            }

            byte[] b = parsed.GetAddressBytes();
            // Unique Local Address fc00::/7
            if ((b[0] & 0xFE) == 0xFC) return false;

            // Discard-Only 100::/64 (RFC 6666)
            if (b[0] == 0x01 && b[1] == 0 && b[2] == 0 && b[3] == 0 &&
                b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0)
            {
                return false;
            }

            // Deprecated RFC 4291 IPv4-compatible IPv6 addresses ::/96 (e.g. ::127.0.0.1, ::10.0.0.1)
            bool isIpv4Compatible96 = true;
            for (int i = 0; i < 12; i++)
            {
                if (b[i] != 0)
                {
                    isIpv4Compatible96 = false;
                    break;
                }
            }
            if (isIpv4Compatible96)
            {
                return false;
            }

            // SIIT ::ffff:0:0:0/96 (RFC 2765)
            if (b[0] == 0 && b[1] == 0 && b[2] == 0 && b[3] == 0 &&
                b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0 &&
                b[8] == 0xFF && b[9] == 0xFF && b[10] == 0 && b[11] == 0)
            {
                return false;
            }

            // NAT64 Well-Known Prefix 64:ff9b::/96 (RFC 6052) and Local-Use Prefix 64:ff9b:1::/48 (RFC 8215)
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B)
            {
                bool isWellKnownNat64 = b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0 &&
                                        b[8] == 0 && b[9] == 0 && b[10] == 0 && b[11] == 0;
                bool isLocalNat64 = b[4] == 0x00 && b[5] == 0x01;
                if (isWellKnownNat64 || isLocalNat64)
                {
                    return false;
                }
            }

            // SRv6 5f00::/16 (RFC 9602)
            if (b[0] == 0x5F && b[1] == 0x00)
            {
                return false;
            }

            // Require IPv6 Global Unicast 2000::/3
            if ((b[0] & 0xE0) != 0x20)
            {
                return false;
            }

            // Special-use / transitional sub-prefixes inside 2000::/3:
            // Teredo 2001::/32 (RFC 4380)
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00) return false;

            // Benchmarking 2001:2::/48 (RFC 5180)
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x02 && b[4] == 0x00 && b[5] == 0x00) return false;

            // ORCHID 2001:10::/28 (RFC 4843) & ORCHIDv2 2001:20::/28 (RFC 7343)
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && ((b[3] & 0xF0) == 0x10 || (b[3] & 0xF0) == 0x20)) return false;

            // Documentation 2001:db8::/32 (RFC 3849)
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8) return false;

            // 6to4 2002::/16 (RFC 3056 / deprecated RFC 7526)
            if (b[0] == 0x20 && b[1] == 0x02) return false;

            // Documentation 3fff::/20 (RFC 9637)
            if (b[0] == 0x3F && b[1] == 0xFF && (b[2] & 0xF0) == 0x00) return false;

            return true;
        }

        return false;
    }

    private static bool IsPublicRoutableIpv4Bytes(byte b0, byte b1, byte b2, byte b3)
    {
        // 0.0.0.0/8 (unspecified)
        if (b0 == 0) return false;
        // 10.0.0.0/8 (RFC1918)
        if (b0 == 10) return false;
        // 100.64.0.0/10 (CGNAT)
        if (b0 == 100 && b1 >= 64 && b1 <= 127) return false;
        // 127.0.0.0/8 (loopback)
        if (b0 == 127) return false;
        // 169.254.0.0/16 (link-local / APIPA)
        if (b0 == 169 && b1 == 254) return false;
        // 172.16.0.0/12 (RFC1918)
        if (b0 == 172 && b1 >= 16 && b1 <= 31) return false;
        // 192.0.0.0/24 (IETF Protocol Assignments) & 192.0.2.0/24 (TEST-NET-1)
        if (b0 == 192 && b1 == 0 && (b2 == 0 || b2 == 2)) return false;
        // 192.88.99.0/24 (deprecated 6to4 relay)
        if (b0 == 192 && b1 == 88 && b2 == 99) return false;
        // 192.168.0.0/16 (RFC1918)
        if (b0 == 192 && b1 == 168) return false;
        // 198.18.0.0/15 (benchmarking)
        if (b0 == 198 && (b1 == 18 || b1 == 19)) return false;
        // 198.51.100.0/24 (TEST-NET-2)
        if (b0 == 198 && b1 == 51 && b2 == 100) return false;
        // 203.0.113.0/24 (TEST-NET-3)
        if (b0 == 203 && b1 == 0 && b2 == 113) return false;
        // 224.0.0.0/4+ (multicast / reserved)
        if (b0 >= 224) return false;

        _ = b3;
        return true;
    }

    private static string ReadJsonString(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString() ?? string.Empty
            : string.Empty;

    private static bool TryReadJsonDouble(JsonElement element, out double value)
    {
        if (element.ValueKind == JsonValueKind.Number)
        {
            return element.TryGetDouble(out value);
        }
        if (element.ValueKind == JsonValueKind.String)
        {
            return double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
        value = 0;
        return false;
    }

    public static string ResolveRegionCode(string? country, string? region, double latitude = 0, double longitude = 0)
    {
        if (string.IsNullOrWhiteSpace(country) || string.Equals(country, "Unknown", StringComparison.OrdinalIgnoreCase))
        {
            return "Unknown";
        }

        string iso = NormalizeCountryToIso(country);
        if (string.IsNullOrEmpty(iso))
        {
            return "Unknown";
        }

        string reg = region?.Trim() ?? string.Empty;

        if (string.Equals(iso, "US", StringComparison.OrdinalIgnoreCase))
        {
            if (UsEastRegions.Contains(reg)) return "US-East";
            if (UsWestRegions.Contains(reg)) return "US-West";
            if (UsCentralRegions.Contains(reg)) return "US-Central";

            if (longitude != 0)
            {
                if (longitude > -85.0) return "US-East";
                if (longitude < -105.0) return "US-West";
                return "US-Central";
            }
            return "US-East";
        }

        if (string.Equals(iso, "CA", StringComparison.OrdinalIgnoreCase))
        {
            if (longitude != 0 && longitude < -100.0) return "US-West";
            return "US-East";
        }

        return iso.ToUpperInvariant() switch
        {
            "GB" or "IE" or "FR" or "ES" or "PT" or "NL" or "BE" => "EU-West",
            "DE" or "PL" or "CH" or "AT" or "CZ" or "IT" or "SE" or "FI" or "NO" or "DK" => "EU-Central",
            "JP" or "KR" or "HK" or "TW" => "AP-East",
            "SG" or "ID" or "MY" or "TH" or "VN" or "PH" or "AU" or "NZ" or "IN" => "AP-Southeast",
            "BR" or "AR" or "CL" or "CO" or "PE" => "SA-East",
            _ => iso.ToUpperInvariant()
        };
    }

    public static string FormatFlagEmoji(string? countryCode)
    {
        if (string.IsNullOrWhiteSpace(countryCode) || countryCode.Length != 2)
        {
            return "🌐";
        }

        char c0 = char.ToUpperInvariant(countryCode[0]);
        char c1 = char.ToUpperInvariant(countryCode[1]);
        if (c0 < 'A' || c0 > 'Z' || c1 < 'A' || c1 > 'Z')
        {
            return "🌐";
        }

        return string.Concat(
            char.ConvertFromUtf32(0x1F1E6 + (c0 - 'A')),
            char.ConvertFromUtf32(0x1F1E6 + (c1 - 'A')));
    }

    public static string FormatLocationBadge(ServerLocationInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        string flag = FormatFlagEmoji(info.Country);
        return $"{flag} {info.City}";
    }

    public static double CalculateHaversineKm(double lat1, double lon1, double lat2, double lon2)
    {
        double dLat = DegreesToRadians(lat2 - lat1);
        double dLon = DegreesToRadians(lon2 - lon1);
        double rLat1 = DegreesToRadians(lat1);
        double rLat2 = DegreesToRadians(lat2);

        double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                   Math.Cos(rLat1) * Math.Cos(rLat2) *
                   Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        double clampedA = Math.Clamp(a, 0.0, 1.0);
        double c = 2 * Math.Atan2(Math.Sqrt(clampedA), Math.Sqrt(1.0 - clampedA));
        return EarthRadiusKm * c;
    }

    public static int EstimatePingFromDistanceKm(double distanceKm)
    {
        if (distanceKm < 0) return 0;
        return Math.Clamp((int)Math.Round(distanceKm / 100.0 + 12.0), 1, 999);
    }

    private async Task<int> EstimateServerPingAsync(string ip, double serverLat, double serverLon, CancellationToken ct)
    {
        if (_pingProbe != null)
        {
            int? icmpMs = await _pingProbe.PingAsync(ip, 1000, ct).ConfigureAwait(false);
            if (icmpMs.HasValue && icmpMs.Value >= 0)
            {
                return icmpMs.Value;
            }
        }

        if (_clientLatitude.HasValue && _clientLongitude.HasValue && (serverLat != 0 || serverLon != 0))
        {
            double km = CalculateHaversineKm(_clientLatitude.Value, _clientLongitude.Value, serverLat, serverLon);
            return EstimatePingFromDistanceKm(km);
        }

        return 0;
    }

    private static double DegreesToRadians(double deg) => deg * (Math.PI / 180.0);

    private static void ParseLatLong(string? loc, out double lat, out double lon)
    {
        lat = 0;
        lon = 0;
        if (string.IsNullOrWhiteSpace(loc)) return;

        string[] parts = loc.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length >= 2)
        {
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out lat);
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out lon);
        }
    }

    public static string NormalizeCountryToIso(string? country)
    {
        if (string.IsNullOrWhiteSpace(country)) return string.Empty;
        string trimmed = country.Trim();
        if (trimmed.Length == 2)
        {
            if (string.Equals(trimmed, "UK", StringComparison.OrdinalIgnoreCase))
            {
                return "GB";
            }

            return char.IsAsciiLetter(trimmed[0]) && char.IsAsciiLetter(trimmed[1])
                ? trimmed.ToUpperInvariant()
                : string.Empty;
        }

        return CountryNameToIso.TryGetValue(trimmed, out string? iso) ? iso : string.Empty;
    }
}
