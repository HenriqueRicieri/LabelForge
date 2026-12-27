using System.Text.Json.Nodes;
using LabelForge.Core.Editing;
using LabelForge.Core.Io;
using LabelForge.Core.Model;

namespace LabelForge.Tests;

public sealed class DocumentOpsTests
{
    [Fact]
    public void Apply_CoversAllOpsEndToEnd()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 50, Dpmm = 8 };

        // 1. add + set_label + set_sample
        DocumentOpsResult addRes = DocumentOps.Apply(doc,
        [
            new DocumentOp { Op = "set_label", WidthMm = 100, HeightMm = 60, Dpmm = 8, Copies = 2 },
            new DocumentOp
            {
                Op = "add",
                Element = new JsonObject
                {
                    ["$type"] = "text",
                    ["Name"] = "Title",
                    ["Text"] = "##ITEM##",
                    ["FontHeightDots"] = 36,
                    ["X"] = 20,
                    ["Y"] = 20,
                },
            },
            new DocumentOp
            {
                Op = "add",
                Element = new JsonObject
                {
                    ["$type"] = "box",
                    ["Name"] = "Frame",
                    ["WidthDots"] = 100,
                    ["HeightDots"] = 60,
                    ["X"] = 40,
                    ["Y"] = 100,
                },
            },
            new DocumentOp
            {
                Op = "add",
                Element = new JsonObject
                {
                    ["$type"] = "text",
                    ["Name"] = "Footer",
                    ["Text"] = "Bottom",
                    ["FontHeightDots"] = 24,
                    ["X"] = 200,
                    ["Y"] = 200,
                },
            },
            new DocumentOp { Op = "set_sample", Variable = "ITEM", Value = "Widget" },
        ]);

        Assert.True(addRes.Success, string.Join("; ", addRes.Errors.Select(e => e.Message)));
        Assert.Equal(60, addRes.Document.HeightMm);
        Assert.Equal(2, addRes.Document.Print.Copies);
        Assert.Equal("Widget", addRes.Document.SampleValues["ITEM"]);
        Assert.Equal(3, addRes.CreatedElementIds.Count);

        Guid titleId = addRes.CreatedElementIds[0];
        Guid boxId = addRes.CreatedElementIds[1];
        Guid footerId = addRes.CreatedElementIds[2];

        // 2. update, move (mm), resize, rotate, align, distribute, group, ungroup, remove
        DocumentOpsResult editRes = DocumentOps.Apply(addRes.Document,
        [
            new DocumentOp { Op = "update", Id = titleId, Properties = new JsonObject { ["Text"] = "Updated" } },
            new DocumentOp { Op = "move", Id = titleId, XMm = 5.0, YMm = 4.0 },
            new DocumentOp { Op = "resize", Id = boxId, WidthDots = 160, HeightDots = 80 },
            new DocumentOp { Op = "rotate", Id = titleId, Orientation = "90" },
            new DocumentOp { Op = "align", Ids = [titleId, boxId], Edge = "Left" },
            new DocumentOp { Op = "distribute", Ids = [titleId, boxId, footerId], Axis = "horizontal" },
            new DocumentOp { Op = "group", Ids = [titleId, boxId] },
        ]);

        Assert.True(editRes.Success, string.Join("; ", editRes.Errors.Select(e => e.Message)));
        TextElement movedTitle = (TextElement)editRes.Document.Elements.Single(e => e.Id == titleId);
        BoxElement resizedBox = (BoxElement)editRes.Document.Elements.Single(e => e.Id == boxId);
        Assert.Equal("Updated", movedTitle.Text);
        Assert.Equal(Orientation.Rotated90, movedTitle.Orientation);
        Assert.Equal(160, resizedBox.WidthDots);
        Assert.Equal(80, resizedBox.HeightDots);
        Assert.NotNull(movedTitle.GroupId);
        Assert.Equal(movedTitle.GroupId, resizedBox.GroupId);

        DocumentOpsResult ungroupRemove = DocumentOps.Apply(editRes.Document,
        [
            new DocumentOp { Op = "ungroup", Id = titleId },
            new DocumentOp { Op = "remove", Id = footerId },
        ]);
        Assert.True(ungroupRemove.Success);
        Assert.Equal(2, ungroupRemove.Document.Elements.Count);
        Assert.All(ungroupRemove.Document.Elements, e => Assert.Null(e.GroupId));
    }

    [Fact]
    public void Apply_FailingThirdOpLeavesOriginalDocumentByteIdentical()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 50, Dpmm = 8 };
        var text = new TextElement { Name = "T1", X = 20, Y = 20, Text = "Original", FontHeightDots = 30 };
        doc.Elements.Add(text);

        string beforeJson = LabelDocumentJson.Serialize(doc);

        DocumentOpsResult res = DocumentOps.Apply(doc,
        [
            new DocumentOp { Op = "move", Id = text.Id, X = 100, Y = 100 },
            new DocumentOp { Op = "update", Id = text.Id, Properties = new JsonObject { ["Text"] = "Mutated" } },
            new DocumentOp { Op = "remove", Id = Guid.NewGuid() }, // fails at index 2
        ]);

        Assert.False(res.Success);
        DocumentOpError err = Assert.Single(res.Errors);
        Assert.Equal(2, err.OpIndex);
        Assert.Equal("remove", err.Op);
        Assert.Equal(beforeJson, LabelDocumentJson.Serialize(doc));
        Assert.Equal(beforeJson, LabelDocumentJson.Serialize(res.Document));
    }

    [Fact]
    public void OptionalPropertiesCanBeSetEvenIfOmittedFromTheSavedJson()
    {
        var doc = new LabelDocument();
        var text = new TextElement { Text = "##ID##" };
        doc.Elements.Add(text);
        var result = DocumentOps.Apply(doc, [new DocumentOp
        {
            Op = "update", Id = text.Id,
            Properties = new JsonObject { ["fieldHexIndicator"] = "|", ["text"] = "##LOT##" },
        }]);
        Assert.True(result.Success);
        var updated = Assert.IsType<TextElement>(Assert.Single(result.Document.Elements));
        Assert.Equal('|', updated.FieldHexIndicator);
        Assert.Equal("##LOT##", updated.Text);
    }

    [Fact]
    public void APropertyTypoRejectsTheWholeBatchAndNamesTheProperty()
    {
        var doc = new LabelDocument();
        var text = new TextElement { Text = "original" };
        doc.Elements.Add(text);
        var result = DocumentOps.Apply(doc,
        [
            new DocumentOp { Op = "update", Id = text.Id, Properties = new JsonObject { ["Text"] = "changed" } },
            new DocumentOp { Op = "update", Id = text.Id, Properties = new JsonObject { ["FontHeigthDots"] = 60 } },
        ]);
        Assert.False(result.Success);
        Assert.Contains("FontHeigthDots", Assert.Single(result.Errors).Message);
        Assert.Equal("original", Assert.IsType<TextElement>(Assert.Single(result.Document.Elements)).Text);
    }

    [Theory]
    [InlineData("update")]
    [InlineData("remove")]
    [InlineData("resize")]
    [InlineData("rotate")]
    [InlineData("ungroup")]
    [InlineData("group")]
    public void AGroupWithALockedMemberIsHeldForEveryEdit(string verb)
    {
        var doc = new LabelDocument();
        var group = Guid.NewGuid();
        var fixedText = new TextElement { Text = "fixed", IsLocked = true, GroupId = group };
        var member = new TextElement { Text = "member", GroupId = group };
        var extra = new TextElement { Text = "free" };
        doc.Elements.Add(fixedText);
        doc.Elements.Add(member);
        doc.Elements.Add(extra);
        string original = LabelDocumentJson.Serialize(doc);
        var result = DocumentOps.Apply(doc, [new DocumentOp
        {
            Op = verb, Id = member.Id, Ids = [member.Id, extra.Id], HeightDots = 20, Orientation = "90",
            Properties = new JsonObject { ["Text"] = "changed" },
        }]);
        Assert.False(result.Success);
        Assert.Contains("locked", Assert.Single(result.Errors).Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(original, LabelDocumentJson.Serialize(result.Document));
    }

    [Fact]
    public void Apply_RejectsEditsToLockedElements()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 50, Dpmm = 8 };
        var locked = new TextElement { Name = "Fixed", X = 20, Y = 20, Text = "Keep", IsLocked = true };
        doc.Elements.Add(locked);

        foreach (DocumentOp op in new[]
                 {
                     new DocumentOp { Op = "move", Id = locked.Id, X = 50, Y = 50 },
                     new DocumentOp { Op = "resize", Id = locked.Id, HeightDots = 60 },
                     new DocumentOp { Op = "rotate", Id = locked.Id, Orientation = "90" },
                     new DocumentOp { Op = "update", Id = locked.Id, Properties = new JsonObject { ["Text"] = "No" } },
                     new DocumentOp { Op = "remove", Id = locked.Id },
                 })
        {
            DocumentOpsResult res = DocumentOps.Apply(doc, [op]);
            Assert.False(res.Success, $"Locked element should reject '{op.Op}'.");
            Assert.Contains(res.Errors, e => e.Message.Contains("locked", StringComparison.OrdinalIgnoreCase));
        }
    }
}
