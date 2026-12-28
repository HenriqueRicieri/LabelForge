using System.Text.Json;
using LabelForge.Core.Io;
using LabelForge.Core.Model;

namespace LabelForge.Tests;

public sealed class LabelDocumentJsonTests
{
    private static LabelDocument SampleDocument()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 12 };
        doc.Elements.Add(new TextElement
        {
            Name = "Title", X = 50, Y = 40, Text = "Olá ##VAR##", FontHeightDots = 60,
            Orientation = Orientation.Rotated270, ZOrder = 1,
        });
        doc.Elements.Add(new BarcodeElement
        {
            Name = "Code", X = 50, Y = 170, Data = "LF-1", Symbology = BarcodeSymbology.Code39,
            HeightDots = 120, ModuleWidthDots = 3, WideBarRatio = 2.5, PrintInterpretationLine = false,
        });
        doc.Elements.Add(new QrCodeElement
        {
            X = 600, Y = 170, Data = "https://x", Magnification = 4, ErrorCorrection = QrErrorCorrection.High,
        });
        doc.Elements.Add(new LineElement { X = 10, Y = 10, LengthDots = 300, ThicknessDots = 2, IsVertical = true });
        doc.Elements.Add(new BoxElement { X = 5, Y = 5, WidthDots = 700, HeightDots = 400, IsLocked = true });
        return doc;
    }

    [Fact]
    public void RoundTrip_PreservesEveryElementTypeAndProperty()
    {
        var original = SampleDocument();

        string json = LabelDocumentJson.Serialize(original);
        LabelDocument restored = LabelDocumentJson.Deserialize(json);

        // Re-serializing the restored document must reproduce the exact JSON:
        // any property that fails to round-trip would show up as a difference.
        Assert.Equal(json, LabelDocumentJson.Serialize(restored));

        Assert.Equal(5, restored.Elements.Count);
        Assert.Equal(original.Elements[0].Id, restored.Elements[0].Id);

        var text = Assert.IsType<TextElement>(restored.Elements[0]);
        Assert.Equal("Olá ##VAR##", text.Text);
        Assert.Equal(Orientation.Rotated270, text.Orientation);

        var barcode = Assert.IsType<BarcodeElement>(restored.Elements[1]);
        Assert.Equal(BarcodeSymbology.Code39, barcode.Symbology);
        Assert.Equal(2.5, barcode.WideBarRatio);
        Assert.False(barcode.PrintInterpretationLine);

        Assert.True(Assert.IsType<BoxElement>(restored.Elements[4]).IsLocked);
    }

    [Fact]
    public void Guides_RoundTrip()
    {
        var original = SampleDocument();
        original.VerticalGuides.Add(160);
        original.VerticalGuides.Add(400);
        original.HorizontalGuides.Add(240);

        LabelDocument restored = LabelDocumentJson.Deserialize(LabelDocumentJson.Serialize(original));

        Assert.Equal([160, 400], restored.VerticalGuides);
        Assert.Equal([240], restored.HorizontalGuides);
    }

    [Fact]
    public void FileWithoutGuides_LoadsWithEmptyGuideLists()
    {
        // A pre-guides .lfl has no guide properties; loading must default them.
        string json = LabelDocumentJson.Serialize(SampleDocument())
            .Replace("\"VerticalGuides\": [],", string.Empty)
            .Replace("\"HorizontalGuides\": [],", string.Empty);

        LabelDocument restored = LabelDocumentJson.Deserialize(json);

        Assert.Empty(restored.VerticalGuides);
        Assert.Empty(restored.HorizontalGuides);
    }

    [Fact]
    public void SingleElement_RoundTrips_WithTypeAndProperties()
    {
        var original = new BarcodeElement
        {
            X = 10, Y = 20, Data = "ABC", Symbology = BarcodeSymbology.Code39,
            ModuleWidthDots = 4, Orientation = Orientation.Rotated90,
        };

        Element copy = LabelDocumentJson.DeserializeElement(LabelDocumentJson.SerializeElement(original));

        var barcode = Assert.IsType<BarcodeElement>(copy);
        Assert.Equal(original.Id, barcode.Id);
        Assert.Equal("ABC", barcode.Data);
        Assert.Equal(BarcodeSymbology.Code39, barcode.Symbology);
        Assert.Equal(4, barcode.ModuleWidthDots);
        Assert.Equal(Orientation.Rotated90, barcode.Orientation);
    }

    [Fact]
    public void Deserialize_RejectsNewerSchemaVersions()
    {
        string json = LabelDocumentJson.Serialize(new LabelDocument())
            .Replace("\"SchemaVersion\": 1", "\"SchemaVersion\": 999");

        Assert.ThrowsAny<System.Text.Json.JsonException>(() => LabelDocumentJson.Deserialize(json));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Deserialize_RejectsNonPositiveSchemaVersions(int version)
    {
        string json = LabelDocumentJson.Serialize(new LabelDocument())
            .Replace("\"SchemaVersion\": 1", $"\"SchemaVersion\": {version}");

        Assert.ThrowsAny<JsonException>(() => LabelDocumentJson.Deserialize(json));
    }

    [Fact]
    public void Deserialize_RejectsMissingSchemaVersion()
    {
        const string json = """
            {"Document":{"WidthMm":100,"HeightMm":60,"Dpmm":8,"Elements":[]}}
            """;

        Assert.ThrowsAny<JsonException>(() => LabelDocumentJson.Deserialize(json));
    }

    [Theory]
    [InlineData("0", "60", "8")]
    [InlineData("-10", "60", "8")]
    [InlineData("100", "0", "8")]
    [InlineData("100", "-5", "8")]
    [InlineData("100", "60", "0")]
    [InlineData("100", "60", "-1")]
    public void Deserialize_RejectsInvalidDimensions(string width, string height, string dpmm)
    {
        string json = $$$"""
            {"SchemaVersion":1,"Document":{"WidthMm":{{{width}}},"HeightMm":{{{height}}},"Dpmm":{{{dpmm}}},"Elements":[]}}
            """;

        Assert.ThrowsAny<JsonException>(() => LabelDocumentJson.Deserialize(json));
    }

    [Fact]
    public void Deserialize_RejectsNonFiniteDimensions()
    {
        const string json = """
            {"SchemaVersion":1,"Document":{"WidthMm":1e400,"HeightMm":60,"Dpmm":8,"Elements":[]}}
            """;

        Assert.ThrowsAny<JsonException>(() => LabelDocumentJson.Deserialize(json));
    }

    [Fact]
    public void Deserialize_RejectsDuplicateElementIds()
    {
        const string json = """
            {"SchemaVersion":1,"Document":{"WidthMm":100,"HeightMm":60,"Dpmm":8,"Elements":[
              {"$type":"text","Id":"00000000-0000-0000-0000-000000000001","Text":"A"},
              {"$type":"text","Id":"00000000-0000-0000-0000-000000000001","Text":"B"}
            ]}}
            """;

        Assert.ThrowsAny<JsonException>(() => LabelDocumentJson.Deserialize(json));
    }

    [Fact]
    public void Deserialize_RejectsEmptyElementId()
    {
        const string json = """
            {"SchemaVersion":1,"Document":{"WidthMm":100,"HeightMm":60,"Dpmm":8,"Elements":[
              {"$type":"text","Id":"00000000-0000-0000-0000-000000000000","Text":"A"}
            ]}}
            """;

        Assert.ThrowsAny<JsonException>(() => LabelDocumentJson.Deserialize(json));
    }

    [Theory]
    [InlineData("""{"$type":"text","Font":"Z"}""")]
    [InlineData("""{"$type":"barcode","WideBarRatio":0}""")]
    [InlineData("""{"$type":"barcode","WideBarRatio":-1}""")]
    [InlineData("""{"$type":"qr","Magnification":0}""")]
    [InlineData("""{"$type":"datamatrix","ModuleSizeDots":0}""")]
    [InlineData("""{"$type":"pdf417","ModuleWidthDots":11}""")]
    [InlineData("""{"$type":"pdf417","SecurityLevel":9}""")]
    [InlineData("""{"$type":"pdf417","DataColumns":31}""")]
    [InlineData("""{"$type":"image","Threshold":0}""")]
    [InlineData("""{"$type":"image","Threshold":255}""")]
    [InlineData("""{"$type":"box","CornerRoundness":9}""")]
    public void Deserialize_RejectsOutOfRangeFieldValues(string element)
    {
        string json = $$$"""
            {"SchemaVersion":1,"Document":{"WidthMm":100,"HeightMm":60,"Dpmm":8,"Elements":[{{{element}}}]}}
            """;

        Assert.ThrowsAny<JsonException>(() => LabelDocumentJson.Deserialize(json));
    }

    [Fact]
    public void Deserialize_StillAcceptsValuesTheAppCanSaveFromImportedLabels()
    {
        // Imported ZPL can carry values outside the property panel's limits; saving and
        // reopening that label must keep working rather than reject the project.
        const string json = """
            {"SchemaVersion":1,"Document":{"WidthMm":100,"HeightMm":60,"Dpmm":8,
              "Print":{"Copies":1,"DarknessDelta":40,"SpeedIps":20,"LabelTopDots":-150},
              "Elements":[
                {"$type":"barcode","WideBarRatio":4.0,"ModuleWidthDots":12,"Data":"123"},
                {"$type":"text","Font":"0","FontHeightDots":0,"Text":"x"}
              ]}}
            """;

        LabelDocument document = LabelDocumentJson.Deserialize(json);

        Assert.Equal(4.0, ((BarcodeElement)document.Elements[0]).WideBarRatio);
        Assert.Equal(12, ((BarcodeElement)document.Elements[0]).ModuleWidthDots);
        Assert.Equal(0, ((TextElement)document.Elements[1]).FontHeightDots);
        Assert.Equal(40, document.Print.DarknessDelta);
    }
}
