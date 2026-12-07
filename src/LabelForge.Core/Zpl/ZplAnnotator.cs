using LabelForge.Core.Model;
using LabelForge.Core.Templating;

namespace LabelForge.Core.Zpl;

/// <summary>Human-readable annotation for one ZPL command in a source stream.</summary>
public sealed record ZplAnnotation(
    ZplCommandSpan Span,
    string CommandText,
    string Summary,
    string Category,
    IReadOnlyList<string> Markers);

/// <summary>Location of a diagnostic token inside a ZPL source string.</summary>
public sealed record ZplDiagnosticLocation(
    string Token,
    string Message,
    string Severity,
    int Line,
    int Offset,
    int Length);

/// <summary>
/// Deterministic ZPL command explainer built over <see cref="ZplCommandReader"/>.
/// Walks a ZPL document once, attaches concise one-line descriptions to every standard
/// command (plus any template markers found in field data), and maps renderer
/// diagnostics back to exact source lines for editor navigation.
/// </summary>
public static class ZplAnnotator
{
    /// <summary>Annotates every ZPL command in <paramref name="zpl"/>.</summary>
    public static IReadOnlyList<ZplAnnotation> Annotate(string? zpl, MarkerSyntax? markerSyntax = null)
    {
        if (string.IsNullOrEmpty(zpl))
        {
            return [];
        }

        MarkerSyntax syntax = markerSyntax ?? MarkerSyntax.Default;
        var list = new List<ZplAnnotation>();
        foreach (ZplCommandSpan span in ZplCommandReader.ReadWithSpans(zpl))
        {
            string cmd = $"{span.Command.Prefix}{span.Command.Code}";
            IReadOnlyList<string> markers = ExtractMarkers(span.Command, syntax);
            (string category, string summary) = Describe(span.Command, markers);
            list.Add(new ZplAnnotation(span, cmd, summary, category, markers));
        }

        return list;
    }

    /// <summary>Returns the annotation whose source span covers <paramref name="offset"/>,
    /// or null when the offset lies outside any command.</summary>
    public static ZplAnnotation? FindAtOffset(IReadOnlyList<ZplAnnotation> annotations, int offset)
    {
        ArgumentNullException.ThrowIfNull(annotations);
        if (offset < 0 || annotations.Count == 0)
        {
            return null;
        }

        int lo = 0;
        int hi = annotations.Count - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) / 2);
            ZplCommandSpan span = annotations[mid].Span;
            if (offset < span.Offset)
            {
                hi = mid - 1;
            }
            else if (offset >= span.Offset + span.Length)
            {
                lo = mid + 1;
            }
            else
            {
                return annotations[mid];
            }
        }

        return null;
    }

    /// <summary>Convenience helper that parses and looks up one offset directly.</summary>
    public static ZplAnnotation? AnnotateAtOffset(string? zpl, int offset, MarkerSyntax? markerSyntax = null) =>
        FindAtOffset(Annotate(zpl, markerSyntax), offset);

    /// <summary>Finds the first occurrence of a raw command token (such as <c>^RF</c> or
    /// <c>^PMY</c>) inside <paramref name="annotations"/>.</summary>
    public static ZplCommandSpan? LocateCommandToken(IReadOnlyList<ZplAnnotation> annotations, string token)
    {
        ArgumentNullException.ThrowIfNull(annotations);
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        string trimmed = token.Trim();
        // Extract leading ^XX / ~XX command prefix if present in a longer diagnostic string.
        int prefixIndex = trimmed.IndexOfAny(['^', '~']);
        if (prefixIndex < 0 || prefixIndex + 2 >= trimmed.Length)
        {
            return null;
        }

        string tail = trimmed[prefixIndex..];
        string fullToken = tail.Split([' ', ':', ';', '\r', '\n', '\t'], 2)[0];
        string codeKey = fullToken.Length >= 3 ? fullToken[..3].ToUpperInvariant() : fullToken.ToUpperInvariant();

        // Exact command + parameters match first, then code match.
        ZplCommandSpan? fallback = null;
        foreach (ZplAnnotation a in annotations)
        {
            string raw = $"{a.CommandText}{a.Span.Command.Parameters.Trim()}";
            if (raw.StartsWith(fullToken, StringComparison.OrdinalIgnoreCase))
            {
                return a.Span;
            }

            if (fallback is null && string.Equals(a.CommandText, codeKey, StringComparison.OrdinalIgnoreCase))
            {
                fallback = a.Span;
            }
        }

        return fallback;
    }

    private static IReadOnlyList<string> ExtractMarkers(ZplCommand command, MarkerSyntax syntax)
    {
        if (command.Prefix != '^' || command.Code is not ("FD" or "FV"))
        {
            return [];
        }

        var markers = new List<string>();
        foreach (TemplateSegment seg in TemplateScanner.Scan(command.Parameters, syntax))
        {
            if (seg.Kind is TemplateSegmentKind.Variable or TemplateSegmentKind.Directive or TemplateSegmentKind.FunctionCall &&
                !string.IsNullOrWhiteSpace(seg.Inner))
            {
                markers.Add(seg.Inner.Trim());
            }
        }

        return markers;
    }

    private static (string Category, string Summary) Describe(ZplCommand c, IReadOnlyList<string> markers)
    {
        string raw = $"{c.Prefix}{c.Code}";
        string trimmed = c.Parameters.Trim();

        if (c.Prefix == '~')
        {
            return c.Code switch
            {
                "DG" => ("Graphic", $"Download graphic into printer memory ({FirstArg(c, "image")})"),
                "DY" => ("Graphic", $"Download graphic or font object ({FirstArg(c, "object")})"),
                "HS" => ("Control", "Host status query (requests 3-line printer status reply)"),
                "HI" => ("Control", "Host identification query (model, firmware, dpi, memory)"),
                "SD" => ("Control", $"Set darkness level ({FirstArg(c, "default")})"),
                "JA" => ("Control", "Cancel all formats in printer buffer"),
                "JR" => ("Control", "Power-on reset printer"),
                "PS" => ("Control", "Print start (resume paused printer)"),
                "PP" => ("Control", "Programmable pause"),
                _ => ("Control", $"Printer control command {raw}"),
            };
        }

        // ^A0..^AZ and ^A@ font selection
        if (c.Code.Length == 2 && c.Code[0] == 'A')
        {
            if (c.Code == "A@")
            {
                return ("Text", $"Use named printer font ({trimmed})");
            }

            char font = c.Code[1];
            string orient = OrientationName(c.Arg(0));
            string h = c.Arg(1);
            string w = c.Arg(2);
            string size = !string.IsNullOrEmpty(h)
                ? (!string.IsNullOrEmpty(w) ? $"{h}x{w} dots" : $"height {h} dots")
                : "default size";
            return ("Text", $"Select font {font} ({orient}, {size})");
        }

        return c.Code switch
        {
            "XA" => ("Format", "Start of label format"),
            "XZ" => ("Format", "End of label format (print)"),
            "CI" => ("Encoding", DescribeCodePage(c.Arg(0))),
            "PW" => ("Layout", $"Print width: {FirstArg(c, "default")} dots"),
            "LL" => ("Layout", $"Label length: {FirstArg(c, "default")} dots"),
            "LH" => ("Layout", $"Label home origin: ({c.Arg(0)}, {c.Arg(1)}) dots"),
            "LT" => ("Layout", $"Label top vertical shift: {FirstArg(c, "0")} dots"),
            "LS" => ("Layout", $"Label shift horizontal offset: {FirstArg(c, "0")} dots"),
            "FO" => ("Position", $"Field origin (top-left) at ({c.Arg(0)}, {c.Arg(1)}) dots"),
            "FT" => ("Position", $"Field typeset (baseline) at ({c.Arg(0)}, {c.Arg(1)}) dots"),
            "FS" => ("Field", "End of field definition"),
            "FD" => ("Field", DescribeFieldData(trimmed, markers)),
            "FV" => ("Field", DescribeFieldData(trimmed, markers, variable: true)),
            "FH" => ("Encoding", $"Field hexadecimal indicator (prefix '{(string.IsNullOrEmpty(trimmed) ? "_" : trimmed[..1])}')"),
            "FR" => ("Style", "Field reverse print (invert ink over background)"),
            "LR" => ("Style", $"Label reverse print ({(trimmed.StartsWith('Y') ? "on" : "off")})"),
            "CF" => ("Text", $"Set default font ({trimmed})"),
            "FB" => ("Text", $"Field block wrap: width {c.Arg(0)} dots, max {NonEmpty(c.Arg(1), "1")} line(s), align {JustificationName(c.Arg(3))}"),
            "TB" => ("Text", $"Text block: width {c.Arg(1)} dots, height {c.Arg(2)} dots"),
            "FW" => ("Layout", $"Set default field orientation ({OrientationName(c.Arg(0))})"),
            "GB" => ("Graphic", $"Graphic box: {NonEmpty(c.Arg(0), "1")}x{NonEmpty(c.Arg(1), "1")} dots, border {NonEmpty(c.Arg(2), "1")}"),
            "GE" => ("Graphic", $"Graphic ellipse: {NonEmpty(c.Arg(0), "1")}x{NonEmpty(c.Arg(1), "1")} dots, border {NonEmpty(c.Arg(2), "1")}"),
            "GC" => ("Graphic", $"Graphic circle: diameter {NonEmpty(c.Arg(0), "3")} dots, border {NonEmpty(c.Arg(1), "1")}"),
            "GD" => ("Graphic", $"Graphic diagonal line: {NonEmpty(c.Arg(0), "3")}x{NonEmpty(c.Arg(1), "3")} dots"),
            "GF" => ("Graphic", $"Inline graphic field ({c.Arg(0)}, {c.Arg(1)} bytes)"),
            "XG" => ("Graphic", $"Recall downloaded graphic ({FirstArg(c, "image")})"),
            "BY" => ("Barcode", $"Barcode defaults: module width {NonEmpty(c.Arg(0), "2")} dots, ratio {NonEmpty(c.Arg(1), "3.0")}, height {NonEmpty(c.Arg(2), "10")}"),
            "BC" => ("Barcode", $"Code 128 barcode ({OrientationName(c.Arg(0))}, height {NonEmpty(c.Arg(1), "default")} dots)"),
            "B3" => ("Barcode", $"Code 39 barcode ({OrientationName(c.Arg(0))}, height {NonEmpty(c.Arg(2), "default")} dots)"),
            "BE" => ("Barcode", $"EAN-13 barcode ({OrientationName(c.Arg(0))}, height {NonEmpty(c.Arg(1), "default")} dots)"),
            "BU" => ("Barcode", $"UPC-A barcode ({OrientationName(c.Arg(0))}, height {NonEmpty(c.Arg(1), "default")} dots)"),
            "B2" => ("Barcode", $"Interleaved 2 of 5 barcode ({OrientationName(c.Arg(0))}, height {NonEmpty(c.Arg(1), "default")} dots)"),
            "BQ" => ("Barcode", $"QR Code (model {NonEmpty(c.Arg(1), "2")}, magnification {NonEmpty(c.Arg(2), "1")})"),
            "BX" => ("Barcode", DescribeDataMatrix(c)),
            "B7" => ("Barcode", $"PDF417 2D barcode ({OrientationName(c.Arg(0))}, row height {NonEmpty(c.Arg(1), "default")} dots)"),
            "PQ" => ("Job", $"Print quantity: {NonEmpty(c.Arg(0), "1")} label(s)"),
            "MD" => ("Job", $"Media darkness delta: {NonEmpty(trimmed, "0")}"),
            "PR" => ("Job", $"Print speed: {NonEmpty(c.Arg(0), "default")} ips"),
            "MM" => ("Job", $"Print mode ({PrintModeName(c.Arg(0))})"),
            "MN" => ("Job", $"Media tracking ({MediaTrackingName(c.Arg(0))})"),
            "PM" => ("Job", $"Print mirror image ({(trimmed.StartsWith('Y') ? "on" : "off")})"),
            "PO" => ("Job", $"Print orientation ({(trimmed.StartsWith('I') ? "inverted 180 deg" : "normal")})"),
            "MU" => ("Layout", $"Set units of measurement ({trimmed})"),
            "MC" => ("Layout", $"Map clear ({(trimmed.StartsWith('N') ? "keep bitmap" : "clear bitmap")})"),
            "SN" => ("Dynamic", $"Serialization data (start {c.Arg(0)}, step {NonEmpty(c.Arg(1), "1")})"),
            "FC" => ("Dynamic", $"Field clock indicators ({trimmed})"),
            "FX" => ("Comment", $"Comment: {Truncate(trimmed, 60)}"),
            "RF" => ("RFID", "Read/Write RFID format (requires RFID printer)"),
            "XF" => ("Format", $"Recall stored label format ({FirstArg(c, "format")})"),
            "DF" => ("Format", $"Download label format to printer memory ({FirstArg(c, "format")})"),
            _ => ("ZPL", $"ZPL command {raw}{(string.IsNullOrEmpty(trimmed) ? string.Empty : $" ({Truncate(trimmed, 40)})")}"),
        };
    }

    private static string DescribeDataMatrix(ZplCommand c)
    {
        string summary = $"Data Matrix ({OrientationName(c.Arg(0))}, module {NonEmpty(c.Arg(1), "default")} dots, quality {NonEmpty(c.Arg(2), "200")}";
        string escape = c.Arg(6);
        if (!string.IsNullOrEmpty(escape))
        {
            summary += $", escape '{escape}'";
        }

        string aspect = c.Arg(7);
        if (aspect == "2")
        {
            summary += ", rectangular";
        }

        return summary + ")";
    }

    private static string DescribeCodePage(string value) => value switch
    {
        "0" => "Character set: single-byte USA1 / CP850 (^CI0)",
        "13" => "Character set: Zebra Code Page 850 (^CI13)",
        "27" => "Character set: Windows-1252 (^CI27)",
        "28" => "Character set: UTF-8 Unicode (^CI28, firmware x.14+)",
        "29" => "Character set: UTF-16 Big-Endian (^CI29)",
        "30" => "Character set: UTF-16 Little-Endian (^CI30)",
        "" => "Change international font/encoding (^CI)",
        _ => $"Change international font/encoding to code page {value} (^CI{value})",
    };

    private static string DescribeFieldData(string text, IReadOnlyList<string> markers, bool variable = false)
    {
        string kind = variable ? "Field variable" : "Field data";
        string preview = Truncate(text, 48);
        if (markers.Count > 0)
        {
            return $"{kind}: \"{preview}\" (markers: {string.Join(", ", markers)})";
        }

        return string.IsNullOrEmpty(preview) ? kind : $"{kind}: \"{preview}\"";
    }

    private static string OrientationName(string value) => value.ToUpperInvariant() switch
    {
        "R" => "rotated 90 deg",
        "I" => "inverted 180 deg",
        "B" => "bottom-up 270 deg",
        _ => "normal",
    };

    private static string JustificationName(string value) => value.ToUpperInvariant() switch
    {
        "C" => "center",
        "R" => "right",
        "J" => "justified",
        _ => "left",
    };

    private static string PrintModeName(string value) => value.ToUpperInvariant() switch
    {
        "T" => "tear-off",
        "P" => "peel-off",
        "R" => "rewind",
        "A" => "applicator",
        "C" => "cutter",
        "D" => "delayed cut",
        _ => string.IsNullOrEmpty(value) ? "default" : value,
    };

    private static string MediaTrackingName(string value) => value.ToUpperInvariant() switch
    {
        "N" => "continuous",
        "Y" => "non-continuous gap/web",
        "W" => "web sensing",
        "M" => "black mark",
        "A" => "auto-detect",
        _ => string.IsNullOrEmpty(value) ? "default" : value,
    };

    private static string FirstArg(ZplCommand c, string fallback) => NonEmpty(c.Arg(0), fallback);

    private static string NonEmpty(string value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : $"{value[..maxLength]}...";
}
