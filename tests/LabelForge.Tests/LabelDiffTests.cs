using System.Linq;
using LabelForge.Core.Rendering;
using SkiaSharp;
using Xunit;

namespace LabelForge.Tests;

public class LabelDiffTests
{
    [Fact]
    public void IdenticalLabelsReportZeroVisualAndCommandDifferences()
    {
        const string zpl = "^XA\n^CI28\n^PW800\n^LL480\n^FO40,40^A0N,32,32^FDNORTHWIND^FS\n^XZ";

        LabelDiffResult result = LabelDiff.Compare(zpl, zpl, dpmm: 8);

        Assert.Equal(0, result.Visual.DifferingPixels);
        Assert.Equal(0, result.ChangedCommandCount);
        Assert.NotEmpty(result.Visual.OverlayPng);
        Assert.Contains("0 differing pixels", result.Summary);
    }

    [Fact]
    public void ReformattedOnlyZplReportsZeroDifferences()
    {
        const string compact = "^XA^CI28^PW800^LL480^FO40,40^A0N,32,32^FDHELLO^FS^XZ";
        const string spaced = "^XA\r\n  ^CI28\r\n^PW800\n\n^LL480\r\n^FO40,40\n^A0N,32,32\n^FDHELLO^FS\r\n^XZ";

        LabelDiffResult result = LabelDiff.Compare(compact, spaced, dpmm: 8);

        Assert.Equal(0, result.ChangedCommandCount);
        Assert.Equal(0, result.Visual.DifferingPixels);
    }

    [Fact]
    public void MovedFieldShowsUpInOverlayAndCommandDiff()
    {
        const string a = "^XA^PW800^LL480^FO40,40^GB120,60,4^FS^XZ";
        const string b = "^XA^PW800^LL480^FO200,40^GB120,60,4^FS^XZ";

        LabelDiffResult result = LabelDiff.Compare(a, b, dpmm: 8);

        Assert.True(result.Visual.DifferingPixels > 0);
        Assert.Contains(result.CommandDiff, e => e.Kind == ZplDiffKind.Removed && e.Command == "^FO40,40");
        Assert.Contains(result.CommandDiff, e => e.Kind == ZplDiffKind.Added && e.Command == "^FO200,40");
        AssertOverlayMatchesOracle(result.ImageAPng, result.ImageBPng, result.Visual);
    }

    [Fact]
    public void TemplateVersusFilledCaptureExtractsMarkerValues()
    {
        const string template =
            "^XA^PW800^LL480" +
            "^FO40,40^A0N,30,30^FDLOT: ##LOTE##^FS" +
            "^FO40,100^A0N,30,30^FDEXP: ##VALIDADE##^FS^XZ";
        const string filled =
            "^XA^PW800^LL480" +
            "^FO40,40^A0N,30,30^FDLOT: NW-26114^FS" +
            "^FO40,100^A0N,30,30^FDEXP: 2027-04-18^FS^XZ";

        LabelDiffResult result = LabelDiff.Compare(template, filled, dpmm: 8);

        Assert.Equal(2, result.MarkerValues.Count);
        Assert.Contains(result.MarkerValues, m => m.Marker == "LOTE" && m.FilledValue == "NW-26114");
        Assert.Contains(result.MarkerValues, m => m.Marker == "VALIDADE" && m.FilledValue == "2027-04-18");
    }

    [Fact]
    public void BuildOverlay_MatchesOracle_ForColorsRec601PremulAndOddDimensions()
    {
        // Rec. 601 check: pure red has lum = 76 (<128 -> ink), pure green has lum = 149 (>=128 -> blank).
        using var bmpA = new SKBitmap(19, 11, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var bmpB = new SKBitmap(19, 11, SKColorType.Rgba8888, SKAlphaType.Premul);
        var rng = new Random(17);

        for (int y = 0; y < 11; y++)
        {
            for (int x = 0; x < 19; x++)
            {
                if (x == 0 && y == 0)
                {
                    bmpA.SetPixel(x, y, new SKColor(255, 0, 0, 255));
                    bmpB.SetPixel(x, y, new SKColor(0, 255, 0, 255));
                }
                else if (x == 1 && y == 0)
                {
                    bmpA.SetPixel(x, y, SKColors.Black);
                    bmpB.SetPixel(x, y, SKColors.Black);
                }
                else if (x == 2 && y == 0)
                {
                    bmpA.SetPixel(x, y, SKColors.White);
                    bmpB.SetPixel(x, y, SKColors.Black);
                }
                else if (x == 3 && y == 0)
                {
                    bmpA.SetPixel(x, y, SKColors.White);
                    bmpB.SetPixel(x, y, SKColors.White);
                }
                else
                {
                    bmpA.SetPixel(x, y, new SKColor((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256)));
                    bmpB.SetPixel(x, y, new SKColor((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256)));
                }
            }
        }

        byte[] pngA = EncodePng(bmpA);
        byte[] pngB = EncodePng(bmpB);

        LabelVisualDiff visual = LabelDiff.BuildOverlay(pngA, pngB);
        AssertOverlayMatchesOracle(pngA, pngB, visual);
    }

    [Fact]
    public void BuildOverlay_MatchesOracle_ForMismatchedSizesGray8AndMissingInputs()
    {
        using var gray = new SKBitmap(13, 9, SKColorType.Gray8, SKAlphaType.Opaque);
        using var color = new SKBitmap(17, 7, SKColorType.Bgra8888, SKAlphaType.Opaque);
        for (int y = 0; y < gray.Height; y++)
        {
            for (int x = 0; x < gray.Width; x++)
            {
                gray.SetPixel(x, y, (x + y) % 2 == 0 ? SKColors.Black : SKColors.White);
            }
        }

        for (int y = 0; y < color.Height; y++)
        {
            for (int x = 0; x < color.Width; x++)
            {
                color.SetPixel(x, y, x % 3 == 0 ? SKColors.Black : SKColors.White);
            }
        }

        byte[] grayPng = EncodePng(gray);
        byte[] colorPng = EncodePng(color);

        AssertOverlayMatchesOracle(grayPng, colorPng, LabelDiff.BuildOverlay(grayPng, colorPng));
        AssertOverlayMatchesOracle(grayPng, null, LabelDiff.BuildOverlay(grayPng, null));
        AssertOverlayMatchesOracle(null, colorPng, LabelDiff.BuildOverlay(null, colorPng));

        LabelVisualDiff empty = LabelDiff.BuildOverlay([], [1, 2, 3]);
        Assert.Empty(empty.OverlayPng);
        Assert.Equal(0, empty.Width);
        Assert.Equal(0, empty.Height);
    }

    private static void AssertOverlayMatchesOracle(byte[]? pngA, byte[]? pngB, LabelVisualDiff actual)
    {
        using SKBitmap? bmpA = pngA is { Length: > 0 } ? SKBitmap.Decode(pngA) : null;
        using SKBitmap? bmpB = pngB is { Length: > 0 } ? SKBitmap.Decode(pngB) : null;
        int w = Math.Max(bmpA?.Width ?? 0, bmpB?.Width ?? 0);
        int h = Math.Max(bmpA?.Height ?? 0, bmpB?.Height ?? 0);

        Assert.Equal(w, actual.Width);
        Assert.Equal(h, actual.Height);

        using SKBitmap? overlay = SKBitmap.Decode(actual.OverlayPng);
        Assert.NotNull(overlay);
        Assert.Equal(w, overlay.Width);
        Assert.Equal(h, overlay.Height);

        var both = new SKColor(0x33, 0x33, 0x33);
        var onlyA = new SKColor(0x25, 0x63, 0xEB);
        var onlyB = new SKColor(0xDC, 0x26, 0x26);
        var blank = SKColors.White;

        int inkA = 0, inkB = 0, shared = 0, diff = 0;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                bool a = OracleIsInk(bmpA, x, y);
                bool b = OracleIsInk(bmpB, x, y);
                if (a) inkA++;
                if (b) inkB++;

                SKColor expected;
                if (a && b) { shared++; expected = both; }
                else if (a) { diff++; expected = onlyA; }
                else if (b) { diff++; expected = onlyB; }
                else { expected = blank; }

                Assert.Equal(expected, overlay.GetPixel(x, y));
            }
        }

        Assert.Equal(inkA, actual.InkPixelsA);
        Assert.Equal(inkB, actual.InkPixelsB);
        Assert.Equal(shared, actual.SharedInkPixels);
        Assert.Equal(diff, actual.DifferingPixels);
    }

    private static bool OracleIsInk(SKBitmap? bmp, int x, int y)
    {
        if (bmp is null || x < 0 || y < 0 || x >= bmp.Width || y >= bmp.Height)
        {
            return false;
        }

        SKColor c = bmp.GetPixel(x, y);
        if (c.Alpha < 128)
        {
            return false;
        }

        return (c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000 < 128;
    }

    private static byte[] EncodePng(SKBitmap bmp)
    {
        using SKImage img = SKImage.FromBitmap(bmp);
        using SKData data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
