using LabelForge.Core.Model;
using LabelForge.Core.Zpl;
using Xunit;

namespace LabelForge.Tests;

public sealed class ZplAnnotatorTests
{
    [Fact]
    public void AnnotatesStandardCommandsWithLineNumbersAndMarkers()
    {
        string zpl = string.Join('\n',
        [
            "^XA",
            "^CI28",
            "^PW800",
            "^FO40,80^A0N,36,36^FDLot ##LOTE##^FS",
            "^FO40,140^BCN,80,Y,N,N^FD123456^FS",
            "^XZ",
        ]);

        IReadOnlyList<ZplAnnotation> annotations = ZplAnnotator.Annotate(zpl);

        ZplAnnotation ci = Assert.Single(annotations, a => a.CommandText == "^CI");
        Assert.Equal(2, ci.Span.Line);
        Assert.Contains("UTF-8", ci.Summary);

        ZplAnnotation fd = annotations.First(a => a.CommandText == "^FD");
        Assert.Equal(4, fd.Span.Line);
        Assert.Single(fd.Markers, "LOTE");
        Assert.Contains("LOTE", fd.Summary);

        ZplAnnotation bc = Assert.Single(annotations, a => a.CommandText == "^BC");
        Assert.Equal(5, bc.Span.Line);
        Assert.Contains("Code 128", bc.Summary);
    }

    [Fact]
    public void FindAtOffsetReturnsCommandCoveringCharacterOffset()
    {
        const string zpl = "^XA\n^FO40,80^A0N,30,30^FDHello^FS\n^XZ";
        IReadOnlyList<ZplAnnotation> annotations = ZplAnnotator.Annotate(zpl);

        int fontOffset = zpl.IndexOf("^A0N", StringComparison.Ordinal) + 2;
        ZplAnnotation? hit = ZplAnnotator.FindAtOffset(annotations, fontOffset);

        Assert.NotNull(hit);
        Assert.Equal("^A0", hit!.CommandText);
        Assert.Equal(2, hit.Span.Line);
    }

    [Fact]
    public void LocateCommandTokenFindsExactCommandLine()
    {
        const string zpl = "^XA\n^PW800\n^PMY\n^RFW,H^FD1234^FS\n^XZ";
        IReadOnlyList<ZplAnnotation> annotations = ZplAnnotator.Annotate(zpl);

        ZplCommandSpan? pm = ZplAnnotator.LocateCommandToken(annotations, "^PMY");
        ZplCommandSpan? rf = ZplAnnotator.LocateCommandToken(annotations, "^RFW,H");

        Assert.NotNull(pm);
        Assert.Equal(3, pm!.Value.Line);
        Assert.NotNull(rf);
        Assert.Equal(4, rf!.Value.Line);
    }

    [Fact]
    public void GeneratorTracksExactElementLineAndOffsetSpans()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        var title = new TextElement { X = 40, Y = 40, Text = "ACME", FontHeightDots = 36 };
        var code = new BarcodeElement { X = 40, Y = 120, Data = "123456", HeightDots = 80 };
        doc.Elements.Add(title);
        doc.Elements.Add(code);

        var generator = new ZplGenerator();
        string zpl = generator.Generate(doc);

        Assert.True(generator.LastElementSpans.TryGetValue(title.Id, out ZplLineRange titleSpan));
        Assert.True(generator.LastElementSpans.TryGetValue(code.Id, out ZplLineRange codeSpan));

        string titleSlice = zpl[titleSpan.StartOffset..titleSpan.EndOffset];
        string codeSlice = zpl[codeSpan.StartOffset..codeSpan.EndOffset];
        Assert.Contains("^FDACME^FS", titleSlice);
        Assert.Contains("^FD123456^FS", codeSlice);
        Assert.True(titleSpan.StartLine < codeSpan.StartLine);
    }
}
