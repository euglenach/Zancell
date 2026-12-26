using SkiaSharp;
using Zancell.Windows;

namespace Zancell.Settings.Ui;

internal sealed class Frame : IDisposable
{
    public Dib Bitmap { get; }
    private readonly SKSurface _surface;
    public SKCanvas Canvas => _surface.Canvas;

    public Frame(int width, int height)
    {
        Bitmap = new Dib(width, height);
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        _surface = SKSurface.Create(info, Bitmap.Pixels, width * 4);
    }

    public void Flush() => _surface.Flush();

    public void Save(string path)
    {
        using var image = _surface.Snapshot();
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        using var output = File.Create(path);
        encoded.SaveTo(output);
    }

    public void Dispose() { _surface.Dispose(); Bitmap.Dispose(); }
}
