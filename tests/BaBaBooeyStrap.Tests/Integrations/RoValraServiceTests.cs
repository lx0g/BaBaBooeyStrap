using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using BaBaBooeyStrap.Core.Networking;
using BaBaBooeyStrap.Integrations.Matchmaking;
using BaBaBooeyStrap.Tests.Mocks;

namespace BaBaBooeyStrap.Tests.Integrations;

public sealed class RoValraServiceTests
{
    [Fact]
    public async Task ResolveServerLocationAsync_IpInfoResponse_ParsesLocationCoordsAndRegionCode()
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("ipinfo.io/128.116.119.5/json").RespondWithJson(new
        {
            ip = "128.116.119.5",
            city = "Ashburn",
            region = "Virginia",
            country = "US",
            loc = "39.0438,-77.4874"
        });

        using var http = handler.ToHttpClient();
        var service = new RoValraService(http, clientLatitude: 40.7128, clientLongitude: -74.0060); // NYC -> Ashburn

        var result = await service.ResolveServerLocationAsync("128.116.119.5");

        result.Should().NotBeNull();
        result!.Ip.Should().Be("128.116.119.5");
        result.City.Should().Be("Ashburn");
        result.Region.Should().Be("Virginia");
        result.Country.Should().Be("US");
        result.RegionCode.Should().Be("US-East");
        result.Latitude.Should().BeApproximately(39.0438, 0.001);
        result.Longitude.Should().BeApproximately(-77.4874, 0.001);
        result.EstimatedPingMs.Should().BeGreaterThan(0);

        RoValraService.FormatLocationBadge(result).Should().Be("🇺🇸 Ashburn");
    }

    [Theory]
    [InlineData("10.0.0.1")]
    [InlineData("192.168.1.50")]
    [InlineData("127.0.0.1")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.254")]
    [InlineData("169.254.169.254")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("::127.0.0.1")]
    [InlineData("::10.0.0.1")]
    [InlineData("::192.168.1.1")]
    [InlineData("not-an-ip")]
    [InlineData("")]
    public async Task ResolveServerLocationAsync_PrivateOrBogonOrInvalidIp_ReturnsNullWithoutHttpCalls(string badIp)
    {
        var handler = new MockHttpMessageHandler();
        using var http = handler.ToHttpClient();
        var service = new RoValraService(http);

        var result = await service.ResolveServerLocationAsync(badIp);

        result.Should().BeNull();
        handler.RecordedRequests.Should().BeEmpty();
    }

    [Fact]
    public void RegionCodeMappingAndFlagBadges_ResolveExpectedCanonicalValues()
    {
        RoValraService.ResolveRegionCode("US", "Virginia").Should().Be("US-East");
        RoValraService.ResolveRegionCode("US", "California").Should().Be("US-West");
        RoValraService.ResolveRegionCode("US", "Illinois").Should().Be("US-Central");
        RoValraService.ResolveRegionCode("DE", "Hesse").Should().Be("EU-Central");
        RoValraService.ResolveRegionCode("GB", "England").Should().Be("EU-West");
        RoValraService.ResolveRegionCode("JP", "Tokyo").Should().Be("AP-East");
        RoValraService.ResolveRegionCode("SG", "Singapore").Should().Be("AP-Southeast");
        RoValraService.ResolveRegionCode("BR", "Sao Paulo").Should().Be("SA-East");
        RoValraService.ResolveRegionCode("Unknown", "").Should().Be("Unknown");

        RoValraService.FormatFlagEmoji("US").Should().Be("🇺🇸");
        RoValraService.FormatFlagEmoji("GB").Should().Be("🇬🇧");
        RoValraService.FormatFlagEmoji("DE").Should().Be("🇩🇪");
        RoValraService.FormatFlagEmoji("JP").Should().Be("🇯🇵");
        RoValraService.FormatFlagEmoji("??").Should().Be("🌐");
    }

    [Fact]
    public async Task PingEstimation_UsesIcmpWhenAvailable_FallsBackToHaversineOnTimeout()
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("ipinfo.io/128.116.50.10/json").RespondWithJson(new
        {
            ip = "128.116.50.10",
            city = "Frankfurt",
            region = "Hesse",
            country = "DE",
            loc = "50.1109,8.6821"
        });

        using var http = handler.ToHttpClient();

        // 1) ICMP probe succeeds
        var activeProbe = new StubPingProbe(42);
        var serviceWithIcmp = new RoValraService(http, activeProbe, clientLatitude: 51.5074, clientLongitude: -0.1278);
        var withIcmp = await serviceWithIcmp.ResolveServerLocationAsync("128.116.50.10");
        withIcmp!.EstimatedPingMs.Should().Be(42);
        withIcmp.RegionCode.Should().Be("EU-Central");

        // 2) ICMP probe times out (null) -> Haversine fallback (London -> Frankfurt ~637 km => ~18ms)
        var timeoutProbe = new StubPingProbe(null);
        var serviceWithFallback = new RoValraService(http, timeoutProbe, clientLatitude: 51.5074, clientLongitude: -0.1278);
        var fallback = await serviceWithFallback.ResolveServerLocationAsync("128.116.50.10");
        fallback!.EstimatedPingMs.Should().BeInRange(15, 25);
    }

    [Fact]
    public async Task HttpErrorResilience_And_RoValraGeolocationFallback_HandleFailuresGracefully()
    {
        var handler = new MockHttpMessageHandler();

        // 1) IPInfo returns 502 HTML error, RoValra geolocation succeeds
        handler.WhenGet("ipinfo.io/128.116.200.1/json")
            .RespondWithString("<html>502 Bad Gateway</html>", "text/html", HttpStatusCode.BadGateway);
        handler.WhenGet("apis.rovalra.com/v1/geolocation?ip=128.116.200.1")
            .RespondWithJson(new
            {
                location = new
                {
                    city = "Tokyo",
                    country_name = "Japan",
                    region = "Tokyo"
                }
            });

        // 2) Both fail (429 / 500) -> returns null gracefully
        handler.WhenGet("ipinfo.io/8.8.4.4/json").RespondWithStatus(HttpStatusCode.TooManyRequests);
        handler.WhenGet("apis.rovalra.com/v1/geolocation?ip=8.8.4.4").RespondWithStatus(HttpStatusCode.InternalServerError);

        // 3) Bogon response from IPInfo -> returns null
        handler.WhenGet("ipinfo.io/198.51.100.1/json").RespondWithJson(new { ip = "198.51.100.1", bogon = true });

        using var http = handler.ToHttpClient();
        var service = new RoValraService(http);

        var roValraResult = await service.ResolveServerLocationAsync("128.116.200.1");
        roValraResult.Should().NotBeNull();
        roValraResult!.City.Should().Be("Tokyo");
        roValraResult.Country.Should().Be("JP");
        roValraResult.RegionCode.Should().Be("AP-East");

        var errorResult = await service.ResolveServerLocationAsync("8.8.4.4");
        errorResult.Should().BeNull();

        var bogonResult = await service.ResolveServerLocationAsync("198.51.100.1");
        bogonResult.Should().BeNull();
    }

    [Fact]
    public async Task GetBetterMatchmakingServerIdAsync_SupportsNumericAndStringCoordsAndSelectsBestRegion()
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("https://ipinfo.io/json").RespondWithJson(new
        {
            ip = "203.0.113.10",
            city = "Ashburn",
            region = "Virginia",
            country = "US",
            loc = "39.0438,-77.4874"
        });

        // Mix numeric and string latLong values to verify both are parsed cleanly
        handler.WhenGet("apis.rovalra.com/v1/datacenters/list").RespondWithString(
            """
            [
              { "location": { "country": "DE", "latLong": [50.1109, 8.6821] } },
              { "location": { "country": "US", "latLong": ["37.7749", "-122.4194"] } }
            ]
            """,
            "application/json");

        handler.WhenGet("apis.rovalra.com/v1/servers/region?place_id=1818&region=US").RespondWithJson(new
        {
            servers = new[]
            {
                new { server_id = "srv-us-1111" },
                new { server_id = "srv-us-2222" }
            }
        });

        handler.WhenGet("games.roblox.com/v1/games/1818/servers/0").RespondWithJson(new
        {
            data = new[]
            {
                new { id = "srv-us-1111", playing = 3, maxPlayers = 10 },
                new { id = "srv-us-2222", playing = 5, maxPlayers = 10 }
            }
        });

        using var http = handler.ToHttpClient();
        var service = new RoValraService(http);

        string? serverId = await service.GetBetterMatchmakingServerIdAsync(1818, randomize: false);
        serverId.Should().Be("srv-us-1111");

        // Graceful degradation when servers endpoint returns HTTP 429
        handler.WhenGet("apis.rovalra.com/v1/servers/region?place_id=9999&region=US")
            .RespondWithStatus(HttpStatusCode.TooManyRequests);
        (await service.GetBetterMatchmakingServerIdAsync(9999)).Should().BeNull();
    }

    [Fact]
    public async Task GetRegionLatenciesAsync_ParsesValidLatenciesAndHandlesHttpErrors()
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("apis.rovalra.com/v1/latencies").RespondWithJson(new
        {
            US_East = 24,
            EU_West = 95,
            InvalidNegative = -5,
            InvalidTooHigh = 6000
        });
        handler.WhenGet("apis.rovalra.com/v1/latencies-bad").RespondWithStatus(HttpStatusCode.BadGateway);

        using var http = handler.ToHttpClient();
        var service = new RoValraService(http);

        var latencies = await service.GetRegionLatenciesAsync("https://apis.rovalra.com/v1/latencies");
        latencies.Should().ContainKey("US_East").WhoseValue.Should().Be(24);
        latencies.Should().ContainKey("EU_West").WhoseValue.Should().Be(95);
        latencies.Should().NotContainKey("InvalidNegative");
        latencies.Should().NotContainKey("InvalidTooHigh");

        var bad = await service.GetRegionLatenciesAsync("https://apis.rovalra.com/v1/latencies-bad");
        bad.Should().BeEmpty();
    }

    [Fact]
    public async Task ResolveServerLocationAsync_PrefersRoValraOverIpInfo_ForPhilippinesServerMisclassifiedAsUs()
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("apis.rovalra.com/v1/geolocation?ip=128.116.88.10")
            .RespondWithJson(new
            {
                status = "success",
                ip_address = "128.116.88.10",
                location = new
                {
                    city = "Manila",
                    region = "Metro Manila",
                    country_code = "PH",
                    country_name = "Philippines",
                    latitude = 14.5995,
                    longitude = 120.9842
                }
            });
        handler.WhenGet("ipinfo.io/128.116.88.10/json")
            .RespondWithJson(new
            {
                ip = "128.116.88.10",
                city = "San Mateo",
                region = "California",
                country = "US",
                loc = "37.5630,-122.3255"
            });

        using var http = handler.ToHttpClient();
        using var service = new RoValraService(http, clientLatitude: 25.0330, clientLongitude: 121.5654); // Taipei -> Manila

        var result = await service.ResolveServerLocationAsync("128.116.88.10");

        result.Should().NotBeNull();
        result!.City.Should().Be("Manila");
        result.Region.Should().Be("Metro Manila");
        result.Country.Should().Be("PH");
        result.RegionCode.Should().Be("AP-Southeast");
        result.Latitude.Should().BeApproximately(14.5995, 0.001);
        result.Longitude.Should().BeApproximately(120.9842, 0.001);
        result.EstimatedPingMs.Should().BeInRange(20, 30);
        RoValraService.FormatLocationBadge(result).Should().Be("🇵🇭 Manila");
        handler.RecordedRequests.Should().NotContain(r => r.RequestUri!.AbsoluteUri.Contains("ipinfo.io", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ResolveServerLocationAsync_PartialRoValraPhilippines_DoesNotMergeMismatchedIpInfoUsData()
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("apis.rovalra.com/v1/geolocation?ip=128.116.88.11")
            .RespondWithJson(new
            {
                status = "success",
                location = new
                {
                    city = "",
                    region = "Metro Manila",
                    country_name = "Philippines"
                }
            });
        handler.WhenGet("ipinfo.io/128.116.88.11/json")
            .RespondWithJson(new
            {
                ip = "128.116.88.11",
                city = "San Mateo",
                region = "California",
                country = "US",
                loc = "37.5630,-122.3255"
            });

        using var http = handler.ToHttpClient();
        using var service = new RoValraService(http);

        var result = await service.ResolveServerLocationAsync("128.116.88.11");

        result.Should().NotBeNull();
        result!.Country.Should().Be("PH");
        result.Region.Should().Be("Metro Manila");
        result.RegionCode.Should().Be("AP-Southeast");
        result.City.Should().Be("Unknown");
        result.Latitude.Should().Be(0);
        result.Longitude.Should().Be(0);
    }

    [Fact]
    public async Task ResolveServerLocationAsync_RoValraNonSuccessStatus_FallsBackToIpInfo()
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("apis.rovalra.com/v1/geolocation?ip=128.116.88.12")
            .RespondWithJson(new
            {
                status = "error",
                message = "No match found in Roblox IP range."
            });
        handler.WhenGet("ipinfo.io/128.116.88.12/json")
            .RespondWithJson(new
            {
                ip = "128.116.88.12",
                city = "Singapore",
                region = "Singapore",
                country = "SG",
                loc = "1.3521,103.8198"
            });

        using var http = handler.ToHttpClient();
        using var service = new RoValraService(http);

        var result = await service.ResolveServerLocationAsync("128.116.88.12");

        result.Should().NotBeNull();
        result!.Country.Should().Be("SG");
        result.City.Should().Be("Singapore");
        result.RegionCode.Should().Be("AP-Southeast");
    }

    [Fact]
    public void NormalizeCountryToIso_And_ResolveRegionCode_SupportPhilippinesAndGlobalCountries()
    {
        RoValraService.NormalizeCountryToIso("Philippines").Should().Be("PH");
        RoValraService.NormalizeCountryToIso("PH").Should().Be("PH");
        RoValraService.NormalizeCountryToIso("PHL").Should().Be("PH");
        RoValraService.NormalizeCountryToIso("Indonesia").Should().Be("ID");
        RoValraService.NormalizeCountryToIso("Thailand").Should().Be("TH");
        RoValraService.NormalizeCountryToIso("Malaysia").Should().Be("MY");
        RoValraService.NormalizeCountryToIso("Vietnam").Should().Be("VN");
        RoValraService.NormalizeCountryToIso("UK").Should().Be("GB");
        RoValraService.NormalizeCountryToIso("??").Should().BeEmpty();

        RoValraService.ResolveRegionCode("Philippines", "Metro Manila").Should().Be("AP-Southeast");
        RoValraService.ResolveRegionCode("??", "").Should().Be("Unknown");
        RoValraService.FormatFlagEmoji("PH").Should().Be("🇵🇭");
    }

    [Fact]
    public async Task PhilippinesDatacenter_SupportedByMatchmakingAndServerBrowser()
    {
        // 1) Better matchmaking selects PH datacenter for nearby client (even with country_name + latitude/longitude schema)
        var matchmakingHandler = new MockHttpMessageHandler();
        matchmakingHandler.WhenGet("apis.rovalra.com/v1/datacenters/list")
            .RespondWithJson(new object[]
            {
                new { location = new { country = "US", latLong = new[] { 37.7749, -122.4194 } } },
                new { location = new { country_name = "Philippines", latitude = 14.5995, longitude = 120.9842 } }
            });
        matchmakingHandler.WhenGet("apis.rovalra.com/v1/servers/region?place_id=1818&region=PH")
            .RespondWithJson(new { servers = new[] { new { server_id = "srv-ph-1" } } });
        matchmakingHandler.WhenGet("apis.rovalra.com/v1/servers/region?place_id=1818&region=US")
            .RespondWithJson(new { servers = Array.Empty<object>() });
        matchmakingHandler.WhenGet("games.roblox.com/v1/games/1818/servers/0")
            .RespondWithJson(new { data = new[] { new { id = "srv-ph-1", playing = 2, maxPlayers = 10 } } });

        using (var http = matchmakingHandler.ToHttpClient())
        using (var service = new RoValraService(http, clientLatitude: 14.60, clientLongitude: 120.98))
        {
            (await service.GetBetterMatchmakingServerIdAsync(1818)).Should().Be("srv-ph-1");
        }

        // 2) Server browser tags PH when PH is beyond the 12th datacenter entry
        var manyDcHandler = new MockHttpMessageHandler();
        var manyCenters = new[]
        {
            "US", "SG", "JP", "GB", "DE", "NL", "FR", "AU", "HK", "KR", "BR", "IN", "CA", "PH"
        }.Select((c, i) => new { location = new { country = c, latLong = new[] { 10.0 + i, 20.0 + i } } }).ToArray();
        manyDcHandler.WhenGet("apis.rovalra.com/v1/datacenters/list").RespondWithJson(manyCenters);
        manyDcHandler.WhenGet("apis.rovalra.com/v1/servers/region?place_id=1818&region=PH")
            .RespondWithJson(new { servers = new[] { new { server_id = "srv-ph-14" } } });
        manyDcHandler.WhenGet("games.roblox.com/v1/games/1818/servers/0")
            .RespondWithJson(new { data = new[] { new { id = "srv-ph-14", playing = 1, maxPlayers = 10, ping = 32 } } });

        using (var http = manyDcHandler.ToHttpClient())
        using (var service = new RoValraService(http, clientLatitude: 0.0, clientLongitude: 0.0))
        {
            var page = await service.BrowsePublicServersAsync(1818, new ServerBrowserQuery(EnrichRegions: true));
            var server = page.Servers.Should().ContainSingle().Which;
            server.CountryCode.Should().Be("PH");
            server.RegionCode.Should().Be("AP-Southeast");
        }

        // 3) Server browser fallback to BrowserHubCountries includes PH when ipinfo.io/json and datacenters/list fail
        var fallbackHandler = new MockHttpMessageHandler();
        fallbackHandler.WhenGet("ipinfo.io/json").RespondWithStatus(HttpStatusCode.ServiceUnavailable);
        fallbackHandler.WhenGet("apis.rovalra.com/v1/datacenters/list").RespondWithStatus(HttpStatusCode.ServiceUnavailable);
        fallbackHandler.WhenGet("apis.rovalra.com/v1/servers/region?place_id=1818&region=PH")
            .RespondWithJson(new { servers = new[] { new { server_id = "srv-ph-hub" } } });
        fallbackHandler.WhenGet("games.roblox.com/v1/games/1818/servers/0")
            .RespondWithJson(new { data = new[] { new { id = "srv-ph-hub", playing = 2, maxPlayers = 10, ping = 29 } } });

        using (var http = fallbackHandler.ToHttpClient())
        using (var service = new RoValraService(http))
        {
            var page = await service.BrowsePublicServersAsync(1818, new ServerBrowserQuery(EnrichRegions: true));
            var server = page.Servers.Should().ContainSingle().Which;
            server.CountryCode.Should().Be("PH");
            server.RegionCode.Should().Be("AP-Southeast");
        }
    }

    private sealed class StubPingProbe : IPingProbe
    {
        private readonly int? _result;
        public StubPingProbe(int? result) => _result = result;
        public Task<int?> PingAsync(string ip, int timeoutMs, CancellationToken ct = default) => Task.FromResult(_result);
    }

    [Fact]
    public void RoValraService_DefaultAndFactoryConstructors_UseRobloxApiClientWithNoAutoRedirectOrCookies()
    {
        using var defaultService = new RoValraService();
        defaultService.HttpClientForTest.Timeout.Should().Be(TimeSpan.FromSeconds(15));

        using var realFactory = new AppHttpClientFactory();
        realFactory.RobloxApiHandler.AllowAutoRedirect.Should().BeFalse();
        realFactory.RobloxApiHandler.UseCookies.Should().BeFalse();

        var spyFactory = new SpyHttpClientFactory(realFactory);
        using var factoryService = new RoValraService(spyFactory);
        spyFactory.RequestedClientNames.Should().Equal(AppHttpClientNames.RobloxApi);
    }

    [Theory]
    [InlineData("64:ff9b::127.0.0.1")]
    [InlineData("64:ff9b:1::127.0.0.1")]
    [InlineData("2002:7f00:0001::")]
    [InlineData("2001:0000:4136:e378::1")]
    [InlineData("2001:2::1")]
    [InlineData("2001:10::1")]
    [InlineData("2001:20::1")]
    [InlineData("2001:db8::1")]
    [InlineData("3fff::1")]
    [InlineData("::ffff:0:127.0.0.1")]
    [InlineData("5f00::1")]
    [InlineData("::8.8.8.8")]
    [InlineData("fc00::1")]
    [InlineData("fd00::1")]
    [InlineData("100::1")]
    [InlineData("fe80::1%1")]
    [InlineData("2606:4700:4700::1111%1")]
    public async Task RoValraService_SpecialUseAndScopedIpv6Addresses_AreRejected(string blockedIp)
    {
        RoValraService.IsPublicRoutableIp(blockedIp, out _).Should().BeFalse($"'{blockedIp}' must not be considered publicly routable");

        var handler = new MockHttpMessageHandler();
        handler.WhenAny("/lat").RespondWithJson(new { US_East = 12 });
        using var http = handler.ToHttpClient();
        using var service = new RoValraService(http);

        string bracketedHost = blockedIp.Contains(':')
            ? $"[{blockedIp.Replace("%", "%25", StringComparison.Ordinal)}]"
            : blockedIp;
        var latencies = await service.GetRegionLatenciesAsync($"https://{bracketedHost}/lat");
        latencies.Should().BeEmpty();

        var location = await service.ResolveServerLocationAsync(blockedIp);
        location.Should().BeNull();

        var rtt = await service.ProbeEndpointRttAsync(blockedIp);
        rtt.Should().BeNull();

        handler.RecordedRequests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("https://user:pass@apis.rovalra.com/lat")]
    [InlineData("https://apis.rovalra.com@127.0.0.1/lat")]
    public async Task RoValraService_GetRegionLatenciesAsync_RejectsUserInfoUris(string endpoint)
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenAny("/lat").RespondWithJson(new { US_East = 15 });
        using var http = handler.ToHttpClient();
        using var service = new RoValraService(http);

        var result = await service.GetRegionLatenciesAsync(endpoint);
        result.Should().BeEmpty();
        handler.RecordedRequests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("2001:4860:4860::8888")]
    public async Task RoValraService_ValidPublicIpv6Addresses_AreAllowed(string publicIpv6)
    {
        RoValraService.IsPublicRoutableIp(publicIpv6, out _).Should().BeTrue();

        var handler = new MockHttpMessageHandler();
        handler.WhenAny("/lat").RespondWithJson(new { US_East = 18 });
        using var http = handler.ToHttpClient();
        using var service = new RoValraService(http);

        var result = await service.GetRegionLatenciesAsync($"https://[{publicIpv6}]/lat");
        result.Should().ContainKey("US_East").WhoseValue.Should().Be(18);
    }

    [Fact]
    public async Task RoValraService_DnsRebindingSeam_RejectsHostnamesResolvingToNonPublicIps()
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenAny("/lat").RespondWithJson(new { US_East = 19 });
        using var http = handler.ToHttpClient();

        using var privateDnsService = new RoValraService(
            httpClient: http,
            pingProbe: null,
            logger: null,
            clientLatitude: null,
            clientLongitude: null,
            tcpRttProbe: null,
            dnsResolver: (_, _) => Task.FromResult(new[] { IPAddress.Parse("8.8.8.8"), IPAddress.Parse("127.0.0.1") }));

        (await privateDnsService.GetRegionLatenciesAsync("https://rebind.example.test/lat")).Should().BeEmpty();
        (await privateDnsService.ProbeEndpointRttAsync("rebind.example.test")).Should().BeNull();
        handler.RecordedRequests.Should().BeEmpty();

        using var nat64DnsService = new RoValraService(
            httpClient: http,
            pingProbe: null,
            logger: null,
            clientLatitude: null,
            clientLongitude: null,
            tcpRttProbe: null,
            dnsResolver: (_, _) => Task.FromResult(new[] { IPAddress.Parse("64:ff9b::127.0.0.1") }));

        (await nat64DnsService.GetRegionLatenciesAsync("https://nat64.example.test/lat")).Should().BeEmpty();
        handler.RecordedRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task RoValraService_InProcessHttps302RedirectToLoopback_IsBlockedByRobloxApiHandlerAndPostResponseGuard()
    {
        using var cert = CreateSelfSignedLoopbackCertificate();
        using var targetListener = new TcpListener(IPAddress.Loopback, 0);
        using var redirectListener = new TcpListener(IPAddress.Loopback, 0);
        targetListener.Start();
        redirectListener.Start();

        int targetPort = ((IPEndPoint)targetListener.LocalEndpoint).Port;
        int redirectPort = ((IPEndPoint)redirectListener.LocalEndpoint).Port;
        int targetHits = 0;

        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Task targetServerTask = RunSingleHttpsResponseServerAsync(
            targetListener,
            cert,
            () =>
            {
                Interlocked.Increment(ref targetHits);
                return "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 16\r\nConnection: close\r\n\r\n{\"INTERNAL\":123}";
            },
            serverCts.Token);

        Task redirectServerTask = RunSingleHttpsResponseServerAsync(
            redirectListener,
            cert,
            () => $"HTTP/1.1 302 Found\r\nLocation: https://127.0.0.1:{targetPort}/internal\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",
            serverCts.Token);

        // 1) Mirror AppHttpClientFactory.RobloxApiHandler (AllowAutoRedirect = false, UseCookies = false)
        using var noRedirectHandler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ConnectCallback = async (_, ct) =>
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                await socket.ConnectAsync(IPAddress.Loopback, redirectPort, ct);
                return new NetworkStream(socket, ownsSocket: true);
            },
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, _, _, _) => true
            }
        };
        using var noRedirectHttp = new HttpClient(noRedirectHandler);
        using var noRedirectService = new RoValraService(noRedirectHttp);

        var blockedResult = await noRedirectService.GetRegionLatenciesAsync("https://public.example.test/lat", serverCts.Token);
        blockedResult.Should().BeEmpty();
        Volatile.Read(ref targetHits).Should().Be(0, "AllowAutoRedirect=false must never follow 302 to 127.0.0.1");

        // 2) Defense-in-depth: even if an external caller passes a redirecting HttpClient, FetchJsonCappedAsync rejects the redirected final URI
        Task redirectServerTask2 = RunSingleHttpsResponseServerAsync(
            redirectListener,
            cert,
            () => $"HTTP/1.1 302 Found\r\nLocation: https://127.0.0.1:{targetPort}/internal\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",
            serverCts.Token);

        using var autoRedirectHandler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            UseProxy = false,
            ConnectCallback = async (ctx, ct) =>
            {
                int port = string.Equals(ctx.DnsEndPoint.Host, "public.example.test", StringComparison.OrdinalIgnoreCase)
                    ? redirectPort
                    : ctx.DnsEndPoint.Port;
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                await socket.ConnectAsync(IPAddress.Loopback, port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            },
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, _, _, _) => true
            }
        };
        using var autoRedirectHttp = new HttpClient(autoRedirectHandler);
        using var autoRedirectService = new RoValraService(autoRedirectHttp);

        var defenseInDepthResult = await autoRedirectService.GetRegionLatenciesAsync("https://public.example.test/lat", serverCts.Token);
        defenseInDepthResult.Should().BeEmpty("post-response RequestUri guard must reject redirected loopback responses");

        serverCts.Cancel();
        await Task.WhenAll(
            IgnoreCanceledAsync(targetServerTask),
            IgnoreCanceledAsync(redirectServerTask),
            IgnoreCanceledAsync(redirectServerTask2));
    }

    private static async Task IgnoreCanceledAsync(Task task)
    {
        try { await task; } catch (OperationCanceledException) { }
    }

    private static X509Certificate2 CreateSelfSignedLoopbackCertificate()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=public.example.test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("public.example.test");
        san.AddIpAddress(IPAddress.Loopback);
        req.CertificateExtensions.Add(san.Build());
        using var ephemeral = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(7));
        return new X509Certificate2(ephemeral.Export(X509ContentType.Pfx));
    }

    private static async Task RunSingleHttpsResponseServerAsync(
        TcpListener listener,
        X509Certificate2 cert,
        Func<string> buildResponse,
        CancellationToken ct)
    {
        using TcpClient client = await listener.AcceptTcpClientAsync(ct);
        await using var ssl = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
        await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificate = cert,
            ClientCertificateRequired = false
        }, ct);

        byte[] buf = new byte[4096];
        int total = 0;
        while (total < buf.Length)
        {
            int read = await ssl.ReadAsync(buf.AsMemory(total), ct);
            if (read == 0) break;
            total += read;
            if (Encoding.ASCII.GetString(buf, 0, total).Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                break;
            }
        }
        byte[] responseBytes = Encoding.ASCII.GetBytes(buildResponse());
        await ssl.WriteAsync(responseBytes, ct);
        await ssl.FlushAsync(ct);
    }

    private sealed class SpyHttpClientFactory(IAppHttpClientFactory inner) : IAppHttpClientFactory
    {
        public List<string> RequestedClientNames { get; } = [];
        public HttpClient CreateClient(string name = AppHttpClientNames.Default)
        {
            RequestedClientNames.Add(name);
            return inner.CreateClient(name);
        }
    }
}
