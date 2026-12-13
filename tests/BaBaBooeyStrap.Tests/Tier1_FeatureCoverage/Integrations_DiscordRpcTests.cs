using BaBaBooeyStrap.Integrations.Discord;
using BaBaBooeyStrap.Tests.Mocks;

namespace BaBaBooeyStrap.Tests.Tier1_FeatureCoverage;

[Trait("Tier", "Tier1")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F17")]
public sealed class Integrations_DiscordRpcTests
{
    [Fact]
    public async Task F17_DiscordRpc_ConnectAndHandshake_SendsValidOpcode0Payload()
    {
        // Arrange
        string pipeName = $"test-discord-handshake-{Guid.NewGuid():N}";
        using var server = new MockDiscordIpcServer(pipeName);
        server.Start();

        await using var client = new DiscordRpcService(new DiscordRpcOptions
        {
            PipeNameOverride = pipeName,
            AutoReconnect = false,
            ResolveGameTitlesViaApi = false
        });

        // Act
        bool connected = await client.ConnectAsync();

        // Assert
        connected.Should().BeTrue();
        client.IsConnected.Should().BeTrue();
        bool gotHandshake = await server.WaitForFrameAsync(
            f => f.Opcode == 0 && f.Json.Contains(DiscordRpcOptions.DefaultClientId),
            TimeSpan.FromSeconds(2));
        gotHandshake.Should().BeTrue();
    }

    [Fact]
    public async Task F17_DiscordRpc_UpdatePresence_SendsSetActivityWithGameDetails()
    {
        // Arrange
        string pipeName = $"test-discord-activity-{Guid.NewGuid():N}";
        using var server = new MockDiscordIpcServer(pipeName);
        server.Start();

        await using var client = new DiscordRpcService(new DiscordRpcOptions
        {
            PipeNameOverride = pipeName,
            UpdateThrottle = TimeSpan.Zero,
            AutoReconnect = false,
            ResolveGameTitlesViaApi = false
        });
        (await client.ConnectAsync()).Should().BeTrue();

        // Act
        await client.UpdatePresenceAsync(new DiscordActivity(
            Details: "Playing Blox Fruits",
            State: "Level 2500",
            LargeImageKey: null,
            LargeImageText: null,
            SmallImageKey: null,
            SmallImageText: null,
            StartTimestamps: null,
            JoinSecret: null,
            DeepLinkUrl: null));

        // Assert
        bool received = await server.WaitForMessageAsync(
            m => m.Contains("SET_ACTIVITY") && m.Contains("Playing Blox Fruits") && m.Contains("Level 2500"),
            TimeSpan.FromSeconds(3));
        received.Should().BeTrue();
    }

    [Fact]
    public async Task F17_DiscordRpc_JoinButton_IncludesPlaceLaunchUri()
    {
        // Arrange
        string pipeName = $"test-discord-button-{Guid.NewGuid():N}";
        using var server = new MockDiscordIpcServer(pipeName);
        server.Start();

        await using var client = new DiscordRpcService(new DiscordRpcOptions
        {
            PipeNameOverride = pipeName,
            UpdateThrottle = TimeSpan.Zero,
            HideButtons = false,
            AutoReconnect = false,
            ResolveGameTitlesViaApi = false
        });
        (await client.ConnectAsync()).Should().BeTrue();

        // Act
        await client.UpdatePresenceForPlaceAsync(placeId: 1818, jobId: "job-btn-1", serverDetails: "Playing");

        // Assert
        bool received = await server.WaitForMessageAsync(
            m => m.Contains("Join server") && m.Contains("roblox://experiences/start?placeId=1818&gameInstanceId=job-btn-1"),
            TimeSpan.FromSeconds(3));
        received.Should().BeTrue();
    }

    [Fact]
    public async Task F17_DiscordRpc_HideButtons_OmitsButtonsArray()
    {
        // Arrange
        string pipeName = $"test-discord-nobutton-{Guid.NewGuid():N}";
        using var server = new MockDiscordIpcServer(pipeName);
        server.Start();

        await using var client = new DiscordRpcService(new DiscordRpcOptions
        {
            PipeNameOverride = pipeName,
            UpdateThrottle = TimeSpan.Zero,
            HideButtons = true,
            AutoReconnect = false,
            ResolveGameTitlesViaApi = false
        });
        (await client.ConnectAsync()).Should().BeTrue();

        // Act
        await client.UpdatePresenceForPlaceAsync(placeId: 1818, serverDetails: "Grinding");

        // Assert
        bool received = await server.WaitForMessageAsync(m => m.Contains("Grinding"), TimeSpan.FromSeconds(3));
        received.Should().BeTrue();
        server.ReceivedMessages.Any(m => m.Contains("\"buttons\":")).Should().BeFalse();
    }

    [Fact]
    public async Task F17_DiscordRpc_ClearPresence_SendsEmptyActivityOnGameExit()
    {
        // Arrange
        string pipeName = $"test-discord-clear-{Guid.NewGuid():N}";
        using var server = new MockDiscordIpcServer(pipeName);
        server.Start();

        await using var client = new DiscordRpcService(new DiscordRpcOptions
        {
            PipeNameOverride = pipeName,
            UpdateThrottle = TimeSpan.Zero,
            AutoReconnect = false,
            ResolveGameTitlesViaApi = false
        });
        (await client.ConnectAsync()).Should().BeTrue();

        // Act
        await client.ClearPresenceAsync();

        // Assert
        bool received = await server.WaitForMessageAsync(m => m.Contains("\"activity\":null"), TimeSpan.FromSeconds(3));
        received.Should().BeTrue();
    }
}
