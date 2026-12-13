namespace BaBaBooeyStrap.MultiInstance.Abstractions;

/// <summary>
/// Abstraction for managing Roblox multi-instance preemptive singleton mutex and event.
/// </summary>
public interface IMultiInstanceController : IDisposable, IAsyncDisposable
{
    /// <summary>
    /// Enables preemptive mutex holding on a dedicated background STA thread.
    /// </summary>
    MultiInstanceStatus Enable();

    /// <summary>
    /// Disables preemptive mutex holding and releases all handles.
    /// </summary>
    MultiInstanceStatus Disable();

    /// <summary>
    /// Gets the current status of the controller and running Roblox client PIDs.
    /// </summary>
    MultiInstanceStatus GetStatus();

    /// <summary>
    /// Asynchronously enables preemptive mutex holding without blocking the caller thread.
    /// </summary>
    Task<MultiInstanceStatus> EnableAsync(CancellationToken ct = default) => Task.Run(Enable, ct);

    /// <summary>
    /// Asynchronously disables preemptive mutex holding and releases all handles without blocking the caller thread.
    /// </summary>
    Task<MultiInstanceStatus> DisableAsync(CancellationToken ct = default) => Task.Run(Disable, ct);

    /// <summary>
    /// Applies <c>-nohold</c> semantics by ensuring the preemptive singleton mutex is released.
    /// </summary>
    Task<MultiInstanceStatus> ApplyNoHoldAsync(CancellationToken ct = default) => DisableAsync(ct);

    /// <inheritdoc/>
    ValueTask IAsyncDisposable.DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
