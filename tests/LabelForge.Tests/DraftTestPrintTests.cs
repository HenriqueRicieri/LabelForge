using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using LabelForge.Core.Zpl;

namespace LabelForge.Tests;

public sealed class DraftTestPrintTests
{
    [Fact]
    public void BuildWithDraftTestMark_StampsInsidePrintableAreaWithoutMutatingDocumentOrExport()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        doc.Elements.Add(new TextElement { X = 40, Y = 120, Text = "PROD LABEL", FontHeightDots = 36 });

        string exported = new ZplGenerator().Generate(doc);
        PrintJobResult normal = PrintJob.Build(doc, new DateTime(2026, 12, 3, 10, 0, 0));
        PrintJobResult testJob = PrintJob.Build(doc, new DateTime(2026, 12, 3, 10, 0, 0), draftTestMark: true);

        Assert.DoesNotContain("^FDTEST^FS", exported, StringComparison.Ordinal);
        Assert.DoesNotContain("^FDTEST^FS", normal.Zpl, StringComparison.Ordinal);
        Assert.Contains("^FDTEST^FS", testJob.Zpl, StringComparison.Ordinal);

        // Original document is completely untouched.
        Assert.Single(doc.Elements);

        // Corner stamp stays inside printable area even on small labels.
        var small = new LabelDocument { WidthMm = 25, HeightMm = 15, Dpmm = 8 };
        TextElement stamp = PrintJob.CreateDraftTestStamp(small);
        Assert.True(ElementPlacement.IsPrintable(stamp, small));

        // Offline preview renders the stamped job without errors.
        RenderResult rendered = new BinaryKitsRenderer().Render(testJob.Zpl, doc.WidthMm, doc.HeightMm, doc.Dpmm);
        Assert.Empty(rendered.Errors);
        Assert.True(rendered.HasImage);
    }
}
