namespace LabelForge.Core.Templating;

public enum TemplateSegmentKind
{
    /// <summary>Plain text between markers.</summary>
    Literal,

    /// <summary>A ##NAME## or ##NAME@FUNCTION(args)## marker.</summary>
    Variable,

    /// <summary>A ##@DIRECTIVE(args)## marker: an instruction (such as SET_PRINTER or
    /// PRINT_REGION), not printable data.</summary>
    Directive,

    /// <summary>A ##@Class.Method(ARGS)## script call that computes printable text at
    /// print time.</summary>
    FunctionCall,
}

/// <param name="Text">The raw text, including the delimiters for a marker.</param>
/// <param name="Inner">The expression between the delimiters; empty for a literal.</param>
public readonly record struct TemplateSegment(TemplateSegmentKind Kind, string Text, string Inner);

/// <summary>
/// Splits template text into literals, variable markers, and directives. Every part of
/// the app that has to understand markers reads them through this one scanner, so the
/// variables panel, the preview substitution, and the print-time field encoder can
/// never disagree about where a marker starts and ends.
///
/// An unterminated marker is not an error: the remainder is returned as a literal, so
/// half-typed content still renders instead of vanishing.
/// </summary>
public static class TemplateScanner
{
    private static readonly System.Buffers.SearchValues<char> MarkerBreaks =
        System.Buffers.SearchValues.Create("^~\r\n");

    /// <summary>Splits text using a document's own delimiters.</summary>
    public static IEnumerable<TemplateSegment> Scan(string text, Model.MarkerSyntax syntax)
    {
        ArgumentNullException.ThrowIfNull(syntax);
        return Scan(text, syntax.Open, syntax.Close, syntax.ModifierSeparator);
    }

    public static IEnumerable<TemplateSegment> Scan(string text, string open, string close) =>
        Scan(text, open, close, Model.MarkerSyntax.Default.ModifierSeparator);

    public static IEnumerable<TemplateSegment> Scan(string text, string open, string close, char modifierSeparator)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.IsNullOrEmpty(open)) throw new ArgumentException("Delimiter required.", nameof(open));
        if (string.IsNullOrEmpty(close)) throw new ArgumentException("Delimiter required.", nameof(close));

        int i = 0;
        int searchFrom = 0;
        while (searchFrom < text.Length)
        {
            int start = text.IndexOf(open, searchFrom, StringComparison.Ordinal);
            if (start < 0)
            {
                break;
            }

            int contentStart = start + open.Length;
            int end = text.IndexOf(close, contentStart, StringComparison.Ordinal);
            if (end < 0)
            {
                break;
            }

            // A marker never spans a ZPL command or a line. Without this, a lone
            // delimiter in one field ("Total ##") paired with the opening of a marker in
            // the next one, and everything between them, commands included, was taken
            // for one marker. That delimiter stays text and the search moves on.
            if (text.AsSpan(contentStart, end - contentStart).IndexOfAny(MarkerBreaks) >= 0)
            {
                searchFrom = start + 1;
                continue;
            }

            if (start > i)
            {
                yield return new TemplateSegment(
                    TemplateSegmentKind.Literal, text[i..start], string.Empty);
            }

            string inner = text[contentStart..end];
            int stop = end + close.Length;
            TemplateSegmentKind kind = ClassifyInner(inner, modifierSeparator);
            yield return new TemplateSegment(kind, text[start..stop], inner);
            i = stop;
            searchFrom = stop;
        }

        if (i < text.Length)
        {
            yield return new TemplateSegment(
                TemplateSegmentKind.Literal, text[i..], string.Empty);
        }
    }

    /// <summary>True when <paramref name="inner"/> is a script function call such as
    /// <c>@Abate.maturidade(COD_MATURIDADE)</c> rather than a control directive such as
    /// <c>@SET_PRINTER(1)</c>.</summary>
    public static bool IsFunctionCall(string inner, Model.MarkerSyntax? syntax = null) =>
        ClassifyInner(inner, (syntax ?? Model.MarkerSyntax.Default).ModifierSeparator) == TemplateSegmentKind.FunctionCall;

    /// <summary>Canonical preview key for a script call, stripping any trailing formatting
    /// modifier after the closing parenthesis (for example
    /// <c>@calculosDois.ConverterNNN_D(X)@0</c> -> <c>@calculosDois.ConverterNNN_D(X)</c>).</summary>
    public static string FunctionCallKey(string inner, Model.MarkerSyntax? syntax = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        char sep = (syntax ?? Model.MarkerSyntax.Default).ModifierSeparator;
        int at = FunctionModifierIndex(inner, sep);
        return (at < 0 ? inner : inner[..at]).Trim();
    }

    // The modifier can itself have arguments, as in @Label.Code(Trim(ID))@SUBSTRING(2,4).
    // Only a separator outside the argument lists can introduce a modifier.
    internal static int FunctionModifierIndex(string inner, char separator)
    {
        int depth = 0;
        for (int i = inner.Length - 1; i > 0; i--)
        {
            if (inner[i] == ')') depth++;
            else if (inner[i] == '(') depth--;
            else if (depth == 0 && inner[i] == separator && inner.AsSpan(0, i).TrimEnd().EndsWith(")")) return i;
        }

        return -1;
    }

    /// <summary>Returns <c>Owner.Method</c> from a script call such as
    /// <c>@Abate.maturidade(COD_MATURIDADE)</c>.</summary>
    public static string FunctionCallShortName(string inner, Model.MarkerSyntax? syntax = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        char sep = (syntax ?? Model.MarkerSyntax.Default).ModifierSeparator;
        if (inner.Length == 0 || inner[0] != sep)
        {
            return string.Empty;
        }

        int openParen = inner.IndexOf('(', 1);
        return openParen > 1 ? inner[1..openParen].Trim() : string.Empty;
    }

    /// <summary>Returns just the method name from a script call such as
    /// <c>@Abate.maturidade(COD_MATURIDADE)</c> -> <c>maturidade</c>.</summary>
    public static string FunctionCallMethodName(string inner, Model.MarkerSyntax? syntax = null)
    {
        string shortName = FunctionCallShortName(inner, syntax);
        int dot = shortName.LastIndexOf('.');
        return dot >= 0 && dot + 1 < shortName.Length ? shortName[(dot + 1)..] : shortName;
    }

    private static TemplateSegmentKind ClassifyInner(string inner, char modifierSeparator)
    {
        if (inner.Length == 0 || inner[0] != modifierSeparator)
        {
            return TemplateSegmentKind.Variable;
        }

        // Script calls follow "@Owner.Method(...)" (an identifier, a dot, another
        // identifier, and an opening parenthesis). Control directives like "@SET_PRINTER(1)"
        // or "@PRINT_REGION(A=1)" have no dot before "(".
        int openParen = inner.IndexOf('(', 1);
        if (openParen <= 2)
        {
            return TemplateSegmentKind.Directive;
        }

        int closeParen = inner.LastIndexOf(')');
        if (closeParen < openParen)
        {
            return TemplateSegmentKind.Directive;
        }

        ReadOnlySpan<char> target = inner.AsSpan(1, openParen - 1).Trim();
        int dot = target.IndexOf('.');
        if (dot <= 0 || dot >= target.Length - 1)
        {
            return TemplateSegmentKind.Directive;
        }

        return IsIdentifier(target[..dot]) && IsIdentifier(target[(dot + 1)..])
            ? TemplateSegmentKind.FunctionCall
            : TemplateSegmentKind.Directive;
    }

    private static bool IsIdentifier(ReadOnlySpan<char> span)
    {
        if (span.Length == 0 || !(char.IsLetter(span[0]) || span[0] == '_'))
        {
            return false;
        }

        for (int i = 1; i < span.Length; i++)
        {
            if (!(char.IsLetterOrDigit(span[i]) || span[i] == '_'))
            {
                return false;
            }
        }

        return true;
    }
}
