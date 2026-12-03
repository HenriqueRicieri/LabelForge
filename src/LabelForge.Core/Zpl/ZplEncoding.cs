using System.Text;
using LabelForge.Core.Model;

namespace LabelForge.Core.Zpl;

/// <summary>Low-level ZPL text helpers: orientation letters and field-data escaping.</summary>
public static class ZplEncoding
{
    /// <summary>The ZPL orientation letter for an <see cref="Orientation"/>.</summary>
    public static string Letter(this Orientation orientation) => orientation switch
    {
        Orientation.Normal => "N",
        Orientation.Rotated90 => "R",
        Orientation.Rotated180 => "I",
        Orientation.Rotated270 => "B",
        _ => "N",
    };

    /// <summary>
    /// Builds a field-data segment, escaping the ZPL control characters '^', '~', and
    /// the field-hex escape character '_'. When any are present it emits the field
    /// hexadecimal indicator (^FH_) and hex-escapes those characters as _XX. Other
    /// characters (including UTF-8 text handled by ^CI28) pass through unchanged.
    ///
    /// Template markers are the exception, and they have to be: '_' is both ZPL's escape
    /// character and the commonest word separator in a field name, so escaping inside a
    /// marker turns ##CODIGO_BARRAS## into ##CODIGO_5FBARRAS## and the system that fills
    /// the marker in no longer recognises its own field. A marker is not data for the
    /// printer, it is a placeholder another system replaces first, so it travels through
    /// verbatim. The importer skips markers for the same reason and the two stay
    /// symmetric.
    /// </summary>
    /// <returns>Either "^FD{data}^FS" or "^FH_^FD{escaped}^FS".</returns>
    public static string FieldData(
        string data,
        Model.MarkerSyntax? markers = null,
        Model.TextEncodingMode encoding = Model.TextEncodingMode.Utf8)
    {
        ArgumentNullException.ThrowIfNull(data);
        Model.MarkerSyntax syntax = markers ?? Model.MarkerSyntax.Default;

        Templating.TemplateSegment[] segments =
            Templating.TemplateScanner.Scan(data, syntax).ToArray();

        bool legacy850 = encoding == Model.TextEncodingMode.Legacy850;
        bool needsHex = segments.Any(
            s => s.Kind == Templating.TemplateSegmentKind.Literal && NeedsHex(s.Text, legacy850));

        if (!needsHex)
        {
            return $"^FD{data}^FS";
        }

        var sb = new StringBuilder(data.Length + 8);
        sb.Append("^FH_^FD");
        foreach (Templating.TemplateSegment segment in segments)
        {
            if (segment.Kind != Templating.TemplateSegmentKind.Literal)
            {
                sb.Append(segment.Text);
                continue;
            }

            foreach (char c in segment.Text)
            {
                if (c is '^' or '~' or '_')
                {
                    sb.Append('_').Append(((int)c).ToString("X2"));
                }
                else if (legacy850 && c > 0x7F && ZplCodePage.TryEncodeCp850(c, out byte cp850Byte))
                {
                    sb.Append('_').Append(cp850Byte.ToString("X2"));
                }
                else
                {
                    sb.Append(c);
                }
            }
        }

        sb.Append("^FS");
        return sb.ToString();
    }

    /// <summary>
    /// Builds a field-data segment for a GS1 DataMatrix (^BX with explicit escape parameter g).
    /// Unlike <see cref="FieldData"/>, this leaves <paramref name="escape"/> unescaped so
    /// ^BX escape sequences (such as _1 for FNC1 and __ for a literal underscore) reach the
    /// barcode command intact instead of being consumed by ^FH_. When ZPL control characters
    /// ('^', '~') or Legacy CP850 bytes appear outside template markers, an alternate ^FH
    /// indicator ('\' when escape is '_') is used so ^FH never collides with ^BX.
    /// </summary>
    public static string DataMatrixFieldData(
        string escapedData,
        char escape = '_',
        Model.MarkerSyntax? markers = null,
        Model.TextEncodingMode encoding = Model.TextEncodingMode.Utf8)
    {
        ArgumentNullException.ThrowIfNull(escapedData);
        Model.MarkerSyntax syntax = markers ?? Model.MarkerSyntax.Default;

        Templating.TemplateSegment[] segments =
            Templating.TemplateScanner.Scan(escapedData, syntax).ToArray();

        bool legacy850 = encoding == Model.TextEncodingMode.Legacy850;
        bool needsHex = segments.Any(
            s => s.Kind == Templating.TemplateSegmentKind.Literal && NeedsDataMatrixHex(s.Text, legacy850));

        if (!needsHex)
        {
            return $"^FD{escapedData}^FS";
        }

        char hexIndicator = escape == '_' ? '\\' : '_';
        var sb = new StringBuilder(escapedData.Length + 8);
        sb.Append("^FH").Append(hexIndicator).Append("^FD");
        foreach (Templating.TemplateSegment segment in segments)
        {
            if (segment.Kind != Templating.TemplateSegmentKind.Literal)
            {
                sb.Append(segment.Text);
                continue;
            }

            foreach (char c in segment.Text)
            {
                if (c == '^' || c == '~' || c == hexIndicator)
                {
                    sb.Append(hexIndicator).Append(((int)c).ToString("X2"));
                }
                else if (legacy850 && c > 0x7F && ZplCodePage.TryEncodeCp850(c, out byte cp850Byte))
                {
                    sb.Append(hexIndicator).Append(cp850Byte.ToString("X2"));
                }
                else
                {
                    sb.Append(c);
                }
            }
        }

        sb.Append("^FS");
        return sb.ToString();
    }

    private static bool NeedsDataMatrixHex(string text, bool legacy850)
    {
        foreach (char c in text)
        {
            if (c is '^' or '~')
            {
                return true;
            }

            if (legacy850 && c > 0x7F && ZplCodePage.TryEncodeCp850(c, out _))
            {
                return true;
            }
        }

        return false;
    }

    private static bool NeedsHex(string text, bool legacy850)
    {
        foreach (char c in text)
        {
            if (c is '^' or '~' or '_')
            {
                return true;
            }

            if (legacy850 && c > 0x7F && ZplCodePage.TryEncodeCp850(c, out _))
            {
                return true;
            }
        }

        return false;
    }
}
