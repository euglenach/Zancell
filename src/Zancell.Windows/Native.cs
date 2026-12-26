using System.Runtime.InteropServices;

namespace Zancell.Windows;

[StructLayout(LayoutKind.Sequential)]
public struct Point(int x, int y)
{
    public int X = x, Y = y;
}

[StructLayout(LayoutKind.Sequential)]
public struct Rect(int left, int top, int right, int bottom)
{
    public int Left = left, Top = top, Right = right, Bottom = bottom;
    public readonly int Width => Right - Left;
    public readonly int Height => Bottom - Top;
    public readonly bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
}

[StructLayout(LayoutKind.Sequential)]
public struct MessageData
{
    public nint Window;
    public uint Id;
    public nuint WParam;
    public nint LParam;
    public uint Time;
    public Point Cursor;
    public uint Private;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct Paint
{
    public nint Dc;
    public int Erase;
    public Rect Area;
    public int Restore, Update;
    public fixed byte Reserved[32];
}

public static unsafe partial class Native
{
    public const uint App = 0x8000, Close = 0x10, Destroy = 2, DpiChanged = 0x02e0;
    public const uint Popup = 0x80000000, Child = 0x40000000, Visible = 0x10000000;
    public const uint NoActivate = 0x08000000, ToolWindow = 0x80, Layered = 0x80000;
    public const uint NoZOrder = 4, NoFocus = 0x10, Show = 0x40;
    public const int DefaultPosition = unchecked((int)0x80000000);
    private const string User = "user32.dll", Gdi = "gdi32.dll";
    private const StringMarshalling Utf16 = StringMarshalling.Utf16;

    public static int Low(nint l) => unchecked((short)l);
    public static int High(nint l) => unchecked((short)(l >> 16));
    public static int Px(int dip, uint dpi) => (int)Math.Round(dip * dpi / 96d);
    public static nint Instance => GetModuleHandleW(null);
    [LibraryImport("kernel32.dll", StringMarshalling = Utf16)]
    public static partial nint GetModuleHandleW(string? module);
    [LibraryImport(User, StringMarshalling = Utf16, SetLastError = true)]
    public static partial nint CreateWindowExW(uint extended, string cls, string? title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [LibraryImport(User)] public static partial int DestroyWindow(nint window);
    [LibraryImport(User)] public static partial int IsWindow(nint window);
    [LibraryImport(User)] public static partial int IsWindowVisible(nint window);
    [LibraryImport(User)] public static partial int IsIconic(nint window);
    [LibraryImport(User)] public static partial int ShowWindow(nint window, int command);
    [LibraryImport(User)] public static partial int UpdateWindow(nint window);
    [LibraryImport(User)] public static partial int SetWindowPos(nint window, nint after, int x, int y, int cx, int cy, uint flags);
    [LibraryImport(User)] public static partial int GetClientRect(nint window, out Rect rect);
    [LibraryImport(User)] public static partial int GetWindowRect(nint window, out Rect rect);
    [LibraryImport(User)] public static partial int ScreenToClient(nint window, ref Point point);
    [LibraryImport(User)] public static partial int ClientToScreen(nint window, ref Point point);
    [LibraryImport(User)] public static partial uint GetDpiForWindow(nint window);
    [LibraryImport(User)] public static partial uint GetDpiForSystem();
    [LibraryImport(User)] public static partial int GetCursorPos(out Point p);
    [LibraryImport(User)] public static partial nint SetFocus(nint window);
    [LibraryImport(User)] public static partial nint GetFocus();
    [LibraryImport(User)] public static partial int SetForegroundWindow(nint window);
    [LibraryImport(User)] public static partial nint GetForegroundWindow();
    [LibraryImport(User)] public static partial int AllowSetForegroundWindow(uint process);
    [LibraryImport(User)] public static partial uint GetWindowThreadProcessId(nint window, out uint pid);
    [LibraryImport(User)] public static partial nint GetParent(nint window);
    [LibraryImport(User)] public static partial int GetSystemMetrics(int index);
    [LibraryImport(User)] public static partial uint GetSysColor(int index);
    [LibraryImport(User)] public static partial nint GetSysColorBrush(int index);
    [LibraryImport(User)] public static partial int InvalidateRect(nint window, Rect* area, int erase);
    [LibraryImport(User)] public static partial nint BeginPaint(nint window, out Paint info);
    [LibraryImport(User)] public static partial int EndPaint(nint window, in Paint info);
    [LibraryImport(User)] public static partial nint GetDC(nint window);
    [LibraryImport(User)] public static partial int ReleaseDC(nint window, nint dc);
    [LibraryImport(User)] public static partial nint LoadCursorW(nint instance, nint name);
    [LibraryImport(User)] public static partial nint LoadIconW(nint instance, nint name);
    [LibraryImport(User)] public static partial nint SetCursor(nint cursor);
    [LibraryImport(User)] public static partial nint GetActiveWindow();
    [LibraryImport(User)] public static partial short GetKeyState(int key);
    [LibraryImport(User)] public static partial uint GetDoubleClickTime();
    [LibraryImport(User)] public static partial int IsDialogMessageW(nint window, ref MessageData msg);
    [LibraryImport(User)] public static partial int GetMessageW(out MessageData msg, nint window, uint first, uint last);
    [LibraryImport(User)] public static partial int TranslateMessage(in MessageData msg);
    [LibraryImport(User)] public static partial nint DispatchMessageW(in MessageData msg);
    [LibraryImport(User)] public static partial int PostMessageW(nint window, uint msg, nuint w = 0, nint l = 0);
    [LibraryImport(User)] public static partial nint SendMessageW(nint window, uint msg, nuint w = 0, nint l = 0);
    [LibraryImport(User)] public static partial nint DefWindowProcW(nint window, uint msg, nuint w, nint l);
    [LibraryImport(User)] public static partial void PostQuitMessage(int code);
    [LibraryImport(User)] public static partial nuint SetTimer(nint window, nuint id, uint ms, nint callback);
    [LibraryImport(User)] public static partial int KillTimer(nint window, nuint id);
    [LibraryImport(User, StringMarshalling = Utf16)] public static partial uint RegisterWindowMessageW(string name);
    [LibraryImport(User, StringMarshalling = Utf16)] public static partial nint FindWindowW(string cls, string? title);
    [LibraryImport(User, StringMarshalling = Utf16)] public static partial nint FindWindowExW(nint parent, nint after, string cls, string? title);
    [LibraryImport(User, StringMarshalling = Utf16)] public static partial int SetWindowTextW(nint hwnd, string title);
    [LibraryImport(User)] public static partial int GetWindowTextW(nint hwnd, char* title, int capacity);
    [LibraryImport(User, StringMarshalling = Utf16)] public static partial int MessageBoxW(nint hwnd, string text, string title, uint type);
    [LibraryImport(User)] public static partial nint CreatePopupMenu();
    [LibraryImport(User, StringMarshalling = Utf16)] public static partial int AppendMenuW(nint menu, uint flags, nuint id, string? label);
    [LibraryImport(User)] public static partial uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint owner, nint options);
    [LibraryImport(User)] public static partial int DestroyMenu(nint menu);

    [LibraryImport(Gdi)] public static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport(Gdi)] public static partial int DeleteDC(nint dc);
    [LibraryImport(Gdi)] public static partial int DeleteObject(nint obj);
    [LibraryImport(Gdi)] public static partial nint SelectObject(nint dc, nint handle);
    [LibraryImport(Gdi)] public static partial uint SetTextColor(nint dc, uint color);
    [LibraryImport(Gdi)] public static partial uint SetBkColor(nint dc, uint color);
    [LibraryImport(Gdi)] public static partial int SetBkMode(nint dc, int mode);
    [LibraryImport(Gdi)] public static partial nint CreateSolidBrush(uint color);
    [LibraryImport(Gdi, StringMarshalling = Utf16)]
    public static partial nint CreateFontW(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline,
        uint strikeout, uint charset, uint outputPrecision, uint clipPrecision, uint quality, uint pitch, string face);
    [LibraryImport(Gdi)] public static partial int GdiFlush();
    [LibraryImport(Gdi)] public static partial int BitBlt(nint dest, int x, int y, int width, int height,
        nint source, int sx, int sy, uint op);
}
