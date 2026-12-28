using System.Text.Json.Nodes;
using LabelForge.Ai;
using LabelForge.Core.Checks;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using LabelForge.Core.Zpl;
using LabelForge.Mcp;
using SkiaSharp;

namespace LabelForge.Tests;

public sealed class PhotoLabelComparisonTests : IDisposable
{
    private readonly string _rootDir;
    private readonly string _outsideDir;

    public PhotoLabelComparisonTests()
    {
        string id = Guid.NewGuid().ToString("N")[..8];
        _rootDir = Path.Combine(Path.GetTempPath(), "lf-photo-root-" + id);
        _outsideDir = Path.Combine(Path.GetTempPath(), "lf-photo-out-" + id);
        Directory.CreateDirectory(_rootDir);
        Directory.CreateDirectory(_outsideDir);
    }

    public void Dispose()
    {
        TryDelete(_rootDir);
        TryDelete(_outsideDir);
    }

    [Fact]
    public void Compare_IdenticalRenderAndPhoto_ReportsZeroEdgeDiffAndBothVisualPngs()
    {
        LabelDocument doc = BuildRetailLabel();
        byte[] renderPng = RenderLabel(doc);

        PhotoComparisonResult result = PhotoLabelComparison.Compare(doc, renderPng);

        Assert.True(result.RenderDifference.Comparable);
        Assert.Equal(0, result.RenderDifference.EdgeDifferenceDots);
        Assert.Equal(0.0, result.EdgeDifferenceMm);
        Assert.Equal(0.0, result.AppliedRotationDegrees);
        Assert.True(result.IntersectionOverUnion > 0.90, $"Expected high IoU, got {result.IntersectionOverUnion:F3}");

        using SKBitmap? sideBySide = SKBitmap.Decode(result.SideBySidePng);
        using SKBitmap? overlay = SKBitmap.Decode(result.Overlay50Png);
        using SKBitmap? thresh = SKBitmap.Decode(result.ThresholdedPhotoPng);
        Assert.NotNull(sideBySide);
        Assert.NotNull(overlay);
        Assert.NotNull(thresh);
        Assert.Equal(doc.WidthDots * 2 + 4, sideBySide.Width);
        Assert.Equal(doc.HeightDots + 22, sideBySide.Height);
        Assert.Equal(doc.WidthDots, overlay.Width);
        Assert.Equal(doc.HeightDots, overlay.Height);
        Assert.Equal(doc.WidthDots, thresh.Width);
        Assert.Equal(doc.HeightDots, thresh.Height);

        Assert.Contains(result.PhotoBarcodes, b => b.Payload == "7891234567895");
    }

    [Fact]
    public void Compare_ShiftedCandidate_DetectsEdgeDifferenceAbove2Mm()
    {
        LabelDocument reference = BuildRetailLabel();
        byte[] photoPng = RenderLabel(reference);

        // Shift every element right by 40 dots (5.0 mm at 8 dpmm).
        LabelDocument shifted = LabelDocumentJson.Deserialize(LabelDocumentJson.Serialize(reference));
        foreach (Element el in shifted.Elements)
        {
            el.X += 40;
        }

        PhotoComparisonResult result = PhotoLabelComparison.Compare(shifted, photoPng);

        Assert.True(result.EdgeDifferenceMm >= 4.0, $"Expected >= 4.0 mm edge diff, got {result.EdgeDifferenceMm:F2} mm");
    }

    [Theory]
    [InlineData(2.6, 0.9, 0.60)]
    [InlineData(-3.1, 1.0, 0.58)]
    public void Compare_DegradedPhotoWithTiltBlurAndUnevenLighting_DeskewsAndStaysWithin2Mm(
        double tiltDeg,
        float blurSigma,
        double shadowDarkness)
    {
        LabelDocument doc = BuildRetailLabel();
        byte[] cleanRender = RenderLabel(doc);
        byte[] degradedPhoto = SimulateDegradedPhoto(cleanRender, tiltDeg, blurSigma, shadowDarkness);

        PhotoComparisonResult result = PhotoLabelComparison.Compare(doc, degradedPhoto);

        Assert.True(result.RenderDifference.Comparable);
        Assert.True(
            Math.Abs(result.AppliedRotationDegrees + tiltDeg) <= 1.0,
            $"Expected deskew near {-tiltDeg:F1} deg, got {result.AppliedRotationDegrees:F2} deg");
        Assert.True(
            result.EdgeDifferenceMm <= 2.0,
            $"Expected edge diff <= 2.0 mm after deskew + adaptive threshold, got {result.EdgeDifferenceMm:F2} mm ({result.Summary})");
        Assert.Contains(result.PhotoBarcodes, b => b.Payload == "7891234567895");
    }

    [Fact]
    public void Compare_NormalizedCrop_RemovesDarkSurroundingBackground()
    {
        LabelDocument doc = BuildRetailLabel();
        byte[] cleanRender = RenderLabel(doc);

        // Place the label in the center of a 2x-larger dark gray desk photo (crop = 0.25, 0.25, 0.5, 0.5).
        using SKBitmap? labelBmp = SKBitmap.Decode(cleanRender);
        Assert.NotNull(labelBmp);
        int deskW = labelBmp.Width * 2;
        int deskH = labelBmp.Height * 2;
        using var desk = new SKBitmap(deskW, deskH, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(desk))
        {
            canvas.Clear(new SKColor(70, 70, 75));
            canvas.DrawBitmap(labelBmp, labelBmp.Width / 2f, labelBmp.Height / 2f);
            canvas.Flush();
        }

        using SKImage deskImg = SKImage.FromBitmap(desk);
        using SKData encoded = deskImg.Encode(SKEncodedImageFormat.Png, 100);

        PhotoComparisonResult result = PhotoLabelComparison.Compare(
            doc,
            encoded.ToArray(),
            new PhotoCompareOptions(Crop: new NormalizedCropRect(0.25, 0.25, 0.5, 0.5)));

        Assert.True(result.EdgeDifferenceMm <= 1.0, $"Expected cropped edge diff <= 1.0 mm, got {result.EdgeDifferenceMm:F2} mm");
    }

    [Fact]
    public void Compare_RejectsGarbageEmptyAndInvalidOptions()
    {
        LabelDocument doc = BuildRetailLabel();
        byte[] renderPng = RenderLabel(doc);

        Assert.Throws<ArgumentException>(() => PhotoLabelComparison.Compare(renderPng, 8, []));
        Assert.Throws<ArgumentException>(() => PhotoLabelComparison.Compare(renderPng, 8, [1, 2, 3, 4, 5]));
        Assert.Throws<ArgumentException>(() => PhotoLabelComparison.Compare(
            renderPng, 8, renderPng, new PhotoCompareOptions(Crop: new NormalizedCropRect(0.8, 0, 0.5, 1.0))));
        Assert.Throws<ArgumentException>(() => PhotoLabelComparison.Compare(
            renderPng, 8, renderPng, new PhotoCompareOptions(RotateDegrees: 999)));
    }

    [Fact]
    public void Compare_12MpPhotoAt300Dpi_AlignsAndDecodesBarcodes()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 75, Dpmm = 12 }; // 1200 x 900 dots (4:3)
        doc.Elements.Add(new TextElement
        {
            Name = "Title",
            Text = "12MP CHECK LABEL",
            FontHeightDots = 48,
            X = 60,
            Y = 50,
        });
        doc.Elements.Add(new BoxElement
        {
            Name = "Rule",
            X = 60,
            Y = 120,
            WidthDots = 1080,
            HeightDots = 6,
            ThicknessDots = 6,
        });
        doc.Elements.Add(new BarcodeElement
        {
            Name = "EAN",
            Symbology = BarcodeSymbology.Ean13,
            Data = "789123456789",
            HeightDots = 160,
            ModuleWidthDots = 4,
            PrintInterpretationLine = true,
            X = 80,
            Y = 200,
        });
        doc.Elements.Add(new QrCodeElement
        {
            Name = "QR",
            Data = "https://id.gs1.org/01/07891234567895",
            Magnification = 6,
            X = 760,
            Y = 200,
        });
        doc.Elements.Add(new DataMatrixElement
        {
            Name = "DM",
            Data = "DM-12MP-99",
            ModuleSizeDots = 8,
            X = 760,
            Y = 560,
        });

        byte[] cleanRender = RenderLabel(doc);
        using SKBitmap? src = SKBitmap.Decode(cleanRender);
        Assert.NotNull(src);

        using var photo12MpBmp = new SKBitmap(4000, 3000, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(photo12MpBmp))
        using (SKImage img = SKImage.FromBitmap(src))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawImage(img, new SKRect(0, 0, 4000, 3000), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            canvas.Flush();
        }

        photo12MpBmp.SetImmutable();
        using SKImage photoImg = SKImage.FromBitmap(photo12MpBmp);
        using SKData jpeg = photoImg.Encode(SKEncodedImageFormat.Jpeg, 90);
        byte[] photoBytes = jpeg.ToArray();

        PhotoComparisonResult result = PhotoLabelComparison.Compare(doc, photoBytes);

        Assert.True(result.RenderDifference.Comparable);
        Assert.True(result.EdgeDifferenceMm <= 1.0, $"Expected edge diff <= 1.0 mm, got {result.EdgeDifferenceMm:F2} mm");
        Assert.True(result.IntersectionOverUnion > 0.90, $"Expected IoU > 0.90, got {result.IntersectionOverUnion:F3}");
        Assert.NotEmpty(result.SideBySidePng);
        Assert.NotEmpty(result.Overlay50Png);
        Assert.NotEmpty(result.ThresholdedPhotoPng);
        Assert.Contains(result.PhotoBarcodes, b => b.Payload == "7891234567895");
    }

    [Fact]
    public void Compare_PixelPathMatchesPngPathExactly()
    {
        LabelDocument doc = BuildRetailLabel();
        byte[] renderPng = RenderLabel(doc);

        PhotoComparisonResult fromDoc = PhotoLabelComparison.Compare(doc, renderPng);
        PhotoComparisonResult fromPng = PhotoLabelComparison.Compare(renderPng, doc.Dpmm, renderPng);

        Assert.Equal(fromPng.RenderDifference, fromDoc.RenderDifference);
        Assert.Equal(fromPng.IntersectionOverUnion, fromDoc.IntersectionOverUnion);
        Assert.Equal(fromPng.SharedInkPixels, fromDoc.SharedInkPixels);
        Assert.Equal(fromPng.AppliedRotationDegrees, fromDoc.AppliedRotationDegrees);
        Assert.Equal(fromPng.PhotoBarcodes, fromDoc.PhotoBarcodes);
        Assert.True(PixelsEqual(fromPng.ThresholdedPhotoPng, fromDoc.ThresholdedPhotoPng));
        Assert.True(PixelsEqual(fromPng.Overlay50Png, fromDoc.Overlay50Png));
    }

    [Fact]
    public void Compare_FixedThresholdWithoutDeskewOrBarcodes()
    {
        LabelDocument doc = BuildRetailLabel();
        byte[] renderPng = RenderLabel(doc);

        PhotoComparisonResult result = PhotoLabelComparison.Compare(
            renderPng,
            doc.Dpmm,
            renderPng,
            new PhotoCompareOptions(AutoDeskew: false, FixedThreshold: 128, DecodePhotoBarcodes: false));

        Assert.Equal("fixed(128)", result.ThresholdMode);
        Assert.Equal(0.0, result.AppliedRotationDegrees);
        Assert.Empty(result.PhotoBarcodes);
        Assert.True(result.IntersectionOverUnion > 0.95);
    }

    [Fact]
    public void Compare_WidePhotoWithDenseBarcodes_DecodesAllAtFullResolution()
    {
        string[] payloads = ["PALLET-0001", "PALLET-0002", "PALLET-0003", "PALLET-0004"];
        using var photo = new SKBitmap(4800, 320);
        using (var canvas = new SKCanvas(photo))
        {
            canvas.Clear(SKColors.White);
            using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = false };
            for (int i = 0; i < payloads.Length; i++)
            {
                var bars = new ZXing.OneD.Code128Writer().encode(payloads[i], ZXing.BarcodeFormat.CODE_128, 0, 1);
                for (int x = 0; x < bars.Width; x++)
                {
                    if (bars[x, 0])
                    {
                        canvas.DrawRect(100 + (i * 1200) + (x * 2), 60, 2, 200, ink);
                    }
                }
            }
        }

        using var label = new SKBitmap(800, 400);
        label.Erase(SKColors.White);

        PhotoComparisonResult result = PhotoLabelComparison.Compare(
            label.Encode(SKEncodedImageFormat.Png, 100).ToArray(),
            8,
            photo.Encode(SKEncodedImageFormat.Png, 100).ToArray(),
            new PhotoCompareOptions(AutoDeskew: false));

        foreach (string payload in payloads)
        {
            Assert.Contains(result.PhotoBarcodes, b => b.Payload == payload);
        }
    }

    private static bool PixelsEqual(byte[] pngA, byte[] pngB)
    {
        using SKBitmap? a = SKBitmap.Decode(pngA);
        using SKBitmap? b = SKBitmap.Decode(pngB);
        if (a is null || b is null || a.Width != b.Width || a.Height != b.Height)
        {
            return false;
        }

        for (int y = 0; y < a.Height; y++)
        {
            for (int x = 0; x < a.Width; x++)
            {
                if (a.GetPixel(x, y) != b.GetPixel(x, y))
                {
                    return false;
                }
            }
        }

        return true;
    }

    [Fact]
    public void CompareWithImageTool_ViaMcp_ReturnsSideBySideAndOverlayImagesAndEnforcesRoot()
    {
        LabelDocument doc = BuildRetailLabel();
        byte[] cleanRender = RenderLabel(doc);
        byte[] photoBytes = SimulateDegradedPhoto(cleanRender, 2.2, 0.8f, 0.64);

        string allowedPhoto = Path.Combine(_rootDir, "capture.jpg");
        File.WriteAllBytes(allowedPhoto, photoBytes);

        string outsidePhoto = Path.Combine(_outsideDir, "secret.jpg");
        File.WriteAllBytes(outsidePhoto, photoBytes);

        var context = new AiToolContext(allowedRoots: [_rootDir]);
        var server = new McpServer(context);

        // 1. JSON-RPC tools/call with allowed imagePath returns text JSON + 2 PNG image blocks.
        string rpc = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 10,
            ["method"] = "tools/call",
            ["params"] = new JsonObject
            {
                ["name"] = "compare_with_image",
                ["arguments"] = new JsonObject
                {
                    ["label"] = LabelDocumentJson.Serialize(doc),
                    ["imagePath"] = allowedPhoto,
                },
            },
        }.ToJsonString();

        JsonObject resp = server.HandleLine(rpc)!;
        Assert.False(resp["result"]?["isError"]?.GetValue<bool>() ?? true);
        JsonArray content = Assert.IsType<JsonArray>(resp["result"]?["content"]);
        Assert.Equal(3, content.Count);
        Assert.Equal("text", content[0]?["type"]?.GetValue<string>());
        Assert.Equal("image", content[1]?["type"]?.GetValue<string>());
        Assert.Equal("image", content[2]?["type"]?.GetValue<string>());

        JsonObject payload = JsonNode.Parse(content[0]!["text"]!.GetValue<string>())!.AsObject();
        Assert.True(payload["metrics"]?["within2Mm"]?.GetValue<bool>() ?? false);
        Assert.Equal(2, payload["images"]?.AsArray().Count);
        Assert.Contains("ImageElement", payload["fallbackHint"]?.GetValue<string>() ?? string.Empty);

        // 2. imagePath outside --root is refused cleanly.
        IAiTool tool = AiToolRegistry.Find(AiToolRegistry.CreateDefaultTools(), "compare_with_image")!;
        AiToolResult refused = tool.Execute(new JsonObject
        {
            ["label"] = LabelDocumentJson.Serialize(doc),
            ["imagePath"] = outsidePhoto,
        }, context);
        Assert.True(refused.IsError);

        // 3. imageBase64 with data-URL prefix and outputMode='overlay' returns 1 image block.
        AiToolResult b64Result = tool.Execute(new JsonObject
        {
            ["label"] = LabelDocumentJson.Serialize(doc),
            ["imageBase64"] = "data:image/jpeg;base64," + Convert.ToBase64String(photoBytes),
            ["outputMode"] = "overlay",
        }, context);
        Assert.False(b64Result.IsError, b64Result.ToJsonString());
        Assert.NotNull(b64Result.ImagePng);
        Assert.Null(b64Result.ExtraImages);
        Assert.Equal("overlay_50", b64Result.Payload["images"]?[0]?["role"]?.GetValue<string>());
    }

    private static LabelDocument BuildRetailLabel()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 50, Dpmm = 8 };
        doc.Elements.Add(new TextElement
        {
            Name = "Title",
            Text = "ROASTED COFFEE 500G",
            FontHeightDots = 34,
            X = 48,
            Y = 36,
        });
        doc.Elements.Add(new BoxElement
        {
            Name = "Rule",
            X = 48,
            Y = 82,
            WidthDots = 700,
            HeightDots = 4,
            ThicknessDots = 4,
        });
        doc.Elements.Add(new BarcodeElement
        {
            Name = "EAN",
            Symbology = BarcodeSymbology.Ean13,
            Data = "789123456789",
            HeightDots = 100,
            ModuleWidthDots = 3,
            PrintInterpretationLine = true,
            X = 60,
            Y = 120,
        });
        doc.Elements.Add(new QrCodeElement
        {
            Name = "Link",
            Data = "https://id.gs1.org/01/07891234567895",
            Magnification = 4,
            X = 560,
            Y = 120,
        });
        return doc;
    }

    private static byte[] RenderLabel(LabelDocument doc)
    {
        string zpl = new ZplGenerator().GenerateExportImage(doc);
        RenderResult r = new BinaryKitsRenderer().Render(zpl, doc.WidthMm, doc.HeightMm, doc.Dpmm);
        Assert.NotEmpty(r.Png);
        return r.Png;
    }

    internal static byte[] SimulateDegradedPhoto(byte[] cleanRenderPng, double tiltDegrees, float blurSigma, double shadowDarkness)
    {
        using SKBitmap? src = SKBitmap.Decode(cleanRenderPng);
        Assert.NotNull(src);
        int w = src.Width;
        int h = src.Height;

        using var rotated = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(rotated))
        using (SKImage img = SKImage.FromBitmap(src))
        using (var blurPaint = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(blurSigma, blurSigma) })
        {
            canvas.Clear(SKColors.White);
            canvas.Translate(w * 0.5f, h * 0.5f);
            canvas.RotateDegrees((float)tiltDegrees);
            canvas.Translate(-w * 0.5f, -h * 0.5f);
            canvas.DrawImage(img, 0, 0, blurPaint);
            canvas.Flush();
        }

        // Apply diagonal uneven lighting gradient + thermal-paper contrast compression.
        Span<byte> px = rotated.GetPixelSpan();
        for (int y = 0; y < h; y++)
        {
            double ny = y / (double)Math.Max(1, h - 1);
            for (int x = 0; x < w; x++)
            {
                double nx = x / (double)Math.Max(1, w - 1);
                double diag = (nx * 0.65) + (ny * 0.35);
                double light = shadowDarkness + (1.02 - shadowDarkness) * diag;

                int p = (y * w + x) * 4;
                for (int c = 0; c < 3; c++)
                {
                    double compressed = 26.0 + (px[p + c] / 255.0) * 198.0;
                    px[p + c] = (byte)Math.Clamp(Math.Round(compressed * light), 0, 255);
                }
            }
        }

        using SKImage outImg = SKImage.FromBitmap(rotated);
        using SKData jpeg = outImg.Encode(SKEncodedImageFormat.Jpeg, 88);
        return jpeg.ToArray();
    }

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup race.
        }
    }
}
