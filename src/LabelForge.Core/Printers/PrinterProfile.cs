using LabelForge.Core.Model;

namespace LabelForge.Core.Printers;

/// <summary>
/// A Zebra printer model at a specific density. Drives label-setup defaults and
/// design-time validation (warn, never block, when a design exceeds the head).
/// </summary>
public sealed record PrinterProfile(
    string Id,
    string ModelName,
    int Dpi,
    int Dpmm,
    double MaxPrintWidthMm,
    string? Firmware = null,
    FirmwareGeneration FirmwareFallback = FirmwareGeneration.Unknown,
    bool IsUserDefined = false)
{
    /// <summary>Sentinel meaning "no specific printer": no density push, no validation.</summary>
    public static PrinterProfile Any { get; } = new("any", "Any printer", 0, 0, 0);

    public bool IsAny => Dpmm == 0;

    public int MaxPrintWidthDots => IsAny ? 0 : Units.MmToDots(MaxPrintWidthMm, Dpmm);

    /// <summary>Short human-readable firmware suffix, or empty when unknown.</summary>
    public string FirmwareLabel =>
        !string.IsNullOrWhiteSpace(Firmware)
            ? Firmware.Trim()
            : FirmwareFallback switch
            {
                FirmwareGeneration.LegacyPre14 => "pre-x.14",
                FirmwareGeneration.Modern14OrLater => "x.14+",
                _ => string.Empty,
            };

    /// <summary>Design-time warnings for a document targeted at this printer.</summary>
    public IReadOnlyList<string> Validate(LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (IsAny)
        {
            return [];
        }

        var warnings = new List<string>();
        if (document.Dpmm != Dpmm)
        {
            warnings.Add($"Label density ({document.Dpmm} dpmm) differs from the printer ({Dpmm} dpmm)");
        }

        // The web is what has to fit under the head, and on multi-across stock that is
        // wider than the label: three 40 mm labels are 120 mm of print on a 104 mm head,
        // and each one of them looks perfectly printable on its own.
        double webMm = document.WebWidthMm;
        if (webMm > MaxPrintWidthMm)
        {
            int columns = AcrossLayout.Columns(document);
            warnings.Add(columns > 1
                ? FormattableString.Invariant($"Web width {webMm / 10:0.###} cm ({columns} across) exceeds the print head ({MaxPrintWidthMm / 10:0.###} cm)")
                : FormattableString.Invariant($"Label width {webMm / 10:0.###} cm exceeds the print head ({MaxPrintWidthMm / 10:0.###} cm)"));
        }

        foreach (var finding in FirmwareRules.CheckDocument(document, this))
        {
            warnings.Add(finding.Message);
        }

        return warnings;
    }

    public override string ToString()
    {
        if (IsAny)
        {
            return ModelName;
        }

        string details = FirmwareLabel.Length > 0 ? $"{Dpi} dpi, {FirmwareLabel}" : $"{Dpi} dpi";
        return IsUserDefined ? $"{ModelName} ({details}) - my printer" : $"{ModelName} ({details})";
    }
}

/// <summary>Starter catalog of common Zebra printers; extended over time.</summary>
public static class PrinterCatalog
{
    public static IReadOnlyList<PrinterProfile> All { get; } =
    [
        PrinterProfile.Any,
        new("zd421-203", "Zebra ZD421", 203, 8, 104),
        new("zd421-300", "Zebra ZD421", 300, 12, 104),
        new("gk420d", "Zebra GK420d", 203, 8, 104),
        new("gx430t", "Zebra GX430t", 300, 12, 104),
        new("zt411-203", "Zebra ZT411", 203, 8, 104),
        new("zt411-300", "Zebra ZT411", 300, 12, 104),
        new("zt411-600", "Zebra ZT411", 600, 24, 104),
    ];
}
