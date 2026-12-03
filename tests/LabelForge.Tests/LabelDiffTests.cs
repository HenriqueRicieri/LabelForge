using System.Linq;
using LabelForge.Core.Rendering;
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
}
