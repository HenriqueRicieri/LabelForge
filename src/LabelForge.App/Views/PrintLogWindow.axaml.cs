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
            : Localizer.F("PrintLog.CountAt", entries.Count, _designer.PrintLogs.FilePath);
        UpdateButtons();
    }

    private PrintLogEntry? SelectedEntry => EntriesList.SelectedItem as PrintLogEntry;

    private void UpdateButtons()
    {
        PrintLogEntry? entry = SelectedEntry;
        bool canOpen = entry is not null &&
            (entry.HasZpl || (!string.IsNullOrWhiteSpace(entry.DocumentPath) &&
                              entry.DocumentPath != "unsaved" &&
                              File.Exists(entry.DocumentPath)));
        bool canReprint = entry is not null &&
            (entry.HasZpl || (!string.IsNullOrWhiteSpace(entry.DocumentPath) &&
                              entry.DocumentPath != "unsaved" &&
                              File.Exists(entry.DocumentPath)));
        OpenButton.IsEnabled = canOpen;
        ReprintButton.IsEnabled = canReprint;
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void OnKeepZplChanged(object? sender, RoutedEventArgs e)
    {
        if (_designer is not null)
        {
            _designer.KeepPrintLogZpl = KeepZplCheck.IsChecked == true;
        }
    }

    private async void OnOpenClick(object? sender, RoutedEventArgs e)
    {
        if (SelectedEntry is not { } entry || _designer is null)
        {
            return;
        }

        if (Owner is not MainWindow { DataContext: MainViewModel shell })
        {
            return;
        }

        try
        {
            switch (await shell.OpenPrintLogEntryAsync(entry))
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
        if (SelectedEntry is not { } entry || _designer is null)
        {
            return;
        }

        ReprintButton.IsEnabled = false;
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
            UpdateButtons();
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
