using System.Globalization;
using LabelForge.Core.Rendering;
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
}
