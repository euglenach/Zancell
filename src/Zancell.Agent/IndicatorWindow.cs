using System.ComponentModel;
using System.Runtime.InteropServices;
using Zancell.Core;
using Zancell.Core.Localization;
using Zancell.Windows;
using static Zancell.Windows.Native;

namespace Zancell.Agent;

internal enum TaskbarMode { Auto, Child, Overlay }

internal sealed unsafe partial class IndicatorWindow(TaskbarMode mode, Action<Point> menu, Action<string> openDevice,
    WindowMetrics? metrics = null) : Window, IDisposable
{
    private IndicatorStrip? _frame;
    private Indicator[] _rows = [];
    private string? _pressedDevice;
    private nint _tooltip;
    public bool Shown => Handle != 0 && IsWindowVisible(Handle) != 0;
    public bool ChildMode { get; private set; } = mode != TaskbarMode.Overlay;
    public int PaintCount { get; private set; }

    public bool Present(TaskbarArea area, Indicator[] rows, LocalizationService text, bool light)
    {
        if (rows.Length is 0 or > 12 || IsWindow(area.Bar) == 0 || GetDpiForWindow(area.Bar) != area.Dpi)
            return Hide();
        if (GetWindowRect(area.Bar, out var actual) == 0 || !actual.Equals(area.Bounds)) return Hide();
        if (Handle != 0 && (IsWindow(Handle) == 0 || GetParent(Handle) != (ChildMode ? area.Bar : 0))) Dispose();
        var frame = new IndicatorStrip(rows, text, area.Dpi, light);
        try
        {
            var image = frame.Image;
            if (area.Place(image.Width, image.Height) is not Point screen) return Hide();
            if (!Position(area.Bar, screen, image))
            {
                if (!ChildMode || mode != TaskbarMode.Auto || IsWindow(area.Bar) == 0) return Hide();
                // Keep this fallback until the shell is recreated. Never reparent a live window.
                Dispose();
                ChildMode = false;
                if (!Position(area.Bar, screen, image)) return Hide();
            }
            if (_frame is { HoveredRow: >= 0 } && GetCursorPos(out var cursor) != 0 && ScreenToClient(Handle, ref cursor) != 0)
                frame.SetHover(frame.HitTest(cursor.X, cursor.Y));
            if (!Upload(image) ||
                GetWindowRect(Handle, out var rect) == 0 || rect.Left != screen.X || rect.Top != screen.Y ||
                rect.Width != image.Width || rect.Height != image.Height)
                return Hide();

            // Publish hit targets together with the pixels that reached the window.
            _frame?.Dispose();
            _frame = frame;
            _rows = rows;
            SetTooltips(rows, frame.HitAreas, text);
            ShowWindow(Handle, 4);
            return Shown;
        }
        finally
        {
            if (frame != _frame) frame.Dispose();
        }
    }

    private bool Position(nint bar, Point location, Dib image)
    {
        if (ChildMode && (AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(), GetWindowDpiAwarenessContext(bar)) == 0 ||
            ScreenToClient(bar, ref location) == 0)) return false;
        if (Handle == 0)
        {
            try
            {
                Create("Zancell.Indicator", "", ChildMode ? Child : Popup, Layered | ToolWindow | NoActivate,
                    image.Width, image.Height, ChildMode ? bar : 0, location.X, location.Y);
            }
            catch (Win32Exception) when (ChildMode && mode == TaskbarMode.Auto) { return false; }
        }
        return SetWindowPos(Handle, ChildMode ? 0 : -1, location.X, location.Y, image.Width, image.Height, NoFocus) != 0;
    }

    private bool Upload(Dib image)
    {
        var size = new Point(image.Width, image.Height);
        Point origin = default;
        uint blend = 0x01ff0000; // AC_SRC_OVER, constant alpha 255, AC_SRC_ALPHA
        if (UpdateLayeredWindow(Handle, 0, null, &size, image.Dc, &origin, 0, &blend, 2) == 0) return false;
        PaintCount++;
        if (metrics != null) metrics.Frames++;
        return true;
    }

    private void Hover(int index)
    {
        if (_frame is not { } frame || frame.HoveredRow == index) return;
        if (frame.HoveredRow < 0)
        {
            var track = new MouseTrack { Size = (uint)sizeof(MouseTrack), Flags = 2, Window = Handle }; // TME_LEAVE
            if (TrackMouseEvent(ref track) == 0) return;
        }
        int old = frame.HoveredRow;
        frame.SetHover(index);
        if (!Upload(frame.Image)) frame.SetHover(old);
    }

    // A taskbar activation can move the shell above an otherwise valid overlay.
    // Leave unrelated windows (menus, notifications, other applications) alone.
    public bool CoveredByBar(nint bar)
    {
        if (ChildMode || _frame == null || !Shown || GetWindowRect(Handle, out var bounds) == 0) return false;
        var first = _frame.HitAreas[0];
        int x = bounds.Left + (first.Left + first.Right) / 2;
        int y = bounds.Top + (first.Top + first.Bottom) / 2;
        // POINT is two consecutive 32-bit coordinates, passed by value on Windows x64.
        var hit = WindowFromPoint((long)(uint)x | ((long)y << 32));
        if (hit == bar) return true;
        if (hit == Handle || hit == 0 || GetAncestor(hit, 2) != bar) return false; // GA_ROOT excludes owned popups.
        GetWindowThreadProcessId(hit, out uint owner);
        return GetWindowThreadProcessId(bar, out uint shell) != 0 && owner == shell;
    }

    public bool RestoreOrder(nint bar)
    {
        if (!CoveredByBar(bar)) return true;
        const uint noMoveOrSize = 3, noOwnerReorder = 0x200;
        return SetWindowPos(Handle, -1, 0, 0, 0, 0, NoFocus | noMoveOrSize | noOwnerReorder) != 0;
    }

    private string? DeviceAt(int x, int y)
    {
        int index = _frame?.HitTest(x, y) ?? -1;
        return index < 0 ? null : _rows[index].Device.Id;
    }

    private void SetTooltips(Indicator[] rows, Rect[] hitAreas, LocalizationService text)
    {
        if (_tooltip != 0) DestroyWindow(_tooltip);
        _tooltip = CreateWindowExW(ToolWindow | NoActivate | 8, "tooltips_class32", null,
            Popup | 1 | 2, 0, 0, 0, 0, Handle, 0, Instance, 0);
        if (_tooltip == 0) return;
        SendMessageW(_tooltip, 0x418, 0, 460);
        for (int i = 0; i < rows.Length; i++)
        {
            var r = rows[i];
            var label = text.Format(nameof(Strings.Reading), text.Label(r), text.Percent(r.Device.Percent));
            var lines = new List<string> { label, text.Status(r) };
            if (r.Device.Stale && r.Device.ObservedAt is DateTimeOffset at)
                lines.Add(text.Format(nameof(Strings.LastSeen), at.ToLocalTime()));
            fixed (char* str = string.Join(Environment.NewLine, lines))
            {
                Tool info = new()
                {
                    Size = (uint)sizeof(Tool), Flags = 0x10, Owner = Handle, Id = (nuint)(i + 1),
                    Area = hitAreas[i], Text = str
                };
                SendMessageW(_tooltip, 0x432, 0, (nint)(&info)); // TTM_ADDTOOLW copies the string.
            }
        }
    }

    public bool Hide()
    {
        ReleaseFrame();
        if (Handle != 0) ShowWindow(Handle, 0);
        return false;
    }

    private void ReleaseFrame()
    {
        _pressedDevice = null;
        _frame?.Dispose();
        _frame = null;
        _rows = [];
    }

    protected override nint Process(uint message, nuint w, nint l)
    {
        switch (message)
        {
            case 0x0f: // WM_PAINT, distinct from presenting a new layered bitmap
                if (metrics != null) metrics.Paints++;
                break;
            case 0x21: return 3; // MA_NOACTIVATE
            case 0x84:
                var p = new Point(Low(l), High(l));
                ScreenToClient(Handle, ref p);
                return DeviceAt(p.X, p.Y) != null ? 1 : -1;
            case 0x200: // WM_MOUSEMOVE
                Hover(_frame?.HitTest(Low(l), High(l)) ?? -1);
                return 0;
            case 0x2a3: // WM_MOUSELEAVE
                Hover(-1);
                return 0;
            case 0x201: // WM_LBUTTONDOWN
                _pressedDevice = DeviceAt(Low(l), High(l));
                return 0;
            case 0x202: // WM_LBUTTONUP
                var id = _pressedDevice;
                _pressedDevice = null;
                if (id != null && id == DeviceAt(Low(l), High(l))) openDevice(id);
                return 0;
            case 0x1f: // WM_CANCELMODE
            case 0x215: // WM_CAPTURECHANGED
                _pressedDevice = null;
                break;
            case 0x82: // WM_NCDESTROY, including a destroyed taskbar parent
                ReleaseFrame();
                break;
            case 0x205:
                if (DeviceAt(Low(l), High(l)) != null && GetCursorPos(out var pos) != 0) menu(pos);
                return 0;
            case DpiChanged:
                Hide();
                return 0;
        }
        return DefWindowProcW(Handle, message, w, l);
    }

    public void Dispose()
    {
        if (_tooltip != 0 && IsWindow(_tooltip) != 0) DestroyWindow(_tooltip);
        _tooltip = 0;
        if (Handle != 0 && IsWindow(Handle) != 0) DestroyWindow(Handle);
        ReleaseFrame();
        ChildMode = mode != TaskbarMode.Overlay;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseTrack
    {
        public uint Size, Flags;
        public nint Window;
        public uint HoverTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Tool
    {
        public uint Size, Flags;
        public nint Owner;
        public nuint Id;
        public Rect Area;
        public nint Instance;
        public char* Text;
        public nint Param, Reserved;
    }

    [LibraryImport("user32.dll")] private static partial int TrackMouseEvent(ref MouseTrack track);
    [LibraryImport("user32.dll")] private static partial nint GetAncestor(nint window, uint flags);
    [LibraryImport("user32.dll")] private static partial nint WindowFromPoint(long point);
    [LibraryImport("user32.dll")] private static partial int UpdateLayeredWindow(nint hwnd, nint screen, Point* position,
        Point* size, nint sourceDc, Point* source, uint key, uint* blend, uint flags);
    [LibraryImport("user32.dll")] private static partial nint GetThreadDpiAwarenessContext();
    [LibraryImport("user32.dll")] private static partial nint GetWindowDpiAwarenessContext(nint window);
    [LibraryImport("user32.dll")] private static partial int AreDpiAwarenessContextsEqual(nint a, nint b);
}
