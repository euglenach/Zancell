using System.Runtime.InteropServices;
using Zancell.Core;
using Zancell.Core.Localization;
using static Zancell.Windows.Native;

namespace Zancell.Windows;

// Produce one premultiplied BGRA surface for both UpdateLayeredWindow and the Skia preview.
public sealed partial class IndicatorStrip : IDisposable
{
    private const int Scale = 3;
    private uint[]? _normalCell;
    public Dib Image { get; }
    public Rect[] HitAreas { get; }
    public int HoveredRow { get; private set; } = -1;

    public static uint Foreground(Accent color, bool light, bool low) => (low, color, light) switch
    {
        (true, _, _) => light ? 0xa34112u : 0xffb478u,
        (_, Accent.Blue, _) => light ? 0x315fd6u : 0x8caaffu,
        (_, Accent.Mint, _) => light ? 0x00755bu : 0x75dfbfu,
        (_, Accent.Amber, _) => light ? 0x914900u : 0xffc174u,
        (_, Accent.Pink, _) => light ? 0xa63469u : 0xff9fcdu,
        (_, Accent.Purple, _) => light ? 0x6e46b8u : 0xbda9ffu,
        _ => light ? 0x151619u : 0xf6f7fau
    };

    public IndicatorStrip(Indicator[] rows, LocalizationService text, uint dpi, bool light)
    {
        if (rows.Length == 0 || rows.Length > 32) throw new ArgumentOutOfRangeException(nameof(rows));
        int icon = Px(17, dpi), pad = Px(4, dpi), height = Px(26, dpi);
        int inset = Px(3, dpi), gap = Px(12, dpi) - 2 * inset;
        nint font = CreateFontW(-Px(14, dpi) * Scale, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 4, 0, "Segoe UI");
        try
        {
            using var cell = new Dib(Px(132, dpi) * Scale, height * Scale);
            nint dc = cell.Dc;
            SelectObject(dc, font);
            SetBkMode(dc, 1);
            SetTextColor(dc, 0xffffff);
            string sample = text.Percent(100);
            GetTextExtentPoint32W(dc, sample, sample.Length, out var size);
            int width = icon + pad + (size.X + Scale - 1) / Scale + Px(2, dpi) + 2 * inset;
            Image = new Dib(rows.Length * (width + gap) - gap, height);
            Image.Buffer.Clear();
            HitAreas = new Rect[rows.Length];
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                int left = i * (width + gap);
                HitAreas[i] = new Rect(left, 0, left + width, height);
                cell.Buffer.Clear();
                string value = text.Percent(row.Device.Percent);
                GetTextExtentPoint32W(dc, value, value.Length, out var measured);
                int start = Math.Max(inset * Scale, ((width - icon - pad) * Scale - measured.X) / 2);
                DrawIcon(dc, row.Icon, start, icon * Scale, height * Scale, row.Device.Charging == true,
                    row.Low, row.Device.Stale);
                var box = new Rect(start + (icon + pad) * Scale, 0, (width - inset) * Scale, height * Scale);
                DrawTextW(dc, value, value.Length, ref box, 0x824); // single line, center vertically, no prefix
                GdiFlush();
                uint color = Foreground(row.Options.Color, light, row.Low);
                CopyMask(cell, Image, left, width, color, row.Device.Stale ? 170 : 255);
            }
        }
        finally { DeleteObject(font); }
    }

    private static void CopyMask(Dib cell, Dib target, int offset, int width, uint rgb, int opacity)
    {
        var pixels = cell.Buffer;
        var dest = target.Buffer;
        for (int y = 0; y < target.Height; y++)
        for (int x = 0; x < width; x++)
        {
            int sum = 0;
            for (int j = 0; j < Scale; j++)
            for (int i = 0; i < Scale; i++)
                sum += (int)(pixels[(y * Scale + j) * cell.Width + x * Scale + i] & 255);
            uint a = (uint)((sum * opacity) / (Scale * Scale * 255));
            uint r = (rgb >> 16) * a / 255, g = (rgb >> 8 & 255) * a / 255, b = (rgb & 255) * a / 255;
            // Empty pixels inside the group remain clickable without inheriting the glyph tint.
            dest[y * target.Width + x + offset] = Math.Max(1u, a) << 24 | r << 16 | g << 8 | b;
        }
    }

    public int HitTest(int x, int y)
    {
        for (int i = 0; i < HitAreas.Length; i++)
            if (HitAreas[i].Contains(x, y)) return i;
        return -1;
    }

    // Keep just one unmodified cell so moving between devices never re-rasterizes text or icons.
    public bool SetHover(int index)
    {
        if (index == HoveredRow) return false;
        if (index < -1 || index >= HitAreas.Length) throw new ArgumentOutOfRangeException(nameof(index));
        int width = HitAreas[0].Width, height = Image.Height;
        _normalCell ??= new uint[width * height];
        var pixels = Image.Buffer;
        float radius = height * (5f / 26);
        for (int y = 0; y < height; y++)
        {
            int start = y * Image.Width;
            var original = _normalCell.AsSpan(y * width, width);
            if (HoveredRow >= 0) original.CopyTo(pixels.Slice(start + HitAreas[HoveredRow].Left, width));
            if (index < 0) continue;
            var line = pixels.Slice(start + HitAreas[index].Left, width);
            line.CopyTo(original);
            float dy = Math.Max(0, radius - Math.Min(y, height - 1 - y) - .5f);
            for (int x = 0; x < width; x++)
            {
                float dx = Math.Max(0, radius - Math.Min(x, width - 1 - x) - .5f);
                float coverage = dx > 0 && dy > 0 ? Math.Clamp(radius + .5f - MathF.Sqrt(dx * dx + dy * dy), 0, 1) : 1;
                // Neutral gray behind the premultiplied glyph. Opaque ink is unchanged.
                uint ink = line[x];
                uint alpha = (uint)((255 - (ink >> 24)) * (.28f * coverage) + .5f);
                line[x] = ink + (alpha << 24) + ((alpha + 1) / 2) * 0x010101u;
            }
        }
        HoveredRow = index;
        return true;
    }

    private static void DrawIcon(nint dc, DeviceKind icon, int inset, int size, int height, bool charging, bool low, bool stale)
    {
        int Length(int v) => (v * size + 10) / 20;
        int X(int v) => inset + Length(v);
        int Y(int v) => (height - size) / 2 + Length(v);
        void Line(int x1, int y1, int x2, int y2)
        {
            MoveToEx(dc, X(x1), Y(y1), 0);
            LineTo(dc, X(x2), Y(y2));
        }
        void Box(int a, int b, int c, int d, int radius) =>
            RoundRect(dc, X(a), Y(b), X(c), Y(d), Length(radius), Length(radius));

        nint pen = CreatePen(0, Math.Max(2, size / 12), 0xffffff);
        nint previous = SelectObject(dc, pen), brush = SelectObject(dc, GetStockObject(5));
        switch (icon)
        {
            case DeviceKind.Headphones:
                Arc(dc, X(2), Y(2), X(18), Y(18), X(18), Y(10), X(2), Y(10));
                Line(2, 10, 2, 15); Line(18, 10, 18, 15);
                Box(2, 11, 7, 18, 2); Box(13, 11, 18, 18, 2);
                break;
            case DeviceKind.Mouse:
                Box(4, 1, 16, 19, 12);
                Line(10, 5, 10, 8);
                break;
            case DeviceKind.Keyboard:
                Box(1, 4, 19, 16, 3);
                for (int x = 4; x <= 16; x += 4) Line(x, 8, x + 1, 8);
                Line(6, 12, 14, 12);
                break;
            default:
                Box(3, 3, 17, 17, 5);
                Line(8, 13, 12, 13);
                break;
        }
        if (charging) { Line(21, 4, 19, 9); Line(19, 9, 22, 9); Line(22, 9, 20, 14); }
        if (low) Line(20, 15, 20, 17);
        if (stale) Line(4, 21, 16, 21);
        SelectObject(dc, brush);
        SelectObject(dc, previous);
        DeleteObject(pen);
    }

    public void Dispose() => Image.Dispose();

    [LibraryImport("gdi32.dll")] private static partial nint GetStockObject(int index);
    [LibraryImport("gdi32.dll")] private static partial nint CreatePen(int style, int width, uint rgb);
    [LibraryImport("gdi32.dll")] private static partial int MoveToEx(nint dc, int x, int y, nint old);
    [LibraryImport("gdi32.dll")] private static partial int LineTo(nint dc, int x, int y);
    [LibraryImport("gdi32.dll")] private static partial int RoundRect(nint dc, int x, int y, int x2, int y2, int rx, int ry);
    [LibraryImport("gdi32.dll")] private static partial int Arc(nint dc, int x, int y, int x2, int y2, int sx, int sy, int ex, int ey);
    [LibraryImport("gdi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetTextExtentPoint32W(nint dc, string text, int length, out Point size);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int DrawTextW(nint dc, string text, int count, ref Rect rect, uint format);
}
