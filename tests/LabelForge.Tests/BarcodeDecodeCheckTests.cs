using LabelForge.Core.Checks;
using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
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

    [Theory]
    [InlineData(12)]
    [InlineData(24)]
    public void MixedSymbologiesAndRotated2D_DecodeCleanlyAtHighDpi(int dpmm)
    {
        var doc = new LabelDocument { WidthMm = 140, HeightMm = 140, Dpmm = dpmm };
        int mod = Math.Max(2, dpmm / 4);
        int dmMod = Math.Max(4, dpmm / 2);
        int qrMag = dpmm >= 24 ? 8 : 5;

        var code128 = new BarcodeElement
        {
            Name = "Code128",
            X = 8 * dpmm, Y = 6 * dpmm,
            Symbology = BarcodeSymbology.Code128,
            Data = "LF-HI-DPI-01",
            HeightDots = 10 * dpmm, ModuleWidthDots = mod,
            PrintInterpretationLine = false,
        };
        var code39 = new BarcodeElement
        {
            Name = "Code39",
            X = 8 * dpmm, Y = 24 * dpmm,
            Symbology = BarcodeSymbology.Code39,
            Data = "ABC-123",
            HeightDots = 10 * dpmm, ModuleWidthDots = mod,
            PrintInterpretationLine = false,
        };
        var ean13 = new BarcodeElement
        {
            Name = "EAN13",
            X = 8 * dpmm, Y = 42 * dpmm,
            Symbology = BarcodeSymbology.Ean13,
            Data = "789123456789",
            HeightDots = 10 * dpmm, ModuleWidthDots = mod,
            PrintInterpretationLine = false,
        };
        var gs128 = new BarcodeElement
        {
            Name = "GS1-128",
            X = 8 * dpmm, Y = 60 * dpmm,
            Symbology = BarcodeSymbology.Code128,
            Data = Gs1Payload.Build([new Gs1Field("01", "07891234567895"), new Gs1Field("10", "LOT42")]),
            HeightDots = 10 * dpmm, ModuleWidthDots = mod,
            PrintInterpretationLine = false,
        };
        var qr = new QrCodeElement
        {
            Name = "QR",
            X = 8 * dpmm, Y = 82 * dpmm,
            Magnification = qrMag,
            Data = "https://id.gs1.org/01/09506000134352",
        };
        var gs1Dm = new DataMatrixElement
        {
            Name = "GS1DM90",
            X = 55 * dpmm, Y = 82 * dpmm,
            ModuleSizeDots = dmMod,
            Orientation = Orientation.Rotated90,
            IsGs1 = true,
            Data = Gs1Payload.BuildDataMatrix([new Gs1Field("01", "07891234567895"), new Gs1Field("17", "261231")]),
        };
        var pdf417 = new Pdf417Element
        {
            Name = "PDF417Rot90",
            X = 110 * dpmm, Y = 6 * dpmm,
            ModuleWidthDots = mod,
            RowHeightDots = dpmm,
            DataColumns = 4,
            SecurityLevel = 2,
            Orientation = Orientation.Rotated90,
            Data = "PDF417-ROT-90",
        };

        Element[] expectedOrder = [code128, code39, ean13, gs128, qr, gs1Dm, pdf417];
        foreach (Element el in expectedOrder)
        {
            doc.Elements.Add(el);
        }

        BarcodeDecodeReport report = BarcodeDecodeCheck.Run(doc);

        Assert.Equal(expectedOrder.Select(e => e.Id), report.Items.Select(i => i.ElementId));
        Assert.Empty(report.Findings);
        foreach (BarcodeDecodeItem item in report.Items)
        {
            Assert.True(item.Succeeded, $"Expected '{item.ElementName}' ({item.Symbology}) to decode, got: {item.Message}");
            Assert.True(item.PayloadMatches, $"Expected '{item.ElementName}' payload match, got: {item.Message}");
        }
    }

    [Theory]
    [InlineData(Orientation.Rotated180)]
    [InlineData(Orientation.Rotated270)]
    public void Rotated180And270Symbols_DecodeCleanly(Orientation orientation)
    {
        var doc = new LabelDocument { WidthMm = 140, HeightMm = 140, Dpmm = 8 };
        doc.Elements.Add(new BarcodeElement
        {
            Name = "C128",
            X = 80, Y = 60,
            Symbology = BarcodeSymbology.Code128,
            Data = "ROT-TEST-1",
            HeightDots = 70, ModuleWidthDots = 2,
            PrintInterpretationLine = false,
            Orientation = orientation,
        });
        doc.Elements.Add(new DataMatrixElement
        {
            Name = "DM",
            X = 320, Y = 420,
            ModuleSizeDots = 5,
            Data = "DM-ROT-99",
            Orientation = orientation,
        });
        doc.Elements.Add(new Pdf417Element
        {
            Name = "PDF417",
            X = 620, Y = 60,
            ModuleWidthDots = 2,
            RowHeightDots = 8,
            DataColumns = 4,
            SecurityLevel = 2,
            Data = "PDF-ROT-77",
            Orientation = orientation,
        });

        BarcodeDecodeReport report = BarcodeDecodeCheck.Run(doc);

        Assert.Equal(3, report.Items.Count);
        Assert.Empty(report.Findings);
        Assert.All(report.Items, item =>
        {
            Assert.True(item.Succeeded, item.Message);
            Assert.True(item.PayloadMatches, item.Message);
        });
    }

    [Fact]
    public void Run_FallsBackToPng_WhenRendererDoesNotReturnPixels()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        doc.Elements.Add(new BarcodeElement
        {
            Name = "Code128",
            X = 60, Y = 60,
            Symbology = BarcodeSymbology.Code128,
            Data = "PNG-FALLBACK",
            HeightDots = 70, ModuleWidthDots = 2,
            PrintInterpretationLine = false,
        });

        var pngOnly = new PngOnlyRenderer();
        BarcodeDecodeReport report = BarcodeDecodeCheck.Run(doc, pngOnly);

        Assert.Equal(RenderOutput.Pixels, pngOnly.RequestedOutput);
        BarcodeDecodeItem item = Assert.Single(report.Items);
        Assert.True(item.Succeeded, item.Message);
        Assert.True(item.PayloadMatches, item.Message);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void Run_ReportsFailure_WhenPixelRenderReturnsEmptyBuffer()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        var barcode = new BarcodeElement
        {
            Name = "Broken",
            X = 60, Y = 60,
            Symbology = BarcodeSymbology.Code128,
            Data = "NO-RENDER",
            HeightDots = 70, ModuleWidthDots = 2,
        };
        doc.Elements.Add(barcode);

        BarcodeDecodeReport report = BarcodeDecodeCheck.Run(doc, new EmptyPixelRenderer());

        BarcodeDecodeItem item = Assert.Single(report.Items);
        Assert.False(item.Succeeded);
        Assert.Contains(report.Findings, f =>
            f.Code == FindingCodes.BarcodeDecodeFailed &&
            f.ElementIds.Contains(barcode.Id));
    }

    private sealed class PngOnlyRenderer : IZplRenderer
    {
        private readonly BinaryKitsRenderer _inner = new();
        public RenderOutput? RequestedOutput { get; private set; }

        public RenderResult Render(
            string zpl, double widthMm, double heightMm, int dpmm,
            int labelIndex = 0, RenderOutput output = RenderOutput.Png)
        {
            RequestedOutput = output;
            return _inner.Render(zpl, widthMm, heightMm, dpmm, labelIndex, RenderOutput.Png);
        }
    }

    private sealed class EmptyPixelRenderer : IZplRenderer
    {
        public RenderResult Render(
            string zpl, double widthMm, double heightMm, int dpmm,
            int labelIndex = 0, RenderOutput output = RenderOutput.Png) =>
            new([], 800, 480, [], ["Failed"], 1, [], 0, 0, 0);
    }
}
