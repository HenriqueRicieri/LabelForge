using System.Runtime.InteropServices;
using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using LabelForge.Core.Zpl;
using SkiaSharp;

namespace LabelForge.Tests;

public sealed class RenderComparisonTests
{
    private const byte InkThreshold = 128;

    [Fact]
    public void PremultipliedUnpremul_MatchesGetPixelExhaustively()
    {
        // One pixel per (r, a) pair across 120 <= a <= 255 and 0 <= r <= a.
        var pairs = new List<(byte R, byte A)>();
        for (int a = 120; a <= 255; a++)
        {
            for (int r = 0; r <= a; r++)
            {
                pairs.Add(((byte)r, (byte)a));
            }
        }

        int width = pairs.Count;
        using var bmpA = new SKBitmap(width, 1, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var bmpB = new SKBitmap(width, 1, SKColorType.Bgra8888, SKAlphaType.Premul);
        Span<byte> pxA = bmpA.GetPixelSpan();
        Span<byte> pxB = bmpB.GetPixelSpan();

        for (int x = 0; x < width; x++)
        {
            (byte r, byte a) = pairs[x];
            int p = x * 4;
            pxA[p] = 0;
            pxA[p + 1] = 0;
            pxA[p + 2] = r;
            pxA[p + 3] = a;

            pxB[p] = 255;
            pxB[p + 1] = 255;
            pxB[p + 2] = 255;
            pxB[p + 3] = 255;
        }

        RenderDifference oracle = OracleCompare(bmpA, bmpB);
        RenderDifference actual = RenderComparison.Compare(bmpA, bmpB);

        Assert.Equal(oracle.Comparable, actual.Comparable);
        Assert.Equal(oracle.LeftInk, actual.LeftInk);
        Assert.Equal(oracle.RightInk, actual.RightInk);
        Assert.Equal(oracle.LeftBounds, actual.LeftBounds);
        Assert.Equal(oracle.RightBounds, actual.RightBounds);
        Assert.Equal(oracle.DisagreeingPixels, actual.DisagreeingPixels);
        Assert.Equal(oracle.Summary, actual.Summary);
    }

    [Theory]
    [InlineData(SKColorType.Bgra8888, SKAlphaType.Opaque, 17, 13)]
    [InlineData(SKColorType.Bgra8888, SKAlphaType.Unpremul, 33, 19)]
    [InlineData(SKColorType.Bgra8888, SKAlphaType.Premul, 1, 1)]
    [InlineData(SKColorType.Rgba8888, SKAlphaType.Opaque, 29, 7)]
    [InlineData(SKColorType.Rgba8888, SKAlphaType.Unpremul, 17, 13)]
    [InlineData(SKColorType.Rgba8888, SKAlphaType.Premul, 23, 11)]
    [InlineData(SKColorType.Gray8, SKAlphaType.Opaque, 19, 15)]
    [InlineData(SKColorType.Rgb565, SKAlphaType.Opaque, 17, 13)]
    [InlineData(SKColorType.Alpha8, SKAlphaType.Premul, 13, 9)]
    [InlineData(SKColorType.Rgb888x, SKAlphaType.Opaque, 21, 11)]
    public void Compare_MatchesGetPixelOracle_AcrossColorTypesAndOddSizes(
        SKColorType colorType, SKAlphaType alphaType, int width, int height)
    {
        using SKBitmap a = BuildPatternBitmap(width, height, colorType, alphaType, seed: 1);
        using SKBitmap b = BuildPatternBitmap(width, height, colorType, alphaType, seed: 2);

        AssertMatchesOracle(a, b);
    }

    [Fact]
    public void Compare_MatchesOracle_ForMixedFormatsAndPaddedRowBytes()
    {
        // Build a wider bitmap and extract a subset or install pixels with padded stride.
        const int width = 17;
        const int height = 11;
        const int paddedStride = width * 4 + 32;
        byte[] buffer = new byte[paddedStride * height];
        var rng = new Random(42);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int p = y * paddedStride + x * 4;
                buffer[p] = (byte)rng.Next(256);
                buffer[p + 1] = (byte)rng.Next(256);
                buffer[p + 2] = (byte)rng.Next(256);
                buffer[p + 3] = 255;
            }
        }

        GCHandle handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            using var padded = new SKBitmap();
            Assert.True(padded.InstallPixels(
                new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque),
                handle.AddrOfPinnedObject(),
                paddedStride));

            using SKBitmap gray = BuildPatternBitmap(width, height, SKColorType.Gray8, SKAlphaType.Opaque, seed: 7);
            using SKBitmap rgba = BuildPatternBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul, seed: 9);

            AssertMatchesOracle(padded, gray);
            AssertMatchesOracle(padded, rgba);
            AssertMatchesOracle(gray, rgba);
        }
        finally
        {
            handle.Free();
        }
    }

    [Fact]
    public void Compare_HandlesMismatchedSizesAndNullBitmaps()
    {
        using SKBitmap a = BuildPatternBitmap(15, 9, SKColorType.Bgra8888, SKAlphaType.Opaque, seed: 3);
        using SKBitmap b = BuildPatternBitmap(18, 9, SKColorType.Rgba8888, SKAlphaType.Opaque, seed: 4);

        AssertMatchesOracle(a, b);
        AssertMatchesOracle(a, null);
        AssertMatchesOracle(null, b);
        AssertMatchesOracle(null, null);
    }

    [Fact]
    public void CompareWithMask_MatchesPngCompareExactly()
    {
        var doc = new LabelDocument { WidthMm = 80, HeightMm = 50, Dpmm = 8 };
        doc.Elements.Add(new TextElement { X = 24, Y = 20, Text = "PARITY CHECK", FontHeightDots = 34 });
        doc.Elements.Add(new BarcodeElement { X = 24, Y = 80, Data = "123456789012", HeightDots = 80, ModuleWidthDots = 2 });
        string zpl = new ZplGenerator().Generate(doc);
        RenderResult render = new BinaryKitsRenderer().Render(zpl, doc.WidthMm, doc.HeightMm, doc.Dpmm);

        PhotoComparisonResult photo = PhotoLabelComparison.Compare(
            render.Png,
            doc.Dpmm,
            render.Png,
            new PhotoCompareOptions(AutoDeskew: false, FixedThreshold: 128, DecodePhotoBarcodes: false));

        RenderDifference expected = RenderComparison.Compare(render.Png, photo.ThresholdedPhotoPng);
        Assert.Equal(expected, photo.RenderDifference);
    }

    private static void AssertMatchesOracle(SKBitmap? a, SKBitmap? b)
    {
        RenderDifference expected = OracleCompare(a, b);
        RenderDifference actual = RenderComparison.Compare(a, b);

        Assert.Equal(expected.Comparable, actual.Comparable);
        Assert.Equal(expected.LeftInk, actual.LeftInk);
        Assert.Equal(expected.RightInk, actual.RightInk);
        Assert.Equal(expected.LeftBounds, actual.LeftBounds);
        Assert.Equal(expected.RightBounds, actual.RightBounds);
        Assert.Equal(expected.DisagreeingPixels, actual.DisagreeingPixels);
        Assert.Equal(expected.Summary, actual.Summary);
    }

    private static SKBitmap BuildPatternBitmap(
        int width, int height, SKColorType colorType, SKAlphaType alphaType, int seed)
    {
        var info = new SKImageInfo(width, height, colorType, alphaType);
        var bmp = new SKBitmap(info);
        var rng = new Random(seed);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                byte r = (byte)rng.Next(256);
                byte g = (byte)rng.Next(256);
                byte b = (byte)rng.Next(256);
                byte a = alphaType == SKAlphaType.Opaque ? (byte)255 : (byte)rng.Next(256);
                if (x == 0 && y == 0 && width > 1)
                {
                    // Ensure at least one pure white pixel.
                    bmp.SetPixel(x, y, SKColors.White);
                }
                else
                {
                    bmp.SetPixel(x, y, new SKColor(r, g, b, a));
                }
            }
        }

        return bmp;
    }

    private static RenderDifference OracleCompare(SKBitmap? a, SKBitmap? b)
    {
        if (a is null || b is null)
        {
            string which = (a is null, b is null) switch
            {
                (true, true) => "Neither renderer produced an image",
                (true, false) => "The offline renderer produced no image",
                _ => "Labelary produced no image",
            };

            return new RenderDifference(
                false, OracleInk(a), OracleInk(b), OracleBounds(a), OracleBounds(b), 0,
                which + ", so there is nothing to compare.");
        }

        int leftInk = OracleInk(a);
        int rightInk = OracleInk(b);
        DotRect leftBox = OracleBounds(a);
        DotRect rightBox = OracleBounds(b);

        if (a.Width != b.Width || a.Height != b.Height)
        {
            var adrift = new RenderDifference(false, leftInk, rightInk, leftBox, rightBox, 0, string.Empty);
            double diffRatio = Math.Max(leftInk, rightInk) is var most and > 0
                ? Math.Abs(leftInk - rightInk) / (double)most
                : 0;
            return adrift with
            {
                Summary = string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    "Canvas sizes differ ({0}x{1} against {2}x{3}), so the pixels cannot be "
                    + "lined up. Ink boxes are within {4} dot(s); ink {5:P1} apart.",
                    a.Width, a.Height, b.Width, b.Height,
                    adrift.EdgeDifferenceDots, diffRatio),
            };
        }

        int disagreeing = 0;
        for (int y = 0; y < a.Height; y++)
        {
            for (int x = 0; x < a.Width; x++)
            {
                if (OracleIsInk(a, x, y) != OracleIsInk(b, x, y))
                {
                    disagreeing++;
                }
            }
        }

        var diff = new RenderDifference(true, leftInk, rightInk, leftBox, rightBox, disagreeing, string.Empty);
        if (disagreeing == 0)
        {
            return diff with { Summary = $"Identical: {leftInk:N0} dots, pixel for pixel." };
        }

        string geometry = diff.EdgeDifferenceDots == 0
            ? "Same size and position"
            : string.Format(System.Globalization.CultureInfo.CurrentCulture, "Ink box differs by {0} dot(s)", diff.EdgeDifferenceDots);
        return diff with
        {
            Summary = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                "{0}. Ink {1:P1} apart ({2:N0} dots against {3:N0}), {4:N0} pixels different "
                + "({5:P2} of the label).",
                geometry, diff.InkDifference, leftInk, rightInk, disagreeing, disagreeing / (double)(a.Width * a.Height)),
        };
    }

    private static bool OracleIsInk(SKBitmap bitmap, int x, int y)
    {
        SKColor p = bitmap.GetPixel(x, y);
        return p.Alpha >= InkThreshold && p.Red < InkThreshold;
    }

    private static int OracleInk(SKBitmap? bitmap)
    {
        if (bitmap is null) return 0;
        int count = 0;
        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                if (OracleIsInk(bitmap, x, y)) count++;
            }
        }

        return count;
    }

    private static DotRect OracleBounds(SKBitmap? bitmap)
    {
        if (bitmap is null) return default;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                if (!OracleIsInk(bitmap, x, y)) continue;
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
            }
        }

        return maxX < 0 ? default : new DotRect(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }
}
