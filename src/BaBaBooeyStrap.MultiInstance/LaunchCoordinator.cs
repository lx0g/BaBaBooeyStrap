using BaBaBooeyStrap.Core.Launch;
using BaBaBooeyStrap.MultiInstance.Abstractions;

namespace BaBaBooeyStrap.MultiInstance;

/// <summary>
/// Unified async launch coordinator serializing UI, Tray, and CLI launches through a single <see cref="SemaphoreSlim"/>,
/// normalizing <c>-nohold</c> requests, and integrating optional launch-gate and signal-driven readiness barriers.
/// </summary>
public sealed class LaunchCoordinator : ILaunchCoordinator, IDisposable, IAsyncDisposable
{
    private readonly Func<LaunchRequest, CancellationToken, Task<LaunchExecutionResult>>? _defaultExecute;
    private readonly IMultiInstanceController? _multiInstanceController;
    private readonly ILaunchGate? _launchGate;
    private readonly IProcessSupervisor? _processSupervisor;
    private readonly ILaunchReadinessBarrier? _readinessBarrier;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();

    private int _pendingCount;
    private volatile bool _isLaunchInProgress;
    private int _disposed;
    private int _resourcesDisposed;

    public LaunchCoordinator(Func<LaunchRequest, CancellationToken, Task<LaunchExecutionResult>> execute)
    {
        _defaultExecute = execute ?? throw new ArgumentNullException(nameof(execute));
    }

    public LaunchCoordinator(
        Func<LaunchRequest, CancellationToken, Task<LaunchExecutionResult>>? execute,
        IMultiInstanceController? multiInstanceController,
        ILaunchGate? launchGate = null,
        IProcessSupervisor? processSupervisor = null,
        ILaunchReadinessBarrier? readinessBarrier = null)
    {
        _defaultExecute = execute;
        _multiInstanceController = multiInstanceController;
        _launchGate = launchGate;
        _processSupervisor = processSupervisor;
        _readinessBarrier = readinessBarrier;
    }

    /// <summary>
    /// Gets whether a launch operation currently owns the serialization gate.
    /// </summary>
    public bool IsLaunchInProgress => _isLaunchInProgress;

    /// <summary>
    /// Gets the number of launches currently waiting for or executing inside the gate.
    /// </summary>
    public int PendingLaunchCount => Volatile.Read(ref _pendingCount);

    /// <summary>
    /// Gets the configured signal-driven readiness barrier, if any.
    /// </summary>
    public ILaunchReadinessBarrier? ReadinessBarrier => _readinessBarrier;

    public Task<LaunchExecutionResult> LaunchAsync(LaunchRequest request, CancellationToken ct = default)
    {
        if (_defaultExecute == null)
        {
            throw new InvalidOperationException("No default launch execution delegate was configured on this LaunchCoordinator.");
        }

        return LaunchAsync(request, _defaultExecute, ct);
    }

    public async Task<LaunchExecutionResult> LaunchAsync(
        LaunchRequest request,
        Func<LaunchRequest, CancellationToken, Task<LaunchExecutionResult>> operation,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(operation);
        ct.ThrowIfCancellationRequested();

        Interlocked.Increment(ref _pendingCount);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                throw new ObjectDisposedException(nameof(LaunchCoordinator));
            }

            CancellationTokenSource linkedCts;
            try
            {
                linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token);
            }
            catch (ObjectDisposedException)
            {
                throw new ObjectDisposedException(nameof(LaunchCoordinator));
            }

            bool queued;
            try
            {
                using (linkedCts)
                {
                    var acquisition = _gate.WaitAsync(linkedCts.Token);
                    queued = !acquisition.IsCompleted;
                    await acquisition.ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (Volatile.Read(ref _disposed) != 0 && !ct.IsCancellationRequested)
            {
                throw new ObjectDisposedException(nameof(LaunchCoordinator));
            }
            catch (ObjectDisposedException)
            {
                throw new ObjectDisposedException(nameof(LaunchCoordinator));
            }

            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                _isLaunchInProgress = true;

                bool noHoldActive = request.LaunchSettings?.NoHoldFlag.Active == true;
                LaunchRequest effectiveRequest = noHoldActive && !request.ForceDisableMultiInstance
                    ? request with { ForceDisableMultiInstance = true }
                    : request;

                if (noHoldActive && _multiInstanceController != null)
                {
                    await _multiInstanceController.ApplyNoHoldAsync(ct).ConfigureAwait(false);
                }

                if (_launchGate != null && !effectiveRequest.ForceDisableMultiInstance)
                {
                    var gateResult = await _launchGate.VerifyLaunchReadinessAsync(
                        multiInstanceEnabled: true,
                        noHoldRequested: noHoldActive,
                        ct).ConfigureAwait(false);

                    if (!gateResult.CanLaunch)
                    {
                        return new LaunchExecutionResult(
                            Success: false,
                            LaunchResult: null,
                            ProcessId: null,
                            ErrorMessage: gateResult.WarningMessage ?? "Launch blocked by multi-instance gate.",
                            WasQueued: queued);
                    }
                }

                var result = await operation(effectiveRequest, ct).ConfigureAwait(false);

                if (result.Success && result.ProcessId is > 0 and int pid)
                {
                    _processSupervisor?.RegisterProcess(pid);
                    _readinessBarrier?.SignalClientReady(pid);
                }

                return result with { WasQueued = queued };
            }
            finally
            {
                _isLaunchInProgress = false;
                try { _gate.Release(); } catch (ObjectDisposedException) { }
            }
        }
        finally
        {
            if (Interlocked.Decrement(ref _pendingCount) == 0 && Volatile.Read(ref _disposed) != 0)
            {
                DisposeOwnedResources();
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try { _disposeCts.Cancel(); } catch (ObjectDisposedException) { }

        if (Volatile.Read(ref _pendingCount) == 0)
        {
            DisposeOwnedResources();
        }

        GC.SuppressFinalize(this);
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    private void DisposeOwnedResources()
    {
        if (Interlocked.Exchange(ref _resourcesDisposed, 1) != 0)
        {
            return;
        }

        try { _disposeCts.Dispose(); } catch (ObjectDisposedException) { }
        try { _gate.Dispose(); } catch (ObjectDisposedException) { }
    }
}
