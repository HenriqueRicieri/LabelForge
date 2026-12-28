using System.Text.Json.Nodes;
using LabelForge.Core.Editing;
using LabelForge.Core.Model;

namespace LabelForge.Tests;

public sealed class DocumentOpsValidationTests
{
    [Fact]
    public void Apply_RejectsValuesTheLoaderWouldRefuse()
    {
        var document = new LabelDocument();
        var element = new JsonObject { ["$type"] = "qr", ["Magnification"] = 0, ["Data"] = "x" };

        DocumentOpsResult result = DocumentOps.Apply(document, [new DocumentOp { Op = "add", Element = element }]);

        Assert.False(result.Success);
        Assert.Same(document, result.Document);
    }
}
