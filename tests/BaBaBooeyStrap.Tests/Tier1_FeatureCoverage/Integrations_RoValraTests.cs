using BaBaBooeyStrap.Integrations.Matchmaking;
using BaBaBooeyStrap.Tests.Mocks;

namespace BaBaBooeyStrap.Tests.Tier1_FeatureCoverage;

[Trait("Tier", "Tier1")]
[Trait("Requirement", "R3")]
[Trait("Feature", "F20")]
public sealed class Integrations_RoValraTests
{
    [Fact]
    public async Task F20_RoValra_IpInfoLookup_ParsesCountryAndCity()
    {
        // Arrange
        const string testIp = "128.116.119.5";
        var handler = new MockHttpMessageHandler();
        handler.WhenGet($"ipinfo.io/{testIp}/json")
            .RespondWithJson(new { ip = testIp, country = "US", city = "Ashburn", region = "Virginia", loc = "39.0438,-77.4874" });
        using var client = handler.ToHttpClient();
        using var service = new RoValraService(client);

        // Act
        var geo = await service.ResolveServerLocationAsync(testIp);

        // Assert
        geo.Should().NotBeNull();
        geo!.Country.Should().Be("US");
        geo.City.Should().Be("Ashburn");
        geo.Region.Should().Be("Virginia");
        geo.RegionCode.Should().Be("US-East");
    }

    [Fact]
    public async Task F20_RoValra_ServerLatencyQuery_ReturnsRegionalPingMetrics()
    {
        // Arrange
        const string endpoint = "https://apis.rovalra.com/v1/latencies";
        var handler = new MockHttpMessageHandler();
        handler.WhenGet(endpoint)
            .RespondWithJson(new Dictionary<string, int>
            {
                ["us-east"] = 35,
                ["us-west"] = 85,
                ["eu-central"] = 120
            });
        using var client = handler.ToHttpClient();
        using var service = new RoValraService(client);

        // Act
        var latencies = await service.GetRegionLatenciesAsync(endpoint);

        // Assert
        latencies.Count.Should().Be(3);
        latencies["us-east"].Should().Be(35);
        latencies["us-west"].Should().Be(85);
        latencies.OrderBy(kv => kv.Value).First().Key.Should().Be("us-east");
    }

    [Fact]
    public void F20_RoValra_LocationBadge_FormatsDisplayString()
    {
        // Arrange
        var geo = new ServerLocationInfo("128.116.119.5", "Ashburn", "Virginia", "US", "US-East", 39.0438, -77.4874, 22);

        // Act
        string badge = RoValraService.FormatLocationBadge(geo);

        // Assert
        badge.Should().Be("🇺🇸 Ashburn");
    }

    [Fact]
    public async Task F20_RoValra_ApiFallback_ReturnsUnknownOnHttpError()
    {
        // Arrange
        const string testIp = "8.8.4.4";
        var handler = new MockHttpMessageHandler();
        handler.WhenGet($"ipinfo.io/{testIp}/json").RespondWithStatus(HttpStatusCode.InternalServerError);
        handler.WhenGet($"apis.rovalra.com/v1/geolocation?ip={testIp}").RespondWithStatus(HttpStatusCode.InternalServerError);
        using var client = handler.ToHttpClient();
        using var service = new RoValraService(client);

        // Act
        var geo = await service.ResolveServerLocationAsync(testIp);

        // Assert
        geo.Should().BeNull();
    }

    [Fact]
    public async Task F20_RoValra_RandomizationToggled_AppliesJitterToMatchmaking()
    {
        // Arrange
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("https://ipinfo.io/json").RespondWithJson(new
        {
            ip = "203.0.113.10",
            city = "Ashburn",
            region = "Virginia",
            country = "US",
            loc = "39.0438,-77.4874"
        });
        handler.WhenGet("apis.rovalra.com/v1/datacenters/list").RespondWithJson(new[]
        {
            new { location = new { country = "US", latLong = new[] { 39.0438, -77.4874 } } }
        });
        string[] candidateIds = ["srv-us-1", "srv-us-2", "srv-us-3", "srv-us-4"];
        handler.WhenGet("apis.rovalra.com/v1/servers/region?place_id=1818&region=US").RespondWithJson(new
        {
            servers = candidateIds.Select(id => new { server_id = id }).ToArray()
        });
        handler.WhenGet("games.roblox.com/v1/games/1818/servers/0").RespondWithJson(new
        {
            data = candidateIds.Select(id => new { id, playing = 2, maxPlayers = 10 }).ToArray()
        });

        using var client = handler.ToHttpClient();
        using var service = new RoValraService(client);

        // Act 1: randomize = false -> deterministically picks first verified candidate
        for (int i = 0; i < 5; i++)
        {
            (await service.GetBetterMatchmakingServerIdAsync(1818, randomize: false)).Should().Be("srv-us-1");
        }

        // Act 2: randomize = true -> picks valid verified candidates from the pool
        var picks = new HashSet<string>();
        for (int i = 0; i < 20; i++)
        {
            string? picked = await service.GetBetterMatchmakingServerIdAsync(1818, randomize: true);
            picked.Should().NotBeNull();
            candidateIds.Should().Contain(picked!);
            picks.Add(picked!);
        }

        picks.Count.Should().BeGreaterThan(1, "randomized matchmaking across 4 servers should select more than 1 server over 20 trials");
    }
}
