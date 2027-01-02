using System.Globalization;
using LabelForge.Core.Checks;
using LabelForge.Core.Rendering;
using LabelForge.Core.Zpl;
using SkiaSharp;

namespace LabelForge.Tests;

public sealed class BinaryKitsRendererTests
{
    [Fact]
    public void Render_IsCultureInvariant_ForDecimalBarcodeRatio()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            // A locale whose decimal separator is a comma; without the invariant-culture
            // guard, BinaryKits would misread the "3.0" ratio as 30.
            CultureInfo.CurrentCulture = new CultureInfo("pt-BR");
            var renderer = new BinaryKitsRenderer();

            var withDecimal = renderer.Render(
                "^XA^BY2,3.0^FO40,40^B3N,N,120,Y,N^FDCODE39^FS^XZ", 100, 60, 8);
            var withInteger = renderer.Render(
                "^XA^BY2,3^FO40,40^B3N,N,120,Y,N^FDCODE39^FS^XZ", 100, 60, 8);

            Assert.Empty(withDecimal.Errors);
            Assert.True(withDecimal.Png.Length > 0);
            // Ratio 3.0 and 3 are the same barcode; the render must be byte-identical.
            Assert.Equal(withInteger.Png.Length, withDecimal.Png.Length);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Render_RestoresAmbientCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            var ptBr = new CultureInfo("pt-BR");
            CultureInfo.CurrentCulture = ptBr;

            new BinaryKitsRenderer().Render("^XA^FO10,10^A0N,30^FDx^FS^XZ", 50, 30, 8);

            Assert.Equal(ptBr, CultureInfo.CurrentCulture);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Render_RecognizesXaXzBlocksFollowedByComments()
    {
        const string zpl =
            "// preamble\n" +
            "^XA\n" +
            "// first label\n" +
            "^FO20,20^A0N,30,30^FDLABEL ONE^FS\n" +
            "^XZ\n" +
            "// second label\n" +
            "^XA\n" +
            "// body\n" +
            "^FO20,120^A0N,30,30^FDLABEL TWO^FS\n" +
            "^XZ\n";

        var renderer = new BinaryKitsRenderer();
        RenderResult first = renderer.Render(zpl, 80, 40, 8, labelIndex: 0);
        RenderResult second = renderer.Render(zpl, 80, 40, 8, labelIndex: 1);

        Assert.Equal(2, first.LabelCount);
        Assert.Equal(2, second.LabelCount);
        Assert.Empty(first.Errors);
        Assert.Empty(first.UnknownCommands);
        Assert.NotEqual(first.Png, second.Png);
    }

    [Fact]
    public void Render_PreservesBareTildeInBxEscapeAndFieldData()
    {
        const string zpl =
            "^XA\n" +
            "^FO20,20^BXN,5,200,0,0,1,~\n" +
            "^FD~10107891234567895^FS\n" +
            "^FO20,140^A0N,24,24^FDapprox ~10kg^FS\n" +
            "^XZ";

        RenderResult result = new BinaryKitsRenderer().Render(zpl, 80, 40, 8);

        Assert.Empty(result.Errors);
        Assert.DoesNotContain(result.UnknownCommands, c => c.StartsWith("~", StringComparison.Ordinal));
        Assert.True(result.Png.Length > 0);
    }

    [Fact]
    public void Render_IgnoresOutOfRangeQrMaskValue()
    {
        var renderer = new BinaryKitsRenderer();
        RenderResult withInvalidMask = renderer.Render(
            "^XA^FO20,20^BQN,2,6,150,150^FDLA,123456789012^FS^XZ", 60, 60, 8);
        RenderResult withDefaultMask = renderer.Render(
            "^XA^FO20,20^BQN,2,6^FDLA,123456789012^FS^XZ", 60, 60, 8);

        Assert.Empty(withInvalidMask.Errors);
        Assert.Equal(withDefaultMask.Png, withInvalidMask.Png);
    }

    [Fact]
    public void Render_FieldBlock_EnforcesMaxLineCountAndJustifiesNonLastLines()
    {
        var renderer = new BinaryKitsRenderer();

        // MaxLineCount=1 must not spill text vertically below the single line.
        RenderResult oneLine = renderer.Render(
            "^XA^FO20,20^A0N,30,30^FB180,1,0,L,0^FDalpha beta gamma delta epsilon^FS^XZ",
            60, 40, 8);
        using (SKBitmap bmp = SKBitmap.Decode(oneLine.Png))
        {
            int maxInkY = -1;
            for (int y = 0; y < bmp.Height; y++)
            {
                for (int x = 0; x < bmp.Width; x++)
                {
                    if (bmp.GetPixel(x, y).Red < 128)
                    {
                        maxInkY = y;
                    }
                }
            }

            Assert.InRange(maxInkY, 20, 65);
        }

        // Justified (^FB...,J) spreads multi-word wrapped lines across the block width.
        RenderResult left = renderer.Render(
            "^XA^FO20,20^A0N,24,20^FB180,4,0,L,0^FDone two three four five six seven^FS^XZ",
            60, 40, 8);
        RenderResult justified = renderer.Render(
            "^XA^FO20,20^A0N,24,20^FB180,4,0,J,0^FDone two three four five six seven^FS^XZ",
            60, 40, 8);

        Assert.Empty(justified.Errors);
        Assert.NotEqual(left.Png, justified.Png);
    }

    [Fact]
    public void Render_HonorsPrintOrientationInvertAndLabelShift()
    {
        var renderer = new BinaryKitsRenderer();

        // 60x40 mm at 8 dpmm = 480x320 dots. Box at (20,20) 80x40 -> (20..99, 20..59).
        // ^POI rotates 180 degrees -> (380..459, 260..299).
        RenderResult inverted = renderer.Render(
            "^XA^POI^FO20,20^GB80,40,40,B^FS^XZ", 60, 40, 8);
        Assert.Empty(inverted.Errors);
        Assert.Empty(inverted.UnknownCommands);
        using (SKBitmap bmp = SKBitmap.Decode(inverted.Png))
        {
            (int minX, int minY, int maxX, int maxY, int ink) = InkBounds(bmp);
            Assert.Equal(3200, ink);
            Assert.Equal(380, minX);
            Assert.Equal(459, maxX);
            Assert.Equal(260, minY);
            Assert.Equal(299, maxY);
        }

        // ^LS50 shifts horizontal X by +50 dots -> (70..149, 20..59).
        RenderResult shifted = renderer.Render(
            "^XA^LS50^FO20,20^GB80,40,40,B^FS^XZ", 60, 40, 8);
        Assert.Empty(shifted.Errors);
        Assert.Empty(shifted.UnknownCommands);
        using (SKBitmap bmp = SKBitmap.Decode(shifted.Png))
        {
            (int minX, int minY, int maxX, int maxY, int ink) = InkBounds(bmp);
            Assert.Equal(3200, ink);
            Assert.Equal(70, minX);
            Assert.Equal(149, maxX);
            Assert.Equal(20, minY);
            Assert.Equal(59, maxY);
        }
    }

    [Fact]
    public void Render_HonorsImageSaveLoadAndDeleteAcrossBlocks()
    {
        const string zpl =
            "^XA\n" +
            "^FO30,30^GB100,50,50,B^FS\n" +
            "^ISSTRNWARE,N^FS\n" +
            "^XZ\n" +
            "^XA\n" +
            "^ILSTRNWARE^FS\n" +
            "^XZ\n" +
            "^XA\n" +
            "^IDSTRNWARE\n" +
            "^XZ\n" +
            "^XA\n" +
            "^ILSTRNWARE^FS\n" +
            "^XZ";

        var renderer = new BinaryKitsRenderer();
        RenderResult savedBlock = renderer.Render(zpl, 60, 40, 8, labelIndex: 0);
        RenderResult loadedBlock = renderer.Render(zpl, 60, 40, 8, labelIndex: 1);
        RenderResult afterDeleteBlock = renderer.Render(zpl, 60, 40, 8, labelIndex: 3);

        Assert.Equal(4, savedBlock.LabelCount);
        Assert.Empty(savedBlock.Errors);
        Assert.Empty(savedBlock.UnknownCommands);
        Assert.Equal(savedBlock.Png, loadedBlock.Png);

        using SKBitmap afterBmp = SKBitmap.Decode(afterDeleteBlock.Png);
        (_, _, _, _, int afterInk) = InkBounds(afterBmp);
        Assert.Equal(0, afterInk);
    }

    [Fact]
    public void Render_AndImport_SupportTextBlockWithHeightClipping()
    {
        var renderer = new BinaryKitsRenderer();
        const string zpl =
            "^XA^FO20,20^A0N,24,24^TBN,140,30^FDalpha beta gamma delta epsilon zeta^FS^XZ";

        RenderResult rendered = renderer.Render(zpl, 60, 40, 8);
        Assert.Empty(rendered.Errors);
        Assert.Empty(rendered.UnknownCommands);
        using (SKBitmap bmp = SKBitmap.Decode(rendered.Png))
        {
            (_, int minY, _, int maxY, int ink) = InkBounds(bmp);
            Assert.True(ink > 0);
            Assert.True(minY >= 20);
            Assert.True(maxY <= 50, $"expected ^TB height=30 to clip ink at y<=50, got {maxY}");
        }

        LabelForge.Core.Io.ZplDocumentImportResult imported =
            LabelForge.Core.Io.ZplDocumentImport.FromZpl(zpl);
        LabelForge.Core.Model.TextElement text =
            Assert.IsType<LabelForge.Core.Model.TextElement>(Assert.Single(imported.Document.Elements));
        Assert.Equal(140, text.BlockWidthDots);
        Assert.True(text.IsBlock);
        Assert.Contains(imported.Warnings, w => w.Contains("^TB", StringComparison.Ordinal));
    }

    private static (int MinX, int MinY, int MaxX, int MaxY, int Ink) InkBounds(SKBitmap bmp)
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1, ink = 0;
        for (int y = 0; y < bmp.Height; y++)
        {
            for (int x = 0; x < bmp.Width; x++)
            {
                if (bmp.GetPixel(x, y).Red < 128)
                {
                    ink++;
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                }
            }
        }

        return (minX, minY, maxX, maxY, ink);
    }

    [Theory]
    [InlineData("^XA^PW400^LL200^FO10,10^A0N,30,30^FDA^FS", 1)]
    [InlineData("^XA^FO10,10^A0N,30,30^FDA^FS^XZ\n^xa^FO10,10^A0N,30,30^FDB^FS\n", 2)]
    [InlineData("^XA^FO10,10^A0N,30,30^FDA^FS^XZ^XA^FO10,10^FD//^XZ", 0)]
    [InlineData("^XA^XA^FO10,10^A0N,30,30^FDA^FS^XZ", 0)]
    [InlineData("^XA^FO10,10^A0N,30,30^FDA^FS^XZ^XZ", 0)]
    [InlineData("^XA^FO10,10^A0N,30,30^FDA^FS^XZ\n^JUS", 0)]
    public void Render_ReportsTheLastFormatThatNeverCloses(string zpl, int line)
    {
        ZplCommandSpan? open = ZplCommandReader.FindUnclosedFormat(zpl);
        RenderResult result = new BinaryKitsRenderer().Render(zpl, 50, 25, 8);

        Assert.Equal(line, open?.Line ?? 0);
        Assert.Equal(line > 0, result.Errors.Contains(BinaryKitsRenderer.UnclosedFormatError));
        Assert.Equal(line > 0, ZplChecks.Run(zpl, 8).Findings.Any(f =>
            f.Code == FindingCodes.ZplRenderError && f.Severity == FindingSeverity.Error));
    }
}
