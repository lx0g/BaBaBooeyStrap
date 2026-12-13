using System.ComponentModel;
using System.Runtime.InteropServices;

namespace BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

public readonly record struct NativeWindowRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

/// <summary>
/// Genuine Win32 <c>STATIC</c>/<c>WS_OVERLAPPEDWINDOW</c> test window wrapper for E2E window
/// tracking, tiling, borderless manipulation, and R4 Companion HUD docking tests without launching Roblox.
/// </summary>
public sealed class E2eNativeTestWindow : IDisposable
{
    private const int WS_OVERLAPPEDWINDOW = 0x00CF0000;
    private const int WS_CAPTION = 0x00C00000;
    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;
    private const int SW_SHOW = 5;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    private nint _hwnd;
    private int _disposed;

    public nint Hwnd
    {
        get
        {
            ThrowIfDisposed();
            return _hwnd;
        }
    }

    public int ProcessId { get; }

    public bool IsVisible => Volatile.Read(ref _disposed) == 0 && _hwnd != nint.Zero && IsWindowVisibleNative(_hwnd);

    public E2eNativeTestWindow(
        string title = "BaBaBooeyStrap_E2E_Window",
        int x = 100,
        int y = 100,
        int width = 640,
        int height = 480,
        bool visible = true,
        bool overlapped = true)
    {
        int style = overlapped ? WS_OVERLAPPEDWINDOW : WS_CAPTION;
        _hwnd = CreateWindowExW(
            dwExStyle: 0,
            lpClassName: "STATIC",
            lpWindowName: title ?? string.Empty,
            dwStyle: style,
            X: x,
            Y: y,
            nWidth: width,
            nHeight: height,
            hWndParent: nint.Zero,
            hMenu: nint.Zero,
            hInstance: nint.Zero,
            lpParam: nint.Zero);

        if (_hwnd == nint.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to create Win32 E2E test window.");
        }

        _ = GetWindowThreadProcessId(_hwnd, out uint pid);
        ProcessId = checked((int)pid);

        if (visible)
        {
            ShowWindow(activate: false);
        }
    }

    public void MoveResize(int x, int y, int width, int height)
    {
        ThrowIfDisposed();
        if (!SetWindowPos(_hwnd, nint.Zero, x, y, width, height, SWP_NOZORDER | SWP_NOACTIVATE))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to move/resize Win32 E2E test window.");
        }
    }

    public void SetTitle(string title)
    {
        ThrowIfDisposed();
        if (!SetWindowTextW(_hwnd, title ?? string.Empty))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to set Win32 E2E test window title.");
        }
    }

    public string GetTitle()
    {
        ThrowIfDisposed();
        int len = GetWindowTextLengthW(_hwnd);
        if (len <= 0)
        {
            return string.Empty;
        }

        char[] buffer = new char[len + 1];
        int copied = GetWindowTextW(_hwnd, buffer, buffer.Length);
        return copied > 0 ? new string(buffer, 0, copied) : string.Empty;
    }

    public void ShowWindow(bool activate = false)
    {
        ThrowIfDisposed();
        _ = ShowWindowNative(_hwnd, activate ? SW_SHOW : SW_SHOWNOACTIVATE);
    }

    public void HideWindow()
    {
        ThrowIfDisposed();
        _ = ShowWindowNative(_hwnd, SW_HIDE);
    }

    public NativeWindowRect GetWindowRect()
    {
        ThrowIfDisposed();
        if (!GetWindowRectNative(_hwnd, out RECT rect))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to query Win32 E2E test window RECT.");
        }

        return new NativeWindowRect(rect.Left, rect.Top, rect.Right, rect.Bottom);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        nint handle = _hwnd;
        _hwnd = nint.Zero;
        if (handle != nint.Zero)
        {
            _ = DestroyWindow(handle);
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0 || _hwnd == nint.Zero, this);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(
        int dwExStyle,
        string lpClassName,
        string lpWindowName,
        int dwStyle,
        int X,
        int Y,
        int nWidth,
        int nHeight,
        nint hWndParent,
        nint hMenu,
        nint hInstance,
        nint lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        nint hWnd,
        nint hWndInsertAfter,
        int X,
        int Y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll", EntryPoint = "ShowWindow")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowNative(nint hWnd, int nCmdShow);

    [DllImport("user32.dll", EntryPoint = "IsWindowVisible")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisibleNative(nint hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowRect", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRectNative(nint hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowTextW(nint hWnd, string lpString);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(nint hWnd);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(nint hWnd, [Out] char[] lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);
}
