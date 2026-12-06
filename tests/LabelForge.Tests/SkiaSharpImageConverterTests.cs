using BinaryKits.Zpl.Label.ImageConverters;
using LabelForge.Core.Rendering;
using SkiaSharp;

namespace LabelForge.Tests;

public sealed class SkiaSharpImageConverterTests
{
    [Fact]
    public void ConvertGrfToPng_MapsMsbFirstBitsToOpaqueBlackAndTransparent()
    {
        // Row 0: 1010_0001 (0xA1), Row 1: 0101_1000 (0x58)
        byte[] grf = [0xA1, 0x58];
        var converter = new SkiaSharpImageConverter();

        byte[] png = converter.ConvertImage(grf, bytesPerRow: 1);
        Assert.NotEmpty(png);

        using SKBitmap? bitmap = SKBitmap.Decode(png);
        Assert.NotNull(bitmap);
        Assert.Equal(8, bitmap.Width);
        Assert.Equal(2, bitmap.Height);

        bool[] expectedRow0 = [true, false, true, false, false, false, false, true];
        bool[] expectedRow1 = [false, true, false, true, true, false, false, false];

        for (int x = 0; x < 8; x++)
        {
            SKColor c0 = bitmap.GetPixel(x, 0);
            Assert.Equal(expectedRow0[x] ? (byte)255 : (byte)0, c0.Alpha);
            Assert.Equal(0, c0.Red);
            Assert.Equal(0, c0.Green);
            Assert.Equal(0, c0.Blue);

            SKColor c1 = bitmap.GetPixel(x, 1);
            Assert.Equal(expectedRow1[x] ? (byte)255 : (byte)0, c1.Alpha);
        }
    }

    [Fact]
    public void ConvertImage_RoundTripsPngToGrf()
    {
        using var source = new SKBitmap(new SKImageInfo(10, 2, SKColorType.Bgra8888, SKAlphaType.Premul));
        source.Erase(SKColors.White);
        source.SetPixel(0, 0, SKColors.Black);
        source.SetPixel(7, 0, SKColors.Black);
        source.SetPixel(9, 0, SKColors.Black);
        source.SetPixel(1, 1, SKColors.Black);

        using SKImage img = SKImage.FromBitmap(source);
        using SKData encoded = img.Encode(SKEncodedImageFormat.Png, 100);

        var converter = new SkiaSharpImageConverter();
        ImageResult result = converter.ConvertImage(encoded.ToArray());

        Assert.Equal(2, result.BytesPerRow);
        Assert.Equal(4, result.BinaryByteCount);
        Assert.Equal(new byte[] { 0x81, 0x40, 0x40, 0x00 }, result.RawData);
    }

    [Fact]
    public void ConvertGrfToPng_EmptyOrInvalidStride_ReturnsEmpty()
    {
        var converter = new SkiaSharpImageConverter();
        Assert.Empty(converter.ConvertImage(Array.Empty<byte>(), 1));
        Assert.Empty(converter.ConvertImage([0xFF], 0));
        Assert.Empty(converter.ConvertImage([0xFF], 2));
    }

    [Fact]
    public void ConvertPngToGrf_GarbageBytes_ThrowsInvalidOperationException()
    {
        var converter = new SkiaSharpImageConverter();
        Assert.Throws<InvalidOperationException>(() => converter.ConvertImage([0x01, 0x02, 0x03, 0x04]));
    }

    [Fact]
    public void GraphicSymbolCommand_RendersEmbeddedFontWithoutErrors()
    {
        var renderer = new BinaryKitsRenderer();
        RenderResult result = renderer.Render("^XA^FO20,20^GSN,40,40^FDA^FS^XZ", 50, 30, 8);

        Assert.Empty(result.Errors);
        Assert.True(result.HasImage);
        using SKBitmap? bitmap = SKBitmap.Decode(result.Png);
        Assert.NotNull(bitmap);
        bool hasInk = false;
        for (int y = 0; y < bitmap.Height && !hasInk; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                if (bitmap.GetPixel(x, y).Red < 128)
                {
                    hasInk = true;
                    break;
                }
            }
        }

        Assert.True(hasInk, "^GS graphic symbol should draw ink from embedded ZplGS.ttf");
    }

    [Fact]
    public void RendererAssemblies_DoNotReferenceSixLaborsImageSharp()
    {
        var coreRefs = typeof(BinaryKitsRenderer).Assembly.GetReferencedAssemblies();
        var engineRefs = typeof(SkiaSharpImageConverter).Assembly.GetReferencedAssemblies();

        Assert.DoesNotContain(coreRefs, a => a.Name?.Contains("ImageSharp", StringComparison.OrdinalIgnoreCase) == true);
        Assert.DoesNotContain(engineRefs, a => a.Name?.Contains("ImageSharp", StringComparison.OrdinalIgnoreCase) == true);
    }
}
