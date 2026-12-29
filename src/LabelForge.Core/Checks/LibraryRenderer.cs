using LabelForge.Core.Rendering;
using SkiaSharp;

namespace LabelForge.Core.Checks;

/// <summary>Reuse the offline check's raster for the thumbnail. Keep only a small PNG
/// once the file is indexed, even for high-density stock.</summary>
internal sealed class LibraryRenderer : IZplRenderer
{
    private readonly BinaryKitsRenderer _renderer = new();
    private RenderResult? _last;

    public RenderResult Render(string zpl, double widthMm, double heightMm, int dpmm,
        int labelIndex = 0, RenderOutput output = RenderOutput.Png)
    {
        double width = Math.Round(widthMm * dpmm);
        double height = Math.Round(heightMm * dpmm);
        if (width < 1 || height < 1 || !double.IsFinite(width * height) || width * height > 24_000_000)
        {
            throw new FormatException("Preview dimensions must fit within 24 million pixels.");
        }
        return _last = _renderer.Render(zpl, widthMm, heightMm, dpmm, labelIndex, output);
    }

    public byte[] Thumbnail()
    {
        if (_last is not { Pixels.Length: > 0 } raster) return [];

        var info = new SKImageInfo(raster.PixelWidth, raster.PixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKImage source = SKImage.FromPixelCopy(info, raster.Pixels, raster.Stride);
        double scale = Math.Min(1, Math.Min(256d / info.Width, 160d / info.Height));
        int width = Math.Max(1, (int)Math.Round(info.Width * scale));
        int height = Math.Max(1, (int)Math.Round(info.Height * scale));
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        canvas.DrawImage(source, new SKRect(0, 0, width, height), new SKSamplingOptions(SKFilterMode.Linear));
        using SKData png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }
}
