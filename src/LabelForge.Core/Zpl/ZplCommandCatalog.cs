using LabelForge.Core.Model;
using LabelForge.Core.Templating;

namespace LabelForge.Core.Zpl;

/// <summary>One standard Zebra ZPL II command specification for editor autocomplete.</summary>
public sealed record ZplCommandSpec(
    string Code,
    string Signature,
    string Description,
    string Category);

/// <summary>One completion item proposed at the current caret offset in a ZPL editor.</summary>
public sealed record ZplCompletionItem(
    string InsertText,
    string Label,
    string Detail,
    string Category);

/// <summary>Result of resolving completions at a caret position in a ZPL text buffer.</summary>
public sealed record ZplCompletionResult(
    int ReplaceOffset,
    int ReplaceLength,
    IReadOnlyList<ZplCompletionItem> Items);

/// <summary>
/// Deterministic ZPL command, catalog marker, and marker-modifier completion engine
/// powering the offline ZPL Viewer editor.
/// </summary>
public static class ZplCommandCatalog
{
    public static IReadOnlyList<ZplCommandSpec> Commands { get; } =
    [
        new("^XA", "^XA", "Start of label format", "Format"),
        new("^XZ", "^XZ", "End of label format (print)", "Format"),
        new("^FO", "^FOx,y", "Field origin (top-left) in dots", "Position"),
        new("^FT", "^FTx,y", "Field typeset (baseline) in dots", "Position"),
        new("^FD", "^FDdata", "Field data content", "Field"),
        new("^FV", "^FVdata", "Field variable data", "Field"),
        new("^FS", "^FS", "End of field definition", "Field"),
        new("^A0", "^A0o,h,w", "Select scalable Zebra font 0 (orientation, height, width)", "Text"),
        new("^CF", "^CFf,h,w", "Set default font and size", "Text"),
        new("^FB", "^FBw,maxLines,gap,align,indent", "Field block text wrapping and alignment", "Text"),
        new("^TB", "^TBo,w,h", "Text block with width/height clipping", "Text"),
        new("^CI", "^CI28", "Change international character set (28=UTF-8, 0=CP850)", "Encoding"),
        new("^FH", "^FH_", "Field hexadecimal indicator for escaped bytes", "Encoding"),
        new("^FR", "^FR", "Field reverse print (invert ink over background)", "Style"),
        new("^LR", "^LRY", "Label reverse print (Y/N)", "Style"),
        new("^PW", "^PWwidth", "Print width in dots", "Layout"),
        new("^LL", "^LLlength", "Label length in dots", "Layout"),
        new("^LH", "^LHx,y", "Label home origin offset in dots", "Layout"),
        new("^LT", "^LTdots", "Label top vertical shift (-120 to 120 dots)", "Layout"),
        new("^LS", "^LSdots", "Label horizontal shift in dots", "Layout"),
        new("^FW", "^FWo", "Default field orientation (N/R/I/B)", "Layout"),
        new("^GB", "^GBw,h,t,c,r", "Graphic box / line (width, height, thickness, color, rounding)", "Graphic"),
        new("^GE", "^GEw,h,t,c", "Graphic ellipse (width, height, thickness, color)", "Graphic"),
        new("^GC", "^GCd,t,c", "Graphic circle (diameter, thickness, color)", "Graphic"),
        new("^GD", "^GDw,h,t,c,o", "Graphic diagonal line (orientation L or R)", "Graphic"),
        new("^GF", "^GFA,bytes,total,rowBytes,data", "Inline graphic field bitmap", "Graphic"),
        new("^XG", "^XGd:o.x,mx,my", "Recall downloaded graphic with magnification", "Graphic"),
        new("^BY", "^BYw,r,h", "Barcode defaults (module width, ratio, height)", "Barcode"),
        new("^BC", "^BCo,h,f,g,e,m", "Code 128 linear barcode", "Barcode"),
        new("^B3", "^B3o,e,h,f,g", "Code 39 linear barcode", "Barcode"),
        new("^BE", "^BEo,h,f,g", "EAN-13 linear barcode", "Barcode"),
        new("^BU", "^BUo,h,f,g,e", "UPC-A linear barcode", "Barcode"),
        new("^B2", "^B2o,h,f,g,e", "Interleaved 2 of 5 (ITF) linear barcode", "Barcode"),
        new("^BQ", "^BQo,model,mag", "QR Code 2D barcode (model 2, magnification 1-10)", "Barcode"),
        new("^BX", "^BXo,h,200,c,r,f,g,a", "Data Matrix 2D barcode (g=escape, a=2 rectangular)", "Barcode"),
        new("^B7", "^B7o,h,s,c,r,t", "PDF417 2D stacked barcode", "Barcode"),
        new("^PQ", "^PQq,p,r,o", "Print quantity, pause count, replicates", "Job"),
        new("^MD", "^MDdelta", "Media darkness adjustment (-30 to 30)", "Job"),
        new("^PR", "^PRp,s,b", "Print, slew, and backfeed speed (ips)", "Job"),
        new("^MM", "^MMmode", "Print mode (T=tear-off, P=peel, C=cutter)", "Job"),
        new("^MN", "^MNtrack", "Media tracking (N=continuous, Y=die-cut gap, M=mark)", "Job"),
        new("^PM", "^PMY", "Print mirror image (Y/N)", "Job"),
        new("^PO", "^POI", "Print orientation (N=normal, I=inverted 180 deg)", "Job"),
        new("^SN", "^SNstart,step,pad", "Serialization counter data", "Dynamic"),
        new("^FC", "^FCprimary,secondary,tertiary", "Real-time clock indicator characters", "Dynamic"),
        new("^FX", "^FX comment", "Non-printing comment", "Comment"),
        new("~DG", "~DGd:o.GRF,total,rowBytes,data", "Download graphic to printer memory", "Graphic"),
        new("~HS", "~HS", "Host status return query", "Control"),
        new("~HI", "~HI", "Host identification query", "Control"),
        new("~SD", "~SDdarkness", "Set absolute print darkness (00-30)", "Control"),
    ];

    /// <summary>Resolves ZPL command, catalog marker, or marker-modifier completions at
    /// <paramref name="caretOffset"/> inside <paramref name="text"/>.</summary>
    public static ZplCompletionResult? GetSuggestions(
        string? text,
        int caretOffset,
        IReadOnlyList<(string InsertText, string DisplayName, string Detail, bool IsFunction)>? catalogMarkers = null,
        MarkerSyntax? syntax = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        MarkerSyntax resolved = syntax ?? MarkerSyntax.Default;
        int caret = Math.Clamp(caretOffset, 0, text.Length);

        // 1. Check for an open template marker ("##...") on the current line before the caret.
        if (TryGetMarkerCompletions(text, caret, catalogMarkers, resolved) is { } markerResult)
        {
            return markerResult;
        }

        // 2. Check for a ZPL command token ("^..." or "~...") immediately before the caret.
        return TryGetCommandCompletions(text, caret);
    }

    private static ZplCompletionResult? TryGetMarkerCompletions(
        string text,
        int caret,
        IReadOnlyList<(string InsertText, string DisplayName, string Detail, bool IsFunction)>? catalogMarkers,
        MarkerSyntax syntax)
    {
        int lineStart = text.LastIndexOf('\n', Math.Max(0, caret - 1));
        lineStart = lineStart < 0 ? 0 : lineStart + 1;

        string linePrefix = text[lineStart..caret];
        int relOpen = linePrefix.LastIndexOf(syntax.Open, StringComparison.Ordinal);
        if (relOpen < 0)
        {
            return null;
        }

        string fragment = linePrefix[(relOpen + syntax.Open.Length)..];
        if (fragment.Contains(syntax.Close, StringComparison.Ordinal) ||
            fragment.IndexOfAny(['^', '~', '\r', '\n']) >= 0)
        {
            return null;
        }

        int openOffset = lineStart + relOpen;
        bool alreadyClosed = caret + syntax.Close.Length <= text.Length &&
                             string.Compare(text, caret, syntax.Close, 0, syntax.Close.Length, StringComparison.Ordinal) == 0;
        string closing = alreadyClosed ? string.Empty : syntax.Close;

        char sep = syntax.ModifierSeparator;
        int modAt = fragment.IndexOf(sep);
        if (modAt > 0)
        {
            // Typing "##FIELD@..." -> suggest modifiers.
            string fieldPart = fragment[..modAt];
            string modQuery = fragment[modAt..];
            var modItems = new List<ZplCompletionItem>();
            foreach (ModifierSuggestion mod in TemplateModifier.CommonModifiers)
            {
                string fullMod = $"{sep}{mod.Suffix}";
                if (fullMod.Contains(modQuery, StringComparison.OrdinalIgnoreCase) ||
                    mod.Description.Contains(modQuery.TrimStart(sep), StringComparison.OrdinalIgnoreCase))
                {
                    modItems.Add(new ZplCompletionItem(
                        syntax.Open + fieldPart + fullMod + closing,
                        fullMod,
                        mod.Description,
                        "MOD"));
                }
            }

            return modItems.Count > 0
                ? new ZplCompletionResult(openOffset, caret - openOffset, modItems)
                : null;
        }

        if (catalogMarkers is null || catalogMarkers.Count == 0)
        {
            return null;
        }

        var items = new List<ZplCompletionItem>();
        foreach ((string insertText, string displayName, string detail, bool isFunction) in catalogMarkers)
        {
            if (insertText.Contains(fragment, StringComparison.OrdinalIgnoreCase) ||
                displayName.Contains(fragment, StringComparison.OrdinalIgnoreCase) ||
                detail.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                string toInsert = alreadyClosed && insertText.EndsWith(syntax.Close, StringComparison.Ordinal)
                    ? insertText[..^syntax.Close.Length]
                    : insertText;
                items.Add(new ZplCompletionItem(
                    toInsert,
                    insertText,
                    detail,
                    isFunction ? "FN" : "FLD"));
            }
        }

        return items.Count > 0
            ? new ZplCompletionResult(openOffset, caret - openOffset, items)
            : null;
    }

    private static ZplCompletionResult? TryGetCommandCompletions(string text, int caret)
    {
        if (caret == 0)
        {
            return null;
        }

        // Walk back up to 3 characters looking for '^' or '~' with only command-code chars in between.
        int start = caret;
        int maxLookback = Math.Min(caret, 4);
        int prefixOffset = -1;
        for (int i = 1; i <= maxLookback; i++)
        {
            char c = text[caret - i];
            if (c is '^' or '~')
            {
                prefixOffset = caret - i;
                break;
            }

            if (!(char.IsLetterOrDigit(c) || c == '@'))
            {
                break;
            }
        }

        if (prefixOffset < 0)
        {
            return null;
        }

        string token = text[prefixOffset..caret];
        var items = new List<ZplCompletionItem>();
        foreach (ZplCommandSpec spec in Commands)
        {
            if (spec.Code.StartsWith(token, StringComparison.OrdinalIgnoreCase))
            {
                items.Add(new ZplCompletionItem(
                    spec.Code,
                    spec.Signature,
                    spec.Description,
                    spec.Category));
            }
        }

        return items.Count > 0
            ? new ZplCompletionResult(prefixOffset, caret - prefixOffset, items)
            : null;
    }
}
