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

        AttachedToVisualTree += (_, _) => Localizer.Instance.LanguageChanged += OnUiLanguageChanged;
        DetachedFromVisualTree += (_, _) => Localizer.Instance.LanguageChanged -= OnUiLanguageChanged;
    }

    private void OnUiLanguageChanged(string _)
    {
        Dispatcher.UIThread.Post(() =>
        {
            foreach (Visual child in InspectorTabs.GetVisualDescendants())
            {
                if (child is Avalonia.Layout.Layoutable layoutable)
                {
                    layoutable.InvalidateMeasure();
                    layoutable.InvalidateArrange();
                }
            }

            InspectorTabs.InvalidateMeasure();
            InspectorTabs.UpdateLayout();
        }, DispatcherPriority.Render);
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
        var edit = new MenuItem { Header = Localizer.T("Context.Edit"), IsEnabled = vm.IsSingleSelection };
        edit.Click += OnEditSelectedField;
        menu.Items.Add(edit);
        menu.Items.Add(new Separator());
        Add(menu, Localizer.T("Context.Cut"), vm.CutCommand);
        Add(menu, Localizer.T("Context.Copy"), vm.CopyCommand);
        Add(menu, Localizer.T("Context.Duplicate"), vm.DuplicateCommand);
        Add(menu, Localizer.T("Context.Delete"), vm.DeleteSelectedCommand);
        menu.Items.Add(new Separator());
        Add(menu, Localizer.T("Context.Group"), vm.GroupSelectionCommand);
        Add(menu, Localizer.T("Context.Ungroup"), vm.UngroupSelectionCommand);
        Add(menu, Localizer.T("Context.Rotate90"), vm.Rotate90Command);
        Add(menu, Localizer.T("Context.BringToFront"), vm.BringToFrontCommand);
        Add(menu, Localizer.T("Context.BringForward"), vm.BringForwardCommand);
        Add(menu, Localizer.T("Context.SendBackward"), vm.SendBackwardCommand);
        Add(menu, Localizer.T("Context.SendToBack"), vm.SendToBackCommand);
        menu.Items.Add(new Separator());

        // The two switches that are otherwise a trip to the properties panel, and the two
        // most likely to be wanted for several elements one after another.
        var frame = new MenuItem { Header = Localizer.T("Context.ZoomToSelection") };
        frame.Click += (_, _) => Canvas.ZoomToSelection();
        menu.Items.Add(frame);
        menu.Items.Add(new Separator());

        var locked = new MenuItem { Header = Localizer.T("Context.LockPosition"), Icon = Check(element.IsLocked) };
        locked.Click += (_, _) =>
        {
            element.IsLocked = !element.IsLocked;
            vm.NotifyDocumentEdited();
        };
        menu.Items.Add(locked);

        var suppressed = new MenuItem { Header = Localizer.T("Context.DoNotPrint"), Icon = Check(element.DoNotPrint) };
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
            var align = new MenuItem { Header = Localizer.T("Context.Align") };
            Add(align, Localizer.T("Context.AlignLeft"), vm.AlignLeftCommand);
            Add(align, Localizer.T("Context.AlignCenter"), vm.AlignCenterHorizontalCommand);
            Add(align, Localizer.T("Context.AlignRight"), vm.AlignRightCommand);
            align.Items.Add(new Separator());
            Add(align, Localizer.T("Context.AlignTop"), vm.AlignTopCommand);
            Add(align, Localizer.T("Context.AlignMiddle"), vm.AlignMiddleCommand);
            Add(align, Localizer.T("Context.AlignBottom"), vm.AlignBottomCommand);
            align.Items.Add(new Separator());
            Add(align, Localizer.T("Context.DistributeH"), vm.DistributeHorizontalCommand);
            Add(align, Localizer.T("Context.DistributeV"), vm.DistributeVerticalCommand);
            menu.Items.Add(align);
        }

        return menu;
    }

    private MenuFlyout EmptyCanvasMenu(DesignerViewModel vm, int x, int y)
    {
        var menu = new MenuFlyout();

        var pasteHere = new MenuItem
        {
            Header = Localizer.T("Context.PasteHere"),
            IsEnabled = vm.CanPaste,
        };
        pasteHere.Click += async (_, _) => await vm.PasteAt(x, y);
        menu.Items.Add(pasteHere);
        Add(menu, Localizer.T("Context.Paste"), vm.PasteCommand);
        Add(menu, Localizer.T("Context.PasteInPlace"), vm.PasteInPlaceCommand);
        Add(menu, Localizer.T("Context.SelectAll"), vm.SelectAllCommand);
        menu.Items.Add(new Separator());

        // Insert places where the click landed. Arming a tool and asking for a second
        // click would be asking twice for something already said.
        var insert = new MenuItem { Header = Localizer.T("Context.InsertHere") };
        InsertItem(insert, Localizer.T("Elem.Text"), vm, vm.AddTextCommand, x, y);
        InsertItem(insert, Localizer.T("Elem.Box"), vm, vm.AddBoxCommand, x, y);
        InsertItem(insert, Localizer.T("Elem.Line"), vm, vm.AddLineCommand, x, y);
        InsertItem(insert, Localizer.T("Elem.Ellipse"), vm, vm.AddEllipseCommand, x, y);
        InsertItem(insert, Localizer.T("Elem.Diagonal"), vm, vm.AddDiagonalCommand, x, y);
        InsertItem(insert, Localizer.T("Elem.Barcode"), vm, vm.AddBarcodeCommand, x, y);
        InsertItem(insert, Localizer.T("Elem.QrCode"), vm, vm.AddQrCommand, x, y);
        InsertItem(insert, Localizer.T("Elem.DataMatrix"), vm, vm.AddDataMatrixCommand, x, y);
        InsertItem(insert, Localizer.T("Elem.Pdf417"), vm, vm.AddPdf417Command, x, y);
        menu.Items.Add(insert);

        menu.Items.Add(new Separator());
        var frame = new MenuItem { Header = Localizer.T("Context.ZoomToSelection") };
        frame.Click += (_, _) => Canvas.ZoomToSelection();
        menu.Items.Add(frame);

        var fit = new MenuItem { Header = Localizer.T("Context.FitToWindow") };
        fit.Click += (_, _) => Canvas.ResetView();
        menu.Items.Add(fit);

        var actual = new MenuItem { Header = Localizer.T("Context.Zoom100") };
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
                    ? Localizer.T("Common.Off")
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
            Title = Localizer.T("Picker.LoadCsv"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Localizer.T("Picker.CsvFiles")) { Patterns = ["*.csv", "*.txt"] },
                FilePickerFileTypes.All,
            ],
        });

        string? path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path))
        {
            vm.LoadCsvFile(path);
        }
    }

    private async void OnExportTemplateCsvClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        string csv = LabelForge.Core.Templating.CsvBatchEngine.BuildTemplateCsv(vm.Document);
        if (string.IsNullOrEmpty(csv))
        {
            vm.StatusText = Localizer.T("Status.NoTemplateVars");
            return;
        }

        string baseName = string.IsNullOrWhiteSpace(vm.DocumentName)
            ? "label-data"
            : System.IO.Path.GetFileNameWithoutExtension(vm.DocumentName) + "-data";

        IStorageFile? file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localizer.T("Picker.ExportTemplateCsv"),
            SuggestedFileName = baseName + ".csv",
            DefaultExtension = "csv",
            FileTypeChoices =
            [
                new FilePickerFileType(Localizer.T("Picker.CsvFiles")) { Patterns = ["*.csv"] },
                FilePickerFileTypes.All,
            ],
        });

        if (file is null)
        {
            return;
        }

        try
        {
            byte[] bytes = LabelForge.Core.Templating.CsvBatchEngine.EncodeTemplateCsvUtf8Bom(csv);
            await using System.IO.Stream stream = await file.OpenWriteAsync();
            await stream.WriteAsync(bytes);
            await stream.FlushAsync();
            vm.StatusText = Localizer.F("Status.ExportedTemplateCsv", file.Name);
        }
        catch (Exception ex)
        {
            vm.StatusText = Localizer.F("Status.CouldNotExportCsv", ex.Message);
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
                vm.OutlineFindStatus != Localizer.T("Outline.NoMatches"))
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
}
