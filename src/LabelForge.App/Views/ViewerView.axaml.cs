using System;
using System.ComponentModel;
using System.Linq;
using System.Xml;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;
using LabelForge.App.ViewModels;

namespace LabelForge.App.Views;

public partial class ViewerView : UserControl
{
    private const double MinZoom = 0.05;
    private const double MaxZoom = 20.0;

    private double _zoom = 1.0;
    private bool _fitMode = true;
    private bool _updatingEditorText;
    private TopLevel? _topLevel;

    public ViewerView()
    {
        InitializeComponent();
        LoadZplHighlighting();
        ActualThemeVariantChanged += (_, _) => LoadZplHighlighting();

        ZplEditor.TextChanged += OnEditorTextChanged;
        DataContextChanged += OnDataContextChanged;
        PreviewScroll.EffectiveViewportChanged += (_, _) =>
        {
            if (_fitMode)
            {
                FitToWindow();
            }
        };
    }

    private ViewerViewModel? ViewModel => DataContext as ViewerViewModel;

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

        base.OnDetachedFromVisualTree(e);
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
        if (ViewModel is { } vm)
        {
            PushTextToEditor(vm.ZplText);
            vm.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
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
            Title = "Open ZPL file",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("ZPL files") { Patterns = ["*.zpl", "*.ZPL", "*.txt"] },
                new FilePickerFileType("All files") { Patterns = ["*"] },
            ],
        });

        if (files.FirstOrDefault() is not { } file)
        {
            return;
        }

        // Usually a path, which is the form the startup argument arrives in too. A picked
        // file that has no local path (a phone, an archive, a cloud placeholder) is still
        // readable through the storage provider, so read its bytes rather than turn the
        // user away; both hand the result to the view model, which words the note once.
        if (file.TryGetLocalPath() is { } path)
        {
            if (vm.OpenFile(path) is null)
            {
                return;
            }
        }
        else
        {
            await using System.IO.Stream stream = await file.OpenReadAsync();
            using var buffer = new System.IO.MemoryStream();
            await stream.CopyToAsync(buffer);
            vm.LoadZplRead(LabelForge.Core.Io.ZplTextFile.Read(buffer.ToArray()));
            vm.DocumentName = file.Name;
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
        if (imageWidth <= 0 || imageHeight <= 0 || viewport.Width <= 0 || viewport.Height <= 0)
        {
            return;
        }

        _zoom = Math.Min(viewport.Width / imageWidth, viewport.Height / imageHeight);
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
            Title = "Compare with ZPL file",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("ZPL files") { Patterns = ["*.zpl", "*.txt", "*.prn"] },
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
            await vm.CompareWithZplAsync(read.Text, System.IO.Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            vm.LabelDiffSummary = $"Could not compare file: {ex.Message}";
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

        IStorageFile? file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save captured ZPL job",
            SuggestedFileName = $"capture-{job.Id}.zpl",
            DefaultExtension = "zpl",
            FileTypeChoices =
            [
                new FilePickerFileType("ZPL files") { Patterns = ["*.zpl", "*.txt", "*.prn"] },
                FilePickerFileTypes.All,
            ],
        });

        if (file is null)
        {
            return;
        }

        try
        {
            await using System.IO.Stream stream = await file.OpenWriteAsync();
            await stream.WriteAsync(job.RawBytes);
            await stream.FlushAsync();
            if (ViewModel is { } vm)
            {
                vm.VirtualPrinter.StatusText = $"Saved {job.ByteCount} raw bytes to {file.Name}.";
            }
        }
        catch (Exception ex)
        {
            if (ViewModel is { } vm)
            {
                vm.VirtualPrinter.StatusText = $"Could not save capture: {ex.Message}";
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
