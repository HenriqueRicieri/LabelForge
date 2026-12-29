using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Media.Imaging;
using LabelForge.App.Localization;
using LabelForge.Core.Checks;

namespace LabelForge.App.ViewModels;

public sealed class LibraryEntry(LibraryReview review) : IDisposable
{
    private Bitmap? _preview;
    private bool _disposed;
    private IReadOnlyList<LibraryIssueView>? _issues;

    public string Path => review.File.RelativePath;
    public bool HasPreview => !review.Missing && review.File.Thumbnail.Length != 0;
    public bool IsClear => review.Issues.Count == 0;
    public bool HasNew => review.Issues.Any(i => i.Change == LibraryChange.New);

    public Bitmap? Preview
    {
        get
        {
            if (_disposed || !HasPreview) return null;
            if (_preview == null)
            {
                using var stream = new MemoryStream(review.File.Thumbnail);
                _preview = new Bitmap(stream);
            }
            return _preview;
        }
    }

    public string Details
    {
        get
        {
            if (review.Missing) return Localizer.T("Library.Missing");
            int records = review.File.Checks.Max(c => c.Record);
            int formats = review.File.Checks.Max(c => c.Format);
            if (formats == 0 && records == 0) return Localizer.T("Library.Inconclusive");
            return records > 0 ? Localizer.F("Library.Records", records, formats)
                : Localizer.F("Library.Formats", formats);
        }
    }

    public string Status
    {
        get
        {
            if (review.Missing) return Localizer.T("Library.Missing");
            if (IsClear) return Localizer.T("Library.Clear");
            var active = review.Issues.Where(i => i.Change is LibraryChange.Current or LibraryChange.New
                or LibraryChange.Persistent).ToArray();
            var parts = new List<string>();
            if (active.Length > 0)
            {
                int errors = active.Count(i => i.Finding.Severity == FindingSeverity.Error);
                parts.Add(Localizer.F("Library.Totals", errors, active.Length - errors));
            }
            if (HasNew) parts.Add(Localizer.T("Library.New"));
            if (review.Issues.Any(i => i.Change == LibraryChange.Inconclusive))
                parts.Add(Localizer.T("Library.Inconclusive"));
            if (parts.Count == 0) parts.Add(Localizer.T("Library.Resolved"));
            return string.Join(" · ", parts);
        }
    }

    public IReadOnlyList<LibraryIssueView> Issues => _issues ??= review.Issues
        .OrderBy(i => i.Change != LibraryChange.New)
        .ThenBy(i => i.Change == LibraryChange.Resolved)
        .ThenBy(i => i.Record).ThenBy(i => i.Format)
        .Select(i => new LibraryIssueView(i)).ToArray();

    public bool Matches(string query, int filter)
    {
        if (!review.File.Matches(query) && !review.Issues.Any(i =>
            i.Finding.Code.Contains(query, StringComparison.OrdinalIgnoreCase))) return false;
        return filter switch
        {
            1 => review.Issues.Any(i => i.Change != LibraryChange.Resolved),
            2 => HasNew,
            3 => review.Issues.Any(i => i.Change == LibraryChange.Persistent),
            4 => review.Issues.Any(i => i.Change == LibraryChange.Resolved),
            5 => review.Issues.Any(i => i.Change == LibraryChange.Inconclusive),
            _ => true,
        };
    }

    public void Dispose()
    {
        _disposed = true;
        _preview?.Dispose();
        _preview = null;
    }
}

public sealed class LibraryIssueView(LibraryIssue issue)
{
    public LibraryChange Change => issue.Change;
    public string Code => issue.Finding.Code;
    public string Message => Code == "library.missing" ? Localizer.T("Library.MissingPart") : issue.Finding.Message;
    public string Source => issue.Finding.Excerpt;
    public bool HasSource => Source.Length > 0;
    public string Status => Change switch
    {
        LibraryChange.New => Localizer.T("Library.New"),
        LibraryChange.Persistent => Localizer.T("Library.Persistent"),
        LibraryChange.Resolved => Localizer.T("Library.Resolved"),
        LibraryChange.Inconclusive => Localizer.T("Library.Inconclusive"),
        _ => Severity,
    };

    private string Severity => issue.Finding.Severity == FindingSeverity.Error
        ? Localizer.T("Library.Error") : Localizer.T("Library.Warning");

    public string Location
    {
        get
        {
            var parts = new List<string>();
            if (Change is not (LibraryChange.Current or LibraryChange.Inconclusive)) parts.Add(Severity);
            if (issue.Record != 0) parts.Add(Localizer.F("Library.Record", issue.Record));
            if (issue.Format != 0) parts.Add(Localizer.F("Library.Format", issue.Format));
            if (issue.Finding.Field.Length != 0) parts.Add(issue.Finding.Field);
            if (issue.Finding.Line is { } line) parts.Add(Localizer.F("Library.Line", line));
            if (HasSource && Change is LibraryChange.Resolved or LibraryChange.Inconclusive)
                parts.Add(Localizer.T("Library.Previous"));
            return string.Join(" · ", parts);
        }
    }
}
