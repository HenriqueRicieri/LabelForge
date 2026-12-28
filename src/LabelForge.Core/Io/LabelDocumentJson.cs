using System.Text.Json;
using System.Text.Json.Serialization;
using LabelForge.Core.Model;

namespace LabelForge.Core.Io;

/// <summary>
/// JSON serialization for label documents. This single format serves two purposes:
/// the .lfl project file on disk and the in-memory undo snapshots, so a document
/// that undoes correctly is also guaranteed to save and reopen correctly.
/// </summary>
public static class LabelDocumentJson
{
    public const int CurrentSchemaVersion = 2;

    internal static string? EditableProperty(Element element, string key) =>
        Options.GetTypeInfo(element.GetType()).Properties.FirstOrDefault(p =>
            p.Set is not null && string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase))?.Name;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private sealed record Envelope(int SchemaVersion, LabelDocument Document);

    public static string Serialize(LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        // Keep v1 byte-for-byte until an older reader would silently change the job.
        // Version 1 drops the ^FH indicator and always writes N for Code 128 Mod 10.
        int version = document.Elements.Any(e => e?.FieldHexIndicator is not null || RequestsCode128Digit(e)) ? 2 : 1;
        return JsonSerializer.Serialize(new Envelope(version, document), Options);
    }

    /// <summary>Serializes a single element (clipboard, cloning).</summary>
    public static string SerializeElement(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return JsonSerializer.Serialize(element, Options);
    }

    /// <summary>Deserializes a single element; the caller assigns a new Id when pasting.</summary>
    public static Element DeserializeElement(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return JsonSerializer.Deserialize<Element>(json, Options)
            ?? throw new JsonException("The payload is not a label element.");
    }

    /// <summary>Serializes a group of elements (multi-select clipboard).</summary>
    public static string SerializeElements(IEnumerable<Element> elements)
    {
        ArgumentNullException.ThrowIfNull(elements);
        return JsonSerializer.Serialize(elements.ToList(), Options);
    }

    public static List<Element> DeserializeElements(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return JsonSerializer.Deserialize<List<Element>>(json, Options)
            ?? throw new JsonException("The payload is not a list of label elements.");
    }

    public static LabelDocument Deserialize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        Envelope? envelope = JsonSerializer.Deserialize<Envelope>(json, Options);
        if (envelope?.Document?.Elements is null || envelope.Document.Elements.Any(e => e is null))
        {
            throw new JsonException("The file does not contain a label document.");
        }

        if (envelope.SchemaVersion > CurrentSchemaVersion)
        {
            throw new JsonException(
                $"The file uses schema version {envelope.SchemaVersion}; this build supports up to {CurrentSchemaVersion}.");
        }

        if (envelope.SchemaVersion < 1)
        {
            throw new JsonException(
                $"The file uses schema version {envelope.SchemaVersion}; this build supports versions 1 to {CurrentSchemaVersion}.");
        }

        ValidateDocument(envelope.Document);

        // 0.10.0 could retain the unused Interleaved 2 of 5 flag after switching
        // symbologies. Development builds used the same v1 bytes for an intentional
        // ^BC request. Only a human can tell which job the label should produce.
        if (envelope.SchemaVersion < 2 && envelope.Document.Elements.Any(RequestsCode128Digit))
        {
            throw new Code128ReviewRequiredException(envelope.Document);
        }

        return envelope.Document;
    }

    internal static void ValidateDocument(LabelDocument document)
    {
        if (!double.IsFinite(document.WidthMm) || document.WidthMm <= 0)
        {
            throw new JsonException($"Label width must be a positive finite number, not {document.WidthMm}.");
        }

        if (!double.IsFinite(document.HeightMm) || document.HeightMm <= 0)
        {
            throw new JsonException($"Label height must be a positive finite number, not {document.HeightMm}.");
        }

        if (document.Dpmm <= 0)
        {
            throw new JsonException($"Print density must be a positive integer, not {document.Dpmm}.");
        }

        var ids = new HashSet<Guid>();
        foreach (Element element in document.Elements)
        {
            if (element.Id == Guid.Empty)
            {
                throw new JsonException("Every element must have a non-empty Id.");
            }

            if (!ids.Add(element.Id))
            {
                throw new JsonException($"Duplicate element Id '{element.Id}'.");
            }

            ValidateElement(element);
        }
    }

    private static void ValidateElement(Element element)
    {
        switch (element)
        {
            case TextElement text when !ZplFont.IsSupported(text.Font):
                throw new JsonException($"Text font '{text.Font}' is not supported.");
            case BarcodeElement barcode when !double.IsFinite(barcode.WideBarRatio) || barcode.WideBarRatio <= 0:
                throw new JsonException($"Barcode wide bar ratio must be positive, not {barcode.WideBarRatio}.");
            case QrCodeElement qr when qr.Magnification < 1:
                throw new JsonException($"QR magnification must be positive, not {qr.Magnification}.");
            case DataMatrixElement matrix when matrix.ModuleSizeDots is < 1 or > 20:
                throw new JsonException(
                    $"Data Matrix module size must be between 1 and 20 dots, not {matrix.ModuleSizeDots}.");
            case Pdf417Element pdf when pdf.ModuleWidthDots is < 1 or > 10:
                throw new JsonException(
                    $"PDF417 module width must be between 1 and 10 dots, not {pdf.ModuleWidthDots}.");
            case Pdf417Element pdf when pdf.SecurityLevel is < 0 or > 8:
                throw new JsonException(
                    $"PDF417 security level must be between 0 and 8, not {pdf.SecurityLevel}.");
            case Pdf417Element pdf when pdf.DataColumns is < 0 or > Pdf417Metrics.MaxColumns:
                throw new JsonException(
                    $"PDF417 data columns must be between 1 and {Pdf417Metrics.MaxColumns}, or 0 for automatic, not {pdf.DataColumns}.");
            case ImageElement image when image.Threshold is < 1 or > 254:
                throw new JsonException($"Image threshold must be between 1 and 254, not {image.Threshold}.");
            case BoxElement box when box.CornerRoundness is < 0 or > 8:
                throw new JsonException(
                    $"Box corner roundness must be between 0 and 8, not {box.CornerRoundness}.");
        }
    }

    internal static bool RequestsCode128Digit(Element? e) =>
        e is BarcodeElement { Symbology: BarcodeSymbology.Code128, AddCheckDigit: true };
}

/// <summary>A v1 label that needs a decision before it can be used for output.</summary>
public sealed class Code128ReviewRequiredException : JsonException
{
    private readonly LabelDocument _document;

    internal Code128ReviewRequiredException(LabelDocument document)
        : base("Ambiguous Code 128 Mod 10 flag in a version 1 project. Open it in Designer and save a reviewed copy.")
    {
        _document = document;
        AffectedCount = document.Elements.Count(LabelDocumentJson.RequestsCode128Digit);
    }

    public int AffectedCount { get; }

    public LabelDocument Resolve(bool requestDigit)
    {
        var copy = _document.CopyForRender();
        foreach (var barcode in copy.Elements.OfType<BarcodeElement>().Where(LabelDocumentJson.RequestsCode128Digit))
        {
            barcode.AddCheckDigit = requestDigit;
        }

        return copy;
    }
}
