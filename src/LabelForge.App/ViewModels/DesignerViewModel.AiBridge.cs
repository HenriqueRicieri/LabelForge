using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LabelForge.Ai;
using LabelForge.Ai.Bridge;
using LabelForge.Core.Checks;
using LabelForge.Core.Editing;
using LabelForge.Core.Io;
using LabelForge.Core.Model;

namespace LabelForge.App.ViewModels;

public partial class DesignerViewModel : IAiBridgeTarget
{
    private readonly string? _aiBridgePipePrefix;
    private AiBridgeHost? _aiBridgeHost;
    private bool _canvasGestureActive;
    private bool _allowAiControl;

    /// <summary>Advances on document replacement, edit, undo and redo, even during coalescing.</summary>
    public long DocumentEpoch { get; private set; } = 1;

    /// <summary>True while a pointer drag, resize, rotate, or draw gesture is active on the canvas.</summary>
    public bool IsGestureActive => _canvasGestureActive || _drawingElement is not null || _gestureSession is not null;

    /// <summary>The named pipe this window listens on while <see cref="AllowAiControl"/> is enabled.</summary>
    public string? AiBridgePipeName => _aiBridgeHost?.PipeName;

    [ObservableProperty]
    public partial bool IsAiConnected { get; set; }

    /// <summary>Per-machine opt-in toggle (<c>Tools &gt; Allow AI control</c>). Off by default.</summary>
    public bool AllowAiControl
    {
        get => _allowAiControl;
        set
        {
            if (_allowAiControl == value)
            {
                return;
            }

            _allowAiControl = value;
            OnPropertyChanged();
            ApplyAiBridgeHostState();
            _settings = _settings with { AllowAiControl = value };
            if (_settingsStore.Save(_settings) is { } saveError)
            {
                Notify($"Could not save AI control preference: {saveError}");
                return;
            }

            Notify(value
                ? $"AI control enabled on local pipe ({_aiBridgeHost?.PipeName ?? "pending"})."
                : "AI control disabled.");
        }
    }

    internal void SetCanvasGestureActive(bool active) => _canvasGestureActive = active;

    private void InitializeAiBridge()
    {
        _allowAiControl = _settings.AllowAiControl;
        if (_allowAiControl)
        {
            ApplyAiBridgeHostState();
        }
    }

    private void BumpDocumentEpoch()
    {
        DocumentEpoch++;
        Assistant?.OnDocumentReplaced();
    }

    private void ApplyAiBridgeHostState()
    {
        if (_allowAiControl)
        {
            if (_aiBridgeHost is null)
            {
                _aiBridgeHost = new AiBridgeHost(this, _aiBridgePipePrefix);
                _aiBridgeHost.ClientConnectionChanged += OnAiBridgeConnectionChanged;
            }

            _aiBridgeHost.Start();
        }
        else
        {
            StopAiBridge();
        }
    }

    private void StopAiBridge()
    {
        if (_aiBridgeHost is not null)
        {
            _aiBridgeHost.ClientConnectionChanged -= OnAiBridgeConnectionChanged;
            _aiBridgeHost.Dispose();
            _aiBridgeHost = null;
        }

        IsAiConnected = false;
    }

    private void OnAiBridgeConnectionChanged(bool connected)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            IsAiConnected = connected;
        }
        else
        {
            Dispatcher.UIThread.Post(() => IsAiConnected = connected);
        }
    }

    [RelayCommand]
    private void DisconnectAi()
    {
        _aiBridgeHost?.DisconnectClients();
        IsAiConnected = false;
        Notify("Disconnected AI assistant.");
    }

    Task<AiBridgeResponse> IAiBridgeTarget.HandleRequestAsync(
        string method,
        JsonObject? parameters,
        CancellationToken cancellationToken)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            return HandleBridgeOnUiThreadAsync(method, parameters, cancellationToken);
        }

        return Dispatcher.UIThread.InvokeAsync(
            () => HandleBridgeOnUiThreadAsync(method, parameters, cancellationToken));
    }

    private async Task<AiBridgeResponse> HandleBridgeOnUiThreadAsync(
        string method,
        JsonObject? parameters,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        JsonObject args = parameters ?? new JsonObject();

        return method switch
        {
            "window_info" => HandleWindowInfo(),
            "get_open_label" => HandleGetOpenLabel(args),
            "get_selection" => HandleGetSelection(),
            "select" => HandleSelect(args),
            "apply_ops" => HandleApplyOps(args),
            "render_open_label" => HandleRenderOpenLabel(args),
            "open_file" => HandleOpenFile(args),
            "save" => await HandleSaveAsync(args).ConfigureAwait(true),
            _ => AiBridgeResponse.Fail($"Unknown bridge method '{method}'.", "unknown_method"),
        };
    }

    private AiBridgeResponse HandleWindowInfo() =>
        AiBridgeResponse.Success(new JsonObject
        {
            ["document_name"] = DocumentName,
            ["file_path"] = CurrentFilePath,
            ["is_dirty"] = IsDirty,
            ["epoch"] = DocumentEpoch,
            ["width_mm"] = Document.WidthMm,
            ["height_mm"] = Document.HeightMm,
            ["dpmm"] = Document.Dpmm,
            ["element_count"] = Document.Elements.Count,
            ["gesture_active"] = IsGestureActive,
        });

    private AiBridgeResponse HandleGetOpenLabel(JsonObject args)
    {
        bool includeImage = GetBoolArg(args, "include_image", false);
        bool outlines = GetBoolArg(args, "element_outlines", false);

        var aiContext = new AiToolContext(renderer: _renderer, userMediaStore: _userMediaStore);
        AiToolResult evidence = AiEvidenceBuilder.BuildLabelEvidence(
            Document,
            aiContext,
            includeLabelJson: true,
            elementOutlines: outlines,
            checkOptions: BuildCurrentCheckOptions(),
            includeImage: includeImage);

        JsonObject payload = (JsonObject)evidence.Payload.DeepClone();
        AttachWindowMetadata(payload);
        return AiBridgeResponse.Success(payload, evidence.ImagePng);
    }

    private AiBridgeResponse HandleGetSelection()
    {
        var bounds = new ElementBoundsCalculator(dpmm: Document.Dpmm);
        var elements = new JsonArray();
        var ids = new JsonArray();

        foreach (Element el in Selection.Items)
        {
            ids.Add(el.Id.ToString());
            DotRect r = bounds.GetBounds(el);
            elements.Add(new JsonObject
            {
                ["id"] = el.Id.ToString(),
                ["type"] = el.GetType().Name,
                ["name"] = el.Name,
                ["locked"] = el.IsLocked,
                ["visible"] = el.IsVisible,
                ["bounds"] = new JsonObject
                {
                    ["x"] = r.X,
                    ["y"] = r.Y,
                    ["width"] = r.Width,
                    ["height"] = r.Height,
                },
            });
        }

        return AiBridgeResponse.Success(new JsonObject
        {
            ["epoch"] = DocumentEpoch,
            ["selected_ids"] = ids,
            ["elements"] = elements,
        });
    }

    private AiBridgeResponse HandleSelect(JsonObject args)
    {
        if (CheckBusyOrEpoch(args, checkBusy: true) is { } guardError)
        {
            return guardError;
        }

        if (!args.TryGetPropertyValue("ids", out JsonNode? idsNode) || idsNode is not JsonArray idsArr)
        {
            return AiBridgeResponse.Fail("Parameter 'ids' must be an array of GUID strings.", "invalid_params");
        }

        var wanted = new HashSet<Guid>();
        var unknown = new List<string>();
        foreach (JsonNode? item in idsArr)
        {
            string? s = item is JsonValue v && v.TryGetValue(out string? str) ? str : null;
            if (Guid.TryParse(s, out Guid id))
            {
                wanted.Add(id);
            }
            else if (!string.IsNullOrEmpty(s))
            {
                unknown.Add(s);
            }
        }

        if (unknown.Count > 0)
        {
            return AiBridgeResponse.Fail($"Invalid element GUID(s): {string.Join(", ", unknown)}.", "invalid_params");
        }

        Element[] matched = Document.Elements.Where(e => wanted.Contains(e.Id)).ToArray();
        if (matched.Length == 0)
        {
            Selection.Clear();
        }
        else
        {
            Selection.SetMany(matched);
        }

        return HandleGetSelection();
    }

    private AiBridgeResponse HandleApplyOps(JsonObject args)
    {
        if (args["epoch"] is not JsonValue revision || !revision.TryGetValue<long>(out _))
        {
            return AiBridgeResponse.Fail("Read get_open_label and supply its epoch before editing.", "epoch_required");
        }

        if (CheckBusyOrEpoch(args, checkBusy: true) is { } guardError)
        {
            return guardError;
        }

        if (!args.TryGetPropertyValue("ops", out JsonNode? opsNode) || opsNode is not JsonArray opsArr)
        {
            return AiBridgeResponse.Fail("Parameter 'ops' must be an array of operation objects.", "invalid_params");
        }

        IReadOnlyList<DocumentOp> ops;
        try
        {
            ops = DocumentOps.ParseOps(opsArr.ToJsonString());
        }
        catch (Exception ex)
        {
            return AiBridgeResponse.Fail($"Could not parse ops: {ex.Message}", "invalid_ops");
        }

        DocumentOpsResult result = DocumentOps.Apply(Document, ops);
        if (!result.Success)
        {
            var errArr = new JsonArray();
            foreach (DocumentOpError err in result.Errors)
            {
                errArr.Add(new JsonObject
                {
                    ["opIndex"] = err.OpIndex,
                    ["op"] = err.Op,
                    ["message"] = err.Message,
                });
            }

            return AiBridgeResponse.Fail(
                "One or more operations failed; open label was left unchanged.",
                "op_failed",
                new JsonObject { ["opErrors"] = errArr, ["epoch"] = DocumentEpoch });
        }

        return HandleApplyOpsResult(result, ops.Count, args);
    }

    /// <summary>Applies an <see cref="Ai.Assistant.AssistantProposal"/> in a single undo step
    /// after verifying that the open document has not been replaced since the turn started.</summary>
    internal string? ApplyAssistantProposal(Ai.Assistant.AssistantProposal proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        if (IsGestureActive)
        {
            return "Finish the active canvas gesture before applying proposed edits.";
        }

        if (proposal.SourceEpoch != DocumentEpoch)
        {
            return "The open label changed since this proposal was created. Run the assistant again on the current label.";
        }

        DocumentOpsResult result = DocumentOps.Apply(Document, proposal.Ops);
        if (!result.Success)
        {
            string firstError = result.Errors.Count > 0 ? result.Errors[0].Message : "operation failed";
            return $"Could not apply proposal: {firstError}";
        }

        ApplyValidatedOpsDocument(result);
        return null;
    }

    private void ApplyValidatedOpsDocument(DocumentOpsResult result)
    {
        // Preserve selection for surviving IDs (or select newly added elements when nothing survived).
        HashSet<Guid> previousSelection = Selection.Items.Select(e => e.Id).ToHashSet();

        _restoring = true;
        try
        {
            Document = result.Document;
            WidthMm = (decimal)Document.WidthMm;
            HeightMm = (decimal)Document.HeightMm;
            SelectedDensity = Densities.FirstOrDefault(d => d.Dpmm == Document.Dpmm) ?? Densities[0];
            SelectedTextEncoding = TextEncodings.FirstOrDefault(e => e.Mode == Document.TextEncoding) ?? TextEncodings[0];

            Element[] restoredSelection = Document.Elements.Where(e => previousSelection.Contains(e.Id)).ToArray();
            if (restoredSelection.Length > 0)
            {
                Selection.SetMany(restoredSelection);
            }
            else if (result.CreatedElementIds.Count > 0)
            {
                HashSet<Guid> createdSet = result.CreatedElementIds.ToHashSet();
                Element[] created = Document.Elements.Where(e => createdSet.Contains(e.Id)).ToArray();
                if (created.Length > 0)
                {
                    Selection.SetMany(created);
                }
                else
                {
                    Selection.Clear();
                }
            }
            else
            {
                Selection.Clear();
            }
        }
        finally
        {
            _restoring = false;
        }

        NotifyPrintSettingsChanged();
        RefreshVariables();
        RefreshSampleScenarios();
        RefreshOutline();
        UpdatePrinterWarning();

        // Single undo step for the entire ops batch.
        RecordUndo();
        ScheduleRender(delayMs: 0);
    }

    private AiBridgeResponse HandleApplyOpsResult(DocumentOpsResult result, int opsCount, JsonObject args)
    {
        ApplyValidatedOpsDocument(result);

        bool includeImage = GetBoolArg(args, "include_image", true);
        bool outlines = GetBoolArg(args, "element_outlines", false);
        var aiContext = new AiToolContext(renderer: _renderer, userMediaStore: _userMediaStore);
        AiToolResult evidence = AiEvidenceBuilder.BuildLabelEvidence(
            Document,
            aiContext,
            includeLabelJson: true,
            elementOutlines: outlines,
            createdIds: result.CreatedElementIds,
            checkOptions: BuildCurrentCheckOptions(),
            includeImage: includeImage);

        JsonObject payload = (JsonObject)evidence.Payload.DeepClone();
        if (payload["zpl"] is JsonValue zplVal && zplVal.TryGetValue(out string? zplText))
        {
            GeneratedZpl = zplText;
        }

        payload["applied_count"] = opsCount;
        AttachWindowMetadata(payload);
        return AiBridgeResponse.Success(payload, evidence.ImagePng);
    }

    private AiBridgeResponse HandleRenderOpenLabel(JsonObject args)
    {
        bool outlines = GetBoolArg(args, "element_outlines", false);
        var aiContext = new AiToolContext(renderer: _renderer, userMediaStore: _userMediaStore);
        AiToolResult evidence = AiEvidenceBuilder.BuildLabelEvidence(
            Document,
            aiContext,
            includeLabelJson: false,
            elementOutlines: outlines,
            checkOptions: BuildCurrentCheckOptions());

        JsonObject payload = (JsonObject)evidence.Payload.DeepClone();
        AttachWindowMetadata(payload);
        return AiBridgeResponse.Success(payload, evidence.ImagePng);
    }

    private AiBridgeResponse HandleOpenFile(JsonObject args)
    {
        if (CheckBusyOrEpoch(args, checkBusy: true) is { } guardError)
        {
            return guardError;
        }

        string? path = args["path"] is JsonValue v && v.TryGetValue(out string? p) ? p : null;
        if (string.IsNullOrWhiteSpace(path))
        {
            return AiBridgeResponse.Fail("Parameter 'path' is required.", "invalid_params");
        }

        if (HasUnsavedChanges)
        {
            return AiBridgeResponse.Fail(
                "Save or discard the open label in Designer before opening another file.", "unsaved_changes");
        }

        if (!OpenLabelFile(path))
        {
            return AiBridgeResponse.Fail($"Could not open '{path}': {StatusText}", "open_failed");
        }

        var aiContext = new AiToolContext(renderer: _renderer, userMediaStore: _userMediaStore);
        AiToolResult evidence = AiEvidenceBuilder.BuildLabelEvidence(
            Document,
            aiContext,
            includeLabelJson: true,
            elementOutlines: false,
            checkOptions: BuildCurrentCheckOptions());

        JsonObject payload = (JsonObject)evidence.Payload.DeepClone();
        AttachWindowMetadata(payload);
        return AiBridgeResponse.Success(payload, evidence.ImagePng);
    }

    private async Task<AiBridgeResponse> HandleSaveAsync(JsonObject args)
    {
        if (CheckBusyOrEpoch(args, checkBusy: true) is { } guardError)
        {
            return guardError;
        }

        string? requestedPath = args["path"] is JsonValue v && v.TryGetValue(out string? p) && !string.IsNullOrWhiteSpace(p)
            ? p
            : null;
        string? targetPath = requestedPath ?? CurrentFilePath;
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return AiBridgeResponse.Fail(
                "The open label has not been saved yet. Pass 'path' inside an allowed --root directory to save it.",
                "path_required");
        }

        bool saved = await SaveToAsync(targetPath).ConfigureAwait(true);
        if (!saved)
        {
            return AiBridgeResponse.Fail($"Save failed: {StatusText}", "save_failed");
        }

        var payload = new JsonObject
        {
            ["saved"] = true,
            ["path"] = CurrentFilePath,
        };
        AttachWindowMetadata(payload);
        return AiBridgeResponse.Success(payload);
    }

    private AiBridgeResponse? CheckBusyOrEpoch(JsonObject args, bool checkBusy)
    {
        if (checkBusy && (IsGestureActive || _savingProject))
        {
            return AiBridgeResponse.Fail(
                "A canvas gesture or save is in progress. Wait for it to finish and read the label again.",
                "busy",
                new JsonObject { ["epoch"] = DocumentEpoch });
        }

        if (args.TryGetPropertyValue("epoch", out JsonNode? epochNode) &&
            epochNode is JsonValue ev &&
            ev.TryGetValue(out long requestedEpoch) &&
            requestedEpoch != DocumentEpoch)
        {
            return AiBridgeResponse.Fail(
                $"Document epoch mismatch (expected {DocumentEpoch}, got {requestedEpoch}). The label changed. Call get_open_label first.",
                "epoch_mismatch",
                new JsonObject { ["epoch"] = DocumentEpoch, ["requested_epoch"] = requestedEpoch });
        }

        return null;
    }

    private void AttachWindowMetadata(JsonObject payload)
    {
        payload["epoch"] = DocumentEpoch;
        payload["document_name"] = DocumentName;
        payload["file_path"] = CurrentFilePath;
        payload["is_dirty"] = IsDirty;
        var sel = new JsonArray();
        foreach (Element el in Selection.Items)
        {
            sel.Add(el.Id.ToString());
        }

        payload["selected_ids"] = sel;
    }

    private LabelCheckOptions BuildCurrentCheckOptions() =>
        new(
            FieldCatalog: SelectedFieldCatalog,
            PrinterProfile: SelectedPrinter,
            IncludeAdvisoryChecks: true);

    private static bool GetBoolArg(JsonObject obj, string name, bool defaultValue) =>
        obj.TryGetPropertyValue(name, out JsonNode? n) && n is JsonValue v && v.TryGetValue(out bool b)
            ? b
            : defaultValue;
}
