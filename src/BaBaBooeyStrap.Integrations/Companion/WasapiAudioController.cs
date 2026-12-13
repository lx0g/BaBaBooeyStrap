using System.Runtime.InteropServices;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.Logging;

namespace BaBaBooeyStrap.Integrations.Companion;

public interface IAudioSessionControlHandle
{
    int Pid { get; }
    string SessionInstanceId { get; }
    bool GetMute();
    void SetMute(bool muted);
}

public interface IAudioSessionProvider
{
    IReadOnlyList<IAudioSessionControlHandle> GetActiveRenderSessions(CancellationToken ct = default);
}

public sealed class WasapiAudioController : IWasapiAudioController
{
    private readonly IAudioSessionProvider _sessionProvider;
    private readonly object _sync = new();
    private readonly HashSet<string> _autoMuted = new(StringComparer.Ordinal);

    public WasapiAudioController()
        : this(new CoreAudioSessionProvider())
    {
    }

    public WasapiAudioController(IAudioSessionProvider sessionProvider)
    {
        _sessionProvider = sessionProvider ?? throw new ArgumentNullException(nameof(sessionProvider));
    }

    public Task SetProcessMutedAsync(int pid, bool muted, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pid);
        return Task.Run(() =>
        {
            lock (_sync)
            {
                VisitSessions((process, id, session) =>
                {
                    if (process != pid) return;
                    session.SetMute(muted);
                    _autoMuted.Remove(id);
                }, ct);
            }
        }, ct);
    }

    public Task<bool?> IsProcessMutedAsync(int pid, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pid);
        return Task.Run(() =>
        {
            bool? muted = null;
            lock (_sync)
            {
                VisitSessions((process, _, session) =>
                {
                    if (process != pid) return;
                    bool current = session.GetMute();
                    muted = (muted ?? true) && current;
                }, ct);
            }
            return muted;
        }, ct);
    }

    public Task EnforceFocusAutoMuteAsync(int? focusedRobloxPid, IReadOnlyCollection<int> allRobloxPids,
        bool autoMuteEnabled, CancellationToken ct = default) => Task.Run(() =>
    {
        ArgumentNullException.ThrowIfNull(allRobloxPids);
        lock (_sync)
        {
            if (!autoMuteEnabled && _autoMuted.Count == 0) return;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            VisitSessions((pid, sessionId, session) =>
            {
                seen.Add(sessionId);
                bool shouldMute = autoMuteEnabled && pid != focusedRobloxPid && allRobloxPids.Contains(pid);
                if (shouldMute)
                {
                    if (!session.GetMute())
                    {
                        session.SetMute(true);
                        _autoMuted.Add(sessionId);
                    }
                }
                else if (_autoMuted.Contains(sessionId))
                {
                    session.SetMute(false);
                    _autoMuted.Remove(sessionId);
                }
            }, ct);
            _autoMuted.IntersectWith(seen);
        }
    }, ct);

    private void VisitSessions(Action<int, string, IAudioSessionControlHandle> visit, CancellationToken ct)
    {
        var sessions = _sessionProvider.GetActiveRenderSessions(ct);
        for (int i = 0; i < sessions.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var session = sessions[i];
            if (session.Pid <= 0) continue;

            string safeId = string.IsNullOrWhiteSpace(session.SessionInstanceId)
                ? $"pid:{session.Pid}:idx:{i}"
                : session.SessionInstanceId;

            try
            {
                visit(session.Pid, safeId, session);
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
            {
                Logger.Current.Debug("WasapiAudioController", $"Skipped audio session '{safeId}' for PID {session.Pid}: {ex.Message}");
            }
        }
    }

    private sealed class CoreAudioSessionHandle(int pid, string sessionInstanceId, bool initialMuted, Action<bool> applyMute)
        : IAudioSessionControlHandle
    {
        private bool _muted = initialMuted;
        public int Pid { get; } = pid;
        public string SessionInstanceId { get; } = sessionInstanceId;
        public bool GetMute() => _muted;
        public void SetMute(bool muted)
        {
            applyMute(muted);
            _muted = muted;
        }
    }

    private sealed class CoreAudioSessionProvider : IAudioSessionProvider
    {
        public IReadOnlyList<IAudioSessionControlHandle> GetActiveRenderSessions(CancellationToken ct = default)
        {
            var results = new List<IAudioSessionControlHandle>();
            IMMDeviceEnumerator? enumerator = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new DeviceEnumerator();
                enumerator.EnumAudioEndpoints(0, 1, out var devices);
                try
                {
                    devices.GetCount(out uint count);
                    for (uint d = 0; d < count; d++)
                    {
                        ct.ThrowIfCancellationRequested();
                        IMMDevice? device = null;
                        try
                        {
                            devices.Item(d, out device);
                            CollectDeviceSessions(device, d, results, ct);
                        }
                        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
                        {
                            Logger.Current.Debug("WasapiAudioController", $"Skipping audio endpoint #{d}: {ex.Message}");
                        }
                        finally
                        {
                            if (device != null)
                            {
                                Marshal.ReleaseComObject(device);
                            }
                        }
                    }
                }
                finally
                {
                    if (devices != null)
                    {
                        Marshal.ReleaseComObject(devices);
                    }
                }
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
            {
                Logger.Current.Debug("WasapiAudioController", $"Audio endpoint enumeration unavailable: {ex.Message}");
            }
            finally
            {
                if (enumerator != null)
                {
                    Marshal.ReleaseComObject(enumerator);
                }
            }

            return results;
        }

        private static void CollectDeviceSessions(
            IMMDevice device,
            uint deviceIndex,
            List<IAudioSessionControlHandle> results,
            CancellationToken ct)
        {
            var iid = typeof(IAudioSessionManager2).GUID;
            device.Activate(ref iid, 23, IntPtr.Zero, out var manager);
            try
            {
                manager.GetSessionEnumerator(out var sessions);
                try
                {
                    sessions.GetCount(out int count);
                    for (int i = 0; i < count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        sessions.GetSession(i, out var session);
                        try
                        {
                            var control = (IAudioSessionControl2)session;
                            control.GetProcessId(out int pid);
                            if (pid <= 0) continue;

                            control.GetSessionInstanceIdentifier(out string? rawSessionId);
                            string sessionId = string.IsNullOrWhiteSpace(rawSessionId)
                                ? $"pid:{pid}:dev:{deviceIndex}:sess:{i}"
                                : rawSessionId;

                            var volume = (ISimpleAudioVolume)session;
                            volume.GetMute(out bool currentMute);

                            int capturedPid = pid;
                            string capturedId = sessionId;
                            results.Add(new CoreAudioSessionHandle(capturedPid, capturedId, currentMute, targetMute =>
                            {
                                ApplyComMuteForSession(capturedPid, capturedId, targetMute);
                            }));
                        }
                        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
                        {
                            Logger.Current.Debug("WasapiAudioController", $"Skipping session #{i} on endpoint #{deviceIndex}: {ex.Message}");
                        }
                        finally
                        {
                            if (session != null)
                            {
                                Marshal.ReleaseComObject(session);
                            }
                        }
                    }
                }
                finally
                {
                    if (sessions != null)
                    {
                        Marshal.ReleaseComObject(sessions);
                    }
                }
            }
            finally
            {
                if (manager != null)
                {
                    Marshal.ReleaseComObject(manager);
                }
            }
        }

        private static void ApplyComMuteForSession(int targetPid, string targetSessionId, bool muted)
        {
            IMMDeviceEnumerator? enumerator = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new DeviceEnumerator();
                enumerator.EnumAudioEndpoints(0, 1, out var devices);
                try
                {
                    devices.GetCount(out uint count);
                    for (uint d = 0; d < count; d++)
                    {
                        IMMDevice? device = null;
                        try
                        {
                            devices.Item(d, out device);
                            var iid = typeof(IAudioSessionManager2).GUID;
                            device.Activate(ref iid, 23, IntPtr.Zero, out var manager);
                            try
                            {
                                manager.GetSessionEnumerator(out var sessions);
                                try
                                {
                                    sessions.GetCount(out int sessionCount);
                                    for (int i = 0; i < sessionCount; i++)
                                    {
                                        sessions.GetSession(i, out var session);
                                        try
                                        {
                                            var control = (IAudioSessionControl2)session;
                                            control.GetProcessId(out int pid);
                                            if (pid != targetPid) continue;

                                            control.GetSessionInstanceIdentifier(out string? rawSessionId);
                                            string sessionId = string.IsNullOrWhiteSpace(rawSessionId)
                                                ? $"pid:{pid}:dev:{d}:sess:{i}"
                                                : rawSessionId;

                                            if (string.Equals(sessionId, targetSessionId, StringComparison.Ordinal))
                                            {
                                                ((ISimpleAudioVolume)session).SetMute(muted, IntPtr.Zero);
                                                return;
                                            }
                                        }
                                        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
                                        {
                                        }
                                        finally
                                        {
                                            if (session != null)
                                            {
                                                Marshal.ReleaseComObject(session);
                                            }
                                        }
                                    }
                                }
                                finally
                                {
                                    if (sessions != null)
                                    {
                                        Marshal.ReleaseComObject(sessions);
                                    }
                                }
                            }
                            catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
                            {
                            }
                            finally
                            {
                                if (manager != null)
                                {
                                    Marshal.ReleaseComObject(manager);
                                }
                            }
                        }
                        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
                        {
                        }
                        finally
                        {
                            if (device != null)
                            {
                                Marshal.ReleaseComObject(device);
                            }
                        }
                    }
                }
                finally
                {
                    if (devices != null)
                    {
                        Marshal.ReleaseComObject(devices);
                    }
                }
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
            {
                Logger.Current.Debug("WasapiAudioController", $"Failed to apply COM mute for PID {targetPid}: {ex.Message}");
            }
            finally
            {
                if (enumerator != null)
                {
                    Marshal.ReleaseComObject(enumerator);
                }
            }
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class DeviceEnumerator { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator { void EnumAudioEndpoints(int flow, uint state, out IMMDeviceCollection devices); }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection { void GetCount(out uint count); void Item(uint i, out IMMDevice device); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice { void Activate(ref Guid iid, uint context, IntPtr parameters, out IAudioSessionManager2 manager); }
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        void GetAudioSessionControl(); void GetSimpleAudioVolume();
        void GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        void GetCount(out int count);
        void GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        void GetState(); void GetDisplayName(); void SetDisplayName();
        void GetIconPath(); void SetIconPath(); void GetGroupingParam(); void SetGroupingParam();
        void RegisterAudioSessionNotification(); void UnregisterAudioSessionNotification();
        void GetSessionIdentifier();
        void GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string? identifier);
        void GetProcessId(out int pid);
    }
    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        void SetMasterVolume(float level, IntPtr context); void GetMasterVolume(out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, IntPtr context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
