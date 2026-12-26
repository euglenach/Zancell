using System.ComponentModel;
using System.Runtime.InteropServices;
using static Zancell.Windows.Native;

namespace Zancell.Windows;

public sealed unsafe partial class Dib : IDisposable
{
    private readonly nint _initial, _bitmap;
    public nint Dc { get; private set; }
    public nint Pixels { get; }
    public int Width { get; }
    public int Height { get; }
    public Span<uint> Buffer => new((void*)Pixels, Width * Height);

    public Dib(int width, int height)
    {
        if (width <= 0 || height <= 0 || (long)width * height > 64 * 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(width));
        Width = width;
        Height = height;
        Dc = CreateCompatibleDC(0);
        Header info = new() { Size = 40, Width = width, Height = -height, Planes = 1, Bits = 32 };
        _bitmap = CreateDIBSection(Dc, in info, 0, out nint bits, 0, 0);
        if (_bitmap == 0 || Dc == 0)
        {
            Dispose();
            throw new Win32Exception();
        }
        Pixels = bits;
        _initial = SelectObject(Dc, _bitmap);
    }

    public void Dispose()
    {
        if (Dc == 0) return;
        if (_initial != 0) SelectObject(Dc, _initial);
        if (_bitmap != 0) DeleteObject(_bitmap);
        DeleteDC(Dc);
        Dc = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int XRes, YRes;
        public uint Used, Important, Color;
    }

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateDIBSection(nint dc, in Header info, uint usage, out nint bits, nint section, uint offset);
}
