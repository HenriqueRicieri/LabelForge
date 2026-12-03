using System.Text;
using LabelForge.Core.Model;
using LabelForge.Core.Templating;

namespace LabelForge.Core.Zpl;

/// <param name="Code">The application identifier.</param>
/// <param name="Value">Its value, exactly as it will be encoded.</param>
public sealed record Gs1Field(string Code, string Value);

/// <param name="Fields">The identifier and value pairs the payload carries.</param>
/// <param name="Problems">What is wrong with it, in encounter order, or empty.</param>
public sealed record Gs1Reading(IReadOnlyList<Gs1Field> Fields, IReadOnlyList<string> Problems);

/// <summary>
/// Builds and reads back GS1 payloads for GS1-128 (^BC) and GS1 DataMatrix (^BX).
///
/// A GS1 payload is a run of application identifiers and their values with no separators
/// between them, which only works because the reader knows how long each fixed-length
/// value is. A variable-length value has to be terminated, and the terminator is FNC1.
/// Getting that wrong does not make the barcode fail to scan: it makes it scan as one
/// long field with the wrong value, which is a far worse way for a label to be broken,
/// and it is the whole reason for assembling this rather than typing it.
///
/// For Code 128 (^BC), ZPL uses "&gt;;" (subset C) and "&gt;8" (FNC1).
/// For Data Matrix (^BX, quality 200), ZPL uses the escape character declared by parameter
/// g (explicitly '_' here) followed by '1' ("_1") for FNC1, with literal '_' doubled ("__"),
/// and no Code 128 subset escapes.
/// </summary>
public static class Gs1Payload
{
    /// <summary>ZPL's escape for FNC1 inside Code 128 field data.</summary>
    public const string Fnc1 = ">8";

    /// <summary>ZPL's escape for the Code 128 subset that packs digit pairs.</summary>
    public const string SubsetC = ">;";

    /// <summary>ZPL's escape back to the subset that carries letters.</summary>
    public const string SubsetB = ">:";

    /// <summary>Default ^BX parameter g escape character emitted for GS1 DataMatrix.</summary>
    public const char DataMatrixEscape = '_';

    /// <summary>ZPL's escape for FNC1 inside ^BX Data Matrix field data when g='_'.</summary>
    public const string DataMatrixFnc1 = "_1";

    /// <summary>ASCII Group Separator (GS, 0x1D) returned by scanners for mid-payload FNC1.</summary>
    public const char GroupSeparator = '\u001D';

    /// <summary>
    /// Assembles the `^FD` data for a GS1-128 barcode.
    ///
    /// A separator goes after a variable-length value only when something follows it,
    /// because a trailing one encodes a symbol that buys nothing. The subset is switched
    /// as the content requires: digits pack two to a symbol, letters cannot, so a payload
    /// that mixes them moves between the two rather than paying subset B for everything.
    /// </summary>
    public static string Build(IEnumerable<Gs1Field> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);

        Gs1Field[] present = fields.Where(f => !string.IsNullOrEmpty(f.Code)).ToArray();
        if (present.Length == 0)
        {
            return string.Empty;
        }

        // Laid out as tokens first, where null is a separator. FNC1 belongs to no subset,
        // so deciding the subset per token rather than per field keeps the switching in
        // one place instead of spread through the assembly.
        var tokens = new List<string?> { null };
        for (int i = 0; i < present.Length; i++)
        {
            tokens.Add(present[i].Code);
            if (present[i].Value.Length > 0)
            {
                tokens.Add(present[i].Value);
            }

            // A separator goes after a variable-length value only when something follows
            // it; a trailing one encodes a symbol that buys nothing.
            bool variable = Gs1Catalog.Find(present[i].Code)?.IsVariableLength ?? true;
            if (variable && i < present.Length - 1)
            {
                tokens.Add(null);
            }
        }

        // Subset B is where Code 128 starts, so only subset C has to be asked for.
        bool wantsC = Packs(tokens.First(t => t is not null)!);
        var sb = new StringBuilder();
        if (wantsC)
        {
            sb.Append(SubsetC);
        }

        bool inSubsetC = wantsC;
        foreach (string? token in tokens)
        {
            if (token is null)
            {
                sb.Append(Fnc1);
                continue;
            }

            bool packs = Packs(token);
            if (packs != inSubsetC)
            {
                sb.Append(packs ? SubsetC : SubsetB);
                inSubsetC = packs;
            }

            sb.Append(token);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Assembles the `^FD` data for a GS1 DataMatrix (^BX with explicit parameter g).
    /// Starts with FNC1 ({escape}1), appends {escape}1 after every variable-length field
    /// that has another field following it, and doubles any literal {escape} outside
    /// template markers.
    /// </summary>
    public static string BuildDataMatrix(
        IEnumerable<Gs1Field> fields,
        char escape = DataMatrixEscape,
        MarkerSyntax? markers = null)
    {
        ArgumentNullException.ThrowIfNull(fields);

        Gs1Field[] present = fields.Where(f => !string.IsNullOrEmpty(f.Code)).ToArray();
        if (present.Length == 0)
        {
            return string.Empty;
        }

        string fnc1 = $"{escape}1";
        var sb = new StringBuilder();
        sb.Append(fnc1);

        for (int i = 0; i < present.Length; i++)
        {
            sb.Append(present[i].Code);
            if (present[i].Value.Length > 0)
            {
                AppendEscapedDataMatrix(sb, present[i].Value, escape, markers);
            }

            bool variable = Gs1Catalog.Find(present[i].Code)?.IsVariableLength ?? true;
            if (variable && i < present.Length - 1)
            {
                sb.Append(fnc1);
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Normalizes designer input for a GS1 DataMatrix into ZPL `^BX` escaped payload form.
    /// Accepts already-escaped data (starting with <c>{escape}1</c>), human-readable
    /// bracketed AIs such as <c>(01)07891234567895(17)261231(10)LOTE42(21)SER99</c>, or
    /// unescaped GS-delimited element strings.
    /// </summary>
    public static string NormalizeDataMatrix(
        string data,
        char escape = DataMatrixEscape,
        MarkerSyntax? markers = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length == 0)
        {
            return string.Empty;
        }

        string fnc1 = $"{escape}1";
        if (data.StartsWith(fnc1, StringComparison.Ordinal))
        {
            return data;
        }

        if (TryParseBracketed(data, out IReadOnlyList<Gs1Field> parsed))
        {
            return BuildDataMatrix(parsed, escape, markers);
        }

        // Raw element string (possibly carrying ASCII GS separators): prefix FNC1, turn
        // GS into FNC1, and double any literal escape characters outside markers.
        var sb = new StringBuilder(data.Length + 4);
        sb.Append(fnc1);
        int start = data[0] == GroupSeparator ? 1 : 0;
        MarkerSyntax syntax = markers ?? MarkerSyntax.Default;
        foreach (TemplateSegment segment in TemplateScanner.Scan(data[start..], syntax))
        {
            if (segment.Kind != TemplateSegmentKind.Literal)
            {
                sb.Append(segment.Text);
                continue;
            }

            foreach (char c in segment.Text)
            {
                if (c == GroupSeparator)
                {
                    sb.Append(fnc1);
                }
                else if (c == escape)
                {
                    sb.Append(escape).Append(escape);
                }
                else
                {
                    sb.Append(c);
                }
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Re-encodes a `^BX` GS1 payload from <paramref name="sourceEscape"/> (for example
    /// legacy `~`) to <paramref name="targetEscape"/> (`_`), preserving FNC1 sequences,
    /// template markers, and literal escape characters.
    /// </summary>
    public static string ConvertDataMatrixEscape(
        string data,
        char sourceEscape,
        char targetEscape = DataMatrixEscape,
        MarkerSyntax? markers = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length == 0)
        {
            return string.Empty;
        }

        if (sourceEscape == targetEscape && data.StartsWith($"{targetEscape}1", StringComparison.Ordinal))
        {
            return data;
        }

        MarkerSyntax syntax = markers ?? MarkerSyntax.Default;
        string targetFnc1 = $"{targetEscape}1";
        var sb = new StringBuilder(data.Length + 4);

        foreach (TemplateSegment segment in TemplateScanner.Scan(data, syntax))
        {
            if (segment.Kind != TemplateSegmentKind.Literal)
            {
                sb.Append(segment.Text);
                continue;
            }

            string text = segment.Text;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == GroupSeparator)
                {
                    sb.Append(targetFnc1);
                    continue;
                }

                if (c == sourceEscape && i + 1 < text.Length)
                {
                    char next = text[i + 1];
                    if (next == '1')
                    {
                        sb.Append(targetFnc1);
                        i++;
                        continue;
                    }

                    if (next == sourceEscape)
                    {
                        if (sourceEscape == targetEscape)
                        {
                            sb.Append(targetEscape).Append(targetEscape);
                        }
                        else
                        {
                            sb.Append(sourceEscape);
                        }

                        i++;
                        continue;
                    }
                }

                if (c == targetEscape)
                {
                    sb.Append(targetEscape).Append(targetEscape);
                }
                else
                {
                    sb.Append(c);
                }
            }
        }

        return sb.ToString();
    }

    /// <summary>True when a `^BX` payload opens with FNC1 for <paramref name="escape"/>
    /// or with a literal ASCII GS character.</summary>
    public static bool IsGs1DataMatrix(string data, char escape = DataMatrixEscape)
    {
        ArgumentNullException.ThrowIfNull(data);
        return data.StartsWith($"{escape}1", StringComparison.Ordinal) ||
               (data.Length > 0 && data[0] == GroupSeparator);
    }

    /// <summary>
    /// Parses a human-readable bracketed GS1 string such as
    /// <c>(01)07891234567895(17)261231(10)LOTE42(21)SER99</c>.
    /// Returns true only when the whole string is a sequence of one or more <c>(AI)value</c>
    /// pairs where each AI is 2 to 4 ASCII digits.
    /// </summary>
    public static bool TryParseBracketed(string text, out IReadOnlyList<Gs1Field> fields)
    {
        fields = [];
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string s = text.Trim();
        if (s.Length < 4 || s[0] != '(')
        {
            return false;
        }

        var parsed = new List<Gs1Field>();
        int i = 0;
        while (i < s.Length)
        {
            if (s[i] != '(')
            {
                return false;
            }

            int close = s.IndexOf(')', i + 1);
            if (close < 0)
            {
                return false;
            }

            string code = s[(i + 1)..close];
            if (code.Length is < 2 or > 4 || !code.All(char.IsAsciiDigit))
            {
                return false;
            }

            int valueStart = close + 1;
            int nextAi = FindNextBracketedAi(s, valueStart);
            string value = nextAi < 0 ? s[valueStart..] : s[valueStart..nextAi];
            parsed.Add(new Gs1Field(code, value));
            i = nextAi < 0 ? s.Length : nextAi;
        }

        fields = parsed;
        return parsed.Count > 0;
    }

    /// <summary>True when a run is worth carrying in the subset that packs digit pairs.
    /// A single character never is: the switch would cost as much as it saves.</summary>
    private static bool Packs(string text) =>
        text.Length >= 2 && text.All(char.IsAsciiDigit);

    /// <summary>
    /// Reads a GS1-128 payload back into its fields, so one assembled elsewhere can be
    /// checked and shown in the bracketed form a person reads.
    ///
    /// It reports rather than refuses. A payload can use an identifier this does not know
    /// or carry a template marker instead of a value, and neither is a reason to hand
    /// back nothing.
    /// </summary>
    public static Gs1Reading Read(string data)
    {
        ArgumentNullException.ThrowIfNull(data);
        string text = StripEscapes(data, out _);
        return ReadNormalized(text);
    }

    /// <summary>
    /// Reads a GS1 DataMatrix payload back into its fields and validates it with the same
    /// AI catalog and separator rules as GS1-128. Accepts ZPL escaped form (`_1...`),
    /// bracketed form (`(01)...(10)...`), or GS-separated element strings.
    /// </summary>
    public static Gs1Reading ReadDataMatrix(
        string data,
        char escape = DataMatrixEscape,
        MarkerSyntax? markers = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (string.IsNullOrWhiteSpace(data))
        {
            return new Gs1Reading([], []);
        }

        string normalizedInput = TryParseBracketed(data, out IReadOnlyList<Gs1Field> bracketed)
            ? BuildDataMatrix(bracketed, escape, markers)
            : data;

        string text = StripDataMatrixEscapes(normalizedInput, escape, markers);
        return ReadNormalized(text);
    }

    /// <summary>The bracketed form a person reads, which is also what belongs under the
    /// bars when a GS1-128 prints its interpretation line.</summary>
    public static string Describe(string data) =>
        string.Concat(Read(data).Fields.Select(f => $"({f.Code}){f.Value}"));

    /// <summary>Bracketed human-readable form of a GS1 DataMatrix payload.</summary>
    public static string DescribeDataMatrix(
        string data,
        char escape = DataMatrixEscape,
        MarkerSyntax? markers = null) =>
        string.Concat(ReadDataMatrix(data, escape, markers).Fields.Select(f => $"({f.Code}){f.Value}"));

    /// <summary>True when the data looks like a GS1-128 payload rather than plain content:
    /// it opens with FNC1, which is what makes a Code 128 a GS1-128 at all.</summary>
    public static bool IsGs1(string data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return data.Contains(Fnc1, StringComparison.Ordinal) ||
               data.Contains(GroupSeparator, StringComparison.Ordinal);
    }

    private static Gs1Reading ReadNormalized(string text)
    {
        var fields = new List<Gs1Field>();
        var problems = new List<string>();

        int i = 0;
        while (i < text.Length)
        {
            if (text[i] == GroupSeparator)
            {
                i++;
                continue;
            }

            // Identifiers are two, three or four digits; the shortest match that names a
            // known one wins, and an unknown one is assumed to be the usual two.
            Gs1ApplicationIdentifier? ai = null;
            int codeLength = 0;
            for (int length = 2; length <= 4 && i + length <= text.Length; length++)
            {
                if (Gs1Catalog.Find(text[i..(i + length)]) is { } found)
                {
                    ai = found;
                    codeLength = length;
                    break;
                }
            }

            if (ai is null)
            {
                codeLength = Math.Min(2, text.Length - i);
                problems.Add($"({text[i..(i + codeLength)]}) is not an identifier this build knows.");
            }

            string code = text[i..(i + codeLength)];
            i += codeLength;

            int end = ai is { IsVariableLength: false }
                ? EndOfFixedValue(text, i, ai.Length)
                : NextSeparator(text, i);

            string value = text[i..end];
            bool templated = value.Contains('#', StringComparison.Ordinal);
            fields.Add(new Gs1Field(code, value));
            i = end;

            // A marker stands in for a value whose length is only known once the filling
            // system substitutes it, so none of these can be applied to one.
            if (!templated)
            {
                // The symptom of a missing separator, and the only one there is. An
                // unterminated variable-length value does not fail: it runs on and
                // swallows the identifiers after it, so the payload reads back as this
                // single over-long field. The message says what that almost always means
                // rather than only what was measured.
                if (ai is { IsVariableLength: true, MaxLength: > 0 } variableAi &&
                    value.Length > variableAi.MaxLength)
                {
                    problems.Add(
                        $"({code}) carries {value.Length} characters and allows at most "
                        + $"{variableAi.MaxLength}, which usually means the separator after it is "
                        + "missing and it has swallowed the fields that follow.");
                }

                if (ai is { IsVariableLength: false } fixedAi && value.Length != fixedAi.Length)
                {
                    problems.Add(
                        $"({code}) should carry {fixedAi.Length} characters and carries {value.Length}.");
                }
                else if (ai is { IsVariableLength: true, ExactLength: > 0 } exactAi && value.Length != exactAi.ExactLength)
                {
                    problems.Add(
                        $"({code}) should carry {exactAi.ExactLength} characters and carries {value.Length}.");
                }

                if (ai is { NumericOnly: true } && !value.All(char.IsAsciiDigit))
                {
                    problems.Add($"({code}) should be digits only.");
                }
                else if (ai is not null)
                {
                    Gs1Catalog.ValidateFieldRules(ai, value, problems);
                }
            }
        }

        Gs1Catalog.ValidateAssociations(fields, problems);
        return new Gs1Reading(fields, problems);
    }

    private static void AppendEscapedDataMatrix(
        StringBuilder sb, string value, char escape, MarkerSyntax? markers)
    {
        MarkerSyntax syntax = markers ?? MarkerSyntax.Default;
        foreach (TemplateSegment segment in TemplateScanner.Scan(value, syntax))
        {
            if (segment.Kind != TemplateSegmentKind.Literal)
            {
                sb.Append(segment.Text);
                continue;
            }

            foreach (char c in segment.Text)
            {
                if (c == escape)
                {
                    sb.Append(escape).Append(escape);
                }
                else
                {
                    sb.Append(c);
                }
            }
        }
    }

    private static string StripDataMatrixEscapes(string data, char escape, MarkerSyntax? markers)
    {
        var sb = new StringBuilder(data.Length);
        MarkerSyntax syntax = markers ?? MarkerSyntax.Default;
        foreach (TemplateSegment segment in TemplateScanner.Scan(data, syntax))
        {
            if (segment.Kind != TemplateSegmentKind.Literal)
            {
                sb.Append(segment.Text);
                continue;
            }

            string text = segment.Text;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == escape && i + 1 < text.Length)
                {
                    char next = text[i + 1];
                    if (next == '1')
                    {
                        if (sb.Length > 0)
                        {
                            sb.Append(GroupSeparator);
                        }

                        i++;
                        continue;
                    }

                    if (next == escape)
                    {
                        sb.Append(escape);
                        i++;
                        continue;
                    }
                }

                sb.Append(text[i]);
            }
        }

        return sb.ToString();
    }

    private static int FindNextBracketedAi(string s, int from)
    {
        for (int i = from; i < s.Length; i++)
        {
            if (s[i] != '(')
            {
                continue;
            }

            int close = s.IndexOf(')', i + 1);
            if (close < 0)
            {
                return -1;
            }

            int len = close - i - 1;
            if (len is >= 2 and <= 4)
            {
                bool allDigits = true;
                for (int k = i + 1; k < close; k++)
                {
                    if (!char.IsAsciiDigit(s[k]))
                    {
                        allDigits = false;
                        break;
                    }
                }

                if (allDigits)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    /// <summary>Removes the ZPL Code 128 escapes, leaving the characters a scanner would read.
    /// Separators become the group separator a scanner reports, so the reader can tell a
    /// terminated variable-length field from one that runs on.</summary>
    private static string StripEscapes(string data, out bool separated)
    {
        var sb = new StringBuilder(data.Length);
        separated = false;

        for (int i = 0; i < data.Length; i++)
        {
            if (data[i] != '>' || i + 1 >= data.Length)
            {
                sb.Append(data[i]);
                continue;
            }

            switch (data[i + 1])
            {
                case '8':
                    // The opening FNC1 marks the payload; a later one separates fields.
                    if (sb.Length > 0)
                    {
                        sb.Append(GroupSeparator);
                        separated = true;
                    }

                    i++;
                    break;

                case ';':
                case ':':
                case '9':
                    i++;
                    break;

                case '0':
                    sb.Append('>');
                    i++;
                    break;

                default:
                    sb.Append(data[i]);
                    break;
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Where a fixed-length value ends.
    ///
    /// Normally that is simply its stated length, but a designed label carries markers
    /// rather than values, and a marker is not the length of what will replace it. Slicing
    /// at the stated length would cut one in half and read the remainder as the next
    /// identifier, so a marker that begins inside the value carries it to its own end
    /// instead.
    /// </summary>
    private static int EndOfFixedValue(string text, int from, int length)
    {
        int end = Math.Min(from + length, text.Length);
        int marker = text.IndexOf("##", from, StringComparison.Ordinal);
        if (marker < 0 || marker >= end)
        {
            return end;
        }

        int close = text.IndexOf("##", marker + 2, StringComparison.Ordinal);
        return close < 0 ? end : close + 2;
    }

    private static int NextSeparator(string text, int from)
    {
        int at = text.IndexOf(GroupSeparator, from);
        return at < 0 ? text.Length : at;
    }
}
