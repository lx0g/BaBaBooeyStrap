using System.Diagnostics;
using BaBaBooeyStrap.Core.Launch;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.MultiInstance;
using BaBaBooeyStrap.MultiInstance.Abstractions;
using BaBaBooeyStrap.Tests.Mocks;

namespace BaBaBooeyStrap.Tests.MultiInstance;

public sealed class LaunchCoordinatorTests
{
    [Fact]
    public async Task LaunchAsync_ConcurrentCallers_SerializesStrictlyAndSetsWasQueued()
    {
        int active = 0;
        int maxActive = 0;
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var coordinator = new LaunchCoordinator(async (req, ct) =>
        {
            int nowActive = Interlocked.Increment(ref active);
            int prevMax;
            do
            {
                prevMax = Volatile.Read(ref maxActive);
                if (nowActive <= prevMax) break;
            } while (Interlocked.CompareExchange(ref maxActive, nowActive, prevMax) != prevMax);

            try
            {
                if (req.RawTargetInput == "first")
                {
                    firstEntered.TrySetResult();
                    await releaseFirst.Task.WaitAsync(ct);
                }

                return new LaunchExecutionResult(true, null, req.RawTargetInput?.Length ?? 1, null);
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        });

        var firstTask = coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "first"));
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        coordinator.IsLaunchInProgress.Should().BeTrue();

        var secondTask = coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "second"));
        var thirdTask = coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "third"));

        coordinator.PendingLaunchCount.Should().Be(3);

        releaseFirst.SetResult();

        var r1 = await firstTask;
        var r2 = await secondTask;
        var r3 = await thirdTask;

        maxActive.Should().Be(1);
        r1.WasQueued.Should().BeFalse();
        r2.WasQueued.Should().BeTrue();
        r3.WasQueued.Should().BeTrue();
        coordinator.IsLaunchInProgress.Should().BeFalse();
        coordinator.PendingLaunchCount.Should().Be(0);
    }

    [Fact]
    public async Task LaunchAsync_CancelledWhileWaitingOrOperationThrows_ReleasesGateCleanly()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int executed = 0;

        await using var coordinator = new LaunchCoordinator(async (req, ct) =>
        {
            Interlocked.Increment(ref executed);
            if (req.RawTargetInput == "hold")
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(ct);
            }
            else if (req.RawTargetInput == "boom")
            {
                throw new InvalidOperationException("simulated failure");
            }

            return new LaunchExecutionResult(true, null, 100, null);
        });

        var first = coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "hold"));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        using var cts = new CancellationTokenSource();
        var cancelledWaiter = coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "cancelled"), cts.Token);
        cts.Cancel();

        await FluentActions.Awaiting(() => cancelledWaiter).Should().ThrowAsync<OperationCanceledException>();
        release.SetResult();
        await first;

        await FluentActions.Awaiting(() =>
            coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "boom")))
            .Should().ThrowAsync<InvalidOperationException>();

        var recovery = await coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "ok"));
        recovery.Success.Should().BeTrue();
        recovery.WasQueued.Should().BeFalse();
        executed.Should().Be(3);
    }

    [Fact]
    public async Task LaunchAsync_WithNoHoldFlag_NormalizesForceDisableMultiInstanceAndDisablesMutex()
    {
        using var helper = new ParameterizedMutexTestHelper("NoHoldCoordinator");
        await using var controller = new WindowsMultiInstanceController(helper.MutexName, helper.EventName);
        var enabledStatus = await controller.EnableAsync();
        enabledStatus.OwnsMutex.Should().BeTrue();

        var gate = new LaunchGate(controller);
        LaunchRequest? observedRequest = null;

        await using var coordinator = new LaunchCoordinator(
            execute: null,
            multiInstanceController: controller,
            launchGate: gate);

        var settings = new LaunchSettings(["-nohold"]);
        settings.NoHoldFlag.Active.Should().BeTrue();

        var result = await coordinator.LaunchAsync(
            new LaunchRequest(LaunchSettings: settings, ForceDisableMultiInstance: false),
            (effective, _) =>
            {
                observedRequest = effective;
                return Task.FromResult(new LaunchExecutionResult(true, null, 4321, null));
            });

        result.Success.Should().BeTrue();
        observedRequest.Should().NotBeNull();
        observedRequest!.ForceDisableMultiInstance.Should().BeTrue();
        controller.GetStatus().Enabled.Should().BeFalse();
        controller.GetStatus().OwnsMutex.Should().BeFalse();
    }

    [Fact]
    public async Task LaunchReadinessBarrier_ResolvesImmediatelyOnSignalWithoutBlindDelay()
    {
        var supervisor = new ProcessSupervisor();
        var barrier = new LaunchReadinessBarrier(supervisor);

        var sw = Stopwatch.StartNew();
        var waitTask = barrier.WaitForClientReadyAsync(
            pid: 9876,
            options: new ClientReadinessOptions(Timeout: TimeSpan.FromSeconds(10)));

        barrier.SignalClientReady(9876);
        var result = await waitTask;
        sw.Stop();

        result.Ready.Should().BeTrue();
        result.TimedOut.Should().BeFalse();
        sw.ElapsedMilliseconds.Should().BeLessThan(250);
    }

    [Fact]
    public async Task LaunchReadinessBarrier_TimesOutCleanlyWhenUnsignaledAndProbeUnready()
    {
        var supervisor = new ProcessSupervisor(clientWindowProbe: () => Array.Empty<ClientWindowInfo>());
        var barrier = new LaunchReadinessBarrier(supervisor);

        var result = await barrier.WaitForClientReadyAsync(
            pid: 5555,
            options: new ClientReadinessOptions(Timeout: TimeSpan.FromMilliseconds(90), PollInterval: TimeSpan.FromMilliseconds(20)));

        result.Ready.Should().BeFalse();
        result.TimedOut.Should().BeTrue();
    }

    [Fact]
    public async Task Dispose_WakesQueuedWaitersPromptlyWithObjectDisposedException_AndPreservesCallerCancellation()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var coordinator = new LaunchCoordinator(async (_, _) =>
        {
            entered.TrySetResult();
            await release.Task;
            return new LaunchExecutionResult(true, null, 111, null);
        });

        var inFlight = coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "in-flight"));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var queuedWaiter = coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "queued"), CancellationToken.None);

        using var callerCts = new CancellationTokenSource();
        var cancelledWaiter = coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "caller-cancelled"), callerCts.Token);
        callerCts.Cancel();
        await FluentActions.Awaiting(() => cancelledWaiter.WaitAsync(TimeSpan.FromSeconds(1)))
            .Should().ThrowAsync<OperationCanceledException>();

        coordinator.Dispose();

        await FluentActions.Awaiting(() => queuedWaiter.WaitAsync(TimeSpan.FromSeconds(1)))
            .Should().ThrowAsync<ObjectDisposedException>();

        release.SetResult();
        var inFlightResult = await inFlight.WaitAsync(TimeSpan.FromSeconds(2));
        inFlightResult.Success.Should().BeTrue();

        await FluentActions.Awaiting(() => coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "after-dispose")))
            .Should().ThrowAsync<ObjectDisposedException>();
    }

    [Fact]
    public async Task DisposeAndDisposeAsync_ConcurrentCallsWithMultipleQueuedWaitersAndPreCanceledCaller_WakeAllAndAreIdempotent()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var coordinator = new LaunchCoordinator(async (_, _) =>
        {
            entered.TrySetResult();
            await release.Task;
            return new LaunchExecutionResult(true, null, 222, null);
        });

        using var preCanceledCts = new CancellationTokenSource();
        preCanceledCts.Cancel();
        await FluentActions.Awaiting(() =>
            coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "pre-canceled"), preCanceledCts.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        var inFlight = coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "in-flight"));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        using var activeCallerCts = new CancellationTokenSource();
        var queuedNone1 = coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "queued-none-1"), CancellationToken.None);
        var queuedNone2 = coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "queued-none-2"), CancellationToken.None);
        var queuedActiveToken = coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "queued-active-ct"), activeCallerCts.Token);

        coordinator.PendingLaunchCount.Should().Be(4);

        await Task.WhenAll(
            Task.Run(() => coordinator.Dispose()),
            Task.Run(() => coordinator.Dispose()),
            Task.Run(async () => await coordinator.DisposeAsync()));

        await FluentActions.Awaiting(() => queuedNone1.WaitAsync(TimeSpan.FromSeconds(2)))
            .Should().ThrowAsync<ObjectDisposedException>();
        await FluentActions.Awaiting(() => queuedNone2.WaitAsync(TimeSpan.FromSeconds(2)))
            .Should().ThrowAsync<ObjectDisposedException>();
        await FluentActions.Awaiting(() => queuedActiveToken.WaitAsync(TimeSpan.FromSeconds(2)))
            .Should().ThrowAsync<ObjectDisposedException>();

        release.SetResult();
        var inFlightResult = await inFlight.WaitAsync(TimeSpan.FromSeconds(2));
        inFlightResult.Success.Should().BeTrue();
        coordinator.PendingLaunchCount.Should().Be(0);

        await FluentActions.Awaiting(() => coordinator.LaunchAsync(new LaunchRequest(RawTargetInput: "after-dispose")))
            .Should().ThrowAsync<ObjectDisposedException>();
    }

    [Fact]
    public async Task LaunchReadinessBarrier_EarlyNonReadyProbe_WaitsForSignalClientReady()
    {
        var probe = new StubClientReadinessProbe(async (_, _, ct) =>
        {
            await Task.Delay(10, ct);
            return new ClientReadinessResult(false, nint.Zero, false, TimeSpan.FromMilliseconds(10), TimedOut: false);
        });
        var barrier = new LaunchReadinessBarrier(probe);

        var waitTask = barrier.WaitForClientReadyAsync(
            pid: 7101,
            options: new ClientReadinessOptions(Timeout: TimeSpan.FromSeconds(1)));

        await Task.Delay(60);
        barrier.SignalClientReady(7101);

        var result = await waitTask.WaitAsync(TimeSpan.FromSeconds(2));
        result.Ready.Should().BeTrue();
        result.TimedOut.Should().BeFalse();
    }

    [Fact]
    public async Task LaunchReadinessBarrier_EarlyNonReadyProbe_TimesOutWhenSignalNeverArrives()
    {
        var probe = new StubClientReadinessProbe((_, _, _) =>
            Task.FromResult(new ClientReadinessResult(false, nint.Zero, false, TimeSpan.Zero, TimedOut: false)));
        var barrier = new LaunchReadinessBarrier(probe);

        var result = await barrier.WaitForClientReadyAsync(
            pid: 7102,
            options: new ClientReadinessOptions(Timeout: TimeSpan.FromMilliseconds(90)));

        result.Ready.Should().BeFalse();
        result.TimedOut.Should().BeTrue();
        result.Elapsed.Should().BeGreaterOrEqualTo(TimeSpan.FromMilliseconds(70));
    }

    [Fact]
    public async Task LaunchReadinessBarrier_EarlyNonReadyProbe_CancelledToken_PropagatesOperationCanceledException()
    {
        var probe = new StubClientReadinessProbe((_, _, _) =>
            Task.FromResult(new ClientReadinessResult(false, nint.Zero, false, TimeSpan.Zero, TimedOut: false)));
        var barrier = new LaunchReadinessBarrier(probe);
        using var cts = new CancellationTokenSource();

        var waitTask = barrier.WaitForClientReadyAsync(
            pid: 7103,
            options: new ClientReadinessOptions(Timeout: TimeSpan.FromSeconds(5)),
            ct: cts.Token);

        await Task.Delay(25);
        cts.Cancel();

        await FluentActions.Awaiting(() => waitTask.WaitAsync(TimeSpan.FromSeconds(2)))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task LaunchReadinessBarrier_EarlyNonReadyProbe_ResolvesOnSignalLaunchFailed()
    {
        var probe = new StubClientReadinessProbe((_, _, _) =>
            Task.FromResult(new ClientReadinessResult(false, nint.Zero, false, TimeSpan.Zero, TimedOut: false)));
        var barrier = new LaunchReadinessBarrier(probe);

        var sw = Stopwatch.StartNew();
        var waitTask = barrier.WaitForClientReadyAsync(
            pid: 7104,
            options: new ClientReadinessOptions(Timeout: TimeSpan.FromSeconds(2)));

        await Task.Delay(40);
        barrier.SignalLaunchFailed(7104, "crash");

        var result = await waitTask.WaitAsync(TimeSpan.FromSeconds(2));
        sw.Stop();

        result.Ready.Should().BeFalse();
        result.TimedOut.Should().BeFalse();
        sw.Elapsed.Should().BeLessThan(TimeSpan.FromMilliseconds(500));
    }

    private sealed class StubClientReadinessProbe(
        Func<int, ClientReadinessOptions?, CancellationToken, Task<ClientReadinessResult>> handler) : IClientReadinessProbe
    {
        public Task<ClientReadinessResult> WaitForReadyAsync(int pid, ClientReadinessOptions? options = null, CancellationToken ct = default) =>
            handler(pid, options, ct);
    }
}
