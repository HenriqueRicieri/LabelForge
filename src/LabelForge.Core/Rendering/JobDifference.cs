using System.Globalization;
using System.Text;
using LabelForge.Core.Model;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;

namespace LabelForge.Core.Rendering;

public enum JobChange { Data, Position, Command, Structure, Encoding }

/// <summary>First meaningful difference across all formats. The source location belongs
/// to the original editor text, even when filling a previous marker added a ^FH.</summary>
public sealed record JobDifference(
    JobChange Kind, int Format, int? Field, string[] Markers, ZplCommandSpan? Source,
    ZplCommandSpan? Other, string Expected, string Actual)
{
    private readonly record struct Token(ZplCommandSpan Span, int Format, int? Field, string Value)
    {
        public string Code => Span.Command.Code;
        public string Command => $"{Span.Command.Prefix}{Code}{Value}";
        public bool IsData => Code is "FD" or "FV";
    }

    /// <param name="source">The unmodified document in the editor.</param>
    /// <param name="expected">The exact job prepared for the selected data record.</param>
    /// <param name="actual">The other job, already prepared or received verbatim.</param>
    /// <param name="template">False when the source is itself a received job.</param>
    public static JobDifference? First(string source, string expected, string actual, bool template = true)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        Token[] a = Tokens(expected).ToArray();
        Token[] b = Tokens(actual).ToArray();
        Token[] original = source == expected ? a : Tokens(source).ToArray();
        int count = Math.Min(a.Length, b.Length);
        int index = 0;
        while (index < count && a[index].Span.Command.Prefix == b[index].Span.Command.Prefix
            && a[index].Code == b[index].Code && a[index].Value == b[index].Value)
            index++;
        if (index == count && a.Length == b.Length) return null;

        Token? left = index < a.Length ? a[index] : null;
        Token? right = index < b.Length ? b[index] : null;
        Token current = left ?? right!.Value;
        int format = current.Format;
        int? field = current.Field;
        bool sameCommand = left is { } l && right is { } r &&
            l.Code == r.Code && l.Span.Command.Prefix == r.Span.Command.Prefix;
        JobChange kind = !sameCommand ? JobChange.Structure : current.Code switch
        {
            "FD" or "FV" or "SN" => JobChange.Data,
            "FO" or "FT" or "LH" or "LS" or "LT" => JobChange.Position,
            "CI" => JobChange.Encoding,
            _ => JobChange.Command,
        };
        if (left is { Code: "FO" or "FT" } && right is { Code: "FO" or "FT" }) kind = JobChange.Position;
        // A missing or inserted field can make every later value appear to have changed.
        if (field is not null && a.Count(t => t.Format == format && t.IsData)
            != b.Count(t => t.Format == format && t.IsData))
            kind = JobChange.Structure;

        // Substitution can add a hex indicator, but cannot justify pointing at a
        // different source command when a directive has changed the command order.
        ZplCommandSpan? location = left.HasValue && index < original.Length &&
            original[index].Code == current.Code && original[index].Format == format &&
            original[index].Field == field ? original[index].Span : null;
        string[] markers = !template || location is null || field is null || kind == JobChange.Structure ? [] :
            original.Where(t => t.Format == format && t.Field == field && t.IsData)
                .SelectMany(t => TemplateScanner.Scan(t.Span.Command.Parameters, MarkerSyntax.Default))
                .Where(s => s.Kind is TemplateSegmentKind.Variable or TemplateSegmentKind.FunctionCall)
                .Select(s => s.Inner).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return new(kind, format, field, markers, location, right?.Span,
            left?.Command ?? string.Empty, right?.Command ?? string.Empty);
    }

    // ^FX notes, formatting whitespace and the choice of hex indicator are not
    // placement or data differences. Whitespace inside a field is printable.
    private static IEnumerable<Token> Tokens(string zpl)
    {
        int format = 0, field = 0, internationalSet = 0;
        bool inField = false, comment = false;
        char? indicator = null;
        foreach (ZplCommandSpan span in ZplCommandReader.ReadWithSpans(zpl))
        {
            var command = span.Command;
            string value = command.Parameters;
            if (command.Code == "FX") { comment = true; continue; }
            bool commentEnd = comment && command.Code == "FS";
            comment = false;
            if (commentEnd) continue;
            switch (command.Code)
            {
                case "XA":
                    format++;
                    field = 0;
                    indicator = null;
                    inField = false;
                    break;
                case "CI":
                    internationalSet = command.Int(0, -1);
                    break;
                case "FH":
                    indicator = value.Trim() is { Length: > 0 } raw ? raw[0] : '_';
                    continue;
                case "FO" or "FT" or "FD" or "FV" or "SN" or "GB" or "GC" or "GD" or "GE" or "GF" or "XG":
                    if (!inField) field++;
                    inField = true;
                    break;
            }
            value = command.Code is "FD" or "FV" or "SN" ? value.TrimEnd('\r', '\n') : value.Trim();
            if (indicator is char mark && command.Code is "FD" or "FV")
                value = Decode(value, mark, internationalSet);
            yield return new(span, Math.Max(1, format), inField ? field : null, value);
            if (command.Code is "FS" or "XZ")
            {
                inField = false;
                indicator = null;
            }
        }
    }

    private static string Decode(string text, char indicator, int set)
    {
        if (!ZplCodePage.IsModelled(set) || !text.Contains(indicator)) return text;
        var result = new StringBuilder(text.Length);
        var bytes = new List<byte>();
        for (int i = 0; i < text.Length;)
        {
            while (i + 2 < text.Length && text[i] == indicator &&
                byte.TryParse(text.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte value))
            {
                bytes.Add(value);
                i += 3;
            }
            if (bytes.Count == 0) result.Append(text[i++]);
            else
            {
                result.Append(ZplCodePage.Decode(bytes.ToArray(), set));
                bytes.Clear();
            }
        }
        return result.ToString();
    }
}
