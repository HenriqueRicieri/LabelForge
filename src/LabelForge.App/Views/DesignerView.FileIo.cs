using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LabelForge.App.Localization;
using LabelForge.App.Services;
using LabelForge.App.ViewModels;
using LabelForge.Core.Io;
using LabelForge.Core.Model;

namespace LabelForge.App.Views;

public partial class DesignerView
{
    private async void OnShowLibrary(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window owner)
        {
            await new LabelLibraryWindow().ShowDialog(owner);
        }
    }

    private void WireRecentFiles()
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        vm.RecentFiles.CollectionChanged += (_, _) => RebuildRecentMenu(vm);
        RebuildRecentMenu(vm);
    }

    private void RebuildRecentMenu(DesignerViewModel vm)
    {
        RecentMenu.Items.Clear();
        foreach (string path in vm.RecentFiles)
        {
            var item = new MenuItem { Header = path };
            item.Click += async (_, _) =>
            {
                if (await ConfirmDiscardAsync())
                {
                    await vm.OpenRecentCommand.ExecuteAsync(path);
                }
            };
            RecentMenu.Items.Add(item);
        }
    }

    private async void OnOpenLabelSetup(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window owner && ViewModel is { } vm)
        {
            await new LabelSetupWindow
            {
                DataContext = vm,
                Height = Math.Max(240, Math.Min(620, owner.ClientSize.Height - 40)),
                Width = Math.Max(280, Math.Min(700, owner.ClientSize.Width - 40)),
            }.ShowDialog(owner);
        }
    }

    private async void OnAddImage(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || ViewModel is not { } vm)
        {
            return;
        }

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Localizer.T("Picker.AddImage"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Localizer.T("Picker.Images")) { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp"] },
            ],
        });

        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path)
        {
            return;
        }

        await LoadImageAsync(vm, path);
    }

    private void OnImageDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = TryGetImageDrop(e) is not null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnImageDrop(object? sender, DragEventArgs e)
    {
        var drop = TryGetImageDrop(e);
        e.DragEffects = drop is not null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        if (drop is { } image && ViewModel is { } vm)
        {
            await LoadImageAsync(vm, image.Path, image.Position);
        }
    }

    private (string Path, Point Position)? TryGetImageDrop(DragEventArgs e)
    {
        if ((e.DragEffects & DragDropEffects.Copy) == 0 ||
            Canvas.ViewToLabel(e.GetPosition(Canvas)) is not { } position)
        {
            return null;
        }

        var files = e.DataTransfer.TryGetFiles()?.Take(2).ToArray();
        if (files is not [IStorageFile file] || file.TryGetLocalPath() is not { } path)
        {
            return null;
        }

        return System.IO.Path.GetExtension(path).ToLowerInvariant() is
            ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp"
            ? (path, position)
            : null;
    }

    private async Task LoadImageAsync(DesignerViewModel vm, string path, Point? position = null)
    {
        var document = vm.Document;
        try
        {
            byte[] data = await File.ReadAllBytesAsync(path);
            if (ViewModel != vm || vm.Document != document)
            {
                return;
            }

            if (Core.Imaging.ImageRasterizer.Probe(data) is not { } size)
            {
                vm.StatusText = Localizer.F("Status.CouldNotReadImage", Path.GetFileName(path));
                return;
            }

            vm.ArmInsertImage(data, size.Width, size.Height);
            if (position is { } point)
            {
                vm.PlaceAt((int)Math.Round(point.X), (int)Math.Round(point.Y));
                Canvas.Focus();
            }
        }
        catch (Exception ex)
        {
            if (ViewModel == vm && vm.Document == document)
            {
                vm.StatusText = Localizer.F("Status.CouldNotReadImageErr", ex.Message);
            }
        }
    }

    /// <summary>Opens a ZPL label as a document. Read through ZplTextFile so a legacy
    /// CP1252 file keeps its accents instead of collecting replacement characters.</summary>
    private async void OnImportZpl(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDiscardAsync() || await PickZplFile(Localizer.T("Picker.ImportZpl")) is not { } picked)
        {
            return;
        }

        (DesignerViewModel vm, string path) = picked;
        try
        {
            ZplTextRead read = await ZplTextFile.ReadFileAsync(path);
            vm.ImportZplDocument(read.Text, Path.GetFileName(path), DocumentSources.Empty.Including(path));
        }
        catch (Exception ex)
        {
            vm.StatusText = Localizer.F("Status.CouldNotReadFile", ex.Message);
        }
    }

    /// <summary>
    /// Opens another label of the imported file. The picker only shows the view model's
    /// choice, so a pick that the unsaved-changes question cancels puts the picker back
    /// instead of leaving it naming a label that is not on the canvas.
    /// </summary>
    /// <summary>
    /// Recovering replaces the label on the canvas, and the offer stays up while the user
    /// works on something else, so it asks first like New, Open and the rest. The command
    /// itself stays unguarded for the harness.
    /// </summary>
    private async void OnRecoverClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && await ConfirmDiscardAsync())
        {
            await vm.RecoverDocumentCommand.ExecuteAsync(null);
        }
    }

    private async void OnImportedBlockPicked(object? sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is not { } vm || sender is not ComboBox picker
            || picker.SelectedItem is not ImportedBlockViewModel picked
            || ReferenceEquals(picked, vm.SelectedImportedBlock))
        {
            return;
        }

        if (await ConfirmDiscardAsync())
        {
            vm.SelectedImportedBlock = picked;
        }
        else
        {
            // SetCurrentValue, as the picker itself does, keeps the one-way binding alive.
            picker.SetCurrentValue(ComboBox.SelectedItemProperty, vm.SelectedImportedBlock);
        }
    }


    /// <summary>Imports a field list, or a script whose public methods can be called
    /// from a marker. One entry point for both, because which one a file is can be seen
    /// rather than asked. Deliberately not restricted by extension either: the sample
    /// exports were tab separated despite being named .csv, and the reader does not
    /// care.</summary>
    internal async void OnImportFieldCatalog(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || ViewModel is not { } vm)
        {
            return;
        }

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Localizer.T("Picker.ImportCatalog"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Localizer.T("Picker.CatalogFiles"))
                {
                    Patterns = ["*.csv", "*.tsv", "*.txt", "*.cs"],
                },
                new FilePickerFileType(Localizer.T("Picker.AllFiles")) { Patterns = ["*"] },
            ],
        });

        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path)
        {
            return;
        }

        try
        {
            string text = await File.ReadAllTextAsync(path);
            vm.ImportFieldCatalog(text, Path.GetFileNameWithoutExtension(path));
        }
        catch (Exception ex)
        {
            vm.StatusText = Localizer.F("Status.CouldNotReadFile", ex.Message);
        }
    }

    /// <summary>Pulls the logos and stamps out of an existing label. The file is read
    /// through ZplTextFile, not a plain reader, so a legacy CP1252 label does not lose
    /// its accents on the way in even though only the graphics are used here.</summary>
    private async void OnImportGraphics(object? sender, RoutedEventArgs e)
    {
        if (await PickZplFile(Localizer.T("Picker.ImportGraphics")) is not { } picked)
        {
            return;
        }

        (DesignerViewModel vm, string path) = picked;
        try
        {
            ZplTextRead read = await ZplTextFile.ReadFileAsync(path);
            vm.ImportGraphicsFromZpl(read.Text, Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            vm.StatusText = Localizer.F("Status.CouldNotReadFile", ex.Message);
        }
    }

    /// <summary>Shared open dialog for the two ZPL import entries. Null when the window
    /// or view model is not up yet, or when the user cancels.</summary>
    private async Task<(DesignerViewModel Vm, string Path)?> PickZplFile(string title)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || ViewModel is not { } vm)
        {
            return null;
        }

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Localizer.T("Picker.ZplFiles")) { Patterns = ["*.zpl", "*.ZPL", "*.prn", "*.txt"] },
                new FilePickerFileType(Localizer.T("Picker.AllFiles")) { Patterns = ["*"] },
            ],
        });

        return files.FirstOrDefault()?.TryGetLocalPath() is { } path ? (vm, path) : null;
    }


    private async void OnNewFile(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && await ConfirmDiscardAsync())
        {
            vm.NewDocumentCommand.Execute(null);
        }
    }

    private async void OnOpenFile(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || ViewModel is not { } vm
            || !await ConfirmDiscardAsync())
        {
            return;
        }

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Localizer.T("Picker.OpenLabel"),
            AllowMultiple = false,
            FileTypeFilter = [LflType],
        });

        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
        {
            await vm.OpenLabelFileAsync(path);
        }
    }

    private async void OnSaveFile(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && TopLevel.GetTopLevel(this) is { } top)
        {
            await SaveAsync(vm, top);
        }
    }

    private async void OnSaveFileAs(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && TopLevel.GetTopLevel(this) is { } top)
        {
            await SaveAsAsync(vm, top);
        }
    }

    private static async Task<bool> SaveAsync(DesignerViewModel vm, TopLevel owner)
    {
        if (vm.CurrentFilePath is not { } path) return await SaveAsAsync(vm, owner);
        if (await vm.SaveToAsync(path)) return true;
        if (vm.SaveConflict is not { } conflict || owner is not Window window) return false;

        var prompt = new UnsavedChangesWindow(Path.GetFileName(path), conflict);
        var answer = await prompt.ShowDialog<UnsavedChangesChoice>(window);
        if (answer == UnsavedChangesChoice.Save) return await SaveAsAsync(vm, owner, copy: true);
        if (answer == UnsavedChangesChoice.DontSave && conflict.AllowReload)
            await vm.OpenLabelFileAsync(path);
        // A reload during Close or New returns to the label for review.
        return false;
    }

    private static async Task<bool> SaveAsAsync(DesignerViewModel vm, TopLevel top, bool copy = false)
    {
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localizer.T("Picker.SaveLabel"),
            DefaultExtension = "lfl",
            SuggestedFileName = copy ? Path.GetFileNameWithoutExtension(vm.DocumentName) + "-copy.lfl" : "label.lfl",
            FileTypeChoices = [LflType],
        });

        return file?.TryGetLocalPath() is { } path && await vm.SaveToAsync(path);
    }

    private async void OnExportZpl(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || ViewModel is not { } vm)
        {
            return;
        }

        string zpl;
        DocumentSources sources = vm.Sources;
        try
        {
            zpl = vm.BuildCurrentZpl();
        }
        catch (Exception ex)
        {
            vm.StatusText = Localizer.F("Status.CouldNotExport", ex.Message);
            return;
        }

        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localizer.T("Picker.ExportZpl"),
            DefaultExtension = "zpl",
            SuggestedFileName = "label.zpl",
            FileTypeChoices = [new FilePickerFileType("ZPL") { Patterns = ["*.zpl"] }],
        });

        if (file?.TryGetLocalPath() is { } path)
        {
            // Explicit UTF-8 without a BOM: the label declares ^CI28, and three BOM
            // bytes in front of ^XA are bytes a printer has no reason to tolerate.
            // A locked or read-only target is reported, never left to escape this async
            // void handler, where it would take the app down with it.
            try
            {
                await sources.IncludingInputsOf(vm.Sources).WriteExportAsync(path, LabelForge.Core.Io.ZplTextFile.ToBytes(zpl));
                vm.StatusText = Localizer.F("Status.Exported", Path.GetFileName(path));
            }
            catch (Exception ex)
            {
                vm.StatusText = Localizer.F("Status.CouldNotExport", ex.Message);
            }
        }
    }

    /// <summary>
    /// Writes exactly the bytes a print would send.
    ///
    /// Distinct from Export ZPL, which writes the label the ZPL pane shows. A run whose
    /// counter this machine expands is one block per copy rather than one block and a
    /// quantity, and the timestamp on a date field is taken as the job is built. Those
    /// differences are the reason this exists: for a support ticket, a diff against what
    /// the printer actually received, or a fixture to test against later.
    /// </summary>
    private async void OnExportPrintJob(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || ViewModel is not { } vm)
        {
            return;
        }

        LabelForge.Core.Zpl.PrintJobResult job;
        byte[] bytes;
        string description;
        DocumentSources sources = vm.Sources;
        try
        {
            job = vm.BuildPrintJob();
            bytes = LabelForge.Core.Io.ZplTextFile.ToBytes(job.Zpl);
            description = vm.DescribeJob(job);
        }
        catch (Exception ex)
        {
            vm.StatusText = Localizer.F("Status.CouldNotExportJob", ex.Message);
            return;
        }

        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localizer.T("Picker.ExportPrintJob"),
            DefaultExtension = "zpl",
            SuggestedFileName = "print-job.zpl",
            FileTypeChoices = [new FilePickerFileType("ZPL") { Patterns = ["*.zpl"] }],
        });

        if (file?.TryGetLocalPath() is not { } path)
        {
            return;
        }

        try
        {
            await sources.IncludingInputsOf(vm.Sources).WriteExportAsync(path, bytes);

            // A run that fell back from a printer-side feature says so here as well as at
            // print time, since this file is the thing someone will read later.
            string warnings = job.Warnings.Count > 0
                ? " " + string.Join(" ", job.Warnings)
                : string.Empty;
            vm.StatusText =
                Localizer.F("Status.ExportedJob", Path.GetFileName(path), description, warnings);
        }
        catch (Exception ex)
        {
            vm.StatusText = Localizer.F("Status.CouldNotExportJob", ex.Message);
        }
    }

    private async void OnExportPdf(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || ViewModel is not { } vm)
        {
            return;
        }

        DesignerViewModel.RenderRequest request;
        DocumentSources sources = vm.Sources;
        try
        {
            request = vm.CaptureRenderRequest();
        }
        catch (Exception ex)
        {
            vm.StatusText = Localizer.F("Status.CouldNotExport", ex.Message);
            return;
        }

        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localizer.T("Picker.ExportPdf"),
            DefaultExtension = "pdf",
            SuggestedFileName = "label.pdf",
            FileTypeChoices = [new FilePickerFileType(Localizer.T("Picker.PdfDoc")) { Patterns = ["*.pdf"] }],
        });

        if (file?.TryGetLocalPath() is { } path)
        {
            try
            {
                byte[] pdf = await vm.RenderPdfAsync(request);
                await sources.IncludingInputsOf(vm.Sources).WriteExportAsync(path, pdf);
                vm.StatusText = Localizer.F("Status.Exported", Path.GetFileName(path));
            }
            catch (Exception ex)
            {
                vm.StatusText = Localizer.F("Status.CouldNotExport", ex.Message);
            }
        }
    }

    private async void OnExportPng(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || ViewModel is not { } vm)
        {
            return;
        }

        DesignerViewModel.RenderRequest request;
        DocumentSources sources = vm.Sources;
        try
        {
            request = vm.CaptureRenderRequest();
        }
        catch (Exception ex)
        {
            vm.StatusText = Localizer.F("Status.CouldNotExport", ex.Message);
            return;
        }

        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localizer.T("Picker.ExportPng"),
            DefaultExtension = "png",
            SuggestedFileName = "label.png",
            FileTypeChoices = [new FilePickerFileType(Localizer.T("Picker.PngImage")) { Patterns = ["*.png"] }],
        });

        if (file?.TryGetLocalPath() is { } path)
        {
            try
            {
                byte[] png = await vm.RenderPngAsync(request);
                await sources.IncludingInputsOf(vm.Sources).WriteExportAsync(path, png);
                vm.StatusText = Localizer.F("Status.Exported", Path.GetFileName(path));
            }
            catch (Exception ex)
            {
                vm.StatusText = Localizer.F("Status.CouldNotExport", ex.Message);
            }
        }
    }
}
