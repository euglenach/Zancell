using System.Globalization;
using System.Text;
using SkiaSharp;
using Zancell.Windows;

namespace Zancell.Settings.Ui;

internal enum Glyph { Devices, Appearance, General, Headphones, Mouse, Keyboard, Other,
    Left, Right, Check, Undo, Minus, Plus, More, Arrow, Battery, Warning, Charge, Download }

internal sealed class Painter : IDisposable
{
    private static readonly string[] Shapes =
    [
        "M4 4H11V15H2V6Q2 4 4 4 M6 18H9 M7 15V18 M16 6H19Q22 6 22 9V17Q22 20 19 20H16Q14 20 14 17V9Q14 6 16 6 M18 9V11",
        "M12 3A9 9 0 1 1 12 21A9 9 0 1 1 12 3 M12 3V21 M15 6V18 M18 8V16",
        "M3 6H8 M13 6H21 M3 12H13 M18 12H21 M3 18H6 M11 18H21 M8 6A2 2 0 1 0 12 6A2 2 0 1 0 8 6 M13 12A2 2 0 1 0 17 12A2 2 0 1 0 13 12 M6 18A2 2 0 1 0 10 18A2 2 0 1 0 6 18",
        "M3 16V12A9 9 0 0 1 21 12V16 M5 13H8V21H5Q3 21 3 19V15Q3 13 5 13 M16 13H19Q21 13 21 15V19Q21 21 19 21H16Z",
        "M12 2A7 7 0 0 1 19 9V15A7 7 0 0 1 5 15V9A7 7 0 0 1 12 2 M12 6V10",
        "M2 5H22V19H2Z M5 10H6 M9 10H10 M13 10H14 M17 10H18 M8 15H16",
        "M7 3H17Q20 3 20 6V18Q20 21 17 21H7Q4 21 4 18V6Q4 3 7 3 M10 17H14",
        "M15 6L9 12L15 18", "M9 6L15 12L9 18", "M4 12L10 18L20 6",
        "M4 10A8 8 0 1 1 6 18 M4 4V10H10", "M5 12H19", "M5 12H19 M12 5V19",
        "M5 12H5.2 M12 12H12.2 M19 12H19.2", "M6 9L12 15L18 9",
        "M2 6H19V18H2Z M22 10V14 M6 10V14 M10 10V14",
        "M12 3L22 21H2Z M12 10V14 M12 17V17.1", "M14 2L4 14H11L10 22L20 10H13Z",
        "M12 3V15 M7 10L12 15L17 10 M4 16V19Q4 21 6 21H18Q20 21 20 19V16"
    ];

    private readonly SKPaint _paint = new() { IsAntialias = true, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
    private readonly Dictionary<Glyph, SKPath> _icons = [];
    private readonly Dictionary<(string, bool), SKTypeface> _typefaces = [];
    private readonly Dictionary<(string, bool, float), SKFont> _fonts = [];
    private SKImage? _logo;
    private (bool Light, int Size) _logoKey;
    private SKCanvas _canvas = null!;
    private float _scale;
    public Palette Colors { get; private set; } = Palette.Create(false, false);
    public int Width { get; private set; }
    public int Height { get; private set; }

    public void Begin(SKCanvas canvas, int width, int height, float scale, Palette palette)
    {
        _canvas = canvas;
        Colors = palette;
        Width = (int)(width / scale);
        Height = (int)(height / scale);
        _scale = scale;
        canvas.ResetMatrix();
        canvas.Scale(scale);
        canvas.Clear(palette.Surface);
    }

    private SKPaint Paint(SKColor color, float stroke = 0)
    {
        _paint.Color = color;
        _paint.Style = stroke > 0 ? SKPaintStyle.Stroke : SKPaintStyle.Fill;
        _paint.StrokeWidth = stroke;
        return _paint;
    }

    public void Box(SKRect rect, SKColor color, float radius = 0, float stroke = 0)
    {
        if (radius > 0) _canvas.DrawRoundRect(rect, radius, radius, Paint(color, stroke));
        else _canvas.DrawRect(rect, Paint(color, stroke));
    }

    public void Box(float x, float y, float w, float h, SKColor color, float radius = 0, float stroke = 0) =>
        Box(SKRect.Create(x, y, w, h), color, radius, stroke);
    public void Line(float x1, float y1, float x2, float y2, SKColor color) =>
        _canvas.DrawLine(x1, y1, x2, y2, Paint(color, 1 / _scale));
    public void Dot(float x, float y, float radius, SKColor color, float stroke = 0) =>
        _canvas.DrawCircle(x, y, radius, Paint(color, stroke));
    public void Clip(SKRect rect) { _canvas.Save(); _canvas.ClipRect(rect); }
    public void Restore() => _canvas.Restore();

    public void Logo(SKRect box, bool light)
    {
        int size = (int)Math.Round(box.Width * _scale);
        if (_logo == null || _logoKey != (light, size))
        {
            _logo?.Dispose();
            _logo = SKImage.FromEncodedData(AppIcon.ReadPng(light, size));
            _logoKey = (light, size);
        }
        _canvas.DrawImage(_logo, box, new SKSamplingOptions(SKFilterMode.Linear), null);
    }

    public void Icon(Glyph glyph, float x, float y, float size, SKColor color)
    {
        if (!_icons.TryGetValue(glyph, out var path))
            _icons[glyph] = path = SKPath.ParseSvgPathData(Shapes[(int)glyph]);
        _canvas.Save();
        _canvas.Translate(x - size / 2, y - size / 2);
        _canvas.Scale(size / 24);
        _canvas.DrawPath(path, Paint(color, glyph == Glyph.More ? 3.5f : 1.85f));
        _canvas.Restore();
    }

    private SKFont Font(string family, float size, bool bold)
    {
        if (_fonts.TryGetValue((family, bold, size), out var font)) return font;
        if (!_typefaces.TryGetValue((family, bold), out var face))
            _typefaces[(family, bold)] = face = SKTypeface.FromFamilyName(family,
                bold ? SKFontStyleWeight.SemiBold : SKFontStyleWeight.Normal, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
        return _fonts[(family, bold, size)] = new SKFont(face, size) { Subpixel = true, Edging = SKFontEdging.Antialias };
    }

    private IEnumerable<(SKFont Face, string Text)> MixedRuns(string value, float size, bool bold)
    {
        SKFont main = Font("Segoe UI", size, bold);
        SKFont jp = Font("Yu Gothic UI", size, bold);
        SKFont? last = null;
        int index = 0, start = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            var current = main.ContainsGlyph(rune.Value) ? main : jp;
            if (current == jp && !jp.ContainsGlyph(rune.Value))
            {
                using var face = SKFontManager.Default.MatchCharacter(rune.Value);
                if (face != null) current = Font(face.FamilyName, size, bold);
            }
            if (last != null && current != last) { yield return (last, value[start..index]); start = index; }
            index += rune.Utf16SequenceLength;
            last = current;
        }
        if (last != null) yield return (last, value[start..]);
    }

    public float Measure(string s, float size = 14, bool bold = false) => Measure(s, size, bold, out _);

    private float Measure(string s, float size, bool bold, out SKFont? single)
    {
        // Reuse the chosen font for drawing. Only mixed scripts that need
        // different typefaces require a run iterator or substrings.
        single = Font("Segoe UI", size, bold);
        if (single.ContainsGlyphs(s)) return single.MeasureText(s);
        single = Font("Yu Gothic UI", size, bold);
        if (single.ContainsGlyphs(s)) return single.MeasureText(s);
        single = null;
        return MixedRuns(s, size, bold).Sum(run => run.Face.MeasureText(run.Text));
    }

    public void Text(string label, float x, float centerY, float width, SKColor color,
        float size = 14, bool bold = false, SKTextAlign align = SKTextAlign.Left)
    {
        if (width <= 0 || label.Length == 0) return;
        float length = Measure(label, size, bold, out var single);
        if (length > width)
        {
            var starts = StringInfo.ParseCombiningCharacters(label);
            int lo = 0, hi = starts.Length;
            while (lo + 1 < hi)
            {
                int k = (lo + hi) / 2;
                if (Measure(label[..starts[k]] + "…", size, bold) <= width) lo = k;
                else hi = k;
            }
            label = label[..starts[lo]] + "…";
            length = Measure(label, size, bold, out single);
        }
        x += align == SKTextAlign.Center ? (width - length) / 2 : align == SKTextAlign.Right ? width - length : 0;
        if (single != null)
        {
            DrawRun(single, label);
            return;
        }
        foreach (var (font, run) in MixedRuns(label, size, bold))
        {
            DrawRun(font, run);
            x += font.MeasureText(run);
        }

        void DrawRun(SKFont font, string text)
        {
            var metrics = font.Metrics;
            float baseline = centerY - (metrics.Ascent + metrics.Descent) / 2;
            _canvas.DrawText(text, x, baseline, SKTextAlign.Left, font, Paint(color));
        }
    }

    public void Preview(Dib image, SKRect rect)
    {
        using var bitmap = SKImage.FromPixels(new SKImageInfo(image.Width, image.Height, SKColorType.Bgra8888,
            SKAlphaType.Premul), image.Pixels, image.Width * 4);
        _canvas.DrawImage(bitmap, rect, SKSamplingOptions.Default, null);
    }

    public void Dispose()
    {
        _logo?.Dispose();
        _paint.Dispose();
        foreach (var path in _icons.Values) path.Dispose();
        foreach (var font in _fonts.Values) font.Dispose();
        foreach (var face in _typefaces.Values) face.Dispose();
    }
}
