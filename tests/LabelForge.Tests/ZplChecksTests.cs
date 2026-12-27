using System.Linq;
using LabelForge.Core.Checks;
using LabelForge.Core.Rendering;
using Xunit;

namespace LabelForge.Tests;

public class ZplChecksTests
{
    private sealed class RecordingRenderer : IZplRenderer
    {
        public RenderOutput? RequestedOutput { get; private set; }

        public RenderResult Render(
            string zpl, double widthMm, double heightMm, int dpmm,
            int labelIndex = 0, RenderOutput output = RenderOutput.Png)
        {
            RequestedOutput = output;
            return new RenderResult(
                [], 800, 480, ["^ZZ"], ["Synthetic render error"], 3, [], 0, 0, 0);
        }
    }
    [Fact]
    public void CleanZplProducesNoErrorsOrWarnings()
    {
        const string zpl = "^XA\n^CI28\n^PW800\n^LL480\n^FO40,40^A0N,32,32^FDHello world^FS\n^XZ";

        ZplCheckResult result = ZplChecks.Run(zpl, dpmm: 8);

        Assert.Equal(100, result.WidthMm, 1);
        Assert.Equal(60, result.HeightMm, 1);
        Assert.False(result.MeasuredSize);
        Assert.DoesNotContain(result.Findings, f => f.Severity is FindingSeverity.Error or FindingSeverity.Warning);
    }

    [Fact]
    public void ReportsUnsupportedCommandAndPreviewGap()
    {
        const string zpl = "^XA\n^PW800\n^LL480\n^MUM\n^RFW,H\n^FO40,40^GB100,40,2^FS\n^XZ";

        ZplCheckResult result = ZplChecks.Run(zpl, dpmm: 8);

        Assert.Contains(result.Findings, f => f.Code == FindingCodes.ZplCommandUnsupported && f.Message.Contains("^RFW,H"));
        Assert.Contains(result.Findings, f => f.Code == FindingCodes.ZplPreviewGap && f.Message.Contains("^MUM"));
    }

    [Fact]
    public void ReportsInvalidBarcodeAndOffLabelFieldFromRawZpl()
    {
        const string zpl =
            "^XA\n^PW400\n^LL240\n" +
            "^FO40,40^BEN,80,Y,N^FDABC^FS\n" +
            "^FO500,40^A0N,24,24^FDOutside^FS\n^XZ";

        ZplCheckResult result = ZplChecks.Run(zpl, dpmm: 8);

        Assert.Contains(result.Findings, f => f.Code == FindingCodes.BarcodeData && f.Severity == FindingSeverity.Error);
        Assert.Contains(result.Findings, f => f.Code == FindingCodes.PlacementOffLabel && f.Severity == FindingSeverity.Warning);
    }

    [Fact]
    public void ReportsMeasuredSizeAsInfoWhenPwAndLlAreAbsent()
    {
        const string zpl = "^XA\n^FO40,40^A0N,30,30^FDNo size header^FS\n^XZ";

        ZplCheckResult result = ZplChecks.Run(zpl, dpmm: 8);

        Assert.True(result.MeasuredSize);
        Assert.Contains(result.Findings, f => f.Code == FindingCodes.ZplMeasuredSize && f.Severity == FindingSeverity.Info);
    }

    [Fact]
    public void RequestsPixelOutputAndPreservesDiagnostics()
    {
        const string zpl = "^XA\n^PW800\n^LL480\n^FO40,40^A0N,30,30^FDPixel check^FS\n^XZ";
        var spy = new RecordingRenderer();

        ZplCheckResult result = ZplChecks.Run(zpl, dpmm: 8, renderer: spy);

        Assert.Equal(RenderOutput.Pixels, spy.RequestedOutput);
        Assert.Equal(3, result.LabelCount);
        Assert.Contains(result.Findings, f => f.Code == FindingCodes.ZplRenderError && f.Message == "Synthetic render error");
        Assert.Contains(result.Findings, f => f.Code == FindingCodes.ZplCommandUnsupported && f.Message.Contains("^ZZ"));
    }
}
