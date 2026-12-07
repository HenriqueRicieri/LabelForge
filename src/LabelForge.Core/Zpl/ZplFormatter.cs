using System.Text;

namespace LabelForge.Core.Zpl;

/// <summary>
/// Lossless ZPL pretty-printer built over <see cref="ZplCommandReader"/>.
/// Splits minified single-line ZPL streams into readable lines (one line per label-header
/// command and one line per <c>^FO/^FT ... ^FS</c> field) while preserving every byte inside
/// <c>^FD</c>, <c>^FV</c>, <c>^GF</c>, <c>~DG</c>, <c>^FX</c>, comments, and template
/// directives untouched.
/// </summary>
public static class ZplFormatter
{
    public static string Format(string? zpl)
    {
        if (string.IsNullOrWhiteSpace(zpl))
        {
            return zpl ?? string.Empty;
        }

        List<ZplCommandSpan> spans = [.. ZplCommandReader.ReadWithSpans(zpl)];
        if (spans.Count == 0)
        {
            return zpl;
        }

        var sb = new StringBuilder(zpl.Length + (spans.Count * 2));
        bool inField = false;
        int cursor = 0;

        for (int idx = 0; idx < spans.Count; idx++)
        {
            ZplCommandSpan span = spans[idx];
            int nextOffset = idx + 1 < spans.Count ? spans[idx + 1].Offset : zpl.Length;

            // Emit any leading preamble / comments / directives before this command.
            if (span.Offset > cursor)
            {
                AppendStandaloneBlock(sb, zpl[cursor..span.Offset]);
            }

            string code = span.Command.Code;
            char prefix = span.Command.Prefix;
            string rawSlice = zpl[span.Offset..nextOffset];

            // Separate trailing non-command lines (comments or ##@DIRECTIVE## lines) that
            // ZplCommandReader attached to the end of this command's parameter slice.
            (string cmdPart, string trailingText) = SplitTrailingLines(prefix, code, rawSlice);

            bool startsField = prefix == '^' && code is "FO" or "FT";
            bool endsField = prefix == '^' && code == "FS";
            bool isBlockBoundary = prefix == '^' && code is "XA" or "XZ";
            bool isStandaloneCommand = prefix == '~' || code is "FX";

            if (startsField)
            {
                EnsureNewLine(sb);
                sb.Append(cmdPart);
                inField = true;
            }
            else if (isBlockBoundary)
            {
                EnsureNewLine(sb);
                sb.Append(cmdPart);
                sb.Append('\n');
                inField = false;
            }
            else if (endsField)
            {
                sb.Append(cmdPart);
                sb.Append('\n');
                inField = false;
            }
            else if (isStandaloneCommand)
            {
                EnsureNewLine(sb);
                sb.Append(cmdPart);
                sb.Append('\n');
                inField = false;
            }
            else if (inField)
            {
                sb.Append(cmdPart);
            }
            else
            {
                EnsureNewLine(sb);
                sb.Append(cmdPart);
                sb.Append('\n');
            }

            if (trailingText.Length > 0)
            {
                AppendStandaloneBlock(sb, trailingText);
                inField = false;
            }

            cursor = nextOffset;
        }

        if (cursor < zpl.Length)
        {
            AppendStandaloneBlock(sb, zpl[cursor..]);
        }

        return sb.ToString().TrimEnd('\r', '\n');
    }

    private static (string CommandPart, string TrailingLines) SplitTrailingLines(
        char prefix, string code, string rawSlice)
    {
        // Never modify whitespace or newlines inside literal data or bitmap payloads.
        if (prefix == '^' && code is "FD" or "FV" or "GF")
        {
            return (rawSlice, string.Empty);
        }

        if (prefix == '~' && code is "DG" or "DY")
        {
            return (rawSlice.TrimEnd('\r', '\n'), string.Empty);
        }

        int nl = rawSlice.IndexOfAny(['\r', '\n']);
        if (nl < 0)
        {
            return (rawSlice.TrimEnd(), string.Empty);
        }

        string firstLine = rawSlice[..nl].TrimEnd();
        string rest = rawSlice[nl..];
        return string.IsNullOrWhiteSpace(rest)
            ? (firstLine, string.Empty)
            : (firstLine, rest);
    }

    private static void AppendStandaloneBlock(StringBuilder sb, string block)
    {
        foreach (string rawLine in block.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
        {
            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            EnsureNewLine(sb);
            sb.Append(trimmed);
            sb.Append('\n');
        }
    }

    private static void EnsureNewLine(StringBuilder sb)
    {
        if (sb.Length > 0 && sb[^1] != '\n')
        {
            sb.Append('\n');
        }
    }
}
