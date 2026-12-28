using System.Text;
using BinaryKits.Zpl.Label;
using BinaryKits.Zpl.Label.Helpers;
using BinaryKits.Zpl.Label.ImageConverters;
using BinaryKits.Zpl.Viewer;
using BinaryKits.Zpl.Viewer.ElementDrawers;
using BinaryKits.Zpl.Viewer.Helpers;
using BinaryKits.Zpl.Viewer.Models;
using LabelForge.Core.Checks;
using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using LabelForge.Core.Zpl;
using SkiaSharp;

namespace LabelForge.Tests;

public sealed class ZplEngineOptimizationTests
{
    [Fact]
    public void Large600DpiGfa_RendersExactBlackCountAndMatchesPngPixels()
    {
        const int width = 2000;
        const int height = 2000;
        const int bytesPerRow = width / 8; // 250 bytes = 500 hex nibbles
        const int totalBytes = bytesPerRow * height; // 500,000 bytes
        const int blackRows = 200;

        // First 200 rows: 100 nibbles of F (400 black dots) followed by white fill ','.
        // Remaining 1800 rows: blank ',' repeated with ':'.
        var sb = new StringBuilder(4096);
        sb.Append("^XA^FO0,0^GFA,")
            .Append(totalBytes).Append(',')
            .Append(totalBytes).Append(',')
            .Append(bytesPerRow).Append(',');
        sb.Append("kF,");
        sb.Append(':', blackRows - 1);
        sb.Append(',');
        sb.Append(':', height - blackRows - 1);
        sb.Append("^FS^XZ");

        string zpl = sb.ToString();
        double sizeMm = 2000.0 / 24.0;
        var renderer = new BinaryKitsRenderer();

        RenderResult png = renderer.Render(zpl, sizeMm, sizeMm, 24, output: RenderOutput.Png);
        RenderResult raw = renderer.Render(zpl, sizeMm, sizeMm, 24, output: RenderOutput.Pixels);

        Assert.Empty(png.Errors);
        Assert.Empty(raw.Errors);
        Assert.Equal(blackRows * 400, CountBlackPixels(raw));
        AssertPixelsEqual(png, raw);
    }

    [Fact]
    public void AcsUncompress_And_HexToBytes_HandleValidAndMalformedInputs()
    {
        // Row 1: "HF" (2xF) + "G0" (1x0) + "," (fill remaining 5 nibbles with 0) -> FF000000
        // Row 2: ":" -> repeat row 1
        // Row 3: "!" -> fill 8 nibbles with '1' (preserving legacy engine behavior)
        // Row 4: "g0" would exceed 4 bytes, so test combined count on a wider row separately.
        string uncompressed = ZebraACSCompressionHelper.Uncompress("HFG0,:!", bytesPerRow: 4);
        Assert.Equal("FF000000\nFF000000\n11111111\n", uncompressed);

        // Combined repeat counts (g = 20, I = 3 -> 23 nibbles of 'A', then ',' fills to 40 nibbles).
        string combined = ZebraACSCompressionHelper.Uncompress("gIA,", bytesPerRow: 20);
        Assert.Equal(new string('A', 23) + new string('0', 17) + "\n", combined);

        // Clean hex and CR/LF-containing hex (both stackalloc <=256 and pooled >256 paths).
        Assert.Equal(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }, ByteHelper.HexToBytes("DEADBEEF"));
        Assert.Equal(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }, ByteHelper.HexToBytes("DE\r\nAD\nBE\rEF"));

        string longClean = string.Concat(Enumerable.Repeat("A5", 200));
        string longWithNewlines = string.Join("\r\n", Enumerable.Repeat("A55A", 100));
        Assert.Equal(Convert.FromHexString(longClean), ByteHelper.HexToBytes(longClean));
        Assert.Equal(
            Convert.FromHexString(string.Concat(Enumerable.Repeat("A55A", 100))),
            ByteHelper.HexToBytes(longWithNewlines));

        // Malformed ACS inputs.
        Assert.Throws<ArgumentOutOfRangeException>(() => ZebraACSCompressionHelper.Uncompress(":", bytesPerRow: 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => ZebraACSCompressionHelper.Uncompress("KF,", bytesPerRow: 2));
        Assert.Throws<FormatException>(() => ByteHelper.HexToBytes("ABC"));

        // Malformed ^GF degrades cleanly in BinaryKitsRenderer without crashing.
        RenderResult bad = new BinaryKitsRenderer().Render("^XA^FO0,0^GFA,4,4,2,:^FS^XZ", 20, 20, 8);
        Assert.NotEmpty(bad.Errors);

        RenderResult badOverflow = new BinaryKitsRenderer().Render("^XA^FO0,0^GFA,4,4,2,KF,^FS^XZ", 20, 20, 8);
        Assert.NotEmpty(badOverflow.Errors);

        RenderResult badOddHex = new BinaryKitsRenderer().Render("^XA^FO0,0^GFA,4,4,2,ABC^FS^XZ", 20, 20, 8);
        Assert.NotEmpty(badOddHex.Errors);
    }

    [Fact]
    public void DownloadAndRecallGraphics_RepeatedMagnifiedRedefinedAndEdgeCases()
    {
        // 400x400 graphic: 50 bytes/row (100 nibbles), 400 rows, top 10 rows black (50 bytes of FF), rest white.
        string dg400 = "~DGSTAMP,20000,50," + new string('F', 100) + new string(':', 9) + "," + new string(':', 389);

        var recalls1x = new StringBuilder(dg400).Append("\n^XA");
        for (int i = 0; i < 10; i++)
        {
            recalls1x.Append("^FO").Append((i % 2) * 400).Append(',').Append((i / 2) * 20).Append("^XGSTAMP,1,1^FS");
        }

        recalls1x.Append("^XZ");
        var renderer = new BinaryKitsRenderer();
        RenderResult res1x = renderer.Render(recalls1x.ToString(), 100, 100, 8, output: RenderOutput.Pixels);
        Assert.Empty(res1x.Errors);
        Assert.True(CountBlackPixels(res1x) > 0);

        // 5x magnified recall at 3,3 of a 400x400 graphic -> 1200x1200 each.
        var recalls3x = new StringBuilder(dg400).Append("\n^XA");
        for (int i = 0; i < 5; i++)
        {
            recalls3x.Append("^FO0,0^XGSTAMP,3,3^FS");
        }

        recalls3x.Append("^XZ");
        RenderResult res3x = renderer.Render(recalls3x.ToString(), 160, 160, 8, output: RenderOutput.Pixels);
        Assert.Empty(res3x.Errors);
        Assert.Equal(400 * 3 * 10 * 3, CountBlackPixels(res3x));

        // Redefined ~DG across labels at 1,1 and 3,3.
        const string redefinedAcross =
            "~DGLOGO,8,1,FFFFFFFFFFFFFFFF\n"
            + "^XA^FO0,0^XGLOGO,1,1^FS^FO40,0^XGLOGO,3,3^FS^XZ\n"
            + "~DGLOGO,8,1,0000000000000000\n"
            + "^XA^FO0,0^XGLOGO,1,1^FS^FO40,0^XGLOGO,3,3^FS^XZ";
        RenderResult label0 = renderer.Render(redefinedAcross, 20, 20, 8, labelIndex: 0, output: RenderOutput.Pixels);
        RenderResult label1 = renderer.Render(redefinedAcross, 20, 20, 8, labelIndex: 1, output: RenderOutput.Pixels);
        Assert.Empty(label0.Errors);
        Assert.Empty(label1.Errors);
        Assert.Equal(64 + 576, CountBlackPixels(label0));
        Assert.Equal(0, CountBlackPixels(label1));

        // Redefined ~DG within a single label.
        const string redefinedWithin =
            "~DGLOGO,8,1,FFFFFFFFFFFFFFFF\n"
            + "^XA^FO0,0^XGLOGO,1,1^FS"
            + "~DGLOGO,8,1,0000000000000000"
            + "^FO40,0^XGLOGO,2,2^FS^XZ";
        RenderResult within = renderer.Render(redefinedWithin, 20, 20, 8, output: RenderOutput.Pixels);
        Assert.Empty(within.Errors);
        Assert.Equal(64, CountBlackPixels(within));

        // ^XG before a later ~DG does not borrow the later download.
        const string recalledBeforeDownload =
            "^XA^FO0,0^XGLATE,1,1^FS^XZ\n"
            + "~DGLATE,8,1,FFFFFFFFFFFFFFFF\n"
            + "^XA^FO0,0^XGLATE,1,1^FS^XZ";
        RenderResult early = renderer.Render(recalledBeforeDownload, 20, 20, 8, labelIndex: 0, output: RenderOutput.Pixels);
        RenderResult late = renderer.Render(recalledBeforeDownload, 20, 20, 8, labelIndex: 1, output: RenderOutput.Pixels);
        Assert.Equal(0, CountBlackPixels(early));
        Assert.Equal(64, CountBlackPixels(late));

        // ^FT with magnified ^XG places bottom edge at the origin.
        const string ftMagnified = "~DGBOX,8,1,FFFFFFFFFFFFFFFF\n^XA^FT10,40^XGBOX,2,3^FS^XZ";
        RenderResult ftRes = renderer.Render(ftMagnified, 20, 20, 8, output: RenderOutput.Pixels);
        Assert.Empty(ftRes.Errors);
        Assert.Equal(384, CountBlackPixels(ftRes));
        Assert.Equal(255, ftRes.Pixels![15 * ftRes.Stride + 10 * 4]);
        Assert.Equal(0, ftRes.Pixels[16 * ftRes.Stride + 10 * 4]);
        Assert.Equal(0, ftRes.Pixels[39 * ftRes.Stride + 25 * 4]);
        Assert.Equal(255, ftRes.Pixels[40 * ftRes.Stride + 25 * 4]);

        // Oversized magnification (> 64M pixels) emits warning cleanly.
        const string oversized = "~DGHUGE,1000000,125,00\n^XA^FO0,0^XGHUGE,10,10^FS^XZ";
        RenderResult oversizedRes = renderer.Render(oversized, 20, 20, 8, output: RenderOutput.Pixels);
        Assert.Contains(oversizedRes.Errors, e => e.Contains("too large", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SkiaSharpImageConverter_And_ImageMove_HandleOddWidthsAndMissingObjects()
    {
        // Odd width (11x3) opaque PNG.
        using (var opaque = new SKBitmap(new SKImageInfo(11, 3, SKColorType.Bgra8888, SKAlphaType.Opaque)))
        {
            opaque.Erase(SKColors.White);
            opaque.SetPixel(0, 0, SKColors.Black);
            opaque.SetPixel(10, 0, SKColors.Black);
            opaque.SetPixel(5, 2, SKColors.Black);
            using SKImage img = SKImage.FromBitmap(opaque);
            using SKData png = img.Encode(SKEncodedImageFormat.Png, 100);

            ImageResult res = new SkiaSharpImageConverter().ConvertImage(png.ToArray());
            Assert.Equal(2, res.BytesPerRow);
            Assert.Equal(6, res.BinaryByteCount);
            Assert.Equal(new byte[] { 0x80, 0x20, 0x00, 0x00, 0x04, 0x00 }, res.RawData);
        }

        // Odd width (9x2) transparent PNG with non-opaque black pixel.
        using (var trans = new SKBitmap(new SKImageInfo(9, 2, SKColorType.Bgra8888, SKAlphaType.Unpremul)))
        {
            trans.Erase(new SKColor(255, 255, 255, 0));
            trans.SetPixel(8, 1, new SKColor(0, 0, 0, 255));
            using SKImage img = SKImage.FromBitmap(trans);
            using SKData png = img.Encode(SKEncodedImageFormat.Png, 100);

            ImageResult res = new SkiaSharpImageConverter().ConvertImage(png.ToArray());
            Assert.Equal(2, res.BytesPerRow);
            Assert.Equal(4, res.BinaryByteCount);
            Assert.Equal(new byte[] { 0xFF, 0x80, 0xFF, 0x80 }, res.RawData);
        }

        // ^IM with missing and present object.
        var storage = new PrinterStorage();
        var analyzer = new ZplAnalyzer(storage);
        var drawer = new ZplElementDrawer(storage, BinaryKitsRenderer.CreateDefaultOptions());

        AnalyzeInfo missingInfo = analyzer.Analyze("^XA^FO10,10^IMR:OBJ.GRF^FS^XZ");
        byte[] missingPng = drawer.Draw(missingInfo.LabelInfos[0].ZplElements, 20, 20, 8);
        Assert.NotEmpty(missingPng);

        byte[] solidPng = new SkiaSharpImageConverter().ConvertImage(Enumerable.Repeat((byte)0xFF, 8).ToArray(), 1);
        storage.AddFile('R', "OBJ.GRF", solidPng);
        AnalyzeInfo presentInfo = analyzer.Analyze("^XA^FO10,10^IMR:OBJ.GRF^FS^XZ");
        byte[] presentPng = drawer.Draw(presentInfo.LabelInfos[0].ZplElements, 20, 20, 8);
        using SKBitmap presentBmp = SKBitmap.Decode(presentPng);
        Assert.Equal(64, CountBlackPixels(presentBmp));
    }

    [Fact]
    public void ReverseFields_MatchBetweenDrawSurfaceAndDrawMulti_AndPdfOutputIsValid()
    {
        var sb = new StringBuilder();
        sb.Append("^XA^FO20,20^GB1800,1200,600,B^FS");
        for (int i = 0; i < 20; i++)
        {
            sb.Append("^FO40,").Append(40 + i * 50).Append("^FR^A0N,40,40^FDREV ").Append(i).Append("^FS");
        }

        sb.Append("^XZ");
        string manyReversed = sb.ToString();
        var renderer = new BinaryKitsRenderer();

        RenderResult pngMany = renderer.Render(manyReversed, 80, 60, 24, output: RenderOutput.Png);
        RenderResult rawMany = renderer.Render(manyReversed, 80, 60, 24, output: RenderOutput.Pixels);
        Assert.Empty(pngMany.Errors);
        Assert.Empty(rawMany.Errors);
        AssertPixelsEqual(pngMany, rawMany);

        // Cover ^FB, ^TB, unrounded ^GB, rounded ^GB, white reversed ^GB, ^GC, and ^GE
        // over both a black bar and blank stock.
        const string mixedReverse =
            "^XA"
            + "^FO10,10^GB460,220,110,B^FS"
            + "^FO20,20^FR^A0N,24,24^FB160,2,0,L,0^FDREVERSED BLOCK^FS"
            + "^FO200,20^FR^A0N,24,24^TBN,140,50^FDTEXT BLOCK^FS"
            + "^FO20,90^FR^GB60,40,20,B^FS"
            + "^FO100,90^FR^GB60,40,8,B,4^FS"
            + "^FO180,90^FR^GB60,40,20,W^FS"
            + "^FO260,90^FR^GC40,20,B^FS"
            + "^FO320,90^FR^GE60,40,20,B^FS"
            // Over blank stock
            + "^FO20,250^FR^GB40,30,15,B^FS"
            + "^FO80,250^FR^GB40,30,15,W^FS"
            + "^FO140,250^FR^GC30,15,B^FS"
            + "^FO190,250^FR^GE40,30,15,B^FS"
            + "^XZ";

        RenderResult pngMixed = renderer.Render(mixedReverse, 60, 40, 8, output: RenderOutput.Png);
        RenderResult rawMixed = renderer.Render(mixedReverse, 60, 40, 8, output: RenderOutput.Pixels);
        Assert.Empty(pngMixed.Errors);
        Assert.Empty(rawMixed.Errors);
        AssertPixelsEqual(pngMixed, rawMixed);

        RenderResult transparent = renderer.Render(mixedReverse, 60, 40, 8, output: RenderOutput.TransparentPixels);
        Assert.Empty(transparent.Errors);
        Assert.NotNull(transparent.Pixels);
        // Inside the unrounded black ^FR box punched out of the black bar: alpha must be 0.
        Assert.Equal(0, transparent.Pixels[110 * transparent.Stride + 40 * 4 + 3]);
        // Inside the unrounded black ^FR box over blank stock: alpha must be 255.
        Assert.Equal(255, transparent.Pixels[265 * transparent.Stride + 40 * 4 + 3]);

        // DrawPdf with PdfOutput = true and ^FR produces a valid PDF header.
        DrawerOptions pdfOptions = BinaryKitsRenderer.CreateDefaultOptions();
        pdfOptions.PdfOutput = true;
        var storage = new PrinterStorage();
        AnalyzeInfo analyzed = new ZplAnalyzer(storage).Analyze(mixedReverse);
        byte[] pdf = new ZplElementDrawer(storage, pdfOptions).DrawPdf(analyzed.LabelInfos[0].ZplElements, 60, 40, 8);
        Assert.True(pdf.Length > 100);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5));
    }

    [Fact]
    public void Barcodes600Dpi_DecodeAndMatchPixels_AndOtherSymbologiesRender()
    {
        var doc = new LabelDocument { WidthMm = 140, HeightMm = 140, Dpmm = 24 };
        doc.Elements.Add(new BarcodeElement
        {
            Name = "C128", X = 120, Y = 80, Symbology = BarcodeSymbology.Code128,
            Data = "LF600DPI-01", HeightDots = 180, ModuleWidthDots = 5, PrintInterpretationLine = false,
        });
        doc.Elements.Add(new BarcodeElement
        {
            Name = "EAN13", X = 120, Y = 360, Symbology = BarcodeSymbology.Ean13,
            Data = "789123456789", HeightDots = 180, ModuleWidthDots = 5, PrintInterpretationLine = true,
        });
        doc.Elements.Add(new QrCodeElement
        {
            Name = "QR", X = 120, Y = 720, Magnification = 8, Data = "https://example.invalid/600dpi",
        });
        doc.Elements.Add(new DataMatrixElement
        {
            Name = "DM", X = 800, Y = 720, ModuleSizeDots = 10, Data = "DM-600DPI",
        });
        doc.Elements.Add(new Pdf417Element
        {
            Name = "PDF417_Native", X = 120, Y = 1300, ModuleWidthDots = 4, RowHeightDots = 12,
            DataColumns = 4, SecurityLevel = 2, Data = "PDF-NATIVE",
        });
        doc.Elements.Add(new Pdf417Element
        {
            Name = "PDF417_Scaled", X = 120, Y = 1800, ModuleWidthDots = 4, RowHeightDots = 24,
            DataColumns = 4, SecurityLevel = 2, Data = "PDF-SCALED",
            Orientation = Orientation.Rotated90,
        });

        BarcodeDecodeReport report = BarcodeDecodeCheck.Run(doc);
        Assert.Equal(6, report.Items.Count);
        foreach (BarcodeDecodeItem item in report.Items)
        {
            Assert.True(item.Succeeded, $"Failed to decode {item.ElementName}: {item.Message}");
            Assert.True(item.PayloadMatches, $"Payload mismatch for {item.ElementName}: {item.Message}");
        }

        string zpl = new ZplGenerator().Generate(doc);
        var renderer = new BinaryKitsRenderer();
        RenderResult png = renderer.Render(zpl, doc.WidthMm, doc.HeightMm, doc.Dpmm, output: RenderOutput.Png);
        RenderResult raw = renderer.Render(zpl, doc.WidthMm, doc.HeightMm, doc.Dpmm, output: RenderOutput.Pixels);
        Assert.Empty(png.Errors);
        Assert.Empty(raw.Errors);
        AssertPixelsEqual(png, raw);

        // Smoke-check all remaining barcode drawers and ^GS.
        const string smokeZpl =
            "^XA"
            + "^FO20,20^BD2^FD[)>0196152382802840001^FS"
            + "^FO300,20^BON,4,N,0,N,1,0^FDAZTEC123^FS"
            + "^FO20,260^BY2^B3N,N,50,Y,N^FDCODE39^FS"
            + "^FO300,260^BAN,50,Y,N,N^FDCODE93^FS"
            + "^FO20,380^BUN,50,Y,N,Y^FD12345678901^FS"
            + "^FO300,380^B9N,50,Y,N,Y^FD1234567^FS"
            + "^FO500,380^BSN,50,Y,N^FD12345^FS"
            + "^FO20,500^BKN,N,50,Y,N,A,A^FD12345^FS"
            + "^FO300,500^B2N,50,Y,N,N^FD123456^FS"
            + "^FO500,500^GSN,40,40^FDA^FS"
            + "^XZ";
        RenderResult smoke = renderer.Render(smokeZpl, 100, 80, 8, output: RenderOutput.Pixels);
        Assert.Empty(smoke.Errors);
        Assert.True(CountBlackPixels(smoke) > 0);
    }

    [Fact]
    public void Analyzer_StringHelper_CompactGraphicData_And_PreviewFont()
    {
        // ZplAnalyzer: 500 ^FH_ elements, embedded newlines, ^CC/^CT, unknown commands.
        var zplBuilder = new StringBuilder("^XA\n");
        for (int i = 0; i < 500; i++)
        {
            zplBuilder.Append("^FO10,").Append(i).Append("^A0N,20,20^FH_^FDItem ")
                .Append(i).Append(" _C3_A9\r\nline^FS\n");
        }

        zplBuilder.Append("^ZZUNKNOWN^FS\n^XZ");
        var analyzer = new ZplAnalyzer(new PrinterStorage());
        AnalyzeInfo info = analyzer.Analyze(zplBuilder.ToString());
        Assert.Empty(info.Errors);
        Assert.Single(info.LabelInfos);
        Assert.Equal(500, info.LabelInfos[0].ZplElements.Length);
        Assert.Contains(info.UnknownCommands, c => c.StartsWith("^ZZ", StringComparison.Ordinal));

        // Custom command prefix (^CC) and control prefix (^CT).
        AnalyzeInfo customPrefix = new ZplAnalyzer(new PrinterStorage())
            .Analyze("^XA^CC+^CT#+FO10,10+A0N,20,20+FDHELLO+FS+XZ");
        Assert.Empty(customPrefix.Errors);
        Assert.Single(customPrefix.LabelInfos);
        Assert.Single(customPrefix.LabelInfos[0].ZplElements);

        // StringHelper.ReplaceHexEscapes fast paths and multi-encoding decoding.
        const string noIndicator = "PLAIN TEXT 12345";
        Assert.Same(noIndicator, noIndicator.ReplaceHexEscapes('_', InternationalFont.UTF8));

        const string invalidEscape = "FOO_ZZ_1_";
        Assert.Same(invalidEscape, invalidEscape.ReplaceHexEscapes('_', InternationalFont.UTF8));

        Assert.Equal("caf\u00E9", "caf_C3_A9".ReplaceHexEscapes('_', InternationalFont.UTF8));
        Assert.Equal("caf\u00E9", "caf_82".ReplaceHexEscapes('_', InternationalFont.ZCP850));
        Assert.Equal("caf\u00E9", "caf_E9".ReplaceHexEscapes('_', InternationalFont.ZCP1252));
        Assert.Equal("_ZZ caf\u00E9 _", "_ZZ caf_C3_A9 _".ReplaceHexEscapes('_', InternationalFont.UTF8));

        // Text without escapes still goes through the selected code page.
        Assert.Equal("A?", "A\u20AC".ReplaceHexEscapes('_', InternationalFont.ZCP850));
        Assert.Equal("A?", "A\u20AC".ReplaceHexEscapes('A', InternationalFont.ZCP850));

        // CompactGraphicData: >1 MB clean ZPL returns the exact same string reference.
        string cleanPayload = new('A', 1_100_000);
        string largeCleanZpl = $"^XA^FO0,0^GFA,550000,550000,250,{cleanPayload}^FS^XZ";
        Assert.Same(largeCleanZpl, ZplGraphicScanner.CompactGraphicData(largeCleanZpl));

        // Dirty framing is compacted; :B64: and :Z64: keep "//".
        const string dirty = "~DGLOGO,4,1,FF\r\n// comment\r\n00^XA^XGLOGO,1,1^FS^XZ";
        Assert.Equal("~DGLOGO,4,1,FF00^XA^XGLOGO,1,1^FS^XZ", ZplGraphicScanner.CompactGraphicData(dirty));

        const string b64WithSlashes = "^XA^FO0,0^GFA,4,4,1,:B64:AP//AA==:1234^FS^XZ";
        Assert.Same(b64WithSlashes, ZplGraphicScanner.CompactGraphicData(b64WithSlashes));

        const string z64WithSlashesAndNewlines = "^XA^FO0,0^GFA,4,4,1,:Z64:eJz//w==\r\n:1234^FS^XZ";
        Assert.Equal("^XA^FO0,0^GFA,4,4,1,:Z64:eJz//w==:1234^FS^XZ",
            ZplGraphicScanner.CompactGraphicData(z64WithSlashesAndNewlines));

        // PreviewFont.Resolve caches monospace fallback thread-safely.
        SKTypeface firstA = PreviewFont.Resolve("A");
        SKTypeface secondB = PreviewFont.Resolve("B");
        Assert.Same(firstA, secondB);
        var parallelResults = new SKTypeface[16];
        Parallel.For(0, parallelResults.Length, i => parallelResults[i] = PreviewFont.Resolve("D"));
        Assert.All(parallelResults, tf => Assert.Same(firstA, tf));
    }

    private static int CountBlackPixels(RenderResult result)
    {
        Assert.NotNull(result.Pixels);
        int count = 0;
        for (int y = 0; y < result.PixelHeight; y++)
        {
            int row = y * result.Stride;
            for (int x = 0; x < result.PixelWidth; x++)
            {
                if (result.Pixels[row + x * 4] < 128)
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static int CountBlackPixels(SKBitmap bitmap)
    {
        int count = 0;
        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                if (bitmap.GetPixel(x, y).Red < 128)
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static void AssertPixelsEqual(RenderResult encoded, RenderResult raw)
    {
        Assert.NotNull(raw.Pixels);
        var info = new SKImageInfo(raw.PixelWidth, raw.PixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKBitmap? decoded = SKBitmap.Decode(encoded.Png, info);
        Assert.NotNull(decoded);

        ReadOnlySpan<byte> expected = decoded.GetPixelSpan();
        ReadOnlySpan<byte> actual = raw.Pixels;
        for (int y = 0; y < raw.PixelHeight; y++)
        {
            ReadOnlySpan<byte> expectedRow = expected.Slice(y * decoded.RowBytes, raw.PixelWidth * 4);
            ReadOnlySpan<byte> actualRow = actual.Slice(y * raw.Stride, raw.PixelWidth * 4);
            Assert.True(expectedRow.SequenceEqual(actualRow), $"Row {y} differs between PNG and raw pixels.");
        }
    }
}
