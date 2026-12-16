using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LabelForge.App.Localization;
using LabelForge.Core.Checks;
using LabelForge.Core.Model;
using LabelForge.Core.Templating;

namespace LabelForge.App.ViewModels;

/// <summary>Display row for one CSV record flagged by Designer "Check all rows".</summary>
public sealed class CsvIssueRowViewModel(CsvRowResult row)
{
    public int RecordIndex { get; } = row.RecordIndex;

    public int LineNumber { get; } = row.LineNumber;

    public bool HasErrors { get; } = row.HasErrors;

    public string SeverityBadge => HasErrors ? Localizer.T("Preflight.BadgeErr") : Localizer.T("Preflight.BadgeWarn");

    public string BadgeBackground => HasErrors ? "#DC2626" : "#D97706";

    public string Header => Localizer.F("Csv.RecordHeader", RecordIndex, LineNumber);

    public string Summary { get; } = BuildSummary(row);

    private static string BuildSummary(CsvRowResult row)
    {
        var messages = new List<string>(row.Errors);
        messages.AddRange(row.Findings
            .Where(f => f.Severity is FindingSeverity.Error or FindingSeverity.Warning)
            .Select(f => f.Message));
        return string.Join("; ", messages);
    }
}

public partial class DesignerViewModel
{
    private CsvTable? _csvTable;
    private int _csvRecordIndex = -1;

    /// <summary>Names of saved test-data presets on the current document.</summary>
    public ObservableCollection<string> SampleScenarioNames { get; } = [];

    /// <summary>Failing or warning CSV rows from the latest "Check all rows" run.</summary>
    public ObservableCollection<CsvIssueRowViewModel> CsvIssueRows { get; } = [];

    [ObservableProperty]
    public partial string? SelectedSampleScenarioName { get; set; }

    [ObservableProperty]
    public partial string NewScenarioName { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCsvLoaded))]
    [NotifyPropertyChangedFor(nameof(CsvRecordLabel))]
    [NotifyPropertyChangedFor(nameof(CanPreviousCsvRecord))]
    [NotifyPropertyChangedFor(nameof(CanNextCsvRecord))]
    public partial string CsvSourceName { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCsvCheckSummary))]
    public partial string CsvCheckSummary { get; set; } = string.Empty;

    public bool HasSampleScenarios => SampleScenarioNames.Count > 0;

    [ObservableProperty]
    public partial bool IsCsvPinned { get; set; }

    public bool HasCsvLoaded => _csvTable is { Rows.Count: > 0 };

    public bool HasCsvCheckSummary => !string.IsNullOrEmpty(CsvCheckSummary);

    public bool CanPreviousCsvRecord => _csvTable is { Rows.Count: > 0 } && _csvRecordIndex > 0;

    public bool CanNextCsvRecord => _csvTable is { Rows.Count: > 0 } && _csvRecordIndex + 1 < _csvTable.Rows.Count;

    public string CsvRecordLabel => _csvTable is { Rows.Count: > 0 } && _csvRecordIndex >= 0
        ? Localizer.F("Csv.RecordOf", _csvRecordIndex + 1, _csvTable.Rows.Count)
        : Localizer.T("Csv.NoCsvLoaded");

    /// <summary>Active CSV record values overriding preview rendering, or null when no CSV is active.</summary>
    public IReadOnlyDictionary<string, string>? ActiveCsvValues =>
        _csvTable is not null && _csvRecordIndex >= 0 && _csvRecordIndex < _csvTable.Rows.Count
            ? _csvTable.Rows[_csvRecordIndex].Values
            : null;

    /// <summary>Loads a CSV file into the Designer record browser and previews Record 1
    /// without modifying saved template markers or dirtying the document.</summary>
    public bool LoadCsvFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            CsvTable table = CsvTable.LoadFile(path);
            return ApplyLoadedCsv(table, Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            Notify(Localizer.F("Csv.LoadError", ex.Message));
            return false;
        }
    }

    /// <summary>Loads CSV text directly (used by tests and E2E checks).</summary>
    public bool LoadCsvText(string csvText, string sourceName = "data.csv")
    {
        ArgumentNullException.ThrowIfNull(csvText);
        try
        {
            CsvTable table = CsvTable.Parse(csvText);
            return ApplyLoadedCsv(table, sourceName);
        }
        catch (Exception ex)
        {
            Notify(Localizer.F("Csv.ParseError", ex.Message));
            return false;
        }
    }

    private bool ApplyLoadedCsv(CsvTable table, string sourceName)
    {
        if (table.Rows.Count == 0)
        {
            Notify(Localizer.T("Csv.NoRows"));
            return false;
        }

        IsCsvPinned = false;
        _csvTable = table;
        _csvRecordIndex = 0;
        CsvIssueRows.Clear();
        CsvCheckSummary = string.Empty;
        CsvSourceName = sourceName;
        NotifyCsvNavigationChanged();
        ScheduleRender();
        return true;
    }

    [RelayCommand]
    private void PreviousCsvRecord()
    {
        if (!CanPreviousCsvRecord)
        {
            return;
        }

        _csvRecordIndex--;
        NotifyCsvNavigationChanged();
        ScheduleRender();
    }

    [RelayCommand]
    private void NextCsvRecord()
    {
        if (!CanNextCsvRecord)
        {
            return;
        }

        _csvRecordIndex++;
        NotifyCsvNavigationChanged();
        ScheduleRender();
    }

    [RelayCommand]
    private void ClearCsv()
    {
        ResetCsv();
        ScheduleRender();
    }

    private void ResetCsv()
    {
        IsCsvPinned = false;
        _csvTable = null;
        _csvRecordIndex = -1;
        CsvIssueRows.Clear();
        CsvCheckSummary = string.Empty;
        CsvSourceName = string.Empty;
        NotifyCsvNavigationChanged();
    }

    /// <summary>Jumps preview to a 1-based record index (for example after clicking a failing row).</summary>
    public void JumpToCsvRecord(int recordIndex)
    {
        if (_csvTable is null || recordIndex < 1 || recordIndex > _csvTable.Rows.Count)
        {
            return;
        }

        _csvRecordIndex = recordIndex - 1;
        NotifyCsvNavigationChanged();
        ScheduleRender();
    }

    [RelayCommand]
    private void CheckAllCsvRows()
    {
        if (_csvTable is null || _csvTable.Rows.Count == 0)
        {
            return;
        }

        var options = new LabelCheckOptions(SelectedFieldCatalog, SelectedPrinter, IncludeAdvisoryChecks: false);
        IReadOnlyList<CsvRowResult> results = CsvBatchEngine.ValidateAllRows(Document, _csvTable, options);

        CsvIssueRows.Clear();
        int badCount = 0;
        foreach (CsvRowResult row in results)
        {
            if (row.HasIssues)
            {
                badCount++;
                CsvIssueRows.Add(new CsvIssueRowViewModel(row));
            }
        }

        CsvCheckSummary = badCount == 0
            ? Localizer.F("Csv.AllPassed", results.Count)
            : Localizer.F("Csv.RowsNeedAttention", badCount, results.Count);
    }

    [RelayCommand]
    private void SaveSampleScenario()
    {
        string name = string.IsNullOrWhiteSpace(NewScenarioName)
            ? Localizer.F("Scenario.DefaultName", SampleScenarioNames.Count + 1)
            : NewScenarioName.Trim();

        List<SampleScenario> list = Document.GetOrCreateSampleScenarios();
        var snapshot = new Dictionary<string, string>(Document.SampleValues, StringComparer.Ordinal);
        int existing = list.FindIndex(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0)
        {
            list[existing] = new SampleScenario(name, snapshot);
        }
        else
        {
            list.Add(new SampleScenario(name, snapshot));
        }

        NewScenarioName = string.Empty;
        RefreshSampleScenarios(selectName: name);
        RecordUndo($"scenario.save.{name}");
        Notify(Localizer.F("Scenario.Saved", name));
    }

    [RelayCommand]
    private void ApplySampleScenario()
    {
        if (string.IsNullOrWhiteSpace(SelectedSampleScenarioName) || Document.SampleScenarios is null)
        {
            return;
        }

        SampleScenario? found = Document.SampleScenarios.FirstOrDefault(
            s => string.Equals(s.Name, SelectedSampleScenarioName, StringComparison.OrdinalIgnoreCase));
        if (found is null)
        {
            return;
        }

        Document.SampleValues.Clear();
        foreach (KeyValuePair<string, string> pair in found.Values)
        {
            Document.SampleValues[pair.Key] = pair.Value;
        }

        // Force Variables view models to refresh their displayed sample text without altering markers.
        _variablesDocument = null;
        RefreshVariables();
        RecordUndo($"scenario.apply.{found.Name}");
        ScheduleRender();
        Notify(Localizer.F("Scenario.Applied", found.Name));
    }

    [RelayCommand]
    private void DeleteSampleScenario()
    {
        if (string.IsNullOrWhiteSpace(SelectedSampleScenarioName) || Document.SampleScenarios is null)
        {
            return;
        }

        List<SampleScenario> list = Document.GetOrCreateSampleScenarios();
        int idx = list.FindIndex(s => string.Equals(s.Name, SelectedSampleScenarioName, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
        {
            return;
        }

        string removed = list[idx].Name;
        list.RemoveAt(idx);
        RefreshSampleScenarios();
        RecordUndo($"scenario.delete.{removed}");
        Notify(Localizer.F("Scenario.Deleted", removed));
    }

    private void RefreshSampleScenarios(string? selectName = null)
    {
        string? keep = selectName ?? SelectedSampleScenarioName;
        SampleScenarioNames.Clear();
        if (Document.SampleScenarios is { Count: > 0 } scenarios)
        {
            foreach (SampleScenario scenario in scenarios)
            {
                SampleScenarioNames.Add(scenario.Name);
            }
        }

        SelectedSampleScenarioName = keep is not null && SampleScenarioNames.Contains(keep)
            ? keep
            : SampleScenarioNames.FirstOrDefault();
        OnPropertyChanged(nameof(HasSampleScenarios));
    }

    private void NotifyCsvNavigationChanged()
    {
        OnPropertyChanged(nameof(HasCsvLoaded));
        OnPropertyChanged(nameof(CsvRecordLabel));
        OnPropertyChanged(nameof(CanPreviousCsvRecord));
        OnPropertyChanged(nameof(CanNextCsvRecord));
        OnPropertyChanged(nameof(ActiveCsvValues));
        foreach (var variable in Variables)
        {
            variable.SetCsvValues(ActiveCsvValues);
        }
        RefreshReadout();
        CanvasRevision++;
    }
}
