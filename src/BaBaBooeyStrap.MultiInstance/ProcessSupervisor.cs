using System.Diagnostics;
using System.Text;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.MultiInstance.Abstractions;

namespace BaBaBooeyStrap.MultiInstance;

/// <summary>
/// Supervises running Roblox client processes, enforces anti-cheat launch throttling delays,
/// and probes for client main window visibility and Win32 message-pump responsiveness.
/// </summary>
public sealed class ProcessSupervisor : IProcessSupervisor, IDisposable
{
    public static readonly TimeSpan DefaultLaunchDelay = TimeSpan.FromMilliseconds(1500);
    public static readonly TimeSpan MinimumDelayFloor = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan DefaultWindowWaitTimeout = TimeSpan.FromSeconds(45);
    public static readonly TimeSpan DefaultWindowPollInterval = TimeSpan.FromMilliseconds(250);

    private readonly Func<IReadOnlyList<ClientWindowInfo>>? _clientWindowProbe;
    private readonly Func<nint, uint, bool>? _responsivenessProbe;
    private readonly IReadOnlyList<string> _processNames;
    private readonly List<int> _trackedPids = new();
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _throttleSemaphore = new(1, 1);
    private long _lastLaunchTickMs = -1;
    private int _disposed;

    /// <summary>
    /// Gets the normalized executable names tracked by this supervisor.
    /// </summary>
    public IReadOnlyList<string> ProcessNames => _processNames;

    /// <summary>
    /// Initializes a process supervisor for a single executable name (defaults to <c>RobloxPlayerBeta</c>).
    /// Optionally accepts a client window probe delegate for deterministic testing.
    /// </summary>
    public ProcessSupervisor(Func<IReadOnlyList<ClientWindowInfo>>? clientWindowProbe = null, string processName = "RobloxPlayerBeta")
        : this(clientWindowProbe, new[] { processName }, null)
    {
    }

    /// <summary>
    /// Initializes a process supervisor tracking one or more executable names.
    /// </summary>
    public ProcessSupervisor(
        Func<IReadOnlyList<ClientWindowInfo>>? clientWindowProbe,
        IEnumerable<string>? processNames)
        : this(clientWindowProbe, processNames, null)
    {
    }

    internal ProcessSupervisor(
        Func<IReadOnlyList<ClientWindowInfo>>? clientWindowProbe,
        IEnumerable<string>? processNames,
        Func<nint, uint, bool>? responsivenessProbe)
    {
        _clientWindowProbe = clientWindowProbe;
        _responsivenessProbe = responsivenessProbe;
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

            string name = Path.GetFileNameWithoutExtension(raw.Trim());
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException($"Invalid process name '{raw}'.", nameof(processNames));
            }

            if (seen.Add(name))
            {
                normalized.Add(name);
            }
        }

        if (normalized.Count == 0)
        {
            throw new ArgumentException("At least one process name must be provided.", nameof(processNames));
        }

        return normalized.AsReadOnly();
    }

    /// <summary>
    /// Gets a snapshot of currently tracked process IDs.
    /// </summary>
    public IReadOnlyList<int> TrackedPids
    {
        get
        {
            lock (_stateLock)
            {
                return _trackedPids.ToList().AsReadOnly();
            }
        }
    }

    /// <summary>
    /// Registers a client process ID. Throws <see cref="ArgumentOutOfRangeException"/> if PID &lt;= 0.
    /// </summary>
    public void RegisterProcess(int pid)
    {
        if (pid <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pid), "Process ID must be greater than zero.");
        }

        lock (_stateLock)
        {
            if (!_trackedPids.Contains(pid))
            {
                _trackedPids.Add(pid);
                _lastLaunchTickMs = Environment.TickCount64;
            }
        }
    }

    /// <summary>
    /// Unregisters a client process ID. Returns true if removed, false otherwise.
    /// </summary>
    public bool UnregisterProcess(int pid)
    {
        lock (_stateLock)
        {
            return _trackedPids.Remove(pid);
        }
    }

    /// <summary>
    /// Clears all tracked client processes.
    /// </summary>
    public void ClearTrackedProcesses()
    {
        lock (_stateLock)
        {
            _trackedPids.Clear();
        }
    }

    /// <summary>
    /// Returns sorted ascending PIDs of all running configured client processes.
    /// </summary>
    public IReadOnlyList<int> GetRunningRobloxPids() => GetRunningClientPids(null);

    /// <inheritdoc/>
    public IReadOnlyList<int> GetRunningClientPids(IEnumerable<string>? processNames = null)
    {
        if (_clientWindowProbe != null)
        {
            return _clientWindowProbe()
                .Select(c => c.ProcessId)
                .Where(pid => pid > 0)
                .Distinct()
                .OrderBy(pid => pid)
                .ToList()
                .AsReadOnly();
        }

        var targets = processNames == null ? _processNames : NormalizeProcessNames(processNames);
        var pids = new List<int>();
        foreach (string procName in targets)
        {
            var processes = Process.GetProcessesByName(procName);
            foreach (var proc in processes)
            {
                try
                {
                    pids.Add(proc.Id);
                }
                catch
                {
                    // Process exited concurrently
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }

        return pids.Distinct().OrderBy(pid => pid).ToList().AsReadOnly();
    }

    /// <summary>
    /// Captures the set of currently running client PIDs.
    /// </summary>
    public IReadOnlySet<int> CaptureRunningClientPids()
    {
        return new HashSet<int>(GetRunningRobloxPids());
    }

    /// <summary>
    /// Enforces launch delay throttling with a 500ms safety floor (default 1500ms) serialized across calls.
    /// </summary>
    public async Task<TimeSpan> ThrottleLaunchAsync(TimeSpan? minDelay = null, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        var requestedDelay = minDelay ?? DefaultLaunchDelay;
        var effectiveDelay = requestedDelay < MinimumDelayFloor ? MinimumDelayFloor : requestedDelay;

        await _throttleSemaphore.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            ct.ThrowIfCancellationRequested();

            TimeSpan delayNeeded = TimeSpan.Zero;
            long lastTick = Volatile.Read(ref _lastLaunchTickMs);
            if (lastTick >= 0)
            {
                long elapsedMs = Math.Max(0, Environment.TickCount64 - lastTick);
                TimeSpan elapsedSinceLast = TimeSpan.FromMilliseconds(elapsedMs);
                delayNeeded = effectiveDelay - elapsedSinceLast;
            }

            if (delayNeeded > TimeSpan.Zero)
            {
                await Task.Delay(delayNeeded, ct).ConfigureAwait(false);
            }

            Volatile.Write(ref _lastLaunchTickMs, Environment.TickCount64);
            return delayNeeded > TimeSpan.Zero ? delayNeeded : TimeSpan.Zero;
        }
        finally
        {
            try { _throttleSemaphore.Release(); } catch (ObjectDisposedException) { }
        }
    }

    /// <summary>
    /// Probes for a specific process's visible main window within the given timeout.
    /// </summary>
    public async Task<nint> WaitForNewClientMainWindowAsync(
        int pid,
        TimeSpan timeout,
        Func<nint, bool>? windowValidator = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (pid <= 0)
        {
            return nint.Zero;
        }

        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            ct.ThrowIfCancellationRequested();
            if (_clientWindowProbe != null)
            {
                var match = _clientWindowProbe().FirstOrDefault(c =>
                    c.ProcessId == pid &&
                    c.MainWindowHandle != nint.Zero &&
                    c.IsVisible &&
                    (windowValidator == null || windowValidator(c.MainWindowHandle)));

                if (match != null)
                {
                    return match.MainWindowHandle;
                }
            }
            else
            {
                var foundHwnd = FindMainWindowForProcess(pid, windowValidator);
                if (foundHwnd != nint.Zero)
                {
                    return foundHwnd;
                }
            }

            var remaining = timeout - sw.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            var pollDelay = remaining < TimeSpan.FromMilliseconds(50) ? remaining : TimeSpan.FromMilliseconds(50);
            await Task.Delay(pollDelay, ct).ConfigureAwait(false);
        }

        return nint.Zero;
    }

    /// <summary>
    /// Probes for a newly spawned client's visible main window that does not belong to <paramref name="previousPids"/>.
    /// </summary>
    public Task<ClientWindowWaitResult> WaitForNewClientMainWindowAsync(
        IReadOnlySet<int> previousPids,
        TimeSpan? timeout = null,
        TimeSpan? pollInterval = null,
        CancellationToken ct = default) =>
        WaitForNewClientMainWindowAsync(previousPids, timeout, pollInterval, windowValidator: null, ct);

    /// <inheritdoc/>
    public async Task<ClientWindowWaitResult> WaitForNewClientMainWindowAsync(
        IReadOnlySet<int> previousPids,
        TimeSpan? timeout,
        TimeSpan? pollInterval,
        Func<nint, bool>? windowValidator,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(previousPids);

        var effectiveTimeout = timeout ?? DefaultWindowWaitTimeout;
        var effectivePoll = pollInterval ?? DefaultWindowPollInterval;
        if (effectivePoll <= TimeSpan.Zero)
        {
            effectivePoll = DefaultWindowPollInterval;
        }

        var sw = Stopwatch.StartNew();

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var clients = _clientWindowProbe != null ? _clientWindowProbe() : DefaultGetClientWindows();
            foreach (var client in clients)
            {
                if (!previousPids.Contains(client.ProcessId) &&
                    client.MainWindowHandle != nint.Zero &&
                    client.IsVisible &&
                    (windowValidator == null || windowValidator(client.MainWindowHandle)))
                {
                    return new ClientWindowWaitResult(
                        WindowReady: true,
                        ProcessId: client.ProcessId,
                        MainWindowHandle: client.MainWindowHandle,
                        TimedOut: false);
                }
            }

            if (sw.Elapsed >= effectiveTimeout)
            {
                return new ClientWindowWaitResult(
                    WindowReady: false,
                    ProcessId: null,
                    MainWindowHandle: nint.Zero,
                    TimedOut: true);
            }

            var remaining = effectiveTimeout - sw.Elapsed;
            var delay = remaining < effectivePoll ? remaining : effectivePoll;
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc/>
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

        var effectiveTimeout = options?.Timeout ?? DefaultWindowWaitTimeout;
        var effectivePoll = options?.PollInterval ?? TimeSpan.FromMilliseconds(50);
        if (effectivePoll <= TimeSpan.Zero)
        {
            effectivePoll = TimeSpan.FromMilliseconds(50);
        }

        uint msgTimeoutMs = options?.MessageTimeoutMs is > 0 ? options.MessageTimeoutMs : 200;
        bool requireRobloxClass = options?.RequireRobloxWindowClass ?? true;
        Func<nint, bool>? validator = options?.WindowValidator;

        var sw = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();

            nint candidateHwnd = nint.Zero;
            if (_clientWindowProbe != null)
            {
                var match = _clientWindowProbe().FirstOrDefault(c =>
                    c.ProcessId == pid &&
                    c.MainWindowHandle != nint.Zero &&
                    c.IsVisible &&
                    (validator == null || validator(c.MainWindowHandle)));

                if (match != null)
                {
                    candidateHwnd = match.MainWindowHandle;
                }
            }
            else
            {
                candidateHwnd = FindMainWindowForProcess(pid, hwnd =>
                    (!requireRobloxClass || IsRobloxClientWindowClass(hwnd)) &&
                    (validator == null || validator(hwnd)));
            }

            if (candidateHwnd != nint.Zero)
            {
                bool responsive = _responsivenessProbe != null
                    ? _responsivenessProbe(candidateHwnd, msgTimeoutMs)
                    : (_clientWindowProbe != null || ProbeWindowResponsiveness(candidateHwnd, msgTimeoutMs));

                if (responsive)
                {
                    return new ClientReadinessResult(
                        Ready: true,
                        MainWindowHandle: candidateHwnd,
                        MessagePumpResponsive: true,
                        Elapsed: sw.Elapsed,
                        TimedOut: false);
                }
            }

            if (sw.Elapsed >= effectiveTimeout)
            {
                return new ClientReadinessResult(
                    Ready: false,
                    MainWindowHandle: candidateHwnd,
                    MessagePumpResponsive: false,
                    Elapsed: sw.Elapsed,
                    TimedOut: true);
            }

            var remaining = effectiveTimeout - sw.Elapsed;
            var delay = remaining < effectivePoll ? remaining : effectivePoll;
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
        }
    }

    public static bool ProbeWindowResponsiveness(nint hWnd, uint timeoutMs = 200)
    {
        if (hWnd == nint.Zero || !User32.IsWindow(hWnd))
        {
            return false;
        }

        nint sent = User32.SendMessageTimeoutW(
            hWnd,
            0 /* WM_NULL */,
            nint.Zero,
            nint.Zero,
            User32.SMTO_ABORTIFHUNG,
            timeoutMs,
            out _);

        return sent != nint.Zero;
    }

    private static bool IsRobloxClientWindowClass(nint hWnd)
    {
        var sb = new StringBuilder(64);
        int len = User32.GetClassNameW(hWnd, sb, sb.Capacity);
        if (len <= 0)
        {
            return false;
        }

        return string.Equals(sb.ToString(0, len), "WINDOWSCLIENT", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Finds a visible main window HWND for a specified process ID.
    /// </summary>
    public static nint FindMainWindowForProcess(int targetPid, Func<nint, bool>? windowValidator = null)
    {
        if (targetPid <= 0)
        {
            return nint.Zero;
        }

        nint matchingHwnd = nint.Zero;

        User32.EnumWindows((hWnd, _) =>
        {
            User32.GetWindowThreadProcessId(hWnd, out uint windowPid);
            if (windowPid == targetPid && User32.IsWindowVisible(hWnd))
            {
                if (windowValidator == null || windowValidator(hWnd))
                {
                    matchingHwnd = hWnd;
                    return false;
                }
            }
            return true;
        }, nint.Zero);

        return matchingHwnd;
    }

    private IReadOnlyList<ClientWindowInfo> DefaultGetClientWindows()
    {
        var list = new List<ClientWindowInfo>();
        var seenPids = new HashSet<int>();

        foreach (string procName in _processNames)
        {
            var processes = Process.GetProcessesByName(procName);
            foreach (var proc in processes)
            {
                try
                {
                    int pid = proc.Id;
                    if (!seenPids.Add(pid))
                    {
                        continue;
                    }

                    proc.Refresh();
                    var hwnd = proc.MainWindowHandle;
                    if (hwnd == nint.Zero)
                    {
                        hwnd = FindMainWindowForProcess(pid, IsRobloxClientWindowClass);
                        if (hwnd == nint.Zero)
                        {
                            hwnd = FindMainWindowForProcess(pid);
                        }
                    }

                    var visible = hwnd != nint.Zero && User32.IsWindowVisible(hwnd);
                    list.Add(new ClientWindowInfo(pid, hwnd, visible));
                }
                catch
                {
                    // Process may have exited between enumeration and query
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }

        return list;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _throttleSemaphore.Dispose();
        GC.SuppressFinalize(this);
    }
}
