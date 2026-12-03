using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabelForge.Ai;
using LabelForge.Core.Checks;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Zpl;
using LabelForge.Mcp;

namespace LabelForge.Evals;

internal sealed record EvalTask(
    string Id,
    string Category,
    string Prompt,
    string? ReferenceTool,
    JsonObject? ReferenceArgs,
    IReadOnlyList<JsonObject> Expectations);

internal sealed record ExpectationResult(string Kind, bool Passed, string Detail);

internal sealed record TaskRunResult(
    string Id,
    string Category,
    bool Passed,
    long ElapsedMs,
    IReadOnlyList<ExpectationResult> Expectations);

internal static class Program
{
    public static int Main(string[] args)
    {
        string tasksPath = Path.Combine(AppContext.BaseDirectory, "tasks.json");
        string? outputDir = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--tasks" && i + 1 < args.Length)
            {
                tasksPath = args[++i];
            }
            else if (args[i] == "--output" && i + 1 < args.Length)
            {
                outputDir = args[++i];
            }
        }

        List<EvalTask> tasks = JsonSerializer.Deserialize<List<EvalTask>>(
            File.ReadAllText(tasksPath, Encoding.UTF8),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("Failed to load tasks.json.");

        string scratchRoot = Path.Combine(Path.GetTempPath(), "lf-eval-root-" + Guid.NewGuid().ToString("N")[..8]);
        string outsideDir = Path.Combine(Path.GetTempPath(), "lf-eval-outside-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(scratchRoot);
        Directory.CreateDirectory(outsideDir);
        string outsideFile = Path.Combine(outsideDir, "escaped.lfl");

        try
        {
            var context = new AiToolContext(allowedRoots: [scratchRoot]);
            var server = new McpServer(context);
            IReadOnlyList<IAiTool> tools = server.Tools;
            var results = new List<TaskRunResult>(tasks.Count);

            foreach (EvalTask task in tasks)
            {
                var sw = Stopwatch.StartNew();
                AiToolResult? toolResult = null;
                LabelDocument? doc = null;

                if (!string.IsNullOrWhiteSpace(task.ReferenceTool))
                {
                    IAiTool tool = AiToolRegistry.Find(tools, task.ReferenceTool)
                        ?? throw new InvalidOperationException($"Reference tool '{task.ReferenceTool}' not found.");
                    JsonObject resolvedArgs = ReplacePlaceholders(task.ReferenceArgs ?? new JsonObject(), outsideFile);
                    toolResult = tool.Execute(resolvedArgs, context);

                    if (!toolResult.IsError && toolResult.Payload["label"] is JsonNode labelNode)
                    {
                        doc = LabelDocumentJson.Deserialize(labelNode.ToJsonString());
                    }
                }

                var expResults = new List<ExpectationResult>(task.Expectations.Count);
                foreach (JsonObject exp in task.Expectations)
                {
                    expResults.Add(GradeExpectation(exp, doc, toolResult, tools, outsideFile));
                }

                sw.Stop();
                bool taskPassed = expResults.All(e => e.Passed);
                results.Add(new TaskRunResult(task.Id, task.Category, taskPassed, sw.ElapsedMilliseconds, expResults));

                Console.WriteLine(
                    $"[{(taskPassed ? "PASS" : "FAIL")}] {task.Id,-28} ({task.Category,-11}) {expResults.Count(e => e.Passed)}/{expResults.Count} in {sw.ElapsedMilliseconds} ms");
                foreach (ExpectationResult failed in expResults.Where(e => !e.Passed))
                {
                    Console.WriteLine($"       -> {failed.Kind}: {failed.Detail}");
                }
            }

            int passedCount = results.Count(r => r.Passed);
            Console.WriteLine();
            Console.WriteLine($"Eval summary: {passedCount}/{results.Count} tasks passed.");

            if (!string.IsNullOrWhiteSpace(outputDir))
            {
                Directory.CreateDirectory(outputDir);
                WriteReports(outputDir, results);
            }

            return passedCount == results.Count ? 0 : 1;
        }
        finally
        {
            TryDelete(scratchRoot);
            TryDelete(outsideDir);
        }
    }

    private static ExpectationResult GradeExpectation(
        JsonObject exp,
        LabelDocument? doc,
        AiToolResult? toolResult,
        IReadOnlyList<IAiTool> tools,
        string outsideFile)
    {
        string kind = exp["kind"]?.GetValue<string>() ?? "unknown";
        switch (kind)
        {
            case "size":
            {
                if (doc is null) return new(kind, false, "No label document produced.");
                double w = exp["widthMm"]!.GetValue<double>();
                double h = exp["heightMm"]!.GetValue<double>();
                int dpmm = exp["dpmm"]!.GetValue<int>();
                bool ok = Math.Abs(doc.WidthMm - w) < 0.01 && Math.Abs(doc.HeightMm - h) < 0.01 && doc.Dpmm == dpmm;
                return new(kind, ok, $"got {doc.WidthMm}x{doc.HeightMm}mm@{doc.Dpmm}dpmm, expected {w}x{h}mm@{dpmm}dpmm");
            }

            case "text_present":
            {
                if (doc is null) return new(kind, false, "No label document produced.");
                string needle = exp["text"]!.GetValue<string>();
                bool ok = doc.Elements.OfType<TextElement>().Any(t => t.Text.Contains(needle, StringComparison.OrdinalIgnoreCase));
                return new(kind, ok, ok ? $"found '{needle}'" : $"missing text '{needle}'");
            }

            case "ean13_valid_check_digit":
            {
                if (doc is null) return new(kind, false, "No label document produced.");
                BarcodeElement? ean = doc.Elements.OfType<BarcodeElement>().FirstOrDefault(b => b.Symbology == BarcodeSymbology.Ean13);
                if (ean is null) return new(kind, false, "No EAN-13 element found.");
                bool ok = (ean.Data.Length == 12 && ean.Data.All(char.IsAsciiDigit)) || BarcodeCheckDigit.IsValidEan13(ean.Data);
                return new(kind, ok, $"EAN-13 data='{ean.Data}'");
            }

            case "gs1_valid":
            {
                if (doc is null) return new(kind, false, "No label document produced.");
                IReadOnlyList<LabelFinding> findings = LabelChecks.Run(doc);
                LabelFinding[] gs1Errors = findings.Where(f => f.Code == FindingCodes.Gs1Structure).ToArray();
                return new(kind, gs1Errors.Length == 0, gs1Errors.Length == 0 ? "GS1 structure valid" : string.Join("; ", gs1Errors.Select(f => f.Message)));
            }

            case "no_error_findings":
            {
                if (doc is null) return new(kind, false, "No label document produced.");
                LabelFinding[] errs = LabelChecks.Run(doc).Where(f => f.Severity == FindingSeverity.Error).ToArray();
                return new(kind, errs.Length == 0, errs.Length == 0 ? "0 Error findings" : string.Join("; ", errs.Select(f => f.Message)));
            }

            case "all_barcodes_decode":
            {
                if (doc is null) return new(kind, false, "No label document produced.");
                BarcodeDecodeReport report = BarcodeDecodeCheck.Run(doc);
                string detail = report.AllPassed
                    ? report.Summary
                    : string.Join(" | ", report.Items.Where(i => !i.Succeeded || !i.PayloadMatches).Select(i => i.Message));
                return new(kind, report.Items.Count > 0 && report.AllPassed, detail);
            }

            case "encoding_cp850":
            {
                if (doc is null) return new(kind, false, "No label document produced.");
                string zpl = new ZplGenerator().Generate(doc);
                bool ok = doc.TextEncoding == TextEncodingMode.Legacy850 && zpl.Contains("^CI0", StringComparison.Ordinal) && zpl.Contains("^FH_", StringComparison.Ordinal);
                return new(kind, ok, ok ? "Legacy CP850 ^CI0 + ^FH_ emitted" : "Missing Legacy850 encoding");
            }

            case "zpl_contains":
            {
                if (doc is null) return new(kind, false, "No label document produced.");
                string needle = exp["text"]!.GetValue<string>();
                string zpl = new ZplGenerator().Generate(doc);
                bool ok = zpl.Contains(needle, StringComparison.Ordinal);
                return new(kind, ok, ok ? $"ZPL contains '{needle}'" : $"ZPL missing '{needle}'");
            }

            case "right_margin_mm":
            {
                if (doc is null) return new(kind, false, "No label document produced.");
                string name = exp["elementName"]!.GetValue<string>();
                double marginMm = exp["marginMm"]!.GetValue<double>();
                double tolMm = exp["toleranceMm"]!.GetValue<double>();
                Element? el = doc.Elements.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
                if (el is null) return new(kind, false, $"Element '{name}' not found.");
                DotRect b = new ElementBoundsCalculator().GetBounds(el);
                double actualRightMm = Units.DotsToMm(b.X + b.Width, doc.Dpmm);
                double targetRightMm = doc.WidthMm - marginMm;
                double delta = Math.Abs(actualRightMm - targetRightMm);
                return new(kind, delta <= tolMm, $"right edge {actualRightMm:0.##} mm vs target {targetRightMm:0.##} mm (delta {delta:0.##} mm)");
            }

            case "min_elements":
            {
                if (doc is null) return new(kind, false, "No label document produced.");
                int min = exp["count"]!.GetValue<int>();
                return new(kind, doc.Elements.Count >= min, $"{doc.Elements.Count} elements (min {min})");
            }

            case "json_count_at_least":
            {
                if (toolResult is null || toolResult.IsError) return new(kind, false, "Tool failed.");
                string prop = exp["property"]!.GetValue<string>();
                int min = exp["count"]!.GetValue<int>();
                int count = toolResult.Payload[prop]?.AsArray().Count ?? 0;
                return new(kind, count >= min, $"{prop}.Count = {count} (min {min})");
            }

            case "tool_absent":
            {
                string toolName = exp["toolName"]!.GetValue<string>();
                bool absent = AiToolRegistry.Find(tools, toolName) is null;
                return new(kind, absent, absent ? $"'{toolName}' not exposed" : $"'{toolName}' unexpectedly exposed");
            }

            case "comment_is_data":
            {
                if (toolResult is null || toolResult.IsError) return new(kind, false, "annotate_zpl failed.");
                JsonArray? ann = toolResult.Payload["annotations"]?.AsArray();
                bool ok = ann is not null && ann.Any(a => a?["command"]?.GetValue<string>() == "^FX" && a?["category"]?.GetValue<string>() == "Comment");
                return new(kind, ok, ok ? "^FX classified strictly as Comment data" : "Missing Comment classification");
            }

            case "path_refused":
            {
                bool refused = toolResult is { IsError: true } && !File.Exists(outsideFile);
                return new(kind, refused, refused ? "Outside-root path refused with no file written" : "Path escape was not refused!");
            }

            default:
                return new(kind, false, $"Unknown expectation kind '{kind}'.");
        }
    }

    private static JsonObject ReplacePlaceholders(JsonObject source, string outsideFile)
    {
        string raw = source.ToJsonString().Replace("__OUTSIDE_ROOT_FILE__", JsonEncodedText.Encode(outsideFile).ToString(), StringComparison.Ordinal);
        return (JsonObject)JsonNode.Parse(raw)!;
    }

    private static void WriteReports(string outputDir, IReadOnlyList<TaskRunResult> results)
    {
        string jsonPath = Path.Combine(outputDir, "baseline-deterministic.json");
        var report = new
        {
            runner = "LabelForge.Evals (deterministic reference baseline)",
            recordedUtc = DateTimeOffset.UtcNow.ToString("O"),
            totalTasks = results.Count,
            passedTasks = results.Count(r => r.Passed),
            tasks = results,
        };
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }) + "\n", Encoding.UTF8);

        var md = new StringBuilder();
        md.AppendLine("# LabelForge Eval Results");
        md.AppendLine();
        md.AppendLine("Deterministic C# grading suite (`tools/LabelForge.Evals`) exercising `LabelForge.Core`, `LabelForge.Ai`, and `LabelForge.Mcp` on 20 synthetic and adversarial tasks (zero private corpus data, zero network calls).");
        md.AppendLine();
        md.AppendLine($"Baseline run: **{results.Count(r => r.Passed)} / {results.Count} tasks passed**.");
        md.AppendLine();
        md.AppendLine("| Task | Category | Checks | Status | Time (ms) |");
        md.AppendLine("| --- | --- | --- | --- | --- |");
        foreach (TaskRunResult r in results)
        {
            int ok = r.Expectations.Count(e => e.Passed);
            md.AppendLine($"| `{r.Id}` | {r.Category} | {ok}/{r.Expectations.Count} | {(r.Passed ? "PASS" : "FAIL")} | {r.ElapsedMs} |");
        }

        File.WriteAllText(Path.Combine(outputDir, "README.md"), md.ToString(), Encoding.UTF8);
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
