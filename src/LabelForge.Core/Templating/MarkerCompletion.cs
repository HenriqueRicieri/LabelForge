using LabelForge.Core.Model;

namespace LabelForge.Core.Templating;

/// <summary>What kind of template completion applies at the caret.</summary>
public enum MarkerCompletionKind
{
    /// <summary>Caret is inside an open marker before any modifier separator
    /// (for example <c>##</c>, <c>##PESO</c>, or <c>##@Abate</c>).</summary>
    FieldOrFunction,

    /// <summary>Caret is typing a modifier either inside an open marker
    /// (<c>##SHIP_DATE@dd</c>) or immediately after a closed variable/function marker
    /// (<c>##SHIP_DATE##@dd</c>).</summary>
    Modifier,
}

/// <summary>Resolved template completion target at a given caret offset.</summary>
/// <param name="Kind">Whether to offer catalog fields/macros or formatting modifiers.</param>
/// <param name="ReplaceStart">Start index in the source text of the span to replace.</param>
/// <param name="Caret">Clamped caret index where completion was requested.</param>
/// <param name="FieldPart">The marker expression before the modifier (for example
/// <c>SHIP_DATE</c> or <c>@calculosDois.ConverterNNN_D(X)</c>); empty for
/// <see cref="MarkerCompletionKind.FieldOrFunction"/>.</param>
/// <param name="Query">The typed fragment used to filter suggestions (for modifiers,
/// includes the leading separator such as <c>@dd</c>).</param>
/// <param name="HasClosingDelimiterAfterCaret">True when the source text immediately
/// after <paramref name="Caret"/> already begins with <see cref="MarkerSyntax.Close"/>.</param>
public sealed record MarkerCompletionContext(
    MarkerCompletionKind Kind,
    int ReplaceStart,
    int Caret,
    string FieldPart,
    string Query,
    bool HasClosingDelimiterAfterCaret);

/// <summary>
/// Balanced marker-aware completion resolver shared by the Designer field boxes and the
/// ZPL Viewer editor.
///
/// Walks the active line/command segment left-to-right so closing delimiters are never
/// mistaken for opening ones when <see cref="MarkerSyntax.Open"/> equals
/// <see cref="MarkerSyntax.Close"/> (the default <c>##</c>). Also recognizes typing the
/// modifier separator directly after a closed marker (<c>##SHIP_DATE##@</c>) so picking a
/// modifier splices it cleanly inside the marker (<c>##SHIP_DATE@dd/MM/yyyy##</c>).
/// </summary>
public static class MarkerCompletion
{
    private static readonly System.Buffers.SearchValues<char> SegmentBreaks =
        System.Buffers.SearchValues.Create("^~\r\n");

    /// <summary>Returns the completion context at <paramref name="caret"/>, or null when
    /// the caret is outside any open marker or trailing modifier.</summary>
    public static MarkerCompletionContext? Find(string text, int caret, MarkerSyntax? syntax = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        MarkerSyntax resolved = syntax ?? MarkerSyntax.Default;
        if (!resolved.IsValid)
        {
            return null;
        }

        int clampedCaret = Math.Clamp(caret, 0, text.Length);
        if (clampedCaret == 0)
        {
            return null;
        }

        int segmentStart = text.AsSpan(0, clampedCaret).LastIndexOfAny(SegmentBreaks) + 1;
        ReadOnlySpan<char> prefix = text.AsSpan(segmentStart, clampedCaret - segmentStart);

        string open = resolved.Open;
        string close = resolved.Close;
        char sep = resolved.ModifierSeparator;

        int lastClosedStart = -1;
        int lastClosedEnd = -1;
        ReadOnlySpan<char> lastClosedInner = ReadOnlySpan<char>.Empty;
        int openStart = -1;

        int pos = 0;
        while (pos < prefix.Length)
        {
            int relOpen = prefix[pos..].IndexOf(open, StringComparison.Ordinal);
            if (relOpen < 0)
            {
                break;
            }

            int o = pos + relOpen;
            int contentStart = o + open.Length;
            int relClose = prefix[contentStart..].IndexOf(close, StringComparison.Ordinal);
            if (relClose < 0)
            {
                openStart = o;
                break;
            }

            int c = contentStart + relClose;
            lastClosedStart = o;
            lastClosedEnd = c + close.Length;
            lastClosedInner = prefix[contentStart..c];
            pos = lastClosedEnd;
        }

        bool hasClosingAfterCaret = clampedCaret + close.Length <= text.Length &&
                                    string.Compare(text, clampedCaret, close, 0, close.Length, StringComparison.Ordinal) == 0;

        if (openStart >= 0)
        {
            int absOpenStart = segmentStart + openStart;
            string fragment = text[(absOpenStart + open.Length)..clampedCaret];

            if (TrySplitModifierInsideOpenMarker(fragment, sep, out string fieldPart, out string modQuery))
            {
                return new MarkerCompletionContext(
                    MarkerCompletionKind.Modifier,
                    absOpenStart,
                    clampedCaret,
                    fieldPart,
                    modQuery,
                    hasClosingAfterCaret);
            }

            return new MarkerCompletionContext(
                MarkerCompletionKind.FieldOrFunction,
                absOpenStart,
                clampedCaret,
                string.Empty,
                fragment,
                hasClosingAfterCaret);
        }

        if (lastClosedStart >= 0)
        {
            int absClosedStart = segmentStart + lastClosedStart;
            int absClosedEnd = segmentStart + lastClosedEnd;
            ReadOnlySpan<char> afterClosed = text.AsSpan(absClosedEnd, clampedCaret - absClosedEnd);
            if (afterClosed.Length > 0 && afterClosed[0] == sep)
            {
                string fieldPart = ExtractModifiableFieldPart(lastClosedInner.ToString(), resolved);
                if (fieldPart.Length > 0)
                {
                    return new MarkerCompletionContext(
                        MarkerCompletionKind.Modifier,
                        absClosedStart,
                        clampedCaret,
                        fieldPart,
                        afterClosed.ToString(),
                        hasClosingAfterCaret);
                }
            }
        }

        return null;
    }

    /// <summary>Builds the replacement text for the span <c>[context.ReplaceStart .. context.Caret]</c>
    /// when applying a chosen completion item.</summary>
    public static string BuildInsertion(
        MarkerCompletionContext context,
        string itemInsertText,
        bool isModifier,
        MarkerSyntax? syntax = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(itemInsertText);

        MarkerSyntax resolved = syntax ?? MarkerSyntax.Default;
        string closing = context.HasClosingDelimiterAfterCaret ? string.Empty : resolved.Close;

        if (isModifier || context.Kind == MarkerCompletionKind.Modifier)
        {
            return resolved.Open + context.FieldPart + itemInsertText + closing;
        }

        if (context.HasClosingDelimiterAfterCaret &&
            itemInsertText.EndsWith(resolved.Close, StringComparison.Ordinal))
        {
            return itemInsertText[..^resolved.Close.Length];
        }

        return itemInsertText;
    }

    /// <summary>Applies a chosen completion item to <paramref name="text"/>, returning the
    /// full updated field text.</summary>
    public static string Apply(
        string text,
        MarkerCompletionContext context,
        string itemInsertText,
        bool isModifier,
        MarkerSyntax? syntax = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        string insertion = BuildInsertion(context, itemInsertText, isModifier, syntax);
        string prefix = text[..context.ReplaceStart];
        string suffix = context.Caret < text.Length ? text[context.Caret..] : string.Empty;
        return prefix + insertion + suffix;
    }

    private static bool TrySplitModifierInsideOpenMarker(
        string fragment,
        char sep,
        out string fieldPart,
        out string modQuery)
    {
        fieldPart = string.Empty;
        modQuery = string.Empty;

        if (fragment.Length == 0)
        {
            return false;
        }

        if (fragment[0] == sep)
        {
            // Script function call such as "@Class.Method(ARG)@0": only a separator after
            // the closing parenthesis begins a formatting modifier.
            int closeParen = fragment.LastIndexOf(')');
            if (closeParen > 0 && closeParen + 1 < fragment.Length && fragment[closeParen + 1] == sep)
            {
                fieldPart = fragment[..(closeParen + 1)];
                modQuery = fragment[(closeParen + 1)..];
                return true;
            }

            return false;
        }

        int at = fragment.IndexOf(sep);
        if (at > 0)
        {
            fieldPart = fragment[..at];
            modQuery = fragment[at..];
            return true;
        }

        return false;
    }

    private static string ExtractModifiableFieldPart(string inner, MarkerSyntax syntax)
    {
        if (string.IsNullOrWhiteSpace(inner))
        {
            return string.Empty;
        }

        if (inner[0] == syntax.ModifierSeparator)
        {
            return TemplateScanner.IsFunctionCall(inner, syntax)
                ? TemplateScanner.FunctionCallKey(inner, syntax)
                : string.Empty;
        }

        return syntax.NameOf(inner).Trim();
    }
}
