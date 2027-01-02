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

        public int? RequestedLabel { get; private set; }

        public RenderResult Render(
            string zpl, double widthMm, double heightMm, int dpmm,
            int labelIndex = 0, RenderOutput output = RenderOutput.Png)
        {
            RequestedOutput = output;
            RequestedLabel = labelIndex;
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

    /// <summary>The importer numbers every ^XA block; the renderer skips the ones that only
    /// store a format, so the block's own number would preview the label after it.</summary>
    [Fact]
    public void ABlockAfterAStoredFormatIsCheckedAgainstItsOwnPreview()
    {
        const string zpl = "^XA^DFR:F.ZPL^FO0,0^A0N,30^FN1^FS^XZ"
            + "^XA^PW400^LL200^FO10,10^A0N,30,30^FDA^FS^XZ"
            + "^XA^PW800^LL400^FO10,10^A0N,30,30^FDB^FS^XZ";
        var spy = new RecordingRenderer();

        ZplCheckResult second = ZplChecks.Inspect(zpl, 8, null, null, spy, null, 1, false, null);
        Assert.Equal(0, spy.RequestedLabel);
        Assert.Equal((50, 25), (second.WidthMm, second.HeightMm));

        ZplCheckResult third = ZplChecks.Inspect(zpl, 8, null, null, spy, null, 2, false, null);
        Assert.Equal(1, spy.RequestedLabel);
        Assert.Equal((100, 50), (third.WidthMm, third.HeightMm));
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
