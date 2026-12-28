using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Xml;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;
using LabelForge.App.Localization;
using LabelForge.App.ViewModels;
using LabelForge.Core.Zpl;

namespace LabelForge.App.Views;

public partial class ViewerView : UserControl
{
    private const double MinZoom = 0.05;
    private const double MaxZoom = 20.0;

    private double _zoom = 1.0;
    private bool _fitMode = true;
    private bool _updatingEditorText;
    private TopLevel? _topLevel;
    private ViewerViewModel? _wiredViewModel;
    private string _annotatedText = string.Empty;
    private IReadOnlyList<ZplAnnotation> _annotations = [];
    private int _lastHoverOffset = -1;
    private CompletionWindow? _completionWindow;

    public ViewerView()
    {
        InitializeComponent();
        LoadZplHighlighting();
        ActualThemeVariantChanged += (_, _) => LoadZplHighlighting();

        ZplEditor.TextChanged += OnEditorTextChanged;
        ZplEditor.TextArea.TextEntered += OnEditorTextEntered;
        ZplEditor.TextArea.TextEntering += OnEditorTextEntering;
        ZplEditor.TextArea.KeyDown += OnEditorAreaKeyDown;
        ZplEditor.PointerMoved += OnEditorPointerMoved;
        ZplEditor.PointerExited += (_, _) =>
        {
            _lastHoverOffset = -1;
            ToolTip.SetTip(ZplEditor, null);
        };
        DataContextChanged += OnDataContextChanged;
        PreviewScroll.SizeChanged += (_, _) => ScheduleFit();
        PreviewScroll.EffectiveViewportChanged += (_, _) =>
        {
            if (_fitMode)
            {
                FitToWindow();
            }
        };
    }

    private ViewerViewModel? ViewModel => DataContext as ViewerViewModel;

    private void OnPrintFlyoutOpened(object? sender, EventArgs e) => ViewModel?.RefreshPrintSummary();

    private void OnPrintFlyoutClosed(object? sender, EventArgs e) => ViewModel?.InvalidatePrintReview();

    private Bitmap? CurrentImage => ViewModel?.PreviewImage;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null)
        {
            _topLevel.KeyDown += OnKeyDown;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel is not null)
        {
            _topLevel.KeyDown -= OnKeyDown;
            _topLevel = null;
        }

        _completionWindow?.Close();
        _completionWindow = null;

        base.OnDetachedFromVisualTree(e);
    }

    private void OnEditorTextEntered(object? sender, TextInputEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text) || _completionWindow is not null)
        {
            return;
        }

        char ch = e.Text[^1];
        if (ch is '^' or '~' or '#' or '@')
        {
            TryShowCompletionWindow();
        }
    }

    private void OnEditorTextEntering(object? sender, TextInputEventArgs e)
    {
        if (_completionWindow is null || string.IsNullOrEmpty(e.Text))
        {
            return;
        }

        char ch = e.Text[0];
        if (ch is '\r' or '\n' or '\t')
        {
            _completionWindow.CompletionList.RequestInsertion(e);
        }
        else if (ch is ' ' or ',' or ';')
        {
            _completionWindow.Close();
        }
    }

    private void OnEditorAreaKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            TryShowCompletionWindow();
        }
    }

    private void TryShowCompletionWindow()
    {
        if (ZplEditor.Document is null || ZplEditor.IsReadOnly)
        {
            return;
        }

        string text = ZplEditor.Text ?? string.Empty;
        int caret = ZplEditor.TextArea.Caret.Offset;
        IReadOnlyList<FieldSuggestionItem> catalogFields = ViewModel?.GetFieldCompletions() ?? [];
        var catalogTuples = catalogFields.Count > 0
            ? catalogFields
                .Select(f => (f.InsertText, f.DisplayName, f.Detail, f.IsFunction))
                .ToArray()
            : null;

        ZplCompletionResult? result = ZplCommandCatalog.GetSuggestions(text, caret, catalogTuples);
        if (result is null || result.Items.Count == 0)
        {
            return;
        }

        _completionWindow?.Close();
        var window = new CompletionWindow(ZplEditor.TextArea)
        {
            StartOffset = result.ReplaceOffset,
            EndOffset = caret,
            MinWidth = 300,
            MaxWidth = 480,
        };

        foreach (ZplCompletionItem item in result.Items)
        {
            window.CompletionList.CompletionData.Add(new ZplEditorCompletionData(item));
        }

        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_completionWindow, window))
            {
                _completionWindow = null;
            }
        };

        _completionWindow = window;
        window.Show();
    }

    private sealed class ZplEditorCompletionData(ZplCompletionItem item) : ICompletionData
    {
        public IImage? Image => null;

        public string Text => item.InsertText;

        public object Content => string.IsNullOrEmpty(item.Detail)
            ? item.Label
            : $"{item.Label}  -  {item.Detail}";

        public object Description => string.IsNullOrEmpty(item.Detail)
            ? item.Category
            : $"[{item.Category}] {item.Detail}";

        public double Priority => 0;

        public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs) =>
            textArea.Document.Replace(completionSegment, item.InsertText);
    }

    private void LoadZplHighlighting()
    {
        // Two xshd variants because highlighting colors are baked into the
        // definition; reloaded whenever the theme flips.
        bool dark = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        var uri = new Uri(dark
            ? "avares://LabelForge.App/Assets/Zpl.Dark.xshd"
            : "avares://LabelForge.App/Assets/Zpl.xshd");

        using var stream = AssetLoader.Open(uri);
        using var reader = XmlReader.Create(stream);
        ZplEditor.SyntaxHighlighting = HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_wiredViewModel is not null)
        {
            _wiredViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _wiredViewModel.JumpToSpanRequested -= JumpToSpan;
            _wiredViewModel = null;
        }

        if (ViewModel is { } vm)
        {
            _wiredViewModel = vm;
            // Reattaching an unchanged tab must preserve selection and undo history.
            if (ZplEditor.Text != vm.ZplText)
            {
                PushTextToEditor(vm.ZplText);
            }

            vm.PropertyChanged += OnViewModelPropertyChanged;
            vm.JumpToSpanRequested += JumpToSpan;
        }
    }

    private void OnEditorPointerMoved(object? sender, PointerEventArgs e)
    {
        string text = ZplEditor.Text ?? string.Empty;
        if (!string.Equals(text, _annotatedText, StringComparison.Ordinal))
        {
            _annotatedText = text;
            _annotations = ZplAnnotator.Annotate(text);
            _lastHoverOffset = -1;
        }

        var position = ZplEditor.GetPositionFromPoint(e.GetPosition(ZplEditor));
        if (position is null || ZplEditor.Document is null)
        {
            if (_lastHoverOffset != -1)
            {
                _lastHoverOffset = -1;
                ToolTip.SetTip(ZplEditor, null);
            }

            return;
        }

        int offset = ZplEditor.Document.GetOffset(position.Value.Location);
        ZplAnnotation? hit = ZplAnnotator.FindAtOffset(_annotations, offset);
        int hitKey = hit?.Span.Offset ?? -1;
        if (hitKey == _lastHoverOffset)
        {
            return;
        }

        _lastHoverOffset = hitKey;
        ToolTip.SetTip(ZplEditor, hit is null
            ? null
            : Localizer.F("Viewer.HoverCommand", hit.CommandText, hit.Span.Line, hit.Summary));
    }

    private void OnDiagnosticItemClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ViewerDiagnosticItem item } && ViewModel is { } vm)
        {
            vm.JumpToDiagnosticCommand.Execute(item);
            DiagnosticsButton.Flyout?.Hide();
        }
    }

    private void JumpToSpan(int line, int offset, int length)
    {
        if (ZplEditor.Document is null || ZplEditor.Document.LineCount == 0)
        {
            return;
        }

        int clampedLine = Math.Clamp(line, 1, ZplEditor.Document.LineCount);
        ZplEditor.TextArea.Caret.Line = clampedLine;
        ZplEditor.TextArea.Caret.Column = 1;
        if (length > 0 && offset >= 0 && offset + length <= ZplEditor.Document.TextLength)
        {
            ZplEditor.Select(offset, length);
        }

        ZplEditor.ScrollToLine(clampedLine);
        ZplEditor.Focus();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ViewerViewModel.HasLabelDiff):
            case nameof(ViewerViewModel.ShowLabelDiffOverlay):
                ScheduleFit();
                break;

            case nameof(ViewerViewModel.PreviewImage):
                if (_fitMode)
                {
                    FitToWindow();
                }
                else
                {
                    ApplyZoom();
                }

                break;

            case nameof(ViewerViewModel.ZplText):
                // The view model changed the text itself (e.g. opening a file).
                if (ViewModel is { } vm && vm.ZplText != ZplEditor.Text)
                {
                    PushTextToEditor(vm.ZplText);
                }

                break;
        }
    }

    private void PushTextToEditor(string text)
    {
        _updatingEditorText = true;
        ZplEditor.Text = text;
        _updatingEditorText = false;
    }

    private void OnEditorTextChanged(object? sender, EventArgs e)
    {
        if (!_updatingEditorText && ViewModel is { } vm)
        {
            vm.ZplText = ZplEditor.Text;
        }
    }

    private async void OnOpenFile(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null || ViewModel is not { } vm)
        {
            return;
        }

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Localizer.T("Picker.OpenZpl"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Localizer.T("Picker.ZplFiles")) { Patterns = ["*.zpl", "*.ZPL", "*.txt"] },
                new FilePickerFileType(Localizer.T("Picker.AllFiles")) { Patterns = ["*"] },
            ],
        });

        if (files.FirstOrDefault() is not { } file)
        {
            return;
        }

        if (file.TryGetLocalPath() is { } path)
        {
            if (await vm.CanReplaceAsync())
            {
                vm.OpenFile(path);
            }

            return;
        }

        try
        {
            byte[] bytes;
            await using (var stream = await file.OpenReadAsync())
            {
                using var buffer = new System.IO.MemoryStream();
                await stream.CopyToAsync(buffer);
                bytes = buffer.ToArray();
            }

            if (await vm.CanReplaceAsync())
            {
                vm.LoadZplRead(LabelForge.Core.Io.ZplTextFile.Read(bytes));
                vm.DocumentName = file.Name;
            }
        }
        catch (Exception ex)
        {
            vm.StatusText = Localizer.F("Status.CouldNotOpenFile", file.Name, ex.Message);
        }
    }

    private void OnFormatZpl(object? sender, RoutedEventArgs e)
    {
        if (ZplEditor.Document is null || ZplEditor.IsReadOnly || ViewModel is not { } vm)
        {
            return;
        }

        string current = ZplEditor.Text ?? string.Empty;
        string formatted = ZplFormatter.Format(current);
        if (string.Equals(current, formatted, StringComparison.Ordinal))
        {
            vm.StatusText = Localizer.T("Viewer.AlreadyFormatted");
            return;
        }

        // Replace through AvaloniaEdit.Document so Ctrl+Z reverts the format in one undo step.
        ZplEditor.Document.BeginUpdate();
        try
        {
            ZplEditor.Document.Replace(0, ZplEditor.Document.TextLength, formatted);
        }
        finally
        {
            ZplEditor.Document.EndUpdate();
        }

        vm.StatusText = Localizer.T("Viewer.Formatted");
    }

    private async void OnSaveFile(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            await SaveAsync(vm, TopLevel.GetTopLevel(this));
        }
    }

    internal static async Task<bool> ConfirmDiscardAsync(ViewerViewModel vm, Window owner)
    {
        if (!vm.IsDirty)
        {
            return true;
        }

        var prompt = new UnsavedChangesWindow(vm.DocumentName ?? Localizer.T("Common.Untitled"));
        return await prompt.ShowDialog<UnsavedChangesChoice>(owner) switch
        {
            UnsavedChangesChoice.Save => await SaveAsync(vm, owner),
            UnsavedChangesChoice.DontSave => true,
            _ => false,
        };
    }

    private async void OnSaveFileAs(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            await SaveAsync(vm, TopLevel.GetTopLevel(this), saveAs: true);
        }
    }

    private static async Task<bool> SaveAsync(ViewerViewModel vm, TopLevel? owner, bool saveAs = false)
    {
        if (owner is null)
        {
            return false;
        }

        string? path = saveAs ? null : vm.OpenedFilePath;
        bool copy = false;
        while (true)
        {
            if (path is null)
            {
                var file = await PickSaveFileAsync(vm, owner, copy);
                if (file is null) return false;
                path = file.TryGetLocalPath();
                if (path is null) return await vm.SaveStreamAsync(file.Name, file.OpenWriteAsync);
            }

            if (await vm.SaveFileAsync(path)) return true;
            if (vm.SaveConflict is not { } conflict || owner is not Window window) return false;

            var prompt = new UnsavedChangesWindow(System.IO.Path.GetFileName(path), conflict);
            var answer = await prompt.ShowDialog<UnsavedChangesChoice>(window);
            if (answer == UnsavedChangesChoice.DontSave && conflict.AllowReload)
            {
                // Stay in the editor to review the reloaded version, even during Close or Open.
                if (vm.OpenFile(path) is not null) vm.StatusText = string.Empty;
                return false;
            }

            if (answer != UnsavedChangesChoice.Save) return false;
            path = null;
            copy = true;
        }
    }

    private static Task<IStorageFile?> PickSaveFileAsync(ViewerViewModel vm, TopLevel top, bool copy)
    {
        string suggested = string.IsNullOrWhiteSpace(vm.DocumentName)
            ? "label.zpl"
            : System.IO.Path.ChangeExtension(vm.DocumentName, ".zpl");
        if (copy) suggested = System.IO.Path.GetFileNameWithoutExtension(suggested) + "-copy.zpl";

        return top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localizer.T("Picker.SaveZpl"),
            SuggestedFileName = suggested,
            DefaultExtension = "zpl",
            FileTypeChoices =
            [
                new FilePickerFileType(Localizer.T("Picker.ZplFiles")) { Patterns = ["*.zpl", "*.txt", "*.prn"] },
                FilePickerFileTypes.All,
            ],
        });
    }

    private async void OnLoadViewerCsv(object? sender, RoutedEventArgs e)
    {
        TopLevel? top = TopLevel.GetTopLevel(this);
        if (top is null || ViewModel is not { } vm)
        {
            return;
        }

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Localizer.T("Picker.LoadViewerCsv"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Localizer.T("Picker.CsvFiles")) { Patterns = ["*.csv", "*.txt"] },
                FilePickerFileTypes.All,
            ],
        });

        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
        {
            vm.LoadCsvFile(path);
        }
    }

    private async void OnExportViewerTemplateCsv(object? sender, RoutedEventArgs e)
    {
        TopLevel? top = TopLevel.GetTopLevel(this);
        if (top is null || ViewModel is not { } vm)
        {
            return;
        }

        DocumentSources sources = vm.Sources;
        string csv = vm.BuildTemplateCsv();
        if (string.IsNullOrEmpty(csv))
        {
            vm.StatusText = Localizer.T("Viewer.NoMarkers");
            return;
        }

        string baseName = string.IsNullOrWhiteSpace(vm.DocumentName)
            ? "label-data"
            : System.IO.Path.GetFileNameWithoutExtension(vm.DocumentName) + "-data";

        IStorageFile? file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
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
            await sources.IncludingInputsOf(vm.Sources).WriteExportAsync(file, bytes);
            vm.StatusText = Localizer.F("Status.ExportedTemplateCsv", file.Name);
        }
        catch (Exception ex)
        {
            vm.StatusText = Localizer.F("Status.CouldNotExportCsv", ex.Message);
        }
    }

    private async void OnExportViewerPng(object? sender, RoutedEventArgs e) => await ExportViewerAsync(pdf: false);

    private async void OnExportViewerPdf(object? sender, RoutedEventArgs e) => await ExportViewerAsync(pdf: true);

    private async Task ExportViewerAsync(bool pdf)
    {
        TopLevel? top = TopLevel.GetTopLevel(this);
        if (top is null || ViewModel is not { } vm)
        {
            return;
        }

        try
        {
            // Capture before even the file picker can yield to another document or record.
            var request = vm.CaptureRenderRequest();
            DocumentSources sources = vm.Sources;
            string extension = pdf ? "pdf" : "png";
            string suggested = string.IsNullOrWhiteSpace(vm.DocumentName)
                ? $"label.{extension}"
                : System.IO.Path.ChangeExtension(vm.DocumentName, extension);

            IStorageFile? file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = pdf ? Localizer.T("Picker.ExportViewerPdf") : Localizer.T("Picker.ExportViewerPng"),
                SuggestedFileName = suggested,
                DefaultExtension = extension,
                FileTypeChoices =
                [
                    new FilePickerFileType(pdf ? Localizer.T("Picker.PdfDoc") : Localizer.T("Picker.PngImage"))
                    {
                        Patterns = [$"*.{extension}"],
                    },
                ],
            });
            if (file is null) return;

            byte[] bytes = await vm.RenderExportAsync(request, pdf);
            if (bytes.Length == 0)
            {
                vm.StatusText = Localizer.T("Viewer.NothingToExport");
                return;
            }

            await sources.IncludingInputsOf(vm.Sources).WriteExportAsync(file, bytes);
            vm.StatusText = Localizer.F("Status.Exported", file.Name);
        }
        catch (Exception ex)
        {
            vm.StatusText = pdf
                ? Localizer.F("Viewer.ExportPdfError", ex.Message)
                : Localizer.F("Viewer.ExportPngError", ex.Message);
        }
    }

    private void ApplyZoom()
    {
        _zoom = Math.Clamp(_zoom, MinZoom, MaxZoom);
        PreviewTransform.LayoutTransform = new ScaleTransform(_zoom, _zoom);
        ZoomLabel.Text = $"{Math.Round(_zoom * 100)}%";

        // Crisp printer dots at or above 1:1; smooth only when downscaling.
        RenderOptions.SetBitmapInterpolationMode(
            PreviewImageControl,
            _zoom >= 1 ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality);
    }

    private void ScheduleFit()
    {
        if (!_fitMode) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_fitMode && IsEffectivelyVisible) FitToWindow();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void FitToWindow()
    {
        Bitmap? image = CurrentImage;
        if (image is null)
        {
            return;
        }

        Size viewport = PreviewScroll.Viewport;
        double imageWidth = image.Size.Width;
        double imageHeight = image.Size.Height;
        if (ViewModel is { HasLabelDiff: true } vm)
        {
            if (vm.ShowLabelDiffOverlay && vm.LabelDiffOverlayImage is { } overlay)
            {
                imageWidth = overlay.Size.Width;
                imageHeight = overlay.Size.Height;
            }
            else if (vm.LabelDiffImageB is { } other)
            {
                imageWidth += other.Size.Width + 12;
                imageHeight = Math.Max(imageHeight, other.Size.Height) + 24;
            }
        }
        if (imageWidth <= 0 || imageHeight <= 0 || viewport.Width <= 0 || viewport.Height <= 0)
        {
            return;
        }

        _zoom = Math.Min(viewport.Width / imageWidth, viewport.Height / imageHeight);
        if (ViewModel is { HasLabelDiff: true }) _zoom *= 0.99;
        ApplyZoom();
    }

    private void OnFit(object? sender, RoutedEventArgs e)
    {
        _fitMode = true;
        FitToWindow();
    }

    private void OnActual(object? sender, RoutedEventArgs e)
    {
        _fitMode = false;
        _zoom = 1.0;
        ApplyZoom();
    }

    private void OnZoomIn(object? sender, RoutedEventArgs e) => ZoomBy(1.2);

    private void OnZoomOut(object? sender, RoutedEventArgs e) => ZoomBy(1.0 / 1.2);

    private void ZoomBy(double factor)
    {
        _fitMode = false;
        _zoom *= factor;
        ApplyZoom();
    }

    private void OnPreviewWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            ZoomBy(e.Delta.Y > 0 ? 1.15 : 1.0 / 1.15);
            e.Handled = true;
        }
    }

    private async void OnCompareWithFile(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || TopLevel.GetTopLevel(this) is not { } top)
        {
            return;
        }

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Localizer.T("Picker.CompareZpl"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Localizer.T("Picker.ZplFiles")) { Patterns = ["*.zpl", "*.txt", "*.prn"] },
                FilePickerFileTypes.All,
            ],
        });

        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path)
        {
            return;
        }

        try
        {
            LabelForge.Core.Io.ZplTextRead read = await LabelForge.Core.Io.ZplTextFile.ReadFileAsync(path);
            bool captured = string.Equals(System.IO.Path.GetExtension(path), ".prn", StringComparison.OrdinalIgnoreCase);
            await vm.CompareWithZplAsync(read.Text, System.IO.Path.GetFileName(path), isCapture: captured);
        }
        catch (Exception ex)
        {
            vm.StatusText = Localizer.F("Viewer.CompareFileError", ex.Message);
        }
    }

    private async void OnSaveCapturedJob(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: LabelForge.Core.Printing.CapturedPrintJob job })
        {
            return;
        }

        TopLevel? top = TopLevel.GetTopLevel(this);
        if (top is null)
        {
            return;
        }

        DocumentSources sources = ViewModel?.Sources ?? DocumentSources.Empty;
        IStorageFile? file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localizer.T("Picker.SaveCapturedZpl"),
            SuggestedFileName = $"capture-{job.Id}.zpl",
            DefaultExtension = "zpl",
            FileTypeChoices =
            [
                new FilePickerFileType(Localizer.T("Picker.ZplFiles")) { Patterns = ["*.zpl", "*.txt", "*.prn"] },
                FilePickerFileTypes.All,
            ],
        });

        if (file is null)
        {
            return;
        }

        try
        {
            await sources.IncludingInputsOf(ViewModel?.Sources ?? DocumentSources.Empty).WriteExportAsync(file, job.RawBytes);

            if (ViewModel is { } vm)
            {
                vm.VirtualPrinter.StatusText = Localizer.F("VPrint.SavedCapture", job.ByteCount, file.Name);
            }
        }
        catch (Exception ex)
        {
            if (ViewModel is { } vm)
            {
                vm.VirtualPrinter.StatusText = Localizer.F("VPrint.SaveCaptureError", ex.Message);
            }
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        // The handler sits on the window; ignore shortcuts while another tab is active.
        if (!IsEffectivelyVisible || !e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            return;
        }

        switch (e.Key)
        {
            case Key.O:
                OnOpenFile(sender, e);
                e.Handled = true;
                break;
            case Key.S:
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                {
                    OnSaveFileAs(sender, e);
                }
                else
                {
                    OnSaveFile(sender, e);
                }
                e.Handled = true;
                break;
            case Key.D0 or Key.NumPad0:
                OnActual(sender, e);
                e.Handled = true;
                break;
            case Key.D9 or Key.NumPad9:
                OnFit(sender, e);
                e.Handled = true;
                break;
            case Key.OemPlus or Key.Add:
                ZoomBy(1.2);
                e.Handled = true;
                break;
            case Key.OemMinus or Key.Subtract:
                ZoomBy(1.0 / 1.2);
                e.Handled = true;
                break;
        }
    }
}
