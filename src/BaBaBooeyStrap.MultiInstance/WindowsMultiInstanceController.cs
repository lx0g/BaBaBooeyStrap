using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.MultiInstance.Abstractions;

namespace BaBaBooeyStrap.MultiInstance;

/// <summary>
/// Preemptively holds <c>ROBLOX_singletonMutex</c> and <c>ROBLOX_singletonEvent</c> on a dedicated
/// background thread so multiple Roblox client instances can run concurrently without tripping anti-cheat.
/// </summary>
public sealed class WindowsMultiInstanceController : IMultiInstanceController, IDisposable, IAsyncDisposable
{
    public const string DefaultMutexName = "ROBLOX_singletonMutex";
    public const string DefaultEventName = "ROBLOX_singletonEvent";

    private const int MutexPollMs = 100;
    private const int HealIntervalMs = 2000;

    private sealed class WorkerState
    {
        public nint MutexHandle;
        public nint EventHandle;
        public bool ThreadHoldsMutex;
    }

    private readonly string _mutexName;
    private readonly string _eventName;
    private readonly Func<IReadOnlyList<int>>? _processEnumerator;
    private readonly IReadOnlyList<string> _processNames;
    private readonly object _stateLock = new();
    private readonly HashSet<int> _manualTrackedPids = new();

    private Thread? _workerThread;
    private EventWaitHandle? _stopEvent;
    private EventWaitHandle? _initialAttemptDone;
    private TaskCompletionSource<MultiInstanceStatus>? _initialAttemptTcs;
    private TaskCompletionSource? _workerExitTcs;

    internal Thread? WorkerThreadForTest => Volatile.Read(ref _workerThread);

    private volatile bool _enabled;
    private volatile bool _ownsMutex;
    private volatile bool _waitingForMutex;
    private volatile string? _lastError;
    private volatile bool _disposed;

    /// <summary>
    /// Gets the normalized process executable names tracked by this controller.
    /// </summary>
    public IReadOnlyList<string> ProcessNames => _processNames;

    /// <summary>
    /// Initializes a controller using the default Roblox kernel object names.
    /// </summary>
    public WindowsMultiInstanceController()
        : this(DefaultMutexName, DefaultEventName)
    {
    }

    /// <summary>
    /// Initializes a controller with custom kernel object names (primarily for isolated test concurrency)
    /// and an optional process enumerator delegate.
    /// Safe fallback is applied if names are null, empty, or whitespace.
    /// </summary>
    public WindowsMultiInstanceController(string? mutexName, string? eventName = null, Func<IReadOnlyList<int>>? processEnumerator = null)
        : this(mutexName, eventName, processEnumerator, null)
    {
    }

    /// <summary>
    /// Initializes a controller tracking one or more client executable names.
    /// </summary>
    public WindowsMultiInstanceController(IEnumerable<string>? processNames)
        : this(DefaultMutexName, DefaultEventName, null, processNames)
    {
    }

    /// <summary>
    /// Initializes a controller with custom kernel object names, optional process enumerator,
    /// and configurable target executable names.
    /// </summary>
    public WindowsMultiInstanceController(
        string? mutexName,
        string? eventName,
        Func<IReadOnlyList<int>>? processEnumerator,
        IEnumerable<string>? processNames)
    {
        _mutexName = string.IsNullOrWhiteSpace(mutexName) ? DefaultMutexName : mutexName;
        _eventName = string.IsNullOrWhiteSpace(eventName) ? DefaultEventName : eventName;
        _processEnumerator = processEnumerator;
        _processNames = NormalizeProcessNames(processNames);
    }

    private static IReadOnlyList<string> NormalizeProcessNames(IEnumerable<string>? processNames)
    {
        if (processNames == null)
        {
            return ["RobloxPlayerBeta"];
        }

        var normalized = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string raw in processNames)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                throw new ArgumentException("Process name cannot be null, empty, or whitespace.", nameof(processNames));
            }

            string trimmed = Path.GetFileNameWithoutExtension(raw.Trim());
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                throw new ArgumentException($"Invalid process name '{raw}'.", nameof(processNames));
            }

            if (seen.Add(trimmed))
            {
                normalized.Add(trimmed);
            }
        }

        if (normalized.Count == 0)
        {
            throw new ArgumentException("At least one process name must be provided when processNames is non-null.", nameof(processNames));
        }

        return normalized.AsReadOnly();
    }

    /// <summary>
    /// Starts the dedicated background thread and preemptively acquires the mutex and event.
    /// </summary>
    public MultiInstanceStatus Enable()
    {
        EventWaitHandle? initialAttempt = null;
        bool returnCurrentStatusImmediately = false;

        while (true)
        {
            Thread? priorThread = null;

            lock (_stateLock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                if (_enabled && _workerThread is { IsAlive: true })
                {
                    initialAttempt = _initialAttemptDone;
                    if (initialAttempt == null || initialAttempt.WaitOne(0))
                    {
                        returnCurrentStatusImmediately = true;
                    }
                    break;
                }

                if (_workerThread is { IsAlive: true })
                {
                    _stopEvent?.Set();
                    priorThread = _workerThread;
                }
                else
                {
                    StartWorkerLocked(out _, out initialAttempt, out _, out _);
                    break;
                }
            }

            if (priorThread is { IsAlive: true } && Thread.CurrentThread != priorThread)
            {
                priorThread.Join(TimeSpan.FromSeconds(5));
            }
        }

        if (!returnCurrentStatusImmediately && initialAttempt != null)
        {
            try
            {
                initialAttempt.WaitOne(TimeSpan.FromSeconds(2));
            }
            catch (ObjectDisposedException)
            {
                // Concurrent Disable/Dispose tore down the signal; return current status cleanly.
            }
        }

        return GetStatus();
    }

    /// <inheritdoc/>
    public async Task<MultiInstanceStatus> EnableAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        TaskCompletionSource<MultiInstanceStatus>? initialTcs = null;
        bool returnImmediately = false;

        while (true)
        {
            TaskCompletionSource? priorExitTcs = null;
            Thread? priorThread = null;

            lock (_stateLock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                if (_enabled && _workerThread is { IsAlive: true })
                {
                    initialTcs = _initialAttemptTcs;
                    if (initialTcs == null || initialTcs.Task.IsCompleted)
                    {
                        returnImmediately = true;
                    }
                    break;
                }

                if (_workerThread is { IsAlive: true })
                {
                    _stopEvent?.Set();
                    priorExitTcs = _workerExitTcs;
                    priorThread = _workerThread;
                }
                else
                {
                    StartWorkerLocked(out _, out _, out initialTcs, out _);
                    break;
                }
            }

            if (priorExitTcs != null && Thread.CurrentThread != priorThread)
            {
                if (priorExitTcs.Task.IsCompleted)
                {
                    await Task.Delay(1, ct).ConfigureAwait(false);
                }
                else
                {
                    try
                    {
                        await priorExitTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        // Proceed to re-check worker thread state
                    }
                }
            }
            else if (priorThread is { IsAlive: true })
            {
                await Task.Delay(1, ct).ConfigureAwait(false);
            }
        }

        if (!returnImmediately && initialTcs != null)
        {
            try
            {
                await initialTcs.Task.WaitAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Return current status snapshot if initial OS mutex probe timed out
            }
        }

        return GetStatus();
    }

    private void StartWorkerLocked(
        out EventWaitHandle stopEvent,
        out EventWaitHandle initialDone,
        out TaskCompletionSource<MultiInstanceStatus> initialTcs,
        out TaskCompletionSource exitTcs)
    {
        _stopEvent?.Dispose();
        _initialAttemptDone?.Dispose();

        stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset);
        initialDone = new EventWaitHandle(false, EventResetMode.ManualReset);
        initialTcs = new TaskCompletionSource<MultiInstanceStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        exitTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _stopEvent = stopEvent;
        _initialAttemptDone = initialDone;
        _initialAttemptTcs = initialTcs;
        _workerExitTcs = exitTcs;

        _enabled = true;
        _ownsMutex = false;
        _waitingForMutex = false;
        _lastError = null;

        var capturedStop = stopEvent;
        var capturedInitialDone = initialDone;
        var capturedInitialTcs = initialTcs;
        var capturedExitTcs = exitTcs;

        _workerThread = new Thread(() => HoldUntilReleased(capturedStop, capturedInitialDone, capturedInitialTcs, capturedExitTcs))
        {
            Name = "multi-roblox-singleton",
            IsBackground = true
        };
        _workerThread.Start();
    }

    /// <summary>
    /// Stops the background singleton-holding thread and releases all Win32 kernel handles.
    /// </summary>
    public MultiInstanceStatus Disable()
    {
        Thread? threadToJoin;
        EventWaitHandle? stopEvent;

        lock (_stateLock)
        {
            if (!_enabled && _workerThread is null)
            {
                return GetStatus();
            }

            _enabled = false;
            _ownsMutex = false;
            _waitingForMutex = false;
            stopEvent = _stopEvent;
            threadToJoin = _workerThread;
        }

        try { stopEvent?.Set(); } catch (ObjectDisposedException) { }

        if (threadToJoin is { IsAlive: true } && Thread.CurrentThread != threadToJoin)
        {
            threadToJoin.Join(TimeSpan.FromSeconds(5));
        }

        lock (_stateLock)
        {
            if (_workerThread == threadToJoin)
            {
                _workerThread = null;
            }
        }

        return GetStatus();
    }

    /// <inheritdoc/>
    public async Task<MultiInstanceStatus> DisableAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        Thread? threadToJoin;
        EventWaitHandle? stopEvent;
        TaskCompletionSource? exitTcs;

        lock (_stateLock)
        {
            if (!_enabled && _workerThread is null)
            {
                return GetStatus();
            }

            _enabled = false;
            _ownsMutex = false;
            _waitingForMutex = false;
            stopEvent = _stopEvent;
            threadToJoin = _workerThread;
            exitTcs = _workerExitTcs;
        }

        try { stopEvent?.Set(); } catch (ObjectDisposedException) { }

        if (exitTcs != null && Thread.CurrentThread != threadToJoin)
        {
            try
            {
                await exitTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }
        }

        lock (_stateLock)
        {
            if (_workerThread == threadToJoin && threadToJoin is not { IsAlive: true })
            {
                _workerThread = null;
            }
            else if (_workerThread == threadToJoin && (exitTcs == null || exitTcs.Task.IsCompleted))
            {
                _workerThread = null;
            }
        }

        return GetStatus();
    }

    /// <inheritdoc/>
    public Task<MultiInstanceStatus> ApplyNoHoldAsync(CancellationToken ct = default) => DisableAsync(ct);

    /// <summary>
    /// Returns the current multi-instance state, ownership flags, and running Roblox client PIDs.
    /// </summary>
    public MultiInstanceStatus GetStatus()
    {
        IReadOnlyList<int> pids = GetRunningRobloxPids();
        lock (_stateLock)
        {
            return new MultiInstanceStatus(
                Enabled: _enabled,
                OwnsMutex: _ownsMutex,
                WaitingForMutex: _waitingForMutex,
                RunningRobloxPids: pids,
                LastError: _lastError);
        }
    }

    /// <summary>
    /// Adds a PID to manually tracked processes (for unit testing and process supervision).
    /// </summary>
    public void TrackProcess(int pid)
    {
        lock (_stateLock)
        {
            _manualTrackedPids.Add(pid);
        }
    }

    /// <summary>
    /// Removes a PID from manually tracked processes.
    /// </summary>
    public void UntrackProcess(int pid)
    {
        lock (_stateLock)
        {
            _manualTrackedPids.Remove(pid);
        }
    }

    /// <summary>
    /// Disposes resources, shutting down the background thread and releasing kernel handles cleanly.
    /// </summary>
    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
        }

        Disable();

        lock (_stateLock)
        {
            _stopEvent?.Dispose();
            _stopEvent = null;
            _initialAttemptDone?.Dispose();
            _initialAttemptDone = null;
            _initialAttemptTcs?.TrySetCanceled();
            _workerExitTcs?.TrySetResult();
        }

        GC.SuppressFinalize(this);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
        }

        try
        {
            await DisableAsync().ConfigureAwait(false);
        }
        finally
        {
            lock (_stateLock)
            {
                _stopEvent?.Dispose();
                _stopEvent = null;
                _initialAttemptDone?.Dispose();
                _initialAttemptDone = null;
                _initialAttemptTcs?.TrySetCanceled();
                _workerExitTcs?.TrySetResult();
            }

            GC.SuppressFinalize(this);
        }
    }

    private void HoldUntilReleased(
        EventWaitHandle stopEvent,
        EventWaitHandle initialAttempt,
        TaskCompletionSource<MultiInstanceStatus> initialAttemptTcs,
        TaskCompletionSource workerExitTcs)
    {
        var state = new WorkerState();

        try
        {
            AcquireInitialObjects(state, stopEvent, initialAttempt, initialAttemptTcs);

            while (!IsStopSignaled(stopEvent))
            {
                if (WaitForStop(stopEvent, HealIntervalMs))
                {
                    break;
                }

                Heal(state, stopEvent);
            }
        }
        catch (Exception ex)
        {
            lock (_stateLock)
            {
                _lastError = ex.Message;
            }
            SignalInitialAttempt(initialAttempt, initialAttemptTcs);
        }
        finally
        {
            ReleaseObjects(state);
            workerExitTcs.TrySetResult();
        }
    }

    private void AcquireInitialObjects(
        WorkerState state,
        EventWaitHandle stopEvent,
        EventWaitHandle initialAttempt,
        TaskCompletionSource<MultiInstanceStatus> initialAttemptTcs)
    {
        state.EventHandle = CreateCurrentUserEvent();
        if (state.EventHandle == nint.Zero)
        {
            lock (_stateLock)
            {
                _lastError = $"CreateEventW failed with Win32 error {Marshal.GetLastWin32Error()}.";
            }
        }
        else
        {
            Kernel32.ResetEvent(state.EventHandle);
        }

        state.MutexHandle = CreateCurrentUserMutex();
        if (state.MutexHandle == nint.Zero)
        {
            lock (_stateLock)
            {
                _lastError = $"CreateMutexW failed with Win32 error {Marshal.GetLastWin32Error()}.";
            }
            SignalInitialAttempt(initialAttempt, initialAttemptTcs);
            return;
        }

        uint waitResult = Kernel32.WaitForSingleObject(state.MutexHandle, 0);
        if (waitResult is Kernel32.WAIT_OBJECT_0 or Kernel32.WAIT_ABANDONED)
        {
            lock (_stateLock)
            {
                state.ThreadHoldsMutex = true;
                if (_enabled && !IsStopSignaled(stopEvent))
                {
                    _ownsMutex = true;
                }
                _waitingForMutex = false;
                _lastError = null;
            }
            SignalInitialAttempt(initialAttempt, initialAttemptTcs);
            return;
        }

        if (waitResult == Kernel32.WAIT_TIMEOUT)
        {
            lock (_stateLock)
            {
                _ownsMutex = false;
                _waitingForMutex = _enabled && !IsStopSignaled(stopEvent);
            }
            SignalInitialAttempt(initialAttempt, initialAttemptTcs);
            WaitForMutexUntilAcquired(state, stopEvent);
            return;
        }

        lock (_stateLock)
        {
            _lastError = $"WaitForSingleObject failed with result {waitResult} (Win32 error {Marshal.GetLastWin32Error()}).";
        }
        SignalInitialAttempt(initialAttempt, initialAttemptTcs);
    }

    private void SignalInitialAttempt(EventWaitHandle initialAttempt, TaskCompletionSource<MultiInstanceStatus> initialAttemptTcs)
    {
        try { initialAttempt.Set(); } catch (ObjectDisposedException) { }
        MultiInstanceStatus snapshot;
        lock (_stateLock)
        {
            snapshot = new MultiInstanceStatus(
                Enabled: _enabled,
                OwnsMutex: _ownsMutex,
                WaitingForMutex: _waitingForMutex,
                RunningRobloxPids: Array.Empty<int>(),
                LastError: _lastError);
        }
        initialAttemptTcs.TrySetResult(snapshot);
    }

    private static bool IsStopSignaled(EventWaitHandle stopEvent)
    {
        try
        {
            return stopEvent.WaitOne(0);
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    private static bool WaitForStop(EventWaitHandle stopEvent, int millisecondsTimeout)
    {
        try
        {
            return stopEvent.WaitOne(millisecondsTimeout);
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    private void WaitForMutexUntilAcquired(WorkerState state, EventWaitHandle stopEvent)
    {
        while (!IsStopSignaled(stopEvent) && state.MutexHandle != nint.Zero)
        {
            uint waitResult = Kernel32.WaitForSingleObject(state.MutexHandle, MutexPollMs);
            if (waitResult is Kernel32.WAIT_OBJECT_0 or Kernel32.WAIT_ABANDONED)
            {
                lock (_stateLock)
                {
                    state.ThreadHoldsMutex = true;
                    if (!IsStopSignaled(stopEvent) && _enabled)
                    {
                        _ownsMutex = true;
                    }
                    _waitingForMutex = false;
                    _lastError = null;
                }
                return;
            }

            if (waitResult == Kernel32.WAIT_FAILED)
            {
                lock (_stateLock)
                {
                    _lastError = $"WaitForSingleObject failed with Win32 error {Marshal.GetLastWin32Error()}.";
                    _waitingForMutex = false;
                }
                return;
            }
        }
    }

    private void Heal(WorkerState state, EventWaitHandle stopEvent)
    {
        if (IsStopSignaled(stopEvent))
        {
            return;
        }

        if (state.EventHandle == nint.Zero)
        {
            state.EventHandle = CreateCurrentUserEvent();
            if (state.EventHandle == nint.Zero)
            {
                lock (_stateLock)
                {
                    _lastError = $"Heal CreateEventW failed with Win32 error {Marshal.GetLastWin32Error()}.";
                }
            }
        }

        if (state.EventHandle != nint.Zero)
        {
            Kernel32.ResetEvent(state.EventHandle);
        }

        if (state.MutexHandle == nint.Zero)
        {
            state.MutexHandle = CreateCurrentUserMutex();
            if (state.MutexHandle == nint.Zero)
            {
                lock (_stateLock)
                {
                    _lastError = $"Heal CreateMutexW failed with Win32 error {Marshal.GetLastWin32Error()}.";
                }
                return;
            }
        }

        if (!state.ThreadHoldsMutex && state.MutexHandle != nint.Zero)
        {
            uint waitResult = Kernel32.WaitForSingleObject(state.MutexHandle, 0);
            if (waitResult is Kernel32.WAIT_OBJECT_0 or Kernel32.WAIT_ABANDONED)
            {
                lock (_stateLock)
                {
                    state.ThreadHoldsMutex = true;
                    if (_enabled && !IsStopSignaled(stopEvent))
                    {
                        _ownsMutex = true;
                    }
                    _waitingForMutex = false;
                    _lastError = null;
                }
            }
            else if (waitResult == Kernel32.WAIT_TIMEOUT)
            {
                lock (_stateLock)
                {
                    if (_enabled && !IsStopSignaled(stopEvent))
                    {
                        _waitingForMutex = true;
                    }
                }
            }
        }
    }

    private void ReleaseObjects(WorkerState state)
    {
        if (state.MutexHandle != nint.Zero)
        {
            bool hadOwnership;
            lock (_stateLock)
            {
                hadOwnership = state.ThreadHoldsMutex || _ownsMutex;
                _ownsMutex = false;
                state.ThreadHoldsMutex = false;
                _waitingForMutex = false;
            }

            if (hadOwnership)
            {
                Kernel32.ReleaseMutex(state.MutexHandle);
            }

            Kernel32.CloseHandle(state.MutexHandle);
            state.MutexHandle = nint.Zero;
        }

        if (state.EventHandle != nint.Zero)
        {
            Kernel32.CloseHandle(state.EventHandle);
            state.EventHandle = nint.Zero;
        }

        lock (_stateLock)
        {
            _waitingForMutex = false;
        }
    }

    private nint CreateCurrentUserMutex() =>
        WithCurrentUserSecurityAttributes(isEvent: false, sa => Kernel32.CreateMutexW(sa, bInitialOwner: false, _mutexName));

    private nint CreateCurrentUserEvent() =>
        WithCurrentUserSecurityAttributes(isEvent: true, sa => Kernel32.CreateEventW(sa, bManualReset: true, bInitialState: false, _eventName));

    private static nint WithCurrentUserSecurityAttributes(bool isEvent, Func<nint, nint> factory)
    {
        nint saPtr = nint.Zero;
        GCHandle sdHandle = default;

        try
        {
            var sid = WindowsIdentity.GetCurrent().User;
            if (sid != null)
            {
                var dacl = new DiscretionaryAcl(isContainer: false, isDS: false, capacity: 1);
                dacl.AddAccess(
                    AccessControlType.Allow,
                    sid,
                    unchecked((int)(isEvent ? Kernel32.EVENT_ALL_ACCESS : Kernel32.MUTEX_ALL_ACCESS)),
                    InheritanceFlags.None,
                    PropagationFlags.None);
                var sd = new CommonSecurityDescriptor(
                    isContainer: false,
                    isDS: false,
                    flags: ControlFlags.DiscretionaryAclPresent,
                    owner: sid,
                    group: null,
                    systemAcl: null,
                    discretionaryAcl: dacl);
                byte[] sdBytes = new byte[sd.BinaryLength];
                sd.GetBinaryForm(sdBytes, 0);

                sdHandle = GCHandle.Alloc(sdBytes, GCHandleType.Pinned);
                var sa = new Kernel32.SECURITY_ATTRIBUTES
                {
                    nLength = (uint)Marshal.SizeOf<Kernel32.SECURITY_ATTRIBUTES>(),
                    lpSecurityDescriptor = sdHandle.AddrOfPinnedObject(),
                    bInheritHandle = false
                };
                saPtr = Marshal.AllocHGlobal((int)sa.nLength);
                Marshal.StructureToPtr(sa, saPtr, false);
            }
        }
        catch
        {
            if (saPtr != nint.Zero)
            {
                Marshal.FreeHGlobal(saPtr);
                saPtr = nint.Zero;
            }
            if (sdHandle.IsAllocated)
            {
                sdHandle.Free();
                sdHandle = default;
            }
        }

        try
        {
            return factory(saPtr);
        }
        finally
        {
            if (saPtr != nint.Zero) Marshal.FreeHGlobal(saPtr);
            if (sdHandle.IsAllocated) sdHandle.Free();
        }
    }

    private IReadOnlyList<int> GetRunningRobloxPids()
    {
        lock (_stateLock)
        {
            if (_manualTrackedPids.Count > 0)
            {
                return _manualTrackedPids.OrderBy(p => p).ToList().AsReadOnly();
            }
        }

        return EnumerateExternalPids();
    }

    private IReadOnlyList<int> EnumerateExternalPids()
    {
        if (_processEnumerator != null)
        {
            return _processEnumerator().OrderBy(p => p).ToList().AsReadOnly();
        }

        var pids = new List<int>();
        foreach (string processName in _processNames)
        {
            var processes = Process.GetProcessesByName(processName);
            foreach (var process in processes)
            {
                try
                {
                    pids.Add(process.Id);
                }
                catch
                {
                    // Process exited concurrently
                }
                finally
                {
                    process.Dispose();
                }
            }
        }

        return pids.Distinct().OrderBy(p => p).ToList().AsReadOnly();
    }
}
