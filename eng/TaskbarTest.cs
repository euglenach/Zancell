using System;
using System.Runtime.InteropServices;

// Only send messages to the windows of the test process.
public static class ZancellWindowTest
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int left, top, right, bottom; }
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect bounds);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(long xy);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeoutW(IntPtr h, uint message,
        IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern uint RegisterWindowMessageW(string msg);
    [DllImport("user32.dll")] public static extern int GetGuiResources(IntPtr process, int flags);

    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    public static int Monitors() => GetSystemMetrics(80);
    public static IntPtr ShellBar() => FindWindowExW(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null);
    public static int Displays(uint pid)
    {
        int count = 0;
        var bar = ShellBar();
        foreach (var parent in new[] { IntPtr.Zero, bar })
        {
            var h = IntPtr.Zero;
            while ((h = FindWindowExW(parent, h, "Zancell.Indicator", null)) != IntPtr.Zero)
                if (Owner(h) == pid && IsWindowVisible(h)) count++;
            if (bar == IntPtr.Zero) break;
        }
        return count;
    }

    public static IntPtr Find(uint pid, bool child, string name)
    {
        IntPtr bar = child ? FindWindowExW(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null) : IntPtr.Zero;
        IntPtr h = IntPtr.Zero;
        while ((h = FindWindowExW(bar, h, name, null)) != IntPtr.Zero)
        {
            GetWindowThreadProcessId(h, out uint owner);
            if (owner == pid && ((name != "Zancell.Indicator" && name != "#32768") || IsWindowVisible(h))) return h;
        }
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MenuInfo
    {
        public int Size;
        public Rect Bounds;
        public IntPtr Menu, Popup;
        public uint Focus;
    }
    [DllImport("user32.dll")] static extern bool GetMenuBarInfo(IntPtr h, int id, int index, ref MenuInfo info);
    [DllImport("user32.dll")] static extern int GetMenuItemCount(IntPtr menu);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern int GetMenuStringW(IntPtr menu, int item, System.Text.StringBuilder text, int length, uint flags);

    public static string[] MenuItems(IntPtr popup)
    {
        var info = new MenuInfo { Size = Marshal.SizeOf<MenuInfo>() };
        if (!GetMenuBarInfo(popup, -4, 0, ref info) || info.Menu == IntPtr.Zero) return Array.Empty<string>();
        var names = new string[Math.Max(0, GetMenuItemCount(info.Menu))];
        var label = new System.Text.StringBuilder(256);
        for (int i = 0; i < names.Length; ++i)
        {
            int length = GetMenuStringW(info.Menu, i, label, label.Capacity, 0x400);
            names[i] = length > 0 ? label.ToString() : "";
        }
        return names;
    }

    public static Rect Bounds(IntPtr handle) { GetWindowRect(handle, out Rect bounds); return bounds; }
    static IntPtr Send(IntPtr h, uint msg, int w, int l)
    {
        if (SendMessageTimeoutW(h, msg, (IntPtr)w, (IntPtr)l, 2, 1800, out IntPtr result) == IntPtr.Zero)
            throw new TimeoutException();
        return result;
    }

    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr window, uint message, IntPtr w, IntPtr l);
    public static bool TrayMenu(IntPtr agent, bool list) =>
        PostMessageW(agent, 0x8001, (IntPtr)1, (IntPtr)(list ? 0x202 : 0x205));

    public static string[] InspectMenu(uint pid, IntPtr agent)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            do
            {
                System.Threading.Thread.Sleep(25);
                IntPtr popup = Find(pid, false, "#32768");
                if (popup == IntPtr.Zero) continue;
                var labels = MenuItems(popup);
                if (labels.Length != 0) return labels;
            } while (timer.ElapsedMilliseconds < 1600);
            throw new TimeoutException("No visible menu belonging to the test Agent.");
        }
        finally
        {
            CancelMenu(agent);
            timer.Restart();
            while (Find(pid, false, "#32768") != IntPtr.Zero)
            {
                if (timer.ElapsedMilliseconds > 1000) throw new TimeoutException("Menu did not close on Esc.");
                System.Threading.Thread.Sleep(15);
            }
        }
    }

    public static bool OpenMenu(IntPtr indicator, int x, int y) =>
        PostMessageW(indicator, 0x205, IntPtr.Zero, (IntPtr)((y << 16) | x));
    public static void LeftClick(IntPtr indicator, int x, int y, int releaseX)
    {
        Send(indicator, 0x201, 1, (y << 16) | x);
        Send(indicator, 0x202, 0, (y << 16) | releaseX);
    }
    public static void HoverAndLeave(IntPtr indicator, int x, int y)
    {
        // Exercise the isolated indicator without moving the desktop cursor.
        Send(indicator, 0x200, 0, (y << 16) | x);
        Send(indicator, 0x2a3, 0, 0);
    }
    // Deliver Esc inside the test agent’s own modal menu loop without injecting global keyboard input.
    public static bool CancelMenu(IntPtr h) => PostMessageW(h, 0x100, (IntPtr)27, (IntPtr)0x10001);
    public static bool Settings(IntPtr h) => PostMessageW(h, 0x8005, IntPtr.Zero, IntPtr.Zero);
    public static bool Updates(IntPtr h, uint pid) =>
        h != IntPtr.Zero && (h == Find(pid, false, "Zancell.Measure.Agent") || h == Find(pid, false, "Zancell.Demo")) &&
        PostMessageW(h, 0x8006, IntPtr.Zero, IntPtr.Zero);
    public static bool Close(IntPtr h) => PostMessageW(h, 0x0010, IntPtr.Zero, IntPtr.Zero);
    [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr window, IntPtr rect, IntPtr region, uint flags);
    // Layered windows retain their UpdateLayeredWindow surface and may have no
    // update region even after invalidation. Exercise their WM_PAINT branch directly.
    public static void LayeredPaint(IntPtr h) => Send(h, 0x0F, 0, 0);
    public static bool Repaint(IntPtr h) => h != IntPtr.Zero &&
        RedrawWindow(h, IntPtr.Zero, IntPtr.Zero, 0x103); // RDW_INVALIDATE | RDW_INTERNALPAINT | RDW_UPDATENOW
    public static long Metric(IntPtr h, int key) => Send(h, 0x8020, key, 0).ToInt64();
    public static void DelayLayout(IntPtr h) => Send(h, 0x8021, 0, 0);
    public static void DestroyTestBar(IntPtr h) => Send(h, 0x8023, 0, 0);
    public static void DemoReceiver(IntPtr h, bool connected) => Send(h, 0x8022, connected ? 1 : 0, 0);
    public static IntPtr TestIndicator(IntPtr agent, uint pid, bool child)
    {
        if (!child) return Find(pid, false, "Zancell.Indicator");
        var bar = (IntPtr)Metric(agent, 11);
        if (bar == IntPtr.Zero || Owner(bar) != pid) return IntPtr.Zero;
        var indicator = FindWindowExW(bar, IntPtr.Zero, "Zancell.Indicator", null);
        return indicator != IntPtr.Zero && Owner(indicator) == pid && IsWindowVisible(indicator)
            ? indicator : IntPtr.Zero;
    }
    public static void DisplayChanged(IntPtr h) => Send(h, 0x7E, 32, 0);
    public static uint Owner(IntPtr h) { GetWindowThreadProcessId(h, out uint pid); return pid; }
    public static IntPtr BenchmarkSettings() =>
        FindWindowExW(IntPtr.Zero, IntPtr.Zero, "Zancell.Measure.Settings", null);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr target,
        int x, int y, int width, int height, uint flags);
    public static bool LowerTestOverlay(uint pid, IntPtr overlay)
    {
        if (overlay == IntPtr.Zero || overlay != Find(pid, false, "Zancell.Indicator")) return false;
        return SetWindowPos(overlay, (IntPtr)(-2), 0, 0, 0, 0, 0x213); // HWND_NOTOPMOST, no focus/resize/move
    }
    public static void CheckOrder(IntPtr h) => Send(h, 0x8018, 0, 0);

    public static bool RaiseTestBar(IntPtr host, uint pid)
    {
        if (host == IntPtr.Zero || host != Find(pid, false, "Zancell.Measure.Agent")) return false;
        var bar = (IntPtr)Metric(host, 11);
        if (bar == IntPtr.Zero || bar == ShellBar() || Owner(bar) != pid) return false;
        return SetWindowPos(bar, (IntPtr)(-1), 0, 0, 0, 0, 0x213);
    }

    public static bool ResizeTestBar(IntPtr host, uint pid, int width)
    {
        if (host == IntPtr.Zero || host != Find(pid, false, "Zancell.Measure.Agent")) return false;
        var bar = (IntPtr)Metric(host, 11);
        if (bar == IntPtr.Zero || Owner(bar) != pid || bar == ShellBar()) return false;
        var r = Bounds(bar);
        return SetWindowPos(bar, IntPtr.Zero, 0, 0, width, r.bottom - r.top, 0x16);
    }
    public static bool Shorten(IntPtr h)
    {
        var r = Bounds(h);
        return SetWindowPos(h, IntPtr.Zero, 0, 0, r.right - r.left, (int)((r.bottom - r.top) * 0.81), 0x16);
    }
    public static bool Scroll(IntPtr h, int delta)
    {
        var r = Bounds(h);
        int x = r.right - 70, y = r.bottom - 80;
        return PostMessageW(h, 0x20A, (IntPtr)(delta << 16), (IntPtr)((y << 16) | (x & 65535)));
    }

    public static void Rebuild(IntPtr h) => Send(h, RegisterWindowMessageW("TaskbarCreated"), 0, 0);
    public static void Power(IntPtr h, bool resume) => Send(h, 0x218, resume ? 18 : 4, 0);
    public static int Hit(IntPtr h, int x, int y) => (int)Send(h, 0x84, 0, (x & 65535) | (y << 16));
    public static bool At(IntPtr h, int x, int y) => WindowFromPoint((long)(uint)x | ((long)y << 32)) == h;
}
