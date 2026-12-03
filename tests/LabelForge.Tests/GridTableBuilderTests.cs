using LabelForge.Core.Editing;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using LabelForge.Core.Zpl;

namespace LabelForge.Tests;

public sealed class GridTableBuilderTests
{
    [Fact]
    public void Build_GeneratesMinimalAlignedGbElementsGroupedTogether()
    {
        var spec = new GridTableSpec(
            Rows: 4,
            Columns: 3,
            WidthDots: 600,
            HeightDots: 240,
            OuterBorderDots: 3,
            InnerDividerDots: 2,
            X: 40,
            Y: 60);

        IReadOnlyList<Element> elements = GridTableBuilder.Build(spec, startZOrder: 10);

        // Minimal count: 1 outer box + (4-1) horizontal lines + (3-1) vertical lines = 6 elements.
        Assert.Equal(6, elements.Count);
        BoxElement box = Assert.IsType<BoxElement>(elements[0]);
        Assert.Equal(40, box.X);
        Assert.Equal(60, box.Y);
        Assert.Equal(600, box.WidthDots);
        Assert.Equal(240, box.HeightDots);
        Assert.Equal(3, box.ThicknessDots);
        Assert.NotNull(box.GroupId);

        // Every element shares the same group and ungroups cleanly.
        Assert.All(elements, e => Assert.Equal(box.GroupId, e.GroupId));

        LineElement[] horizontal = elements.OfType<LineElement>().Where(l => !l.IsVertical).ToArray();
        LineElement[] vertical = elements.OfType<LineElement>().Where(l => l.IsVertical).ToArray();
        Assert.Equal(3, horizontal.Length);
        Assert.Equal(2, vertical.Length);
        Assert.All(horizontal, h =>
        {
            Assert.Equal(40, h.X);
            Assert.Equal(600, h.LengthDots);
            Assert.Equal(2, h.ThicknessDots);
            Assert.InRange(h.Y, 63, 295);
        });
        Assert.All(vertical, v =>
        {
            Assert.Equal(60, v.Y);
            Assert.Equal(240, v.LengthDots);
            Assert.Equal(2, v.ThicknessDots);
            Assert.InRange(v.X, 43, 635);
        });

        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        foreach (Element e in elements)
        {
            doc.Elements.Add(e);
        }

        // Emits exactly 6 ^GB commands and renders cleanly offline.
        string zpl = new ZplGenerator().Generate(doc);
        int gbCount = zpl.Split("^GB", StringSplitOptions.None).Length - 1;
        Assert.Equal(6, gbCount);

        RenderResult rendered = new BinaryKitsRenderer().Render(zpl, doc.WidthMm, doc.HeightMm, doc.Dpmm);
        Assert.Empty(rendered.Errors);
        Assert.True(rendered.HasImage);

        // Ungroup clears GroupId cleanly and .lfl round-trips.
        Groups.Ungroup(doc.Elements);
        Assert.All(doc.Elements, e => Assert.Null(e.GroupId));
        LabelDocument reloaded = LabelDocumentJson.Deserialize(LabelDocumentJson.Serialize(doc));
        Assert.Equal(6, reloaded.Elements.Count);
    }

    [Fact]
    public void Build_SingleCellTableProducesOneUngroupedBox()
    {
        IReadOnlyList<Element> elements = GridTableBuilder.Build(new GridTableSpec(1, 1, 200, 100));
        BoxElement only = Assert.IsType<BoxElement>(Assert.Single(elements));
        Assert.Null(only.GroupId);
    }
}
