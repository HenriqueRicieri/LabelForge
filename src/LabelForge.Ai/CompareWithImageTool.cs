using System.Text.Json.Nodes;
using LabelForge.Core.Checks;
using LabelForge.Core.Model;
using LabelForge.Core.Rendering;

namespace LabelForge.Ai;

/// <summary>
/// AI30 photo-to-label comparison tool: aligns a photo or scan of a printed label to a
/// candidate LabelForge document, computes deterministic <see cref="RenderComparison"/>
/// ink-box edge metrics against an adaptive-thresholded copy of the photo, decodes readable
/// barcodes offline from the photo, and returns side-by-side and 50% blend overlay PNGs.
/// </summary>
internal sealed class CompareWithImageTool : IAiTool
{
    public string Name => "compare_with_image";

    public string Description =>
        "Compare a candidate LabelForge label against a photo or scan of a printed label (AI30). " +
        "Preprocesses the photo (EXIF uprighting, optional normalized crop, explicit rotation or small-angle auto-deskew, " +
        "adaptive thresholding for uneven lighting), returns deterministic RenderComparison ink-box edge metrics, " +
        "offline-decoded barcodes from the photo, and side-by-side plus 50% blend overlay PNGs. " +
        "Iterate with edit_label (or apply_ops when attached) until edgeDifferenceMm <= 2 mm and barcodes match; " +
        "if rebuilding artwork is not practical, embed the cropped photo as a dithered ImageElement instead.";

    public JsonObject InputSchema => JsonArgHelpers.ObjectSchema(
        new JsonObject
        {
            ["label"] = new JsonObject { ["description"] = "Inline candidate .lfl JSON object or string (alternative to 'path')." },
            ["path"] = JsonArgHelpers.Prop("string", "Path to candidate .lfl file inside an allowed root (alternative to 'label')."),
            ["imagePath"] = JsonArgHelpers.Prop("string", "Path to the reference photo/scan (PNG, JPEG, BMP) inside an allowed root (alternative to 'imageBase64')."),
            ["imageBase64"] = JsonArgHelpers.Prop("string", "Base64-encoded reference photo bytes (data-URL prefix accepted; max 20 MB; alternative to 'imagePath')."),
            ["crop"] = new JsonObject
            {
                ["type"] = "object",
                ["description"] = "Optional normalized crop rectangle (0..1 fractions of upright photo) isolating the label area.",
                ["properties"] = new JsonObject
                {
                    ["x"] = JsonArgHelpers.Prop("number", "Left edge fraction in [0, 1]."),
                    ["y"] = JsonArgHelpers.Prop("number", "Top edge fraction in [0, 1]."),
                    ["width"] = JsonArgHelpers.Prop("number", "Width fraction in (0, 1]."),
                    ["height"] = JsonArgHelpers.Prop("number", "Height fraction in (0, 1]."),
                },
                ["required"] = new JsonArray("x", "y", "width", "height"),
            },
            ["rotateDegrees"] = JsonArgHelpers.Prop("number", "Optional explicit clockwise deskew angle in [-360, 360]; overrides autoDeskew."),
            ["autoDeskew"] = JsonArgHelpers.Prop("boolean", "Automatically estimate and correct small tilt angles (-8 to +8 deg). Defaults to true."),
            ["fixedThreshold"] = JsonArgHelpers.Prop("integer", "Optional fixed luma threshold (0..255). Omit to use adaptive Sauvola thresholding for uneven lighting."),
            ["decodePhotoBarcodes"] = JsonArgHelpers.Prop("boolean", "Attempt offline ZXing barcode decode on the reference photo. Defaults to true."),
            ["outputMode"] = JsonArgHelpers.Prop("string", "Images to return: 'both' (default: side-by-side + 50% blend overlay), 'side_by_side', 'overlay', or 'thresholded'."),
        });

    public AiToolResult Execute(JsonObject arguments, AiToolContext context)
    {
        try
        {
            LabelDocument doc = JsonArgHelpers.LoadDocumentFromArgs(arguments, context);
            byte[] photoBytes = LoadPhotoBytes(arguments, context);
            PhotoCompareOptions options = ParseOptions(arguments);
            string outputMode = (JsonArgHelpers.GetString(arguments, "outputMode") ?? "both").Trim().ToLowerInvariant();

            if (outputMode is not ("both" or "side_by_side" or "overlay" or "thresholded"))
            {
                return AiToolResult.Error($"Invalid outputMode '{outputMode}'. Expected 'both', 'side_by_side', 'overlay', or 'thresholded'.");
            }

            PhotoComparisonResult cmp = PhotoLabelComparison.Compare(doc, photoBytes, options, context.Renderer);
            IReadOnlyList<LabelFinding> findings = LabelChecks.Run(doc, new LabelCheckOptions(IncludeAdvisoryChecks: true));

            var imagesMeta = new JsonArray();
            byte[]? primaryPng = null;
            var extraImages = new List<AiToolImage>();

            void AddImage(string role, byte[] rawPng)
            {
                (byte[] png, int w, int h, int scale) = AiEvidenceBuilder.DownscaleIfNeeded(rawPng, AiToolContext.MaxImageLongSidePx);
                imagesMeta.Add(new JsonObject
                {
                    ["role"] = role,
                    ["widthPx"] = w,
                    ["heightPx"] = h,
                    ["scaledDown"] = scale > 1,
                    ["scaleFactor"] = scale,
                });

                if (primaryPng is null)
                {
                    primaryPng = png;
                }
                else
                {
                    extraImages.Add(new AiToolImage(png));
                }
            }

            switch (outputMode)
            {
                case "both":
                    AddImage("side_by_side", cmp.SideBySidePng);
                    AddImage("overlay_50", cmp.Overlay50Png);
                    break;
                case "side_by_side":
                    AddImage("side_by_side", cmp.SideBySidePng);
                    break;
                case "overlay":
                    AddImage("overlay_50", cmp.Overlay50Png);
                    break;
                case "thresholded":
                    AddImage("thresholded_photo", cmp.ThresholdedPhotoPng);
                    break;
            }

            var barcodesArr = new JsonArray();
            foreach (PhotoDecodedBarcode b in cmp.PhotoBarcodes)
            {
                barcodesArr.Add(new JsonObject
                {
                    ["format"] = b.Format,
                    ["payload"] = b.Payload,
                });
            }

            RenderDifference rd = cmp.RenderDifference;
            var payload = new JsonObject
            {
                ["size"] = new JsonObject
                {
                    ["widthMm"] = doc.WidthMm,
                    ["heightMm"] = doc.HeightMm,
                    ["dpmm"] = doc.Dpmm,
                    ["widthDots"] = cmp.LabelWidthDots,
                    ["heightDots"] = cmp.LabelHeightDots,
                },
                ["metrics"] = new JsonObject
                {
                    ["comparable"] = rd.Comparable,
                    ["edgeDifferenceDots"] = rd.EdgeDifferenceDots,
                    ["edgeDifferenceMm"] = Math.Round(cmp.EdgeDifferenceMm, 2),
                    ["within2Mm"] = cmp.EdgeDifferenceMm <= 2.0,
                    ["intersectionOverUnion"] = Math.Round(cmp.IntersectionOverUnion, 4),
                    ["renderInkPixels"] = rd.LeftInk,
                    ["photoInkPixels"] = rd.RightInk,
                    ["sharedInkPixels"] = cmp.SharedInkPixels,
                    ["disagreeingPixels"] = rd.DisagreeingPixels,
                    ["inkDifferenceRatio"] = Math.Round(rd.InkDifference, 4),
                    ["renderBounds"] = SerializeBounds(rd.LeftBounds, cmp.Dpmm),
                    ["photoBounds"] = SerializeBounds(rd.RightBounds, cmp.Dpmm),
                    ["appliedRotationDegrees"] = cmp.AppliedRotationDegrees,
                    ["thresholdMode"] = cmp.ThresholdMode,
                    ["summary"] = cmp.Summary,
                    ["renderComparisonSummary"] = rd.Summary,
                },
                ["photoBarcodes"] = barcodesArr,
                ["findings"] = AiEvidenceBuilder.SerializeFindings(findings),
                ["images"] = imagesMeta,
                ["fallbackHint"] =
                    "If the reference photo contains intricate artwork or rebuilding individual elements is not worth the effort, " +
                    "crop the photo and embed it as a dithered ImageElement ($type: 'image', Dithering: Atkinson/Stucki/Sierra/Threshold).",
            };

            return AiToolResult.Ok(
                payload,
                primaryPng,
                extraImages.Count > 0 ? extraImages : null);
        }
        catch (Exception ex)
        {
            return AiToolResult.Error(ex.Message);
        }
    }

    private static byte[] LoadPhotoBytes(JsonObject arguments, AiToolContext context)
    {
        if (JsonArgHelpers.GetString(arguments, "imagePath") is { Length: > 0 } imagePath)
        {
            string resolved = context.ResolveAllowedPath(imagePath);
            if (!File.Exists(resolved))
            {
                throw new FileNotFoundException($"Reference image file not found: {imagePath}", resolved);
            }

            var info = new FileInfo(resolved);
            if (info.Length > AiToolContext.MaxImageBytes)
            {
                throw new ArgumentException($"Reference image exceeds the {AiToolContext.MaxImageBytes:N0}-byte limit.");
            }

            return File.ReadAllBytes(resolved);
        }

        if (JsonArgHelpers.GetString(arguments, "imageBase64") is { Length: > 0 } rawBase64)
        {
            string b64 = rawBase64.Trim();
            int commaIdx = b64.IndexOf(',');
            if (b64.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && commaIdx >= 0)
            {
                b64 = b64[(commaIdx + 1)..];
            }

            // Reject oversized base64 strings before allocating the decoded buffer.
            if (b64.Length > ((long)AiToolContext.MaxImageBytes * 4 / 3) + 16)
            {
                throw new ArgumentException($"Reference image exceeds the {AiToolContext.MaxImageBytes:N0}-byte limit.");
            }

            byte[] bytes = Convert.FromBase64String(b64);
            if (bytes.Length > AiToolContext.MaxImageBytes)
            {
                throw new ArgumentException($"Reference image exceeds the {AiToolContext.MaxImageBytes:N0}-byte limit.");
            }

            return bytes;
        }

        throw new ArgumentException("Provide either 'imagePath' (allowed file path) or 'imageBase64' (base64 image bytes).");
    }

    private static PhotoCompareOptions ParseOptions(JsonObject arguments)
    {
        NormalizedCropRect? crop = null;
        if (arguments.TryGetPropertyValue("crop", out JsonNode? cropNode) && cropNode is JsonObject cropObj)
        {
            double? x = JsonArgHelpers.GetDouble(cropObj, "x");
            double? y = JsonArgHelpers.GetDouble(cropObj, "y");
            double? w = JsonArgHelpers.GetDouble(cropObj, "width");
            double? h = JsonArgHelpers.GetDouble(cropObj, "height");
            if (x is null || y is null || w is null || h is null)
            {
                throw new ArgumentException("'crop' requires numeric 'x', 'y', 'width', and 'height' properties.");
            }

            crop = new NormalizedCropRect(x.Value, y.Value, w.Value, h.Value);
        }

        double? rotateDegrees = JsonArgHelpers.GetDouble(arguments, "rotateDegrees");
        bool autoDeskew = JsonArgHelpers.GetBool(arguments, "autoDeskew", defaultValue: true);
        bool decodePhotoBarcodes = JsonArgHelpers.GetBool(arguments, "decodePhotoBarcodes", defaultValue: true);

        byte? fixedThreshold = null;
        if (JsonArgHelpers.GetInt(arguments, "fixedThreshold") is { } thresh)
        {
            if (thresh < 0 || thresh > 255)
            {
                throw new ArgumentException("'fixedThreshold' must be in [0, 255].");
            }

            fixedThreshold = (byte)thresh;
        }

        return new PhotoCompareOptions(crop, rotateDegrees, autoDeskew, fixedThreshold, decodePhotoBarcodes);
    }

    private static JsonObject SerializeBounds(DotRect bounds, int dpmm) =>
        new()
        {
            ["x"] = bounds.X,
            ["y"] = bounds.Y,
            ["width"] = bounds.Width,
            ["height"] = bounds.Height,
            ["xMm"] = Math.Round(Units.DotsToMm(bounds.X, dpmm), 2),
            ["yMm"] = Math.Round(Units.DotsToMm(bounds.Y, dpmm), 2),
            ["widthMm"] = Math.Round(Units.DotsToMm(bounds.Width, dpmm), 2),
            ["heightMm"] = Math.Round(Units.DotsToMm(bounds.Height, dpmm), 2),
        };
}
