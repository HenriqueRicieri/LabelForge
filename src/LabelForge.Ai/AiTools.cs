using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabelForge.Core.Checks;
using LabelForge.Core.Editing;
using LabelForge.Core.Export;
using LabelForge.Core.Io;
using LabelForge.Core.Media;
using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using LabelForge.Core.Starters;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;

namespace LabelForge.Ai;

/// <summary>
/// Central registry of all headless LabelForge AI tools. Deliberately excludes printing
/// (human action only), Labelary (no third-party data transfer), and file deletion.
/// </summary>
public static class AiToolRegistry
{
    public static IReadOnlyList<IAiTool> CreateDefaultTools() =>
    [
        new RenderZplTool(),
        new CheckZplTool(),
        new AnnotateZplTool(),
        new ZplToLabelTool(),
        new CreateLabelTool(),
        new EditLabelTool(),
        new LabelToZplTool(),
        new VerifyBarcodesTool(),
        new CompareWithImageTool(),
        new FillTemplateTool(),
        new FillFromCsvTool(),
        new SearchMediaTool(),
        new ListStartersTool(),
        new GetSchemaTool(),
        new SaveLabelTool(),
    ];

    public static IAiTool? Find(IEnumerable<IAiTool> tools, string name) =>
        tools.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));
}

internal static class JsonArgHelpers
{
    public static string? GetString(JsonObject obj, string name) =>
        obj.TryGetPropertyValue(name, out JsonNode? n) && n is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    public static double? GetDouble(JsonObject obj, string name) =>
        obj.TryGetPropertyValue(name, out JsonNode? n) && n is JsonValue v && v.TryGetValue(out double d) ? d : null;

    public static int? GetInt(JsonObject obj, string name) =>
        obj.TryGetPropertyValue(name, out JsonNode? n) && n is JsonValue v && v.TryGetValue(out int i) ? i : null;

    public static bool GetBool(JsonObject obj, string name, bool defaultValue = false) =>
        obj.TryGetPropertyValue(name, out JsonNode? n) && n is JsonValue v && v.TryGetValue(out bool b) ? b : defaultValue;

    public static LabelDocument LoadDocumentFromArgs(JsonObject args, AiToolContext context)
    {
        if (GetString(args, "path") is { Length: > 0 } path)
        {
            string resolved = context.ResolveAllowedPath(path);
            if (!File.Exists(resolved))
            {
                throw new FileNotFoundException($"Label file not found: {path}", resolved);
            }

            return LabelDocumentJson.Deserialize(File.ReadAllText(resolved, Encoding.UTF8));
        }

        if (args.TryGetPropertyValue("label", out JsonNode? labelNode) && labelNode is not null)
        {
            string json = labelNode is JsonValue v && v.TryGetValue(out string? s)
                ? s
                : labelNode.ToJsonString();
            return LabelDocumentJson.Deserialize(json);
        }

        throw new ArgumentException("Provide either 'label' (.lfl JSON) or 'path' (allowed .lfl file path).");
    }

    public static void CheckZplSize(string zpl)
    {
        if (Encoding.UTF8.GetByteCount(zpl) > AiToolContext.MaxZplBytes)
        {
            throw new ArgumentException($"ZPL input exceeds the {AiToolContext.MaxZplBytes:N0}-byte limit.");
        }
    }

    public static JsonObject ObjectSchema(JsonObject properties, params string[] required)
    {
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
        };
        if (required.Length > 0)
        {
            var req = new JsonArray();
            foreach (string r in required)
            {
                req.Add(r);
            }

            schema["required"] = req;
        }

        return schema;
    }

    public static JsonObject Prop(string type, string description) =>
        new() { ["type"] = type, ["description"] = description };
}

internal sealed class RenderZplTool : IAiTool
{
    public string Name => "render_zpl";

    public string Description =>
        "Render raw ZPL offline to a PNG image and command diagnostics. "
        + "Size is taken from arguments or ^PW/^LL (or measured when omitted). "
        + "Template markers (##NAME##) are substituted with sample values unless raw=true. "
        + "Known preview limits: font 0 renders slightly lighter than thermal ink, ^PM mirror and white ^GE are not drawn by the offline preview.";

    public JsonObject InputSchema => JsonArgHelpers.ObjectSchema(
        new JsonObject
        {
            ["zpl"] = JsonArgHelpers.Prop("string", "ZPL source string to render."),
            ["widthMm"] = JsonArgHelpers.Prop("number", "Optional label width in mm (overrides ^PW)."),
            ["heightMm"] = JsonArgHelpers.Prop("number", "Optional label height in mm (overrides ^LL)."),
            ["dpmm"] = JsonArgHelpers.Prop("integer", "Print density in dpmm: 8 (203 dpi, default), 12 (300 dpi), or 24 (600 dpi)."),
            ["labelIndex"] = JsonArgHelpers.Prop("integer", "0-based ^XA block index when ZPL contains multiple labels (default 0)."),
            ["raw"] = JsonArgHelpers.Prop("boolean", "When true, skip template marker sample substitution."),
        },
        "zpl");

    public AiToolResult Execute(JsonObject arguments, AiToolContext context)
    {
        string? zpl = JsonArgHelpers.GetString(arguments, "zpl");
        if (string.IsNullOrWhiteSpace(zpl))
        {
            return AiToolResult.Error("Parameter 'zpl' is required.");
        }

        try
        {
            JsonArgHelpers.CheckZplSize(zpl);
            int dpmm = JsonArgHelpers.GetInt(arguments, "dpmm") ?? 8;
            if (dpmm is not (8 or 12 or 24))
            {
                return AiToolResult.Error("Parameter 'dpmm' must be 8, 12, or 24.");
            }

            int labelIndex = Math.Max(0, JsonArgHelpers.GetInt(arguments, "labelIndex") ?? 0);
            bool raw = JsonArgHelpers.GetBool(arguments, "raw");

            ZplLabelSize scanned = ZplSizeScanner.ForLabel(zpl, labelIndex);
            double widthMm = JsonArgHelpers.GetDouble(arguments, "widthMm")
                ?? (scanned.PrintWidthDots is > 0 ? Units.DotsToMm(scanned.PrintWidthDots.Value, dpmm) : 100);
            double heightMm = JsonArgHelpers.GetDouble(arguments, "heightMm")
                ?? (scanned.LabelLengthDots is > 0 ? Units.DotsToMm(scanned.LabelLengthDots.Value, dpmm) : 60);

            string renderInput = raw ? zpl : new TemplateSubstitutor().Substitute(zpl);
            RenderResult render = context.Renderer.Render(renderInput, widthMm, heightMm, dpmm, labelIndex);
            ZplCommandSummary summary = ZplCommandDiagnostics.Classify(render.UnknownCommands);
            (byte[] png, int w, int h, int scale) = AiEvidenceBuilder.DownscaleIfNeeded(render.Png, AiToolContext.MaxImageLongSidePx);

            var payload = new JsonObject
            {
                ["size"] = new JsonObject { ["widthMm"] = widthMm, ["heightMm"] = heightMm, ["dpmm"] = dpmm },
                ["labelCount"] = render.LabelCount,
                ["statusLine"] = ZplCommandDiagnostics.FormatStatusLine(summary),
                ["unsupportedCommands"] = new JsonArray(summary.Unsupported.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()),
                ["previewGaps"] = new JsonArray(summary.NotDrawnInPreview.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()),
                ["renderErrors"] = new JsonArray(render.Errors.Select(e => (JsonNode)JsonValue.Create(e)!).ToArray()),
                ["imageInfo"] = new JsonObject
                {
                    ["widthPx"] = w,
                    ["heightPx"] = h,
                    ["scaledDown"] = scale > 1,
                    ["scaleFactor"] = scale,
                },
            };

            return AiToolResult.Ok(payload, png.Length > 0 ? png : null);
        }
        catch (Exception ex)
        {
            return AiToolResult.Error(ex.Message);
        }
    }
}

internal sealed class CheckZplTool : IAiTool
{
    public string Name => "check_zpl";

    public string Description =>
        "Run LabelForge's offline ZPL diagnostics (import losses, unsupported commands, render errors, measured size, and imported LabelChecks findings).";

    public JsonObject InputSchema => JsonArgHelpers.ObjectSchema(
        new JsonObject
        {
            ["zpl"] = JsonArgHelpers.Prop("string", "Raw ZPL text to check."),
            ["dpmm"] = JsonArgHelpers.Prop("integer", "Target print density (8, 12, or 24; default 8)."),
            ["widthMm"] = JsonArgHelpers.Prop("number", "Optional explicit width in mm."),
            ["heightMm"] = JsonArgHelpers.Prop("number", "Optional explicit height in mm."),
        },
        "zpl");

    public AiToolResult Execute(JsonObject arguments, AiToolContext context)
    {
        string? zpl = JsonArgHelpers.GetString(arguments, "zpl");
        if (string.IsNullOrWhiteSpace(zpl))
        {
            return AiToolResult.Error("Parameter 'zpl' is required.");
        }

        try
        {
            JsonArgHelpers.CheckZplSize(zpl);
            int dpmm = JsonArgHelpers.GetInt(arguments, "dpmm") ?? 8;
            double? w = JsonArgHelpers.GetDouble(arguments, "widthMm");
            double? h = JsonArgHelpers.GetDouble(arguments, "heightMm");

            ZplCheckResult report = ZplChecks.Run(zpl, dpmm, w, h, renderer: context.Renderer);
            var payload = new JsonObject
            {
                ["size"] = new JsonObject
                {
                    ["widthMm"] = report.WidthMm,
                    ["heightMm"] = report.HeightMm,
                    ["dpmm"] = dpmm,
                    ["measuredSize"] = report.MeasuredSize,
                },
                ["labelCount"] = report.LabelCount,
                ["findings"] = AiEvidenceBuilder.SerializeFindings(report.Findings),
            };

            return AiToolResult.Ok(payload);
        }
        catch (Exception ex)
        {
            return AiToolResult.Error(ex.Message);
        }
    }
}

internal sealed class AnnotateZplTool : IAiTool
{
    public string Name => "annotate_zpl";

    public string Description =>
        "Deterministically parse ZPL into command spans with one-line meanings, categories, and template markers.";

    public JsonObject InputSchema => JsonArgHelpers.ObjectSchema(
        new JsonObject
        {
            ["zpl"] = JsonArgHelpers.Prop("string", "Raw ZPL text to annotate."),
        },
        "zpl");

    public AiToolResult Execute(JsonObject arguments, AiToolContext context)
    {
        string? zpl = JsonArgHelpers.GetString(arguments, "zpl");
        if (string.IsNullOrWhiteSpace(zpl))
        {
            return AiToolResult.Error("Parameter 'zpl' is required.");
        }

        try
        {
            JsonArgHelpers.CheckZplSize(zpl);
            IReadOnlyList<ZplAnnotation> annotations = ZplAnnotator.Annotate(zpl);
            var items = new JsonArray();
            foreach (ZplAnnotation a in annotations)
            {
                items.Add(new JsonObject
                {
                    ["line"] = a.Span.Line,
                    ["command"] = a.CommandText,
                    ["parameters"] = a.Span.Command.Parameters,
                    ["category"] = a.Category,
                    ["summary"] = a.Summary,
                    ["markers"] = new JsonArray(a.Markers.Select(m => (JsonNode)JsonValue.Create(m)!).ToArray()),
                });
            }

            return AiToolResult.Ok(new JsonObject { ["annotations"] = items });
        }
        catch (Exception ex)
        {
            return AiToolResult.Error(ex.Message);
        }
    }
}

internal sealed class ZplToLabelTool : IAiTool
{
    public string Name => "zpl_to_label";

    public string Description =>
        "Import raw ZPL into an editable LabelForge .lfl document model, returning the label JSON, generated ZPL, import warnings, Preflight findings, and preview PNG.";

    public JsonObject InputSchema => JsonArgHelpers.ObjectSchema(
        new JsonObject
        {
            ["zpl"] = JsonArgHelpers.Prop("string", "Raw ZPL to import."),
            ["dpmm"] = JsonArgHelpers.Prop("integer", "Target print density in dpmm (8, 12, or 24; default 8)."),
            ["labelIndex"] = JsonArgHelpers.Prop("integer", "Block index (-1 = first non-empty block, default)."),
            ["elementOutlines"] = JsonArgHelpers.Prop("boolean", "When true, draw numbered element boxes on the returned preview PNG."),
        },
        "zpl");

    public AiToolResult Execute(JsonObject arguments, AiToolContext context)
    {
        string? zpl = JsonArgHelpers.GetString(arguments, "zpl");
        if (string.IsNullOrWhiteSpace(zpl))
        {
            return AiToolResult.Error("Parameter 'zpl' is required.");
        }

        try
        {
            JsonArgHelpers.CheckZplSize(zpl);
            int dpmm = JsonArgHelpers.GetInt(arguments, "dpmm") ?? 8;
            int labelIndex = JsonArgHelpers.GetInt(arguments, "labelIndex") ?? -1;
            bool outlines = JsonArgHelpers.GetBool(arguments, "elementOutlines");

            ZplDocumentImportResult imported = ZplDocumentImport.FromZpl(zpl, dpmm, labelIndex);
            return AiEvidenceBuilder.BuildLabelEvidence(
                imported.Document,
                context,
                includeLabelJson: true,
                elementOutlines: outlines,
                extraWarnings: imported.Warnings);
        }
        catch (Exception ex)
        {
            return AiToolResult.Error(ex.Message);
        }
    }
}

internal sealed class CreateLabelTool : IAiTool
{
    public string Name => "create_label";

    public string Description =>
        "Create a new LabelForge label from dimensions/media or a built-in starter, optionally applying initial ops or elements. "
        + "Always returns the .lfl JSON, generated ZPL, Preflight findings, and rendered preview PNG.";

    public JsonObject InputSchema => JsonArgHelpers.ObjectSchema(
        new JsonObject
        {
            ["widthMm"] = JsonArgHelpers.Prop("number", "Label width in mm (default 100)."),
            ["heightMm"] = JsonArgHelpers.Prop("number", "Label height in mm (default 60)."),
            ["dpmm"] = JsonArgHelpers.Prop("integer", "Print density in dpmm: 8 (203 dpi), 12 (300 dpi), or 24 (600 dpi)."),
            ["mediaPartNumber"] = JsonArgHelpers.Prop("string", "Optional Zebra stock catalog part number."),
            ["starter"] = JsonArgHelpers.Prop("string", "Optional built-in starter name from list_starters."),
            ["textEncoding"] = JsonArgHelpers.Prop("string", "Optional 'Utf8' (default) or 'Legacy850'."),
            ["elements"] = new JsonObject { ["type"] = "array", ["description"] = "Optional array of element JSON objects (each with '$type')." },
            ["ops"] = new JsonObject { ["type"] = "array", ["description"] = "Optional DocumentOps array applied after creation." },
            ["elementOutlines"] = JsonArgHelpers.Prop("boolean", "Draw numbered bounding boxes on the returned preview PNG."),
        });

    public AiToolResult Execute(JsonObject arguments, AiToolContext context)
    {
        try
        {
            int dpmm = JsonArgHelpers.GetInt(arguments, "dpmm") ?? 8;
            if (dpmm is not (8 or 12 or 24))
            {
                return AiToolResult.Error("Parameter 'dpmm' must be 8, 12, or 24.");
            }

            LabelDocument doc;
            if (JsonArgHelpers.GetString(arguments, "starter") is { Length: > 0 } starterName)
            {
                StarterLabel? starter = StarterCatalog.All.FirstOrDefault(s =>
                    string.Equals(s.Name, starterName.Trim(), StringComparison.OrdinalIgnoreCase));
                if (starter is null)
                {
                    return AiToolResult.Error($"Unknown starter '{starterName}'. Call list_starters to see available names.");
                }

                doc = starter.Create(dpmm);
            }
            else
            {
                doc = new LabelDocument
                {
                    WidthMm = JsonArgHelpers.GetDouble(arguments, "widthMm") ?? 100,
                    HeightMm = JsonArgHelpers.GetDouble(arguments, "heightMm") ?? 60,
                    Dpmm = dpmm,
                };
            }

            var ops = new List<DocumentOp>();
            string? media = JsonArgHelpers.GetString(arguments, "mediaPartNumber");
            string? encoding = JsonArgHelpers.GetString(arguments, "textEncoding");
            if (!string.IsNullOrWhiteSpace(media) || !string.IsNullOrWhiteSpace(encoding))
            {
                ops.Add(new DocumentOp { Op = "set_label", MediaPartNumber = media, TextEncoding = encoding });
            }

            if (arguments.TryGetPropertyValue("elements", out JsonNode? elemNode) && elemNode is JsonArray elemArr)
            {
                foreach (JsonNode? item in elemArr)
                {
                    if (item is JsonObject elemObj)
                    {
                        ops.Add(new DocumentOp { Op = "add", Element = (JsonObject)elemObj.DeepClone() });
                    }
                }
            }

            if (arguments.TryGetPropertyValue("ops", out JsonNode? opsNode) && opsNode is JsonArray opsArr)
            {
                ops.AddRange(DocumentOps.ParseOps(opsArr.ToJsonString()));
            }

            IReadOnlyList<Guid> createdIds = [];
            // Runs with no ops too: Apply loads the document, which rejects bad dimensions.
            DocumentOpsResult res = DocumentOps.Apply(doc, ops);
            if (!res.Success)
            {
                return BuildOpErrorResult(res.Errors);
            }

            doc = res.Document;
            createdIds = res.CreatedElementIds;

            bool outlines = JsonArgHelpers.GetBool(arguments, "elementOutlines");
            return AiEvidenceBuilder.BuildLabelEvidence(doc, context, includeLabelJson: true, elementOutlines: outlines, createdIds: createdIds);
        }
        catch (Exception ex)
        {
            return AiToolResult.Error(ex.Message);
        }
    }

    internal static AiToolResult BuildOpErrorResult(IReadOnlyList<DocumentOpError> errors)
    {
        var arr = new JsonArray();
        foreach (DocumentOpError e in errors)
        {
            arr.Add(new JsonObject
            {
                ["opIndex"] = e.OpIndex,
                ["op"] = e.Op,
                ["message"] = e.Message,
            });
        }

        return AiToolResult.Error("One or more operations failed; document was left unchanged.", new JsonObject { ["opErrors"] = arr });
    }
}

internal sealed class EditLabelTool : IAiTool
{
    public string Name => "edit_label";

    public string Description =>
        "Apply an atomic list of DocumentOps (add, update, remove, move, resize, rotate, align, distribute, group, ungroup, set_label, set_sample) "
        + "to an inline .lfl label or an allowed .lfl file path. Always returns updated label JSON, ZPL, Preflight findings, and preview PNG.";

    public JsonObject InputSchema => JsonArgHelpers.ObjectSchema(
        new JsonObject
        {
            ["label"] = new JsonObject { ["description"] = "Inline .lfl JSON object or string." },
            ["path"] = JsonArgHelpers.Prop("string", "Allowed .lfl file path (alternative to inline label)."),
            ["ops"] = new JsonObject { ["type"] = "array", ["description"] = "Ordered list of DocumentOps applied atomically." },
            ["save"] = JsonArgHelpers.Prop("boolean", "When true and 'path' was provided, atomically write the updated .lfl back to 'path'."),
            ["elementOutlines"] = JsonArgHelpers.Prop("boolean", "Draw numbered element boxes on the returned preview PNG."),
        },
        "ops");

    public AiToolResult Execute(JsonObject arguments, AiToolContext context)
    {
        try
        {
            LabelDocument doc = JsonArgHelpers.LoadDocumentFromArgs(arguments, context);
            if (!arguments.TryGetPropertyValue("ops", out JsonNode? opsNode) || opsNode is not JsonArray opsArr)
            {
                return AiToolResult.Error("Parameter 'ops' must be a JSON array of operations.");
            }

            IReadOnlyList<DocumentOp> ops = DocumentOps.ParseOps(opsArr.ToJsonString());
            DocumentOpsResult res = DocumentOps.Apply(doc, ops);
            if (!res.Success)
            {
                return CreateLabelTool.BuildOpErrorResult(res.Errors);
            }

            if (JsonArgHelpers.GetBool(arguments, "save") &&
                JsonArgHelpers.GetString(arguments, "path") is { Length: > 0 } path)
            {
                string resolved = context.ResolveAllowedPath(path);
                AtomicFile.WriteAllText(resolved, LabelDocumentJson.Serialize(res.Document));
            }

            bool outlines = JsonArgHelpers.GetBool(arguments, "elementOutlines");
            return AiEvidenceBuilder.BuildLabelEvidence(
                res.Document, context, includeLabelJson: true, elementOutlines: outlines, createdIds: res.CreatedElementIds);
        }
        catch (Exception ex)
        {
            return AiToolResult.Error(ex.Message);
        }
    }
}

internal sealed class LabelToZplTool : IAiTool
{
    public string Name => "label_to_zpl";

    public string Description => "Generate exact printable ZPL from a LabelForge .lfl document (identical to File > Export ZPL).";

    public JsonObject InputSchema => JsonArgHelpers.ObjectSchema(
        new JsonObject
        {
            ["label"] = new JsonObject { ["description"] = "Inline .lfl JSON object or string." },
            ["path"] = JsonArgHelpers.Prop("string", "Allowed .lfl file path."),
        });

    public AiToolResult Execute(JsonObject arguments, AiToolContext context)
    {
        try
        {
            LabelDocument doc = JsonArgHelpers.LoadDocumentFromArgs(arguments, context);
            var generator = new ZplGenerator();
            string zpl = generator.Generate(doc);
            var warnings = new JsonArray(generator.LastRun.Warnings.Select(w => (JsonNode)JsonValue.Create(w)!).ToArray());
            return AiToolResult.Ok(new JsonObject { ["zpl"] = zpl, ["warnings"] = warnings });
        }
        catch (Exception ex)
        {
            return AiToolResult.Error(ex.Message);
        }
    }
}

internal sealed class VerifyBarcodesTool : IAiTool
{
    public string Name => "verify_barcodes";

    public string Description =>
        "Decode every barcode and 2D symbol in a label's offline rendered bitmap using ZXing.Net to catch clipping, overlap, and payload mismatches. "
        + BarcodeDecodeCheck.ScopeNote;

    public JsonObject InputSchema => JsonArgHelpers.ObjectSchema(
        new JsonObject
        {
            ["label"] = new JsonObject { ["description"] = "Inline .lfl JSON object or string." },
            ["path"] = JsonArgHelpers.Prop("string", "Allowed .lfl file path."),
        });

    public AiToolResult Execute(JsonObject arguments, AiToolContext context)
    {
        try
        {
            LabelDocument doc = JsonArgHelpers.LoadDocumentFromArgs(arguments, context);
            BarcodeDecodeReport report = BarcodeDecodeCheck.Run(doc, context.Renderer);
            var items = new JsonArray();
            foreach (BarcodeDecodeItem item in report.Items)
            {
                items.Add(new JsonObject
                {
                    ["elementId"] = item.ElementId.ToString(),
                    ["elementName"] = item.ElementName,
                    ["symbology"] = item.Symbology,
                    ["expectedPayload"] = BarcodeDecodeCheck.FormatDecodedPayload(item.ExpectedPayload),
                    ["decodedPayload"] = item.DecodedPayload is null ? null : BarcodeDecodeCheck.FormatDecodedPayload(item.DecodedPayload),
                    ["succeeded"] = item.Succeeded,
                    ["payloadMatches"] = item.PayloadMatches,
                    ["message"] = item.Message,
                });
            }

            return AiToolResult.Ok(new JsonObject
            {
                ["allPassed"] = report.AllPassed,
                ["summary"] = report.Summary,
                ["scopeNote"] = BarcodeDecodeCheck.ScopeNote,
                ["items"] = items,
                ["findings"] = AiEvidenceBuilder.SerializeFindings(report.Findings),
            });
        }
        catch (Exception ex)
        {
            return AiToolResult.Error(ex.Message);
        }
    }
}

internal sealed class FillTemplateTool : IAiTool
{
    public string Name => "fill_template";

    public string Description =>
        "Substitute external template markers in a .lfl label with a key-value map, validate the filled label, and return its ZPL and findings.";

    public JsonObject InputSchema => JsonArgHelpers.ObjectSchema(
        new JsonObject
        {
            ["label"] = new JsonObject { ["description"] = "Inline .lfl JSON object or string." },
            ["path"] = JsonArgHelpers.Prop("string", "Allowed .lfl file path."),
            ["values"] = new JsonObject { ["type"] = "object", ["description"] = "Map of variable names to replacement strings." },
        },
        "values");

    public AiToolResult Execute(JsonObject arguments, AiToolContext context)
    {
        try
        {
            LabelDocument doc = JsonArgHelpers.LoadDocumentFromArgs(arguments, context);
            if (!arguments.TryGetPropertyValue("values", out JsonNode? valNode) || valNode is not JsonObject valObj)
            {
                return AiToolResult.Error("Parameter 'values' must be a JSON object of string key-value pairs.");
            }

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, JsonNode?> kv in valObj)
            {
                map[kv.Key] = kv.Value?.ToString() ?? string.Empty;
            }

            LabelDocument filled = CsvBatchEngine.FillDocument(doc, map);
            string zpl = PrintJob.Build(filled, DateTime.Now).Zpl;
            IReadOnlyList<LabelFinding> findings = LabelChecks.Run(filled);

            return AiToolResult.Ok(new JsonObject
            {
                ["zpl"] = zpl,
                ["findings"] = AiEvidenceBuilder.SerializeFindings(findings),
            });
        }
        catch (Exception ex)
        {
            return AiToolResult.Error(ex.Message);
        }
    }
}

internal sealed class FillFromCsvTool : IAiTool
{
    public string Name => "fill_from_csv";

    public string Description =>
        "Validate every row of a CSV file (or inline CSV text) against a .lfl template before emitting a batch ZPL stream. "
        + "If any row has errors, returns per-row diagnostics and empty ZPL.";

    public JsonObject InputSchema => JsonArgHelpers.ObjectSchema(
        new JsonObject
        {
            ["label"] = new JsonObject { ["description"] = "Inline .lfl JSON object or string." },
            ["path"] = JsonArgHelpers.Prop("string", "Allowed .lfl file path."),
            ["csvPath"] = JsonArgHelpers.Prop("string", "Allowed CSV file path."),
            ["csvText"] = JsonArgHelpers.Prop("string", "Inline CSV text (alternative to csvPath)."),
            ["copies"] = JsonArgHelpers.Prop("integer", "Optional copy count override per row."),
        });

    public AiToolResult Execute(JsonObject arguments, AiToolContext context)
    {
        try
        {
            LabelDocument doc = JsonArgHelpers.LoadDocumentFromArgs(arguments, context);
            CsvTable table;
            if (JsonArgHelpers.GetString(arguments, "csvPath") is { Length: > 0 } csvPath)
            {
                string resolved = context.ResolveAllowedPath(csvPath);
                table = CsvTable.LoadFile(resolved);
            }
            else if (JsonArgHelpers.GetString(arguments, "csvText") is { Length: > 0 } csvText)
            {
                table = CsvTable.Parse(csvText);
            }
            else
            {
                return AiToolResult.Error("Provide either 'csvPath' or 'csvText'.");
            }

            CsvBatchResult batch = CsvBatchEngine.BuildBatch(doc, table, JsonArgHelpers.GetInt(arguments, "copies"));
            var badRows = new JsonArray();
            foreach (CsvRowResult r in batch.FailingRows)
            {
                var msgs = new JsonArray();
                foreach (string e in r.Errors) msgs.Add(e);
                foreach (LabelFinding f in r.Findings.Where(x => x.Severity == FindingSeverity.Error)) msgs.Add($"[{f.Code}] {f.Message}");
                badRows.Add(new JsonObject
                {
                    ["recordIndex"] = r.RecordIndex,
                    ["lineNumber"] = r.LineNumber,
                    ["errors"] = msgs,
                });
            }

            var payload = new JsonObject
            {
                ["success"] = batch.Success,
                ["totalRows"] = batch.TotalRows,
                ["totalLabels"] = batch.TotalLabels,
                ["zpl"] = batch.Zpl,
                ["failingRows"] = badRows,
            };

            return batch.Success
                ? AiToolResult.Ok(payload)
                : AiToolResult.Error("CSV batch validation failed; no ZPL was generated.", payload);
        }
        catch (Exception ex)
        {
            return AiToolResult.Error(ex.Message);
        }
    }
}

internal sealed class SearchMediaTool : IAiTool
{
    public string Name => "search_media";

    public string Description => "Search LabelForge's embedded Zebra stock media catalog (797 specs) and read-only user presets by part number, material, or size.";

    public JsonObject InputSchema => JsonArgHelpers.ObjectSchema(
        new JsonObject
        {
            ["query"] = JsonArgHelpers.Prop("string", "Search text (part number, material, or size such as '100' or '4x6')."),
            ["limit"] = JsonArgHelpers.Prop("integer", "Maximum matches to return (default 20, max 100)."),
        },
        "query");

    public AiToolResult Execute(JsonObject arguments, AiToolContext context)
    {
        string query = JsonArgHelpers.GetString(arguments, "query") ?? string.Empty;
        int limit = Math.Clamp(JsonArgHelpers.GetInt(arguments, "limit") ?? 20, 1, 100);

        var matches = new List<StockMedia>();
        if (context.UserMediaStore is not null)
        {
            matches.AddRange(context.UserMediaStore.Load().Where(m => Matches(m, query)));
        }

        matches.AddRange(StockCatalog.Search(query));

        var arr = new JsonArray();
        foreach (StockMedia m in matches.Take(limit))
        {
            arr.Add(new JsonObject
            {
                ["partNumber"] = m.PartNumber,
                ["material"] = m.Material,
                ["widthMm"] = m.WidthMm,
                ["heightMm"] = m.HeightMm,
                ["sizeText"] = m.SizeText,
                ["radiusMm"] = m.RadiusMm,
                ["continuous"] = m.Continuous,
                ["across"] = m.Across,
                ["gapMm"] = m.GapMm,
                ["isUserDefined"] = m.IsUserDefined,
            });
        }

        return AiToolResult.Ok(new JsonObject { ["count"] = arr.Count, ["results"] = arr });
    }

    private static bool Matches(StockMedia m, string query) =>
        string.IsNullOrWhiteSpace(query) ||
        m.PartNumber.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        m.Material.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        m.SizeText.Contains(query, StringComparison.OrdinalIgnoreCase);
}

internal sealed class ListStartersTool : IAiTool
{
    public string Name => "list_starters";

    public string Description => "List all built-in LabelForge starter label templates with names, sizes, and summaries.";

    public JsonObject InputSchema => JsonArgHelpers.ObjectSchema(new JsonObject());

    public AiToolResult Execute(JsonObject arguments, AiToolContext context)
    {
        var arr = new JsonArray();
        foreach (StarterLabel s in StarterCatalog.All)
        {
            arr.Add(new JsonObject
            {
                ["name"] = s.Name,
                ["summary"] = s.Summary,
                ["widthMm"] = s.WidthMm,
                ["heightMm"] = s.HeightMm,
                ["sizeText"] = s.SizeText,
            });
        }

        return AiToolResult.Ok(new JsonObject { ["starters"] = arr });
    }
}

internal sealed class GetSchemaTool : IAiTool
{
    public string Name => "get_schema";

    public string Description => "Return the JSON Schema for LabelForge .lfl documents and every element type (with units in dots, mm, and dpmm).";

    public JsonObject InputSchema => JsonArgHelpers.ObjectSchema(new JsonObject());

    public AiToolResult Execute(JsonObject arguments, AiToolContext context) =>
        AiToolResult.Ok(new JsonObject { ["schema"] = LabelSchema.Build() });
}

internal sealed class SaveLabelTool : IAiTool
{
    public string Name => "save_label";

    public string Description =>
        "Atomically save a LabelForge .lfl document inside an allowed workspace root, with optional companion .zpl, .png, and .pdf exports.";

    public JsonObject InputSchema => JsonArgHelpers.ObjectSchema(
        new JsonObject
        {
            ["label"] = new JsonObject { ["description"] = "Inline .lfl JSON object or string." },
            ["path"] = JsonArgHelpers.Prop("string", "Target .lfl output path inside an allowed root."),
            ["exportZpl"] = JsonArgHelpers.Prop("boolean", "Also write a sibling .zpl file."),
            ["exportPng"] = JsonArgHelpers.Prop("boolean", "Also write a sibling .png preview."),
            ["exportPdf"] = JsonArgHelpers.Prop("boolean", "Also write an exact-physical-size sibling .pdf."),
        },
        "label", "path");

    public AiToolResult Execute(JsonObject arguments, AiToolContext context)
    {
        try
        {
            string? path = JsonArgHelpers.GetString(arguments, "path");
            if (string.IsNullOrWhiteSpace(path))
            {
                return AiToolResult.Error("Parameter 'path' is required.");
            }

            if (!arguments.TryGetPropertyValue("label", out JsonNode? labelNode) || labelNode is null)
            {
                return AiToolResult.Error("Parameter 'label' is required.");
            }

            string json = labelNode is JsonValue v && v.TryGetValue(out string? s) ? s : labelNode.ToJsonString();
            LabelDocument doc = LabelDocumentJson.Deserialize(json);
            string resolvedLfl = context.ResolveAllowedPath(path);

            string lflText = LabelDocumentJson.Serialize(doc);
            string? zplPath = null;
            byte[]? zplBytes = null;
            if (JsonArgHelpers.GetBool(arguments, "exportZpl"))
            {
                zplPath = Path.ChangeExtension(resolvedLfl, ".zpl");
                string zpl = new ZplGenerator().Generate(doc);
                zplBytes = ZplTextFile.ToBytes(zpl);
            }

            bool wantPng = JsonArgHelpers.GetBool(arguments, "exportPng");
            bool wantPdf = JsonArgHelpers.GetBool(arguments, "exportPdf");
            byte[]? pngBytes = null;
            byte[]? pdfBytes = null;
            if (wantPng || wantPdf)
            {
                string previewZpl = new ZplGenerator().GenerateExportImage(doc);
                previewZpl = new TemplateSubstitutor(doc.Markers).Substitute(
                    previewZpl, inner => VariableValues.ForPreview(doc, inner, DateTime.Now));
                RenderResult render = context.Renderer.Render(previewZpl, doc.WidthMm, doc.HeightMm, doc.Dpmm);
                if (render.Png.Length == 0)
                {
                    return AiToolResult.Error("Label rendered empty; PNG/PDF export skipped.");
                }

                if (wantPng)
                {
                    pngBytes = render.Png;
                }

                if (wantPdf)
                {
                    pdfBytes = PdfExporter.FromPng(render.Png, doc.WidthMm, doc.HeightMm, doc.EffectiveCornerRadiusMm);
                }
            }

            string? dir = Path.GetDirectoryName(resolvedLfl);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            AtomicFile.WriteAllText(resolvedLfl, lflText);
            var written = new JsonArray { resolvedLfl };

            if (zplPath is not null && zplBytes is not null)
            {
                AtomicFile.WriteAllBytes(zplPath, zplBytes);
                written.Add(zplPath);
            }

            if (pngBytes is not null)
            {
                string pngPath = Path.ChangeExtension(resolvedLfl, ".png");
                AtomicFile.WriteAllBytes(pngPath, pngBytes);
                written.Add(pngPath);
            }

            if (pdfBytes is not null)
            {
                string pdfPath = Path.ChangeExtension(resolvedLfl, ".pdf");
                AtomicFile.WriteAllBytes(pdfPath, pdfBytes);
                written.Add(pdfPath);
            }

            return AiToolResult.Ok(new JsonObject { ["writtenFiles"] = written });
        }
        catch (Exception ex)
        {
            return AiToolResult.Error(ex.Message);
        }
    }
}
