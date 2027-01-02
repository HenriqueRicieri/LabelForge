using System.Text.Json.Nodes;
using LabelForge.Core.Checks;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;
using SkiaSharp;

namespace LabelForge.Ai;

/// <summary>
/// Renders label previews for AI tools, applies integer downscaling when the long side
/// exceeds 1600 px, optionally draws numbered element outlines, and formats the standard
/// label evidence payload (label JSON, ZPL, findings, size, image metadata).
/// </summary>
public static class AiEvidenceBuilder
{
    public static AiToolResult BuildLabelEvidence(
        LabelDocument document,
        AiToolContext context,
        bool includeLabelJson = true,
        bool elementOutlines = false,
        IReadOnlyList<string>? extraWarnings = null,
        IReadOnlyList<Guid>? createdIds = null,
        LabelCheckOptions? checkOptions = null,
        bool includeImage = true)
    {
        var generator = new ZplGenerator();
        string zpl = generator.Generate(document);
        IReadOnlyList<LabelFinding> findings = LabelChecks.Run(
            document,
            checkOptions ?? new LabelCheckOptions(IncludeAdvisoryChecks: true));

        (byte[] png, int widthPx, int heightPx, int scaleFactor, IReadOnlyList<string> renderErrors) =
            includeImage
                ? RenderPreviewPng(document, context.Renderer, elementOutlines)
                : MeasurePreview(document, context.Renderer);

        var payload = new JsonObject
        {
            ["size"] = new JsonObject
            {
                ["widthMm"] = document.WidthMm,
                ["heightMm"] = document.HeightMm,
                ["dpmm"] = document.Dpmm,
                ["widthDots"] = document.WidthDots,
                ["heightDots"] = document.HeightDots,
            },
            ["zpl"] = zpl,
            ["findings"] = SerializeFindings(findings),
            ["imageInfo"] = new JsonObject
            {
                ["widthPx"] = widthPx,
                ["heightPx"] = heightPx,
                ["scaledDown"] = scaleFactor > 1,
                ["scaleFactor"] = scaleFactor,
                ["elementOutlines"] = elementOutlines,
            },
        };

        if (includeLabelJson)
        {
            payload["label"] = JsonNode.Parse(LabelDocumentJson.Serialize(document));
        }

        if (createdIds is { Count: > 0 })
        {
            var ids = new JsonArray();
            foreach (Guid id in createdIds)
            {
                ids.Add(id.ToString());
            }

            payload["createdElementIds"] = ids;
        }

        if (extraWarnings is { Count: > 0 })
        {
            var arr = new JsonArray();
            foreach (string w in extraWarnings)
            {
                arr.Add(w);
            }

            payload["warnings"] = arr;
        }

        if (renderErrors.Count > 0)
        {
            var arr = new JsonArray();
            foreach (string err in renderErrors)
            {
                arr.Add(err);
            }

            payload["renderErrors"] = arr;
        }

        return AiToolResult.Ok(payload, png.Length > 0 ? png : null);
    }

    private static RenderResult RenderPreview(LabelDocument document, IZplRenderer renderer, RenderOutput output)
    {
        string previewZpl = new ZplGenerator().GenerateExportImage(document);
        DateTime now = DateTime.Now;
        previewZpl = new TemplateSubstitutor(document.Markers).Substitute(
            previewZpl, inner => VariableValues.ForPreview(document, inner, now));
        return renderer.Render(
            previewZpl, document.WidthMm, document.HeightMm, document.Dpmm, output: output);
    }

    /// <summary>The size and errors <see cref="RenderPreviewPng"/> would report, without
    /// encoding an image nobody asked for.</summary>
    private static (byte[] Png, int WidthPx, int HeightPx, int ScaleFactor, IReadOnlyList<string> Errors)
        MeasurePreview(LabelDocument document, IZplRenderer renderer)
    {
        RenderResult render = RenderPreview(document, renderer, RenderOutput.Pixels);
        if (render.Pixels is null || !render.HasImage)
        {
            (_, int w, int h, int s) = DownscaleIfNeeded(render.Png, AiToolContext.MaxImageLongSidePx);
            return ([], w, h, s, render.Errors);
        }

        int scale = ScaleFor(render.PixelWidth, render.PixelHeight, AiToolContext.MaxImageLongSidePx);
        return ([], Math.Max(1, render.PixelWidth / scale), Math.Max(1, render.PixelHeight / scale), scale, render.Errors);
    }

    private static int ScaleFor(int width, int height, int maxLongSide) =>
        Math.Max(1, (int)Math.Ceiling(Math.Max(width, height) / (double)maxLongSide));

    public static (byte[] Png, int WidthPx, int HeightPx, int ScaleFactor, IReadOnlyList<string> Errors)
        RenderPreviewPng(LabelDocument document, IZplRenderer renderer, bool elementOutlines)
    {
        RenderResult render = RenderPreview(document, renderer, RenderOutput.Png);
        if (render.Png.Length == 0)
        {
            return ([], 0, 0, 1, render.Errors);
        }

        byte[] png = render.Png;
        if (elementOutlines)
        {
            png = DrawElementOutlines(png, document);
        }

        (byte[] finalPng, int w, int h, int scale) = DownscaleIfNeeded(png, AiToolContext.MaxImageLongSidePx);
        return (finalPng, w, h, scale, render.Errors);
    }

    public static (byte[] Png, int WidthPx, int HeightPx, int ScaleFactor) DownscaleIfNeeded(
        byte[] png, int maxLongSide)
    {
        if (png.Length == 0)
        {
            return ([], 0, 0, 1);
        }

        using var stream = new MemoryStream(png, writable: false);
        using SKCodec? codec = SKCodec.Create(stream);
        if (codec is null)
        {
            return (png, 0, 0, 1);
        }

        int width = codec.Info.Width;
        int height = codec.Info.Height;
        if (width <= 0 || height <= 0)
        {
            return (png, 0, 0, 1);
        }

        int longSide = Math.Max(width, height);
        if (longSide <= maxLongSide)
        {
            return (png, width, height, 1);
        }

        using SKBitmap? bmp = SKBitmap.Decode(codec);
        if (bmp is null)
        {
            return (png, 0, 0, 1);
        }

        int scale = ScaleFor(width, height, maxLongSide);
        int targetW = Math.Max(1, bmp.Width / scale);
        int targetH = Math.Max(1, bmp.Height / scale);

        var info = new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKBitmap scaled = new(info);
        using (var canvas = new SKCanvas(scaled))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(bmp, new SKRect(0, 0, targetW, targetH));
            canvas.Flush();
        }

        scaled.SetImmutable();
        using SKImage img = SKImage.FromBitmap(scaled);
        using SKData encoded = img.Encode(SKEncodedImageFormat.Png, 100);
        return (encoded.ToArray(), targetW, targetH, scale);
    }

    public static JsonArray SerializeFindings(IEnumerable<LabelFinding> findings)
    {
        var arr = new JsonArray();
        foreach (LabelFinding f in findings)
        {
            var ids = new JsonArray();
            foreach (Guid id in f.ElementIds)
            {
                ids.Add(id.ToString());
            }

            arr.Add(new JsonObject
            {
                ["code"] = f.Code,
                ["severity"] = f.Severity.ToString(),
                ["elementIds"] = ids,
                ["message"] = f.Message,
            });
        }

        return arr;
    }

    private static byte[] DrawElementOutlines(byte[] png, LabelDocument document)
    {
        using var stream = new MemoryStream(png, writable: false);
        using SKCodec? codec = SKCodec.Create(stream);
        if (codec is null)
        {
            return png;
        }

        using SKBitmap? bmp = SKBitmap.Decode(codec);
        if (bmp is null)
        {
            return png;
        }

        using var surface = SKSurface.Create(new SKImageInfo(bmp.Width, bmp.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface is null)
        {
            return png;
        }

        SKCanvas canvas = surface.Canvas;
        canvas.DrawBitmap(bmp, 0, 0);

        using var boxPaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            Color = new SKColor(37, 99, 235, 220),
            StrokeWidth = 2,
            IsAntialias = false,
        };
        using var badgeFill = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            Color = new SKColor(37, 99, 235, 230),
        };
        using var textPaint = new SKPaint
        {
            Color = SKColors.White,
            IsAntialias = true,
        };
        using var font = new SKFont(SKTypeface.Default, 14);

        var calc = new ElementBoundsCalculator(dpmm: document.Dpmm);
        for (int i = 0; i < document.Elements.Count; i++)
        {
            Element el = document.Elements[i];
            if (!el.IsVisible)
            {
                continue;
            }

            DotRect b = calc.GetBounds(el);
            var rect = new SKRect(b.X, b.Y, b.X + b.Width, b.Y + b.Height);
            canvas.DrawRect(rect, boxPaint);

            string tag = (i + 1).ToString();
            float badgeW = Math.Max(18, tag.Length * 9 + 6);
            float badgeX = Math.Clamp(b.X, 0, Math.Max(0, bmp.Width - badgeW));
            float badgeY = Math.Clamp(b.Y, 0, Math.Max(0, bmp.Height - 18));
            canvas.DrawRect(new SKRect(badgeX, badgeY, badgeX + badgeW, badgeY + 18), badgeFill);
            canvas.DrawText(tag, badgeX + 4, badgeY + 14, SKTextAlign.Left, font, textPaint);
        }

        canvas.Flush();
        using SKImage snap = surface.Snapshot();
        using SKData encoded = snap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }
}
