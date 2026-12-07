using System.Globalization;
using System.Text.RegularExpressions;
using LabelForge.Core.Model;

namespace LabelForge.Core.Templating;

/// <summary>One suggested marker modifier offered by Designer autocomplete after the
/// modifier separator (for example <c>@dd/MM/yyyy</c> or <c>@0,000</c>).</summary>
public sealed record ModifierSuggestion(string Suffix, string Description);

/// <summary>
/// Applies safe, deterministic preview/data modifiers written inside template markers
/// (for example <c>##PESO_LIQUIDO@0,000##</c>, <c>##DATA_PRODUCAO@dd/MM/yyyy##</c>,
/// <c>##RASTREABILIDADE@SUBSTRING(1,10)##</c>, or <c>##PESO@0,000 [libra]##</c>).
///
/// Exported template ZPL always keeps markers verbatim; this helper runs only when
/// substituting preview samples or CSV values so the rendered label reflects real
/// field widths and formats. Unrecognized modifiers leave the value unchanged.
/// </summary>
public static partial class TemplateModifier
{
    private const decimal PoundsPerKilogram = 2.20462262m;

    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private static readonly string[] DateParseFormats =
    [
        "yyyy-MM-dd",
        "yyyy-MM-ddTHH:mm:ss",
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd HH:mm",
        "dd/MM/yyyy",
        "dd/MM/yyyy HH:mm:ss",
        "dd/MM/yyyy HH:mm",
        "dd/MM/yy",
        "ddMMyyyy",
        "ddMMyy",
        "MM/dd/yyyy",
        "HH:mm:ss",
        "HH:mm",
    ];

    /// <summary>Common marker modifiers offered by autocomplete when typing the modifier
    /// separator inside an open template marker.</summary>
    public static IReadOnlyList<ModifierSuggestion> CommonModifiers { get; } =
    [
        new("dd/MM/yyyy", "Date (day/month/year)"),
        new("ddMMyyyy", "Date (8 compact digits)"),
        new("yyyy-MM-dd", "Date (ISO year-month-day)"),
        new("0,000", "Number (3 decimals, comma)"),
        new("0.000", "Number (3 decimals, dot)"),
        new("0,00", "Number (2 decimals, comma)"),
        new("0,000 [libra]", "Weight (kg to lb, 3 decimals)"),
        new("000", "Integer (3-digit zero-padded)"),
        new("000000", "Integer (6-digit zero-padded)"),
        new("SUBSTRING(1,10)", "Slice (1-based inclusive range)"),
        new("ACENTUA", "Keep accented characters"),
    ];

    [GeneratedRegex(
        @"^SUBSTRING\s*\(\s*(?<start>\d+)\s*,\s*(?<end>\d+)\s*\)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SubstringRegex();

    [GeneratedRegex(
        @"^(?<int>0+)(?:(?<sep>[.,])(?<frac>0+))?(?:\s*\[(?<unit>[A-Za-z]+)\])?$",
        RegexOptions.CultureInvariant)]
    private static partial Regex NumericMaskRegex();

    /// <summary>Extracts the modifier portion of <paramref name="innerExpression"/>, or an
    /// empty string when the marker has no modifier.</summary>
    public static string ExtractModifier(string innerExpression, MarkerSyntax? syntax = null)
    {
        ArgumentNullException.ThrowIfNull(innerExpression);
        MarkerSyntax resolved = syntax ?? MarkerSyntax.Default;
        char sep = resolved.ModifierSeparator;

        if (innerExpression.Length == 0)
        {
            return string.Empty;
        }

        if (innerExpression[0] == sep)
        {
            // Script function call such as "@Class.Method(ARG)@0": only a separator after
            // the closing parenthesis introduces a trailing formatting modifier.
            int closeParen = innerExpression.LastIndexOf(')');
            if (closeParen < 0 || closeParen + 1 >= innerExpression.Length)
            {
                return string.Empty;
            }

            int trailingSep = innerExpression.IndexOf(sep, closeParen + 1);
            return trailingSep >= 0 && trailingSep + 1 < innerExpression.Length
                ? innerExpression[(trailingSep + 1)..].Trim()
                : string.Empty;
        }

        int at = innerExpression.IndexOf(sep);
        return at >= 0 && at + 1 < innerExpression.Length
            ? innerExpression[(at + 1)..].Trim()
            : string.Empty;
    }

    /// <summary>Applies the modifier inside <paramref name="innerExpression"/> to
    /// <paramref name="rawValue"/> when recognized; otherwise returns <paramref name="rawValue"/>
    /// unchanged.</summary>
    public static string Apply(string rawValue, string innerExpression, MarkerSyntax? syntax = null)
    {
        ArgumentNullException.ThrowIfNull(rawValue);
        ArgumentNullException.ThrowIfNull(innerExpression);

        string modifier = ExtractModifier(innerExpression, syntax);
        if (modifier.Length == 0)
        {
            return rawValue;
        }

        // 1. SUBSTRING(start, end) -- 1-based inclusive slice.
        Match subMatch = SubstringRegex().Match(modifier);
        if (subMatch.Success &&
            int.TryParse(subMatch.Groups["start"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int start) &&
            int.TryParse(subMatch.Groups["end"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int end) &&
            start >= 1 && end >= start)
        {
            int zeroStart = start - 1;
            if (zeroStart >= rawValue.Length)
            {
                return string.Empty;
            }

            int length = Math.Min(end - start + 1, rawValue.Length - zeroStart);
            return rawValue.Substring(zeroStart, length);
        }

        // 2. Numeric zero-mask ("0,000", "0.000", "000", "0,000 [libra]").
        Match numMatch = NumericMaskRegex().Match(modifier);
        if (numMatch.Success && TryParseDecimal(rawValue, out decimal number))
        {
            return FormatNumericMask(number, numMatch);
        }

        // 3. Date/time format pattern ("dd/MM/yyyy", "ddMMyyyy", "yyyy-MM-dd", "HH:mm").
        if (LooksLikeDateFormat(modifier) && TryParseDate(rawValue, out DateTime dt))
        {
            try
            {
                return dt.ToString(modifier, CultureInfo.InvariantCulture);
            }
            catch (FormatException)
            {
                return rawValue;
            }
        }

        // 4. ACENTUA or unknown downstream modifier: keep rawValue untouched.
        return rawValue;
    }

    /// <summary>Returns a compact default preview value for an unsupplied function call,
    /// honoring any trailing numeric mask (for example <c>@0</c> renders <c>0</c>).</summary>
    public static string DefaultPreviewForFunctionCall(string innerExpression, MarkerSyntax? syntax = null)
    {
        string modifier = ExtractModifier(innerExpression, syntax);
        if (modifier.Length > 0)
        {
            Match numMatch = NumericMaskRegex().Match(modifier);
            if (numMatch.Success)
            {
                return FormatNumericMask(0m, numMatch);
            }
        }

        string methodName = TemplateScanner.FunctionCallMethodName(innerExpression, syntax);
        if (methodName.Length == 0)
        {
            return "SAMPLE";
        }

        return methodName.Length <= 12 ? methodName : methodName[..12];
    }

    private static string FormatNumericMask(decimal number, Match numMatch)
    {
        string unit = numMatch.Groups["unit"].Value;
        if (unit.Equals("libra", StringComparison.OrdinalIgnoreCase) ||
            unit.Equals("lb", StringComparison.OrdinalIgnoreCase))
        {
            number *= PoundsPerKilogram;
        }

        int intDigits = numMatch.Groups["int"].Value.Length;
        string sep = numMatch.Groups["sep"].Value;
        int fracDigits = numMatch.Groups["frac"].Value.Length;

        string format = fracDigits > 0
            ? new string('0', intDigits) + "." + new string('0', fracDigits)
            : new string('0', intDigits);

        string formatted = number.ToString(format, CultureInfo.InvariantCulture);
        return sep == "," ? formatted.Replace('.', ',') : formatted;
    }

    private static bool TryParseDecimal(string raw, out decimal value)
    {
        string trimmed = raw.Trim();
        if (trimmed.Length == 0)
        {
            value = 0;
            return false;
        }

        int lastComma = trimmed.LastIndexOf(',');
        int lastDot = trimmed.LastIndexOf('.');

        if (lastComma >= 0 && lastDot < 0)
        {
            return decimal.TryParse(trimmed, NumberStyles.Number, PtBr, out value);
        }

        if (lastDot >= 0 && lastComma < 0)
        {
            return decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
        }

        CultureInfo preferred = lastComma > lastDot ? PtBr : CultureInfo.InvariantCulture;
        return decimal.TryParse(trimmed, NumberStyles.Number, preferred, out value);
    }

    private static bool LooksLikeDateFormat(string modifier)
    {
        if (modifier.Length is < 2 or > 32)
        {
            return false;
        }

        bool hasToken = modifier.Contains("dd", StringComparison.Ordinal) ||
                        modifier.Contains("MM", StringComparison.Ordinal) ||
                        modifier.Contains("yy", StringComparison.Ordinal) ||
                        modifier.Contains("HH", StringComparison.Ordinal) ||
                        modifier.Contains("mm", StringComparison.Ordinal) ||
                        modifier.Contains("ss", StringComparison.Ordinal);
        if (!hasToken)
        {
            return false;
        }

        foreach (char c in modifier)
        {
            if (c is not ('d' or 'M' or 'y' or 'H' or 'h' or 'm' or 's' or '/' or '-' or ':' or '.' or ' '))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryParseDate(string raw, out DateTime value)
    {
        string trimmed = raw.Trim();
        if (trimmed.Length == 0)
        {
            value = default;
            return false;
        }

        if (DateTime.TryParseExact(
                trimmed, DateParseFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out value))
        {
            return true;
        }

        return DateTime.TryParse(trimmed, PtBr, DateTimeStyles.None, out value) ||
               DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    }
}
