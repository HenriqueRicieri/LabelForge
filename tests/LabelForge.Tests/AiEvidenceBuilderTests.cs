using LabelForge.Ai;
using SkiaSharp;

namespace LabelForge.Tests;

public sealed class AiEvidenceBuilderTests
{
    [Fact]
    public void DownscaleIfNeeded_ReturnsSameReferenceWhenWithinLimit()
    {
        byte[] png = MakePng(1200, 1200);

        (byte[] result, int width, int height, int scale) = AiEvidenceBuilder.DownscaleIfNeeded(png, 1600);

        Assert.Same(png, result);
        Assert.Equal(1200, width);
        Assert.Equal(1200, height);
        Assert.Equal(1, scale);
    }

    [Fact]
    public void DownscaleIfNeeded_DownscalesWhenAboveLimit()
    {
        byte[] png = MakePng(2400, 1200);

        (byte[] result, int width, int height, int scale) = AiEvidenceBuilder.DownscaleIfNeeded(png, 1600);

        Assert.NotSame(png, result);
        Assert.Equal(1200, width);
        Assert.Equal(600, height);
        Assert.Equal(2, scale);

        using SKBitmap? decoded = SKBitmap.Decode(result);
        Assert.NotNull(decoded);
        Assert.Equal(1200, decoded.Width);
        Assert.Equal(600, decoded.Height);
    }

    [Fact]
    public void DownscaleIfNeeded_HandlesEmptyAndInvalidBytes()
    {
        (byte[] emptyResult, int ew, int eh, int es) = AiEvidenceBuilder.DownscaleIfNeeded([], 1600);
        Assert.Empty(emptyResult);
        Assert.Equal(0, ew);
        Assert.Equal(0, eh);
        Assert.Equal(1, es);

        byte[] garbage = [1, 2, 3, 4, 5];
        (byte[] badResult, int bw, int bh, int bs) = AiEvidenceBuilder.DownscaleIfNeeded(garbage, 1600);
        Assert.Same(garbage, badResult);
        Assert.Equal(0, bw);
        Assert.Equal(0, bh);
        Assert.Equal(1, bs);
    }

    private static byte[] MakePng(int width, int height)
    {
        using var bmp = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.White);
        canvas.Flush();
        using SKImage img = SKImage.FromBitmap(bmp);
        using SKData data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
