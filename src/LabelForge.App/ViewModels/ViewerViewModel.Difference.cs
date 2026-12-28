using System;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LabelForge.App.Localization;
using LabelForge.Core.Rendering;
using LabelForge.Core.Zpl;

namespace LabelForge.App.ViewModels;

public partial class ViewerViewModel
{
    private long _offlineRevision;
    private ZplCommandSpan? _differenceSpan;

    [ObservableProperty] public partial string DifferenceLink { get; private set; } = string.Empty;
    [ObservableProperty] public partial string DifferenceData { get; private set; } = string.Empty;
    [ObservableProperty] public partial string DifferenceDetail { get; private set; } = string.Empty;
    [ObservableProperty] public partial string DifferenceStats { get; private set; } = string.Empty;

    [RelayCommand]
    private void JumpToDifference()
    {
        if (_differenceSpan is { } span)
            JumpToSpanRequested?.Invoke(span.Line, span.Offset, span.Length);
    }

    private void DescribeDifference(LabelDiffResult diff, ViewerContent content, ViewerContent other, int labelIndex)
    {
        string data = DescribeData(content, includeMissing: false);
        if (data.Length == 0 && other.UsesFields) data = DescribeData(other, includeMissing: false);
        DifferenceData = data;
        DifferenceStats = Localizer.F("Diff.Stats", labelIndex + 1, diff.Visual.DifferingPixels, diff.ChangedCommandCount);
        if (content.Missing.Length > 0 || other.Missing.Length > 0)
        {
            LabelDiffSummary = Localizer.T("Diff.Incomplete");
            DifferenceDetail = Localizer.F("Viewer.MissingColumns",
                string.Join(", ", new[] { content.Missing, other.Missing }.Where(s => s.Length > 0).Distinct()));
            return;
        }
        if (diff.FirstDifference is not { } change)
        {
            bool comparable = diff.PreviewComplete && diff.Visual.DifferingPixels == 0;
            LabelDiffSummary = Localizer.T(comparable ? "Diff.Same" : "Diff.Incomplete");
            DifferenceDetail = Localizer.T(comparable ? "Diff.CheckPrinter" : "Diff.CheckPreview");
            return;
        }

        string field = change.Field is int number ? " · " + Localizer.F("Diff.Field", number) : string.Empty;
        string names = change.Markers.Length > 0 ? " · " + Shorten(string.Join(", ", change.Markers), 48) : string.Empty;
        string kind = change.Kind switch
        {
            JobChange.Data => Localizer.T("Diff.Data"),
            JobChange.Position => Localizer.T("Diff.Position"),
            JobChange.Structure => Localizer.T("Diff.Structure"),
            JobChange.Encoding => Localizer.T("Diff.Encoding"),
            _ => Localizer.T("Diff.Command"),
        };
        LabelDiffSummary = kind + " · " + Localizer.F("Diff.Format", change.Format) + field + names;
        _differenceSpan = change.Source;
        if (change.Source is { } source)
            DifferenceLink = Localizer.F("Diff.GoTo", $"{source.Command.Prefix}{source.Command.Code}", source.Line, source.Column);
        int common = change.Expected.AsSpan().CommonPrefixLength(change.Actual);
        DifferenceDetail = Localizer.F("Diff.Values", Value(change.Expected), Value(change.Actual));
        if (change.Format != labelIndex + 1) DifferenceDetail += " " + Localizer.F("Diff.OtherFormat", change.Format);

        string Value(string command)
        {
            if (command.Length == 0) return Localizer.T("Diff.Absent");
            // Keep the first difference in view even in a long barcode or graphic.
            int start = common > 64 ? common - 24 : 0;
            if (start > 0 && char.IsLowSurrogate(command[start])) start--;
            string shown = Shorten(command[start..], 96);
            if (command.Length - start <= 96)
            {
                string trimmed = shown.TrimEnd(' ');
                shown = trimmed + new string('␠', shown.Length - trimmed.Length);
            }
            return (start > 0 ? "…" : "") + shown.Replace('\t', '⇥');
        }

        static string Shorten(string text, int max)
        {
            string head = text.Length <= max ? text : text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)] + "…";
            return head.ReplaceLineEndings(" ");
        }
    }
}
