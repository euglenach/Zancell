using System.Runtime.InteropServices;
using Zancell.Core;
using Zancell.Core.Localization;
using Zancell.Windows;
using static Zancell.Windows.Native;

namespace Zancell.Agent;

internal sealed unsafe partial class IndicatorWindow(bool child, Action<Point> menu, WindowMetrics? metrics = null) : Window, IDisposable
{
    private Rect[] _hitAreas = [];
    private nint _tooltip;
    public bool Shown => Handle != 0 && IsWindowVisible(Handle) != 0;
    public bool ChildMode => child;
    public int PaintCount { get; private set; }

    public bool Present(TaskbarArea area, Indicator[] rows, LocalizationService text, bool light)
    {
        if (rows.Length is 0 or > 12 || IsWindow(area.Bar) == 0 || GetDpiForWindow(area.Bar) != area.Dpi)
            return Hide();
        if (GetWindowRect(area.Bar, out var actual) == 0 || !actual.Equals(area.Bounds)) return Hide();
        using var frame = new IndicatorStrip(rows, text, area.Dpi, light);
        var image = frame.Image;
        if (area.Place(image.Width, image.Height) is not Point screen) return Hide();

        var local = screen;
        nint parent = child ? area.Bar : 0;
        if (child)
        {
            if (AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(), GetWindowDpiAwarenessContext(parent)) == 0 ||
                ScreenToClient(parent, ref local) == 0) return Hide();
        }
        if (Handle != 0 && (IsWindow(Handle) == 0 || GetParent(Handle) != parent)) Dispose();
        if (Handle == 0)
            Create("Zancell.Indicator", "", child ? Child : Popup, Layered | ToolWindow | NoActivate,
                image.Width, image.Height, parent, local.X, local.Y);

        if (SetWindowPos(Handle, child ? 0 : -1, local.X, local.Y, image.Width, image.Height, NoFocus) == 0)
            return Hide();
        var size = new Point(image.Width, image.Height);
        Point origin = default;
        uint blend = 0x01ff0000; // AC_SRC_OVER, constant alpha 255, AC_SRC_ALPHA
        if (UpdateLayeredWindow(Handle, 0, null, &size, image.Dc, &origin, 0, &blend, 2) == 0 ||
            GetWindowRect(Handle, out var rect) == 0 || rect.Left != screen.X || rect.Top != screen.Y ||
            rect.Width != size.X || rect.Height != size.Y)
            return Hide();

        // UpdateLayeredWindow copied the pixels. Keep only the input geometry between frames.
        _hitAreas = frame.HitAreas;
        PaintCount++;
        SetTooltips(rows, text);
        ShowWindow(Handle, 4);
        return Shown;
    }

    // A taskbar activation can move the shell above an otherwise valid overlay.
    // Leave unrelated windows (menus, notifications, other applications) alone.
    public bool CoveredByBar(nint bar)
    {
        if (child || !Shown || _hitAreas.Length == 0 || GetWindowRect(Handle, out var bounds) == 0) return false;
        var first = _hitAreas[0];
        int x = bounds.Left + (first.Left + first.Right) / 2;
        int y = bounds.Top + (first.Top + first.Bottom) / 2;
        // POINT is two consecutive 32-bit coordinates, passed by value on Windows x64.
        return WindowFromPoint((long)(uint)x | ((long)y << 32)) == bar;
    }

    public bool RestoreOrder(nint bar)
    {
        if (!CoveredByBar(bar)) return true;
        const uint noMoveOrSize = 3, noOwnerReorder = 0x200;
        return SetWindowPos(Handle, -1, 0, 0, 0, 0, NoFocus | noMoveOrSize | noOwnerReorder) != 0;
    }

    private bool IsIndicator(int x, int y)
    {
        foreach (var hit in _hitAreas)
            if (hit.Contains(x, y)) return true;
        return false;
    }

    private void SetTooltips(Indicator[] rows, LocalizationService text)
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
                    Area = _hitAreas[i], Text = str
                };
                SendMessageW(_tooltip, 0x432, 0, (nint)(&info)); // TTM_ADDTOOLW copies the string.
            }
        }
    }

    public bool Hide()
    {
        if (Handle != 0) ShowWindow(Handle, 0);
        return false;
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
                return IsIndicator(p.X, p.Y) ? 1 : -1;
            case 0x205:
                if (IsIndicator(Low(l), High(l)) && GetCursorPos(out var pos) != 0) menu(pos);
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
        _hitAreas = [];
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

    [LibraryImport("user32.dll")] private static partial nint WindowFromPoint(long point);
    [LibraryImport("user32.dll")] private static partial int UpdateLayeredWindow(nint hwnd, nint screen, Point* position,
        Point* size, nint sourceDc, Point* source, uint key, uint* blend, uint flags);
    [LibraryImport("user32.dll")] private static partial nint GetThreadDpiAwarenessContext();
    [LibraryImport("user32.dll")] private static partial nint GetWindowDpiAwarenessContext(nint window);
    [LibraryImport("user32.dll")] private static partial int AreDpiAwarenessContextsEqual(nint a, nint b);
}
