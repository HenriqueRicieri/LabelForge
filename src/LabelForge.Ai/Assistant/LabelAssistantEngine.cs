using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using LabelForge.Core.Checks;
using LabelForge.Core.Editing;
using LabelForge.Core.Export;
using LabelForge.Core.Io;
using LabelForge.Core.Model;

namespace LabelForge.Ai.Assistant;

/// <summary>Transparent summary of what a single assistant request will transmit.</summary>
public sealed record AssistantDisclosureInfo(
    int LabelJsonBytes,
    bool IncludesSampleValues,
    bool HasAttachedImage,
    string ProviderName,
    string ModelId,
    string Summary);

/// <summary>Proposed label edits ready for before/after preview and single-step Apply or Discard.</summary>
public sealed record AssistantProposal(
    IReadOnlyList<DocumentOp> Ops,
    IReadOnlyList<string> OpSummaries,
    LabelDocument ProposedDocument,
    byte[] BeforePng,
    byte[] AfterPng,
    IReadOnlyList<LabelFinding> Findings,
    long SourceEpoch);

/// <summary>Outcome of a single user prompt sent to the in-app assistant.</summary>
public sealed record AssistantTurnResult(
    bool Success,
    string ReplyText,
    string? ErrorMessage = null,
    bool WasCancelled = false,
    AssistantProposal? Proposal = null,
    int ToolCallsExecuted = 0,
    int InputTokens = 0,
    int OutputTokens = 0,
    IReadOnlyList<string>? ToolTrace = null);

/// <summary>Computes exact payload disclosure and optional sample-value redaction.</summary>
public static class AssistantDisclosure
{
    public static LabelDocument PrepareDocumentForAssistant(LabelDocument source, bool includeSampleValues)
    {
        ArgumentNullException.ThrowIfNull(source);
        LabelDocument copy = LabelDocumentJson.Deserialize(LabelDocumentJson.Serialize(source));
        if (!includeSampleValues)
        {
            RemoveSampleValues(copy);
        }

        return copy;
    }

    private static void RemoveSampleValues(LabelDocument copy)
    {
        copy.SampleValues.Clear();
        copy.SampleScenarios?.Clear();
    }

    public static AssistantDisclosureInfo Describe(
        LabelDocument document,
        bool includeSampleValues,
        bool hasAttachedImage,
        AiProviderKind provider,
        string modelId)
    {
        ArgumentNullException.ThrowIfNull(document);
        // Only the size is needed here, so the elements can stay shared with the open label.
        LabelDocument prepared = document;
        if (!includeSampleValues)
        {
            prepared = document.ShallowCopy();
            RemoveSampleValues(prepared);
        }

        int bytes = Encoding.UTF8.GetByteCount(LabelDocumentJson.Serialize(prepared));
        string sizeText = bytes >= 1024
            ? string.Format(CultureInfo.InvariantCulture, "{0:0.0} KB", bytes / 1024.0)
            : string.Format(CultureInfo.InvariantCulture, "{0} B", bytes);

        string sampleText = includeSampleValues
            ? "sample values included"
            : "sample values redacted";
        string imageText = hasAttachedImage ? "image attached" : "no image";
        string providerName = AiModelCatalog.DisplayName(provider);
        string summary = $"Sends: {sizeText} label JSON, {imageText}, {sampleText} ({providerName}: {modelId}).";

        return new AssistantDisclosureInfo(bytes, includeSampleValues, hasAttachedImage, providerName, modelId, summary);
    }
}

/// <summary>
/// Runs a bounded tool-use loop against an <see cref="IAiChatClient"/> over a cloned copy of
/// the open label. All edits stay proposed until the user clicks Apply.
/// </summary>
public sealed class LabelAssistantEngine
{
    public const int DefaultMaxToolRounds = 8;

    private const string ProposeEditToolName = "propose_edit";
    private const string InspectDraftToolName = "inspect_current_label";

    private static readonly HashSet<string> ReadOnlyToolNames = new(StringComparer.Ordinal)
    {
        "get_schema",
        "search_media",
        "list_starters",
        "check_zpl",
        "render_zpl",
        "annotate_zpl",
        "verify_barcodes",
    };

    private static readonly string SystemPrompt = """
        You are the opt-in LabelForge label design assistant.
        You help design, fix, and review Zebra ZPL labels through LabelForge's validated document model.

        Rules:
        - Every change is a proposal that the user previews (before/after) and applies or discards.
        - Call `propose_edit` with an array of `ops` (using the `get_schema` element types with PascalCase element properties such as `X`, `Y`, `Text`, `FontHeightDots`, and DocumentOps format: add, update, remove, move, resize, rotate, align, distribute, group, ungroup, set_label, set_sample).
        - Every `propose_edit` call returns the rendered label image and deterministic `findings`. Inspect those findings and fix any Error findings before finishing.
        - Respect locked elements; if an op fails, read `opErrors` and retry with corrected ops.
        - Never attempt to print, delete files, or send label data to external services.
        - Known offline preview limits: font 0 draws slightly lighter than a thermal printhead and bitmap fonts B/E/F/G/H use monospace approximations. Do not "fix" valid ZPL for renderer quirks.
        - Keep responses concise and concrete.
        """;

    private readonly AiToolContext _toolContext;
    private readonly IReadOnlyDictionary<string, IAiTool> _readOnlyTools;

    public LabelAssistantEngine(AiToolContext? toolContext = null)
    {
        _toolContext = toolContext ?? new AiToolContext();
        _readOnlyTools = AiToolRegistry.CreateDefaultTools()
            .Where(t => ReadOnlyToolNames.Contains(t.Name))
            .ToDictionary(t => t.Name, StringComparer.Ordinal);
    }

    public async Task<AssistantTurnResult> RunTurnAsync(
        IAiChatClient chatClient,
        string modelId,
        LabelDocument currentDocument,
        string userPrompt,
        bool includeSampleValues = false,
        bool includeLabelImage = false,
        long sourceEpoch = 1,
        LabelCheckOptions? checkOptions = null,
        int maxToolRounds = DefaultMaxToolRounds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chatClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        ArgumentNullException.ThrowIfNull(currentDocument);

        if (string.IsNullOrWhiteSpace(userPrompt))
        {
            return new AssistantTurnResult(false, string.Empty, "Enter a message for the assistant.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        LabelDocument workingDraft = AssistantDisclosure.PrepareDocumentForAssistant(currentDocument, includeSampleValues);
        string initialJson = LabelDocumentJson.Serialize(workingDraft);
        IReadOnlyList<LabelFinding> initialFindings = LabelChecks.Run(workingDraft, checkOptions);

        byte[]? initialImage = includeLabelImage
            ? RenderThumbnailPng(workingDraft)
            : null;

        var proposedOps = new List<DocumentOp>();
        var opSummaries = new List<string>();
        var toolTrace = new List<string>();
        IReadOnlyList<AiToolDefinition> tools = BuildToolDefinitions();

        var initialContextText = new StringBuilder();
        initialContextText.AppendLine("Current open label (.lfl JSON):");
        initialContextText.AppendLine(initialJson);
        if (initialFindings.Count > 0)
        {
            initialContextText.AppendLine();
            initialContextText.AppendLine($"Current findings ({initialFindings.Count}):");
            foreach (LabelFinding f in initialFindings)
            {
                initialContextText.AppendLine($"- [{f.Severity}] {f.Code}: {f.Message}");
            }
        }

        initialContextText.AppendLine();
        initialContextText.AppendLine("User request:");
        initialContextText.AppendLine(userPrompt.Trim());

        var messages = new List<AiChatMessage>
        {
            AiChatMessage.User(initialContextText.ToString(), initialImage),
        };

        int totalToolCalls = 0;
        int totalInputTokens = 0;
        int totalOutputTokens = 0;
        string finalReply = string.Empty;

        try
        {
            for (int round = 0; round < Math.Max(maxToolRounds, 1); round++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var request = new AiChatRequest(modelId, SystemPrompt, tools, messages);
                AiChatResponse response = await chatClient
                    .CompleteAsync(request, cancellationToken)
                    .ConfigureAwait(false);

                totalInputTokens += response.InputTokens;
                totalOutputTokens += response.OutputTokens;

                if (!string.IsNullOrWhiteSpace(response.Text))
                {
                    finalReply = response.Text;
                }

                messages.Add(AiChatMessage.Assistant(response.Text, response.ToolCalls));

                if (response.ToolCalls.Count == 0)
                {
                    break;
                }

                var outputs = new List<AiToolOutput>(response.ToolCalls.Count);
                foreach (AiToolCall call in response.ToolCalls)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    totalToolCalls++;
                    toolTrace.Add(call.Name);

                    AiToolOutput output = ExecuteToolCall(
                        call,
                        ref workingDraft,
                        proposedOps,
                        opSummaries,
                        checkOptions);
                    outputs.Add(output);
                }

                messages.Add(AiChatMessage.ToolResults(outputs));
            }
        }
        catch (OperationCanceledException)
        {
            return new AssistantTurnResult(
                Success: false,
                ReplyText: string.Empty,
                ErrorMessage: "Assistant request cancelled.",
                WasCancelled: true,
                Proposal: null,
                ToolCallsExecuted: totalToolCalls,
                InputTokens: totalInputTokens,
                OutputTokens: totalOutputTokens,
                ToolTrace: toolTrace);
        }
        catch (Exception ex)
        {
            return new AssistantTurnResult(
                Success: false,
                ReplyText: string.Empty,
                ErrorMessage: ex.Message,
                WasCancelled: false,
                Proposal: null,
                ToolCallsExecuted: totalToolCalls,
                InputTokens: totalInputTokens,
                OutputTokens: totalOutputTokens,
                ToolTrace: toolTrace);
        }

        AssistantProposal? proposal = null;
        if (proposedOps.Count > 0)
        {
            // Apply accumulated ops to the real currentDocument copy so Before/After thumbnails
            // reflect the user's actual sample values accurately without leaking them to the API.
            DocumentOpsResult verified = DocumentOps.Apply(currentDocument, proposedOps);
            LabelDocument finalProposed = verified.Success ? verified.Document : workingDraft;
            byte[] beforePng = RenderThumbnailPng(currentDocument);
            byte[] afterPng = RenderThumbnailPng(finalProposed);
            IReadOnlyList<LabelFinding> finalFindings = LabelChecks.Run(finalProposed, checkOptions);

            proposal = new AssistantProposal(
                Ops: proposedOps,
                OpSummaries: opSummaries,
                ProposedDocument: finalProposed,
                BeforePng: beforePng,
                AfterPng: afterPng,
                Findings: finalFindings,
                SourceEpoch: sourceEpoch);
        }

        if (string.IsNullOrWhiteSpace(finalReply) && proposal is not null)
        {
            finalReply = $"Prepared {proposal.Ops.Count} proposed edit(s). Review before/after and click Apply or Discard.";
        }

        return new AssistantTurnResult(
            Success: true,
            ReplyText: finalReply,
            ErrorMessage: null,
            WasCancelled: false,
            Proposal: proposal,
            ToolCallsExecuted: totalToolCalls,
            InputTokens: totalInputTokens,
            OutputTokens: totalOutputTokens,
            ToolTrace: toolTrace);
    }

    private AiToolOutput ExecuteToolCall(
        AiToolCall call,
        ref LabelDocument workingDraft,
        List<DocumentOp> proposedOps,
        List<string> opSummaries,
        LabelCheckOptions? checkOptions)
    {
        try
        {
            if (string.Equals(call.Name, ProposeEditToolName, StringComparison.Ordinal))
            {
                return ExecuteProposeEdit(call, ref workingDraft, proposedOps, opSummaries, checkOptions);
            }

            if (string.Equals(call.Name, InspectDraftToolName, StringComparison.Ordinal))
            {
                AiToolResult evidence = AiEvidenceBuilder.BuildLabelEvidence(
                    workingDraft,
                    _toolContext,
                    includeLabelJson: true,
                    elementOutlines: JsonArgHelpers.GetBool(call.Arguments, "element_outlines", false),
                    checkOptions: checkOptions);
                return new AiToolOutput(call.Id, call.Name, evidence.ToJsonString(), evidence.IsError, evidence.ImagePng);
            }

            if (_readOnlyTools.TryGetValue(call.Name, out IAiTool? tool))
            {
                AiToolResult result = tool.Execute(call.Arguments, _toolContext);
                return new AiToolOutput(call.Id, call.Name, result.ToJsonString(), result.IsError, result.ImagePng);
            }

            var err = new JsonObject { ["error"] = $"Unknown or disallowed tool '{call.Name}'." };
            return new AiToolOutput(call.Id, call.Name, err.ToJsonString(), IsError: true);
        }
        catch (Exception ex)
        {
            var err = new JsonObject { ["error"] = ex.Message };
            return new AiToolOutput(call.Id, call.Name, err.ToJsonString(), IsError: true);
        }
    }

    private AiToolOutput ExecuteProposeEdit(
        AiToolCall call,
        ref LabelDocument workingDraft,
        List<DocumentOp> proposedOps,
        List<string> opSummaries,
        LabelCheckOptions? checkOptions)
    {
        if (!call.Arguments.TryGetPropertyValue("ops", out JsonNode? opsNode) || opsNode is not JsonArray opsArr)
        {
            var err = new JsonObject { ["error"] = "Parameter 'ops' must be a JSON array of DocumentOp objects." };
            return new AiToolOutput(call.Id, call.Name, err.ToJsonString(), IsError: true);
        }

        IReadOnlyList<DocumentOp> parsed;
        try
        {
            parsed = DocumentOps.ParseOps(opsArr.ToJsonString());
        }
        catch (Exception ex)
        {
            var err = new JsonObject { ["error"] = $"Could not parse ops: {ex.Message}" };
            return new AiToolOutput(call.Id, call.Name, err.ToJsonString(), IsError: true);
        }

        if (parsed.Count == 0)
        {
            var err = new JsonObject { ["error"] = "Provide at least one op in 'ops'." };
            return new AiToolOutput(call.Id, call.Name, err.ToJsonString(), IsError: true);
        }

        DocumentOpsResult result = DocumentOps.Apply(workingDraft, parsed);
        if (!result.Success)
        {
            var errArr = new JsonArray();
            foreach (DocumentOpError e in result.Errors)
            {
                errArr.Add(new JsonObject
                {
                    ["opIndex"] = e.OpIndex,
                    ["op"] = e.Op,
                    ["message"] = e.Message,
                });
            }

            var errObj = new JsonObject
            {
                ["error"] = "One or more ops failed; draft was left unchanged.",
                ["opErrors"] = errArr,
            };
            return new AiToolOutput(call.Id, call.Name, errObj.ToJsonString(), IsError: true);
        }

        workingDraft = result.Document;
        proposedOps.AddRange(parsed);
        foreach (DocumentOp op in parsed)
        {
            opSummaries.Add(SummarizeOp(op));
        }

        bool outlines = JsonArgHelpers.GetBool(call.Arguments, "element_outlines", false);
        AiToolResult evidence = AiEvidenceBuilder.BuildLabelEvidence(
            workingDraft,
            _toolContext,
            includeLabelJson: false,
            elementOutlines: outlines,
            createdIds: result.CreatedElementIds,
            checkOptions: checkOptions);

        return new AiToolOutput(call.Id, call.Name, evidence.ToJsonString(), IsError: false, evidence.ImagePng);
    }

    private IReadOnlyList<AiToolDefinition> BuildToolDefinitions()
    {
        var defs = new List<AiToolDefinition>
        {
            new(
                ProposeEditToolName,
                "Apply atomic DocumentOps to the working draft label (never mutating the open label until the user clicks Apply). Returns the rendered PNG and deterministic check findings.",
                JsonArgHelpers.ObjectSchema(
                    new JsonObject
                    {
                        ["ops"] = new JsonObject
                        {
                            ["type"] = "array",
                            ["description"] = "List of DocumentOp objects (add, update, remove, move, resize, rotate, align, distribute, group, ungroup, set_label, set_sample).",
                            ["items"] = new JsonObject { ["type"] = "object" },
                        },
                        ["element_outlines"] = JsonArgHelpers.Prop("boolean", "Optional: draw numbered bounding boxes on the returned PNG."),
                    },
                    "ops")),
            new(
                InspectDraftToolName,
                "Inspect the current working draft label JSON, rendered PNG, and deterministic check findings.",
                JsonArgHelpers.ObjectSchema(
                    new JsonObject
                    {
                        ["element_outlines"] = JsonArgHelpers.Prop("boolean", "Optional: draw numbered bounding boxes on the returned PNG."),
                    })),
        };

        foreach (IAiTool tool in _readOnlyTools.Values)
        {
            defs.Add(new AiToolDefinition(tool.Name, tool.Description, tool.InputSchema));
        }

        return defs;
    }

    private byte[] RenderThumbnailPng(LabelDocument doc)
    {
        (byte[] full, _, _, _, _) = AiEvidenceBuilder.RenderPreviewPng(
            doc, _toolContext.Renderer, elementOutlines: false);
        (byte[] scaled, _, _, _) = AiEvidenceBuilder.DownscaleIfNeeded(full, 800);
        return scaled;
    }

    private static string SummarizeOp(DocumentOp op)
    {
        string kind = op.Op;
        if (op.Id is { } id)
        {
            string shortId = id.ToString("N")[..8];
            return $"{kind} ({shortId})";
        }

        if (string.Equals(kind, "add", StringComparison.OrdinalIgnoreCase) &&
            op.Element is JsonObject el &&
            el["$type"]?.GetValue<string>() is { Length: > 0 } typeName)
        {
            return $"add {typeName}";
        }

        if (string.Equals(kind, "set_label", StringComparison.OrdinalIgnoreCase))
        {
            return "set_label (dimensions/settings)";
        }

        return kind;
    }
}
