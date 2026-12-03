using System.Linq;
using LabelForge.Core.Checks;
using Xunit;

namespace LabelForge.Tests;

public class ZplChecksTests
{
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
        const string zpl = "^XA\n^PW800\n^LL480\n^PMY\n^RFW,H\n^FO40,40^GB100,40,2^FS\n^XZ";

        ZplCheckResult result = ZplChecks.Run(zpl, dpmm: 8);

        Assert.Contains(result.Findings, f => f.Code == FindingCodes.ZplCommandUnsupported && f.Message.Contains("^RFW,H"));
        Assert.Contains(result.Findings, f => f.Code == FindingCodes.ZplPreviewGap && f.Message.Contains("^PMY"));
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
}
