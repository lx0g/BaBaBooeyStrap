using BaBaBooeyStrap.Core.Networking;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Tests.Mocks;

namespace BaBaBooeyStrap.Tests.Tier1_FeatureCoverage;

[Trait("Tier", "Tier1")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F02")]
public sealed class Core_RobloxWebApiClientTests
{
    [Fact]
    public async Task F4_RobloxAuthService_TwoStepCsrfRetry_AcquiresAuthTicketSuccessfully()
    {
        // Arrange
        const string cookie = ".ROBLOSECURITY=_valid_cookie_123_";
        const string expectedCsrf = "csrf_token_secret_xyz";
        const string expectedTicket = "ticket_valid_999";

        var handler = new MockHttpMessageHandler()
            .SetupAuthTicketWorkflow(validCookie: cookie, csrfToken: expectedCsrf, authTicket: expectedTicket);
        using var client = handler.ToHttpClient();
        using var service = new RobloxAuthService(client);

        // Act
        string ticket = await service.GenerateAuthTicketAsync(cookie);

        // Assert
        ticket.Should().Be(expectedTicket);
        handler.AssertCalled(HttpMethod.Post, "auth.roblox.com/v1/authentication-ticket", expectedTimes: 2);
    }

    [Fact]
    public async Task F4_RobloxAuthService_ResolveShareLink_ExtractsPlaceIdAndLinkCode()
    {
        // Arrange
        const string shareCode = "share_link_test_code";
        const long expectedPlaceId = 1818;
        const string expectedLinkCode = "resolved_link_code_abc";

        var handler = new MockHttpMessageHandler()
            .SetupShareLinkWorkflow(shareCode, expectedPlaceId, expectedLinkCode);
        using var client = handler.ToHttpClient();
        using var service = new RobloxAuthService(client);

        // Act
        var result = await service.ResolveShareLinkAsync("cookie_unused", shareCode);

        // Assert
        result.PlaceId.Should().Be(expectedPlaceId);
        result.LinkCode.Should().Be(expectedLinkCode);
    }

    private sealed class RecordingHttpClientFactory(MockHttpMessageHandler handler) : IAppHttpClientFactory
    {
        public List<string> RequestedNames { get; } = [];

        public HttpClient CreateClient(string name = AppHttpClientNames.Default)
        {
            RequestedNames.Add(name);
            return handler.ToHttpClient();
        }
    }

    [Fact]
    public async Task F4_RobloxAuthService_WithHttpClientFactory_FetchesAuthenticatedUserAndThumbnail()
    {
        // Arrange
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("users.roblox.com/v1/users/authenticated")
            .RespondWithJson(new { id = 424242L, name = "BuilderTwo", displayName = "Builder 2.0" });
        handler.WhenGet("thumbnails.roblox.com/v1/users/avatar-headshot")
            .RespondWithJson(new { data = new[] { new { targetId = 424242L, imageUrl = "https://tr.rbxcdn.com/mock-headshot.png" } } });

        var factory = new RecordingHttpClientFactory(handler);
        using var service = new RobloxAuthService(factory);

        // Act
        var user = await service.GetAuthenticatedUserAsync(".ROBLOSECURITY=valid_cookie");
        string? thumb = await service.GetAvatarThumbnailUrlAsync(user.Id);

        // Assert
        factory.RequestedNames.Should().ContainSingle().Which.Should().Be(AppHttpClientNames.RobloxApi);
        user.Id.Should().Be(424242L);
        user.Name.Should().Be("BuilderTwo");
        user.DisplayName.Should().Be("Builder 2.0");
        thumb.Should().Be("https://tr.rbxcdn.com/mock-headshot.png");
    }

    [Fact]
    public void F4_PlaceLauncherUriBuilder_BuildStandardGame_FormatsValidLaunchProtocol()
    {
        // Arrange
        var builder = new PlaceLauncherUriBuilder
        {
            PlaceId = 1818,
            JobId = "job-guid-xyz",
            AuthTicket = "ticket_abc"
        };

        // Act
        string placeLauncherUrl = builder.BuildPlaceLauncherUrl();
        string protocolUri = builder.BuildProtocolUri();

        // Assert
        placeLauncherUrl.Should().StartWith("https://assetgame.roblox.com/game/PlaceLauncher.ashx?");
        placeLauncherUrl.Should().Contain("request=RequestGameJob");
        placeLauncherUrl.Should().Contain("placeId=1818");
        placeLauncherUrl.Should().Contain("gameId=job-guid-xyz");

        protocolUri.Should().StartWith("roblox-player:1+launchmode:play");
        protocolUri.Should().Contain("+gameinfo:ticket_abc");
    }

    [Fact]
    public void F4_PlaceLauncherUriBuilder_BuildPrivateServer_IncludesLinkCodeOrAccessCode()
    {
        // Arrange
        var builder = new PlaceLauncherUriBuilder
        {
            PlaceId = 1818,
            LinkCode = "vip-invite-code-12345"
        };

        // Act
        string placeLauncherUrl = builder.BuildPlaceLauncherUrl();

        // Assert
        placeLauncherUrl.Should().Contain("request=RequestPrivateGame");
        placeLauncherUrl.Should().Contain("placeId=1818");
        placeLauncherUrl.Should().Contain("linkCode=vip-invite-code-12345");
    }
}
