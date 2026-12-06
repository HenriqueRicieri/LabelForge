using LabelForge.Core.Rendering;
using Xunit;

namespace LabelForge.Tests;

public class ZplCommandDiagnosticsTests
{
    [Theory]
    [InlineData("^PW800", ZplCommandCategory.HandledByApp)]
    [InlineData("^LL480", ZplCommandCategory.HandledByApp)]
    [InlineData("^CI28", ZplCommandCategory.HandledByApp)]
    [InlineData("^LH0,0", ZplCommandCategory.HandledByApp)]
    [InlineData("^PQ5,0,1,Y", ZplCommandCategory.PrinterControl)]
    [InlineData("^MD5", ZplCommandCategory.PrinterControl)]
    [InlineData("^PR4", ZplCommandCategory.PrinterControl)]
    [InlineData("^MNN", ZplCommandCategory.PrinterControl)]
    [InlineData("^MMT", ZplCommandCategory.PrinterControl)]
    [InlineData("^LT-10", ZplCommandCategory.PrinterControl)]
    [InlineData("~SD20", ZplCommandCategory.PrinterControl)]
    [InlineData("^COY,0", ZplCommandCategory.PrinterControl)]
    [InlineData("^IDSTRNWARE", ZplCommandCategory.PrinterControl)]
    [InlineData("~JB", ZplCommandCategory.PrinterControl)]
    [InlineData("^PMY", ZplCommandCategory.NotDrawnInPreview)]
    [InlineData("^POI", ZplCommandCategory.NotDrawnInPreview)]
    [InlineData("^ISSTRNWARE,N", ZplCommandCategory.NotDrawnInPreview)]
    [InlineData("^ILSTRNWARE", ZplCommandCategory.NotDrawnInPreview)]
    [InlineData("^FC%", ZplCommandCategory.NotDrawnInPreview)]
    [InlineData("^RFW,H", ZplCommandCategory.Unsupported)]
    [InlineData("^DFR:FMT.ZPL", ZplCommandCategory.Unsupported)]
    [InlineData("^ZZ123", ZplCommandCategory.Unsupported)]
    [InlineData("", ZplCommandCategory.Unsupported)]
    public void ClassifiesCommandsByCategory(string command, ZplCommandCategory expected)
    {
        Assert.Equal(expected, ZplCommandDiagnostics.ClassifyCommand(command));
    }

    [Fact]
    public void HandledAndPrinterControlCommandsReportAllSupported()
    {
        ZplCommandSummary summary = ZplCommandDiagnostics.Classify(
            ["^PW800", "^LL480", "^PW800", "^PQ2", "^PR4", "^MD-2"]);

        Assert.False(summary.HasUnsupported);
        Assert.False(summary.HasPreviewGaps);
        Assert.Equal(["^PW800", "^LL480"], summary.HandledByApp);
        Assert.Equal(["^PQ2", "^PR4", "^MD-2"], summary.PrinterControl);
        Assert.Equal("All commands supported", ZplCommandDiagnostics.FormatStatusLine(summary));

        string tooltip = ZplCommandDiagnostics.FormatDetailsTooltip(summary);
        Assert.Contains("Handled by LabelForge: ^PW800, ^LL480", tooltip);
        Assert.Contains("Printer control (non-visual): ^PQ2, ^PR4, ^MD-2", tooltip);
    }

    [Fact]
    public void UnsupportedAndPreviewGapCommandsAreReportedClearly()
    {
        ZplCommandSummary summary = ZplCommandDiagnostics.Classify(
            ["^PW800", "^LL480", "^PMY", "^RFW,H", "^ZZ99"]);

        Assert.True(summary.HasUnsupported);
        Assert.True(summary.HasPreviewGaps);
        Assert.Equal(["^RFW,H", "^ZZ99"], summary.Unsupported);
        Assert.Equal(["^PMY"], summary.NotDrawnInPreview);
        Assert.Equal(
            "2 unsupported: ^RFW,H, ^ZZ99 · Not drawn in preview: ^PMY",
            ZplCommandDiagnostics.FormatStatusLine(summary));
    }

    [Fact]
    public void RenderedLabelWithPwAndLlHasNoUnsupportedDiagnostics()
    {
        var renderer = new BinaryKitsRenderer();
        RenderResult result = renderer.Render(
            "^XA\n^CI28\n^PW800\n^LL480\n^FO20,20^A0N,30,30^FDHello^FS\n^XZ",
            widthMm: 100,
            heightMm: 60,
            dpmm: 8);

        ZplCommandSummary summary = ZplCommandDiagnostics.Classify(result.UnknownCommands);
        Assert.Empty(result.Errors);
        Assert.False(summary.HasUnsupported);
        Assert.Equal("All commands supported", ZplCommandDiagnostics.FormatStatusLine(summary));
    }
}
