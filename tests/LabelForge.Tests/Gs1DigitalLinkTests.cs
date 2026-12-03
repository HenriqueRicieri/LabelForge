using LabelForge.Core.Checks;
using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using LabelForge.Core.Zpl;
using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace LabelForge.Tests;

public sealed class Gs1DigitalLinkTests
{
    [Fact]
    public void Build_MatchesCanonicalGs1DigitalLinkOrder()
    {
        // Pass qualifiers out of order and attributes mixed in; builder enforces canonical path order (01 -> 22 -> 10 -> 21) and query string for attributes.
        string uri = Gs1DigitalLink.Build(
        [
            new Gs1Field("17", "261231"),
            new Gs1Field("21", "SER99"),
            new Gs1Field("01", "09506000134352"),
            new Gs1Field("10", "LOT42"),
            new Gs1Field("3102", "001234"),
        ]);

        Assert.Equal("https://id.gs1.org/01/09506000134352/10/LOT42/21/SER99?17=261231&3102=001234", uri);
    }

    [Fact]
    public void Build_HonorsCustomDomainAndPreservesTemplateMarkers()
    {
        string uri = Gs1DigitalLink.Build(
            [
                new Gs1Field("01", "##GTIN##"),
                new Gs1Field("10", "##LOTE##"),
                new Gs1Field("17", "##VALIDADE##"),
            ],
            "example.com/dl");

        Assert.Equal("https://example.com/dl/01/##GTIN##/10/##LOTE##?17=##VALIDADE##", uri);

        Assert.True(Gs1DigitalLink.TryParse(uri, out Gs1DigitalLinkReading? reading));
        Assert.NotNull(reading);
        Assert.Equal("https://example.com/dl", reading.BaseUrl);
        Assert.Equal(["01", "10", "17"], reading.Fields.Select(f => f.Code));
        Assert.Empty(reading.Problems);
    }

    [Fact]
    public void TryParse_ReportsBadGtinCheckDigit()
    {
        // 09506000134352 is valid (check digit 2); 09506000134359 is wrong.
        Assert.True(Gs1DigitalLink.TryParse(
            "https://id.gs1.org/01/09506000134359/10/ABC",
            out Gs1DigitalLinkReading? reading));
        Assert.NotNull(reading);
        Assert.Contains(reading.Problems, p => p.Contains("check digit", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TryParse_ReportsWrongQualifierOrderAndMisplacedAttributes()
    {
        Assert.True(Gs1DigitalLink.TryParse(
            "https://id.gs1.org/01/09506000134352/21/SER1/10/LOT1/17/261231",
            out Gs1DigitalLinkReading? reading));
        Assert.NotNull(reading);
        Assert.Contains(reading.Problems, p => p.Contains("qualifier order", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(reading.Problems, p => p.Contains("query string", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TryParse_RejectsOrdinaryUrls()
    {
        Assert.False(Gs1DigitalLink.TryParse("https://github.com/HenriqueRicieri/LabelForge", out _));
        Assert.False(Gs1DigitalLink.TryParse("PLAIN-QR-TEXT", out _));
    }

    [Fact]
    public void LabelChecks_FlagsBadGtinCheckDigitOnDigitalLinkQr()
    {
        var doc = new LabelDocument { WidthMm = 80, HeightMm = 50, Dpmm = 8 };
        var qr = new QrCodeElement
        {
            X = 40,
            Y = 40,
            Magnification = 4,
            Data = "https://id.gs1.org/01/09506000134359/10/LOT1",
        };
        doc.Elements.Add(qr);

        IReadOnlyList<LabelFinding> findings = LabelChecks.Run(doc);
        Assert.Contains(findings, f =>
            f.Code == FindingCodes.Gs1Structure &&
            f.ElementIds.Contains(qr.Id) &&
            f.Message.Contains("check digit", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void RenderedDigitalLinkQr_DecodesToExactExpectedUri()
    {
        string expected = Gs1DigitalLink.Build(
        [
            new Gs1Field("01", "09506000134352"),
            new Gs1Field("10", "LOT42"),
            new Gs1Field("21", "SER99"),
            new Gs1Field("17", "261231"),
        ]);

        var doc = new LabelDocument { WidthMm = 80, HeightMm = 80, Dpmm = 8 };
        doc.Elements.Add(new QrCodeElement
        {
            X = 60,
            Y = 60,
            Magnification = 5,
            ErrorCorrection = QrErrorCorrection.Medium,
            Data = expected,
        });

        string zpl = new ZplGenerator().Generate(doc);
        RenderResult rendered = new BinaryKitsRenderer().Render(zpl, 80, 80, 8);
        Assert.Empty(rendered.Errors);

        using SKBitmap? bitmap = SKBitmap.Decode(rendered.Png);
        Assert.NotNull(bitmap);

        byte[] rgb = new byte[bitmap.Width * bitmap.Height * 3];
        int idx = 0;
        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                SKColor c = bitmap.GetPixel(x, y);
                rgb[idx++] = c.Red;
                rgb[idx++] = c.Green;
                rgb[idx++] = c.Blue;
            }
        }

        var luminance = new RGBLuminanceSource(rgb, bitmap.Width, bitmap.Height);
        var binarizer = new HybridBinarizer(luminance);
        var reader = new MultiFormatReader();
        Result? decoded = reader.decode(new BinaryBitmap(binarizer));

        Assert.NotNull(decoded);
        Assert.Equal(BarcodeFormat.QR_CODE, decoded.BarcodeFormat);
        Assert.Equal(expected, decoded.Text);
    }
}
