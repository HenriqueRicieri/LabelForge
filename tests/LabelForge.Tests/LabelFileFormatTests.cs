using System.Text.Json;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Zpl;

namespace LabelForge.Tests;

/// <summary>
/// The .lfl format, frozen. Fixtures/format-v1.lfl was written by the serializer once,
/// with every element type and every setting away from its default, and is committed as
/// it came out. Round trips alone could not catch a renamed enum member, a changed
/// "$type" discriminator or a property that stopped being written: both sides of a round
/// trip change together, and every label already saved by a user stops opening. If this
/// test fails, the change breaks existing files and needs a migration, not a new fixture.
/// </summary>
public sealed class LabelFileFormatTests
{
    private static string Fixture() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "format-v1.lfl"))
            .ReplaceLineEndings("\n");

    [Fact]
    public void TheSavedFormatStillReadsAndWritesTheSameBytes()
    {
        string saved = Fixture();

        string written = LabelDocumentJson.Serialize(LabelDocumentJson.Deserialize(saved))
            .ReplaceLineEndings("\n");

        Assert.Equal(saved, written);
    }

    [Theory]
    [InlineData("^A0N,30,30^FH|^FD##NAME##", 2)]
    [InlineData("^A0N,30,30^FH_^FD##NAME##", 2)]
    [InlineData("^BCN,80,Y,N,Y^FD246810", 2)]
    [InlineData("^BCN,80,Y,N,N^FD246810", 1)]
    [InlineData("^B2N,80,Y,N,Y^FD246810", 1)]
    [InlineData("^A0N,30,30^FD##NAME##", 1)]
    public void SavesWithTheOldestVersionThatCanReproduceTheJob(string field, int expectedVersion)
    {
        var document = ZplDocumentImport.FromZpl($"^XA^PW800^LL480^FO20,20{field}^FS^XZ").Document;
        document.Elements.Insert(0, new TextElement { Text = "First field" });
        string json = LabelDocumentJson.Serialize(document);
        using var file = JsonDocument.Parse(json);
        Assert.Equal(expectedVersion, file.RootElement.GetProperty("SchemaVersion").GetInt32());
        Assert.Empty(LabelSchema.ValidateDocumentJson(json));
        LabelDocument reopened = LabelDocumentJson.Deserialize(json);
        Assert.Equal(json, LabelDocumentJson.Serialize(reopened));
        var generator = new ZplGenerator();
        Assert.Equal(generator.Generate(document), generator.Generate(reopened));

        document.Elements.RemoveAt(1);
        Assert.Contains("\"SchemaVersion\": 1", LabelDocumentJson.Serialize(document), StringComparison.Ordinal);
    }

    [Fact]
    public void AnEarlyMarkerFileRetainsItsIndicatorAndUpgradesOnlyOnSave()
    {
        const string json = """
            {"SchemaVersion":1,"Document":{"Elements":[{"$type":"text","FieldHexIndicator":"|","Text":"##LOT##"}]}}
            """;
        var document = LabelDocumentJson.Deserialize(json);
        Assert.Contains("^FH|^FD##LOT##", new ZplGenerator().Generate(document), StringComparison.Ordinal);
        Assert.Contains("\"SchemaVersion\": 2", LabelDocumentJson.Serialize(document), StringComparison.Ordinal);
    }

    [Fact]
    public void AVersionOneCode128FlagHasNoSafeDefault()
    {
        // 0.10.0 kept the 2-of-5 flag when switching to Code 128 but printed N.
        // A later development build stored the same flag for an imported Y.
        const string json = """
            {"SchemaVersion":1,"Document":{"Elements":[
              {"$type":"barcode","Symbology":"Code128","Data":"246810","AddCheckDigit":true}
            ]}}
            """;
        JsonException error = Assert.ThrowsAny<JsonException>(() => LabelDocumentJson.Deserialize(json));
        Assert.Contains("Mod 10", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReviewOnlyChangesFlaggedCode128FieldsAndLeavesIndependentCopies()
    {
        const string json = """
            {"SchemaVersion":1,"Document":{"Elements":[
              {"$type":"barcode","Symbology":"Code128","Data":"111","AddCheckDigit":true},
              {"$type":"barcode","Symbology":"Code128","Data":"222","AddCheckDigit":false},
              {"$type":"barcode","Symbology":"Interleaved2of5","Data":"333","AddCheckDigit":true},
              {"$type":"barcode","Symbology":"Code128","Data":"444","AddCheckDigit":true}
            ]}}
            """;
        var review = Assert.Throws<Code128ReviewRequiredException>(() => LabelDocumentJson.Deserialize(json));
        Assert.Equal(2, review.AffectedCount);
        var original = review.Resolve(false);
        var withDigit = review.Resolve(true);
        Assert.Equal([false, false, true, false], original.Elements.Cast<BarcodeElement>().Select(b => b.AddCheckDigit));
        Assert.Equal([true, false, true, true], withDigit.Elements.Cast<BarcodeElement>().Select(b => b.AddCheckDigit));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[null]")]
    public void InvalidElementsCannotOpenAsAReviewedCopy(string elements)
    {
        Assert.Throws<JsonException>(() => LabelDocumentJson.Deserialize(
            $$"""{"SchemaVersion":1,"Document":{"Elements":{{elements}} } }"""));
    }

    [Fact]
    public void EveryElementTypeAndSettingComesBack()
    {
        LabelDocument document = LabelDocumentJson.Deserialize(Fixture());

        Assert.Equal(
            ["text", "barcode", "qr", "datamatrix", "pdf417", "image", "line", "box", "ellipse", "diagonal"],
            document.Elements.Select(e => e switch
            {
                TextElement => "text",
                BarcodeElement => "barcode",
                QrCodeElement => "qr",
                DataMatrixElement => "datamatrix",
                Pdf417Element => "pdf417",
                ImageElement => "image",
                LineElement => "line",
                BoxElement => "box",
                EllipseElement => "ellipse",
                DiagonalLineElement => "diagonal",
                _ => "unknown",
            }));

        var text = (TextElement)document.Elements[0];
        Assert.Equal((TextJustification.Center, FieldAnchor.Baseline, Orientation.Rotated90),
            (text.Justification, text.Anchor, text.Orientation));
        Assert.Equal(BarcodeSymbology.Interleaved2of5, ((BarcodeElement)document.Elements[1]).Symbology);
        Assert.Equal(QrErrorCorrection.Quartile, ((QrCodeElement)document.Elements[2]).ErrorCorrection);
        Assert.Equal(DitherMode.Atkinson, ((ImageElement)document.Elements[5]).Dithering);
        Assert.Equal(MediaHandling.Cutter, document.Print.MediaHandling);
        Assert.Equal(VariableKind.Counter, document.Variables["SERIE"].Kind);
        Assert.Equal(VariableKind.Clock, document.Variables["DATA"].Kind);
        Assert.Equal("{{", document.Markers.Open);
        Assert.Equal(50.8, document.HeightMm, 3);
    }
}
