using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LabelForge.App.Localization;
using LabelForge.Core.Checks;

namespace LabelForge.App.ViewModels;

/// <summary>One dialog owns one baseline. A failed or cancelled scan leaves both the
/// visible results and the baseline alone. No references to the active document.</summary>
public sealed partial class LabelLibraryViewModel : ViewModelBase, IDisposable
{
    private LibrarySnapshot? _snapshot;
    private IReadOnlyList<LibraryEntry> _entries = [];
    private CancellationTokenSource? _scan;
    private bool _disposed;

    [ObservableProperty]
    public partial string Query { get; set; } = "";

    [ObservableProperty]
    public partial int Filter { get; set; }

    [ObservableProperty]
    public partial bool UseCsv { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRefresh))]
    public partial bool IsScanning { get; private set; }

    [ObservableProperty]
    public partial string Notice { get; private set; } = "";

    [ObservableProperty]
    public partial string Summary { get; private set; } = "";

    [ObservableProperty]
    public partial LibraryEntry? Selected { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<LibraryEntry> Files { get; private set; } = [];

    public string Folder => _snapshot?.Folder ?? "";
    public bool HasFolder => _snapshot != null;
    public bool CanRefresh => HasFolder && !IsScanning;
    public bool NoMatches => HasFolder && Files.Count == 0;
    public string EmptyMessage => _entries.Count == 0 ? Localizer.T("Library.Empty") : Localizer.T("Library.NoMatches");
    public string CountText => Localizer.F("Library.Files", Files.Count, _entries.Count);

    partial void OnQueryChanged(string value) => FilterFiles();
    partial void OnFilterChanged(int value) => FilterFiles();

    partial void OnUseCsvChanged(bool value)
    {
        if (CanRefresh && _snapshot!.UseCsv != value) _ = ScanAsync(Folder);
    }

    [RelayCommand]
    private Task RefreshAsync() => CanRefresh ? ScanAsync(Folder) : Task.CompletedTask;

    [RelayCommand]
    private void Cancel() => _scan?.Cancel();

    public void ReportFailure(string reason) => Notice = Localizer.F("Library.Failed", reason);

    public async Task ScanAsync(string folder)
    {
        if (_disposed || IsScanning) return;
        using var scan = new CancellationTokenSource();
        _scan = scan;
        IsScanning = true;
        Notice = Localizer.F("Library.Scanning", 0);
        bool csv = UseCsv;
        var progress = new Progress<int>(n =>
        {
            if (_scan == scan && !_disposed) Notice = Localizer.F("Library.Scanning", n);
        });

        try
        {
            LibrarySnapshot? before = _snapshot;
            var (snapshot, reviews) = await Task.Run(() =>
            {
                var next = LabelLibrary.Scan(folder, csv, scan.Token, progress);
                return (next, next.Compare(before));
            }, scan.Token);
            scan.Token.ThrowIfCancellationRequested();
            bool compare = before?.Folder == snapshot.Folder && before.UseCsv == csv;
            var old = _entries;
            _snapshot = snapshot;
            _entries = reviews.Select(row => new LibraryEntry(row)).ToArray();
            if (!compare)
            {
                Query = "";
                Filter = 0;
            }
            FilterFiles();
            foreach (LibraryEntry row in old) row.Dispose();
            Summary = Describe(reviews, compare);
            Notice = "";
            OnPropertyChanged(nameof(Folder));
            OnPropertyChanged(nameof(HasFolder));
        }
        catch (OperationCanceledException)
        {
            Notice = Localizer.T("Library.Cancelled");
        }
        catch (Exception ex)
        {
            ReportFailure(ex.Message);
        }
        finally
        {
            if (_snapshot != null) UseCsv = _snapshot.UseCsv;
            _scan = null;
            IsScanning = false;
        }
    }

    private void FilterFiles()
    {
        string query = Query.Trim();
        string? path = Selected?.Path;
        Files = _entries.Where(f => f.Matches(query, Filter)).ToArray();
        Selected = Files.FirstOrDefault(f => f.Path == path) ?? Files.FirstOrDefault();
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(NoMatches));
        OnPropertyChanged(nameof(EmptyMessage));
    }

    private static string Describe(IReadOnlyList<LibraryReview> reviews, bool compare)
    {
        var issues = reviews.SelectMany(r => r.Issues).ToList();
        int Count(LibraryChange change) => issues.Count(i => i.Change == change);
        if (!compare)
        {
            return Localizer.F("Library.Summary", issues.Count(i => i.Change == LibraryChange.Current &&
                i.Finding.Severity == FindingSeverity.Error), issues.Count(i => i.Change == LibraryChange.Current &&
                i.Finding.Severity == FindingSeverity.Warning), Count(LibraryChange.Inconclusive));
        }

        string changes = Localizer.F("Library.Comparison", Count(LibraryChange.New), Count(LibraryChange.Persistent),
            Count(LibraryChange.Resolved), Count(LibraryChange.Inconclusive));
        int unclassified = Count(LibraryChange.Current);
        return unclassified == 0 ? changes : changes + "   ·   " + Localizer.F("Library.Uncompared", unclassified);
    }

    public void Dispose()
    {
        _disposed = true;
        Cancel();
        foreach (LibraryEntry row in _entries) row.Dispose();
        _entries = [];
        Files = [];
        Selected = null;
        _snapshot = null;
    }
}
