using System.Text;
using LabelForge.Core.Model;
using LabelForge.Core.Zpl;

namespace LabelForge.Core.Templating;

/// <summary>
/// Fills the markers of a ZPL stream that goes to a printer or to the preview of one.
///
/// Values are text. Only complete escapes already in the template are ZPL escapes.
/// The field indicator and code page determine how to represent the inserted text.
/// </summary>
public static class ZplTemplateFiller
{
    private const string Indicators = "_\\|#%$@!";

    /// <param name="resolve">As in <see cref="TemplateSubstitutor.Substitute"/>.</param>
    public static string Fill(string zpl, Func<string, string?>? resolve = null, MarkerSyntax? markers = null)
    {
        ArgumentNullException.ThrowIfNull(zpl);
        MarkerSyntax syntax = markers ?? MarkerSyntax.Default;
        var substitutor = new TemplateSubstitutor(syntax);
        var filled = new StringBuilder(zpl.Length);
        int copied = 0;
        int internationalSet = 0;
        char? indicator = null;

        foreach (ZplCommandSpan span in ZplCommandReader.ReadWithSpans(zpl))
        {
            switch (span.Command.Code)
            {
                case "CI":
                    internationalSet = span.Command.Int(0);
                    break;

                case "FS" or "XA":
                    indicator = null;
                    break;

                case "FH":
                    string stated = span.Command.Parameters.Trim();
                    indicator = stated.Length > 0 ? stated[0] : '_';
                    break;

                case "FD" or "FV" when span.Command.Parameters.Contains(syntax.Open, StringComparison.Ordinal):
                    string data = span.Command.Parameters;
                    filled.Append(substitutor.Substitute(zpl[copied..span.Offset], resolve));
                    var field = FillField(data, substitutor, resolve, syntax, internationalSet, indicator);
                    if (indicator is null && field.Indicator is { } added)
                    {
                        filled.Append("^FH").Append(added);
                    }

                    filled.Append(zpl, span.Offset, 3).Append(field.Data);
                    copied = span.Offset + 3 + data.Length;
                    break;
            }
        }

        return copied == 0
            ? substitutor.Substitute(zpl, resolve)
            : filled.Append(substitutor.Substitute(zpl[copied..], resolve)).ToString();
    }

    private static (char? Indicator, string Data) FillField(
        string data,
        TemplateSubstitutor substitutor,
        Func<string, string?>? resolve,
        MarkerSyntax syntax,
        int internationalSet,
        char? stated)
    {
        (bool IsLiteral, string Text)[] parts = TemplateScanner.Scan(data, syntax)
            .Select(s => (s.Kind == TemplateSegmentKind.Literal, substitutor.ResolveSegment(s, resolve)))
            .ToArray();
        if (parts.All(p => p.IsLiteral))
        {
            return (stated, data);
        }

        char indicator = stated ?? '_';
        if (stated is null)
        {
            string whole = string.Concat(parts.Select(p => p.Text));
            if (!parts.Any(p => !p.IsLiteral && p.Text.EnumerateRunes().Any(r => EscapeOf(r, internationalSet) is not null)))
            {
                return (null, whole);
            }

            // Prefer a free indicator. If all are taken, quote the chosen one in
            // the original text too, since this field had no escapes before.
            int free = Indicators.AsSpan().IndexOfAnyExcept(whole);
            if (free >= 0) indicator = Indicators[free];
        }

        var sb = new StringBuilder(data.Length + 16);
        foreach ((bool isLiteral, string text) in parts)
        {
            if (isLiteral)
            {
                AppendLiteral(sb, text, indicator, stated is not null);
                continue;
            }

            foreach (Rune rune in text.EnumerateRunes())
            {
                if (rune.Value == indicator)
                {
                    sb.Append(indicator).Append(((int)indicator).ToString("X2"));
                }
                else if (EscapeOf(rune, internationalSet) is { } value)
                {
                    sb.Append(indicator).Append(value.ToString("X2"));
                }
                else
                {
                    sb.Append(rune);
                }
            }
        }

        return (indicator, sb.ToString());
    }

    private static void AppendLiteral(StringBuilder sb, string text, char indicator, bool hadEscapes)
    {
        // Decode boundaries belong to the original literal. A trailing "_" or
        // "_4" must never consume digits from the next value, even an empty one.
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != indicator)
            {
                sb.Append(text[i]);
            }
            else if (hadEscapes && i + 2 < text.Length && char.IsAsciiHexDigit(text[i + 1]) && char.IsAsciiHexDigit(text[i + 2]))
            {
                sb.Append(text, i, 3);
                i += 2;
            }
            else
            {
                sb.Append(indicator).Append(((int)indicator).ToString("X2"));
            }
        }
    }

    /// <summary>The byte to escape <paramref name="rune"/> as, or null to send it as it is:
    /// plain text, UTF-8 under ^CI28, or a character the code page does not have.</summary>
    private static byte? EscapeOf(Rune rune, int internationalSet) =>
        rune.Value is '^' or '~' ? (byte)rune.Value
        : rune.IsAscii || internationalSet == 28 || !ZplCodePage.IsModelled(internationalSet) ? null
        : ZplCodePage.EncodeByte(rune, internationalSet);
}
