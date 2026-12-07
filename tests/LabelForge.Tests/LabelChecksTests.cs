using System.Linq;
using LabelForge.Core.Checks;
using LabelForge.Core.Fields;
using LabelForge.Core.Model;
using LabelForge.Core.Printers;
using Xunit;

namespace LabelForge.Tests;

public class LabelChecksTests
{
    [Fact]
    public void CleanLabelProducesNoFindings()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        doc.Elements.Add(new TextElement { X = 40, Y = 40, Text = "NORTHWIND", FontHeightDots = 32 });

        IReadOnlyList<LabelFinding> findings = LabelChecks.Run(doc);

        Assert.Empty(findings);
        Assert.Equal(string.Empty, LabelChecks.FormatValidationSummary(findings));
    }

    [Fact]
    public void DetectsInvalidBarcodeDataAsError()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        var barcode = new BarcodeElement
        {
            Name = "SKU",
            X = 60,
            Y = 60,
            Symbology = BarcodeSymbology.Ean13,
            Data = "ABC",
            HeightDots = 80,
        };
        doc.Elements.Add(barcode);

        IReadOnlyList<LabelFinding> findings = LabelChecks.Run(doc);
        LabelFinding finding = Assert.Single(findings, f => f.Code == FindingCodes.BarcodeData);

        Assert.Equal(FindingSeverity.Error, finding.Severity);
        Assert.Equal([barcode.Id], finding.ElementIds);
        Assert.StartsWith("Barcode 'SKU':", finding.Message);
    }

    [Fact]
    public void DetectsGs1StructureProblems()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        var barcode = new BarcodeElement
        {
            Name = "Pallet",
            X = 80,
            Y = 80,
            Symbology = BarcodeSymbology.Code128,
            // Fixed-length AI (01) GTIN requires 14 digits; 5 digits triggers a GS1 structure problem.
            Data = ">;>80112345",
            HeightDots = 80,
        };
        doc.Elements.Add(barcode);

        IReadOnlyList<LabelFinding> findings = LabelChecks.Run(doc);
        Assert.Contains(findings, f => f.Code == FindingCodes.Gs1Structure && f.ElementIds.Contains(barcode.Id));
    }

    [Fact]
    public void DetectsQuietZoneCrowdingAndOffLabel()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        var qr = new QrCodeElement { Name = "Link", X = 2, Y = 2, Magnification = 4, Data = "https://example.com" };
        var intruder = new BoxElement { Name = "Blocker", X = 8, Y = 8, WidthDots = 40, HeightDots = 40, ThicknessDots = 4 };
        doc.Elements.Add(qr);
        doc.Elements.Add(intruder);

        IReadOnlyList<LabelFinding> findings = LabelChecks.Run(doc);

        LabelFinding crowded = Assert.Single(findings, f => f.Code == FindingCodes.QuietZoneCrowded);
        Assert.Contains(qr.Id, crowded.ElementIds);
        Assert.Contains(intruder.Id, crowded.ElementIds);

        LabelFinding offLabel = Assert.Single(findings, f => f.Code == FindingCodes.QuietZoneOffLabel);
        Assert.Equal([qr.Id], offLabel.ElementIds);
    }

    [Fact]
    public void DetectsUnknownTemplateFieldWithSuggestion()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        var text = new TextElement { X = 40, Y = 40, Text = "##PRODUC_NAME##", FontHeightDots = 30 };
        doc.Elements.Add(text);

        var catalog = new FieldCatalog("ERP", [new FieldDefinition("PRODUCT_NAME")]);
        IReadOnlyList<LabelFinding> findings = LabelChecks.Run(doc, new LabelCheckOptions(FieldCatalog: catalog));

        LabelFinding finding = Assert.Single(findings, f => f.Code == FindingCodes.FieldUnknown);
        Assert.Equal(FindingSeverity.Warning, finding.Severity);
        Assert.Equal([text.Id], finding.ElementIds);
        Assert.Contains("PRODUCT_NAME", finding.Message);
    }

    [Fact]
    public void DetectsOffLabelClippedSuppressedAndEdgeProximity()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        var outside = new TextElement { Name = "Outside", X = 900, Y = 40, Text = "Out", FontHeightDots = 24 };
        var clipped = new BoxElement { Name = "Clipped", X = 750, Y = 40, WidthDots = 100, HeightDots = 40, ThicknessDots = 2 };
        var suppressed = new TextElement { Name = "Draft", X = 40, Y = 40, Text = "NoPrint", FontHeightDots = 24, DoNotPrint = true };
        var edge = new TextElement { Name = "TooClose", X = 2, Y = 40, Text = "Edge", FontHeightDots = 24 };
        doc.Elements.Add(outside);
        doc.Elements.Add(clipped);
        doc.Elements.Add(suppressed);
        doc.Elements.Add(edge);

        IReadOnlyList<LabelFinding> findings = LabelChecks.Run(doc);

        Assert.Contains(findings, f => f.Code == FindingCodes.PlacementOffLabel && f.ElementIds.Contains(outside.Id));
        Assert.Contains(findings, f => f.Code == FindingCodes.PlacementClipped && f.ElementIds.Contains(clipped.Id));
        Assert.Contains(findings, f => f.Code == FindingCodes.PlacementSuppressed && f.Severity == FindingSeverity.Info && f.ElementIds.Contains(suppressed.Id));
        Assert.Contains(findings, f => f.Code == FindingCodes.PlacementEdge && f.Severity == FindingSeverity.Info && f.ElementIds.Contains(edge.Id));
    }

    [Fact]
    public void DetectsSmallTextAdvisoryCheck()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        var tiny = new TextElement { Name = "FinePrint", X = 40, Y = 40, Text = "tiny", FontHeightDots = 10 }; // 1.25 mm at 8 dpmm
        doc.Elements.Add(tiny);

        IReadOnlyList<LabelFinding> findings = LabelChecks.Run(doc);

        LabelFinding finding = Assert.Single(findings, f => f.Code == FindingCodes.TextSmall);
        Assert.Equal(FindingSeverity.Info, finding.Severity);
        Assert.Equal([tiny.Id], finding.ElementIds);

        IReadOnlyList<LabelFinding> withoutAdvisory = LabelChecks.Run(
            doc, new LabelCheckOptions(IncludeAdvisoryChecks: false));
        Assert.DoesNotContain(withoutAdvisory, f => f.Code == FindingCodes.TextSmall);
    }

    [Fact]
    public void DetectsPrinterDensityAndHeadWidthMismatches()
    {
        var doc = new LabelDocument { WidthMm = 120, HeightMm = 60, Dpmm = 12 };
        var printer = new PrinterProfile("zd421-203", "Zebra ZD421", 203, 8, 104);

        IReadOnlyList<LabelFinding> findings = LabelChecks.Run(doc, new LabelCheckOptions(PrinterProfile: printer));

        Assert.Contains(findings, f => f.Code == FindingCodes.PrinterDensity);
        Assert.Contains(findings, f => f.Code == FindingCodes.PrinterHeadWidth);
    }

    [Fact]
    public void DetectsMisplacedModifierOutsideMarker_AndUnclosedDelimiters()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        var misplaced = new TextElement
        {
            Name = "Ship date",
            X = 40,
            Y = 40,
            Text = "##SHIP_DATE##@dd/MM/yyyy##",
            FontHeightDots = 30,
        };
        var unclosed = new TextElement
        {
            Name = "Lot",
            X = 40,
            Y = 100,
            Text = "##LOTE",
            FontHeightDots = 30,
        };
        var validModifier = new TextElement
        {
            Name = "Valid date",
            X = 40,
            Y = 160,
            Text = "##SHIP_DATE@dd/MM/yyyy##",
            FontHeightDots = 30,
        };
        var literalEmail = new TextElement
        {
            Name = "Contact",
            X = 40,
            Y = 220,
            Text = "##USER##@company.com",
            FontHeightDots = 30,
        };
        doc.Elements.Add(misplaced);
        doc.Elements.Add(unclosed);
        doc.Elements.Add(validModifier);
        doc.Elements.Add(literalEmail);

        IReadOnlyList<LabelFinding> findings = LabelChecks.Run(doc);
        LabelFinding[] markerFindings = findings.Where(f => f.Code == FindingCodes.MarkerMalformed).ToArray();

        Assert.Equal(2, markerFindings.Length);

        LabelFinding misplacedFinding = Assert.Single(markerFindings, f => f.ElementIds.Contains(misplaced.Id));
        Assert.Equal(FindingSeverity.Warning, misplacedFinding.Severity);
        Assert.Contains("##SHIP_DATE@dd/MM/yyyy##", misplacedFinding.Message);

        LabelFinding unclosedFinding = Assert.Single(markerFindings, f => f.ElementIds.Contains(unclosed.Id));
        Assert.Equal(FindingSeverity.Warning, unclosedFinding.Severity);
        Assert.Contains("unmatched marker delimiter", unclosedFinding.Message);

        Assert.Contains("##SHIP_DATE@dd/MM/yyyy##", LabelChecks.FormatValidationSummary(findings));
    }
}
