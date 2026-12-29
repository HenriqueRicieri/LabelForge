namespace LabelForge.Core.Checks;

public enum LibraryChange
{
    Current,
    New,
    Persistent,
    Resolved,
    Inconclusive,
}

/// <summary>A finding and its source in the scanned revision. Target is stable across
/// reads, unlike the GUIDs assigned when importing raw ZPL.</summary>
public sealed record LibraryFinding(
    string Code, FindingSeverity Severity, string Message, string Target,
    string Field = "", int? Line = null, string Excerpt = "");

/// <summary>One-based CSV record and ZPL format. Zero means no CSV or a file-wide check.
/// Keep successful checks too, so a missing row cannot masquerade as a fix.</summary>
public sealed record LibraryCheck(
    int Record, int Format, IReadOnlyList<LibraryFinding> Findings, string? Failure = null);

public sealed record LibraryFile(
    string RelativePath, string SearchText, byte[] Thumbnail, IReadOnlyList<LibraryCheck> Checks)
{
    public bool Matches(string query) =>
        RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        SearchText.Contains(query, StringComparison.OrdinalIgnoreCase);
}

public sealed record LibraryIssue(int Record, int Format, LibraryFinding Finding, LibraryChange Change);

public sealed record LibraryReview(LibraryFile File, bool Missing, IReadOnlyList<LibraryIssue> Issues);

/// <summary>The comparison is local to two scans of the same folder with the same inputs.
/// Neither the report nor the library needs a cache on disk.</summary>
public sealed record LibrarySnapshot(string Folder, bool UseCsv, IReadOnlyList<LibraryFile> Files)
{
    public IReadOnlyList<LibraryReview> Compare(LibrarySnapshot? previous = null)
    {
        if (previous?.Folder != Folder || previous.UseCsv != UseCsv)
        {
            previous = null;
        }

        var before = previous?.Files.ToDictionary(f => f.RelativePath) ?? [];
        var result = new List<LibraryReview>();
        foreach (LibraryFile file in Files)
        {
            before.Remove(file.RelativePath, out LibraryFile? old);
            result.Add(Review(file, old, previous is not null));
        }

        foreach (LibraryFile removed in before.Values)
        {
            result.Add(Review(null, removed, true));
        }

        return result.OrderBy(row => row.File.RelativePath, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static LibraryReview Review(LibraryFile? file, LibraryFile? old, bool comparing)
    {
        var issues = new List<LibraryIssue>();
        var before = old?.Checks.ToDictionary(c => (c.Record, c.Format)) ?? [];
        // A record-wide failure has format 0. Only a file-wide failure (0, 0)
        // prevents comparison across the entire file.
        var unavailable = before.Values.Where(c => c.Format == 0 && c.Failure != null)
            .Select(c => c.Record).ToHashSet();
        foreach (LibraryCheck check in file?.Checks ?? [])
        {
            before.Remove((check.Record, check.Format), out LibraryCheck? prior);
            if (check.Failure is { } failure)
            {
                issues.Add(new(check.Record, check.Format,
                    new("library.unchecked", FindingSeverity.Error, failure, ""), LibraryChange.Inconclusive));
            }

            // Repeated warnings are a multiset. Matching one must not hide another.
            var unmatched = (prior?.Findings ?? [])
                .GroupBy(f => (f.Code, f.Severity, f.Target))
                .ToDictionary(g => g.Key, g => new Queue<LibraryFinding>(g));
            foreach (LibraryFinding finding in check.Findings)
            {
                bool matched = unmatched.TryGetValue((finding.Code, finding.Severity, finding.Target),
                    out var priorFindings) && priorFindings.TryDequeue(out _);
                bool comparable = comparing && prior?.Failure == null &&
                    !unavailable.Contains(0) && !unavailable.Contains(check.Record);
                LibraryChange change = matched ? LibraryChange.Persistent
                    : !comparable ? LibraryChange.Current
                    : LibraryChange.New;
                issues.Add(new(check.Record, check.Format, finding, change));
            }

            foreach (LibraryFinding priorFinding in unmatched.Values.SelectMany(q => q))
            {
                issues.Add(new(check.Record, check.Format, priorFinding,
                    check.Failure == null ? LibraryChange.Resolved : LibraryChange.Inconclusive));
            }
        }

        foreach (LibraryCheck missing in before.Values)
        {
            if (missing.Findings.Count == 0 && (file == null || missing.Failure == null))
            {
                issues.Add(new(missing.Record, missing.Format,
                    new("library.missing", FindingSeverity.Info, "", ""), LibraryChange.Inconclusive));
            }
            foreach (LibraryFinding finding in missing.Findings)
            {
                issues.Add(new(missing.Record, missing.Format, finding, LibraryChange.Inconclusive));
            }
        }

        return new(file ?? old!, file == null, issues);
    }
}
