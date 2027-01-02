using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using LabelForge.Core.Io;
using LabelForge.Core.Media;
using LabelForge.Core.Model;

namespace LabelForge.Core.Editing;

/// <summary>One validation or execution error produced while applying a <see cref="DocumentOp"/>.</summary>
public sealed record DocumentOpError(int OpIndex, string Op, string Message);

/// <summary>Result of an atomic <see cref="DocumentOps.Apply"/> call.</summary>
public sealed record DocumentOpsResult(
    bool Success,
    LabelDocument Document,
    IReadOnlyList<DocumentOpError> Errors,
    IReadOnlyList<Guid> CreatedElementIds);

/// <summary>
/// One declarative edit operation against a <see cref="LabelDocument"/>.
/// Supported <see cref="Op"/> verbs: <c>add</c>, <c>update</c>, <c>remove</c>, <c>move</c>,
/// <c>resize</c>, <c>rotate</c>, <c>align</c>, <c>distribute</c>, <c>group</c>,
/// <c>ungroup</c>, <c>set_label</c>, and <c>set_sample</c>.
/// </summary>
public sealed class DocumentOp
{
    public string Op { get; set; } = string.Empty;

    public Guid? Id { get; set; }

    public IReadOnlyList<Guid>? Ids { get; set; }

    public JsonObject? Element { get; set; }

    public JsonObject? Properties { get; set; }

    public int? X { get; set; }

    public int? Y { get; set; }

    public double? XMm { get; set; }

    public double? YMm { get; set; }

    public int? Dx { get; set; }

    public int? Dy { get; set; }

    public double? DxMm { get; set; }

    public double? DyMm { get; set; }

    public int? WidthDots { get; set; }

    public int? HeightDots { get; set; }

    public double? WidthMm { get; set; }

    public double? HeightMm { get; set; }

    public string? Orientation { get; set; }

    public string? Edge { get; set; }

    public bool? ToLabel { get; set; }

    public string? Axis { get; set; }

    public int? Dpmm { get; set; }

    public string? MediaPartNumber { get; set; }

    public string? TextEncoding { get; set; }

    public bool? IsContinuous { get; set; }

    public bool? CheckQuietZones { get; set; }

    public int? Copies { get; set; }

    public int? DarknessDelta { get; set; }

    public int? SpeedIps { get; set; }

    public string? Variable { get; set; }

    public string? Value { get; set; }

    public Dictionary<string, string>? Samples { get; set; }
}

/// <summary>
/// Atomic, validated edit engine for <see cref="LabelDocument"/>. Applies all operations
/// to a deep serialized copy; if any operation fails, the original document is returned
/// untouched along with per-operation errors indexed by position.
/// </summary>
public static class DocumentOps
{
    private static readonly JsonSerializerOptions ParseOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Parses a JSON array of <see cref="DocumentOp"/> objects.</summary>
    public static IReadOnlyList<DocumentOp> ParseOps(string opsJson)
    {
        ArgumentNullException.ThrowIfNull(opsJson);
        return JsonSerializer.Deserialize<List<DocumentOp>>(opsJson, ParseOptions)
            ?? throw new JsonException("Expected a JSON array of operations.");
    }

    /// <summary>
    /// Applies <paramref name="ops"/> atomically. Never mutates <paramref name="document"/>;
    /// returns the updated copy on success, or the original <paramref name="document"/> and
    /// indexed errors if any operation fails.
    /// </summary>
    public static DocumentOpsResult Apply(LabelDocument document, IReadOnlyList<DocumentOp> ops)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(ops);

        LabelDocument working = LabelDocumentJson.Deserialize(LabelDocumentJson.Serialize(document));
        var errors = new List<DocumentOpError>();
        var created = new List<Guid>();

        for (int i = 0; i < ops.Count; i++)
        {
            DocumentOp op = ops[i];
            string verb = (op?.Op ?? string.Empty).Trim().ToLowerInvariant();
            if (op is null || string.IsNullOrEmpty(verb))
            {
                errors.Add(new DocumentOpError(i, verb, "Operation 'op' verb is required."));
                continue;
            }

            string? err = verb switch
            {
                "add" => ApplyAdd(working, op, created),
                "update" => ApplyUpdate(working, op),
                "remove" => ApplyRemove(working, op),
                "move" => ApplyMove(working, op),
                "resize" => ApplyResize(working, op),
                "rotate" => ApplyRotate(working, op),
                "align" => ApplyAlign(working, op),
                "distribute" => ApplyDistribute(working, op),
                "group" => ApplyGroup(working, op),
                "ungroup" => ApplyUngroup(working, op),
                "set_label" => ApplySetLabel(working, op),
                "set_sample" => ApplySetSample(working, op),
                _ => $"Unsupported operation '{verb}'.",
            };

            // A value the loader rejects must not enter the document: undo, batch
            // and later edits all clone it through the loader.
            if (err is null && errors.Count == 0)
            {
                try
                {
                    LabelDocumentJson.ValidateDocument(working);
                }
                catch (JsonException ex)
                {
                    err = ex.Message;
                }
            }

            if (err is not null)
            {
                errors.Add(new DocumentOpError(i, verb, err));
            }
        }

        return errors.Count == 0
            ? new DocumentOpsResult(true, working, [], created)
            : new DocumentOpsResult(false, document, errors, []);
    }

    private static string? ApplyAdd(LabelDocument doc, DocumentOp op, List<Guid> created)
    {
        if (op.Element is null)
        {
            return "'add' requires an 'element' JSON object with '$type'.";
        }

        if (!op.Element.TryGetPropertyValue("$type", out JsonNode? typeNode) ||
            typeNode is not JsonValue tv ||
            !tv.TryGetValue(out string? disc) ||
            !LabelSchema.RegisteredElementTypes.ContainsKey(disc))
        {
            return "'add' element must carry a valid '$type' discriminator.";
        }

        Element element;
        try
        {
            element = LabelDocumentJson.DeserializeElement(op.Element.ToJsonString());
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return $"Invalid element JSON: {ex.Message}";
        }

        if (element.Id == Guid.Empty || doc.Elements.Any(e => e.Id == element.Id))
        {
            element.Id = Guid.NewGuid();
        }

        if (op.XMm is { } xMm)
        {
            element.X = Units.MmToDots(xMm, doc.Dpmm);
        }

        if (op.YMm is { } yMm)
        {
            element.Y = Units.MmToDots(yMm, doc.Dpmm);
        }

        if (!op.Element.ContainsKey("ZOrder") && !op.Element.ContainsKey("zOrder"))
        {
            element.ZOrder = doc.Elements.Count == 0 ? 0 : doc.Elements.Max(e => e.ZOrder) + 1;
        }

        doc.Elements.Add(element);
        created.Add(element.Id);
        return null;
    }

    private static string? ApplyUpdate(LabelDocument doc, DocumentOp op)
    {
        if (!TryFindElement(doc, op.Id, out Element? existing, out string? error))
        {
            return error;
        }

        if (op.Properties is null || op.Properties.Count == 0)
        {
            return "'update' requires a non-empty 'properties' object.";
        }

        // Allow unlocking an element explicitly via update({ IsLocked: false }), otherwise block locked edits.
        bool onlyUnlocking = op.Properties.Count == 1 &&
            TryGetBoolProperty(op.Properties, "IsLocked", out bool lockVal) &&
            !lockVal;
        if (Groups.IsHeld(doc, existing) && !onlyUnlocking)
        {
            return $"Element '{existing.Id}' or its group is locked and cannot be updated.";
        }

        JsonObject currentObj = (JsonObject)JsonNode.Parse(LabelDocumentJson.SerializeElement(existing))!;
        foreach (KeyValuePair<string, JsonNode?> kv in op.Properties)
        {
            if (string.Equals(kv.Key, "$type", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(kv.Key, "Id", StringComparison.OrdinalIgnoreCase))
            {
                return $"Property '{kv.Key}' cannot be changed.";
            }

            if (string.Equals(kv.Key, "Orientation", StringComparison.OrdinalIgnoreCase))
            {
                return "Use the 'rotate' operation instead of setting 'Orientation' directly in 'update'.";
            }

            string? targetKey = LabelDocumentJson.EditableProperty(existing, kv.Key);
            if (targetKey is null) return $"Unknown or read-only property '{kv.Key}'.";
            currentObj[targetKey] = kv.Value?.DeepClone();
        }

        Element updated;
        try
        {
            updated = LabelDocumentJson.DeserializeElement(currentObj.ToJsonString());
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return $"Invalid property update: {ex.Message}";
        }

        updated.Id = existing.Id;
        int idx = doc.Elements.IndexOf(existing);
        doc.Elements[idx] = updated;
        return null;
    }

    private static string? ApplyRemove(LabelDocument doc, DocumentOp op)
    {
        if (!TryFindElement(doc, op.Id, out Element? element, out string? error))
        {
            return error;
        }

        if (Groups.IsHeld(doc, element))
        {
            return $"Element '{element.Id}' is locked and cannot be removed.";
        }

        doc.Elements.Remove(element);
        Groups.DissolveSingles(doc);
        return null;
    }

    private static string? ApplyMove(LabelDocument doc, DocumentOp op)
    {
        if (!TryFindElement(doc, op.Id, out Element? element, out string? error))
        {
            return error;
        }

        if (Groups.IsHeld(doc, element))
        {
            return $"Element '{element.Id}' is locked and cannot be moved.";
        }

        bool hasAbsolute = op.X.HasValue || op.Y.HasValue || op.XMm.HasValue || op.YMm.HasValue;
        bool hasRelative = op.Dx.HasValue || op.Dy.HasValue || op.DxMm.HasValue || op.DyMm.HasValue;
        if (!hasAbsolute && !hasRelative)
        {
            return "'move' requires x/y, xMm/yMm, dx/dy, or dxMm/dyMm.";
        }

        int newX = element.X;
        int newY = element.Y;
        if (op.X.HasValue) newX = op.X.Value;
        if (op.Y.HasValue) newY = op.Y.Value;
        if (op.XMm.HasValue) newX = Units.MmToDots(op.XMm.Value, doc.Dpmm);
        if (op.YMm.HasValue) newY = Units.MmToDots(op.YMm.Value, doc.Dpmm);
        if (op.Dx.HasValue) newX += op.Dx.Value;
        if (op.Dy.HasValue) newY += op.Dy.Value;
        if (op.DxMm.HasValue) newX += Units.MmToDots(op.DxMm.Value, doc.Dpmm);
        if (op.DyMm.HasValue) newY += Units.MmToDots(op.DyMm.Value, doc.Dpmm);

        int dx = newX - element.X;
        int dy = newY - element.Y;
        foreach (Element member in Groups.Members(doc, element))
        {
            member.X += dx;
            member.Y += dy;
        }

        return null;
    }

    private static string? ApplyResize(LabelDocument doc, DocumentOp op)
    {
        if (!TryFindElement(doc, op.Id, out Element? element, out string? error))
        {
            return error;
        }

        if (Groups.IsHeld(doc, element))
        {
            return $"Element '{element.Id}' is locked and cannot be resized.";
        }

        DotRect current = new ElementBoundsCalculator(dpmm: doc.Dpmm).GetLocalBounds(element);
        int targetW = op.WidthDots ?? (op.WidthMm.HasValue ? Units.MmToDots(op.WidthMm.Value, doc.Dpmm) : current.Width);
        int targetH = op.HeightDots ?? (op.HeightMm.HasValue ? Units.MmToDots(op.HeightMm.Value, doc.Dpmm) : current.Height);

        if (!op.WidthDots.HasValue && !op.HeightDots.HasValue && !op.WidthMm.HasValue && !op.HeightMm.HasValue)
        {
            return "'resize' requires widthDots, heightDots, widthMm, or heightMm.";
        }

        if (targetW <= 0 || targetH <= 0)
        {
            return "'resize' target dimensions must be positive.";
        }

        if (element is TextElement text)
        {
            TextResizeStart start = ElementResizer.CaptureText(text, doc.Dpmm);
            TextResizeMode mode = (op.WidthDots.HasValue || op.WidthMm.HasValue) && (op.HeightDots.HasValue || op.HeightMm.HasValue)
                ? TextResizeMode.Free
                : (op.WidthDots.HasValue || op.WidthMm.HasValue)
                    ? TextResizeMode.Width
                    : TextResizeMode.Height;
            ElementResizer.ResizeText(text, start, targetW, targetH, mode, doc.Dpmm);
        }
        else
        {
            ElementResizer.Resize(element, targetW, targetH);
        }

        return null;
    }

    private static string? ApplyRotate(LabelDocument doc, DocumentOp op)
    {
        if (!TryFindElement(doc, op.Id, out Element? element, out string? error))
        {
            return error;
        }

        if (Groups.IsHeld(doc, element))
        {
            return $"Element '{element.Id}' is locked and cannot be rotated.";
        }

        if (!FieldRotation.CanRotate(element))
        {
            return $"Element '{element.Id}' ({element.GetType().Name}) cannot be rotated.";
        }

        if (string.IsNullOrWhiteSpace(op.Orientation))
        {
            RotationGesture.Rotate90(element, doc);
            return null;
        }

        if (!TryParseOrientation(op.Orientation, out Orientation target))
        {
            return $"Invalid orientation '{op.Orientation}' (expected Normal/0, Rotated90/90, Rotated180/180, or Rotated270/270).";
        }

        DotRect start = new ElementBoundsCalculator(dpmm: doc.Dpmm).GetBounds(element);
        RotationGesture.Apply(element, target, start, doc);
        return null;
    }

    private static string? ApplyAlign(LabelDocument doc, DocumentOp op)
    {
        if (!TryResolveElements(doc, op, out List<Element> selected, out string? error))
        {
            return error;
        }

        if (string.IsNullOrWhiteSpace(op.Edge) ||
            !Enum.TryParse<AlignEdge>(op.Edge, ignoreCase: true, out AlignEdge edge))
        {
            return $"Invalid align edge '{op.Edge}' (expected Left, CenterHorizontal, Right, Top, Middle, or Bottom).";
        }

        Aligner.Align(selected, edge, doc.WidthDots, doc.HeightDots, op.ToLabel == true,
            new ElementBoundsCalculator(dpmm: doc.Dpmm));
        return null;
    }

    private static string? ApplyDistribute(LabelDocument doc, DocumentOp op)
    {
        if (!TryResolveElements(doc, op, out List<Element> selected, out string? error))
        {
            return error;
        }

        if (selected.Count < 3)
        {
            return "'distribute' requires at least 3 element ids.";
        }

        string axis = (op.Axis ?? string.Empty).Trim().ToLowerInvariant();
        if (axis is not ("horizontal" or "vertical"))
        {
            return "'distribute' requires axis 'horizontal' or 'vertical'.";
        }

        Aligner.Distribute(selected, horizontal: axis == "horizontal",
            new ElementBoundsCalculator(dpmm: doc.Dpmm));
        return null;
    }

    private static string? ApplyGroup(LabelDocument doc, DocumentOp op)
    {
        if (!TryResolveElements(doc, op, out List<Element> selected, out string? error))
        {
            return error;
        }

        if (selected.Count < 2)
        {
            return "'group' requires at least 2 element ids.";
        }

        Groups.Group(doc, selected);
        return null;
    }

    private static string? ApplyUngroup(LabelDocument doc, DocumentOp op)
    {
        if (!TryResolveElements(doc, op, out List<Element> selected, out string? error))
        {
            return error;
        }

        Groups.Ungroup(Groups.Expand(doc, selected));
        return null;
    }

    private static string? ApplySetLabel(LabelDocument doc, DocumentOp op)
    {
        if (!string.IsNullOrWhiteSpace(op.MediaPartNumber))
        {
            StockMedia? media = StockCatalog.All.FirstOrDefault(m =>
                string.Equals(m.PartNumber, op.MediaPartNumber.Trim(), StringComparison.OrdinalIgnoreCase));
            if (media is null)
            {
                return $"Unknown media part number '{op.MediaPartNumber}'.";
            }

            doc.WidthMm = media.WidthMm;
            doc.HeightMm = media.HeightMm;
            doc.CornerRadiusMm = media.RadiusMm;
            doc.IsContinuous = media.Continuous;
            doc.LabelsAcross = media.Across;
            doc.AcrossGapMm = media.GapMm;
        }

        if (op.WidthMm.HasValue)
        {
            if (op.WidthMm.Value <= 0)
            {
                return "Label widthMm must be positive.";
            }

            doc.WidthMm = op.WidthMm.Value;
        }

        if (op.HeightMm.HasValue)
        {
            if (op.HeightMm.Value <= 0)
            {
                return "Label heightMm must be positive.";
            }

            doc.HeightMm = op.HeightMm.Value;
        }

        if (op.Dpmm.HasValue)
        {
            if (op.Dpmm.Value is not (8 or 12 or 24))
            {
                return "Label dpmm must be 8 (203 dpi), 12 (300 dpi), or 24 (600 dpi).";
            }

            doc.Dpmm = op.Dpmm.Value;
        }

        if (!string.IsNullOrWhiteSpace(op.TextEncoding))
        {
            if (!Enum.TryParse<TextEncodingMode>(op.TextEncoding, ignoreCase: true, out TextEncodingMode mode))
            {
                return $"Invalid textEncoding '{op.TextEncoding}' (expected Utf8 or Legacy850).";
            }

            doc.TextEncoding = mode;
        }

        if (op.IsContinuous.HasValue) doc.IsContinuous = op.IsContinuous.Value;
        if (op.CheckQuietZones.HasValue) doc.CheckQuietZones = op.CheckQuietZones.Value;
        if (op.Copies.HasValue) doc.Print.Copies = Math.Clamp(op.Copies.Value, 1, 9999);
        if (op.DarknessDelta.HasValue) doc.Print.DarknessDelta = Math.Clamp(op.DarknessDelta.Value, -30, 30);
        if (op.SpeedIps.HasValue) doc.Print.SpeedIps = Math.Clamp(op.SpeedIps.Value, 0, 14);

        return null;
    }

    private static string? ApplySetSample(LabelDocument doc, DocumentOp op)
    {
        bool changed = false;
        if (!string.IsNullOrWhiteSpace(op.Variable))
        {
            doc.SampleValues[op.Variable.Trim()] = op.Value ?? string.Empty;
            changed = true;
        }

        if (op.Samples is { Count: > 0 })
        {
            foreach (KeyValuePair<string, string> pair in op.Samples)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key))
                {
                    doc.SampleValues[pair.Key.Trim()] = pair.Value ?? string.Empty;
                    changed = true;
                }
            }
        }

        return changed ? null : "'set_sample' requires 'variable' + 'value' or a non-empty 'samples' map.";
    }

    private static bool TryFindElement(
        LabelDocument doc, Guid? id, [NotNullWhen(true)] out Element? element, out string? error)
    {
        if (id is not { } target || target == Guid.Empty)
        {
            element = null;
            error = "Element 'id' is required.";
            return false;
        }

        element = doc.Elements.FirstOrDefault(e => e.Id == target);
        if (element is null)
        {
            error = $"Element '{target}' was not found.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryResolveElements(
        LabelDocument doc, DocumentOp op, out List<Element> elements, out string? error)
    {
        elements = [];
        var ids = new List<Guid>();
        if (op.Ids is { Count: > 0 })
        {
            ids.AddRange(op.Ids);
        }
        else if (op.Id is { } single && single != Guid.Empty)
        {
            ids.Add(single);
        }

        if (ids.Count == 0)
        {
            error = "At least one element id ('id' or 'ids') is required.";
            return false;
        }

        foreach (Guid id in ids)
        {
            Element? found = doc.Elements.FirstOrDefault(e => e.Id == id);
            if (found is null)
            {
                error = $"Element '{id}' was not found.";
                return false;
            }

            if (Groups.IsHeld(doc, found))
            {
                error = $"Element '{id}' or its group is locked.";
                return false;
            }
            elements.Add(found);
        }

        error = null;
        return true;
    }

    private static bool TryParseOrientation(string raw, out Orientation orientation)
    {
        switch (raw.Trim().ToLowerInvariant())
        {
            case "0":
            case "n":
            case "normal":
                orientation = Orientation.Normal;
                return true;
            case "90":
            case "r":
            case "rotated90":
                orientation = Orientation.Rotated90;
                return true;
            case "180":
            case "i":
            case "rotated180":
                orientation = Orientation.Rotated180;
                return true;
            case "270":
            case "b":
            case "rotated270":
                orientation = Orientation.Rotated270;
                return true;
            default:
                orientation = Orientation.Normal;
                return false;
        }
    }

    private static bool TryGetBoolProperty(JsonObject obj, string name, out bool value)
    {
        foreach (KeyValuePair<string, JsonNode?> kv in obj)
        {
            if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase) &&
                kv.Value is JsonValue jv && jv.TryGetValue(out bool b))
            {
                value = b;
                return true;
            }
        }

        value = false;
        return false;
    }

}
