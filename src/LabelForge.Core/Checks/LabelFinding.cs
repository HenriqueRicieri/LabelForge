namespace LabelForge.Core.Checks;

/// <summary>How severe a label or ZPL check finding is.</summary>
public enum FindingSeverity
{
    /// <summary>Advisory note or deliberate configuration (for example suppressed print,
    /// inferred size, small text or tight die-cut margin).</summary>
    Info,

    /// <summary>The label can print, but output is likely degraded, clipped, wrong or
    /// unscannable (for example crowded quiet zone, GS1 structure, head width mismatch).</summary>
    Warning,

    /// <summary>The element or ZPL will fail to encode or render as designed.</summary>
    Error,
}

/// <summary>Stable machine-readable codes emitted by <see cref="LabelChecks"/> and
/// <see cref="ZplChecks"/>.</summary>
public static class FindingCodes
{
    public const string BarcodeData = "barcode.data";
    public const string BarcodeDecodeFailed = "barcode.decode.failed";
    public const string BarcodeDecodeMismatch = "barcode.decode.mismatch";
    public const string Gs1Structure = "gs1.structure";
    public const string QuietZoneCrowded = "quietzone.crowded";
    public const string QuietZoneOffLabel = "quietzone.offlabel";
    public const string FieldUnknown = "field.unknown";
    public const string MarkerMalformed = "marker.malformed";
    public const string PlacementOffLabel = "placement.offlabel";
    public const string PlacementClipped = "placement.clipped";
    public const string PlacementSuppressed = "placement.suppressed";
    public const string PlacementEdge = "placement.edge";
    public const string TextSmall = "text.small";
    public const string PrinterDensity = "printer.density";
    public const string PrinterHeadWidth = "printer.headwidth";
    public const string PrinterFirmware = "printer.firmware";
    public const string EncodingUnencodable = "encoding.unencodable";

    public const string ZplImportLoss = "zpl.importloss";
    public const string ZplCommandUnsupported = "zpl.unsupported";
    public const string ZplPreviewGap = "zpl.previewgap";
    public const string ZplRenderError = "zpl.rendererror";
    public const string ZplMeasuredSize = "zpl.measuredsize";
}

/// <summary>One structured diagnostic produced by <see cref="LabelChecks"/> or
/// <see cref="ZplChecks"/>.</summary>
/// <param name="Code">Stable code from <see cref="FindingCodes"/>.</param>
/// <param name="Severity">Error, Warning or Info.</param>
/// <param name="ElementIds">IDs of the affected elements in the document, if any.</param>
/// <param name="Message">Human-readable description of the problem.</param>
public sealed record LabelFinding(
    string Code,
    FindingSeverity Severity,
    IReadOnlyList<Guid> ElementIds,
    string Message);
