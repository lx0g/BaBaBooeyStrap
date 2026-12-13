using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Integrations.Window;
using Microsoft.Win32.SafeHandles;

namespace BaBaBooeyStrap.Integrations.Companion;

public interface IProcessErgonomicsInterop
{
    bool TryApplyPriorityAndEcoQoS(int pid, ProcessPriorityClass priority, bool ecoQoS, out int win32Error);
}

public sealed class ProcessErgonomicsService : IProcessErgonomicsService
{
    private sealed record SavedBorderlessState(uint Style, uint ExStyle, User32.RECT Bounds);

    private readonly IProcessErgonomicsInterop _interop;
    private readonly IWin32WindowInterop _windowInterop;
    private readonly ConcurrentDictionary<nint, SavedBorderlessState> _savedWindowStates = new();

    public ProcessErgonomicsService()
        : this(null, null)
    {
    }

    public ProcessErgonomicsService(
        IProcessErgonomicsInterop? interop,
        IWin32WindowInterop? windowInterop = null)
    {
        _interop = interop ?? new Win32ProcessErgonomicsInterop();
        _windowInterop = windowInterop ?? new Win32WindowInterop();
    }

    public Task ApplyProcessProfileAsync(int pid, ProcessPriorityClass priority, bool ecoQoS, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pid);
        if (!Enum.IsDefined(priority) || priority == ProcessPriorityClass.RealTime)
        {
            throw new ArgumentOutOfRangeException(nameof(priority));
        }

        if (!_interop.TryApplyPriorityAndEcoQoS(pid, priority, ecoQoS, out int win32Error))
        {
            throw new Win32Exception(win32Error);
        }

        return Task.CompletedTask;
    }

    public Task<bool> SetWindowTopmostAsync(nint hWnd, bool topmost, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (hWnd == nint.Zero || !_windowInterop.IsWindow(hWnd))
        {
            return Task.FromResult(false);
        }

        nint insertAfter = topmost ? User32.HWND_TOPMOST : User32.HWND_NOTOPMOST;
        bool ok = _windowInterop.SetWindowPos(
            hWnd,
            insertAfter,
            0,
            0,
            0,
            0,
            User32.SWP_NOMOVE | User32.SWP_NOSIZE | User32.SWP_NOACTIVATE);
        return Task.FromResult(ok);
    }

    public Task<bool> SetWindowBorderlessAsync(nint hWnd, bool borderless, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (hWnd == nint.Zero || !_windowInterop.IsWindow(hWnd))
        {
            return Task.FromResult(false);
        }

        if (borderless)
        {
            if (_windowInterop.IsZoomed(hWnd) || _windowInterop.IsIconic(hWnd))
            {
                _windowInterop.ShowWindow(hWnd, User32.SW_RESTORE);
            }

            uint style = unchecked((uint)_windowInterop.GetWindowLongPtr(hWnd, User32.GWL_STYLE).ToInt64());
            uint exStyle = unchecked((uint)_windowInterop.GetWindowLongPtr(hWnd, User32.GWL_EXSTYLE).ToInt64());

            if (_windowInterop.GetWindowRect(hWnd, out User32.RECT bounds) && bounds.Width > 0 && bounds.Height > 0)
            {
                _savedWindowStates.TryAdd(hWnd, new SavedBorderlessState(style, exStyle, bounds));
            }

            const uint removeStyle = User32.WS_CAPTION | User32.WS_THICKFRAME | User32.WS_MINIMIZEBOX | User32.WS_MAXIMIZEBOX | User32.WS_SYSMENU;
            const uint removeExStyle = User32.WS_EX_DLGMODALFRAME | User32.WS_EX_CLIENTEDGE | User32.WS_EX_STATICEDGE | User32.WS_EX_WINDOWEDGE;

            uint newStyle = (style & ~removeStyle) | User32.WS_POPUP;
            uint newExStyle = exStyle & ~removeExStyle;

            _windowInterop.SetWindowLongPtr(hWnd, User32.GWL_STYLE, unchecked((nint)newStyle));
            _windowInterop.SetWindowLongPtr(hWnd, User32.GWL_EXSTYLE, unchecked((nint)newExStyle));

            User32.RECT monitorRect = _windowInterop.GetMonitorRectFromWindow(hWnd);
            bool applied = _windowInterop.SetWindowPos(
                hWnd,
                nint.Zero,
                monitorRect.Left,
                monitorRect.Top,
                monitorRect.Width,
                monitorRect.Height,
                User32.SWP_FRAMECHANGED | User32.SWP_NOZORDER | User32.SWP_SHOWWINDOW);

            return Task.FromResult(applied);
        }

        if (_savedWindowStates.TryRemove(hWnd, out var saved))
        {
            _windowInterop.SetWindowLongPtr(hWnd, User32.GWL_STYLE, unchecked((nint)saved.Style));
            _windowInterop.SetWindowLongPtr(hWnd, User32.GWL_EXSTYLE, unchecked((nint)saved.ExStyle));
            bool restored = _windowInterop.SetWindowPos(
                hWnd,
                nint.Zero,
                saved.Bounds.Left,
                saved.Bounds.Top,
                saved.Bounds.Width,
                saved.Bounds.Height,
                User32.SWP_FRAMECHANGED | User32.SWP_NOZORDER | User32.SWP_SHOWWINDOW);
            return Task.FromResult(restored);
        }

        uint currentStyle = unchecked((uint)_windowInterop.GetWindowLongPtr(hWnd, User32.GWL_STYLE).ToInt64());
        const uint restoreStyleMask = User32.WS_CAPTION | User32.WS_THICKFRAME | User32.WS_SYSMENU | User32.WS_MINIMIZEBOX | User32.WS_MAXIMIZEBOX;
        uint fallbackStyle = (currentStyle & ~User32.WS_POPUP) | restoreStyleMask;
        _windowInterop.SetWindowLongPtr(hWnd, User32.GWL_STYLE, unchecked((nint)fallbackStyle));

        bool ok = _windowInterop.SetWindowPos(
            hWnd,
            nint.Zero,
            0,
            0,
            0,
            0,
            User32.SWP_FRAMECHANGED | User32.SWP_NOZORDER | User32.SWP_NOMOVE | User32.SWP_NOSIZE | User32.SWP_SHOWWINDOW);
        return Task.FromResult(ok);
    }

    private sealed class Win32ProcessErgonomicsInterop : IProcessErgonomicsInterop
    {
        private const uint ProcessSetInformationAccess = 0x0200;
        private const int ProcessPowerThrottlingClass = 4;
        private const uint ExecutionSpeedMask = 1u;
        private const int ErrorNotSupported = 50;

        [StructLayout(LayoutKind.Sequential)]
        private struct PowerThrottlingState
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, int pid);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetProcessInformation(
            SafeProcessHandle handle,
            int informationClass,
            ref PowerThrottlingState info,
            uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetPriorityClass(SafeProcessHandle handle, uint priority);

        public bool TryApplyPriorityAndEcoQoS(int pid, ProcessPriorityClass priority, bool ecoQoS, out int win32Error)
        {
            using var handle = OpenProcess(ProcessSetInformationAccess, false, pid);
            if (handle.IsInvalid)
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }

            if (!SetPriorityClass(handle, (uint)priority))
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }

            var state = new PowerThrottlingState
            {
                Version = 1,
                ControlMask = ExecutionSpeedMask,
                StateMask = ecoQoS ? ExecutionSpeedMask : 0u
            };

            if (!SetProcessInformation(handle, ProcessPowerThrottlingClass, ref state, (uint)Marshal.SizeOf<PowerThrottlingState>()))
            {
                int err = Marshal.GetLastWin32Error();
                if (!ecoQoS && err == ErrorNotSupported)
                {
                    Logger.Current.Debug("ProcessErgonomicsService", $"EcoQoS disable returned ERROR_NOT_SUPPORTED for PID {pid}; continuing.");
                    win32Error = 0;
                    return true;
                }

                win32Error = err;
                return false;
            }

            win32Error = 0;
            return true;
        }
    }
}
