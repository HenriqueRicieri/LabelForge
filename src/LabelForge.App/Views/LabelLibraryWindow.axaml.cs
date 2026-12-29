using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using LabelForge.App.Localization;
using LabelForge.App.ViewModels;

namespace LabelForge.App.Views;

public partial class LabelLibraryWindow : Window
{
    private readonly LabelLibraryViewModel _library = new();

    public LabelLibraryWindow()
    {
        AvaloniaXamlLoader.Load(this);
        DataContext = _library;
        Closed += (_, _) => _library.Dispose();
    }

    private async void OnChooseFolder(object? sender, RoutedEventArgs args)
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Localizer.T("Library.Choose"),
                AllowMultiple = false,
            });
            using IStorageFolder? folder = folders.FirstOrDefault();
            if (folder == null) return;
            if (folder.TryGetLocalPath() is { } path) await _library.ScanAsync(path);
            else _library.ReportFailure(Localizer.T("Library.LocalOnly"));
        }
        catch (Exception ex)
        {
            _library.ReportFailure(ex.Message);
        }
    }

    private void OnClose(object? sender, RoutedEventArgs args) => Close();
}
