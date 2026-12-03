using LabelForge.Core.Checks;
using LabelForge.Core.Model;
using LabelForge.Core.Zpl;

namespace LabelForge.Tests;

public sealed class BarcodeDecodeCheckTests
{
    [Fact]
    public void CleanBarcodesAnd2DCodes_DecodeToExpectedPayloads()
    {
        var doc = new LabelDocument { WidthMm = 140, HeightMm = 140, Dpmm = 8 };

        var code128 = new BarcodeElement
        {
            Name = "Code128",
            X = 60, Y = 40,
            Symbology = BarcodeSymbology.Code128,
            Data = "LF-2026-001",
            HeightDots = 70, ModuleWidthDots = 2,
            PrintInterpretationLine = false,
        };
        var ean13 = new BarcodeElement
        {
            Name = "EAN13",
            X = 60, Y = 160,
            Symbology = BarcodeSymbology.Ean13,
            Data = "789123456789", // 12 digits; printer computes check digit 5 -> 7891234567895
            HeightDots = 70, ModuleWidthDots = 2,
            PrintInterpretationLine = false,
        };
        var gs128 = new BarcodeElement
        {
            Name = "GS1-128",
            X = 60, Y = 290,
            Symbology = BarcodeSymbology.Code128,
            Data = Gs1Payload.Build([new Gs1Field("01", "07891234567895"), new Gs1Field("10", "LOT42"), new Gs1Field("21", "99")]),
            HeightDots = 70, ModuleWidthDots = 2,
            PrintInterpretationLine = false,
        };
        var qr = new QrCodeElement
        {
            Name = "DigitalLinkQR",
            X = 60, Y = 430,
            Magnification = 4,
            Data = Gs1DigitalLink.Build([new Gs1Field("01", "09506000134352"), new Gs1Field("10", "LOT42")]),
        };
        var dm = new DataMatrixElement
        {
            Name = "PlainDM",
            X = 360, Y = 430,
            ModuleSizeDots = 4,
            Data = "DM-OK-42",
        };
        var gs1Dm = new DataMatrixElement
        {
            Name = "GS1DM",
            X = 540, Y = 430,
            ModuleSizeDots = 4,
            IsGs1 = true,
            Data = Gs1Payload.BuildDataMatrix([new Gs1Field("01", "07891234567895"), new Gs1Field("17", "261231")]),
        };
        var pdf417 = new Pdf417Element
        {
            Name = "PDF417",
            X = 60, Y = 680,
            ModuleWidthDots = 2,
            RowHeightDots = 8,
            DataColumns = 4,
            SecurityLevel = 2,
            Data = "PDF417-DATA-99",
        };

        doc.Elements.Add(code128);
        doc.Elements.Add(ean13);
        doc.Elements.Add(gs128);
        doc.Elements.Add(qr);
        doc.Elements.Add(dm);
        doc.Elements.Add(gs1Dm);
        doc.Elements.Add(pdf417);

        BarcodeDecodeReport report = BarcodeDecodeCheck.Run(doc);

        Assert.Equal(7, report.Items.Count);
        foreach (BarcodeDecodeItem item in report.Items)
        {
            Assert.True(item.Succeeded, $"Expected '{item.ElementName}' ({item.Symbology}) to decode, got: {item.Message}");
            Assert.True(item.PayloadMatches, $"Expected '{item.ElementName}' payload match, got: {item.Message}");
        }

        Assert.Empty(report.Findings);
        Assert.Equal("7891234567895", report.Items.Single(i => i.ElementId == ean13.Id).DecodedPayload);
        Assert.Equal("https://id.gs1.org/01/09506000134352/10/LOT42", report.Items.Single(i => i.ElementId == qr.Id).DecodedPayload);
    }

    [Fact]
    public void OverlappedBarcode_FailsDecodeAndProducesPreflightWarning()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        var barcode = new BarcodeElement
        {
            Name = "Covered",
            X = 80, Y = 80,
            Symbology = BarcodeSymbology.Code128,
            Data = "OVERLAP-TEST",
            HeightDots = 80, ModuleWidthDots = 2,
            PrintInterpretationLine = false,
            ZOrder = 0,
        };
        // Solid black box painted right across the barcode bars.
        var cover = new BoxElement
        {
            X = 70, Y = 75,
            WidthDots = 360, HeightDots = 90,
            ThicknessDots = 90,
            ZOrder = 1,
        };
        doc.Elements.Add(barcode);
        doc.Elements.Add(cover);

        BarcodeDecodeReport report = BarcodeDecodeCheck.Run(doc);

        BarcodeDecodeItem item = Assert.Single(report.Items);
        Assert.False(item.Succeeded);
        Assert.Contains(report.Findings, f =>
            f.Code == FindingCodes.BarcodeDecodeFailed &&
            f.Severity == FindingSeverity.Warning &&
            f.ElementIds.Contains(barcode.Id));
    }

    [Fact]
    public void ClippedBarcode_FailsDecodeAndProducesPreflightWarning()
    {
        var doc = new LabelDocument { WidthMm = 60, HeightMm = 40, Dpmm = 8 }; // 480 x 320 dots
        var barcode = new BarcodeElement
        {
            Name = "Clipped",
            X = 360, Y = 80, // Runs well past 480 dots right edge
            Symbology = BarcodeSymbology.Code128,
            Data = "CLIPPED-LONG-PAYLOAD",
            HeightDots = 80, ModuleWidthDots = 2,
            PrintInterpretationLine = false,
        };
        doc.Elements.Add(barcode);

        BarcodeDecodeReport report = BarcodeDecodeCheck.Run(doc);

        BarcodeDecodeItem item = Assert.Single(report.Items);
        Assert.False(item.Succeeded);
        Assert.Contains(report.Findings, f =>
            f.Code == FindingCodes.BarcodeDecodeFailed &&
            f.ElementIds.Contains(barcode.Id));
    }
}
