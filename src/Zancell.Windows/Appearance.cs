using Microsoft.Win32;
using System.Runtime.InteropServices;
using Zancell.Core;
using static Zancell.Windows.Native;

namespace Zancell.Windows;

public static partial class Appearance
{
    private const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    public static bool Light(Theme theme, bool taskbar = false)
    {
        if (HighContrast)
        {
            uint color = GetSysColor(5);
            return ((color & 255) + (color >> 8 & 255) + (color >> 16 & 255)) > 382;
        }
        if (theme != Theme.System) return theme == Theme.Light;
        using var key = Registry.CurrentUser.OpenSubKey(Personalize);
        return key?.GetValue(taskbar ? "SystemUsesLightTheme" : "AppsUseLightTheme") is 1;
    }

    public static bool HighContrast
    {
        get
        {
            Contrast info = new() { Size = (uint)Marshal.SizeOf<Contrast>() };
            return SystemParametersInfoW(0x42, info.Size, ref info, 0) != 0 && (info.Flags & 1) != 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Contrast { public uint Size, Flags; public nint Scheme; }

    [LibraryImport("user32.dll")]
    private static partial int SystemParametersInfoW(uint action, uint size, ref Contrast value, uint options);
}
