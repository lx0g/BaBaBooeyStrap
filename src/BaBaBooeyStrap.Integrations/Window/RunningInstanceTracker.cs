using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Integrations.Matchmaking;

namespace BaBaBooeyStrap.Integrations.Window;

public sealed class RunningInstanceTracker : IRunningInstanceTracker, IAsyncDisposable
{
    private sealed class AccountRegistration
    {
        public Guid? AccountId { get; set; }
        public long? UserId { get; set; }
        public string? Username { get; set; }
        public string? DisplayName { get; set; }
        public string? Notes { get; set; }
        public bool IsExternal { get; set; }
        public DateTimeOffset RegisteredAtUtc { get; set; }
    }

    private readonly record struct PidCacheEntry(bool IsRoblox, DateTime ExpiresUtc);

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan PendingRegistrationGrace = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan PidCacheTtl = TimeSpan.FromSeconds(30);

    private readonly Func<Settings> _getSettings;
    private readonly IWin32WindowInterop _interop;
    private readonly IMonitorProvider _monitorProvider;
    private readonly Func<long, RobloxAccount?>? _accountLookupByUserId;
    private readonly Func<IReadOnlyList<ObservedRobloxWindow>>? _windowProbe;
    private readonly IReadOnlyList<string> _processNames;
    private readonly ILogger _logger;

    private readonly object _stateLock = new();
    private readonly object _refreshLock = new();
    private readonly Dictionary<int, AccountRegistration> _registrations = new();
    private readonly Dictionary<int, int> _pidSlots = new();
    private readonly Dictionary<int, string> _pidServerCodes = new();
    private readonly Dictionary<int, DateTimeOffset> _firstSeenUtc = new();
    private readonly HashSet<int> _externallyManagedTitlePids = new();
    private readonly Dictionary<nint, string> _originalTitles = new();
    private readonly Dictionary<nint, string> _lastAppliedTitles = new();
    private readonly ConcurrentDictionary<uint, PidCacheEntry> _robloxPidCache = new();

    private List<RunningRobloxInstance> _currentInstances = new();
    private RunningRobloxInstance? _currentFocused;

    private CancellationTokenSource? _pollCts;
    private Task? _pollTask;
    private ManualResetEventSlim? _pollExitedSignal;
    private SemaphoreSlim? _refreshSignal;

    private Thread? _hookThread;
    private TaskCompletionSource? _hookExitedTcs;
    private uint _hookThreadId;
    private User32.WinEventDelegate? _winEventDelegate;
    private GCHandle _delegateHandle;
    private bool _running;
    private volatile bool _disposed;

    public event EventHandler<IReadOnlyList<RunningRobloxInstance>>? InstancesChanged;
    public event EventHandler<IReadOnlyList<RunningRobloxInstance>>? InstancesRefreshed;
    public event EventHandler<RunningRobloxInstance?>? FocusedInstanceChanged;

    public IReadOnlyList<string> ProcessNames => _processNames;

    public RunningInstanceTracker(
        Func<Settings> getSettings,
        IWin32WindowInterop? interop = null,
        IMonitorProvider? monitorProvider = null,
        Func<long, RobloxAccount?>? accountLookupByUserId = null,
        Func<IReadOnlyList<ObservedRobloxWindow>>? windowProbe = null,
        ILogger? logger = null)
        : this(getSettings, null, interop, monitorProvider, accountLookupByUserId, windowProbe, logger)
    {
    }

    public RunningInstanceTracker(
        Func<Settings> getSettings,
        IEnumerable<string>? processNames,
        IWin32WindowInterop? interop = null,
        IMonitorProvider? monitorProvider = null,
        Func<long, RobloxAccount?>? accountLookupByUserId = null,
        Func<IReadOnlyList<ObservedRobloxWindow>>? windowProbe = null,
        ILogger? logger = null)
    {
        _getSettings = getSettings ?? throw new ArgumentNullException(nameof(getSettings));
        _interop = interop ?? new Win32WindowInterop();
        _monitorProvider = monitorProvider ?? new Win32MonitorProvider();
        _accountLookupByUserId = accountLookupByUserId;
        _windowProbe = windowProbe;
        _logger = logger ?? Logger.Current;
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

    public IReadOnlyList<RunningRobloxInstance> GetRunningInstances()
    {
        lock (_stateLock)
        {
            return _currentInstances.ToList().AsReadOnly();
        }
    }

    public RunningRobloxInstance? GetFocusedInstance()
    {
        lock (_stateLock)
        {
            return _currentFocused;
        }
    }

    public void Start()
    {
        CancellationToken stopToken;
        Thread hookThread;
        using var readySignal = new ManualResetEventSlim(false);
        TaskCompletionSource<uint> readyTcs;

        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_running) return;
            _running = true;

            _refreshSignal = new SemaphoreSlim(0, 1);
            _pollCts = new CancellationTokenSource();
            var pollExitedSignal = new ManualResetEventSlim(false);
            _pollExitedSignal = pollExitedSignal;
            stopToken = _pollCts.Token;
            var signal = _refreshSignal;
            _pollTask = Task.Run(() => PollLoopAsync(signal, pollExitedSignal, stopToken), stopToken);

            readyTcs = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
            var hookExitedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _hookExitedTcs = hookExitedTcs;
            User32.WinEventDelegate localDelegate = HandleWinEvent;
            GCHandle localHandle = GCHandle.Alloc(localDelegate, GCHandleType.Normal);
            _winEventDelegate = localDelegate;
            _delegateHandle = localHandle;

            hookThread = CreateWinEventHookThread(readyTcs, readySignal, hookExitedTcs, localDelegate, localHandle, stopToken);
            _hookThread = hookThread;
        }

        // Start hook thread and await queue creation outside _stateLock so WinEvent callbacks cannot deadlock Start().
        hookThread.Start();
        try
        {
            readySignal.Wait(TimeSpan.FromSeconds(2), stopToken);
        }
        catch
        {
        }

        RefreshNow();
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        CancellationToken stopToken;
        Thread hookThread;
        TaskCompletionSource<uint> readyTcs;

        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_running) return;
            _running = true;

            _refreshSignal = new SemaphoreSlim(0, 1);
            _pollCts = new CancellationTokenSource();
            var pollExitedSignal = new ManualResetEventSlim(false);
            _pollExitedSignal = pollExitedSignal;
            stopToken = _pollCts.Token;
            var signal = _refreshSignal;
            _pollTask = Task.Run(() => PollLoopAsync(signal, pollExitedSignal, stopToken), stopToken);

            readyTcs = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
            var hookExitedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _hookExitedTcs = hookExitedTcs;
            User32.WinEventDelegate localDelegate = HandleWinEvent;
            GCHandle localHandle = GCHandle.Alloc(localDelegate, GCHandleType.Normal);
            _winEventDelegate = localDelegate;
            _delegateHandle = localHandle;

            hookThread = CreateWinEventHookThread(readyTcs, readySignal: null, hookExitedTcs, localDelegate, localHandle, stopToken);
            _hookThread = hookThread;
        }

        hookThread.Start();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, stopToken);
        try
        {
            await readyTcs.Task.WaitAsync(TimeSpan.FromSeconds(2), linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
        }

        RefreshNow();
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        ManualResetEventSlim? pollExitedSignal;
        SemaphoreSlim? signal;
        Thread? hookThread;
        uint hookThreadId;

        lock (_stateLock)
        {
            if (!_running) return;
            _running = false;
            cts = _pollCts;
            _pollCts = null;
            _pollTask = null;
            pollExitedSignal = _pollExitedSignal;
            _pollExitedSignal = null;
            signal = _refreshSignal;
            _refreshSignal = null;
            hookThread = _hookThread;
            _hookThread = null;
            hookThreadId = _hookThreadId;
            _hookThreadId = 0;
        }

        if (hookThreadId != 0)
        {
            try { _interop.PostThreadMessage(hookThreadId, User32.WM_QUIT, nint.Zero, nint.Zero); } catch { }
        }

        if (hookThread != null && hookThread.IsAlive && Thread.CurrentThread != hookThread)
        {
            try { hookThread.Join(TimeSpan.FromSeconds(1)); } catch { }
        }

        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            if (pollExitedSignal != null)
            {
                bool exited = false;
                try { exited = pollExitedSignal.Wait(TimeSpan.FromSeconds(1)); } catch { }
                if (exited)
                {
                    try { pollExitedSignal.Dispose(); } catch { }
                }
            }
            try { cts.Dispose(); } catch { }
        }
        else
        {
            try { pollExitedSignal?.Dispose(); } catch { }
        }

        if (signal != null)
        {
            try { signal.Dispose(); } catch { }
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        CancellationTokenSource? cts;
        Task? pollTask;
        ManualResetEventSlim? pollExitedSignal;
        SemaphoreSlim? signal;
        TaskCompletionSource? hookExitedTcs;
        Thread? hookThread;
        uint hookThreadId;

        lock (_stateLock)
        {
            if (!_running) return;
            _running = false;
            cts = _pollCts;
            _pollCts = null;
            pollTask = _pollTask;
            _pollTask = null;
            pollExitedSignal = _pollExitedSignal;
            _pollExitedSignal = null;
            signal = _refreshSignal;
            _refreshSignal = null;
            hookThread = _hookThread;
            _hookThread = null;
            hookExitedTcs = _hookExitedTcs;
            _hookExitedTcs = null;
            hookThreadId = _hookThreadId;
            _hookThreadId = 0;
        }

        if (hookThreadId != 0)
        {
            try { _interop.PostThreadMessage(hookThreadId, User32.WM_QUIT, nint.Zero, nint.Zero); } catch { }
        }

        if (hookExitedTcs != null && Thread.CurrentThread != hookThread)
        {
            try { await hookExitedTcs.Task.WaitAsync(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false); } catch { }
        }

        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            if (pollTask != null)
            {
                try { await pollTask.WaitAsync(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false); } catch { }
            }
            try { cts.Dispose(); } catch { }
        }

        try { pollExitedSignal?.Dispose(); } catch { }

        if (signal != null)
        {
            try { signal.Dispose(); } catch { }
        }
    }

    public void RegisterLaunchedAccount(int pid, RobloxAccount account)
    {
        if (pid <= 0) return;
        ArgumentNullException.ThrowIfNull(account);

        lock (_stateLock)
        {
            _firstSeenUtc.TryAdd(pid, DateTimeOffset.UtcNow);
            _registrations[pid] = new AccountRegistration
            {
                AccountId = account.Id,
                UserId = account.UserId > 0 ? account.UserId : null,
                Username = account.Username,
                DisplayName = string.IsNullOrWhiteSpace(account.DisplayName) ? account.Username : account.DisplayName,
                Notes = account.Notes,
                IsExternal = false,
                RegisteredAtUtc = DateTimeOffset.UtcNow
            };
        }

        RefreshNow();
    }

    public bool TryAssociateUserId(int pid, long userId)
    {
        if (pid <= 0 || userId <= 0 || _accountLookupByUserId == null)
        {
            return false;
        }

        RobloxAccount? account;
        try
        {
            account = _accountLookupByUserId(userId);
        }
        catch
        {
            return false;
        }

        if (account == null)
        {
            return false;
        }

        bool updated = false;
        lock (_stateLock)
        {
            if (_registrations.TryGetValue(pid, out var existing) &&
                !existing.IsExternal &&
                existing.UserId == account.UserId &&
                !string.IsNullOrWhiteSpace(existing.Username))
            {
                return false;
            }

            _firstSeenUtc.TryAdd(pid, DateTimeOffset.UtcNow);
            _registrations[pid] = new AccountRegistration
            {
                AccountId = account.Id,
                UserId = account.UserId,
                Username = account.Username,
                DisplayName = string.IsNullOrWhiteSpace(account.DisplayName) ? account.Username : account.DisplayName,
                Notes = account.Notes,
                IsExternal = false,
                RegisteredAtUtc = DateTimeOffset.UtcNow
            };
            updated = true;
        }

        if (updated)
        {
            RefreshNow();
        }

        return updated;
    }

    public void MarkTitleManagedExternally(int pid, bool managed)
    {
        if (pid <= 0) return;

        lock (_stateLock)
        {
            if (managed)
            {
                _externallyManagedTitlePids.Add(pid);
            }
            else
            {
                _externallyManagedTitlePids.Remove(pid);
            }
        }

        if (!managed)
        {
            RefreshNow();
        }
    }

    public void UpdateServerCode(int pid, string? serverCode)
    {
        if (pid <= 0) return;

        string normalized = NormalizeServerCode(serverCode);
        bool changed;

        lock (_stateLock)
        {
            _pidServerCodes.TryGetValue(pid, out string? existing);
            if (string.IsNullOrEmpty(normalized))
            {
                changed = _pidServerCodes.Remove(pid);
            }
            else if (!string.Equals(existing, normalized, StringComparison.Ordinal))
            {
                _pidServerCodes[pid] = normalized;
                changed = true;
            }
            else
            {
                changed = false;
            }
        }

        if (changed)
        {
            RefreshNow();
        }
    }

    public IReadOnlyDictionary<string, string> GetPlaceholdersForPid(int pid)
    {
        lock (_stateLock)
        {
            int slot = _pidSlots.TryGetValue(pid, out int assigned) ? assigned : 1;
            _registrations.TryGetValue(pid, out var reg);
            _pidServerCodes.TryGetValue(pid, out string? serverCode);
            return BuildPlaceholders(pid, slot, reg, serverCode: serverCode);
        }
    }

    public void RefreshNow()
    {
        if (_disposed) return;

        lock (_refreshLock)
        {
            if (_disposed) return;

            IReadOnlyList<ObservedRobloxWindow> observed;
            try
            {
                observed = _windowProbe != null ? _windowProbe() : ProbeRobloxWindows();
            }
            catch (Exception ex)
            {
                _logger.Debug("RunningInstanceTracker", $"Window probe failed: {ex.Message}");
                return;
            }

            Settings settings = _getSettings();
            IReadOnlyList<RunningRobloxInstance>? changedSnapshot = null;
            IReadOnlyList<RunningRobloxInstance> currentSnapshot;
            RunningRobloxInstance? focusedChange = null;
            bool focusChanged = false;
            var titleUpdates = new List<(nint HWnd, string TargetTitle)>();

            lock (_stateLock)
            {
                if (_disposed) return;

                var observedPids = new HashSet<int>();
                var observedHwnds = new HashSet<nint>();
                var validObserved = new List<ObservedRobloxWindow>(observed.Count);
                var now = DateTimeOffset.UtcNow;

                foreach (var win in observed)
                {
                    if (win.ProcessId <= 0 || win.WindowHandle == nint.Zero)
                    {
                        continue;
                    }

                    if (!observedPids.Add(win.ProcessId))
                    {
                        continue;
                    }

                    observedHwnds.Add(win.WindowHandle);
                    validObserved.Add(win);
                }

                // Immediately release slots for any PID that no longer has an observed visible window
                foreach (int staleSlotPid in _pidSlots.Keys.Where(p => !observedPids.Contains(p)).ToList())
                {
                    _pidSlots.Remove(staleSlotPid);
                }

                foreach (var win in validObserved)
                {
                    _firstSeenUtc.TryAdd(win.ProcessId, now);
                    EnsureSlotAssignedLocked(win.ProcessId);
                }

                CompactSlotsLocked();

                var newInstances = new List<RunningRobloxInstance>(validObserved.Count);
                foreach (var win in validObserved)
                {
                    int slot = _pidSlots[win.ProcessId];
                    var startedAt = _firstSeenUtc[win.ProcessId];
                    _registrations.TryGetValue(win.ProcessId, out var reg);
                    var monitor = win.Monitor ?? _monitorProvider.GetPrimaryMonitor();

                    var instance = new RunningRobloxInstance(
                        ProcessId: win.ProcessId,
                        WindowHandle: win.WindowHandle,
                        SlotIndex: slot,
                        AccountId: reg?.AccountId,
                        UserId: reg?.UserId,
                        Username: reg?.Username,
                        DisplayName: reg?.DisplayName,
                        Notes: reg?.Notes,
                        IsExternal: reg?.IsExternal ?? true,
                        IsMinimized: win.IsMinimized,
                        IsFocused: win.IsFocused,
                        MonitorDeviceName: monitor.DeviceName,
                        MonitorIndex: monitor.Index,
                        StartedAtUtc: startedAt);

                    newInstances.Add(instance);

                    if (!_externallyManagedTitlePids.Contains(win.ProcessId))
                    {
                        string? nextTitle = ComputeDesiredWindowTitleLocked(win.WindowHandle, win.WindowTitle, win.ProcessId, slot, reg, settings);
                        if (nextTitle != null)
                        {
                            titleUpdates.Add((win.WindowHandle, nextTitle));
                        }
                    }
                }

                // Cleanup exited PIDs metadata (preserving recent pre-registrations within grace window)
                var trackedPids = _registrations.Keys
                    .Concat(_firstSeenUtc.Keys)
                    .Concat(_pidServerCodes.Keys)
                    .Concat(_externallyManagedTitlePids)
                    .Distinct()
                    .ToList();

                foreach (int pid in trackedPids)
                {
                    if (observedPids.Contains(pid))
                    {
                        continue;
                    }

                    if (_registrations.TryGetValue(pid, out var reg) &&
                        (now - reg.RegisteredAtUtc) < PendingRegistrationGrace)
                    {
                        continue;
                    }

                    _pidServerCodes.Remove(pid);
                    _registrations.Remove(pid);
                    _firstSeenUtc.Remove(pid);
                    _externallyManagedTitlePids.Remove(pid);
                }

                foreach (nint staleHwnd in _originalTitles.Keys.Where(h => !observedHwnds.Contains(h)).ToList())
                {
                    _originalTitles.Remove(staleHwnd);
                    _lastAppliedTitles.Remove(staleHwnd);
                }

                newInstances.Sort((a, b) => a.SlotIndex.CompareTo(b.SlotIndex));
                var newFocused = newInstances.FirstOrDefault(i => i.IsFocused);

                if (!InstancesEqual(_currentInstances, newInstances))
                {
                    _currentInstances = newInstances;
                    changedSnapshot = newInstances.ToList().AsReadOnly();
                }

                currentSnapshot = changedSnapshot ?? _currentInstances.ToList().AsReadOnly();

                if (_currentFocused?.ProcessId != newFocused?.ProcessId ||
                    _currentFocused?.WindowHandle != newFocused?.WindowHandle)
                {
                    _currentFocused = newFocused;
                    focusedChange = newFocused;
                    focusChanged = true;
                }
            }

            // Apply Win32 SetWindowText outside state lock
            foreach (var (hwnd, targetTitle) in titleUpdates)
            {
                if (_interop.SetWindowText(hwnd, targetTitle))
                {
                    lock (_stateLock)
                    {
                        _lastAppliedTitles[hwnd] = targetTitle;
                    }
                }
                else
                {
                    _logger.Debug("RunningInstanceTracker", $"Failed to set window title for HWND 0x{hwnd:X}.");
                }
            }

            if (changedSnapshot != null)
            {
                RaiseSafe(InstancesChanged, changedSnapshot);
            }

            RaiseSafe(InstancesRefreshed, currentSnapshot);

            if (focusChanged)
            {
                RaiseSafe(FocusedInstanceChanged, focusedChange);
            }
        }
    }

    private string? ComputeDesiredWindowTitleLocked(
        nint hwnd,
        string currentTitle,
        int pid,
        int slot,
        AccountRegistration? reg,
        Settings settings)
    {
        if (settings.AutoTagMultiInstanceWindowTitle)
        {
            string originalTitle = ResolveOriginalTitleLocked(hwnd, currentTitle);
            string template = string.IsNullOrWhiteSpace(settings.MultiInstanceWindowTitleTemplate)
                ? Settings.DefaultMultiInstanceWindowTitleTemplate
                : settings.MultiInstanceWindowTitleTemplate;

            _pidServerCodes.TryGetValue(pid, out string? serverCode);
            var placeholders = BuildPlaceholders(pid, slot, reg, originalTitle, serverCode);
            string formatted = WindowTitleFormatter.Format(template, placeholders);

            if (string.IsNullOrWhiteSpace(formatted) ||
                string.Equals(currentTitle, formatted, StringComparison.Ordinal))
            {
                if (string.Equals(currentTitle, formatted, StringComparison.Ordinal))
                {
                    _lastAppliedTitles[hwnd] = formatted;
                }
                return null;
            }

            return formatted;
        }

        if (_lastAppliedTitles.TryGetValue(hwnd, out string? previousApplied) &&
            string.Equals(currentTitle, previousApplied, StringComparison.Ordinal) &&
            _originalTitles.TryGetValue(hwnd, out string? original))
        {
            _lastAppliedTitles.Remove(hwnd);
            if (!string.Equals(currentTitle, original, StringComparison.Ordinal))
            {
                return original;
            }
        }

        return null;
    }

    private string ResolveOriginalTitleLocked(nint hwnd, string currentTitle)
    {
        if (_lastAppliedTitles.TryGetValue(hwnd, out string? lastApplied) &&
            string.Equals(currentTitle, lastApplied, StringComparison.Ordinal) &&
            _originalTitles.TryGetValue(hwnd, out string? stored))
        {
            return stored;
        }

        string safeTitle = WindowTitleFormatter.ExtractOriginalTitle(currentTitle);
        _originalTitles[hwnd] = safeTitle;
        return safeTitle;
    }

    private static Dictionary<string, string> BuildPlaceholders(
        int pid,
        int slot,
        AccountRegistration? reg,
        string originalTitle = "Roblox",
        string? serverCode = null)
    {
        string accountName = !string.IsNullOrWhiteSpace(reg?.Username) ? reg.Username : string.Empty;
        string displayName = !string.IsNullOrWhiteSpace(reg?.DisplayName) ? reg.DisplayName : accountName;
        string notes = reg?.Notes ?? string.Empty;
        string normalizedServer = NormalizeServerCode(serverCode);

        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Index"] = slot.ToString(),
            ["Account"] = accountName,
            ["AccountName"] = accountName,
            ["DisplayName"] = displayName,
            ["Notes"] = notes,
            ["Server"] = normalizedServer,
            ["ServerCode"] = normalizedServer,
            ["Pid"] = pid.ToString(),
            ["OriginalTitle"] = string.IsNullOrWhiteSpace(originalTitle) ? "Roblox" : originalTitle
        };
    }

    public static string NormalizeServerCode(string? serverCode)
    {
        if (string.IsNullOrWhiteSpace(serverCode) ||
            string.Equals(serverCode.Trim(), "Unknown", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        string iso = RoValraService.NormalizeCountryToIso(serverCode);
        if (iso.Length == 2 && char.IsAsciiLetter(iso[0]) && char.IsAsciiLetter(iso[1]))
        {
            return iso.ToUpperInvariant();
        }

        return string.Empty;
    }

    private int EnsureSlotAssignedLocked(int pid)
    {
        if (_pidSlots.TryGetValue(pid, out int existing))
        {
            return existing;
        }

        var used = _pidSlots.Values.ToHashSet();
        int candidate = 1;
        while (used.Contains(candidate))
        {
            candidate++;
        }

        _pidSlots[pid] = candidate;
        return candidate;
    }

    private void CompactSlotsLocked()
    {
        if (_pidSlots.Count == 0)
        {
            return;
        }

        var ordered = _pidSlots
            .OrderBy(kvp => kvp.Value)
            .ThenBy(kvp => _firstSeenUtc.TryGetValue(kvp.Key, out var started) ? started : DateTimeOffset.MaxValue)
            .ThenBy(kvp => kvp.Key)
            .Select(kvp => kvp.Key)
            .ToList();

        for (int i = 0; i < ordered.Count; i++)
        {
            _pidSlots[ordered[i]] = i + 1;
        }
    }

    private static bool InstancesEqual(IReadOnlyList<RunningRobloxInstance> a, IReadOnlyList<RunningRobloxInstance> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i]) return false;
        }
        return true;
    }

    private IReadOnlyList<ObservedRobloxWindow> ProbeRobloxWindows()
    {
        nint fgHwnd = _interop.GetForegroundWindow();
        var results = new List<ObservedRobloxWindow>();
        var seenPids = new HashSet<int>();
        IReadOnlyList<MonitorInfo>? cachedMonitors = null;

        _interop.EnumWindows((hwnd, _) =>
        {
            if (!_interop.IsWindow(hwnd) || !_interop.IsWindowVisible(hwnd))
            {
                return true;
            }

            _interop.GetWindowThreadProcessId(hwnd, out uint rawPid);
            if (rawPid == 0 || seenPids.Contains((int)rawPid))
            {
                return true;
            }

            string className = _interop.GetClassName(hwnd);
            if (!string.Equals(className, "WINDOWSCLIENT", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!IsRobloxPlayerProcess(rawPid))
            {
                return true;
            }

            seenPids.Add((int)rawPid);
            string title = _interop.GetWindowText(hwnd);
            bool minimized = _interop.IsIconic(hwnd);
            bool focused = hwnd == fgHwnd;
            cachedMonitors ??= _monitorProvider.GetMonitors();
            var monitor = _monitorProvider.GetMonitorFromWindow(hwnd, cachedMonitors);
            results.Add(new ObservedRobloxWindow((int)rawPid, hwnd, title, minimized, focused, monitor));
            return true;
        });

        return results;
    }

    private bool IsRobloxPlayerProcess(uint pid)
    {
        if (pid == 0) return false;
        DateTime now = DateTime.UtcNow;
        if (_robloxPidCache.TryGetValue(pid, out var cached) && cached.ExpiresUtc > now)
        {
            return cached.IsRoblox;
        }

        bool isRoblox = false;
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            string procName = proc.ProcessName;
            for (int i = 0; i < _processNames.Count; i++)
            {
                if (procName.Equals(_processNames[i], StringComparison.OrdinalIgnoreCase))
                {
                    isRoblox = true;
                    break;
                }
            }
        }
        catch
        {
            isRoblox = false;
        }

        if (!isRoblox)
        {
            _robloxPidCache.TryRemove(pid, out _);
            return false;
        }

        if (_robloxPidCache.Count >= 512)
        {
            foreach (var key in _robloxPidCache.Keys.Take(256))
            {
                _robloxPidCache.TryRemove(key, out _);
            }
        }

        _robloxPidCache[pid] = new PidCacheEntry(true, now.Add(PidCacheTtl));
        return true;
    }

    private async Task PollLoopAsync(SemaphoreSlim signal, ManualResetEventSlim pollExitedSignal, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await signal.WaitAsync(PollInterval, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                if (ct.IsCancellationRequested) break;

                try
                {
                    RefreshNow();
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.Warn("RunningInstanceTracker", $"Poll iteration failed: {ex.Message}");
                }
            }
        }
        finally
        {
            try { pollExitedSignal.Set(); } catch (ObjectDisposedException) { }
        }
    }

    private void RaiseSafe<T>(EventHandler<T>? handler, T args)
    {
        if (handler == null) return;
        foreach (EventHandler<T> subscriber in handler.GetInvocationList())
        {
            try
            {
                subscriber(this, args);
            }
            catch (Exception ex)
            {
                _logger.Warn("RunningInstanceTracker", $"Tracker subscriber threw an exception: {ex.Message}");
            }
        }
    }

    private void SignalImmediateRefresh()
    {
        try
        {
            var signal = _refreshSignal;
            if (signal != null && signal.CurrentCount == 0)
            {
                signal.Release();
            }
        }
        catch { }
    }

    private Thread CreateWinEventHookThread(
        TaskCompletionSource<uint> readyTcs,
        ManualResetEventSlim? readySignal,
        TaskCompletionSource hookExitedTcs,
        User32.WinEventDelegate localDelegate,
        GCHandle localHandle,
        CancellationToken stopToken)
    {
        var thread = new Thread(() =>
        {
            nint fgHook = nint.Zero;
            nint destroyHook = nint.Zero;
            nint nameChangeHook = nint.Zero;

            try
            {
                if (stopToken.IsCancellationRequested)
                {
                    readyTcs.TrySetResult(0);
                    try { readySignal?.Set(); } catch (ObjectDisposedException) { }
                    return;
                }

                uint currentTid = _interop.GetCurrentThreadId();

                // Initialize the message queue before publishing thread ID or installing hooks.
                _interop.PeekMessage(out _, nint.Zero, 0, 0, User32.PM_NOREMOVE);

                bool shouldRun;
                lock (_stateLock)
                {
                    shouldRun = _running && !_disposed && !stopToken.IsCancellationRequested &&
                                ReferenceEquals(_winEventDelegate, localDelegate);
                    if (shouldRun)
                    {
                        _hookThreadId = currentTid;
                    }
                }

                readyTcs.TrySetResult(shouldRun ? currentTid : 0);
                try { readySignal?.Set(); } catch (ObjectDisposedException) { }
                if (!shouldRun)
                {
                    return;
                }

                const uint flags = User32.WINEVENT_OUTOFCONTEXT | User32.WINEVENT_SKIPOWNPROCESS;

                fgHook = _interop.SetWinEventHook(
                    User32.EVENT_SYSTEM_FOREGROUND,
                    User32.EVENT_SYSTEM_FOREGROUND,
                    localDelegate,
                    0,
                    0,
                    flags);

                destroyHook = _interop.SetWinEventHook(
                    User32.EVENT_OBJECT_DESTROY,
                    User32.EVENT_OBJECT_DESTROY,
                    localDelegate,
                    0,
                    0,
                    flags);

                nameChangeHook = _interop.SetWinEventHook(
                    User32.EVENT_OBJECT_NAMECHANGE,
                    User32.EVENT_OBJECT_NAMECHANGE,
                    localDelegate,
                    0,
                    0,
                    flags);

                while (!stopToken.IsCancellationRequested && _interop.GetMessage(out var msg, nint.Zero, 0, 0) > 0)
                {
                    _interop.TranslateMessage(ref msg);
                    _interop.DispatchMessage(ref msg);
                }
            }
            catch (Exception ex)
            {
                _logger.Debug("RunningInstanceTracker", $"WinEvent hook loop error: {ex.Message}");
                readyTcs.TrySetResult(0);
                try { readySignal?.Set(); } catch (ObjectDisposedException) { }
            }
            finally
            {
                if (fgHook != nint.Zero) _interop.UnhookWinEvent(fgHook);
                if (destroyHook != nint.Zero) _interop.UnhookWinEvent(destroyHook);
                if (nameChangeHook != nint.Zero) _interop.UnhookWinEvent(nameChangeHook);
                if (localHandle.IsAllocated) localHandle.Free();

                lock (_stateLock)
                {
                    if (ReferenceEquals(_winEventDelegate, localDelegate)) _winEventDelegate = null;
                    if (_delegateHandle == localHandle) _delegateHandle = default;
                    if (_hookThreadId != 0 && ReferenceEquals(_hookThread, Thread.CurrentThread))
                    {
                        _hookThread = null;
                        _hookThreadId = 0;
                    }
                }

                hookExitedTcs.TrySetResult();
            }
        })
        {
            IsBackground = true,
            Name = "BaBaBooeyStrap.InstanceTrackerHook"
        };

        return thread;
    }

    private void HandleWinEvent(
        nint hWinEventHook,
        uint eventType,
        nint hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        try
        {
            if (eventType == User32.EVENT_SYSTEM_FOREGROUND)
            {
                SignalImmediateRefresh();
                return;
            }

            if ((eventType == User32.EVENT_OBJECT_DESTROY || eventType == User32.EVENT_OBJECT_NAMECHANGE) &&
                hwnd != nint.Zero &&
                idObject == User32.OBJID_WINDOW &&
                idChild == User32.CHILDID_SELF)
            {
                bool isKnown;
                lock (_stateLock)
                {
                    isKnown = _currentInstances.Any(i => i.WindowHandle == hwnd) || _originalTitles.ContainsKey(hwnd);
                }

                if (isKnown)
                {
                    SignalImmediateRefresh();
                }
            }
        }
        catch { }
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed) return;
            _disposed = true;
        }

        Stop();
        GC.SuppressFinalize(this);
    }

    public async ValueTask DisposeAsync()
    {
        lock (_stateLock)
        {
            if (_disposed) return;
            _disposed = true;
        }

        await StopAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}
