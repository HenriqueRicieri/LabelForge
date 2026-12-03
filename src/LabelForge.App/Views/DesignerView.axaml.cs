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
using LabelForge.App.Services;
using LabelForge.App.ViewModels;
using LabelForge.Core.Io;
using LabelForge.Core.Model;

namespace LabelForge.App.Views;

public partial class DesignerView : UserControl
{
    private TopLevel? _topLevel;
    private bool _syncingScroll;

    public DesignerView()
    {
        InitializeComponent();
        InitializeWorkspace();
        InitializeOutlineDrag();
        QuickContentEditor.AddHandler(KeyDownEvent, OnQuickContentKeyDown, RoutingStrategies.Tunnel);
        PositionXInput.LostFocus += (_, _) => NormalizePositionInput(PositionXInput, horizontal: true);
        PositionYInput.LostFocus += (_, _) => NormalizePositionInput(PositionYInput, horizontal: false);

        // The recent-files submenu is rebuilt in code: a handful of items, and it
        // sidesteps binding ancestor lookups inside menu popups.
        DataContextChanged += (_, _) =>
        {
            WireRecentFiles();
            WireZplSelectionSync();
        };
        ZplPanel.Expanded += (_, _) => SyncSelectedElementZplHighlight();

        // Same reasoning for the grid pitches: a fixed handful, and the tick beside the
        // active one has to be recomputed each time the menu opens.
        GridMenu.SubmenuOpened += (_, _) => BuildGridMenu();
        BuildGridMenu();

        Canvas.DocumentEdited += (_, _) => ViewModel?.NotifyDocumentEdited();
        Canvas.LiveEdited += (_, _) => ViewModel?.NotifyDocumentPreview();
        Canvas.GestureStarted += (kind, elements, snapshot) => ViewModel?.BeginGesturePreview(kind, elements, snapshot);
        Canvas.GestureEnded += committed => ViewModel?.EndGesturePreview(committed);
        Canvas.DeleteRequested += (_, _) => ViewModel?.DeleteSelectedCommand.Execute(null);
        Canvas.PointerDotsChanged += (x, y) => ViewModel?.ReportPointer(x, y);
        Canvas.PointerLeftLabel += (_, _) => ViewModel?.ReportPointerLeft();
        Canvas.EditRequested += (_, _) => FocusSelectedField();
        Canvas.ContextMenuRequested += OnCanvasContextMenu;
        Canvas.PlaceRequested += (x, y) =>
        {
            if (ViewModel is not { } vm)
            {
                return;
            }
            Element? previous = vm.SelectedElement;
            vm.PlaceAt(x, y);
            if (!ReferenceEquals(previous, vm.SelectedElement))
            {
                FocusPlacedContent();
            }
        };
        Canvas.BeginDrawRequested += (x, y) => ViewModel?.BeginDrawAt(x, y);
        Canvas.DrawCommitted += (_, _) =>
        {
            ViewModel?.CommitDraw();
            FocusPlacedContent();
        };
        Canvas.DrawCancelled += (_, _) => ViewModel?.CancelDraw();
        Canvas.CancelRequested += (_, _) => ViewModel?.CancelInsert();

        DragDrop.SetAllowDrop(Canvas, true);
        DragDrop.AddDragEnterHandler(Canvas, OnImageDragOver);
        DragDrop.AddDragOverHandler(Canvas, OnImageDragOver);
        DragDrop.AddDropHandler(Canvas, OnImageDrop);

        Canvas.ViewChanged += (_, _) => SyncScrollBars();
        CanvasHScroll.ValueChanged += (_, _) => OnScrollBarChanged();
        CanvasVScroll.ValueChanged += (_, _) => OnScrollBarChanged();
        ZoomOutButton.Click += (_, _) => Canvas.ZoomBy(1 / 1.25);
        ZoomInButton.Click += (_, _) => Canvas.ZoomBy(1.25);
    }

    private void NormalizePositionInput(NumericUpDown input, bool horizontal)
    {
        // The binding keeps a typed value if it rounds to the dot already stored.
        Dispatcher.UIThread.Post(() =>
        {
            if (ViewModel?.SelectionProperties is not { } properties) return;
            decimal stored = horizontal ? properties.X : properties.Y;
            if (input.Value != stored)
                input.SetCurrentValue(NumericUpDown.ValueProperty, stored);
        }, DispatcherPriority.Background);
    }

    private void OnMeasuredInputLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is not NumericUpDown input) return;
        object? selection = input.DataContext;

        // Tag follows the stored measure one-way. If a typed value rounds to the
        // current printer dot, Value can keep that typed value until focus leaves.
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(input.DataContext, selection) || input.Tag is not decimal stored) return;
            if (input.Value != stored)
                input.SetCurrentValue(NumericUpDown.ValueProperty, stored);
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// Builds the canvas context menu for whatever the pointer was over.
    ///
    /// Two menus rather than one long one with half of it greyed out: right-clicking an
    /// element asks about that element, and right-clicking bare stock asks what to put
    /// there. Everything offered runs the same command the menu bar and the keyboard run,
    /// so there is one implementation of copy and one of delete, not three.
    /// </summary>
    private void OnCanvasContextMenu(LabelForge.Core.Model.Element? element, int x, int y)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        MenuFlyout menu = element is null ? EmptyCanvasMenu(vm, x, y) : ElementMenu(vm, element);
        if (menu.Items.Count > 0)
        {
            menu.ShowAt(Canvas, showAtPointer: true);
        }
    }

    private MenuFlyout ElementMenu(DesignerViewModel vm, LabelForge.Core.Model.Element element)
    {
        var menu = new MenuFlyout();
        var edit = new MenuItem { Header = "Edit", IsEnabled = vm.IsSingleSelection };
        edit.Click += OnEditSelectedField;
        menu.Items.Add(edit);
        menu.Items.Add(new Separator());
        Add(menu, "Cut", vm.CutCommand);
        Add(menu, "Copy", vm.CopyCommand);
        Add(menu, "Duplicate", vm.DuplicateCommand);
        Add(menu, "Delete", vm.DeleteSelectedCommand);
        menu.Items.Add(new Separator());
        Add(menu, "Group", vm.GroupSelectionCommand);
        Add(menu, "Ungroup", vm.UngroupSelectionCommand);
        Add(menu, "Rotate 90", vm.Rotate90Command);
        Add(menu, "Bring to Front", vm.BringToFrontCommand);
        Add(menu, "Bring Forward", vm.BringForwardCommand);
        Add(menu, "Send Backward", vm.SendBackwardCommand);
        Add(menu, "Send to Back", vm.SendToBackCommand);
        menu.Items.Add(new Separator());

        // The two switches that are otherwise a trip to the properties panel, and the two
        // most likely to be wanted for several elements one after another.
        var frame = new MenuItem { Header = "Zoom to Selection" };
        frame.Click += (_, _) => Canvas.ZoomToSelection();
        menu.Items.Add(frame);
        menu.Items.Add(new Separator());

        var locked = new MenuItem { Header = "Lock position", Icon = Check(element.IsLocked) };
        locked.Click += (_, _) =>
        {
            element.IsLocked = !element.IsLocked;
            vm.NotifyDocumentEdited();
        };
        menu.Items.Add(locked);

        var suppressed = new MenuItem { Header = "Do not print", Icon = Check(element.DoNotPrint) };
        suppressed.Click += (_, _) =>
        {
            element.DoNotPrint = !element.DoNotPrint;
            vm.NotifyDocumentEdited();
        };
        menu.Items.Add(suppressed);

        // Alignment only means something once there is more than one thing to align.
        if (vm.SelectionCount > 1)
        {
            menu.Items.Add(new Separator());
            var align = new MenuItem { Header = "Align" };
            Add(align, "Left", vm.AlignLeftCommand);
            Add(align, "Center", vm.AlignCenterHorizontalCommand);
            Add(align, "Right", vm.AlignRightCommand);
            align.Items.Add(new Separator());
            Add(align, "Top", vm.AlignTopCommand);
            Add(align, "Middle", vm.AlignMiddleCommand);
            Add(align, "Bottom", vm.AlignBottomCommand);
            align.Items.Add(new Separator());
            Add(align, "Distribute Horizontally", vm.DistributeHorizontalCommand);
            Add(align, "Distribute Vertically", vm.DistributeVerticalCommand);
            menu.Items.Add(align);
        }

        return menu;
    }

    private MenuFlyout EmptyCanvasMenu(DesignerViewModel vm, int x, int y)
    {
        var menu = new MenuFlyout();

        var pasteHere = new MenuItem
        {
            Header = "Paste Here",
            IsEnabled = vm.CanPaste,
        };
        pasteHere.Click += async (_, _) => await vm.PasteAt(x, y);
        menu.Items.Add(pasteHere);
        Add(menu, "Paste", vm.PasteCommand);
        Add(menu, "Paste in Place", vm.PasteInPlaceCommand);
        Add(menu, "Select All", vm.SelectAllCommand);
        menu.Items.Add(new Separator());

        // Insert places where the click landed. Arming a tool and asking for a second
        // click would be asking twice for something already said.
        var insert = new MenuItem { Header = "Insert Here" };
        InsertItem(insert, "Text", vm, vm.AddTextCommand, x, y);
        InsertItem(insert, "Box", vm, vm.AddBoxCommand, x, y);
        InsertItem(insert, "Line", vm, vm.AddLineCommand, x, y);
        InsertItem(insert, "Ellipse", vm, vm.AddEllipseCommand, x, y);
        InsertItem(insert, "Diagonal Line", vm, vm.AddDiagonalCommand, x, y);
        InsertItem(insert, "Barcode", vm, vm.AddBarcodeCommand, x, y);
        InsertItem(insert, "QR Code", vm, vm.AddQrCommand, x, y);
        InsertItem(insert, "Data Matrix", vm, vm.AddDataMatrixCommand, x, y);
        InsertItem(insert, "PDF417", vm, vm.AddPdf417Command, x, y);
        menu.Items.Add(insert);

        menu.Items.Add(new Separator());
        var frame = new MenuItem { Header = "Zoom to Selection" };
        frame.Click += (_, _) => Canvas.ZoomToSelection();
        menu.Items.Add(frame);

        var fit = new MenuItem { Header = "Fit to Window" };
        fit.Click += (_, _) => Canvas.ResetView();
        menu.Items.Add(fit);

        var actual = new MenuItem { Header = "Zoom 100%" };
        actual.Click += (_, _) => Canvas.SetZoom(1);
        menu.Items.Add(actual);

        return menu;
    }

    private void InsertItem(
        MenuItem parent,
        string header,
        DesignerViewModel vm,
        System.Windows.Input.ICommand arm,
        int x,
        int y)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) =>
        {
            Element? previous = vm.SelectedElement;
            vm.InsertAt(arm, x, y);
            if (!ReferenceEquals(previous, vm.SelectedElement))
            {
                FocusPlacedContent();
            }
        };
        parent.Items.Add(item);
    }

    private static void Add(MenuFlyout menu, string header, System.Windows.Input.ICommand command) =>
        menu.Items.Add(new MenuItem { Header = header, Command = command });

    private static void Add(MenuItem parent, string header, System.Windows.Input.ICommand command) =>
        parent.Items.Add(new MenuItem { Header = header, Command = command });

    /// <summary>A tick beside a switch that is on. Avalonia has no checkable menu item,
    /// and a header that changed between "Lock" and "Unlock" would make the reader work
    /// out the current state from the verb.</summary>
    private static Control? Check(bool on) =>
        on ? new TextBlock { Text = "✓" } : null;

    /// <summary>
    /// The grid pitches on offer, with a tick beside the one in force.
    ///
    /// A handful of presets rather than a free number: the useful pitches are the ones a
    /// ruler already reads in, and a box accepting an arbitrary pitch would invite a grid nothing else
    /// on the label lines up with.
    /// </summary>
    private void BuildGridMenu()
    {
        GridMenu.Items.Clear();
        if (ViewModel is not { } vm)
        {
            return;
        }

        foreach (double pitch in new[] { 0d, 1, 2, 2.5, 5, 10 })
        {
            double value = pitch;
            var item = new MenuItem
            {
                Header = value <= 0
                    ? "Off"
                    : (value / 10).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " cm",
                Icon = Check(Math.Abs(vm.GridPitchMm - value) < 0.001),
            };
            item.Click += (_, _) => vm.GridPitchMm = value;
            GridMenu.Items.Add(item);
        }
    }

    /// <summary>
    /// Opens the gallery of starter labels, and starts a new label from whichever was
    /// picked.
    ///
    /// Built at the density the designer is already set to, so the gallery's pictures and
    /// the label it creates are the same label. Unsaved work is asked about first, like
    /// every other way of replacing the label.
    /// </summary>
    private async void OnNewFromSample(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || ViewModel is not { } vm
            || !await ConfirmDiscardAsync())
        {
            return;
        }

        var window = new StarterGalleryWindow
        {
            DataContext = new StarterGalleryViewModel(vm.Document.Dpmm),
        };

        if (await window.ShowDialog<Core.Starters.StarterLabel?>(owner) is { } starter)
        {
            vm.LoadStarter(starter);
        }
    }

    /// <summary>Opens the keyboard and mouse reference. Modal to the window, because it
    /// is something you consult and close rather than work beside.</summary>
    private async void OnShowShortcuts(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        await new ShortcutsWindow
        {
            Width = Math.Max(280, Math.Min(560, owner.ClientSize.Width - 40)),
            Height = Math.Max(240, Math.Min(640, owner.ClientSize.Height - 40)),
        }.ShowDialog(owner);
    }

    /// <summary>Pushes the canvas view (extent, viewport, offset) into the scrollbars
    /// and refreshes the zoom readout. Guarded so the resulting ValueChanged does not
    /// bounce back into the canvas.</summary>
    private void SyncScrollBars()
    {
        var (h, v) = Canvas.GetScrollInfo();
        _syncingScroll = true;
        try
        {
            CanvasHScroll.Maximum = Math.Max(h.Extent - h.Viewport, 0);
            CanvasHScroll.ViewportSize = h.Viewport;
            CanvasHScroll.Value = Math.Clamp(h.Offset, 0, CanvasHScroll.Maximum);

            CanvasVScroll.Maximum = Math.Max(v.Extent - v.Viewport, 0);
            CanvasVScroll.ViewportSize = v.Viewport;
            CanvasVScroll.Value = Math.Clamp(v.Offset, 0, CanvasVScroll.Maximum);
        }
        finally
        {
            _syncingScroll = false;
        }

        ZoomLevelButton.Content = Math.Round(Canvas.GetZoom() * 100)
            .ToString(System.Globalization.CultureInfo.InvariantCulture) + "%";
    }

    private void OnZoom50(object? sender, RoutedEventArgs e) => Canvas.SetZoom(0.5);

    private void OnZoom100(object? sender, RoutedEventArgs e) => Canvas.SetZoom(1);

    private void OnZoom200(object? sender, RoutedEventArgs e) => Canvas.SetZoom(2);

    private void OnZoomFit(object? sender, RoutedEventArgs e) => Canvas.ResetView();

    private void OnOpenPreflight(object? sender, RoutedEventArgs e)
    {
        RevealInspector();
        InspectorTabs.SelectedIndex = 3;
    }

    private void OnPreflightItemClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: PreflightItemViewModel item } && ViewModel is { } vm)
        {
            if (vm.SelectFindingElements(item.Finding))
            {
                Canvas.ZoomToSelection();
            }
        }
    }

    private async void OnLoadCsvClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Load CSV data for preview",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("CSV files") { Patterns = ["*.csv", "*.txt"] },
                FilePickerFileTypes.All,
            ],
        });

        string? path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path))
        {
            vm.LoadCsvFile(path);
        }
    }

    private void OnCsvIssueRowClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CsvIssueRowViewModel row } && ViewModel is { } vm)
        {
            vm.JumpToCsvRecord(row.RecordIndex);
        }
    }

    private async void OnOpenPrintLog(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        var window = new PrintLogWindow(vm);
        await window.ShowDialog(owner);
    }

    private async void OnInsertGridTable(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        var dialog = new GridTableWindow(vm.Document.WidthMm * 0.8, vm.Document.HeightMm * 0.5);
        GridTableDialogResult? result = await dialog.ShowDialog<GridTableDialogResult?>(owner);
        if (result is not null)
        {
            vm.InsertGridTable(
                result.Rows,
                result.Columns,
                result.WidthMm,
                result.HeightMm,
                result.OuterBorderDots,
                result.InnerDividerDots);
        }
    }

    private async void OnConnectAiAssistant(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        var dialog = new McpConnectWindow();
        await dialog.ShowDialog(owner);
    }

    private void OnScrollBarChanged()
    {
        if (!_syncingScroll)
        {
            Canvas.SetScrollOffsets(CanvasHScroll.Value, CanvasVScroll.Value);
        }
    }

    private DesignerViewModel? ViewModel => DataContext as DesignerViewModel;

    private void OnOutlineFindTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (sender is TextBox box && ViewModel is { } vm)
        {
            vm.OutlineFindText = box.Text ?? string.Empty;
            ScrollToFoundOutline();
        }
    }

    private void OnOutlineFindKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            vm.FindNextOutline();
            ScrollToFoundOutline();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.OutlineFindText = string.Empty;
            e.Handled = true;
        }
    }

    private void OnClearOutlineFind(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            vm.OutlineFindText = string.Empty;
            OutlineFindBox.Focus();
        }
    }

    private void ScrollToFoundOutline()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (ElementsList.IsEffectivelyVisible &&
                ViewModel is { SelectedOutlineRow: { } row } vm &&
                !string.IsNullOrWhiteSpace(vm.OutlineFindText) &&
                vm.OutlineFindStatus != "No matches")
            {
                ElementsList.ScrollIntoView(row);
            }
        }, DispatcherPriority.Background);
    }

    private DesignerViewModel? _zplSyncVm;

    private void WireZplSelectionSync()
    {
        if (_zplSyncVm is not null)
        {
            _zplSyncVm.Selection.Changed -= OnSelectionChangedForZpl;
            _zplSyncVm.PropertyChanged -= OnDesignerPropertyChangedForZpl;
            _zplSyncVm = null;
        }

        if (ViewModel is not { } vm)
        {
            return;
        }

        _zplSyncVm = vm;
        vm.Selection.Changed += OnSelectionChangedForZpl;
        vm.PropertyChanged += OnDesignerPropertyChangedForZpl;
        SyncSelectedElementZplHighlight();
    }

    private void OnSelectionChangedForZpl(object? sender, EventArgs e) =>
        SyncSelectedElementZplHighlight();

    private void OnDesignerPropertyChangedForZpl(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DesignerViewModel.GeneratedZpl))
        {
            SyncSelectedElementZplHighlight();
        }
    }

    private void SyncSelectedElementZplHighlight()
    {
        if (!ZplPanel.IsExpanded || ViewModel?.SelectedElement is not { } selected)
        {
            return;
        }

        if (!ViewModel.GeneratedZplSpans.TryGetValue(selected.Id, out LabelForge.Core.Zpl.ZplLineRange span))
        {
            return;
        }

        string text = ZplText.Text ?? string.Empty;
        if (text.Length == 0)
        {
            return;
        }

        int start = Math.Clamp(span.StartOffset, 0, text.Length);
        int end = Math.Clamp(span.EndOffset, start, text.Length);
        ZplText.SelectionStart = start;
        ZplText.SelectionEnd = end;
        ZplText.CaretIndex = start;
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
                    vm.OpenRecentCommand.Execute(path);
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
            Title = "Add image",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp"] },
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
                vm.StatusText = $"Could not read {Path.GetFileName(path)} as an image";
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
                vm.StatusText = $"Could not read the image: {ex.Message}";
            }
        }
    }

    /// <summary>Opens a ZPL label as a document. Read through ZplTextFile so a legacy
    /// CP1252 file keeps its accents instead of collecting replacement characters.</summary>
    private async void OnImportZpl(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDiscardAsync() || await PickZplFile("Import a ZPL label") is not { } picked)
        {
            return;
        }

        (DesignerViewModel vm, string path) = picked;
        try
        {
            ZplTextRead read = await ZplTextFile.ReadFileAsync(path);
            vm.ImportZplDocument(read.Text, Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            vm.StatusText = $"Could not read the file: {ex.Message}";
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
            vm.RecoverDocumentCommand.Execute(null);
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

    /// <summary>Content fields become ready to type after placement; shapes stay on the canvas.</summary>
    private void FocusPlacedContent()
    {
        if (HasEditableContent(ViewModel?.SelectedElement))
        {
            FocusSelectedField();
        }
    }

    private static bool HasEditableContent(Element? element) => element is
        TextElement or BarcodeElement or QrCodeElement or DataMatrixElement or Pdf417Element;

    private void OnEditSelectedField(object? sender, RoutedEventArgs e) => FocusSelectedField();

    private void OnPreviousQuickField(object? sender, RoutedEventArgs e) => NavigateQuickField(-1);

    private void OnNextQuickField(object? sender, RoutedEventArgs e) => NavigateQuickField(1);

    private void OnQuickContentKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers is not (KeyModifiers.Control or
            (KeyModifiers.Control | KeyModifiers.Shift)))
        {
            return;
        }

        NavigateQuickField(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
        e.Handled = true;
    }

    private void NavigateQuickField(int direction)
    {
        if (ViewModel?.SelectAdjacentQuickField(direction) is not { } row)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(ViewModel?.SelectedElement, row.Element) ||
                InspectorTabs.SelectedIndex != 1 || !QuickContentEditor.IsEffectivelyVisible)
            {
                return;
            }

            ElementsList.ScrollIntoView(row);
            if (QuickContentEditor.GetVisualDescendants().OfType<AutoCompleteBox>().FirstOrDefault() is { } box)
            {
                box.Focus();
                box.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.SelectAll();
            }
        }, DispatcherPriority.Background);
    }

    /// <summary>Reveals Properties and selects the selected field's content or name.</summary>
    private void FocusSelectedField()
    {
        if (ViewModel is not { IsSingleSelection: true, SelectedElement: { } selected })
        {
            return;
        }

        bool hasContent = HasEditableContent(selected);
        RevealInspector();
        InspectorTabs.SelectedIndex = 0;
        if (hasContent)
        {
            ContentSection.IsExpanded = true;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(ViewModel?.SelectedElement, selected) ||
                !InspectorPanel.IsEffectivelyVisible)
            {
                return;
            }

            if (hasContent)
            {
                if (PropertiesContent.GetVisualDescendants().OfType<AutoCompleteBox>().FirstOrDefault() is not { } box)
                {
                    return;
                }

                box.BringIntoView();
                box.Focus();
                box.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.SelectAll();
            }
            else
            {
                ElementNameInput.BringIntoView();
                ElementNameInput.Focus();
                ElementNameInput.SelectAll();
            }
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// Turns a data box into a marker-completing one.
    ///
    /// The default AutoCompleteBox behaviour replaces the whole box with the chosen
    /// item, which is wrong here: real fields read "MA,##CODIGO_BARRAS##" or "Lote
    /// ##LOTE## / ##SERIE##", and completing one marker must not delete the rest of the
    /// field. So both halves are marker-aware. The filter only offers anything while the
    /// caret is inside an unterminated marker, and the selector splices the chosen field
    /// into that marker and leaves everything around it alone.
    /// </summary>
    private void OnFieldBoxAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is not AutoCompleteBox box)
        {
            return;
        }

        // A hidden editor can receive property changes before it is attached. Set the
        // predicates before enabling Custom, or that notification can throw.
        box.ItemFilter = (search, item) =>
        {
            string? fragment = OpenFragment(search);
            return fragment is not null && item is string marker &&
                   marker.Contains(fragment, StringComparison.OrdinalIgnoreCase);
        };
        box.TextFilter = (search, item) =>
        {
            string? fragment = OpenFragment(search);
            return fragment is not null && item is not null &&
                   item.Contains(fragment, StringComparison.OrdinalIgnoreCase);
        };
        box.FilterMode = AutoCompleteFilterMode.Custom;

        box.ItemSelector = (search, item) =>
        {
            string marker = item as string ?? string.Empty;
            if (search is null || OpenFragment(search) is null)
            {
                return marker;
            }

            // Everything before the marker being typed is kept verbatim.
            int start = search.LastIndexOf(Open, StringComparison.Ordinal);
            return search[..start] + marker;
        };
    }

    /// <summary>The part of a field's text that is being typed as a marker: what follows
    /// the last opening delimiter, when that delimiter has not been closed again. Null
    /// when the caret is not inside a marker, which is how completion stays out of the
    /// way while ordinary text is typed.</summary>
    private string? OpenFragment(string? text)
    {
        if (text is null)
        {
            return null;
        }

        int start = text.LastIndexOf(Open, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        string tail = text[(start + Open.Length)..];
        return tail.Contains(Close, StringComparison.Ordinal) ? null : tail;
    }

    private string Open => ViewModel?.Document.Markers.Open ?? "##";

    private string Close => ViewModel?.Document.Markers.Close ?? "##";

    /// <summary>Imports a field list, or a script whose public methods can be called
    /// from a marker. One entry point for both, because which one a file is can be seen
    /// rather than asked. Deliberately not restricted by extension either: the sample
    /// exports were tab separated despite being named .csv, and the reader does not
    /// care.</summary>
    private async void OnImportFieldCatalog(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || ViewModel is not { } vm)
        {
            return;
        }

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import a field list or a script",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Field lists and scripts")
                {
                    Patterns = ["*.csv", "*.tsv", "*.txt", "*.cs"],
                },
                new FilePickerFileType("All files") { Patterns = ["*"] },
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
            vm.StatusText = $"Could not read the file: {ex.Message}";
        }
    }

    /// <summary>Pulls the logos and stamps out of an existing label. The file is read
    /// through ZplTextFile, not a plain reader, so a legacy CP1252 label does not lose
    /// its accents on the way in even though only the graphics are used here.</summary>
    private async void OnImportGraphics(object? sender, RoutedEventArgs e)
    {
        if (await PickZplFile("Import graphics from a ZPL file") is not { } picked)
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
            vm.StatusText = $"Could not read the file: {ex.Message}";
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
                new FilePickerFileType("ZPL files") { Patterns = ["*.zpl", "*.ZPL", "*.prn", "*.txt"] },
                new FilePickerFileType("All files") { Patterns = ["*"] },
            ],
        });

        return files.FirstOrDefault()?.TryGetLocalPath() is { } path ? (vm, path) : null;
    }

    private void OnThemeSystem(object? sender, RoutedEventArgs e) => SetTheme(Avalonia.Styling.ThemeVariant.Default);

    private void OnThemeLight(object? sender, RoutedEventArgs e) => SetTheme(Avalonia.Styling.ThemeVariant.Light);

    private void OnThemeDark(object? sender, RoutedEventArgs e) => SetTheme(Avalonia.Styling.ThemeVariant.Dark);

    private static void SetTheme(Avalonia.Styling.ThemeVariant variant)
    {
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = variant;
        }
    }

    private static FilePickerFileType LflType { get; } =
        new("LabelForge label") { Patterns = ["*.lfl"] };

    /// <summary>
    /// Asks what to do with unsaved changes before the label is replaced or the window
    /// closes. Every way of losing the label comes through here: New, Open, Open Recent,
    /// New from Sample, Import ZPL, another label of an imported file, and closing.
    /// </summary>
    /// <returns>True when the caller may go ahead: nothing was unsaved, the label was
    /// saved, or the user chose not to save. False on Cancel, and when saving did not
    /// happen (the Save As picker was dismissed or the write failed), because going
    /// ahead then would lose exactly what the user asked to keep.</returns>
    /// <param name="owner">The window to ask in front of. Given by the shell when it
    /// closes, since this pane is out of the visual tree while another tab is showing.</param>
    public async Task<bool> ConfirmDiscardAsync(Window? owner = null)
    {
        if (ViewModel is not { } vm || !vm.HasUnsavedChanges)
        {
            return true;
        }

        owner ??= TopLevel.GetTopLevel(this) as Window;
        if (owner is null)
        {
            return false;
        }

        UnsavedChangesChoice choice = await new UnsavedChangesWindow(vm.DocumentName)
            .ShowDialog<UnsavedChangesChoice>(owner);
        switch (choice)
        {
            case UnsavedChangesChoice.Save:
                return await SaveAsync(owner);
            case UnsavedChangesChoice.DontSave:
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Shows the start screen and does what it was asked. Every choice that replaces the
    /// label goes through <see cref="ConfirmDiscardAsync"/> like the menu does; closing the
    /// screen changes nothing.
    /// </summary>
    /// <param name="owner">The window to show it over; the shell passes its own at launch.</param>
    public async Task ShowStartScreenAsync(Window? owner = null)
    {
        owner ??= TopLevel.GetTopLevel(this) as Window;
        if (owner is null || ViewModel is not { } vm)
        {
            return;
        }

        var start = new StartWindow
        {
            DataContext = new StartScreenViewModel(vm),
            Width = Math.Max(320, Math.Min(900, owner.ClientSize.Width - 40)),
            Height = Math.Max(300, Math.Min(600, owner.ClientSize.Height - 40)),
        };
        if (await start.ShowDialog<StartChoice?>(owner) is not { } choice)
        {
            return;
        }

        switch (choice.Kind)
        {
            case StartChoiceKind.Blank:
                if (await ConfirmDiscardAsync(owner))
                {
                    vm.NewDocumentCommand.Execute(null);
                }

                break;
            case StartChoiceKind.Open:
                OnOpenFile(this, new RoutedEventArgs());
                break;
            case StartChoiceKind.Recent when choice.Path is { } path:
                if (await ConfirmDiscardAsync(owner))
                {
                    vm.OpenRecentCommand.Execute(path);
                }

                break;
            case StartChoiceKind.Starter when choice.Starter is { } starter:
                if (await ConfirmDiscardAsync(owner))
                {
                    vm.LoadStarter(starter);
                }

                break;
        }
    }

    private async void OnShowStartScreen(object? sender, RoutedEventArgs e) => await ShowStartScreenAsync();

    private async void OnShowAbout(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window owner && ViewModel is { } vm)
        {
            await new AboutWindow(vm.Updates.CurrentVersion).ShowDialog(owner);
        }
    }

    public string BuildDiagnosticInfo()
    {
        TopLevel? top = TopLevel.GetTopLevel(this);
        DesignerViewModel? vm = ViewModel;
        return DiagnosticInfo.Format(
            appVersion: vm?.Updates.CurrentVersion ?? AppVersion.Display,
            osDescription: System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            frameworkDescription: System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            processArchitecture: System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            renderScaling: top?.RenderScaling,
            printerProfile: vm?.SelectedPrinter?.ToString(),
            logsDirectory: vm?.CrashLogs.DirectoryPath ?? CrashLogStore.Default.DirectoryPath);
    }

    private async void OnCopyDiagnosticInfo(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            vm.StatusText = "Clipboard is unavailable.";
            return;
        }

        try
        {
            await clipboard.SetTextAsync(BuildDiagnosticInfo());
            vm.StatusText = "Diagnostic info copied to clipboard.";
        }
        catch (Exception ex)
        {
            vm.StatusText = $"Could not copy diagnostic info: {ex.Message}";
        }
    }

    private async void OnOpenLogsFolder(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        try
        {
            string dir = vm.CrashLogs.EnsureDirectory();
            if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
            {
                await launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(dir));
            }
        }
        catch (Exception ex)
        {
            vm.StatusText = $"Could not open logs folder: {ex.Message}";
        }
    }

    private async void OnCheckForUpdates(object? sender, RoutedEventArgs e) => await CheckForUpdatesAsync();

    /// <summary>
    /// Help &gt; Check for Updates. Only an installed copy can update itself, so a build
    /// folder says so without touching the network. An update asks before it restarts,
    /// and goes through the unsaved-changes question first, because applying it ends the
    /// process.
    /// </summary>
    public async Task CheckForUpdatesAsync(Window? owner = null)
    {
        owner ??= TopLevel.GetTopLevel(this) as Window;
        if (owner is null || ViewModel is not { } vm)
        {
            return;
        }

        // One at a time: the window stays usable during a download, and a second check
        // would start a second download of the same release.
        if (_checkingForUpdates)
        {
            return;
        }

        _checkingForUpdates = true;
        try
        {
            await CheckForUpdatesCoreAsync(owner, vm);
        }
        finally
        {
            _checkingForUpdates = false;
        }
    }

    private bool _checkingForUpdates;

    private async Task CheckForUpdatesCoreAsync(Window owner, DesignerViewModel vm)
    {
        IAppUpdates updates = vm.Updates;
        if (!updates.IsInstalled)
        {
            await Tell(owner, "Updates come with the installed app",
                "This copy runs from a build or portable folder, so there is nothing to update in place. "
                + "Install LabelForge with its Setup to get updates.");
            return;
        }

        AppUpdate? update;
        vm.StatusText = "Checking for updates...";
        try
        {
            update = await updates.CheckAsync();
        }
        catch (Exception ex)
        {
            vm.StatusText = string.Empty;
            await Tell(owner, "Could not check for updates", ex.Message);
            return;
        }

        vm.StatusText = string.Empty;
        if (update is null)
        {
            await Tell(owner, "LabelForge is up to date", $"Version {updates.CurrentVersion} is the latest release.");
            return;
        }

        bool install = await new MessageWindow(
                $"LabelForge {update.Version} is available",
                $"You have version {updates.CurrentVersion}. Download it and restart LabelForge now?",
                "Update and restart", "Later")
            .ShowDialog<bool>(owner);
        if (!install || !await ConfirmDiscardAsync(owner))
        {
            return;
        }

        // What the question above was answered about. The download takes a while and the
        // label stays editable, so anything typed meanwhile is asked about again.
        string answered = LabelForge.Core.Io.LabelDocumentJson.Serialize(vm.Document);

        try
        {
            await updates.DownloadAsync(update, percent => Dispatcher.UIThread.Post(
                () => vm.StatusText = $"Downloading the update... {percent}%"));
        }
        catch (Exception ex)
        {
            vm.StatusText = string.Empty;
            await Tell(owner, "Could not download the update", ex.Message);
            return;
        }

        if (LabelForge.Core.Io.LabelDocumentJson.Serialize(vm.Document) != answered &&
            !await ConfirmDiscardAsync(owner))
        {
            vm.StatusText = "Restart cancelled to keep your changes. Check for Updates again when you are ready.";
            return;
        }

        // The restart ends the process without the window closing, so the session is ended
        // here: the question above was answered, and a snapshot left behind would greet the
        // updated app with an offer to recover work nobody lost.
        vm.AcceptDiscard();
        vm.ShutDown();
        try
        {
            updates.ApplyAndRestart(update);
        }
        catch (Exception ex)
        {
            // The session is already ended, so the crash snapshot is off from here on.
            await Tell(owner, "Could not restart into the update",
                ex.Message + " The label is still open; save it before closing LabelForge.");
        }
    }

    private static Task Tell(Window owner, string heading, string body) =>
        new MessageWindow(heading, body, "OK").ShowDialog(owner);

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
            Title = "Open label",
            AllowMultiple = false,
            FileTypeFilter = [LflType],
        });

        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
        {
            vm.OpenLabelFile(path);
        }
    }

    private async void OnSaveFile(object? sender, RoutedEventArgs e) => await SaveAsync();

    private async void OnSaveFileAs(object? sender, RoutedEventArgs e) => await SaveAsAsync();

    /// <summary>Saves to the open file, or asks where when the label has never had one.</summary>
    /// <returns>True when the label was written.</returns>
    public async Task<bool> SaveAsync(TopLevel? owner = null)
    {
        if (ViewModel is not { } vm)
        {
            return false;
        }

        return vm.CurrentFilePath is { } path
            ? await vm.SaveToAsync(path)
            : await SaveAsAsync(owner);
    }

    /// <returns>True when a file was picked and written; false when the picker was
    /// dismissed or the write failed.</returns>
    private async Task<bool> SaveAsAsync(TopLevel? owner = null)
    {
        if ((owner ?? TopLevel.GetTopLevel(this)) is not { } top || ViewModel is not { } vm)
        {
            return false;
        }

        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save label",
            DefaultExtension = "lfl",
            SuggestedFileName = "label.lfl",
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

        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export ZPL",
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
                await LabelForge.Core.Io.ZplTextFile.WriteFileAsync(path, vm.GeneratedZpl);
                vm.StatusText = $"Exported {Path.GetFileName(path)}";
            }
            catch (Exception ex)
            {
                vm.StatusText = $"Could not export: {ex.Message}";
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

        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export the print job",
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
            LabelForge.Core.Zpl.PrintJobResult job = vm.BuildPrintJob();
            await LabelForge.Core.Io.ZplTextFile.WriteFileAsync(path, job.Zpl);

            // A run that fell back from a printer-side feature says so here as well as at
            // print time, since this file is the thing someone will read later.
            string warnings = job.Warnings.Count > 0
                ? " " + string.Join(" ", job.Warnings)
                : string.Empty;
            vm.StatusText =
                $"Exported {Path.GetFileName(path)}: {vm.DescribeJob(job)}.{warnings}";
        }
        catch (Exception ex)
        {
            vm.StatusText = $"Could not export the print job: {ex.Message}";
        }
    }

    private async void OnExportPdf(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || ViewModel is not { } vm)
        {
            return;
        }

        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export PDF",
            DefaultExtension = "pdf",
            SuggestedFileName = "label.pdf",
            FileTypeChoices = [new FilePickerFileType("PDF document") { Patterns = ["*.pdf"] }],
        });

        if (file?.TryGetLocalPath() is { } path)
        {
            try
            {
                byte[] pdf = await vm.RenderPdfAsync();
                await File.WriteAllBytesAsync(path, pdf);
                vm.StatusText = $"Exported {Path.GetFileName(path)}";
            }
            catch (Exception ex)
            {
                vm.StatusText = $"Could not export: {ex.Message}";
            }
        }
    }

    private async void OnExportPng(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || ViewModel is not { } vm)
        {
            return;
        }

        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export PNG",
            DefaultExtension = "png",
            SuggestedFileName = "label.png",
            FileTypeChoices = [new FilePickerFileType("PNG image") { Patterns = ["*.png"] }],
        });

        if (file?.TryGetLocalPath() is { } path)
        {
            try
            {
                byte[] png = await vm.RenderPngAsync();
                await File.WriteAllBytesAsync(path, png);
                vm.StatusText = $"Exported {Path.GetFileName(path)}";
            }
            catch (Exception ex)
            {
                vm.StatusText = $"Could not export: {ex.Message}";
            }
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null)
        {
            _topLevel.KeyDown += OnTopLevelKeyDown;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel is not null)
        {
            _topLevel.KeyDown -= OnTopLevelKeyDown;
            _topLevel = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void OnTopLevelKeyDown(object? sender, KeyEventArgs e)
    {
        // The handler sits on the window; ignore shortcuts while another tab is
        // active. Text boxes handle their own Ctrl+Z and mark the event handled
        // before it bubbles up here.
        if (!IsEffectivelyVisible || ViewModel is not { } vm)
        {
            return;
        }

        if (e.Key == Key.Escape && vm.IsPlacing)
        {
            if (!Canvas.CancelPendingDraw())
            {
                vm.CancelInsert();
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F2 && e.KeyModifiers == KeyModifiers.None && vm.IsSingleSelection)
        {
            FocusSelectedField();
            e.Handled = true;
            return;
        }

        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            return;
        }

        switch (e.KeySymbol)
        {
            case "=" or "+":
                Canvas.ZoomBy(1.25);
                e.Handled = true;
                return;

            case "-" or "_":
                Canvas.ZoomBy(1 / 1.25);
                e.Handled = true;
                return;
        }

        // The brackets are the convention for stepping through the stacking order, and they
        // are the one binding that cannot be written down as a key: Windows names these keys
        // after a US keyboard, and on the ABNT2 layout this app is written for the key it
        // calls OEM_6 types "[" while on a US layout the same name types "]". Binding the key
        // would swap the two commands depending on whose keyboard it is.
        //
        // Matching the character instead was the first answer and it is wrong on Windows,
        // where a bracket held with Ctrl arrives as a control character and KeySymbol is
        // never a bracket at all: measured, and confirmed by the keys doing nothing. So on
        // Windows the layout is asked which key carries the bracket, per keydown because a
        // layout switch needs no restart, and that is what e.Key is compared against.
        // Everywhere else the character does arrive and the character is matched. Where
        // neither answers, Ctrl+Shift+Up and Down are bound beside them.
        if (BracketPressed(e, '[', "{"))
        {
            if (vm.SendBackwardCommand.CanExecute(null))
            {
                vm.SendBackwardCommand.Execute(null);
            }

            e.Handled = true;
            return;
        }

        if (BracketPressed(e, ']', "}"))
        {
            if (vm.BringForwardCommand.CanExecute(null))
            {
                vm.BringForwardCommand.Execute(null);
            }

            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            // The zoom keys' fallback, for the same case the brackets have Ctrl+Shift+Up and
            // Down for. Unlike the brackets these two ARE safe to bind by key: minus and
            // equals sit on the same keys under both the US layout Windows names them after
            // and the ABNT2 one this app is written for, so the name and the character agree.
            // Never reached while the character comes through, and the only thing standing
            // between the shortcuts window and a key that does nothing when it does not.
            case Key.OemPlus or Key.Add:
                Canvas.ZoomBy(1.25);
                e.Handled = true;
                break;

            case Key.OemMinus or Key.Subtract:
                Canvas.ZoomBy(1 / 1.25);
                e.Handled = true;
                break;

            case Key.Up when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                if (vm.BringForwardCommand.CanExecute(null))
                {
                    vm.BringForwardCommand.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.Down when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                if (vm.SendBackwardCommand.CanExecute(null))
                {
                    vm.SendBackwardCommand.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.N:
                OnNewFile(sender, new RoutedEventArgs());
                e.Handled = true;
                break;

            case Key.O:
                OnOpenFile(sender, new RoutedEventArgs());
                e.Handled = true;
                break;

            case Key.S:
                OnSaveFile(sender, new RoutedEventArgs());
                e.Handled = true;
                break;

            case Key.C:
                if (vm.CopyCommand.CanExecute(null))
                {
                    vm.CopyCommand.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.X:
                if (vm.CutCommand.CanExecute(null))
                {
                    vm.CutCommand.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.V when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                if (vm.PasteInPlaceCommand.CanExecute(null))
                {
                    vm.PasteInPlaceCommand.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.V:
                if (vm.PasteCommand.CanExecute(null))
                {
                    vm.PasteCommand.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.D:
                if (vm.DuplicateCommand.CanExecute(null))
                {
                    vm.DuplicateCommand.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.A:
                if (vm.SelectAllCommand.CanExecute(null))
                {
                    vm.SelectAllCommand.Execute(null);
                }

                e.Handled = true;
                break;

            // Ctrl + R is the ruler toggle in most tools, which is why the plan left this
            // key open. Here the rulers are permanent and have no command at all, so the key
            // is free and it is the one R suggests.
            case Key.G when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                if (vm.UngroupSelectionCommand.CanExecute(null))
                {
                    vm.UngroupSelectionCommand.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.G:
                if (vm.GroupSelectionCommand.CanExecute(null))
                {
                    vm.GroupSelectionCommand.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.R:
                if (vm.Rotate90Command.CanExecute(null))
                {
                    vm.Rotate90Command.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.D0 or Key.NumPad0 when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                Canvas.ZoomToSelection();
                e.Handled = true;
                break;

            case Key.D0 or Key.NumPad0:
                Canvas.ResetView();
                e.Handled = true;
                break;

            case Key.D1 or Key.NumPad1:
                Canvas.SetZoom(1);
                e.Handled = true;
                break;

            case Key.Z when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
            case Key.Y:
                if (vm.RedoCommand.CanExecute(null))
                {
                    vm.RedoCommand.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.Z:
                if (vm.UndoCommand.CanExecute(null))
                {
                    vm.UndoCommand.Execute(null);
                }

                e.Handled = true;
                break;
        }
    }

    /// <summary>
    /// Whether this keydown is the bracket key, asked the way the platform can answer it.
    /// On Windows the character is gone by the time the event arrives, so the layout is
    /// asked which key carries <paramref name="character"/> and that key is compared;
    /// elsewhere the character is there and it is compared, shifted form included.
    /// </summary>
    private static bool BracketPressed(KeyEventArgs e, char character, string shifted) =>
        OperatingSystem.IsWindows()
            ? KeyboardLayout.KeyThatTypes(character) is { } key && e.Key == key
            : e.KeySymbol == character.ToString() || e.KeySymbol == shifted;
}
