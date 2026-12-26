using System.Runtime.InteropServices;
using static Zancell.Windows.Native;

namespace Zancell.Windows;

public readonly record struct TaskbarArea(nint Bar, Rect Bounds, uint Dpi, Rect[] Occupied, int TrayLeft)
{
    public Point? Place(int width, int height)
    {
        if (width <= 0 || height <= 0 || Dpi == 0 || Bounds.Height < height || Bounds.Width < width ||
            TrayLeft <= Bounds.Left || TrayLeft > Bounds.Right || Occupied.Length == 0) return null;
        int margin = Px(6, Dpi);
        int right = TrayLeft - margin;
        // Use the rightmost free interval. Include other non-shell widgets as occupied space.
        foreach (Rect r in Occupied.OrderByDescending(r => r.Right))
        {
            if (r.Top >= Bounds.Bottom || r.Bottom <= Bounds.Top || r.Width <= 0 || r.Left >= TrayLeft) continue;
            if (right - width >= r.Right + margin) break;
            right = Math.Min(right, r.Left - margin);
        }
        return right - width < Bounds.Left + margin ? null
            : new Point(right - width, Bounds.Top + (Bounds.Height - height) / 2);
    }

    public static TaskbarArea? Read()
    {
        nint bar = FindWindowW("Shell_TrayWnd", null);
        nint tray = FindWindowExW(bar, 0, "TrayNotifyWnd", null);
        if (bar == 0 || tray == 0 || IsWindowVisible(bar) == 0 || GetWindowRect(bar, out Rect b) == 0 ||
            GetWindowRect(tray, out Rect t) == 0 || t.Width <= 0 || t.Height <= 0 || b.Width < b.Height ||
            t.Left <= b.Left || t.Right > b.Right || t.Top < b.Top || t.Bottom > b.Bottom ||
            b.Bottom > GetSystemMetrics(1) || b.Top < 0 || b.Right > GetSystemMetrics(0) || b.Left < 0)
            return null;
        var occupied = ShellGeometry.Read(bar, b, t.Left);
        uint dpi = GetDpiForWindow(bar);
        return occupied is { Length: > 0 } && dpi > 0 ? new TaskbarArea(bar, b, dpi, occupied, t.Left) : null;
    }
}

// Read-only UI Automation client on the MTA worker. Cache the three required properties in a single call.
// Slots follow the Windows SDK UIAutomationClient.h interfaces, including the three IUnknown slots.
internal static unsafe partial class ShellGeometry
{
    private static readonly Guid ClassId = new("ff48dba4-60ef-4201-aa87-54103eef594e");
    private static readonly Guid InterfaceId = new("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee");
    private static nint Method(nint obj, int slot) => (*(nint**)obj)[slot];

    private static void Release(nint obj)
    {
        if (obj != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Method(obj, 2))(obj);
    }

    public static Rect[]? Read(nint bar, Rect bounds, int tray)
    {
        if (CoInitializeEx(0, 0) < 0) return null;
        nint automation = 0, root = 0, condition = 0, request = 0, elements = 0;
        try
        {
            if (CoCreateInstance(in ClassId, 0, 1, in InterfaceId, out automation) < 0 ||
                ((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Method(automation, 6))(automation, bar, &root) < 0 ||
                ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Method(automation, 20))(automation, &request) < 0 ||
                ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Method(automation, 21))(automation, &condition) < 0)
                return null;

            for (int property = 30001; property <= 30003; property++)
                if (((delegate* unmanaged[Stdcall]<nint, int, int>)Method(request, 3))(request, property) < 0) return null;

            // IUIAutomationElement.FindAllBuildCache(TreeScope_Descendants)
            var find = (delegate* unmanaged[Stdcall]<nint, int, nint, nint, nint*, int>)Method(root, 8);
            if (find(root, 4, condition, request, &elements) < 0 || elements == 0) return null;
            int count;
            if (((delegate* unmanaged[Stdcall]<nint, int*, int>)Method(elements, 3))(elements, &count) < 0 ||
                count is < 1 or > 4096) return null;
            var read = (delegate* unmanaged[Stdcall]<nint, int, nint*, int>)Method(elements, 4);
            List<Rect> occupied = [];
            bool taskButtons = false, trayButtons = false;
            for (int i = 0; i < count; i++)
            {
                nint item = 0;
                try
                {
                    if (read(elements, i, &item) < 0 || item == 0) return null;
                    Rect r;
                    int pid, type;
                    if (((delegate* unmanaged[Stdcall]<nint, int*, int>)Method(item, 52))(item, &pid) < 0 ||
                        ((delegate* unmanaged[Stdcall]<nint, int*, int>)Method(item, 53))(item, &type) < 0 ||
                        ((delegate* unmanaged[Stdcall]<nint, Rect*, int>)Method(item, 75))(item, &r) < 0)
                        return null;
                    if (pid == Environment.ProcessId || r.Width <= 0 || r.Height <= 0 ||
                        r.Width >= bounds.Width || r.Bottom <= bounds.Top || r.Top >= bounds.Bottom) continue;
                    occupied.Add(r);
                    if (type == 50000)
                    {
                        if (r.Left >= tray) trayButtons = true;
                        else taskButtons = true;
                    }
                }
                finally { Release(item); }
            }
            return taskButtons && trayButtons ? occupied.ToArray() : null;
        }
        finally
        {
            Release(elements);
            Release(request);
            Release(condition);
            Release(root);
            Release(automation);
            CoUninitialize();
        }
    }

    [LibraryImport("ole32.dll")] private static partial int CoInitializeEx(nint reserved, uint flags);
    [LibraryImport("ole32.dll")] private static partial void CoUninitialize();
    [LibraryImport("ole32.dll")] private static partial int CoCreateInstance(in Guid cls, nint outer, uint context,
        in Guid iid, out nint ptr);
}
