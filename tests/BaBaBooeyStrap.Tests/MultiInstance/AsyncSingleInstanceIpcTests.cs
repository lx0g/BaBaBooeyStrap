using System.Diagnostics;
using BaBaBooeyStrap.MultiInstance;

namespace BaBaBooeyStrap.Tests.MultiInstance;

public sealed class AsyncSingleInstanceIpcTests
{
    [Fact]
    public async Task PrimarySecondary_ForwardsArgumentsIncludingNoHold_AndDisposesWithoutBlocking()
    {
        string suffix = Guid.NewGuid().ToString("N");
        string mutexName = $@"Local\TestAsyncIpc_{suffix}";
        string pipeName = $"TestAsyncIpcPipe_{suffix}";

        await using var primary = new AsyncSingleInstanceIpc(mutexName, pipeName);
        primary.TryAcquirePrimary().Should().BeTrue();
        primary.IsPrimaryInstance.Should().BeTrue();

        var receivedTcs = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        primary.ArgumentsReceived += (_, args) => receivedTcs.TrySetResult(args);
        primary.StartPipeServer();

        await using var secondary = new AsyncSingleInstanceIpc(mutexName, pipeName);
        // Win32 Mutex is reentrant on the owning thread; simulate a second process on a dedicated OS thread
        bool secondaryAcquired = true;
        var secondaryThread = new Thread(() => secondaryAcquired = secondary.TryAcquirePrimary())
        {
            IsBackground = true
        };
        secondaryThread.Start();
        secondaryThread.Join(TimeSpan.FromSeconds(5)).Should().BeTrue();
        secondaryAcquired.Should().BeFalse();
        secondary.IsPrimaryInstance.Should().BeFalse();

        string[] outgoing = ["-nohold", "-account", "MainUser", "-placeid", "1818"];
        bool sent = await secondary.SendArgumentsToPrimaryAsync(outgoing, TimeSpan.FromSeconds(2));
        sent.Should().BeTrue();

        string[] received = await receivedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        received.Should().Equal(outgoing);
        AsyncSingleInstanceIpc.ShouldSuppressMutexHold(received).Should().BeTrue();
        AsyncSingleInstanceIpc.ShouldSuppressMutexHold(["-placeid", "1818"]).Should().BeFalse();

        var sw = Stopwatch.StartNew();
        await primary.DisposeAsync();
        sw.Stop();
        sw.ElapsedMilliseconds.Should().BeLessThan(1000);
    }

    [Fact]
    public async Task SendArgumentsToPrimaryAsync_RejectsOversizedPayload()
    {
        string suffix = Guid.NewGuid().ToString("N");
        await using var ipc = new AsyncSingleInstanceIpc($@"Local\TestOversize_{suffix}", $"TestOversizePipe_{suffix}");

        string[] huge = Enumerable.Repeat(new string('x', 8000), 12).ToArray();
        bool sent = await ipc.SendArgumentsToPrimaryAsync(huge, TimeSpan.FromSeconds(1));
        sent.Should().BeFalse();
    }

    [Fact]
    public async Task ArgumentsReceived_IsolatesThrowingSubscriberFromSubsequentSubscribers()
    {
        string suffix = Guid.NewGuid().ToString("N");
        string mutexName = $@"Local\TestIpcIso_{suffix}";
        string pipeName = $"TestIpcIsoPipe_{suffix}";

        await using var primary = new AsyncSingleInstanceIpc(mutexName, pipeName);
        primary.TryAcquirePrimary().Should().BeTrue();

        int throwingCalls = 0;
        var secondSubscriberReceived = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        primary.ArgumentsReceived += (_, _) =>
        {
            Interlocked.Increment(ref throwingCalls);
            throw new InvalidOperationException("Simulated subscriber failure");
        };
        primary.ArgumentsReceived += (_, args) => secondSubscriberReceived.TrySetResult(args);
        primary.StartPipeServer();

        await using var secondary = new AsyncSingleInstanceIpc(mutexName, pipeName);
        bool sent = await secondary.SendArgumentsToPrimaryAsync(["-account", "IsolatedUser"], TimeSpan.FromSeconds(2));
        sent.Should().BeTrue();

        string[] received = await secondSubscriberReceived.Task.WaitAsync(TimeSpan.FromSeconds(2));
        received.Should().Equal("-account", "IsolatedUser");
        throwingCalls.Should().Be(1);
    }
}
