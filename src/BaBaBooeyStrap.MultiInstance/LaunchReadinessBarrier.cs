using System.Collections.Concurrent;
using System.Diagnostics;
using BaBaBooeyStrap.MultiInstance.Abstractions;

namespace BaBaBooeyStrap.MultiInstance;

/// <summary>
/// Default <see cref="IClientReadinessProbe"/> backed by <see cref="IProcessSupervisor"/>.
/// </summary>
public sealed class ProcessSupervisorReadinessProbe : IClientReadinessProbe
{
    private readonly IProcessSupervisor _supervisor;

    public ProcessSupervisorReadinessProbe(IProcessSupervisor supervisor)
    {
        _supervisor = supervisor ?? throw new ArgumentNullException(nameof(supervisor));
    }

    public Task<ClientReadinessResult> WaitForReadyAsync(
        int pid,
        ClientReadinessOptions? options = null,
        CancellationToken ct = default) =>
        _supervisor.WaitForClientReadyAsync(pid, options, ct);
}

/// <summary>
/// Event-driven readiness barrier using <see cref="TaskCompletionSource{TResult}"/> and optional <see cref="IClientReadinessProbe"/>
/// so launch coordination never relies on blind fixed settle delays.
/// </summary>
public sealed class LaunchReadinessBarrier : ILaunchReadinessBarrier
{
    private readonly IClientReadinessProbe? _probe;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<ClientReadinessResult>> _signals = new();

    public LaunchReadinessBarrier(IClientReadinessProbe? probe = null)
    {
        _probe = probe;
    }

    public LaunchReadinessBarrier(IProcessSupervisor supervisor)
        : this(new ProcessSupervisorReadinessProbe(supervisor))
    {
    }

    public void SignalClientReady(int pid)
    {
        if (pid <= 0)
        {
            return;
        }

        var tcs = GetOrCreateSignal(pid);
        tcs.TrySetResult(new ClientReadinessResult(
            Ready: true,
            MainWindowHandle: nint.Zero,
            MessagePumpResponsive: true,
            Elapsed: TimeSpan.Zero,
            TimedOut: false));
    }

    public void SignalLaunchFailed(int pid, string? reason = null)
    {
        if (pid <= 0)
        {
            return;
        }

        var tcs = GetOrCreateSignal(pid);
        tcs.TrySetResult(new ClientReadinessResult(
            Ready: false,
            MainWindowHandle: nint.Zero,
            MessagePumpResponsive: false,
            Elapsed: TimeSpan.Zero,
            TimedOut: false));
    }

    public void Reset(int pid)
    {
        _signals.TryRemove(pid, out _);
    }

    public async Task<ClientReadinessResult> WaitForClientReadyAsync(
        int pid,
        ClientReadinessOptions? options = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (pid <= 0)
        {
            return new ClientReadinessResult(false, nint.Zero, false, TimeSpan.Zero, false);
        }

        var tcs = GetOrCreateSignal(pid);
        if (tcs.Task.IsCompleted)
        {
            return await tcs.Task.ConfigureAwait(false);
        }

        var sw = Stopwatch.StartNew();
        TimeSpan timeout = options?.Timeout ?? ProcessSupervisor.DefaultWindowWaitTimeout;
        if (timeout <= TimeSpan.Zero)
        {
            timeout = TimeSpan.FromMilliseconds(1);
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linkedCts.CancelAfter(timeout);

        Task<ClientReadinessResult>? probeTask = _probe?.WaitForReadyAsync(
            pid,
            options is null ? new ClientReadinessOptions(Timeout: timeout) : options with { Timeout = timeout },
            linkedCts.Token);

        try
        {
            if (probeTask == null)
            {
                var result = await tcs.Task.WaitAsync(linkedCts.Token).ConfigureAwait(false);
                return result with { Elapsed = sw.Elapsed };
            }

            Task<ClientReadinessResult> completed = await Task.WhenAny(tcs.Task, probeTask).ConfigureAwait(false);
            if (ReferenceEquals(completed, tcs.Task))
            {
                linkedCts.Cancel();
                try { await probeTask.ConfigureAwait(false); } catch { }
                var signaled = await tcs.Task.ConfigureAwait(false);
                return signaled with { Elapsed = sw.Elapsed };
            }

            var probeResult = await probeTask.ConfigureAwait(false);
            if (probeResult.Ready)
            {
                tcs.TrySetResult(probeResult);
                return probeResult with { Elapsed = sw.Elapsed };
            }

            // If probe returned non-ready before explicit signal, wait for any remaining signal window
            if (tcs.Task.IsCompleted)
            {
                return (await tcs.Task.ConfigureAwait(false)) with { Elapsed = sw.Elapsed };
            }

            var signaledAfterProbe = await tcs.Task.WaitAsync(linkedCts.Token).ConfigureAwait(false);
            return signaledAfterProbe with { Elapsed = sw.Elapsed };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ClientReadinessResult(false, nint.Zero, false, sw.Elapsed, TimedOut: true);
        }
    }

    private TaskCompletionSource<ClientReadinessResult> GetOrCreateSignal(int pid) =>
        _signals.GetOrAdd(pid, static _ => new TaskCompletionSource<ClientReadinessResult>(TaskCreationOptions.RunContinuationsAsynchronously));
}
