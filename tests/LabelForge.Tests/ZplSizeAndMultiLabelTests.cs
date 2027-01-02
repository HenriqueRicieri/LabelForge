using LabelForge.Core.Rendering;
using LabelForge.Core.Zpl;

namespace LabelForge.Tests;

public sealed class ZplSizeAndMultiLabelTests
{
    [Fact]
    public void SizeScanner_ReadsPrintWidthAndLabelLength()
    {
        const string zpl = "^XA\n^PW812\n^LL1218\n^FO10,10^A0N,30^FDx^FS\n^XZ";
        Assert.Equal(812, ZplSizeScanner.PrintWidthDots(zpl));
        Assert.Equal(1218, ZplSizeScanner.LabelLengthDots(zpl));
    }

    [Fact]
    public void SizeScanner_ReturnsNull_WhenAbsent()
    {
        const string zpl = "^XA^FO10,10^A0N,30^FDx^FS^XZ";
        Assert.Null(ZplSizeScanner.PrintWidthDots(zpl));
        Assert.Null(ZplSizeScanner.LabelLengthDots(zpl));
    }

    [Fact]
    public void SizeScanner_DoesNotBorrowDimensionsFromALaterLabel()
    {
        const string zpl = "^XA^FO0,0^GB20,20,1^FS^XZ"
            + "^PW400^LL600^XA^FO0,0^GB20,20,1^FS^XZ";

        Assert.Null(ZplSizeScanner.PrintWidthDots(zpl));
        Assert.Null(ZplSizeScanner.LabelLengthDots(zpl));
    }

    [Fact]
    public void SizeScanner_TracksDimensionsThroughSetupBlocksAndPartialChanges()
    {
        const string zpl = "^PW800^LL1200^XA^FO0,0^GB20,20,1^FS^XZ"
            + "^XA^PW400^FO0,0^GB20,20,1^FS^XZ"
            + "^LL600^XA^FO0,0^GB20,20,1^FS^XZ";

        Assert.Equal(new ZplLabelSize(800, 1200), ZplSizeScanner.ForLabel(zpl, 0));
        Assert.Equal(new ZplLabelSize(400, 1200), ZplSizeScanner.ForLabel(zpl, 1));
        Assert.Equal(new ZplLabelSize(400, 600), ZplSizeScanner.ForLabel(zpl, 2));
        Assert.Equal(new ZplLabelSize(400, 600), ZplSizeScanner.ForLabel(zpl, 9));
    }

    /// <summary>The Viewer picks a label by the renderer's index and sizes it by the
    /// scanner's, so both have to agree on what counts as a label.</summary>
    [Theory]
    [InlineData("stored format", "^XA^DFR:F.ZPL^FO0,0^A0N,30^FN1^FS^XZ^XA^PW400^LL200^XFR:F.ZPL^FN1^FDx^FS^XZ", "400x200")]
    [InlineData("stored format between labels",
        "^XA^PW800^LL400^XZ^XA^DFR:F.ZPL^FO0,0^A0N,30^FN1^FS^XZ^XA^PW400^LL200^XFR:F.ZPL^FN1^FDx^FS^XZ", "800x400 400x200")]
    [InlineData("stray end", "^XZ^XA^PW400^LL200^FO0,0^GB9,9,1^FS^XZ", "x 400x200")]
    [InlineData("restarted label", "^XA^PW800^LL400^XA^PW400^LL200^XZ^XA^PW600^LL300^XZ", "400x200 600x300")]
    [InlineData("unfinished last label", "^XA^PW800^LL400^XZ^XA^PW400^LL200", "800x400")]
    [InlineData("size text in a comment", "^XA^FX PW100 LL100^PW400^LL200^FO0,0^A0N,30^FDPW50^FS^XZ", "400x200")]
    public void SizeScanner_CountsTheSameLabelsAsTheRenderer(string _, string zpl, string expected)
    {
        string[] sizes = expected.Split(' ');
        Assert.Equal(sizes.Length, new BinaryKitsRenderer().Render(zpl, 50, 30, 8).LabelCount);
        Assert.Equal(sizes, sizes.Select((_, i) => ZplSizeScanner.ForLabel(zpl, i))
            .Select(s => $"{s.PrintWidthDots}x{s.LabelLengthDots}"));
        Assert.Equal(ZplSizeScanner.ForLabel(zpl, sizes.Length - 1), ZplSizeScanner.ForLabel(zpl, 99));
    }

    [Fact]
    public void Renderer_ReportsLabelCount_ForMultipleBlocks()
    {
        const string zpl =
            "^XA^FO40,40^A0N,40^FDLabel one^FS^XZ" +
            "^XA^FO40,40^A0N,40^FDLabel two^FS^XZ";

        var renderer = new BinaryKitsRenderer();
        var result = renderer.Render(zpl, 100, 30, 8);

        Assert.Equal(2, result.LabelCount);
    }

    [Fact]
    public void Renderer_SelectsRequestedLabel_ProducingDifferentImages()
    {
        const string zpl =
            "^XA^FO40,40^A0N,40^FDLabel one^FS^XZ" +
            "^XA^FO40,40^A0N,40^FDcompletely different second label^FS^XZ";

        var renderer = new BinaryKitsRenderer();
        var first = renderer.Render(zpl, 100, 30, 8, labelIndex: 0);
        var second = renderer.Render(zpl, 100, 30, 8, labelIndex: 1);

        Assert.True(first.Png.Length > 0);
        Assert.True(second.Png.Length > 0);
        Assert.NotEqual(first.Png.Length, second.Png.Length);
    }

    [Fact]
    public void Renderer_ClampsOutOfRangeLabelIndex()
    {
        const string zpl = "^XA^FO40,40^A0N,40^FDonly^FS^XZ";
        var result = new BinaryKitsRenderer().Render(zpl, 100, 30, 8, labelIndex: 5);
        Assert.Equal(1, result.LabelCount);
        Assert.True(result.Png.Length > 0);
    }
}
