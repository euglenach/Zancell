using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static Zancell.Windows.Native;

namespace Zancell.Windows;

// Window instances and their dispatch table belong to the process UI thread.
public abstract unsafe partial class Window
{
    private static readonly Dictionary<nint, Window> Windows = [];
    private readonly ConcurrentQueue<Action> _work = new();
    private nint _handle;
    public nint Handle => Volatile.Read(ref _handle);
    private const uint DispatchWork = App + 77;

    protected void Create(string cls, string title, uint style, uint exStyle, int width, int height,
        nint parent = 0, int x = DefaultPosition, int y = DefaultPosition)
    {
        fixed (char* name = cls)
        {
            WindowClass wc = new()
            {
                Size = (uint)sizeof(WindowClass), WndProc = &Dispatch, Instance = Instance,
                ClassName = name, Cursor = LoadCursorW(0, 32512),
                Icon = LoadIconW(Instance, 32512), SmallIcon = LoadIconW(Instance, 32512)
            };
            if (RegisterClassExW(in wc) == 0 && Marshal.GetLastPInvokeError() != 1410)
                throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        nint hwnd = CreateWindowExW(exStyle, cls, title, style, x, y, width, height, parent, 0, Instance, 0);
        if (hwnd == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        Windows[hwnd] = this;
        Volatile.Write(ref _handle, hwnd);
    }

    public void Post(Action action)
    {
        nint h = Handle;
        if (h == 0) return;
        _work.Enqueue(action);
        PostMessageW(h, DispatchWork);
    }

    public int Run()
    {
        int status;
        MessageData data;
        while ((status = GetMessageW(out data, 0, 0, 0)) > 0)
        {
            if (Intercept(ref data)) continue;
            TranslateMessage(in data);
            DispatchMessageW(in data);
        }
        return status < 0 ? 1 : (int)data.WParam;
    }

    protected virtual bool Intercept(ref MessageData data) => false;
    protected abstract nint Process(uint message, nuint w, nint l);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint Dispatch(nint hwnd, uint message, nuint w, nint l)
    {
        if (!Windows.TryGetValue(hwnd, out var target)) return DefWindowProcW(hwnd, message, w, l);
        try
        {
            if (message == DispatchWork)
            {
                while (target._work.TryDequeue(out var action)) action();
                return 0;
            }
            return target.Process(message, w, l);
        }
        catch (Exception ex)
        {
            Diagnostics.Fault(ex);
            PostQuitMessage(1);
            return 0;
        }
        finally
        {
            if (message == 0x82) // WM_NCDESTROY, including a parent destroyed by the shell
            {
                Windows.Remove(hwnd);
                Volatile.Write(ref target._handle, 0);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowClass
    {
        public uint Size, Style;
        public delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint> WndProc;
        public int ClassBytes, WindowBytes;
        public nint Instance, Icon, Cursor, Background, Menu;
        public char* ClassName;
        public nint SmallIcon;
    }
    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial ushort RegisterClassExW(in WindowClass wc);
}

public static class Diagnostics
{
    public static string DataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zancell", "Data");

    public static void Fault(Exception error)
    {
        try
        {
            string dir = DataFolder;
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "failures.log");
            if (new FileInfo(file) is { Exists: true, Length: > 65536 }) File.Move(file, file + ".old", true);
            File.AppendAllText(file, $"{DateTimeOffset.UtcNow:O} {error.GetType().Name} {error.HResult:X8} {error.StackTrace}\n");
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { }
    }
}
