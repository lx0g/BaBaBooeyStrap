using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Integrations.Discord;
using BaBaBooeyStrap.Integrations.Matchmaking;
using BaBaBooeyStrap.Integrations.Watcher;
using BaBaBooeyStrap.Integrations.Window;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier3_CrossFeatureCombinations;

[Trait("Tier", "Tier3")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F12")]
public sealed class ActivityWatcher_With_DiscordRpcTests : IClassFixture<MockRobloxEnvironment>
{
    private readonly MockRobloxEnvironment _env;

    public ActivityWatcher_With_DiscordRpcTests(MockRobloxEnvironment env)
    {
        _env = env;
    }

    private static ActivityWatcherOptions FastTestOptions() => new()
    {
        PollInterval = TimeSpan.FromMilliseconds(15),
        RpcRateLimit = TimeSpan.Zero,
        DirectoryScanWindow = TimeSpan.FromSeconds(15)
    };

    [Fact]
    public async Task T3_ActivityWatcher_DiscordRpc_GameJoinLog_DispatchesPresenceWithPlaceDetails()
    {
        string pipeName = $"test-ipc-{Guid.NewGuid():N}";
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

        using var logStream = _env.CreateActiveLogStream($"t3_join_{Guid.NewGuid():N}.log");
        await using var watcher = new ActivityWatcher(options: FastTestOptions());

        var joinTcs = new TaskCompletionSource<GameJoinEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.GameJoined += (_, e) => joinTcs.TrySetResult(e);

        watcher.StartWatching(logStream.FilePath);

        logStream.WriteLine("2026-12-06T12:00:00.000Z,0.000,0,Info [FLog::Output] Log started");
        logStream.WriteLine("2026-12-06T12:00:01.000Z,1.000,0,Info [FLog::Output] ! Joining game 'job-join-999' place 1818 at 128.116.1.1");
        logStream.WriteLine("2026-12-06T12:00:02.000Z,2.000,0,Info [FLog::Network] serverId: 128.116.1.1|53640");

        var joined = await joinTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await client.UpdatePresenceForPlaceAsync(long.Parse(joined.PlaceId), joined.JobId);

        bool received = await server.WaitForMessageAsync(
            msg => msg.Contains("SET_ACTIVITY") && msg.Contains("1818"),
            TimeSpan.FromSeconds(3));

        received.Should().BeTrue();
    }

    [Fact]
    public async Task T3_ActivityWatcher_DiscordRpc_GameLeaveLog_ClearsPresencePromptly()
    {
        string pipeName = $"test-ipc-{Guid.NewGuid():N}";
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

        using var logStream = _env.CreateActiveLogStream($"t3_leave_{Guid.NewGuid():N}.log");
        await using var watcher = new ActivityWatcher(options: FastTestOptions());

        var joinTcs = new TaskCompletionSource<GameJoinEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var leaveTcs = new TaskCompletionSource<GameLeaveEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.GameJoined += (_, e) => joinTcs.TrySetResult(e);
        watcher.GameLeft += (_, e) => leaveTcs.TrySetResult(e);

        watcher.StartWatching(logStream.FilePath);

        logStream.WriteLine("2026-12-06T12:00:00.000Z,0.000,0,Info [FLog::Output] ! Joining game 'job-leave-1' place 1818 at 128.116.1.1");
        logStream.WriteLine("2026-12-06T12:00:01.000Z,1.000,0,Info [FLog::Network] serverId: 128.116.1.1|53640");
        await joinTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));

        await client.UpdatePresenceForPlaceAsync(1818, "job-leave-1");

        logStream.WriteLine("2026-12-06T12:00:05.000Z,5.000,0,Info [FLog::Network] Time to disconnect replication data: 0.012");
        await leaveTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await client.ClearPresenceAsync();

        bool receivedClear = await server.WaitForMessageAsync(
            msg => msg.Contains("SET_ACTIVITY") && msg.Contains("\"activity\":null"),
            TimeSpan.FromSeconds(3));

        receivedClear.Should().BeTrue();
    }

    [Fact]
    public async Task T3_ActivityWatcher_DiscordRpc_BloxstrapRpcCommand_UpdatesPresenceCustomData()
    {
        string pipeName = $"test-ipc-{Guid.NewGuid():N}";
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

        using var logStream = _env.CreateActiveLogStream($"t3_rpc_{Guid.NewGuid():N}.log");
        await using var watcher = new ActivityWatcher(options: FastTestOptions());

        var rpcTcs = new TaskCompletionSource<BloxstrapRpcEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.BloxstrapRpcReceived += (_, args) => rpcTcs.TrySetResult(args);

        watcher.StartWatching(logStream.FilePath);

        logStream.WriteLine("[FLog::Output] [BloxstrapRPC] {\"command\":\"SetRichPresence\",\"data\":{\"details\":\"Speedrunning World 1\",\"state\":\"Level 5\"}}");

        var rpc = await rpcTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        using var doc = JsonDocument.Parse(rpc.RawJson);
        var dataElem = doc.RootElement.GetProperty("data");
        await client.UpdatePresenceAsync(new DiscordActivity(
            dataElem.GetProperty("details").GetString()!,
            dataElem.GetProperty("state").GetString()!,
            null, null, null, null, null, null, null));

        bool received = await server.WaitForMessageAsync(
            msg => msg.Contains("Speedrunning World 1") && msg.Contains("Level 5"),
            TimeSpan.FromSeconds(3));

        received.Should().BeTrue();
    }

    [Fact]
    public async Task T3_ActivityWatcher_RoValra_ServerIpLocation_EnrichesPresenceWithCountryFlag()
    {
        var httpHandler = new MockHttpMessageHandler();
        httpHandler.WhenGet("ipinfo.io/128.116.1.1/json")
            .RespondWithJson(new { ip = "128.116.1.1", country = "US", city = "Ashburn", region = "Virginia", loc = "39.0438,-77.4874" });

        using var httpClient = httpHandler.ToHttpClient();
        using var rovalra = new RoValraService(httpClient);

        string pipeName = $"test-ipc-{Guid.NewGuid():N}";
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

        using var logStream = _env.CreateActiveLogStream($"t3_rovalra_{Guid.NewGuid():N}.log");
        await using var watcher = new ActivityWatcher(options: FastTestOptions());

        var joinTcs = new TaskCompletionSource<GameJoinEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.GameJoined += (_, e) => joinTcs.TrySetResult(e);

        watcher.StartWatching(logStream.FilePath);

        logStream.WriteLine("2026-12-06T12:00:00.000Z,0.000,0,Info [FLog::Output] ! Joining game 'job-geo-77' place 4433 at 128.116.1.1");
        logStream.WriteLine("2026-12-06T12:00:01.000Z,1.000,0,Info [FLog::Network] serverId: 128.116.1.1|53640");

        var joined = await joinTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var geo = await rovalra.ResolveServerLocationAsync(joined.ServerIp);
        geo.Should().NotBeNull();
        string badge = RoValraService.FormatLocationBadge(geo!);
        await client.UpdatePresenceAsync(new DiscordActivity("Playing Experience", badge, null, null, null, null, null, null, null));

        bool receivedBadge = await server.WaitForMessageAsync(
            msg => msg.Contains("SET_ACTIVITY") && msg.Contains("Ashburn"),
            TimeSpan.FromSeconds(3));
        receivedBadge.Should().BeTrue();
    }

    [Fact]
    public async Task T3_ActivityWatcher_WindowHooks_GameJoin_AppliesCustomTitleAndIcon()
    {
        await StaWpfRunner.RunAsync(async () =>
        {
            using var testWindow = new E2eNativeTestWindow("InitialTitle", visible: true);
            using var winService = new WindowManipulationService(new Win32WindowInterop());
            using var logStream = _env.CreateActiveLogStream($"t3_window_{Guid.NewGuid():N}.log");
            await using var watcher = new ActivityWatcher(options: FastTestOptions());

            var joinTcs = new TaskCompletionSource<GameJoinEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher.GameJoined += (_, e) => joinTcs.TrySetResult(e);

            watcher.StartWatching(logStream.FilePath);
            logStream.WriteLine("2026-12-06T12:00:01.000Z,1.000,0,Info [FLog::Output] ! Joining game 'job-win-hook' place 998877 at 128.116.1.1");
            logStream.WriteLine("2026-12-06T12:00:02.000Z,2.000,0,Info [FLog::Network] serverId: 128.116.1.1|53640");

            var joinedArgs = await joinTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));

            bool titleApplied = winService.SetCustomTitle(
                testWindow.Hwnd,
                "BaBaBooeyStrap - Game {PlaceId}",
                new Dictionary<string, string> { ["PlaceId"] = joinedArgs.PlaceId });
            bool fullscreenApplied = winService.SetBorderlessFullscreen(testWindow.Hwnd, true, 0, 0, 1920, 1080);

            titleApplied.Should().BeTrue();
            fullscreenApplied.Should().BeTrue();
            testWindow.GetTitle().Should().Be("BaBaBooeyStrap - Game 998877");
            testWindow.GetWindowRect().Width.Should().Be(1920);
            testWindow.GetWindowRect().Height.Should().Be(1080);
        });
    }
}
