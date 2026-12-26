using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LabelForge.App.Localization;
using LabelForge.Core.Model;
using LabelForge.Core.Templating;

namespace LabelForge.App.ViewModels;

public partial class ViewerViewModel
{
    private byte[]? _receivedBytes;

    [ObservableProperty]
    public partial bool IsReceivedJob { get; private set; }

    [ObservableProperty]
    public partial bool ReuseCsv { get; set; }

    [ObservableProperty]
    public partial string PreviewDataText { get; private set; } = string.Empty;

    [RelayCommand]
    private void EditReceivedCopy()
    {
        if (!IsReceivedJob) return;

        DocumentSources sources = Sources;
        LoadZpl(ZplText, _recovered);
        _derivedFrom = sources;
    }

    private sealed record ViewerContent(
        string Zpl, bool UsesFields, bool UsesSamples, string Missing, string Empty);

    private IReadOnlyDictionary<string, string>? CurrentRow =>
        _csvTable is not null && _csvRecordIndex >= 0 && _csvRecordIndex < _csvTable.Rows.Count
            ? _csvTable.Rows[_csvRecordIndex].Values
            : null;

    private bool CanReuseCsv(string zpl) =>
        CurrentRow is { } row && FillTemplate(zpl, row) is { UsesFields: true, Missing.Length: 0 };

    private ViewerContent PrepareContent(string zpl) => PrepareContent(zpl, IsReceivedJob, CurrentRow);

    private static ViewerContent PrepareContent(string zpl, bool received, IReadOnlyDictionary<string, string>? row) =>
        received ? new(zpl, false, false, "", "") : FillTemplate(zpl, row);

    // Use the same resolver for every format and every field, including script calls.
    // A missing column must never silently fall back to example data.
    private static ViewerContent FillTemplate(string zpl, IReadOnlyDictionary<string, string>? row)
    {
        bool usesFields = false;
        var missing = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var empty = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        string? Resolve(string inner)
        {
            usesFields = true;
            if (row is null) return null;

            bool function = TemplateScanner.IsFunctionCall(inner);
            string key = function ? TemplateScanner.FunctionCallKey(inner) : MarkerSyntax.Default.NameOf(inner);
            if (!row.TryGetValue(key, out string? value))
            {
                string alias = function ? TemplateScanner.FunctionCallShortName(inner) : "";
                if (alias.Length == 0 || !row.TryGetValue(alias, out value))
                {
                    missing.Add(key);
                    return string.Empty;
                }

                key = alias;
            }

            if (value.Length == 0) empty.Add(key);
            return value;
        }

        string filled = ZplTemplateFiller.Fill(zpl, Resolve);
        return new(filled, usesFields, usesFields && row is null, string.Join(", ", missing), string.Join(", ", empty));
    }

    private string DescribeData(ViewerContent content, bool includeMissing = true)
    {
        if (IsReceivedJob) return Localizer.T("Viewer.ReceivedReadOnly");
        if (!content.UsesFields) return string.Empty;
        if (content.UsesSamples) return Localizer.T("Viewer.SampleData");

        string text = $"{CsvSourceName} · {CsvRecordLabel}";
        if (content.Empty.Length > 0) text += " · " + Localizer.F("Viewer.EmptyCells", content.Empty);
        if (includeMissing && content.Missing.Length > 0)
            text = Localizer.F("Viewer.MissingColumns", content.Missing) + " · " + text;
        return text;
    }
}
