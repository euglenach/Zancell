using SkiaSharp;
using Zancell.Core;
using Zancell.Windows;

namespace Zancell.Settings.Ui;

internal sealed record Palette(SKColor Background, SKColor Surface, SKColor Edge, SKColor Ink,
    SKColor Muted, SKColor Accent, SKColor Warning, SKColor Field, SKColor Hover, SKColor Selected, SKColor Positive)
{
    private static SKColor Rgb(uint color) => new(color | 0xff000000);
    private static SKColor System(int index)
    {
        uint bgr = Native.GetSysColor(index);
        return new SKColor((byte)bgr, (byte)(bgr >> 8), (byte)(bgr >> 16));
    }

    public static Palette Create(bool light, bool contrast)
    {
        if (contrast) return new(System(5), System(5), System(8), System(8), System(8), System(26),
            System(8), System(5), System(5), System(5), System(8));
        return light
            ? new(Rgb(0xf3f4f6), Rgb(0xffffff), Rgb(0xe3e5ea), Rgb(0x1c2027), Rgb(0x606773),
                Rgb(0x315fd6), Rgb(0xa34112), Rgb(0xf4f5f8), Rgb(0xebeef4), Rgb(0xe5edff), Rgb(0x00755b))
            : new(Rgb(0x151619), Rgb(0x1c1d20), Rgb(0x323438), Rgb(0xf3f4f6), Rgb(0xa8acb6),
                Rgb(0x8caaff), Rgb(0xffb478), Rgb(0x26282d), Rgb(0x303238), Rgb(0x29334d), Rgb(0x79d9b0));
    }

    public static SKColor Swatch(Accent accent, bool light) => Rgb(IndicatorStrip.Foreground(accent, light, false));
}
