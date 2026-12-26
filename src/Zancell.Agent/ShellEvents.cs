using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Zancell.Windows;
using static Zancell.Windows.Native;

namespace Zancell.Agent;

internal sealed unsafe partial class ShellEvents : IDisposable
{
    internal const uint Layout = App + 22, BarLost = App + 23, OrderChanged = App + 24;
    private static nint _target, _bar, _tray;
    private static bool _foregroundFull;
    private nint _windows, _geometry, _foreground, _lifetime;
    public nint Bar => _bar;

    public void Start(nint target, nint fixture = 0)
    {
        Dispose();
        _target = target;
        nint bar = fixture != 0 ? fixture : FindWindowW("Shell_TrayWnd", null);
        if (bar == 0) return;
        _bar = bar;
        _tray = FindWindowExW(bar, 0, "TrayNotifyWnd", null);
        uint thread = GetWindowThreadProcessId(bar, out uint process);
        if (thread == 0 || process == 0) return;
        // The off-screen bar shares our UI thread. Only observe destruction
        // there, so presenting an indicator cannot trigger another layout.
        _lifetime = SetWinEventHook(0x8001, fixture != 0 ? 0x8001u : 0x8004u, 0, &Changed, process, thread, 0);
        if (fixture != 0) return;
        _geometry = SetWinEventHook(0x800b, 0x800b, 0, &Changed, process, thread, 2);
        _windows = SetWinEventHook(0x8002, 0x8003, 0, &Changed, 0, 0, 2);
        _foreground = SetWinEventHook(3, 3, 0, &Changed, 0, 0, 2);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Changed(nint hook, uint evt, nint window, int obj, int child, uint thread, uint time)
    {
        if (window == 0 || _target == 0) return;
        if (evt == 0x8001) // EVENT_OBJECT_DESTROY precedes TaskbarCreated by seconds.
        {
            if (window == _bar && obj == 0 && child == 0) PostMessageW(_target, BarLost, 0, window);
            return;
        }
        if (evt == 0x8004) // EVENT_OBJECT_REORDER
        {
            if (obj == 0) PostMessageW(_target, OrderChanged);
            return;
        }
        if (evt == 3)
        {
            bool full = IsFullScreen(window);
            if (_foregroundFull == full)
            {
                if (!full) PostMessageW(_target, OrderChanged);
                return;
            }
            _foregroundFull = full;
        }
        else if (evt is 0x8002 or 0x8003 && window == _bar && obj == 0 && child == 0)
        {
            PostMessageW(_target, Layout);
            return;
        }
        else if (evt == 0x800b)
        {
            if (window != _bar && window != _tray) return;
        }
        else if (obj != 0 || child != 0 || GetParent(window) != 0 ||
                 (GetWindowLongPtrW(window, -20) & ToolWindow) != 0 ||
                 GetWindowRect(window, out var r) == 0 || r.Width < 80 || r.Height < 32) return;
        PostMessageW(_target, Layout);
    }

    internal static bool IsFullScreen(nint window) =>
        window != 0 && window != _bar && window != GetShellWindow() &&
        GetWindowRect(window, out var bounds) != 0 && bounds.Left == 0 && bounds.Top == 0 &&
        bounds.Right == GetSystemMetrics(0) && bounds.Bottom == GetSystemMetrics(1);

    [LibraryImport("user32.dll")] private static partial nint GetShellWindow();
    [LibraryImport("user32.dll")] private static partial nint GetWindowLongPtrW(nint window, int index);

    public void Dispose()
    {
        _target = _bar = _tray = 0;
        _foregroundFull = false;
        if (_lifetime != 0) UnhookWinEvent(_lifetime);
        if (_windows != 0) UnhookWinEvent(_windows);
        if (_geometry != 0) UnhookWinEvent(_geometry);
        if (_foreground != 0) UnhookWinEvent(_foreground);
        _lifetime = _windows = _geometry = _foreground = 0;
    }

    [LibraryImport("user32.dll")] private static partial nint SetWinEventHook(uint from, uint to, nint module,
        delegate* unmanaged[Stdcall]<nint, uint, nint, int, int, uint, uint, void> callback, uint process, uint thread, uint flags);
    [LibraryImport("user32.dll")] private static partial int UnhookWinEvent(nint hook);
}
