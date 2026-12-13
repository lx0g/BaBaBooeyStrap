using BaBaBooeyStrap.Integrations.Watcher;
using BaBaBooeyStrap.Tests.Mocks;

namespace BaBaBooeyStrap.Tests.Tier1_FeatureCoverage;

[Trait("Tier", "Tier1")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F16")]
public sealed class Integrations_WatcherTests : IClassFixture<MockRobloxEnvironment>
{
    private readonly MockRobloxEnvironment _env;

    public Integrations_WatcherTests(MockRobloxEnvironment env)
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
    public async Task F16_Watcher_ParseGameJoin_ExtractsPlaceIdJobIdAndServerIp()
    {
        // Arrange
        using var streamWriter = _env.CreateActiveLogStream("test_join.log");
        await using var watcher = new ActivityWatcher(options: FastTestOptions());

        var tcs = new TaskCompletionSource<GameJoinEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.GameJoined += (_, e) => tcs.TrySetResult(e);

        watcher.StartWatching(streamWriter.FilePath);

        // Act
        streamWriter.WriteLine("2026-12-06T12:00:00.000Z,0.000,0,Info [FLog::Output] Log header line");
        streamWriter.WriteLine("2026-12-06T12:00:01.000Z,1.000,0,Info [FLog::Output] ! Joining game 'job-9876-abcd' place 1818 at 128.0.0.1");
        streamWriter.WriteLine("2026-12-06T12:00:02.000Z,2.000,0,Info [FLog::Network] serverId: 128.0.0.1|53640");

        var receivedArgs = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Assert
        receivedArgs.PlaceId.Should().Be("1818");
        receivedArgs.JobId.Should().Be("job-9876-abcd");
        receivedArgs.ServerIp.Should().Be("128.0.0.1");
        receivedArgs.ServerPort.Should().Be(53640);
    }

    [Fact]
    public async Task F16_Watcher_ParseUdmuxAddress_ExtractsUdmuxIpAndPort()
    {
        // Arrange
        using var streamWriter = _env.CreateActiveLogStream("test_udmux.log");
        await using var watcher = new ActivityWatcher(options: FastTestOptions());

        var tcs = new TaskCompletionSource<GameJoinEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.GameJoined += (_, e) => tcs.TrySetResult(e);

        watcher.StartWatching(streamWriter.FilePath);

        // Act: Emit join, UDMUX override, and serverId confirmation
        streamWriter.WriteLine("! Joining game 'job-udmux-test' place 2020 at 10.0.0.1");
        streamWriter.WriteLine("UDMUX Address = 128.116.10.5, Port = 53640 | RCC Server Address = 10.0.0.1, Port = 53640");
        streamWriter.WriteLine("serverId: 128.116.10.5|53640");

        var res = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Assert
        res.IsUdmux.Should().BeTrue();
        res.ServerIp.Should().Be("128.116.10.5");
        res.ServerPort.Should().Be(53640);
    }

    [Fact]
    public async Task F16_Watcher_BloxstrapRpcCommand_ParsesRpcPayload()
    {
        // Arrange
        using var streamWriter = _env.CreateActiveLogStream("test_rpc.log");
        await using var watcher = new ActivityWatcher(options: FastTestOptions());

        var tcs = new TaskCompletionSource<BloxstrapRpcEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.BloxstrapRpcReceived += (_, args) => tcs.TrySetResult(args);

        watcher.StartWatching(streamWriter.FilePath);

        // Act
        streamWriter.WriteLine("[FLog::Output] [BloxstrapRPC] {\"command\":\"SetDetails\",\"data\":{\"details\":\"In Lobby\"}}");

        var rpc = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Assert
        rpc.Command.Should().Be("SetDetails");
        rpc.RawJson.Should().Contain("\"command\":\"SetDetails\"");
        rpc.RawJson.Should().Contain("\"details\":\"In Lobby\"");
    }

    [Fact]
    public async Task F16_Watcher_NonBlockingStreaming_ReadsLinesAppendedInRealTime()
    {
        // Arrange
        using var streamWriter = _env.CreateActiveLogStream("test_realtime.log");
        await using var watcher = new ActivityWatcher(options: FastTestOptions());

        var allThreeJoined = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int joinEventsCount = 0;
        watcher.GameJoined += (_, _) =>
        {
            if (Interlocked.Increment(ref joinEventsCount) == 3)
            {
                allThreeJoined.TrySetResult();
            }
        };

        watcher.StartWatching(streamWriter.FilePath);

        // Act: Stream 3 distinct join events sequentially
        for (int i = 0; i < 3; i++)
        {
            streamWriter.WriteLine($"! Joining game 'job-{i}' place {1000 + i} at 192.168.1.{i}");
            streamWriter.WriteLine($"serverId: 192.168.1.{i}|{50000 + i}");
        }

        await allThreeJoined.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Assert
        Volatile.Read(ref joinEventsCount).Should().Be(3);
    }

    [Fact]
    public async Task F16_Watcher_StopWatching_CleansUpFileWatcherAndBackgroundTasks()
    {
        // Arrange
        using var streamWriter = _env.CreateActiveLogStream("test_stop.log");
        await using var watcher = new ActivityWatcher(options: FastTestOptions());
        watcher.StartWatching(streamWriter.FilePath);
        watcher.IsWatching.Should().BeTrue();

        // Act
        await watcher.StopWatchingAsync();
        watcher.IsWatching.Should().BeFalse();

        // Write line after stopping
        int joinEvents = 0;
        watcher.GameJoined += (_, _) => Interlocked.Increment(ref joinEvents);
        streamWriter.WriteLine("! Joining game 'job-after-stop' place 9999 at 1.1.1.1");
        streamWriter.WriteLine("serverId: 1.1.1.1|51000");
        await Task.Delay(80);

        // Assert
        Volatile.Read(ref joinEvents).Should().Be(0);
    }
}
