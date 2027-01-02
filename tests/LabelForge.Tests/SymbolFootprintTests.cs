using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using LabelForge.Core.Zpl;
using SkiaSharp;

namespace LabelForge.Tests;

/// <summary>The outline of a Data Matrix and a Code 39 against the ink they are drawn with.</summary>
public sealed class SymbolFootprintTests
{
    [Theory]
    [InlineData("LABELFORGE PRODUCT CODE", false, DataMatrixAspectRatio.Square)]
    [InlineData("lowercase text that compacts well", false, DataMatrixAspectRatio.Square)]
    [InlineData("LABELFORGE", false, DataMatrixAspectRatio.Rectangular)]
    [InlineData("0123456789012345", false, DataMatrixAspectRatio.Square)]
    [InlineData("trail ", false, DataMatrixAspectRatio.Square)]
    [InlineData("Ação é ótima", false, DataMatrixAspectRatio.Square)]
    [InlineData("_1ABC", false, DataMatrixAspectRatio.Square)]
    [InlineData("(01)07891234567895(10)ABC", true, DataMatrixAspectRatio.Square)]
    [InlineData("(01)07891234567895(10)ABC", true, DataMatrixAspectRatio.Rectangular)]
    public void DataMatrix_IsTheRenderedSymbol(string data, bool gs1, DataMatrixAspectRatio aspect) =>
        AssertMatches(new DataMatrixElement
        {
            X = 40, Y = 40, Data = data, IsGs1 = gs1, AspectRatio = aspect, ModuleSizeDots = 4,
        });

    /// <summary>Past 52 modules the symbol keeps growing, up to 144.</summary>
    [Fact]
    public void DataMatrix_WithLongData_IsTheRenderedSymbol() =>
        AssertMatches(new DataMatrixElement
        {
            X = 40, Y = 40, Data = string.Concat(Enumerable.Repeat("Ab3;", 120)), ModuleSizeDots = 4,
        });

    [Theory]
    [InlineData(1, 2.5)]
    [InlineData(2, 2.5)]
    [InlineData(3, 2.5)]
    [InlineData(4, 2.1)]
    [InlineData(10, 2.1)]
    [InlineData(2, 3.0)]
    public void Code39_IsTheRenderedSymbol(int module, double ratio) =>
        AssertMatches(new BarcodeElement
        {
            X = 40, Y = 40, Symbology = BarcodeSymbology.Code39, Data = "ABC-123",
            ModuleWidthDots = module, WideBarRatio = ratio, HeightDots = 80,
            PrintInterpretationLine = false,
        });

    private static void AssertMatches(Element element)
    {
        var document = new LabelDocument { WidthMm = 200, HeightMm = 100, Dpmm = 8 };
        document.Elements.Add(element);
        RenderResult result = new BinaryKitsRenderer()
            .Render(new ZplGenerator().GeneratePreview(document, 0), 200, 100, 8);
        Assert.Empty(result.Errors);

        using SKBitmap bitmap = SKBitmap.Decode(result.Png);
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                if (bitmap.GetPixel(x, y).Red < 128)
                {
                    minX = Math.Min(minX, x);
                    minY = Math.Min(minY, y);
                    maxX = Math.Max(maxX, x);
                    maxY = Math.Max(maxY, y);
                }
            }
        }

        Assert.Equal(
            new DotRect(minX, minY, maxX - minX + 1, maxY - minY + 1),
            new ElementBoundsCalculator().GetBounds(element));
    }
}
