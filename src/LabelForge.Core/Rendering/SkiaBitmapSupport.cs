using SkiaSharp;

namespace LabelForge.Core.Rendering;

internal static class SkiaBitmapSupport
{
    internal static byte Unpremultiply(byte c, uint a)
    {
        if (a == 0)
        {
            return 0;
        }

        if (c >= a)
        {
            return 255;
        }

        // Matches Skia's 24-bit fixed-point unpremultiply scale used by SKBitmap.GetPixel.
        ulong scale = ((255UL << 24) + (a >> 1)) / a;
        return (byte)((c * scale + 0x800000UL) >> 24);
    }

    internal static bool Is32BitRgb(SKColorType colorType) =>
        colorType is SKColorType.Bgra8888 or SKColorType.Rgba8888;

    internal static bool IsSupportedColorType(SKColorType colorType) =>
        colorType is SKColorType.Bgra8888 or SKColorType.Rgba8888 or SKColorType.Gray8;

    internal static int BytesPerPixel(SKColorType colorType) =>
        colorType == SKColorType.Gray8 ? 1 : 4;

    internal static SKBitmap EnsureSupportedFormat(SKBitmap source, out SKBitmap? converted)
    {
        if (IsSupportedColorType(source.ColorType))
        {
            converted = null;
            return source;
        }

        var targetInfo = new SKImageInfo(
            source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        var target = new SKBitmap(targetInfo);
        using SKPixmap? srcPixmap = source.PeekPixels();
        using SKPixmap? dstPixmap = target.PeekPixels();
        if (srcPixmap is null || dstPixmap is null || !srcPixmap.ReadPixels(dstPixmap))
        {
            using var canvas = new SKCanvas(target);
            canvas.Clear(SKColors.Transparent);
            canvas.DrawBitmap(source, 0, 0);
            canvas.Flush();
        }

        converted = target;
        return target;
    }
}
