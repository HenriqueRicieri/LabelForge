using System.Runtime.InteropServices;
using SkiaSharp;

namespace LabelForge.Core.Export;

/// <summary>
/// Produces a single-page PDF with the rendered label image placed at its exact
/// physical size. Built on Skia's PDF backend rather than BinaryKits' DrawPdf,
/// whose scale factor is hardcoded for 8 dpmm and prints the wrong physical size
/// at 300/600 dpi.
/// </summary>
public static class PdfExporter
{
    private const double PointsPerMm = 72.0 / 25.4;

    /// <param name="cornerRadiusMm">Die-cut corner radius. When set, the page is clipped
    /// to the label's real shape: a PDF is the sheet someone approves a layout on, and it
    /// should not show ink in a corner the physical label does not have.</param>
    public static byte[] FromPng(byte[] png, double widthMm, double heightMm, double cornerRadiusMm = 0)
    {
        ArgumentNullException.ThrowIfNull(png);
        if (png.Length == 0)
        {
            throw new ArgumentException("There is no rendered image to export.", nameof(png));
        }

        if (widthMm <= 0 || heightMm <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(widthMm), "Label size must be positive.");
        }

        using SKBitmap? bitmap = SKBitmap.Decode(png);
        if (bitmap is null)
        {
            throw new ArgumentException("The image bytes are not a decodable bitmap.", nameof(png));
        }

        return FromBitmap(bitmap, widthMm, heightMm, cornerRadiusMm);
    }

    /// <summary>Exports raw premultiplied BGRA8888 pixels directly into a single-page PDF
    /// sized to the label's exact physical dimensions.</summary>
    public static byte[] FromPixels(
        byte[] bgraPixels,
        int width,
        int height,
        int stride,
        double widthMm,
        double heightMm,
        double cornerRadiusMm = 0)
    {
        ArgumentNullException.ThrowIfNull(bgraPixels);
        if (bgraPixels.Length == 0)
        {
            throw new ArgumentException("There is no rendered image to export.", nameof(bgraPixels));
        }

        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Width must be positive.");
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), "Height must be positive.");
        }

        if (stride < width * 4)
        {
            throw new ArgumentOutOfRangeException(nameof(stride), "Stride must be at least width * 4 bytes.");
        }

        if ((long)stride * height > bgraPixels.Length)
        {
            throw new ArgumentException("Pixel buffer is smaller than stride * height.", nameof(bgraPixels));
        }

        if (widthMm <= 0 || heightMm <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(widthMm), "Label size must be positive.");
        }

        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        GCHandle handle = GCHandle.Alloc(bgraPixels, GCHandleType.Pinned);
        try
        {
            using var bitmap = new SKBitmap();
            if (!bitmap.InstallPixels(info, handle.AddrOfPinnedObject(), stride))
            {
                throw new ArgumentException("Could not wrap pixel buffer as a bitmap.", nameof(bgraPixels));
            }

            bitmap.SetImmutable();
            return FromBitmap(bitmap, widthMm, heightMm, cornerRadiusMm);
        }
        finally
        {
            handle.Free();
        }
    }

    private static byte[] FromBitmap(SKBitmap bitmap, double widthMm, double heightMm, double cornerRadiusMm)
    {
        float widthPt = (float)(widthMm * PointsPerMm);
        float heightPt = (float)(heightMm * PointsPerMm);

        using var stream = new MemoryStream();
        using (SKDocument document = SKDocument.CreatePdf(stream))
        {
            SKCanvas canvas = document.BeginPage(widthPt, heightPt);
            SKRect page = SKRect.Create(widthPt, heightPt);

            if (cornerRadiusMm > 0)
            {
                double radiusMm = Math.Clamp(cornerRadiusMm, 0, Math.Min(widthMm, heightMm) / 2);
                float radiusPt = (float)(radiusMm * PointsPerMm);
                canvas.ClipRoundRect(new SKRoundRect(page, radiusPt, radiusPt), antialias: true);
            }

            canvas.DrawBitmap(bitmap, page);
            document.EndPage();
            document.Close();
        }

        return stream.ToArray();
    }
}
