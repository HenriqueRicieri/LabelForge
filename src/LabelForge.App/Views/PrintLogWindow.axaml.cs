using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LabelForge.App.Localization;
using LabelForge.App.ViewModels;
using LabelForge.Core.Printing;

namespace LabelForge.App.Views;

public partial class PrintLogWindow : Window
{
    private readonly DesignerViewModel? _designer;
    private bool _reprinting;

    public PrintLogWindow()
        : this(null)
    {
    }

    public PrintLogWindow(DesignerViewModel? designer)
    {
        InitializeComponent();
        _designer = designer;
        if (_designer is not null)
        {
            KeepZplCheck.IsChecked = _designer.KeepPrintLogZpl;
            RefreshList();
        }
    }

    private void RefreshList()
    {
        if (_designer is null)
        {
            return;
        }

        IReadOnlyList<PrintLogEntry> entries = _designer.PrintLogs.ReadEntries();
        EntriesList.ItemsSource = entries;
        StatusLabel.Text = entries.Count == 0
            ? Localizer.T("PrintLog.Empty")
            : Localizer.F("PrintLog.CountAt", entries.Count, _designer.PrintLogs.KeptBytes() / 1048576.0,
                PrintLogStore.DefaultMaxKeptBytes / 1048576, _designer.PrintLogs.FilePath);
        UpdateButtons();
    }

    private PrintLogEntry? SelectedEntry => EntriesList.SelectedItem as PrintLogEntry;

    private void UpdateButtons()
    {
        PrintLogEntry? entry = SelectedEntry;
        bool kept = entry is not null && _designer?.PrintLogs.HasJob(entry) == true;
        ViewButton.IsEnabled = kept;
        ReprintButton.IsEnabled = kept && !_reprinting;
        OpenButton.IsEnabled = entry is not null && Path.IsPathRooted(entry.DocumentPath) &&
            File.Exists(entry.DocumentPath);
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        UpdateButtons();
        if (_reprinting || SelectedEntry is not { } entry || _designer is null)
        {
            return;
        }

        if (_designer.PrintLogs.ReadJob(entry) is not { } job)
        {
            StatusLabel.Text = entry.JobStoreReason == PrintLogStore.JobStoreTooLarge
                ? Localizer.T("PrintLog.TooLarge")
                : Localizer.T("PrintLog.NotKept");
            return;
        }

        string labels = entry.Copies switch
        {
            0 => Localizer.T("PrintLog.WholeJob"),
            1 => Localizer.T("Print.LabelOne"),
            _ => Localizer.F("Print.LabelMany", entry.Copies),
        };

        // The bytes are the same, but ^FC has the printer write the date as it prints.
        string clock = job.AsSpan().IndexOf("^FC"u8) >= 0 ? " " + Localizer.T("PrintLog.PrinterClock") : string.Empty;
        StatusLabel.Text = Localizer.F("PrintLog.Ready", labels, entry.Printer) + clock;
    }

    private void OnKeepZplChanged(object? sender, RoutedEventArgs e)
    {
        if (_designer is not null)
        {
            _designer.KeepPrintLogZpl = KeepZplCheck.IsChecked == true;
        }
    }

    private async void OnOpenClick(object? sender, RoutedEventArgs e) =>
        await ShowInEditorAsync((shell, entry) => shell.OpenPrintLogFileAsync(entry));

    private async void OnViewClick(object? sender, RoutedEventArgs e) =>
        await ShowInEditorAsync((shell, entry) => shell.ViewPrintedJobAsync(entry));

    private async Task ShowInEditorAsync(Func<MainViewModel, PrintLogEntry, Task<bool?>> show)
    {
        if (SelectedEntry is not { } entry || Owner is not MainWindow { DataContext: MainViewModel shell })
        {
            return;
        }

        try
        {
            switch (await show(shell, entry))
            {
                case true:
                    Close();
                    break;
                case false:
                    StatusLabel.Text = Localizer.T("PrintLog.OpenFailed");
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            StatusLabel.Text = Localizer.F("Status.CouldNotOpenFile", entry.DocumentDisplay, ex.Message);
        }
    }

    private async void OnReprintClick(object? sender, RoutedEventArgs e)
    {
        if (_reprinting || SelectedEntry is not { } entry || _designer is null)
        {
            return;
        }

        _reprinting = true;
        UpdateButtons();
        StatusLabel.Text = Localizer.F("PrintLog.Reprinting", entry.Printer);
        try
        {
            string message = await _designer.ReprintLogEntryAsync(entry);
            RefreshList();
            StatusLabel.Text = message;
        }
        catch (Exception ex)
        {
            StatusLabel.Text = Localizer.F("PrintLog.ReprintFailed", ex.Message);
        }
        finally
        {
            _reprinting = false;
            UpdateButtons();
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
