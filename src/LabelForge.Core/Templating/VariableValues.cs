using LabelForge.Core.Model;

namespace LabelForge.Core.Templating;

/// <summary>
/// Resolves what a ##marker## is worth. Single place for the lookup so the designer
/// preview, the exported ZPL, and the print job cannot disagree about a counter's
/// value or the format of a date.
/// </summary>
public static class VariableValues
{
    /// <summary>The definition for a marker's inner expression, or null when the
    /// variable has none and is therefore a plain external marker.</summary>
    public static VariableDefinition? Find(LabelDocument document, string innerExpression)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(innerExpression);
        return document.Variables.TryGetValue(
            document.Markers.NameOf(innerExpression), out VariableDefinition? definition)
            ? definition
            : null;
    }

    /// <summary>
    /// The value the designer preview shows for a marker. The canvas renders a single
    /// label, so a counter shows its first copy and a clock shows the current time,
    /// formatted here even when the printer would do it, because the offline renderer
    /// has no real time clock. External markers resolve to the user's sample.
    /// </summary>
    /// <returns>Null when nothing better than the default sample is available.</returns>
    public static string? ForPreview(
        LabelDocument document,
        string innerExpression,
        DateTime now,
        IReadOnlyDictionary<string, string>? csvPreviewValues = null)
    {
        if (FromCsv(document, innerExpression, csvPreviewValues) is { } value)
        {
            return value;
        }

        VariableDefinition? definition = Find(document, innerExpression);
        if (definition is { Kind: VariableKind.Counter })
        {
            return definition.FormatCounterAt(0);
        }

        if (definition is { Kind: VariableKind.Clock })
        {
            return definition.FormatClock(now);
        }

        if (TemplateScanner.IsFunctionCall(innerExpression, document.Markers))
        {
            string callKey = TemplateScanner.FunctionCallKey(innerExpression, document.Markers);
            if (document.SampleValues.TryGetValue(callKey, out string? callSample) && callSample.Length > 0)
            {
                return callSample;
            }

            string shortName = TemplateScanner.FunctionCallShortName(innerExpression, document.Markers);
            if (shortName.Length > 0 &&
                document.SampleValues.TryGetValue(shortName, out string? shortSample) &&
                shortSample.Length > 0)
            {
                return shortSample;
            }

            return null;
        }

        string name = document.Markers.NameOf(innerExpression);
        return document.SampleValues.TryGetValue(name, out string? sample) && sample.Length > 0
            ? sample
            : null;
    }

    public static string? FromCsv(LabelDocument document, string innerExpression,
        IReadOnlyDictionary<string, string>? csvPreviewValues) =>
        csvPreviewValues is null ? null : FromCsv(document.Markers, innerExpression, csvPreviewValues, out _);

    /// <summary>Resolve a marker against one CSV row. The full call takes precedence
    /// even when its cell is empty. A missing key returns null and the expected column.</summary>
    public static string? FromCsv(MarkerSyntax markers, string innerExpression,
        IReadOnlyDictionary<string, string> values, out string column)
    {
        bool call = TemplateScanner.IsFunctionCall(innerExpression, markers);
        column = call
            ? TemplateScanner.FunctionCallKey(innerExpression, markers)
            : markers.NameOf(innerExpression);
        if (values.TryGetValue(column, out string? value))
        {
            return value;
        }

        if (call)
        {
            string alias = TemplateScanner.FunctionCallShortName(innerExpression, markers);
            if (values.TryGetValue(alias, out value))
            {
                column = alias;
                return value;
            }
        }

        return null;
    }

    /// <summary>True when the document expands any variable itself, which is what makes
    /// a print run more than one identical label.</summary>
    public static bool HasManagedVariables(LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.Variables.Values.Any(v => v.Kind != VariableKind.External);
    }
}
