using System.Linq;
using LabelForge.Core.Checks;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Printers;
using LabelForge.Core.Rendering;
using LabelForge.Core.Zpl;
using Xunit;

namespace LabelForge.Tests;

public class LegacyEncodingTests
{
    [Fact]
    public void Legacy850EmitsCi0AndHexEscapesPortugueseAccents()
    {
        var doc = new LabelDocument
        {
            WidthMm = 100,
            HeightMm = 60,
            Dpmm = 8,
            TextEncoding = TextEncodingMode.Legacy850,
        };
        doc.Elements.Add(new TextElement
        {
            X = 40,
            Y = 40,
            Text = "Produção: Ç Ã É Ó ç ã é ó",
            FontHeightDots = 30,
        });

        string zpl = new ZplGenerator().Generate(doc);

        Assert.Contains("^CI0", zpl);
        Assert.DoesNotContain("^CI28", zpl);
        Assert.Contains("^FH_^FDProdu_87_C6o: _80 _C7 _90 _E0 _87 _C6 _82 _A2^FS", zpl);

        // Round-trip: generate -> import -> generate must be byte-identical.
        ZplDocumentImportResult imported = ZplDocumentImport.FromZpl(zpl, dpmm: 8);
        Assert.Equal(TextEncodingMode.Legacy850, imported.Document.TextEncoding);
        var text = Assert.IsType<TextElement>(Assert.Single(imported.Document.Elements));
        Assert.Equal("Produção: Ç Ã É Ó ç ã é ó", text.Text);
        Assert.Equal(zpl, new ZplGenerator().Generate(imported.Document));

        // Offline preview renders cleanly under ^CI0 + ^FH_.
        RenderResult rendered = new BinaryKitsRenderer().Render(zpl, 100, 60, 8);
        Assert.True(rendered.HasImage);
        Assert.Empty(rendered.Errors);
    }

    [Fact]
    public void Legacy850KeepsTemplateMarkersVerbatimWhileEscapingSurroundingLiterals()
    {
        string field = ZplEncoding.FieldData(
            "Composição: ##NOME_PRODUTO## (nº ##LOTE_1##)",
            MarkerSyntax.Default,
            TextEncodingMode.Legacy850);

        Assert.Contains("##NOME_PRODUTO##", field);
        Assert.Contains("##LOTE_1##", field);
        Assert.Contains("Composi_87_C6o:", field);
        Assert.Contains("(n_A7 ", field);
    }

    [Fact]
    public void Utf8ModeRemainsByteIdenticalToDefault()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        doc.Elements.Add(new TextElement { X = 40, Y = 40, Text = "Produção", FontHeightDots = 30 });

        string zpl = new ZplGenerator().Generate(doc);
        Assert.Contains("^CI28", zpl);
        Assert.Contains("^FDProdução^FS", zpl);

        // Default Utf8 is omitted from .lfl JSON to keep existing fixtures byte-identical.
        string json = LabelDocumentJson.Serialize(doc);
        Assert.DoesNotContain("TextEncoding", json);

        // Legacy850 is persisted and round-trips through .lfl JSON.
        doc.TextEncoding = TextEncodingMode.Legacy850;
        string legacyJson = LabelDocumentJson.Serialize(doc);
        Assert.Contains("TextEncoding", legacyJson);
        LabelDocument reloaded = LabelDocumentJson.Deserialize(legacyJson);
        Assert.Equal(TextEncodingMode.Legacy850, reloaded.TextEncoding);
    }

    [Fact]
    public void UnencodableCp850CharacterProducesErrorFindingAndIsNotSilentlyReplaced()
    {
        var doc = new LabelDocument
        {
            WidthMm = 100,
            HeightMm = 60,
            Dpmm = 8,
            TextEncoding = TextEncodingMode.Legacy850,
        };
        var text = new TextElement
        {
            Name = "Price",
            X = 40,
            Y = 40,
            Text = "€ 12,50 “promo”",
            FontHeightDots = 30,
        };
        doc.Elements.Add(text);

        var findings = LabelChecks.Run(doc);
        LabelFinding finding = Assert.Single(findings, f => f.Code == FindingCodes.EncodingUnencodable);
        Assert.Equal(FindingSeverity.Error, finding.Severity);
        Assert.Equal([text.Id], finding.ElementIds);
        Assert.Contains("U+20AC", finding.Message);
        Assert.Contains("Price", finding.Message);

        // Character is not silently replaced with '?'.
        string zpl = new ZplGenerator().Generate(doc);
        Assert.DoesNotContain("?", zpl);
    }

    [Fact]
    public void OldFirmwareProfileProducesNoCi28WarningOnceDocumentUsesLegacy850()
    {
        var doc = new LabelDocument
        {
            WidthMm = 100,
            HeightMm = 60,
            Dpmm = 8,
            TextEncoding = TextEncodingMode.Legacy850,
        };
        doc.Elements.Add(new TextElement { X = 40, Y = 40, Text = "Validade: 12/2027", FontHeightDots = 30 });

        var oldPrinter = new PrinterProfile("old", "Old GK420d", 203, 8, 104, Firmware: "V56.11.4");
        var findings = LabelChecks.Run(doc, new LabelCheckOptions(PrinterProfile: oldPrinter));

        Assert.DoesNotContain(findings, f => f.Code == FindingCodes.PrinterFirmware);
        Assert.DoesNotContain(findings, f => f.Code == FindingCodes.EncodingUnencodable);
    }
}
