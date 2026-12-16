using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LabelForge.App.Localization;
using LabelForge.Core.Editing;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using LabelForge.Core.Settings;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;

namespace LabelForge.App.ViewModels;

public partial class DesignerViewModel
{
    /// <summary>True while an insert is armed; the next canvas click places it.</summary>
    [ObservableProperty]
    public partial bool IsPlacing { get; set; }

    /// <summary>Session-only mode that keeps the chosen creation tool after placement.</summary>
    [ObservableProperty]
    public partial bool RepeatInsert { get; set; }

    partial void OnRepeatInsertChanged(bool value)
    {
        if (IsPlacing)
        {
            StatusText = InsertHint;
        }
    }

    private string InsertHint => RepeatInsert
        ? Localizer.T("Insert.HintRepeat")
        : Localizer.T("Insert.HintOnce");

    /// <summary>Name of the armed insert tool ("Text", "Box", ...), null when none.
    /// Drives the highlighted state of the tool buttons in the sidebar.</summary>
    [ObservableProperty]
    public partial string? ArmedTool { get; set; }

    partial void OnArmedToolChanged(string? value)
    {
        if (value is "Box" or "Ellipse" or "Diagonal")
        {
            _lastShape = value;
            OnPropertyChanged(nameof(ShapeIcon));
        }

        OnPropertyChanged(nameof(IsShapeArmed));
        OnPropertyChanged(nameof(IsTextArmed));
        OnPropertyChanged(nameof(IsBoxArmed));
        OnPropertyChanged(nameof(IsLineArmed));
        OnPropertyChanged(nameof(IsEllipseArmed));
        OnPropertyChanged(nameof(IsDiagonalArmed));
        OnPropertyChanged(nameof(IsBarcodeArmed));
        OnPropertyChanged(nameof(IsQrArmed));
        OnPropertyChanged(nameof(IsDataMatrixArmed));
        OnPropertyChanged(nameof(IsPdf417Armed));
        OnPropertyChanged(nameof(IsCode2DArmed));
        OnPropertyChanged(nameof(IsImageArmed));
    }

    public bool IsTextArmed => ArmedTool == "Text";

    public bool IsBoxArmed => ArmedTool == "Box";

    public bool IsLineArmed => ArmedTool == "Line";

    public bool IsEllipseArmed => ArmedTool == "Ellipse";

    public bool IsDiagonalArmed => ArmedTool == "Diagonal";

    public bool IsBarcodeArmed => ArmedTool == "Barcode";

    public bool IsQrArmed => ArmedTool == "QR";

    public bool IsDataMatrixArmed => ArmedTool == "DataMatrix";

    public bool IsPdf417Armed => ArmedTool == "Pdf417";

    /// <summary>Any of the three 2D symbols, which share one split button in the rail.</summary>
    public bool IsCode2DArmed => ArmedTool is "QR" or "DataMatrix" or "Pdf417";

    public bool IsImageArmed => ArmedTool == "Image";

    private string _lastShape = "Box";

    public bool IsShapeArmed => ArmedTool is "Box" or "Ellipse" or "Diagonal";

    public Avalonia.Media.Geometry ShapeIcon => Avalonia.Media.Geometry.Parse(_lastShape switch
    {
        "Ellipse" => "F1 M8,2.6 C11.9,2.6 14.4,4.9 14.4,8 C14.4,11.1 11.9,13.4 8,13.4 C4.1,13.4 1.6,11.1 1.6,8 C1.6,4.9 4.1,2.6 8,2.6 Z M8,4.4 C5.1,4.4 3.4,5.9 3.4,8 C3.4,10.1 5.1,11.6 8,11.6 C10.9,11.6 12.6,10.1 12.6,8 C12.6,5.9 10.9,4.4 8,4.4 Z",
        "Diagonal" => "M2,2.6 L3.4,2.6 L3.4,13.4 L2,13.4 Z M2,12 L14,12 L14,13.4 L2,13.4 Z M2.9,11.1 L12.6,2.4 L13.6,3.5 L3.9,12.2 Z",
        _ => "M2,3 L14,3 L14,13 L2,13 Z M3.8,4.8 L12.2,4.8 L12.2,11.2 L3.8,11.2 Z",
    });

    [RelayCommand]
    private void AddShape()
    {
        switch (_lastShape)
        {
            case "Ellipse": AddEllipse(); break;
            case "Diagonal": AddDiagonal(); break;
            default: AddBox(); break;
        }
    }

    private Func<Element>? _pendingFactory;
    private Element? _drawingElement;

    [RelayCommand]
    private void AddText() => ArmInsert("Text",
        () => new TextElement { Text = Localizer.T("Insert.NewTextDefault"), FontHeightDots = 40, FontWidthDots = 40 });

    [RelayCommand]
    private void AddBox() => ArmInsert("Box",
        () => new BoxElement { WidthDots = 240, HeightDots = 140, ThicknessDots = 3 });

    [RelayCommand]
    private void AddLine() => ArmInsert("Line",
        () => new LineElement { LengthDots = 240, ThicknessDots = 3 });

    [RelayCommand]
    private void AddEllipse() => ArmInsert("Ellipse",
        () => new EllipseElement { WidthDots = 200, HeightDots = 140, ThicknessDots = 3 });

    /// <summary>Thickness starts at 3 rather than at ZPL's default of 1, because the
    /// offline renderer draws a one-dot diagonal as nothing at all and a new element that
    /// appears to have failed is a bad first impression of a working command.</summary>
    [RelayCommand]
    private void AddDiagonal() => ArmInsert("Diagonal",
        () => new DiagonalLineElement { WidthDots = 200, HeightDots = 140, ThicknessDots = 3 });

    [RelayCommand]
    private void AddBarcode() => ArmInsert("Barcode",
        () => new BarcodeElement { Data = "123456", HeightDots = 100, ModuleWidthDots = 2 });

    [RelayCommand]
    private void AddQr() => ArmInsert("QR",
        () => new QrCodeElement { Data = "https://example.com", Magnification = 5 });

    [RelayCommand]
    private void AddDataMatrix() => ArmInsert("DataMatrix",
        () => new DataMatrixElement { Data = "LF-000123", ModuleSizeDots = 4 });

    [RelayCommand]
    private void AddPdf417() => ArmInsert("Pdf417",
        () => new Pdf417Element { Data = "LF-000123", DataColumns = 5 });

    /// <summary>Arms image placement with an already-picked file (the file dialog
    /// runs in the view). The image scales to fit a 240-dot box, keeping aspect.</summary>
    public void ArmInsertImage(byte[] imageData, int pixelWidth, int pixelHeight)
    {
        const int fitDots = 240;
        double scale = Math.Min(
            (double)fitDots / Math.Max(pixelWidth, 1),
            (double)fitDots / Math.Max(pixelHeight, 1));
        ArmInsert("Image", () => new ImageElement
        {
            ImageData = imageData,
            SourcePixelWidth = pixelWidth,
            SourcePixelHeight = pixelHeight,
            WidthDots = Math.Max((int)Math.Round(pixelWidth * scale), 8),
            HeightDots = Math.Max((int)Math.Round(pixelHeight * scale), 8),
        });
    }

    /// <summary>Arms the insert: the mouse becomes a placement tool until a click or Esc.</summary>
    private void ArmInsert(string tool, Func<Element> factory)
    {
        _pendingFactory = factory;
        IsPlacing = true;
        ArmedTool = tool;
        StatusText = InsertHint;
    }

    /// <summary>Places an armed tool in dots. Insert Here forces a single placement.</summary>
    public void PlaceAt(int x, int y, bool oneShot = false)
    {
        if (AddPendingAt(Math.Clamp(x, 0, Math.Max(Document.WidthDots - 1, 0)),
            Math.Clamp(y, 0, Math.Max(Document.HeightDots - 1, 0)), oneShot) is null)
        {
            return;
        }

        RecordUndo();
        ScheduleRender();
    }

    public Element? BeginDrawAt(int x, int y) => _drawingElement = AddPendingAt(x, y);

    public void CommitDraw()
    {
        if (_drawingElement is null)
        {
            return;
        }

        _drawingElement = null;
        SelectionProperties?.Refresh();
        RefreshReadout();
        RecordUndo();
        ScheduleRender();
    }

    public void CancelDraw()
    {
        if (_drawingElement is { } element)
        {
            Document.Elements.Remove(element);
            _drawingElement = null;
            Selection.Clear();
            NotifyDocumentPreview();
        }

        CancelInsert();
    }

    private Element? AddPendingAt(int x, int y, bool oneShot = false)
    {
        if (_pendingFactory is null)
        {
            CancelInsert();
            return null;
        }

        Element element = _pendingFactory();
        element.X = x;
        element.Y = y;
        element.ZOrder = Document.Elements.Count == 0
            ? 0
            : Document.Elements.Max(e => e.ZOrder) + 1;
        Document.Elements.Add(element);
        Selection.Set(element);

        if (oneShot || !RepeatInsert)
        {
            CancelInsert();
        }
        return element;
    }

    public void CancelInsert()
    {
        _pendingFactory = null;
        IsPlacing = false;
        ArmedTool = null;
        StatusText = string.Empty;
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void AlignLeft() => ApplyAlign(AlignEdge.Left);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void AlignCenterHorizontal() => ApplyAlign(AlignEdge.CenterHorizontal);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void AlignRight() => ApplyAlign(AlignEdge.Right);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void AlignTop() => ApplyAlign(AlignEdge.Top);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void AlignMiddle() => ApplyAlign(AlignEdge.Middle);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void AlignBottom() => ApplyAlign(AlignEdge.Bottom);

    /// <summary>Distribution needs three movable units. A group counts once.</summary>
    public bool CanDistribute => Selection.Count >= 3 && Aligner.CanDistributeUnits(SelectedUnits());

    private void RefreshDistributionCommands()
    {
        DistributeHorizontalCommand.NotifyCanExecuteChanged();
        DistributeVerticalCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanDistribute))]
    private void DistributeHorizontal() => ApplyDistribute(horizontal: true);

    [RelayCommand(CanExecute = nameof(CanDistribute))]
    private void DistributeVertical() => ApplyDistribute(horizontal: false);

    /// <summary>The selection as things that line up: a group is one box that keeps its
    /// internal layout, everything else is itself.</summary>
    private List<IReadOnlyList<Element>> SelectedUnits()
    {
        List<IReadOnlyList<Element>> units = [];
        HashSet<Guid> seen = [];
        foreach (Element element in Selection.Items)
        {
            if (element.GroupId is { } id && !seen.Add(id))
            {
                continue;
            }

            units.Add(Groups.Members(Document, element));
        }

        return units;
    }

    /// <summary>
    /// Line things up against the LABEL rather than against each other, which is
    /// Photoshop's align-to-canvas. A preference rather than a pair of commands, because
    /// it is a way of working rather than a choice made per click, and it is kept per
    /// machine: a label opened elsewhere must behave the way that person set up.
    /// </summary>
    public bool AlignToLabel
    {
        get => _alignToLabel;
        set
        {
            if (_alignToLabel == value)
            {
                return;
            }

            _alignToLabel = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AlignTargetName));
            _settings = _settings with { AlignToLabel = value };
            if (_settingsStore.Save(_settings) is { } error)
            {
                Notify(Localizer.F("Status.CouldNotSaveSettings", error));
            }
        }
    }

    /// <summary>What the menu item reads, so the answer is visible without opening it.</summary>
    public string AlignTargetName => AlignToLabel
        ? Localizer.T("Align.TargetLabel")
        : Localizer.T("Align.TargetSelection");


    /// <summary>
    /// What a gesture snaps to. Each on by default: a designer that does not snap is the
    /// surprise, and Alt is still the momentary way out of all three without touching a
    /// menu. Per machine rather than per label, because how somebody likes to work should
    /// not travel inside a file to somebody else.
    ///
    /// The label's own edges and centre are not toggleable and are always snapped to; see
    /// the canvas.
    /// </summary>
    public bool SnapToGuides
    {
        get => _settings.SnapToGuides;
        set => SetSnap(value, _settings with { SnapToGuides = value });
    }

    public bool SnapToGrid
    {
        get => _settings.SnapToGrid;
        set => SetSnap(value, _settings with { SnapToGrid = value });
    }

    public bool SnapToObjects
    {
        get => _settings.SnapToObjects;
        set => SetSnap(value, _settings with { SnapToObjects = value });
    }

    /// <summary>Reads as "Snapping: guides, grid" or "Snapping: off", which is the whole
    /// point of a status indicator: knowing why something did or did not line up without
    /// opening a menu to find out.</summary>
    public string SnapSummary
    {
        get
        {
            List<string> on = [];
            if (SnapToGuides)
            {
                on.Add(Localizer.T("Snap.Guides"));
            }

            if (SnapToGrid)
            {
                on.Add(Localizer.T("Snap.Grid"));
            }

            if (SnapToObjects)
            {
                on.Add(Localizer.T("Snap.Objects"));
            }

            return on.Count == 0
                ? Localizer.T("Snap.Off")
                : Localizer.F("Snap.Prefix", string.Join(", ", on));
        }
    }

    private void SetSnap(bool value, UserSettings next)
    {
        if (next == _settings)
        {
            return;
        }

        _settings = next;
        OnPropertyChanged(nameof(SnapToGuides));
        OnPropertyChanged(nameof(SnapToGrid));
        OnPropertyChanged(nameof(SnapToObjects));
        OnPropertyChanged(nameof(SnapSummary));
        if (_settingsStore.Save(_settings) is { } error)
        {
            Notify(Localizer.F("Status.CouldNotSaveSettings", error));
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void CenterOnLabel()
    {
        if (!Aligner.CenterOnLabel(
                SelectedUnits(),
                Document.WidthDots,
                Document.HeightDots,
                ElementBoundsCalculator.ForDocument(Document, ActiveCsvValues)))
        {
            return;
        }

        SelectionProperties?.Refresh();
        RefreshReadout();
        RecordUndo();
        ScheduleRender();
    }

    [RelayCommand(CanExecute = nameof(HasMultiSelection))]
    private void MatchWidth() => ApplyMatch(width: true, height: false);

    [RelayCommand(CanExecute = nameof(HasMultiSelection))]
    private void MatchHeight() => ApplyMatch(width: false, height: true);

    [RelayCommand(CanExecute = nameof(HasMultiSelection))]
    private void MatchSize() => ApplyMatch(width: true, height: true);

    /// <summary>
    /// Sizes the selection to the LAST element picked, which is the convention everywhere
    /// and the only one a person can control: whatever you clicked most recently is the one
    /// you meant. Anything whose size comes in steps lands on the nearest one, and the
    /// status line says how many did, rather than the panel showing a number the canvas is
    /// not drawing.
    /// </summary>
    private void ApplyMatch(bool width, bool height)
    {
        if (Selection.Primary is not { } reference)
        {
            return;
        }

        SizeMatch result = SizeMatcher.Match(
            Selection.Items.ToList(),
            reference,
            width,
            height,
            ElementBoundsCalculator.ForDocument(Document, ActiveCsvValues));
        if (result.Resized == 0 && result.Quantized == 0)
        {
            return;
        }

        SelectionProperties?.Refresh();
        RefreshReadout();
        RecordUndo();
        ScheduleRender();

        if (result.Quantized > 0)
        {
            Notify(result.Quantized == 1
                ? Localizer.T("Status.QuantizedOne")
                : Localizer.F("Status.QuantizedMany", result.Quantized));
        }
    }

    private void ApplyAlign(AlignEdge edge)
    {
        if (Aligner.AlignUnits(
                SelectedUnits(),
                edge,
                Document.WidthDots,
                Document.HeightDots,
                AlignToLabel,
                ElementBoundsCalculator.ForDocument(Document, ActiveCsvValues)))
        {
            SelectionProperties?.Refresh();
            RefreshReadout();
            RecordUndo();
            ScheduleRender();
        }
    }

    private void ApplyDistribute(bool horizontal)
    {
        if (Aligner.DistributeUnits(
                SelectedUnits(),
                horizontal,
                ElementBoundsCalculator.ForDocument(Document, ActiveCsvValues)))
        {
            SelectionProperties?.Refresh();
            RefreshReadout();
            RecordUndo();
            ScheduleRender();
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task Copy()
    {
        if (Selection.Count > 0)
        {
            // Preserve draw order so a pasted group stacks like the original.
            _clipboardElement = LabelDocumentJson.SerializeElements(
                Selection.Items.OrderBy(e => e.ZOrder));
            _clipboardRevision++;
            _clipboardSource = _clipboardElement;
            CanPaste = true;
            _clipboardWrite = WriteClipboardAsync(_clipboardElement, _clipboardWrite);
        }
        return _clipboardWrite;
    }

    private async Task WriteClipboardAsync(string json, Task previous)
    {
        await previous;
        if (_clipboard is not null) await _clipboard.WriteAsync(json);
    }

    private async Task<List<Element>> ReadClipboardAsync(LabelDocument document)
    {
        int revision = _clipboardRevision;
        await _clipboardWrite;
        string? json = _clipboard is null ? null : await _clipboard.ReadAsync();
        if (!ReferenceEquals(document, Document) || revision != _clipboardRevision) return [];
        if (json is not null && json != _clipboardSource)
        {
            _clipboardSource = json;
            _clipboardElement = json;
        }
        return _clipboardElement is null ? [] : LabelDocumentJson.DeserializeElements(_clipboardElement);
    }

    /// <summary>Copy and delete in one go. One undo step, because the copy records nothing
    /// (the clipboard is not part of the document) and the delete records the whole
    /// removal.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task Cut()
    {
        if (Selection.Count == 0)
        {
            return;
        }

        Task copied = Copy();
        DeleteSelected();
        await copied;
    }

    [RelayCommand(CanExecute = nameof(CanPaste))]
    private async Task Paste()
    {
        List<Element> elements = await ReadClipboardAsync(Document);
        if (PlaceClones(elements))
        {
            // Re-serialize the placed (offset, clamped) copies so repeated pastes
            // cascade from where the last one landed instead of stacking.
            _clipboardElement = LabelDocumentJson.SerializeElements(elements);
        }
    }

    /// <summary>
    /// Pastes with the copied group's top-left at a point, rather than cascading from
    /// where the last paste landed.
    ///
    /// The cascade is right for repeated pastes from the keyboard, where the user has said
    /// nothing about position. A right-click has said exactly where, so honouring it is
    /// the whole difference between the two.
    /// </summary>
    public async Task PasteAt(int x, int y)
    {
        List<Element> clones = await ReadClipboardAsync(Document);
        if (clones.Count == 0)
        {
            return;
        }

        // One delta for the whole group, so the copies keep their relative layout.
        PlaceCopies(clones, x - clones.Min(e => e.X), y - clones.Min(e => e.Y), clamp: true);
    }

    /// <summary>
    /// Pastes the copies exactly where they were copied from, which is what you want when
    /// the copy is going into another label, or on top of the original to be edited into a
    /// variant. The plain paste cascades instead, because repeated pastes from the keyboard
    /// have said nothing about position and stacking them invisibly would look like nothing
    /// happened.
    ///
    /// The clipboard is left alone rather than re-serialized, so pressing it twice puts a
    /// second copy in the same place rather than walking away from it.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanPaste))]
    private async Task PasteInPlace()
    {
        List<Element> clones = await ReadClipboardAsync(Document);
        if (clones.Count == 0)
        {
            return;
        }

        // No clamping: in place means in place, and an element parked on the pasteboard has
        // a position outside the label on purpose.
        PlaceCopies(clones, 0, 0, clamp: false);
    }

    /// <summary>Adds copies to the document at an offset, stacked on top, selected, as one
    /// undo step. Shared by the three pastes so they cannot drift apart.</summary>
    private void PlaceCopies(List<Element> clones, int dx, int dy, bool clamp)
    {
        // A pasted group is its own group rather than more members of the original, which
        // is the same rule a Ctrl-drag's copies go through.
        Groups.Remap(clones);

        int nextZ = Document.Elements.Count == 0
            ? 0
            : Document.Elements.Max(e => e.ZOrder) + 1;

        // Clamped as one: the delta itself is limited so every origin lands on the label,
        // rather than each element clamped on its own, which stacked a group against the
        // edge it was pasted near.
        if (clamp)
        {
            dx = ClampGroupDelta(clones.Min(e => e.X), clones.Max(e => e.X), dx, Document.WidthDots);
            dy = ClampGroupDelta(clones.Min(e => e.Y), clones.Max(e => e.Y), dy, Document.HeightDots);
        }

        foreach (Element element in clones)
        {
            element.Id = Guid.NewGuid();
            element.X += dx;
            element.Y += dy;
            element.ZOrder = nextZ++;
            Document.Elements.Add(element);
        }

        Selection.SetMany(clones);
        RecordUndo();
        ScheduleRender();
    }

    /// <summary>Selects everything that can be seen. Hidden elements are left out: a
    /// selection is something you are about to act on, and acting on what you cannot see
    /// is how work gets lost.</summary>
    [RelayCommand]
    private void SelectAll() =>
        Selection.SetMany(Document.Elements.Where(e => e.IsVisible).OrderBy(e => e.ZOrder));

    /// <summary>Arms an insert and places it in one go, for the context menu: a click has
    /// already said where, so asking for a second one would be asking twice.</summary>
    public void InsertAt(System.Windows.Input.ICommand armCommand, int x, int y)
    {
        ArgumentNullException.ThrowIfNull(armCommand);
        armCommand.Execute(null);
        PlaceAt(x, y, oneShot: true);
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Duplicate()
    {
        if (Selection.Count == 0)
        {
            return;
        }

        // Duplicate is independent of the clipboard: clone the selection directly so it
        // never overwrites what the user has copied.
        List<Element> clones = LabelDocumentJson.DeserializeElements(
            LabelDocumentJson.SerializeElements(Selection.Items.OrderBy(e => e.ZOrder)));
        PlaceClones(clones);
    }

    /// <summary>Adds cloned elements to the document with fresh ids, a +20 dot cascade
    /// offset, and z-order on top; selects them and records one undo step. One delta is
    /// applied to the whole group so relative offsets are preserved, and when the group
    /// reaches a label edge the cascade wraps back near the top-left instead of
    /// clamping, so repeated pastes never pile up on a single spot. Returns false when
    /// there was nothing to add.</summary>
    private bool PlaceClones(List<Element> clones)
    {
        if (clones.Count == 0)
        {
            return false;
        }

        // No clamping: the cascade already keeps the group inside the label by wrapping it
        // back when it would not fit, and clamping on top of that would flatten a group
        // against the edge instead of moving it as one.
        PlaceCopies(
            clones,
            CascadeDelta(clones.Min(e => e.X), clones.Max(e => e.X), Math.Max(Document.WidthDots - 1, 0)),
            CascadeDelta(clones.Min(e => e.Y), clones.Max(e => e.Y), Math.Max(Document.HeightDots - 1, 0)),
            clamp: false);
        return true;
    }

    /// <summary>The paste offset along one axis, moved the least it takes for origins
    /// spanning [min, max] to land within [0, size). A group wider than the label keeps
    /// its first origin at 0.</summary>
    private static int ClampGroupDelta(int min, int max, int delta, int size)
    {
        int limit = Math.Max(size - 1, 0);
        if (max + delta > limit)
        {
            delta = limit - max;
        }

        return min + delta < 0 ? -min : delta;
    }

    /// <summary>The cascade offset along one axis for a group whose origins span
    /// [min, max]: +20 while that fits within the label, otherwise wrap the group back
    /// so its first origin restarts at 20. A group whose origins span the whole axis
    /// stays put; it cannot cascade without leaving the label.</summary>
    private static int CascadeDelta(int min, int max, int limit)
    {
        const int step = 20;
        if (max + step <= limit)
        {
            return step;
        }

        int wrap = step - min;
        return max + wrap <= limit ? wrap : -min;
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void BringToFront() => CommitZOrder(ZOrder.BringToFront(Document, Selection.Items));

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void SendToBack() => CommitZOrder(ZOrder.SendToBack(Document, Selection.Items));

    /// <summary>True while grouping would actually do something. Not simply "more than one
    /// selected": one whole group selected is more than one element and grouping it again
    /// would do nothing, so offering the key there is offering a key that does nothing.</summary>
    private bool CanGroup => Groups.CanGroup(Document, Selection.Items);

    private bool CanUngroup => Selection.Items.Any(e => e.GroupId is not null);

    /// <summary>Puts the selection into one group and selects the whole of it, which is
    /// what a group is for: the next click picks all of it.</summary>
    [RelayCommand(CanExecute = nameof(CanGroup))]
    private void GroupSelection()
    {
        if (!Groups.Group(Document, Selection.Items))
        {
            return;
        }

        Selection.SetMany(Groups.Expand(Document, Selection.Items));
        RefreshGroupCommands();
        RefreshOutline();
        RecordUndo();
        ScheduleRender();
    }

    /// <summary>Grouping changes what Group and Ungroup can do without necessarily
    /// changing the selection, which is what normally tells them to look again.</summary>
    private void RefreshGroupCommands()
    {
        GroupSelectionCommand.NotifyCanExecuteChanged();
        UngroupSelectionCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanUngroup))]
    private void UngroupSelection()
    {
        if (!Groups.Ungroup(Groups.Expand(Document, Selection.Items)))
        {
            return;
        }

        RefreshGroupCommands();
        RefreshOutline();
        RecordUndo();
        ScheduleRender();
    }

    /// <summary>True while the selection holds anything a quarter turn means something for.
    /// Not <see cref="HasSelection"/>: a box is a selection and cannot be rotated.</summary>
    private bool CanRotate => Selection.Items.Any(FieldRotation.CanRotate);

    /// <summary>
    /// A quarter turn clockwise, for everything the turn reaches. A box, an ellipse and an
    /// image are skipped rather than refused, so a mixed selection turns what it can instead
    /// of doing nothing: their commands carry no orientation at all and no way to express one
    /// by trading sides, so turning them would change the document without changing a printed
    /// dot. A line and a diagonal are not in that group, whatever `Applies` says: a vertical
    /// line is `^GB` with its sides swapped, and `FieldRotation` is where that lives.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRotate))]
    private void Rotate90()
    {
        List<Element> turning = [.. Selection.Items.Where(FieldRotation.CanRotate)];
        if (turning.Count == 0)
        {
            return;
        }

        foreach (Element element in turning)
        {
            RotationGesture.Rotate90(element, Document);
        }

        SelectionProperties?.Refresh();
        RefreshReadout();
        RecordUndo();
        ScheduleRender();
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void BringForward() => CommitZOrder(ZOrder.Step(Document, Selection.Items, forward: true));

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void SendBackward() => CommitZOrder(ZOrder.Step(Document, Selection.Items, forward: false));

    public void MoveOutlineElement(Element source, Element target, bool inFront) =>
        CommitZOrder(ZOrder.Move(Document, source, target, inFront));

    private void CommitZOrder(bool changed)
    {
        if (!changed) return;
        RefreshOutline();
        RecordUndo();
        ScheduleRender();
    }

    [RelayCommand]
    private void DeleteSelected()
    {
        if (Selection.Count == 0)
        {
            return;
        }

        foreach (Element element in Selection.Items.ToList())
        {
            Document.Elements.Remove(element);
        }

        Groups.DissolveSingles(Document);
        Selection.Clear();
        RecordUndo();
        ScheduleRender();
    }
}
