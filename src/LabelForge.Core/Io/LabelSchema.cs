using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using LabelForge.Core.Model;

namespace LabelForge.Core.Io;

/// <summary>
/// Produces a compact JSON Schema (Draft 2020-12) for <see cref="LabelDocument"/> and
/// every concrete <see cref="Element"/> type serialized by <see cref="LabelDocumentJson"/>,
/// with explicit units (dots, mm, dpmm) in every property description.
/// </summary>
public static class LabelSchema
{
    public const string SchemaDraft = "https://json-schema.org/draft/2020-12/schema";

    private static readonly Dictionary<string, string> PropertyDescriptions = new(StringComparer.Ordinal)
    {
        ["WidthMm"] = "Physical label width in millimeters (mm).",
        ["HeightMm"] = "Physical label height in millimeters (mm).",
        ["Dpmm"] = "Print density in dots per millimeter (8 = 203 dpi, 12 = 300 dpi, 24 = 600 dpi).",
        ["IsContinuous"] = "True for continuous roll media with no die-cut gaps.",
        ["CheckQuietZones"] = "Warn when barcode/2D quiet zones are crowded or run off the label.",
        ["ContinuousMarginMm"] = "Trailing blank stock after the last ink on continuous media, in mm.",
        ["TextEncoding"] = "ZPL text encoding: Utf8 (^CI28, firmware x.14+) or Legacy850 (^CI0 + ^FH_ CP850).",
        ["LabelsAcross"] = "Number of labels side by side across the media web (1 = single roll).",
        ["AcrossGapMm"] = "Horizontal liner gap between columns on multi-across stock, in mm.",
        ["CornerRadiusMm"] = "Die-cut corner radius in mm (visual/PDF only; 0 = square).",
        ["GridPitchMm"] = "Design grid pitch in mm (0 = off; visual aid only).",
        ["Elements"] = "Ordered list of label elements; each object requires a '$type' discriminator.",
        ["Print"] = "Job-level print settings (copies, darkness delta, speed ips, media handling, mirror, reverse).",
        ["Markers"] = "Template marker delimiters (default Open='##', Close='##').",
        ["FieldCatalog"] = "Name of the field catalog this label targets, or empty.",
        ["SampleValues"] = "Preview-only sample values keyed by template variable name.",
        ["Variables"] = "Dynamic variable definitions (External, Counter, Clock) keyed by variable name.",
        ["SampleScenarios"] = "Optional named preview test-data presets stored in the .lfl.",
        ["VerticalGuides"] = "Vertical alignment guides (X positions in printer dots).",
        ["HorizontalGuides"] = "Horizontal alignment guides (Y positions in printer dots).",

        // Shared Element properties
        ["Id"] = "Stable element UUID.",
        ["Name"] = "Human-facing element name shown in the outline and Preflight.",
        ["GroupId"] = "Optional shared group UUID (flat grouping, never emitted in ZPL).",
        ["X"] = "Field origin X coordinate in printer dots (^FO/^FT).",
        ["Y"] = "Field origin Y coordinate in printer dots (^FO/^FT).",
        ["Anchor"] = "Origin anchor: TopLeft (^FO) or Baseline (^FT).",
        ["Orientation"] = "Clockwise rotation: Normal (0), Rotated90 (90), Rotated180 (180), Rotated270 (270).",
        ["ZOrder"] = "Draw order (lower values are drawn underneath).",
        ["IsVisible"] = "Whether the element renders and prints.",
        ["IsLocked"] = "Blocks canvas drag/resize/ops edits when true.",
        ["DoNotPrint"] = "Shown on canvas only; excluded from exported and printed ZPL.",
        ["IsReversed"] = "Field reverse print (^FR) inverting ink over background.",
        ["FieldHexIndicator"] = "Optional ^FH indicator kept on a marker field whose filled-in value may contain hex escapes (null = automatic).",

        // TextElement
        ["Text"] = "Text content (may include template markers such as ##NAME##).",
        ["Font"] = "ZPL built-in font designator: '0' (scalable) or 'A'-'H' (bitmapped).",
        ["FontHeightDots"] = "Character height in printer dots.",
        ["FontWidthDots"] = "Character width in printer dots (0 = printer default proportional width).",
        ["BlockWidthDots"] = "Field block (^FB) wrap width in printer dots (0 = single unwrapped line).",
        ["BlockMaxLines"] = "Maximum lines printed by ^FB (default 1).",
        ["BlockLineSpacingDots"] = "Extra spacing between ^FB lines in printer dots.",
        ["BlockHangingIndentDots"] = "Hanging indent after the first ^FB line in printer dots.",
        ["Justification"] = "^FB line alignment: Left, Center, Right, or Justified.",

        // BarcodeElement
        ["Symbology"] = "1D barcode symbology: Code128, Code39, Ean13, UpcA, or Interleaved2of5.",
        ["Data"] = "Encoded barcode or 2D symbol payload (may include template markers).",
        ["HeightDots"] = "Height in printer dots.",
        ["ModuleWidthDots"] = "Narrow bar/module width in printer dots (1-10, ^BY).",
        ["WideBarRatio"] = "Wide-to-narrow bar ratio (2.0-3.0) for Code39 and Interleaved2of5.",
        ["PrintInterpretationLine"] = "True to print the human-readable digits beneath the barcode.",
        ["AddCheckDigit"] = "For Interleaved2of5 (^B2) and Code128 (^BC), true asks the printer to add a Mod 10 digit.",

        // QrCodeElement
        ["Magnification"] = "QR module magnification factor (1-10 dots per module).",
        ["ErrorCorrection"] = "QR error correction level: Low, Medium, Quartile, or High.",

        // DataMatrixElement
        ["ModuleSizeDots"] = "Data Matrix cell size in printer dots (1-20).",
        ["IsGs1"] = "True for GS1 DataMatrix (explicit ^BX g=_ and leading FNC1 _1).",
        ["AspectRatio"] = "Data Matrix shape (^BX parameter a): Square or Rectangular (firmware x.16.5+).",

        // Pdf417Element
        ["RowHeightDots"] = "PDF417 row height in printer dots.",
        ["SecurityLevel"] = "PDF417 error correction level (0-8; default 2).",
        ["DataColumns"] = "PDF417 data column count (1-30, or 0 for automatic).",
        ["Truncate"] = "True to drop the right row indicator (truncated PDF417).",

        // ImageElement
        ["ImageData"] = "Base64-encoded original image bytes (PNG/JPEG/BMP).",
        ["SourcePixelWidth"] = "Source image width in pixels.",
        ["SourcePixelHeight"] = "Source image height in pixels.",
        ["WidthDots"] = "Width in printer dots.",
        ["Dithering"] = "1-bit dithering mode: Threshold, Ordered, FloydSteinberg, Atkinson, Stucki, or Sierra.",
        ["Threshold"] = "Optional monochrome threshold 1-254 (null = 128).",
        ["Invert"] = "True to swap black and white before dithering.",

        // Shapes
        ["IsVertical"] = "True for a vertical line, false for horizontal.",
        ["LengthDots"] = "Line length in printer dots.",
        ["ThicknessDots"] = "Line or border thickness in printer dots.",
        ["IsWhite"] = "True to draw white (erase) rather than black ink.",
        ["CornerRoundness"] = "Box corner roundness index 0-8 (^GB parameter 5).",
        ["LeansRight"] = "Diagonal lean: true for bottom-left to top-right ('R'), false for 'L'.",
    };

    /// <summary>Every concrete element type registered via <see cref="JsonDerivedTypeAttribute"/> on <see cref="Element"/>.</summary>
    public static IReadOnlyDictionary<string, Type> RegisteredElementTypes { get; } =
        typeof(Element)
            .GetCustomAttributes<JsonDerivedTypeAttribute>(inherit: false)
            .Where(a => a.TypeDiscriminator is string)
            .ToDictionary(a => (string)a.TypeDiscriminator!, a => a.DerivedType, StringComparer.Ordinal);

    /// <summary>Builds the full JSON Schema document as a <see cref="JsonObject"/>.</summary>
    public static JsonObject Build()
    {
        var defs = new JsonObject();
        var elementOneOf = new JsonArray();

        foreach ((string discriminator, Type elementType) in RegisteredElementTypes.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            string defName = elementType.Name;
            defs[defName] = BuildElementSchema(discriminator, elementType);
            elementOneOf.Add(new JsonObject { ["$ref"] = $"#/$defs/{defName}" });
        }

        defs["Element"] = new JsonObject
        {
            ["description"] = "Polymorphic label element discriminated by '$type'.",
            ["oneOf"] = elementOneOf,
        };

        var rootProps = new JsonObject();
        foreach (PropertyInfo prop in GetSerializableProperties(typeof(LabelDocument)))
        {
            string jsonName = prop.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? prop.Name;
            if (jsonName == "Elements")
            {
                rootProps[jsonName] = new JsonObject
                {
                    ["type"] = "array",
                    ["description"] = Describe(jsonName),
                    ["items"] = new JsonObject { ["$ref"] = "#/$defs/Element" },
                };
            }
            else
            {
                rootProps[jsonName] = BuildPropertySchema(prop.PropertyType, jsonName);
            }
        }

        defs["LabelDocument"] = new JsonObject
        {
            ["type"] = "object",
            ["description"] = "Label document model. Label dimensions are in millimeters (mm), print density in dots per millimeter (dpmm), and element coordinates/sizes in printer dots.",
            ["properties"] = rootProps,
            ["required"] = new JsonArray("WidthMm", "HeightMm", "Dpmm", "Elements"),
        };

        return new JsonObject
        {
            ["$schema"] = SchemaDraft,
            ["title"] = "LabelForge File (.lfl)",
            ["description"] = "LabelForge .lfl JSON envelope wrapping SchemaVersion and LabelDocument.",
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["SchemaVersion"] = new JsonObject
                {
                    ["type"] = "integer",
                    ["minimum"] = 1,
                    ["maximum"] = LabelDocumentJson.CurrentSchemaVersion,
                    ["description"] = "Use version 2 for a stored FieldHexIndicator or Code128 AddCheckDigit=true. Use version 1 otherwise.",
                },
                ["Document"] = new JsonObject
                {
                    ["$ref"] = "#/$defs/LabelDocument",
                },
            },
            ["required"] = new JsonArray("SchemaVersion", "Document"),
            ["$defs"] = defs,
        };
    }

    /// <summary>Returns the formatted JSON Schema string.</summary>
    public static string BuildJson(bool indented = true) =>
        Build().ToJsonString(new JsonSerializerOptions { WriteIndented = indented });

    /// <summary>
    /// Validates a serialized `.lfl` JSON string against the registered schema structure
    /// (envelope SchemaVersion + Document, positive dimensions/density, valid element `$type`
    /// discriminators, and JSON deserialization fidelity). Returns a list of problems or empty.
    /// </summary>
    public static IReadOnlyList<string> ValidateDocumentJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var errors = new List<string>();

        JsonNode? rootNode;
        try
        {
            rootNode = JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            return [$"Invalid JSON: {ex.Message}"];
        }

        if (rootNode is not JsonObject rootObj)
        {
            return ["Root JSON value must be an object."];
        }

        JsonObject obj;
        if (rootObj.TryGetPropertyValue("Document", out JsonNode? docNode) && docNode is JsonObject innerDoc)
        {
            if (!rootObj.TryGetPropertyValue("SchemaVersion", out JsonNode? verNode) ||
                verNode is not JsonValue verVal ||
                !verVal.TryGetValue(out int ver) ||
                ver < 1 || ver > LabelDocumentJson.CurrentSchemaVersion)
            {
                errors.Add($"Property 'SchemaVersion' must be an integer between 1 and {LabelDocumentJson.CurrentSchemaVersion}.");
            }

            obj = innerDoc;
        }
        else
        {
            errors.Add("Missing 'Document' envelope object.");
            obj = rootObj;
        }

        CheckPositiveNumber(obj, "WidthMm", errors);
        CheckPositiveNumber(obj, "HeightMm", errors);
        CheckPositiveNumber(obj, "Dpmm", errors);

        if (!obj.TryGetPropertyValue("Elements", out JsonNode? elementsNode) || elementsNode is not JsonArray elements)
        {
            errors.Add("Missing or invalid 'Elements' array.");
            return errors;
        }

        for (int i = 0; i < elements.Count; i++)
        {
            if (elements[i] is not JsonObject elemObj)
            {
                errors.Add($"Elements[{i}] must be a JSON object.");
                continue;
            }

            if (!elemObj.TryGetPropertyValue("$type", out JsonNode? typeNode) ||
                typeNode is not JsonValue typeVal ||
                !typeVal.TryGetValue(out string? discriminator) ||
                string.IsNullOrEmpty(discriminator))
            {
                errors.Add($"Elements[{i}] is missing string '$type' discriminator.");
                continue;
            }

            if (!RegisteredElementTypes.ContainsKey(discriminator))
            {
                errors.Add($"Elements[{i}] has unknown '$type' '{discriminator}'.");
            }
        }

        if (errors.Count == 0)
        {
            try
            {
                LabelDocumentJson.Deserialize(json);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
            {
                errors.Add($"Document failed deserialization: {ex.Message}");
            }
        }

        return errors;
    }

    private static JsonObject BuildElementSchema(string discriminator, Type elementType)
    {
        var props = new JsonObject
        {
            ["$type"] = new JsonObject
            {
                ["const"] = discriminator,
                ["description"] = $"Element discriminator for {elementType.Name}.",
            },
        };

        foreach (PropertyInfo prop in GetSerializableProperties(elementType))
        {
            string jsonName = prop.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? prop.Name;
            props[jsonName] = BuildPropertySchema(prop.PropertyType, jsonName);
        }

        return new JsonObject
        {
            ["type"] = "object",
            ["description"] = $"{elementType.Name} ($type='{discriminator}'). Coordinates and dimensions are in printer dots.",
            ["properties"] = props,
            ["required"] = new JsonArray("$type"),
        };
    }

    private static IEnumerable<PropertyInfo> GetSerializableProperties(Type type)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (PropertyInfo prop in type.GetProperties(flags))
        {
            if (prop.GetIndexParameters().Length > 0)
            {
                continue;
            }

            bool isPublic = prop.GetMethod?.IsPublic == true;
            bool hasInclude = prop.GetCustomAttribute<JsonIncludeAttribute>() is not null;
            if (!isPublic && !hasInclude)
            {
                continue;
            }

            JsonIgnoreAttribute? ignore = prop.GetCustomAttribute<JsonIgnoreAttribute>();
            if (ignore is { Condition: JsonIgnoreCondition.Always })
            {
                continue;
            }

            // Skip computed read-only helpers like TextElement.IsBlock.
            if (prop.SetMethod is null && !typeof(System.Collections.IEnumerable).IsAssignableFrom(prop.PropertyType))
            {
                continue;
            }

            yield return prop;
        }
    }

    private static JsonObject BuildPropertySchema(Type type, string propertyName)
    {
        Type underlying = Nullable.GetUnderlyingType(type) ?? type;
        bool nullable = Nullable.GetUnderlyingType(type) is not null;

        JsonObject schema;
        if (underlying.IsEnum)
        {
            var enumValues = new JsonArray();
            foreach (string name in Enum.GetNames(underlying))
            {
                enumValues.Add(name);
            }

            schema = new JsonObject
            {
                ["type"] = "string",
                ["enum"] = enumValues,
            };
        }
        else if (underlying == typeof(string) || underlying == typeof(char) || underlying == typeof(Guid))
        {
            schema = new JsonObject { ["type"] = "string" };
            if (underlying == typeof(Guid))
            {
                schema["format"] = "uuid";
            }
        }
        else if (underlying == typeof(byte[]))
        {
            schema = new JsonObject { ["type"] = "string", ["contentEncoding"] = "base64" };
        }
        else if (underlying == typeof(bool))
        {
            schema = new JsonObject { ["type"] = "boolean" };
        }
        else if (underlying == typeof(int) || underlying == typeof(long))
        {
            schema = new JsonObject { ["type"] = "integer" };
        }
        else if (underlying == typeof(double) || underlying == typeof(float) || underlying == typeof(decimal))
        {
            schema = new JsonObject { ["type"] = "number" };
        }
        else if (IsDictionary(underlying))
        {
            schema = new JsonObject { ["type"] = "object" };
        }
        else if (IsList(underlying))
        {
            schema = new JsonObject { ["type"] = "array" };
        }
        else
        {
            schema = new JsonObject { ["type"] = "object" };
        }

        if (nullable && schema["type"] is JsonValue tv && tv.TryGetValue(out string? t))
        {
            schema["type"] = new JsonArray(t, "null");
        }

        if (Describe(propertyName) is { Length: > 0 } desc)
        {
            schema["description"] = desc;
        }

        return schema;
    }

    private static string Describe(string propertyName) =>
        PropertyDescriptions.TryGetValue(propertyName, out string? desc) ? desc : string.Empty;

    private static bool IsDictionary(Type type) =>
        typeof(System.Collections.IDictionary).IsAssignableFrom(type) ||
        (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IDictionary<,>));

    private static bool IsList(Type type) =>
        type != typeof(string) &&
        type != typeof(byte[]) &&
        typeof(System.Collections.IEnumerable).IsAssignableFrom(type);

    private static void CheckPositiveNumber(JsonObject obj, string name, List<string> errors)
    {
        if (!obj.TryGetPropertyValue(name, out JsonNode? node) ||
            node is not JsonValue val ||
            !val.TryGetValue(out double number) ||
            number <= 0)
        {
            errors.Add($"Property '{name}' must be a positive number.");
        }
    }
}
