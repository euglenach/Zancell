using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Zancell.Windows;

// The shell, notification area and Skia sidebar share the same PNG frames.
public sealed unsafe partial class AppIcon : IDisposable
{
    public nint Handle { get; private set; }
    public bool Light { get; }
    public int Size { get; }

    public AppIcon(bool light, int size)
    {
        Light = light;
        Size = size;
        byte[] png = ReadPng(light, size);
        fixed (byte* data = png)
            Handle = CreateIconFromResourceEx(data, (uint)png.Length, 1, 0x30000, size, size, 0);
        if (Handle == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    public static byte[] ReadPng(bool light, int size)
    {
        string name = light ? "Zancell.OnLight.ico" : "Zancell.ico";
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidDataException(name);
        // Both bundled ICOs are ordered by size. Prefer an exact match (the 16/20 px
        // artwork is simplified), otherwise downsample the next larger frame.
        Span<byte> entry = stackalloc byte[16];
        stream.ReadExactly(entry[..6]);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(entry[4..]);
        for (int i = 0; i < count; i++)
        {
            stream.ReadExactly(entry);
            int width = entry[0] == 0 ? 256 : entry[0];
            if (width < size && i + 1 < count) continue;
            byte[] png = new byte[BinaryPrimitives.ReadInt32LittleEndian(entry[8..])];
            stream.Position = BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]);
            stream.ReadExactly(png);
            return png;
        }
        throw new InvalidDataException(name);
    }

    public void Dispose()
    {
        if (Handle != 0) DestroyIcon(Handle);
        Handle = 0;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint CreateIconFromResourceEx(byte* data, uint length, int icon, uint version,
        int width, int height, uint flags);
    [LibraryImport("user32.dll")] private static partial int DestroyIcon(nint icon);
}
