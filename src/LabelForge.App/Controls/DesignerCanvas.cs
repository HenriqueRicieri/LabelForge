using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Media.Imaging;
using LabelForge.Core.Editing;
using LabelForge.Core.Model;

namespace LabelForge.App.Controls;

/// <summary>
/// The design surface. Follows the WYSIWYG rule: the rendered label bitmap (from
/// IZplRenderer, debounced by the view model) is drawn as the underlay and is the
/// only visual truth; on top the control draws an interaction overlay (selection
/// outlines, handles, drag ghosts, marquee) computed from model geometry in dot
/// space. Hit-testing uses ElementBoundsCalculator, never Avalonia visuals.
/// Selection lives in a shared SelectionSet: plain click selects, Ctrl/Shift+click
/// toggles, dragging on empty space draws a marquee, and dragging a selected
/// element moves the whole selection.
/// </summary>
public sealed partial class DesignerCanvas : Control
{
    public static readonly StyledProperty<IImage?> UnderlayProperty =
        AvaloniaProperty.Register<DesignerCanvas, IImage?>(nameof(Underlay));

    public static readonly StyledProperty<LabelDocument?> DocumentProperty =
        AvaloniaProperty.Register<DesignerCanvas, LabelDocument?>(nameof(Document));

    public static readonly StyledProperty<SelectionSet?> SelectionProperty =
        AvaloniaProperty.Register<DesignerCanvas, SelectionSet?>(nameof(Selection));

    public static readonly StyledProperty<bool> ShowElementOutlinesProperty =
        AvaloniaProperty.Register<DesignerCanvas, bool>(nameof(ShowElementOutlines));

    public bool ShowElementOutlines
    {
        get => GetValue(ShowElementOutlinesProperty);
        set => SetValue(ShowElementOutlinesProperty, value);
    }

    public static readonly StyledProperty<bool> ShowPrinterDotGridProperty =
        AvaloniaProperty.Register<DesignerCanvas, bool>(nameof(ShowPrinterDotGrid), defaultValue: true);

    public bool ShowPrinterDotGrid
    {
        get => GetValue(ShowPrinterDotGridProperty);
        set => SetValue(ShowPrinterDotGridProperty, value);
    }

    public static readonly StyledProperty<bool> IsPlacingProperty =
        AvaloniaProperty.Register<DesignerCanvas, bool>(nameof(IsPlacing));

    public static readonly StyledProperty<bool> SnapToGuidesProperty =
        AvaloniaProperty.Register<DesignerCanvas, bool>(nameof(SnapToGuides), defaultValue: true);

    public static readonly StyledProperty<bool> SnapToGridProperty =
        AvaloniaProperty.Register<DesignerCanvas, bool>(nameof(SnapToGrid), defaultValue: true);

    public static readonly StyledProperty<bool> SnapToObjectsProperty =
        AvaloniaProperty.Register<DesignerCanvas, bool>(nameof(SnapToObjects), defaultValue: true);

    /// <summary>
    /// Bumped by the designer whenever the label may need redrawing for a reason the
    /// underlay cannot express.
    ///
    /// The underlay changing used to be the signal for everything, because every edit
    /// produced a new bitmap. Once identical renders started reusing the bitmap, the
    /// things this control draws itself stopped being repainted: the die-cut corners, the
    /// quiet zones, the grid. None of them reach the renderer, so none of them change the
    /// underlay, and all of them change what should be on screen.
    /// </summary>
    public static readonly StyledProperty<int> CanvasRevisionProperty =
        AvaloniaProperty.Register<DesignerCanvas, int>(nameof(CanvasRevision));

    public int CanvasRevision
    {
        get => GetValue(CanvasRevisionProperty);
        set => SetValue(CanvasRevisionProperty, value);
    }

    public static readonly StyledProperty<int> UnderlayMarginDotsProperty =
        AvaloniaProperty.Register<DesignerCanvas, int>(nameof(UnderlayMarginDots));

    static DesignerCanvas()
    {
        AffectsRender<DesignerCanvas>(
            UnderlayProperty, DocumentProperty, SelectionProperty, UnderlayMarginDotsProperty,
            CanvasRevisionProperty, ShowElementOutlinesProperty, ShowPrinterDotGridProperty, ShowCanvasPerformanceProperty,
            GesturePreviewProperty, GestureOffsetProperty);
    }

    private enum ResizeHandle
    {
        None,
        TopLeft,
        Top,
        TopRight,
        Right,
        BottomRight,
        Bottom,
        BottomLeft,
        Left,
    }

    private const double HandleSize = 8;

    /// <summary>Outward screen-space clearance between an element's ink bounds and its
    /// drawn selection chrome so resize handles do not obscure barcode interpretation digits
    /// or thin borders. Equal to half of <see cref="HandleSize"/>, placing handle inner
    /// edges flush outside the ink box while keeping ink corners inside <see cref="GrabRect"/>.</summary>
    private const double SelectionFramePadding = 4;

    /// <summary>Width of the mm ruler bands pinned along the top and left edges.</summary>
    private const double RulerSize = 26;

    /// <summary>Gap between the rulers and the label at the auto-fit view.</summary>
    private const double FitGap = 12;

    private static readonly SolidColorBrush SurfaceBrush = new(Color.FromRgb(0xD9, 0xD9, 0xD9));
    private static readonly SolidColorBrush DarkSurfaceBrush = new(Color.FromRgb(0x3C, 0x3C, 0x3C));
    private static readonly Pen LabelBorderPen = new(Brushes.Gray, 1);
    private static readonly Pen ElementOutlinePen = new(new SolidColorBrush(Color.FromRgb(0x8B, 0x5C, 0xF6)), 1);
    private static readonly SolidColorBrush AccentBrush = new(Color.FromRgb(0x25, 0x63, 0xEB));
    private static readonly Pen SelectionPen = new(new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB)), 1.5);
    private static readonly Pen GhostPen = new(
        new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB)), 1.5, new DashStyle([4, 4], 0));

    // Off-label content: dashed amber outline, matching the warning text color.
    private static readonly Pen WarnPen = new(
        new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x06)), 1.5, new DashStyle([4, 3], 0));

    // "Do not print": a long grey dash. Deliberately not the amber warning, because the
    // user asked for this and it is not a mistake to flag; the longer dash also reads as
    // different at a glance rather than as a slightly different shade of the same thing.
    private static readonly Pen SuppressedPen = new(
        new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)), 1.5, new DashStyle([8, 4], 0));

    private static readonly Pen PrinterDotGridPen = new(new SolidColorBrush(Color.FromArgb(0x50, 0x80, 0x80, 0x80)), 1);

    // The design grid: faint enough to read the label through, since it is scaffolding
    // and not content.
    private static readonly Pen GridPen = new(new SolidColorBrush(Color.FromArgb(0x33, 0, 0, 0)), 1);
    private static readonly Pen DarkGridPen =
        new(new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)), 1);

    // Quiet zone: the blank a symbol needs around it. Drawn only for the selection, and
    // in a fine dotted line rather than a dash, because it marks stock that has to stay
    // empty rather than ink that will print. Turns amber when something is in it.
    private static readonly Pen QuietZonePen = new(
        new SolidColorBrush(Color.FromArgb(0x99, 0x25, 0x63, 0xEB)), 1, new DashStyle([1, 3], 0));

    private static readonly Pen QuietZoneWarnPen = new(
        new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x06)), 1, new DashStyle([1, 3], 0));

    // Pasteboard dim: translucent surface color washed over the expanded underlay so
    // off-label content stays visible but reads as "will not print".
    private static readonly SolidColorBrush DimBrush = new(Color.FromArgb(0xBE, 0xD9, 0xD9, 0xD9));
    private static readonly SolidColorBrush DarkDimBrush = new(Color.FromArgb(0xBE, 0x3C, 0x3C, 0x3C));

    // The four corner slivers a die cut removes, rebuilt only when the shape changes:
    // Render runs on every pointer move, and this is geometry, not a rectangle.
    private Geometry? _cornerCut;
    private Rect _cornerCutRect;
    private double _cornerCutRadius;

    // Ruler chrome, one set per theme.
    private static readonly SolidColorBrush RulerBrush = new(Color.FromRgb(0xEC, 0xEC, 0xEC));
    private static readonly SolidColorBrush DarkRulerBrush = new(Color.FromRgb(0x2E, 0x2E, 0x2E));
    private static readonly SolidColorBrush RulerExtentBrush = new(Colors.White);
    private static readonly SolidColorBrush DarkRulerExtentBrush = new(Color.FromRgb(0x4A, 0x4A, 0x4A));
    private static readonly Pen RulerTickPen = new(new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)), 1);
    private static readonly Pen DarkRulerTickPen = new(new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)), 1);
    private static readonly SolidColorBrush RulerTextBrush = new(Color.FromArgb(0x99, 0, 0, 0));
    private static readonly SolidColorBrush DarkRulerTextBrush = new(Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF));
    private static readonly Pen CursorMarkerPen = new(new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB)), 1);

    // Alignment guides: teal so they read apart from the blue selection and the amber
    // warnings. The transient ruler-press guide is dashed; a guide dragged onto a
    // ruler (about to be deleted) goes translucent.
    private static readonly SolidColorBrush GuideColorBrush = new(Color.FromRgb(0x0D, 0x94, 0x88));
    private static readonly Pen GuidePen = new(GuideColorBrush, 1);
    private static readonly Pen TempGuidePen = new(GuideColorBrush, 1, new DashStyle([4, 3], 0));
    private static readonly Pen DeleteGuidePen = new(
        new SolidColorBrush(Color.FromArgb(0x50, 0x0D, 0x94, 0x88)), 1, new DashStyle([2, 2], 0));

    // Snap feedback while dragging elements: pink, distinct from every other overlay.
    private static readonly Pen SnapPen = new(new SolidColorBrush(Color.FromRgb(0xEC, 0x48, 0x99)), 1);

    /// <summary>The element under the pointer. The selection blue at part strength, so it
    /// reads as "this is what a click would take" without competing with the selection.</summary>
    private static readonly Pen HoverPen =
        new(new SolidColorBrush(Color.FromArgb(0x99, 0x25, 0x63, 0xEB)), 1);

    private readonly ElementBoundsCalculator _bounds = new();

    // A press that has not become a drag yet. Below the threshold a press and a release
    // is a click, and a click is where the modifiers decide the selection; past it the
    // press was a grab and the same modifiers mean something else entirely (H11). Holding
    // the two apart is the whole reason this state exists.
    private bool _pressArmed;
    private Point _pressPoint;
    private Element? _pressHit;
    private IReadOnlyList<Element>? _pressPendingToggle;

    // Shift locks a move to one axis. Decided once the pointer has committed to a
    // direction and kept until the other axis clearly wins, so a drag along a lock does
    // not flicker between the two near the diagonal.
    private bool _axisLockX;
    private bool _axisLockY;

    // Set when the drag in progress created the elements it is moving, so the release
    // records a step even if the pointer came back to where it started: the copies are
    // the change, whether or not they ended up somewhere new.
    private bool _duplicated;

    // What the moving elements looked like the moment the gesture began, and the copies
    // the gesture made. Escape puts the first back and takes the second out. A move could
    // be reversed from the X and Y it started at, but a resize cannot: the resizer
    // quantizes, so the size before is not recoverable from the size after.
    private string? _gestureBefore;
    private readonly List<Element> _gestureAdded = [];

    // Dragging to somewhere off screen. While a gesture is running and the pointer is at
    // the edge of the canvas, the view scrolls that way and the gesture is replayed with
    // the position the pointer still has, so the element keeps following a hand that has
    // run out of room.
    private DispatcherTimer? _autoPan;
    private Point _autoPanPointer;
    private KeyModifiers _autoPanModifiers;


    // Group drag.
    private bool _dragging;
    private Point _dragStartDots;
    private readonly List<(Element Element, int StartX, int StartY)> _dragItems = [];
    private int _dragDx;
    private int _dragDy;

    // The gesture rect follows the pointer; fields retain their printable size steps.
    private bool _resizing;
    private Point _resizePressPoint;
    private bool _resizePointerMoved;
    private SelectionScale? _selectionScale;
    private ResizeHandle _activeHandle;
    private DotRect _resizeStartBounds;
    private TextResizeStart? _textResizeStart;
    private int _resizeStartX;
    private int _resizeStartY;
    private int _candidateWidth;
    private int _candidateHeight;
    private double _gestureX;
    private double _gestureY;
    private double _gestureW;
    private double _gestureH;

    private bool _drawArmed;
    private bool _drawing;
    private Point _drawPressPoint;
    private Point _drawAnchorDots;

    // Rotation uses four stops for oriented fields and two for lines and diagonals.
    // Two-stop outlines show the snapped bounds; other outlines follow the pointer.
    private bool _rotating;
    private Point _rotateCenterDots;
    private double _rotateStartPointerDeg;
    private int _rotateStartDeg;
    private double _rotateVisualDeg;
    private DotRect _rotateStartBounds;
    private int _rotateStops = 4;
    private Orientation _rotateGestureStart;

    // Marquee selection.
    private bool _marquee;
    private Point _marqueeStartDots;
    private Point _marqueeCurrent;
    private IReadOnlyList<Element> _marqueeSelection = [];
    private bool _marqueeAdditive;

    // Explicit view transform once the user zooms or pans; null means auto-fit.
    private double? _userScale;
    private Point _viewOrigin;
    private bool _panning;
    private Point _panLast;
    private BitmapInterpolationMode _interpolation = BitmapInterpolationMode.Unspecified;

    // Last pointer position over the canvas area, mirrored as markers in the rulers.
    private Point? _pointerPosition;

    /// <summary>What the pointer is over, worked out in <see cref="UpdateHoverCursor"/>
    /// because that already runs on every move.</summary>
    private Element? _hover;

    /// <summary>The group currently opened, inside which clicks pick one member instead of
    /// all of them. A way of looking at the label rather than a fact about it, so it lives
    /// here and never reaches the document, the .lfl or the undo stack.</summary>
    private Guid? _enteredGroup;

    /// <summary>Space is held, so a left drag pans instead of selecting. Photoshop's, and
    /// the reason it exists is that the middle button is not on every pointing device.</summary>
    private bool _spaceHeld;

    // Guides. Holding the left button on a ruler shows a transient guide that follows
    // the pointer and vanishes on release; permanent guides (inserted from the ruler
    // context menu) live in the document, so undo and save cover them. Dragging a
    // permanent guide moves it; dropping it on its ruler deletes it.
    private enum GuideAxis
    {
        None,
        Vertical,
        Horizontal,
    }

    private GuideAxis _tempGuideAxis;
    private double _tempGuideDots;
    private GuideAxis _dragGuideAxis;
    private int _dragGuideIndex;
    private int _dragGuideStart;
    private double _dragGuidePointerStart;
    private bool _dragGuideDelete;

    // Element-drag snapping: the union of the dragged items' bounds at drag start,
    // the targets currently snapped to (for the highlight lines), and the target
    // positions collected at gesture start (guides, label edges and center, plus the
    // edges and centers of every element not taking part in the gesture).
    private DotRect _dragStartBounds;
    private int? _snapX;
    private int? _snapY;
    private readonly List<int> _snapTargetsX = [];
    private readonly List<int> _snapTargetsY = [];
    private readonly List<DotRect> _spacingNeighbours = [];
    private IReadOnlyList<SpacingGap> _spacingGaps = [];

    /// <summary>Screen distance within which a guide can be grabbed or snapped to.</summary>
    private const double GuideGrabPx = 5;
    private const double SnapPx = 6;

    /// <summary>How far the pointer travels before a press counts as a drag, in SCREEN
    /// pixels rather than dots. In dots it would be 32 pixels of slack at 800 per cent
    /// zoom and less than one at 25, so a click would be impossible at one end and
    /// unavoidable at the other. Four is what a hand holds still to.</summary>
    private const double DragThresholdPx = 4;

    /// <summary>How far one axis has to lead the other before a shifted drag commits to
    /// it. Without a margin the choice flips back and forth near the diagonal.</summary>
    private const double AxisLockLeadPx = 3;

    /// <summary>How close to the edge of the canvas the pointer has to be for the view to
    /// start following it.</summary>
    private const double AutoPanZonePx = 24;

    /// <summary>Below this on screen, a selection is smaller than the handles that would sit
    /// on it, so it would disappear under them. The outline stays and zooming in brings the
    /// handles back, which is the way out of it.</summary>
    private const double HandlesMinPx = 24;

    /// <summary>The most one tick moves the view. Reached when the pointer is at the very
    /// edge or past it; nearer the inside of the zone it is proportionally slower, so the
    /// scroll starts gently instead of jumping the moment the zone is entered. Twelve
    /// pixels every 16 ms is about 750 a second at full tilt, which is a screen width in
    /// rather over a second.</summary>
    private const double AutoPanMaxStepPx = 12;

    public DesignerCanvas()
    {
        Focusable = true;

        // A Space released while another control has the keyboard never reaches OnKeyUp,
        // and a canvas stuck in pan mode is a canvas that has stopped selecting for no
        // reason anyone can see.
        LostFocus += (_, _) => ReleaseSpace();

        // Pasteboard content and rulers can extend to the control edges; without an
        // explicit clip they would paint over sibling panels.
        ClipToBounds = true;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    private bool IsDark => ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;

    /// <summary>The area around the label follows the app theme; the label itself stays
    /// white because it represents physical label stock (WYSIWYG).</summary>
    private IBrush SurfaceThemeBrush() => IsDark ? DarkSurfaceBrush : SurfaceBrush;

    public IImage? Underlay
    {
        get => GetValue(UnderlayProperty);
        set => SetValue(UnderlayProperty, value);
    }

    public LabelDocument? Document
    {
        get => GetValue(DocumentProperty);
        set => SetValue(DocumentProperty, value);
    }

    public SelectionSet? Selection
    {
        get => GetValue(SelectionProperty);
        set => SetValue(SelectionProperty, value);
    }

    /// <summary>True while an insert is armed: the next canvas click places the element.</summary>
    public bool IsPlacing
    {
        get => GetValue(IsPlacingProperty);
        set => SetValue(IsPlacingProperty, value);
    }

    /// <summary>Which kinds of thing a gesture snaps to. The label's own edges and centre
    /// are not among them and are always on: they are the label, not something added to
    /// it, and nobody turning off guides means to stop snapping flush to the edge.</summary>
    public bool SnapToGuides
    {
        get => GetValue(SnapToGuidesProperty);
        set => SetValue(SnapToGuidesProperty, value);
    }

    public bool SnapToGrid
    {
        get => GetValue(SnapToGridProperty);
        set => SetValue(SnapToGridProperty, value);
    }

    public bool SnapToObjects
    {
        get => GetValue(SnapToObjectsProperty);
        set => SetValue(SnapToObjectsProperty, value);
    }

    /// <summary>Pasteboard margin baked into the underlay bitmap, in dots (see the
    /// view model); 0 means the underlay covers exactly the label.</summary>
    public int UnderlayMarginDots
    {
        get => GetValue(UnderlayMarginDotsProperty);
        set => SetValue(UnderlayMarginDotsProperty, value);
    }

    /// <summary>Raised whenever the view transform, document, or control size changes,
    /// so scrollbars can resync.</summary>
    public event EventHandler? ViewChanged;

    /// <summary>Raised when the user clicks the canvas while an insert is armed (dot coordinates).</summary>
    public event Action<int, int>? PlaceRequested;
    public event Func<int, int, Element?>? BeginDrawRequested;
    public event EventHandler? DrawCommitted;
    public event EventHandler? DrawCancelled;

    /// <summary>Raised when the user presses Escape (cancels an armed insert).</summary>
    public event EventHandler? CancelRequested;

    /// <summary>Raised after the user commits an edit through the canvas (drag, resize, nudge).</summary>
    public event EventHandler? DocumentEdited;

    /// <summary>Raised continuously while a drag or resize is in progress. The model is
    /// already updated; listeners re-render the preview but must not record undo.</summary>
    public event EventHandler? LiveEdited;

    /// <summary>Raised when the user presses Delete with a selection.</summary>
    public event EventHandler? DeleteRequested;

    /// <summary>Where the pointer is, in dots, on every move over the label area. Negative
    /// values are the pasteboard, which is a real place to be.</summary>
    public event Action<double, double>? PointerDotsChanged;

    /// <summary>The pointer has left the label area, or the control.</summary>
    public event EventHandler? PointerLeftLabel;

    /// <summary>A double-click on an element: the caller puts the caret in whatever field
    /// holds that element's content. The canvas does not edit text itself, because drawing
    /// it in an Avalonia font is exactly what the WYSIWYG rule forbids.</summary>
    public event EventHandler? EditRequested;

    /// <summary>
    /// A right-click that is not about guides, with the element under the pointer (null
    /// on empty stock) and where the click landed in dots.
    ///
    /// The canvas reports rather than decides. Building the menu here would mean a second
    /// implementation of copy, delete and the rest, sitting next to the one the keyboard
    /// and the menu bar already use; the view has the view model and can offer exactly
    /// those commands.
    /// </summary>
    public event Action<Element?, int, int>? ContextMenuRequested;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == DocumentProperty)
        {
            if (_gesturePreviewActive) EndGestureState();
            if (_marquee) EndMarquee(restoreSelection: false);

            // A different document means a different size; go back to auto-fit.
            _userScale = null;
            ViewChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (change.Property == SelectionProperty)
        {
            if (change.OldValue is SelectionSet oldSelection)
            {
                oldSelection.Changed -= OnSelectionChanged;
            }

            if (change.NewValue is SelectionSet newSelection)
            {
                newSelection.Changed += OnSelectionChanged;
            }
        }
    }

    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        if (_selectionScale is { } scaling &&
            (Selection is null || !scaling.Elements.SequenceEqual(Selection.Items)))
        {
            CancelGesture();
        }
        InvalidateVisual();
    }

    /// <summary>
    /// Auto-fit centers the label in the viewport; the rulers count from its corner
    /// wherever it lands, so their zero still lines up with the label origin. Zoom and pan
    /// then take over as an explicit transform, which is kept inside the pasteboard
    /// (<see cref="ClampOrigin"/>).
    ///
    /// Centered rather than pinned top-left: pinned, a maximized window left nearly half
    /// the canvas as empty gray on one side.
    /// </summary>
    private (double Scale, Point Origin) GetTransform()
    {
        if (_userScale is { } explicitScale)
        {
            return (explicitScale, ClampOrigin(_viewOrigin, explicitScale));
        }

        var doc = Document;
        if (doc is null || doc.WidthDots <= 0 || doc.HeightDots <= 0 ||
            Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return (1, default);
        }

        double scale = Math.Min(
            (Bounds.Width - RulerSize - 2 * FitGap) / doc.WidthDots,
            (Bounds.Height - RulerSize - 2 * FitGap) / doc.HeightDots);
        scale = Math.Max(scale, 0.01);

        return (scale, new Point(
            RulerSize + (Bounds.Width - RulerSize - doc.WidthDots * scale) / 2,
            RulerSize + (Bounds.Height - RulerSize - doc.HeightDots * scale) / 2));
    }

    /// <summary>Pasteboard margin in dots, per axis: the parking area kept around the
    /// label, and how far the view can scroll past it.</summary>
    private static (int X, int Y) PasteboardDots(LabelDocument doc) =>
        ElementPlacement.PasteboardMarginDots(doc);

    /// <summary>
    /// Keeps the view inside the pasteboard. On an axis where the label and its margins
    /// fit the viewport they are centered, so there is nothing to scroll; otherwise the
    /// view stops at the pasteboard's edge. Every way of moving the view goes through
    /// here, which is what makes the scrollbars and the gray area describe the same
    /// space: before, the wheel kept going far past where the scrollbars ended.
    /// </summary>
    private Point ClampOrigin(Point origin, double scale)
    {
        if (Document is not { } doc || doc.WidthDots <= 0 || doc.HeightDots <= 0 ||
            Bounds.Width <= RulerSize || Bounds.Height <= RulerSize)
        {
            return origin;
        }

        (int mx, int my) = PasteboardDots(doc);
        return new Point(
            ClampAxis(origin.X, doc.WidthDots, mx, Bounds.Width),
            ClampAxis(origin.Y, doc.HeightDots, my, Bounds.Height));

        double ClampAxis(double start, int size, int margin, double bound)
        {
            double viewport = bound - RulerSize;
            double extent = (size + 2 * margin) * scale;
            double atStart = RulerSize + margin * scale;
            return extent <= viewport
                ? atStart + (viewport - extent) / 2
                : Math.Clamp(start, atStart - (extent - viewport), atStart);
        }
    }

    /// <summary>Returns to the auto-fit view (Ctrl+0).</summary>
    public void ResetView()
    {
        _userScale = null;
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Current zoom: screen pixels per printer dot (1 = 100%).</summary>
    public double GetZoom() => GetTransform().Scale;

    /// <summary>Multiplies the zoom, keeping the viewport center stationary.</summary>
    public void ZoomBy(double factor) => ZoomAt(ViewportCenter(), factor);

    /// <summary>Sets an absolute zoom, keeping the viewport center stationary.</summary>
    public void SetZoom(double scale)
    {
        double current = GetTransform().Scale;
        if (current > 0)
        {
            ZoomAt(ViewportCenter(), scale / current);
        }
    }

    /// <summary>
    /// Frames the current selection, or the whole label when nothing is selected.
    ///
    /// Earns its place on a dense design, which is what real labels are: picking a field
    /// out of a list of sixty and then hunting for it on a fitted view is two problems
    /// where there should be one.
    ///
    /// The zoom is capped rather than filling the viewport with whatever was picked. A
    /// single thin line would otherwise scale to something enormous, which tells you
    /// nothing about where it sits; stopping at a readable magnification keeps its
    /// surroundings in view, which is the reason for looking.
    /// </summary>
    public void ZoomToSelection()
    {
        if (Document is not { } doc || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        Element[] items = Selection?.Items.ToArray() ?? [];
        DotRect area;
        if (items.Length == 0)
        {
            area = new DotRect(0, 0, doc.WidthDots, doc.HeightDots);
        }
        else
        {
            DotRect[] rects = items.Select(_bounds.GetBounds).ToArray();
            int left = rects.Min(r => r.X);
            int top = rects.Min(r => r.Y);
            area = new DotRect(
                left,
                top,
                Math.Max(rects.Max(r => r.X + r.Width) - left, 1),
                Math.Max(rects.Max(r => r.Y + r.Height) - top, 1));
        }

        double viewWidth = Bounds.Width - RulerSize - 2 * FitGap;
        double viewHeight = Bounds.Height - RulerSize - 2 * FitGap;
        if (viewWidth <= 0 || viewHeight <= 0)
        {
            return;
        }

        // A margin of the framed size, so the thing you asked for is not pressed against
        // the edges of the viewport with no context around it.
        double margin = 0.15;
        double scale = Math.Min(
            viewWidth / (area.Width * (1 + 2 * margin)),
            viewHeight / (area.Height * (1 + 2 * margin)));
        scale = Math.Clamp(scale, 0.05, 8);

        EnsureExplicitTransform();
        _userScale = scale;
        _viewOrigin = ClampOrigin(new Point(
            RulerSize + FitGap + (viewWidth - area.Width * scale) / 2 - area.X * scale,
            RulerSize + FitGap + (viewHeight - area.Height * scale) / 2 - area.Y * scale), scale);

        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private Point ViewportCenter() =>
        new((RulerSize + Bounds.Width) / 2, (RulerSize + Bounds.Height) / 2);

    /// <summary>Maps a dot-space position to control coordinates under the current
    /// view transform. Used by tooling and headless tests to aim pointer input.</summary>
    public Point DotsToView(double x, double y)
    {
        var (scale, origin) = GetTransform();
        return new Point(origin.X + x * scale, origin.Y + y * scale);
    }

    public Point? ViewToLabel(Point position)
    {
        if (Document is not { } doc || position.X < RulerSize || position.Y < RulerSize ||
            !new Rect(Bounds.Size).Contains(position))
        {
            return null;
        }

        var (scale, origin) = GetTransform();
        var dots = new Point((position.X - origin.X) / scale, (position.Y - origin.Y) / scale);
        return dots.X >= 0 && dots.Y >= 0 && dots.X < doc.WidthDots && dots.Y < doc.HeightDots
            ? dots
            : null;
    }

    /// <summary>Extent, viewport, and offset of one scroll axis, in screen pixels.
    /// The extent is the label plus that axis's pasteboard margin on both sides.</summary>
    public readonly record struct ScrollAxisInfo(double Extent, double Viewport, double Offset);

    public (ScrollAxisInfo Horizontal, ScrollAxisInfo Vertical) GetScrollInfo()
    {
        if (Document is not { } doc || doc.WidthDots <= 0 || doc.HeightDots <= 0)
        {
            return (default, default);
        }

        var (scale, origin) = GetTransform();
        (int marginX, int marginY) = PasteboardDots(doc);
        double mx = marginX * scale;
        double my = marginY * scale;

        var horizontal = new ScrollAxisInfo(
            doc.WidthDots * scale + 2 * mx,
            Math.Max(Bounds.Width - RulerSize, 0),
            RulerSize - origin.X + mx);
        var vertical = new ScrollAxisInfo(
            doc.HeightDots * scale + 2 * my,
            Math.Max(Bounds.Height - RulerSize, 0),
            RulerSize - origin.Y + my);
        return (horizontal, vertical);
    }

    /// <summary>Moves the view so the given offsets (same space as
    /// <see cref="GetScrollInfo"/>) land at the viewport start. Called by the scrollbars.</summary>
    public void SetScrollOffsets(double offsetX, double offsetY)
    {
        if (Document is not { } doc)
        {
            return;
        }

        EnsureExplicitTransform();
        double scale = _userScale!.Value;
        (int mx, int my) = PasteboardDots(doc);
        _viewOrigin = ClampOrigin(
            new Point(RulerSize + mx * scale - offsetX, RulerSize + my * scale - offsetY), scale);
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Captures the current transform so zoom/pan can start from it: the fit
    /// when there is no explicit one yet, and otherwise the explicit one as clamped to
    /// the current size, since a resize can have moved the pasteboard's edge.</summary>
    private void EnsureExplicitTransform()
    {
        (double scale, Point origin) = GetTransform();
        _userScale = scale;
        _viewOrigin = origin;
    }

    private void ZoomAt(Point pivot, double factor)
    {
        EnsureExplicitTransform();
        double oldScale = _userScale!.Value;
        double newScale = Math.Clamp(oldScale * factor, 0.05, 40);
        double ratio = newScale / oldScale;

        // Keep the point under the cursor stationary while scaling, as far as the
        // pasteboard allows.
        _viewOrigin = ClampOrigin(new Point(
            pivot.X - (pivot.X - _viewOrigin.X) * ratio,
            pivot.Y - (pivot.Y - _viewOrigin.Y) * ratio), newScale);
        _userScale = newScale;
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        Point position = e.GetPosition(this);

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            ZoomAt(position, e.Delta.Y > 0 ? 1.15 : 1 / 1.15);
        }
        else
        {
            EnsureExplicitTransform();
            const double step = 40;
            double dx = (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? e.Delta.Y : e.Delta.X) * step;
            double dy = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0 : e.Delta.Y * step;
            _viewOrigin = ClampOrigin(new Point(_viewOrigin.X + dx, _viewOrigin.Y + dy), _userScale!.Value);
            InvalidateVisual();
            ViewChanged?.Invoke(this, EventArgs.Empty);
        }

        e.Handled = true;
    }

    private void RenderCanvas(DrawingContext context)
    {
        context.FillRectangle(SurfaceThemeBrush(), new Rect(Bounds.Size));

        var doc = Document;
        if (doc is null)
        {
            return;
        }

        var (scale, origin) = GetTransform();
        var labelRect = new Rect(origin.X, origin.Y, doc.WidthDots * scale, doc.HeightDots * scale);

        // Crisp printer dots when at or above 1:1; smooth only when downscaling.
        // (Bilinear upscaling of the 1-bit label is what makes text look blurry.)
        // Applying render options invalidates the visual, which is illegal inside the
        // render pass, so the change is posted to run right after it.
        BitmapInterpolationMode interpolation = scale >= 1
            ? BitmapInterpolationMode.None
            : BitmapInterpolationMode.HighQuality;
        if (interpolation != _interpolation)
        {
            _interpolation = interpolation;
            Avalonia.Threading.Dispatcher.UIThread.Post(
                () => RenderOptions.SetBitmapInterpolationMode(this, interpolation),
                Avalonia.Threading.DispatcherPriority.Background);
        }

        if (GesturePreview is null) context.FillRectangle(Brushes.White, labelRect);

        if (!DrawGesturePreview(context, scale, origin, labelRect) && Underlay is { } underlay)
        {
            // A pasteboard-expanded underlay carries off-label content; draw it over
            // the full expanded area, then wash everything outside the label with a
            // translucent surface tint so that content reads as "will not print".
            double um = UnderlayMarginDots * scale;
            Rect dest = um > 0 ? labelRect.Inflate(um) : labelRect;
            context.DrawImage(underlay, new Rect(underlay.Size), dest);

            if (um > 0)
            {
                IBrush dim = IsDark ? DarkDimBrush : DimBrush;
                context.FillRectangle(dim, new Rect(dest.X, dest.Y, dest.Width, labelRect.Y - dest.Y));
                context.FillRectangle(dim, new Rect(dest.X, labelRect.Bottom, dest.Width, dest.Bottom - labelRect.Bottom));
                context.FillRectangle(dim, new Rect(dest.X, labelRect.Y, labelRect.X - dest.X, labelRect.Height));
                context.FillRectangle(dim, new Rect(labelRect.Right, labelRect.Y, dest.Right - labelRect.Right, labelRect.Height));
            }
        }

        // Die-cut corners. The removed material gets the same translucent wash as the
        // pasteboard, deliberately veiling rather than erasing: content that landed in a
        // cut corner is exactly what the radius exists to reveal, so hiding it would
        // defeat the feature.
        double cornerPx = doc.CornerRadiusDots * scale;
        if (cornerPx > 0.5)
        {
            context.DrawGeometry(
                IsDark ? DarkDimBrush : DimBrush, null, CornerCutGeometry(labelRect, cornerPx));
            context.DrawRectangle(null, LabelBorderPen, labelRect.Inflate(0.5), cornerPx, cornerPx);
        }
        else
        {
            context.DrawRectangle(null, LabelBorderPen, labelRect.Inflate(0.5));
        }

        // The design grid, under everything that matters and light enough to read
        // through. Skipped once the lines would be closer than a few pixels: a grey wash
        // is not a grid, and at that zoom it tells nobody anything.
        if (DesignGrid.IsEnabled(doc))
        {
            double pitchPx = doc.GridPitchMm * doc.Dpmm * scale;
            if (pitchPx >= 4)
            {
                IPen gridPen = IsDark ? DarkGridPen : GridPen;
                foreach (int x in DesignGrid.Lines(doc, doc.WidthDots))
                {
                    double px = Math.Round(origin.X + x * scale) + 0.5;
                    context.DrawLine(gridPen, new Point(px, labelRect.Y), new Point(px, labelRect.Bottom));
                }

                foreach (int y in DesignGrid.Lines(doc, doc.HeightDots))
                {
                    double py = Math.Round(origin.Y + y * scale) + 0.5;
                    context.DrawLine(gridPen, new Point(labelRect.X, py), new Point(labelRect.Right, py));
                }
            }
        }

        DrawPrinterDotGrid(context, doc, scale, origin, labelRect);

        // Placement warnings keep their styling when the optional outlines are on.
        foreach (Element element in doc.Elements.Where(el => el.IsVisible))
        {
            DotRect b = _bounds.GetBounds(element);
            PlacementStatus status =
                ElementPlacement.Classify(element, b, doc);
            if (status == PlacementStatus.Inside && !ShowElementOutlines)
            {
                continue;
            }

            Pen pen = status switch
            {
                PlacementStatus.Inside => ElementOutlinePen,
                PlacementStatus.Suppressed => SuppressedPen,
                _ => WarnPen,
            };
            context.DrawRectangle(null, pen, new Rect(
                origin.X + b.X * scale,
                origin.Y + b.Y * scale,
                Math.Max(b.Width * scale, 4),
                Math.Max(b.Height * scale, 4)));
        }

        // The blank a selected symbol needs around it, so the rule is visible while it is
        // being laid out rather than only reported after the fact.
        if (doc.CheckQuietZones && Selection is { Count: > 0 } zoneSelection)
        {
            foreach (Element element in zoneSelection.Items.Where(QuietZone.Applies))
            {
                QuietZoneMargin margin = QuietZone.For(element);
                if (margin.IsEmpty)
                {
                    continue;
                }

                DotRect zone = QuietZone.Area(element, _bounds);
                bool crowded = QuietZoneChecker.IsCrowded(doc, element);
                context.DrawRectangle(null, crowded ? QuietZoneWarnPen : QuietZonePen, new Rect(
                    origin.X + zone.X * scale,
                    origin.Y + zone.Y * scale,
                    Math.Max(zone.Width * scale, 4),
                    Math.Max(zone.Height * scale, 4)));
            }
        }

        // What a click would take. Suppressed while a gesture is running, when the answer
        // is whatever is being dragged rather than whatever happens to be under the
        // pointer, and on anything already selected, which has an outline of its own.
        if (_hover is { } hovered &&
            !_dragging && !_resizing && !_rotating && !_marquee &&
            doc.Elements.Contains(hovered) &&
            Selection?.Contains(hovered) != true)
        {
            DotRect h = _bounds.GetBounds(hovered);
            context.DrawRectangle(null, HoverPen, new Rect(
                origin.X + h.X * scale,
                origin.Y + h.Y * scale,
                Math.Max(h.Width * scale, 4),
                Math.Max(h.Height * scale, 4)));
        }

        if (Selection is { Count: > 0 } selection)
        {
            bool singleGesture = selection.Count == 1 && (_resizing || _rotating);

            foreach (Element element in selection.Items)
            {
                if (!doc.Elements.Contains(element))
                {
                    continue;
                }

                // During a resize the outline is the pointer-true gesture rect, so the
                // dragged handle stays under the cursor even while the content snaps.
                if (singleGesture && _resizing && element == selection.Primary)
                {
                    var gesture = new Rect(
                        origin.X + _gestureX * scale,
                        origin.Y + _gestureY * scale,
                        Math.Max(_gestureW * scale, 4),
                        Math.Max(_gestureH * scale, 4));

                    context.DrawRectangle(null, SelectionPen, gesture);
                    foreach ((_, Point center) in HandleCenters(gesture))
                    {
                        DrawHandle(context, center);
                    }

                    DrawReadout(context, $"{_candidateWidth} x {_candidateHeight}",
                        new Point(gesture.Right + 8, gesture.Bottom + 8));
                    continue;
                }

                // Lines show their snapped bounds; other outlines follow the pointer.
                if (singleGesture && _rotating && element == selection.Primary)
                {
                    if (_rotateStops == 2)
                    {
                        DotRect actual = _bounds.GetBounds(element);
                        var preview = new Rect(origin.X + actual.X * scale, origin.Y + actual.Y * scale,
                            actual.Width * scale, actual.Height * scale);
                        context.DrawRectangle(null, SelectionPen, preview);
                        DrawReadout(context, $"{OrientationDegrees(FieldRotation.Get(element))}°",
                            new Point(preview.Right + 8, preview.Top - 24));
                        continue;
                    }

                    var start = new Rect(
                        origin.X + _rotateStartBounds.X * scale,
                        origin.Y + _rotateStartBounds.Y * scale,
                        Math.Max(_rotateStartBounds.Width * scale, 4),
                        Math.Max(_rotateStartBounds.Height * scale, 4));
                    var center = new Point(
                        origin.X + _rotateCenterDots.X * scale,
                        origin.Y + _rotateCenterDots.Y * scale);

                    double radians = (_rotateVisualDeg - _rotateStartDeg) * Math.PI / 180.0;
                    Matrix matrix =
                        Matrix.CreateTranslation(-center.X, -center.Y) *
                        Matrix.CreateRotation(radians) *
                        Matrix.CreateTranslation(center.X, center.Y);
                    using (context.PushTransform(matrix))
                    {
                        context.DrawRectangle(null, SelectionPen, start);
                    }

                    DrawReadout(context, $"{Math.Round(((_rotateVisualDeg % 360) + 360) % 360)}°",
                        new Point(center.X + 14, start.Top - 34));
                    continue;
                }

                DotRect bounds = _bounds.GetBounds(element);
                var rect = new Rect(
                    origin.X + bounds.X * scale,
                    origin.Y + bounds.Y * scale,
                    Math.Max(bounds.Width * scale, 4),
                    Math.Max(bounds.Height * scale, 4));

                Rect chrome = SelectionChromeRect(rect);
                context.DrawRectangle(null, SelectionPen, chrome);

                if (selection.Count == 1 && !_dragging && !_resizing && !_rotating &&
                    !element.IsLocked)
                {
                    if (HandlesFit(rect))
                    {
                        foreach ((_, Point center) in HandleCenters(chrome))
                        {
                            DrawHandle(context, center);
                        }
                    }

                    // Rotation handle: a circle tethered above the selection. Only where a
                    // quarter turn means something, which is FieldRotation's answer and not
                    // this control's to re-derive: a box drawn at 90 degrees is byte for byte
                    // the box drawn at 0, so a handle offering it would be a lie. A line and
                    // a diagonal DO turn, they just say so in another property, which is why
                    // this asks CanRotate and not Applies.
                    if (FieldRotation.CanRotate(element))
                    {
                        Point rot = RotationHandleCenter(chrome);
                        context.DrawLine(SelectionPen, new Point(chrome.Center.X, chrome.Top), rot);
                        context.DrawEllipse(
                            Brushes.White, SelectionPen, rot, HandleSize / 2 + 1, HandleSize / 2 + 1);
                    }
                }
            }

            if (selection.Count > 1 && SelectionScreenRect() is { } combined)
            {
                if (_resizing)
                {
                    combined = new Rect(origin.X + _gestureX * scale, origin.Y + _gestureY * scale,
                        Math.Max(_gestureW * scale, 4), Math.Max(_gestureH * scale, 4));
                    string note = _selectionScale?.Constrained > 0 ? " (some sizes constrained)" : string.Empty;
                    DrawReadout(context, $"{_candidateWidth} x {_candidateHeight}{note}",
                        new Point(combined.Right + 8, combined.Bottom + 8));
                }
                Rect combinedChrome = SelectionChromeRect(combined);
                context.DrawRectangle(null, SelectionPen, combinedChrome);
                if (!_dragging && (HandlesFit(combined) || _resizing))
                    foreach ((_, Point center) in HandleCenters(combinedChrome)) DrawHandle(context, center);
            }
        }

        if (_marquee)
        {
            context.DrawRectangle(null, CurrentMarquee().Crossing ? GhostPen : SelectionPen, MarqueeRect());
        }

        DrawGuides(context, doc, scale, origin);
        DrawSpacing(context, doc, scale, origin);
        DrawRulers(context, doc, scale, origin);
    }

    private void DrawPrinterDotGrid(DrawingContext context, LabelDocument doc, double scale, Point origin, Rect labelRect)
    {
        if (!ShowPrinterDotGrid || scale < 8) return;

        // Enumerate only visible dots: a large label can extend far beyond the viewport.
        Rect visible = labelRect.Intersect(new Rect(RulerSize, RulerSize,
            Math.Max(0, Bounds.Width - RulerSize), Math.Max(0, Bounds.Height - RulerSize)));
        if (visible.Width <= 0 || visible.Height <= 0) return;

        int firstX = Math.Max(1, (int)Math.Ceiling((visible.Left - origin.X) / scale));
        int lastX = Math.Min(doc.WidthDots - 1, (int)Math.Floor((visible.Right - origin.X) / scale));
        int firstY = Math.Max(1, (int)Math.Ceiling((visible.Top - origin.Y) / scale));
        int lastY = Math.Min(doc.HeightDots - 1, (int)Math.Floor((visible.Bottom - origin.Y) / scale));
        using (context.PushClip(visible))
        {
            for (int x = firstX; x <= lastX; x++)
            {
                double px = Math.Round(origin.X + x * scale) + 0.5;
                context.DrawLine(PrinterDotGridPen, new Point(px, visible.Top), new Point(px, visible.Bottom));
            }
            for (int y = firstY; y <= lastY; y++)
            {
                double py = Math.Round(origin.Y + y * scale) + 0.5;
                context.DrawLine(PrinterDotGridPen, new Point(visible.Left, py), new Point(visible.Right, py));
            }
        }
    }

    /// <summary>Permanent guides, the snap highlight, and the transient ruler-press
    /// guide. Drawn over the content (guides are chrome) but under the rulers.</summary>
    private void DrawGuides(DrawingContext context, LabelDocument doc, double scale, Point origin)
    {
        for (int i = 0; i < doc.VerticalGuides.Count; i++)
        {
            bool deleting = _dragGuideAxis == GuideAxis.Vertical && _dragGuideIndex == i && _dragGuideDelete;
            double x = origin.X + doc.VerticalGuides[i] * scale;
            context.DrawLine(deleting ? DeleteGuidePen : GuidePen,
                new Point(x, RulerSize), new Point(x, Bounds.Height));
        }

        for (int i = 0; i < doc.HorizontalGuides.Count; i++)
        {
            bool deleting = _dragGuideAxis == GuideAxis.Horizontal && _dragGuideIndex == i && _dragGuideDelete;
            double y = origin.Y + doc.HorizontalGuides[i] * scale;
            context.DrawLine(deleting ? DeleteGuidePen : GuidePen,
                new Point(RulerSize, y), new Point(Bounds.Width, y));
        }

        // Snap feedback: the target line the dragged selection just aligned with.
        if (_snapX is { } snapX)
        {
            double x = origin.X + snapX * scale;
            context.DrawLine(SnapPen, new Point(x, RulerSize), new Point(x, Bounds.Height));
        }

        if (_snapY is { } snapY)
        {
            double y = origin.Y + snapY * scale;
            context.DrawLine(SnapPen, new Point(RulerSize, y), new Point(Bounds.Width, y));
        }

        if (_tempGuideAxis == GuideAxis.Vertical)
        {
            double x = origin.X + _tempGuideDots * scale;
            context.DrawLine(TempGuidePen, new Point(x, RulerSize), new Point(x, Bounds.Height));
            DrawReadout(context, CmText(_tempGuideDots, doc), new Point(x + 6, RulerSize + 6));
        }
        else if (_tempGuideAxis == GuideAxis.Horizontal)
        {
            double y = origin.Y + _tempGuideDots * scale;
            context.DrawLine(TempGuidePen, new Point(RulerSize, y), new Point(Bounds.Width, y));
            DrawReadout(context, CmText(_tempGuideDots, doc), new Point(RulerSize + 6, y + 6));
        }

        // A guide being repositioned gets the same cm readout at the pointer.
        if (_dragGuideAxis != GuideAxis.None && !_dragGuideDelete && _pointerPosition is { } p)
        {
            int dots = _dragGuideAxis == GuideAxis.Vertical
                ? doc.VerticalGuides[_dragGuideIndex]
                : doc.HorizontalGuides[_dragGuideIndex];
            DrawReadout(context, CmText(dots, doc), new Point(p.X + 12, p.Y + 12));
        }
    }

    private void DrawSpacing(DrawingContext context, LabelDocument doc, double scale, Point origin)
    {
        foreach (SpacingGap gap in _spacingGaps)
        {
            Point a = gap.Horizontal
                ? new Point(origin.X + gap.Start * scale, origin.Y + gap.Cross * scale)
                : new Point(origin.X + gap.Cross * scale, origin.Y + gap.Start * scale);
            Point b = gap.Horizontal
                ? new Point(origin.X + gap.End * scale, a.Y)
                : new Point(a.X, origin.Y + gap.End * scale);
            Vector tick = gap.Horizontal ? new Vector(0, 3) : new Vector(3, 0);
            context.DrawLine(SnapPen, a, b);
            context.DrawLine(SnapPen, a - tick, a + tick);
            context.DrawLine(SnapPen, b - tick, b + tick);
            var text = new FormattedText(CmText(gap.Dots, doc),
                System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                Typeface.Default, 12, SnapPen.Brush);
            double x = gap.Horizontal ? (a.X + b.X - text.Width) / 2 : a.X + 6;
            double y = gap.Horizontal ? a.Y - text.Height - 4 : (a.Y + b.Y - text.Height) / 2;
            x = Math.Clamp(x, RulerSize + 4, Math.Max(RulerSize + 4, Bounds.Width - text.Width - 4));
            y = Math.Clamp(y, RulerSize + 4, Math.Max(RulerSize + 4, Bounds.Height - text.Height - 4));
            context.FillRectangle(IsDark ? DarkRulerBrush : Brushes.White,
                new Rect(x - 2, y - 1, text.Width + 4, text.Height + 2));
            context.DrawText(text, new Point(x, y));
        }
    }

    private static string CmText(double dots, LabelDocument doc) =>
        (dots / (doc.Dpmm * 10.0)).ToString("0.###",
            System.Globalization.CultureInfo.InvariantCulture) + " cm";

    /// <summary>Centimeter-labeled rulers pinned along the top and left edges. All mapping goes
    /// through dpmm (x = origin + mm * dpmm * scale) so a density change re-scales the
    /// ruler, never the other way around. The white band marks the label's extent and
    /// the thin accent lines mirror the pointer.</summary>
    private void DrawRulers(DrawingContext context, LabelDocument doc, double scale, Point origin)
    {
        IBrush band = IsDark ? DarkRulerBrush : RulerBrush;
        IBrush extent = IsDark ? DarkRulerExtentBrush : RulerExtentBrush;
        Pen tick = IsDark ? DarkRulerTickPen : RulerTickPen;
        IBrush text = IsDark ? DarkRulerTextBrush : RulerTextBrush;

        context.FillRectangle(band, new Rect(0, 0, Bounds.Width, RulerSize));
        context.FillRectangle(band, new Rect(0, 0, RulerSize, Bounds.Height));

        // Label extent highlight inside each band.
        double x0 = Math.Max(origin.X, RulerSize);
        double x1 = Math.Min(origin.X + doc.WidthDots * scale, Bounds.Width);
        if (x1 > x0)
        {
            context.FillRectangle(extent, new Rect(x0, 0, x1 - x0, RulerSize));
        }

        double y0 = Math.Max(origin.Y, RulerSize);
        double y1 = Math.Min(origin.Y + doc.HeightDots * scale, Bounds.Height);
        if (y1 > y0)
        {
            context.FillRectangle(extent, new Rect(0, y0, RulerSize, y1 - y0));
        }

        double pxPerMm = doc.Dpmm * scale;
        if (pxPerMm > 0)
        {
            (double major, double minor) = RulerSteps(pxPerMm);
            DrawRulerAxis(context, tick, text, major, minor, pxPerMm, origin.X, Bounds.Width, horizontal: true);
            DrawRulerAxis(context, tick, text, major, minor, pxPerMm, origin.Y, Bounds.Height, horizontal: false);
        }

        // Guide markers: a short teal tick at each guide position, so guides can be
        // found (and grabbed) even when scrolled out of view vertically.
        foreach (int guide in doc.VerticalGuides)
        {
            double gx = origin.X + guide * scale;
            if (gx >= RulerSize)
            {
                context.DrawLine(GuidePen, new Point(gx, RulerSize - 7), new Point(gx, RulerSize));
            }
        }

        foreach (int guide in doc.HorizontalGuides)
        {
            double gy = origin.Y + guide * scale;
            if (gy >= RulerSize)
            {
                context.DrawLine(GuidePen, new Point(RulerSize - 7, gy), new Point(RulerSize, gy));
            }
        }

        // Pointer markers.
        if (_pointerPosition is { } p)
        {
            if (p.X >= RulerSize)
            {
                context.DrawLine(CursorMarkerPen, new Point(p.X, 0), new Point(p.X, RulerSize));
            }

            if (p.Y >= RulerSize)
            {
                context.DrawLine(CursorMarkerPen, new Point(0, p.Y), new Point(RulerSize, p.Y));
            }
        }

        // Corner box with the unit, and hairlines separating the bands from the canvas.
        context.FillRectangle(band, new Rect(0, 0, RulerSize, RulerSize));
        var unit = RulerLabel(null, text);
        unit.Draw(context, new Point(
            (RulerSize - unit.Width) / 2, (RulerSize - unit.Height) / 2));

        context.DrawLine(tick, new Point(0, RulerSize + 0.5), new Point(Bounds.Width, RulerSize + 0.5));
        context.DrawLine(tick, new Point(RulerSize + 0.5, 0), new Point(RulerSize + 0.5, Bounds.Height));
    }

    /// <summary>Tick steps in mm adapted to the zoom: labeled major ticks stay at least
    /// ~34px apart, minor ticks subdivide by 5 (or 2) while they stay readable.</summary>
    private static (double Major, double Minor) RulerSteps(double pxPerMm)
    {
        ReadOnlySpan<double> steps = [1, 2, 5, 10, 20, 50, 100, 200, 500];
        double major = steps[^1];
        foreach (double step in steps)
        {
            if (step * pxPerMm >= 34)
            {
                major = step;
                break;
            }
        }

        double minor = major * pxPerMm / 5 >= 6 ? major / 5
            : major * pxPerMm / 2 >= 6 ? major / 2
            : major;
        return (major, minor);
    }

    private void DrawRulerAxis(
        DrawingContext context, Pen tick, IBrush text,
        double major, double minor, double pxPerMm,
        double originPx, double limitPx, bool horizontal)
    {
        double firstMm = Math.Floor((RulerSize - originPx) / pxPerMm / minor) * minor;
        for (double mm = firstMm; ; mm += minor)
        {
            double px = Math.Round(originPx + mm * pxPerMm) + 0.5;
            if (px > limitPx)
            {
                break;
            }

            if (px < RulerSize)
            {
                continue;
            }

            bool isMajor = Math.Abs(mm / major - Math.Round(mm / major)) < 1e-6;
            double len = isMajor ? 9 : 4;

            if (horizontal)
            {
                context.DrawLine(tick, new Point(px, RulerSize - len), new Point(px, RulerSize));
            }
            else
            {
                context.DrawLine(tick, new Point(RulerSize - len, px), new Point(RulerSize, px));
            }

            if (isMajor)
            {
                var label = RulerLabel(mm, text);
                label.Draw(context, horizontal
                    ? new Point(px + 2, 1)
                    : new Point(2, px + 1));
            }
        }
    }

    /// <summary>The area a die cut removes: the label rectangle minus its rounded form,
    /// which leaves the four corner slivers.</summary>
    private Geometry CornerCutGeometry(Rect rect, double radius)
    {
        if (_cornerCut is not null && _cornerCutRect == rect && _cornerCutRadius == radius)
        {
            return _cornerCut;
        }

        _cornerCut = new CombinedGeometry(
            GeometryCombineMode.Exclude,
            new RectangleGeometry(rect),
            new RectangleGeometry(rect) { RadiusX = radius, RadiusY = radius });
        _cornerCutRect = rect;
        _cornerCutRadius = radius;
        return _cornerCut;
    }

    /// <summary>The band on screen. The anchor is kept in dots and converted here, so the
    /// view panning under a marquee (which is what auto-pan does) moves the band with the
    /// label rather than leaving its corner pinned to a screen position the label has since
    /// slid away from.</summary>
    private Rect MarqueeRect()
    {
        var (scale, origin) = GetTransform();
        double startX = _marqueeStartDots.X * scale + origin.X;
        double startY = _marqueeStartDots.Y * scale + origin.Y;
        return new Rect(
            Math.Min(startX, _marqueeCurrent.X),
            Math.Min(startY, _marqueeCurrent.Y),
            Math.Abs(_marqueeCurrent.X - startX),
            Math.Abs(_marqueeCurrent.Y - startY));
    }

    private Rect? SelectionScreenRect()
    {
        if (Selection is not { Count: > 0 } selection || Document is not { } doc ||
            selection.Items.Any(e => !doc.Elements.Contains(e))) return null;
        if (selection.Count == 1 ? selection.Primary!.IsLocked : !SelectionScale.CanStart(doc, selection.Items))
            return null;

        var (scale, origin) = GetTransform();
        DotRect bounds = SelectionScale.GetBounds(selection.Items);
        return new Rect(
            origin.X + bounds.X * scale,
            origin.Y + bounds.Y * scale,
            Math.Max(bounds.Width * scale, 4),
            Math.Max(bounds.Height * scale, 4));
    }

    /// <summary>Corner handles resize proportionally; edge-midpoint handles resize one axis.</summary>
    /// <summary>Whether a selection has room for its handles. Both sides have to be under the
    /// threshold before they go: a long thin line is not hidden by handles sitting along it,
    /// and losing them would leave no way to resize it.</summary>
    private static bool HandlesFit(Rect r) =>
        r.Width >= HandlesMinPx || r.Height >= HandlesMinPx;

    private static IEnumerable<(ResizeHandle Handle, Point Center)> HandleCenters(Rect r)
    {
        yield return (ResizeHandle.TopLeft, r.TopLeft);
        yield return (ResizeHandle.Top, new Point(r.Center.X, r.Top));
        yield return (ResizeHandle.TopRight, r.TopRight);
        yield return (ResizeHandle.Right, new Point(r.Right, r.Center.Y));
        yield return (ResizeHandle.BottomRight, r.BottomRight);
        yield return (ResizeHandle.Bottom, new Point(r.Center.X, r.Bottom));
        yield return (ResizeHandle.BottomLeft, r.BottomLeft);
        yield return (ResizeHandle.Left, new Point(r.Left, r.Center.Y));
    }

    /// <summary>Selection frame inflated by <see cref="SelectionFramePadding"/> so drawn
    /// borders and handles clear ink edges while drawing, hit-testing and hover cursor agree.</summary>
    private static Rect SelectionChromeRect(Rect inkRect) => inkRect.Inflate(SelectionFramePadding);

    /// <summary>Slightly larger than the drawn handle so it is easy to grab.</summary>
    private static Rect GrabRect(Point center)
    {
        const double grab = HandleSize + 8;
        return new Rect(center.X - grab / 2, center.Y - grab / 2, grab, grab);
    }

    private static Point RotationHandleCenter(Rect r) => new(r.Center.X, r.Top - 22);

    private static void DrawHandle(DrawingContext context, Point center)
    {
        var rect = new Rect(
            center.X - HandleSize / 2, center.Y - HandleSize / 2, HandleSize, HandleSize);
        context.DrawRectangle(Brushes.White, SelectionPen, rect);
    }

    /// <summary>Small blue readout (size or angle) next to the active gesture.</summary>
    private static void DrawReadout(DrawingContext context, string text, Point position)
    {
        var formatted = new FormattedText(
            text,
            System.Globalization.CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            Typeface.Default,
            13,
            AccentBrush);
        context.DrawText(formatted, position);
    }

    private static StandardCursorType HandleCursor(ResizeHandle handle) => handle switch
    {
        ResizeHandle.TopLeft => StandardCursorType.TopLeftCorner,
        ResizeHandle.Top => StandardCursorType.TopSide,
        ResizeHandle.TopRight => StandardCursorType.TopRightCorner,
        ResizeHandle.Right => StandardCursorType.RightSide,
        ResizeHandle.BottomRight => StandardCursorType.BottomRightCorner,
        ResizeHandle.Bottom => StandardCursorType.BottomSide,
        ResizeHandle.BottomLeft => StandardCursorType.BottomLeftCorner,
        ResizeHandle.Left => StandardCursorType.LeftSide,
        _ => StandardCursorType.Arrow,
    };

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();

        var doc = Document;
        var selection = Selection;
        if (doc is null || selection is null)
        {
            return;
        }

        var (scale, origin) = GetTransform();
        Point p = e.GetPosition(this);

        // Middle button pans the view, and so does a left drag with Space held; neither
        // ever touches the selection.
        if (e.GetCurrentPoint(this).Properties.IsMiddleButtonPressed || _spaceHeld)
        {
            EnsureExplicitTransform();
            _panning = true;
            _panLast = p;
            Cursor = SharedCursor(StandardCursorType.SizeAll);
            e.Pointer.Capture(this);
            return;
        }

        double dotX = (p.X - origin.X) / scale;
        double dotY = (p.Y - origin.Y) / scale;
        PointerPointProperties pointerProps = e.GetCurrentPoint(this).Properties;

        // Ruler presses: holding the left button shows a transient guide that follows
        // the pointer (gone on release); the right button opens the guide menu.
        bool onTopRuler = p.Y < RulerSize && p.X >= RulerSize;
        bool onLeftRuler = p.X < RulerSize && p.Y >= RulerSize;
        if (onTopRuler || onLeftRuler)
        {
            GuideAxis axis = onTopRuler ? GuideAxis.Vertical : GuideAxis.Horizontal;
            double dots = onTopRuler ? dotX : dotY;

            if (pointerProps.IsRightButtonPressed)
            {
                ShowRulerMenu(doc, axis, dots);
            }
            else if (pointerProps.IsLeftButtonPressed)
            {
                // Double click inserts a permanent guide right away; a single press
                // starts the transient guide that vanishes on release.
                if (e.ClickCount >= 2)
                {
                    InsertGuide(doc, axis, GuidePositionDots(doc, axis, dots));
                }
                else
                {
                    _tempGuideAxis = axis;
                    _tempGuideDots = dots;
                    e.Pointer.Capture(this);
                    InvalidateVisual();
                }
            }

            return;
        }

        // The ruler corner is dead space.
        if (p.X < RulerSize || p.Y < RulerSize)
        {
            return;
        }

        // Right-click. A guide within reach wins, since that menu is about something
        // small and specific that would otherwise be unreachable; anything else is a
        // question about the element under the pointer, or about the stock itself.
        if (pointerProps.IsRightButtonPressed)
        {
            if (IsPlacing)
            {
                return;
            }

            if (FindGuideAt(doc, p, scale, origin) is { } nearGuide)
            {
                ShowGuideMenu(doc, nearGuide.Axis, nearGuide.Index);
                return;
            }

            Element? underPointer = ElementAt(doc, dotX, dotY);

            // Right-clicking something that is not selected selects it first: the menu is
            // about what was pointed at, not about whatever happened to be selected.
            if (underPointer is not null && !selection.Contains(underPointer))
            {
                selection.Set(underPointer);
            }

            ContextMenuRequested?.Invoke(
                underPointer, (int)Math.Round(dotX), (int)Math.Round(dotY));
            e.Handled = true;
            return;
        }

        // Armed insert: wait for a click release or enough travel to begin drawing.
        if (IsPlacing)
        {
            _drawArmed = true;
            _drawPressPoint = p;
            _drawAnchorDots = new Point(Math.Round(dotX), Math.Round(dotY));
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        // Handles win over element hit-testing, otherwise grabbing the corner of a
        // small element would just re-select it.
        if (SelectionScreenRect() is { } selRect && selection.Primary is { } primary)
        {
            Rect chrome = SelectionChromeRect(selRect);
            if (selection.Count == 1 && FieldRotation.CanRotate(primary) &&
                GrabRect(RotationHandleCenter(chrome)).Contains(p))
            {
                DotRect b = _bounds.GetBounds(primary);
                _rotating = true;
                _rotateCenterDots = new Point(b.X + b.Width / 2.0, b.Y + b.Height / 2.0);
                _rotateStartPointerDeg = PointerAngleDeg(dotX, dotY);
                _rotateStartDeg = OrientationDegrees(FieldRotation.Get(primary));
                _rotateVisualDeg = _rotateStartDeg;
                _rotateStartBounds = b;
                _rotateStops = FieldRotation.Stops(primary);
                _rotateGestureStart = FieldRotation.Get(primary);
                _gestureBefore = ElementSnapshot.Capture([primary]);
                _gestureAdded.Clear();
                StartGesturePreview(GestureKind.Rotate, [primary], _gestureBefore);
                Cursor = SharedCursor(StandardCursorType.Hand);
                e.Pointer.Capture(this);
                InvalidateVisual();
                return;
            }

            foreach ((ResizeHandle kind, Point center) in HandleCenters(chrome))
            {
                if (!HandlesFit(selRect) || !GrabRect(center).Contains(p))
                {
                    continue;
                }

                _resizing = true;
                _resizePressPoint = p;
                _resizePointerMoved = false;
                _activeHandle = kind;
                _dragStartDots = new Point(dotX, dotY);
                _selectionScale = SelectionScale.Start(doc, selection.Items);
                IReadOnlyList<Element> resizing = _selectionScale?.Elements ?? [primary];
                _resizeStartBounds = _selectionScale?.StartBounds ?? _bounds.GetBounds(primary);
                _textResizeStart = primary is TextElement text && _selectionScale is null
                    ? ElementResizer.CaptureText(text) : null;
                _resizeStartX = primary.X;
                _resizeStartY = primary.Y;
                BuildSnapTargets(doc, resizing.ToHashSet());
                _candidateWidth = _resizeStartBounds.Width;
                _candidateHeight = _resizeStartBounds.Height;
                _gestureX = _resizeStartBounds.X;
                _gestureY = _resizeStartBounds.Y;
                _gestureW = _resizeStartBounds.Width;
                _gestureH = _resizeStartBounds.Height;
                _gestureBefore = _selectionScale?.Snapshot ?? ElementSnapshot.Capture([primary]);
                _gestureAdded.Clear();
                StartGesturePreview(GestureKind.Resize, resizing, _gestureBefore);
                e.Pointer.Capture(this);
                InvalidateVisual();
                return;
            }
        }

        // Grabbing a permanent guide to move it (or drop it on a ruler to delete).
        // The threshold is tight so elements stay the primary interaction.
        if (FindGuideAt(doc, p, scale, origin) is { } grabbed)
        {
            _dragGuideAxis = grabbed.Axis;
            _dragGuideIndex = grabbed.Index;
            _dragGuideStart = grabbed.Axis == GuideAxis.Vertical
                ? doc.VerticalGuides[grabbed.Index]
                : doc.HorizontalGuides[grabbed.Index];
            _dragGuidePointerStart = grabbed.Axis == GuideAxis.Vertical ? dotX : dotY;
            _dragGuideDelete = false;
            Cursor = SharedCursor(grabbed.Axis == GuideAxis.Vertical
                ? StandardCursorType.SizeWestEast
                : StandardCursorType.SizeNorthSouth);
            e.Pointer.Capture(this);
            InvalidateVisual();
            return;
        }

        bool additive = e.KeyModifiers.HasFlag(KeyModifiers.Control) ||
                        e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        // Alt picks the next element DOWN from the one selected, at the same point, and
        // wraps at the bottom. On the dense labels this is written for, the thing you want
        // is often under two others and there is no other way to reach it on the canvas.
        // An Alt press still arms a drag. If the pointer moves, the chosen field follows
        // it without snapping; if it stays put, the press was just a stack-selection click.
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt) && !additive)
        {
            List<Element> stack = ElementsAt(doc, dotX, dotY);
            if (stack.Count > 0)
            {
                // Step one below whatever is selected, wrapping at the bottom. The
                // selection is the whole state this needs: no remembered point, no
                // remembered index, and clicking a different stack starts at its top
                // because nothing selected is in it.
                int current = selection.Primary is { } chosen ? stack.IndexOf(chosen) : -1;
                Element reached = stack[current >= 0 ? (current + 1) % stack.Count : 0];

                // Alt is a bypass for what a click SELECTS, not a reason to leave a group
                // open behind it: landing outside the opened one closes it, exactly as a
                // plain click would, or the next ordinary click on that group would still
                // be picking one member out of it.
                LeaveGroupUnlessInside(reached);
                selection.Set(reached);
                _pressArmed = true;
                _pressPoint = p;
                _pressHit = reached;
                _pressPendingToggle = null;
                e.Pointer.Capture(this);
                InvalidateVisual();
                return;
            }
        }

        Element? hit = ElementAt(doc, dotX, dotY);
        LeaveGroupUnlessInside(hit);

        if (hit is null)
        {
            // Empty space: start a marquee; plain click also clears the selection.
            _marqueeSelection = selection.Items.ToArray();
            _marqueeAdditive = additive;
            if (!additive)
            {
                selection.Clear();
            }

            _enteredGroup = null;
            _marquee = true;
            _marqueeStartDots = new Point(dotX, dotY);
            _marqueeCurrent = p;
            e.Pointer.Capture(this);
            InvalidateVisual();
            return;
        }

        // Nothing moves and nothing is deselected on the press itself. The pointer has to
        // travel first (see PromoteToDrag), and until it does this is still a click.
        //
        // What the modifiers do here is the Illustrator and Figma rule, and it exists so
        // that Shift and Ctrl can mean one thing on a click and another on a drag (H11).
        // Adding to a selection is safe to do straight away, because a drag that follows
        // moves the whole selection and the user asked for this element to be in it.
        // REMOVING is not, because a press on something already selected is the ordinary
        // way to start dragging the group, so it waits for a release that never moved.
        _pressArmed = true;
        _pressPoint = p;
        _pressHit = hit;
        _pressPendingToggle = null;

        // A click takes the whole group, so everything below works on what the click takes
        // rather than on the one element under the pointer.
        IReadOnlyList<Element> picked = Picked(doc, hit, alone: false);

        if (!additive)
        {
            if (!picked.All(selection.Contains))
            {
                selection.SetMany(picked);
            }
        }
        else if (picked.All(selection.Contains))
        {
            _pressPendingToggle = picked;
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            TogglePicked(selection, picked);
        }
        else
        {
            // Ctrl on something not selected. Held through a drag it duplicates (H11), so
            // it must not change the selection until the release says it was a click.
            _pressPendingToggle = picked;
        }

        e.Pointer.Capture(this);
        InvalidateVisual();
    }

    /// <summary>The press turned out to be a grab: set up the drag it was always going to
    /// be. Separated from the press so everything here happens once the pointer has
    /// travelled, on the state the selection is in by then.</summary>
    /// <param name="duplicate">Ctrl was held as the pointer crossed the threshold, so the
    /// originals stay where they are and copies of them are what moves.</param>
    private void PromoteToDrag(
        LabelDocument doc, SelectionSet selection, double dotX, double dotY, bool duplicate)
    {
        _pressArmed = false;
        _pressPendingToggle = null;
        _axisLockX = false;
        _axisLockY = false;

        // What the drag has to move: the whole selection, or the pressed element alone when
        // a Ctrl-drag began on something outside it, which is what pressing there meant.
        // Locked elements sit out, and when that leaves nothing there is no drag at all.
        //
        // Settled BEFORE the copies below, because a copy made for a drag that cannot
        // happen stays in the document with nothing to move it and no undo step to take it
        // back out. Ctrl-dragging a locked element did exactly that.
        bool pressedAlone =
            duplicate && _pressHit is { } pressed && !selection.Contains(pressed);
        IEnumerable<Element> candidates = pressedAlone ? [_pressHit!] : selection.Items;
        List<Element> movable = [.. candidates.Where(el => !Groups.IsHeld(doc, el))];

        if (movable.Count == 0)
        {
            return;
        }

        // Ctrl held across the threshold copies instead of moving. The copies become the
        // selection, so the drag below moves them, the originals are left behind, and the
        // one undo step recorded on release covers both.
        if (duplicate)
        {
            List<Element> clones = ElementDuplicator.Clone(doc, movable);
            if (clones.Count > 0)
            {
                foreach (Element clone in clones)
                {
                    doc.Elements.Add(clone);
                }

                selection.SetMany(clones);
                _gestureAdded.AddRange(clones);
                _duplicated = true;
            }
        }

        // Drag the whole (unlocked part of the) selection together.
        _dragItems.Clear();
        foreach (Element element in selection.Items.Where(el => !Groups.IsHeld(doc, el)))
        {
            _dragItems.Add((element, element.X, element.Y));
        }

        if (_dragItems.Count == 0)
        {
            return;
        }

        _dragging = true;
        _dragStartDots = new Point(dotX, dotY);
        _dragDx = 0;
        _dragDy = 0;

        // Union of the dragged bounds, the box that snaps against guides.
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        foreach ((Element element, _, _) in _dragItems)
        {
            DotRect b = _bounds.GetBounds(element);
            minX = Math.Min(minX, b.X);
            minY = Math.Min(minY, b.Y);
            maxX = Math.Max(maxX, b.X + b.Width);
            maxY = Math.Max(maxY, b.Y + b.Height);
        }

        _dragStartBounds = new DotRect(minX, minY, maxX - minX, maxY - minY);
        _gestureBefore = ElementSnapshot.Capture(_dragItems.Select(i => i.Element));
        BuildSnapTargets(doc, _dragItems.Select(i => i.Element).ToHashSet());
        StartGesturePreview(GestureKind.Move, _dragItems.Select(i => i.Element).ToArray(), _gestureBefore);
    }

    /// <summary>Stops an unfinished draw when Escape is handled outside the canvas.</summary>
    public bool CancelPendingDraw() => (_drawArmed || _drawing) && CancelGesture();

    /// <summary>
    /// Escape mid-gesture: put the elements back the way they were when it started, take
    /// out anything it created, and record nothing. The gesture is over either way, so the
    /// pointer is released and every piece of gesture state is cleared, or the release that
    /// follows would commit a gesture that was cancelled.
    /// </summary>
    /// <returns>False when there was no gesture to cancel.</returns>
    private bool CancelGesture()
    {
        if (_dragGuideAxis != GuideAxis.None && Document is { } guideDoc)
        {
            IList<int> guides = _dragGuideAxis == GuideAxis.Vertical
                ? guideDoc.VerticalGuides : guideDoc.HorizontalGuides;
            guides[_dragGuideIndex] = _dragGuideStart;
            _dragGuideAxis = GuideAxis.None;
            _dragGuideDelete = false;
            Cursor = Cursor.Default;
            InvalidateVisual();
            return true;
        }

        if (_marquee)
        {
            EndMarquee(restoreSelection: true);
            return true;
        }

        if (_drawArmed || _drawing)
        {
            EndGestureState();
            DrawCancelled?.Invoke(this, EventArgs.Empty);
            InvalidateVisual();
            return true;
        }

        if (!_dragging && !_resizing && !_rotating && !_pressArmed)
        {
            return false;
        }

        if (_gestureBefore is { } before && Document is { } doc)
        {
            ElementSnapshot.Restore(before, doc.Elements);

            if (_gestureAdded.Count > 0)
            {
                foreach (Element added in _gestureAdded)
                {
                    doc.Elements.Remove(added);
                }

                Selection?.SetMany(
                    _dragItems.Select(i => i.Element).Where(el => !_gestureAdded.Contains(el)));
            }
        }

        bool wasGesturing = _dragging || _resizing || _rotating;
        EndGestureState();

        if (wasGesturing)
        {
            // The model changed back, so the canvas has to be told; nothing is recorded,
            // because as far as the document is concerned nothing happened.
            LiveEdited?.Invoke(this, EventArgs.Empty);
        }

        InvalidateVisual();
        return true;
    }

    /// <summary>
    /// Starts, keeps or stops the view following the pointer, depending on how close it is
    /// to the edge of the canvas. Called on every pointer move during a gesture, so a hand
    /// that comes back inside stops the scroll without anything else having to notice.
    /// </summary>
    private void UpdateAutoPan(Point p, KeyModifiers modifiers)
    {
        _autoPanPointer = p;
        _autoPanModifiers = modifiers;

        if (AutoPanStep(p) is (0, 0))
        {
            StopAutoPan();
            return;
        }

        if (_autoPan is not null)
        {
            return;
        }

        // The view has to be an explicit one before it can be moved: while it is still
        // auto-fitting, panning it would be overwritten on the next layout pass.
        EnsureExplicitTransform();
        _autoPan = new DispatcherTimer(
            TimeSpan.FromMilliseconds(16), DispatcherPriority.Input, (_, _) => AutoPanTick());
        _autoPan.Start();

        // Scroll once now rather than waiting for the first tick. It makes reaching the
        // edge feel like it did something immediately, and it is the part a headless test
        // can see: the dispatcher timer does not advance under the harness's pump, so
        // without this the whole feature would be unverifiable there.
        AutoPanTick();
    }

    private void StopAutoPan()
    {
        _autoPan?.Stop();
        _autoPan = null;
    }

    private void AutoPanTick()
    {
        if (!_dragging && !_resizing && !_marquee)
        {
            // Rotation is deliberately not in this list: it turns an element about its own
            // centre and never needs to reach anywhere the view is not already showing.
            StopAutoPan();
            return;
        }

        (double dx, double dy) = AutoPanStep(_autoPanPointer);
        EnsureExplicitTransform();
        Point panned = ClampOrigin(new Point(_viewOrigin.X + dx, _viewOrigin.Y + dy), _userScale!.Value);

        // At the pasteboard's edge there is nowhere further to go, so the view stops
        // rather than replaying the gesture against a view that did not move.
        if (panned == _viewOrigin)
        {
            StopAutoPan();
            return;
        }

        _viewOrigin = panned;
        ViewChanged?.Invoke(this, EventArgs.Empty);

        // The pointer has not moved; the label under it has. Replaying the gesture with the
        // same screen position is what turns that into the element following along.
        if (_marquee)
        {
            InvalidateVisual();
            return;
        }

        ApplyGesture(_autoPanPointer, _autoPanModifiers);
    }

    /// <summary>
    /// How far the view should move this tick, in screen pixels, for a pointer at this
    /// position. Zero on an axis the pointer is comfortably inside.
    ///
    /// The sign is the direction the CONTENT moves, which is the opposite of the direction
    /// the pointer is reaching: a pointer at the left edge is asking to see what is further
    /// left, so the content slides right.
    /// </summary>
    private (double Dx, double Dy) AutoPanStep(Point p)
    {
        double left = RulerSize;
        double top = RulerSize;
        double right = Bounds.Width;
        double bottom = Bounds.Height;
        if (right - left < AutoPanZonePx * 2 || bottom - top < AutoPanZonePx * 2)
        {
            return (0, 0);
        }

        return (Step(p.X, left, right), Step(p.Y, top, bottom));

        static double Step(double value, double near, double far)
        {
            if (value < near + AutoPanZonePx)
            {
                double depth = Math.Min(near + AutoPanZonePx - value, AutoPanZonePx);
                return depth / AutoPanZonePx * AutoPanMaxStepPx;
            }

            if (value > far - AutoPanZonePx)
            {
                double depth = Math.Min(value - (far - AutoPanZonePx), AutoPanZonePx);
                return -(depth / AutoPanZonePx * AutoPanMaxStepPx);
            }

            return 0;
        }
    }

    /// <summary>Everything a gesture leaves behind, cleared in one place so a cancel and a
    /// release cannot forget different halves of it.</summary>
    private void EndGestureState(bool committed = false)
    {
        StopAutoPan();
        _dragging = false;
        _resizing = false;
        _resizePointerMoved = false;
        _spacingGaps = [];
        _spacingNeighbours.Clear();
        _selectionScale = null;
        _textResizeStart = null;
        _rotating = false;
        _drawArmed = false;
        _drawing = false;
        _pressArmed = false;
        _pressHit = null;
        _pressPendingToggle = null;
        _activeHandle = ResizeHandle.None;
        _dragItems.Clear();
        _gestureAdded.Clear();
        _gestureBefore = null;
        _duplicated = false;
        _axisLockX = false;
        _axisLockY = false;
        _dragDx = 0;
        _dragDy = 0;
        _snapX = null;
        _snapY = null;
        EndGesturePreview(committed);
    }

    /// <summary>Collects the snap targets for a starting gesture: guides, label edges
    /// and center, and smart-guide targets (edges and centers of every visible element
    /// not taking part in the gesture). Positions cannot change mid-gesture, so this
    /// runs once at gesture start.</summary>
    private void BuildSnapTargets(LabelDocument doc, HashSet<Element> excluded)
    {
        _snapTargetsX.Clear();
        _snapTargetsY.Clear();
        _spacingNeighbours.Clear();

        // The label's own edges and centre are always in, whatever the toggles say: they
        // are the label rather than something laid over it, and turning off guides is not
        // a way of asking to stop snapping flush to the edge.
        _snapTargetsX.AddRange([0, doc.WidthDots / 2, doc.WidthDots]);
        _snapTargetsY.AddRange([0, doc.HeightDots / 2, doc.HeightDots]);

        if (SnapToGuides)
        {
            _snapTargetsX.AddRange(doc.VerticalGuides);
            _snapTargetsY.AddRange(doc.HorizontalGuides);
        }

        // The grid joins the same list rather than getting a rule of its own. The snapper
        // takes the closest target, so a guide a dot away still beats a grid line three
        // away, and Alt still escapes the lot.
        if (SnapToGrid)
        {
            _snapTargetsX.AddRange(DesignGrid.Lines(doc, doc.WidthDots));
            _snapTargetsY.AddRange(DesignGrid.Lines(doc, doc.HeightDots));
        }

        foreach (Element element in doc.Elements)
        {
            if (!element.IsVisible || excluded.Contains(element))
            {
                continue;
            }

            DotRect b = _bounds.GetBounds(element);
            _spacingNeighbours.Add(b);
            if (SnapToObjects)
            {
                _snapTargetsX.AddRange([b.X, b.X + b.Width / 2, b.X + b.Width]);
                _snapTargetsY.AddRange([b.Y, b.Y + b.Height / 2, b.Y + b.Height]);
            }
        }
    }

    /// <summary>The permanent guide within grab range of the pointer, if any.</summary>
    private (GuideAxis Axis, int Index)? FindGuideAt(
        LabelDocument doc, Point p, double scale, Point origin)
    {
        double best = GuideGrabPx;
        (GuideAxis, int)? result = null;

        for (int i = 0; i < doc.VerticalGuides.Count; i++)
        {
            double distance = Math.Abs(origin.X + doc.VerticalGuides[i] * scale - p.X);
            if (distance <= best)
            {
                best = distance;
                result = (GuideAxis.Vertical, i);
            }
        }

        for (int i = 0; i < doc.HorizontalGuides.Count; i++)
        {
            double distance = Math.Abs(origin.Y + doc.HorizontalGuides[i] * scale - p.Y);
            if (distance <= best)
            {
                best = distance;
                result = (GuideAxis.Horizontal, i);
            }
        }

        return result;
    }

    private static int GuidePositionDots(LabelDocument doc, GuideAxis axis, double dots)
    {
        (int marginX, int marginY) = PasteboardDots(doc);
        int margin = axis == GuideAxis.Vertical ? marginX : marginY;
        int limit = axis == GuideAxis.Vertical ? doc.WidthDots : doc.HeightDots;
        return Math.Clamp((int)Math.Round(dots, MidpointRounding.AwayFromZero),
            -margin, limit + margin);
    }

    /// <summary>Adds a permanent guide at the printable dot under the pointer.</summary>
    private void InsertGuide(LabelDocument doc, GuideAxis axis, int guideDots)
    {
        (axis == GuideAxis.Vertical ? doc.VerticalGuides : doc.HorizontalGuides).Add(guideDots);
        DocumentEdited?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    /// <summary>The topmost visible element under a point in dot space, which is the one
    /// a click would reach.</summary>
    private Element? ElementAt(LabelDocument doc, double dotX, double dotY) =>
        doc.Elements
            .Where(el => el.IsVisible)
            .OrderByDescending(el => el.ZOrder)
            .FirstOrDefault(el => _bounds.GetBounds(el).Contains((int)dotX, (int)dotY));

    /// <summary>
    /// Steps the selection through the elements in z-order and wraps at either end. Tab goes
    /// deeper, Shift plus Tab comes back up, and with nothing selected Tab starts at the
    /// front. Hidden elements are left out for the reason Select All leaves them out: a
    /// selection is something you are about to act on. Locked ones stay in, because a lock
    /// stops a MOVE and never stopped a click from selecting.
    /// </summary>
    /// <returns>False when there was nothing to step to, so the caller can leave Tab alone.</returns>
    private bool CycleSelection(LabelDocument doc, SelectionSet selection, bool deeper)
    {
        List<Element> order = [];
        HashSet<Guid> seen = [];
        foreach (Element element in doc.Elements
                     .Where(el => el.IsVisible)
                     .OrderByDescending(el => el.ZOrder))
        {
            // One stop per group: without this, stepping from one member lands on the next
            // member, which selects the same group again and the cycle appears stuck.
            if (element.GroupId is { } id && !seen.Add(id))
            {
                continue;
            }

            order.Add(element);
        }

        if (order.Count == 0)
        {
            return false;
        }

        int current = selection.Primary is { } primary
            ? order.FindIndex(el => el == primary || (primary.GroupId is { } g && el.GroupId == g))
            : -1;
        int next = current < 0
            ? (deeper ? 0 : order.Count - 1)
            : (current + (deeper ? 1 : -1) + order.Count) % order.Count;

        _enteredGroup = null;
        selection.SetMany(Groups.Members(doc, order[next]));
        InvalidateVisual();
        return true;
    }

    /// <summary>
    /// What a click on this element takes: the whole group it belongs to, or the element
    /// alone when the group has been opened, or when the caller asked for the member
    /// (Alt-click, which is already this canvas's key for reaching past what is on top).
    /// </summary>
    private IReadOnlyList<Element> Picked(LabelDocument doc, Element hit, bool alone) =>
        alone || (_enteredGroup is { } inside && hit.GroupId == inside)
            ? [hit]
            : Groups.Members(doc, hit);

    /// <summary>Closes an opened group as soon as the click lands outside it, which is what
    /// every editor does: the group stops being open the moment you leave it.</summary>
    private void LeaveGroupUnlessInside(Element? hit)
    {
        if (_enteredGroup is { } inside && hit?.GroupId != inside)
        {
            _enteredGroup = null;
        }
    }

    /// <summary>A Ctrl or Shift click, applied to everything the click takes rather than to
    /// one element, so a group joins or leaves the selection whole. One Changed rather than
    /// one per member.</summary>
    private static void TogglePicked(SelectionSet selection, IReadOnlyList<Element> picked)
    {
        List<Element> next = [.. selection.Items];
        if (picked.All(next.Contains))
        {
            next.RemoveAll(picked.Contains);
        }
        else
        {
            next.AddRange(picked.Where(e => !next.Contains(e)));
        }

        selection.SetMany(next);
    }

    /// <summary>Everything under the point, front to back. What Alt-click walks down.</summary>
    private List<Element> ElementsAt(LabelDocument doc, double dotX, double dotY) =>
        [.. doc.Elements
            .Where(el => el.IsVisible && _bounds.GetBounds(el).Contains((int)dotX, (int)dotY))
            .OrderByDescending(el => el.ZOrder)];

    /// <summary>Right-click on a ruler: insert a guide at the nearest printer dot
    /// or clear all guides.</summary>
    private void ShowRulerMenu(LabelDocument doc, GuideAxis axis, double dots)
    {
        int guideDots = GuidePositionDots(doc, axis, dots);

        var menu = new MenuFlyout();
        var insert = new MenuItem
        {
            Header = "Insert guide at " + CmText(guideDots, doc),
        };
        insert.Click += (_, _) => InsertGuide(doc, axis, guideDots);
        menu.Items.Add(insert);

        if (doc.VerticalGuides.Count + doc.HorizontalGuides.Count > 0)
        {
            var removeAll = new MenuItem { Header = "Remove all guides" };
            removeAll.Click += (_, _) =>
            {
                doc.VerticalGuides.Clear();
                doc.HorizontalGuides.Clear();
                DocumentEdited?.Invoke(this, EventArgs.Empty);
                InvalidateVisual();
            };
            menu.Items.Add(removeAll);
        }

        menu.ShowAt(this, showAtPointer: true);
    }

    /// <summary>Right-click near a guide on the canvas: remove that guide.</summary>
    private void ShowGuideMenu(LabelDocument doc, GuideAxis axis, int index)
    {
        IList<int> guides = axis == GuideAxis.Vertical ? doc.VerticalGuides : doc.HorizontalGuides;
        var menu = new MenuFlyout();
        var remove = new MenuItem { Header = "Remove guide at " + CmText(guides[index], doc) };
        remove.Click += (_, _) =>
        {
            if (index < guides.Count)
            {
                guides.RemoveAt(index);
                DocumentEdited?.Invoke(this, EventArgs.Empty);
                InvalidateVisual();
            }
        };
        menu.Items.Add(remove);
        menu.ShowAt(this, showAtPointer: true);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Point p = e.GetPosition(this);
        _pointerPosition = p;
        ReportPointer(p);

        if (_panning)
        {
            _viewOrigin = ClampOrigin(new Point(
                _viewOrigin.X + (p.X - _panLast.X),
                _viewOrigin.Y + (p.Y - _panLast.Y)), _userScale ?? GetTransform().Scale);
            _panLast = p;
            InvalidateVisual();
            ViewChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (_tempGuideAxis != GuideAxis.None)
        {
            (double viewScale, Point viewOrigin) = GetTransform();
            _tempGuideDots = _tempGuideAxis == GuideAxis.Vertical
                ? (p.X - viewOrigin.X) / viewScale
                : (p.Y - viewOrigin.Y) / viewScale;
            InvalidateVisual();
            return;
        }

        if (_dragGuideAxis != GuideAxis.None && Document is { } guideDoc)
        {
            ApplyGuideDrag(p, guideDoc);

            InvalidateVisual();
            return;
        }

        if (_marquee)
        {
            _marqueeCurrent = p;
            UpdateAutoPan(p, e.KeyModifiers);
            InvalidateVisual();
            return;
        }

        // A press waiting to find out what it is. Four screen pixels of travel and it was
        // a grab; anything less and the release will treat it as a click.
        if (_pressArmed)
        {
            double travel = Math.Max(
                Math.Abs(p.X - _pressPoint.X), Math.Abs(p.Y - _pressPoint.Y));
            if (travel < DragThresholdPx)
            {
                InvalidateVisual();
                return;
            }

            if (Document is not { } pressDoc || Selection is not { } pressSelection)
            {
                _pressArmed = false;
                return;
            }

            (double pressScale, Point pressOrigin) = GetTransform();
            PromoteToDrag(
                pressDoc,
                pressSelection,
                (_pressPoint.X - pressOrigin.X) / pressScale,
                (_pressPoint.Y - pressOrigin.Y) / pressScale,
                duplicate: e.KeyModifiers.HasFlag(KeyModifiers.Control));

            if (!_dragging)
            {
                // Everything under the pointer is locked, so there is nothing to move and
                // nothing to record. The press is over, and it has to be ended here: the
                // release returns early on a gesture that never started, so anything left
                // set would still be set at the next press.
                e.Pointer.Capture(null);
                EndGestureState();
                InvalidateVisual();
                return;
            }
        }

        if (_drawArmed)
        {
            if (Math.Pow(p.X - _drawPressPoint.X, 2) + Math.Pow(p.Y - _drawPressPoint.Y, 2)
                < DragThresholdPx * DragThresholdPx)
            {
                return;
            }

            _drawArmed = false;
            Element? element = BeginDrawRequested?.Invoke((int)_drawAnchorDots.X, (int)_drawAnchorDots.Y);
            if (element is null)
            {
                EndGestureState();
                e.Pointer.Capture(null);
                return;
            }

            _drawing = true;
            _resizing = true;
            BuildSnapTargets(Document!, [element]);
        }

        if (!_dragging && !_resizing && !_rotating)
        {
            UpdateHoverCursor(p);

            // Keep the ruler pointer markers tracking.
            InvalidateVisual();
            return;
        }

        if (_resizing && !_drawing)
        {
            if (ResizePointerMoved(p))
            {
                _resizePointerMoved = true;
            }
            else if (!_resizePointerMoved)
            {
                return;
            }
        }

        ApplyGesture(p, e.KeyModifiers);
        UpdateAutoPan(p, e.KeyModifiers);
    }

    private void ApplyGuideDrag(Point p, LabelDocument doc)
    {
        (double scale, Point origin) = GetTransform();
        bool vertical = _dragGuideAxis == GuideAxis.Vertical;
        double pointerDots = vertical ? (p.X - origin.X) / scale : (p.Y - origin.Y) / scale;
        int delta = (int)Math.Round(pointerDots - _dragGuidePointerStart);
        (int marginX, int marginY) = PasteboardDots(doc);
        int margin = vertical ? marginX : marginY;
        IList<int> guides = vertical ? doc.VerticalGuides : doc.HorizontalGuides;
        guides[_dragGuideIndex] = delta == 0 ? _dragGuideStart :
            Math.Clamp(_dragGuideStart + delta, -margin,
                (vertical ? doc.WidthDots : doc.HeightDots) + margin);
        _dragGuideDelete = vertical ? p.Y < RulerSize : p.X < RulerSize;
    }

    private bool ResizePointerMoved(Point p) =>
        Math.Max(Math.Abs(p.X - _resizePressPoint.X),
            Math.Abs(p.Y - _resizePressPoint.Y)) >= 0.5;

    /// <summary>
    /// One frame of a move, resize or rotation, from a pointer position and the modifiers
    /// held with it. Separate from the pointer handler because auto-pan replays it on a
    /// timer with the last position the pointer had: the pointer is not moving any more,
    /// the view is, and the element has to keep following.
    /// </summary>
    private void ApplyGesture(Point p, KeyModifiers modifiers)
    {
        if (Document is not { } doc)
        {
            return;
        }

        var (scale, origin) = GetTransform();
        double dotX = (p.X - origin.X) / scale;
        double dotY = (p.Y - origin.Y) / scale;

        if (_drawing && Selection?.Primary is { } drawn)
        {
            ApplyDrawFrame(drawn, dotX, dotY, scale, modifiers);
            LiveEdited?.Invoke(this, EventArgs.Empty);
            InvalidateVisual();
            return;
        }

        if (_rotating)
        {
            if (Selection?.Primary is { } primary)
            {
                // Legal orientations are always 90 degrees apart. How many are DISTINCT is
                // not: a field carrying an orientation letter has four, while a line and a
                // diagonal have two, because a bar turned 180 degrees is the same bar. So the
                // angle is folded into the range the element can actually occupy before
                // anything else happens to it, or the outline would come to rest at 270
                // degrees of a line that has no such state and the readout would name it.
                double span = _rotateStops == 2 ? 180 : 360;
                double delta = PointerAngleDeg(dotX, dotY) - _rotateStartPointerDeg;
                double raw = ((_rotateStartDeg + delta) % span + span) % span;

                // Magnetic snap: within 10 degrees of a legal orientation the outline locks
                // onto it; elsewhere it follows the pointer freely.
                double nearest = Math.Round(raw / 90.0) * 90 % span;
                double distance = raw - Math.Round(raw / 90.0) * 90;
                _rotateVisualDeg = Math.Abs(distance) <= 10 ? nearest : raw;

                // Through FieldRotation, never onto Element.Orientation: for a line that
                // property is one the generator does not read, so writing it would turn
                // nothing while making the document look edited.
                Orientation snapped = DegreesToOrientation(nearest);
                if (FieldRotation.Get(primary) != snapped)
                {
                    RotationGesture.Apply(primary, snapped, _rotateStartBounds, Document);
                    LiveEdited?.Invoke(this, EventArgs.Empty);
                }
            }

            InvalidateVisual();
            return;
        }

        if (_resizing)
        {
            ComputeGestureRect(
                dotX,
                dotY,
                aboutCenter: modifiers.HasFlag(KeyModifiers.Control),
                freeCorner: modifiers.HasFlag(KeyModifiers.Shift));
            _snapX = null;
            _snapY = null;
            // Returning to the press-time position restores the original size, even
            // when a guide sits within the normal snap radius of that handle.
            bool atStart = Math.Max(Math.Abs(dotX - _dragStartDots.X),
                Math.Abs(dotY - _dragStartDots.Y)) * scale < 0.5;
            if (!modifiers.HasFlag(KeyModifiers.Alt) && !atStart)
            {
                if (_selectionScale is { } scaling)
                {
                    ScaleFrame snapped = scaling.Snap(new ScaleFrame(_gestureX, _gestureY, _gestureW, _gestureH),
                        ResizeDirectionX, ResizeDirectionY, modifiers.HasFlag(KeyModifiers.Control),
                        !modifiers.HasFlag(KeyModifiers.Shift), _snapTargetsX, _snapTargetsY,
                        Math.Max((int)Math.Round(SnapPx / scale), 1));
                    (_gestureX, _gestureY, _gestureW, _gestureH) = (snapped.X, snapped.Y, snapped.Width, snapped.Height);
                    (_snapX, _snapY) = (snapped.SnapX, snapped.SnapY);
                }
                else SnapResizeGesture(scale);
            }

            _candidateWidth = Math.Max((int)Math.Round(_gestureW), 4);
            _candidateHeight = Math.Max((int)Math.Round(_gestureH), 4);
            ApplyCandidateResize(modifiers.HasFlag(KeyModifiers.Control),
                modifiers.HasFlag(KeyModifiers.Shift));
        }
        else
        {
            int dx = (int)Math.Round(dotX - _dragStartDots.X);
            int dy = (int)Math.Round(dotY - _dragStartDots.Y);

            // Shift keeps the move on one axis. Which axis is decided by whichever the
            // pointer has committed to and then kept, rather than recomputed every frame:
            // near the diagonal the two are within a pixel of each other and a per-frame
            // choice flickers between them. The lock only changes when the other axis wins
            // by a clear margin, and it is released the moment Shift is.
            if (modifiers.HasFlag(KeyModifiers.Shift))
            {
                int lead = Math.Max(
                    (int)Math.Round(AxisLockLeadPx / scale), 1);
                if (Math.Abs(dx) > Math.Abs(dy) + lead)
                {
                    _axisLockX = true;
                    _axisLockY = false;
                }
                else if (Math.Abs(dy) > Math.Abs(dx) + lead)
                {
                    _axisLockY = true;
                    _axisLockX = false;
                }

                if (_axisLockX)
                {
                    dy = 0;
                }
                else if (_axisLockY)
                {
                    dx = 0;
                }
            }
            else
            {
                _axisLockX = false;
                _axisLockY = false;
            }

            // Snap the moved selection to the targets collected at drag start (guides,
            // label edges and center, other elements); Alt drags free. Snap first,
            // then clamp to the pasteboard.
            _snapX = null;
            _snapY = null;
            if (!modifiers.HasFlag(KeyModifiers.Alt))
            {
                int threshold = Math.Max((int)Math.Round(SnapPx / scale), 1);
                (int shiftX, _snapX) = GuideSnapper.Snap(
                    _dragStartBounds.X + dx,
                    _dragStartBounds.X + _dragStartBounds.Width + dx,
                    _snapTargetsX,
                    threshold);
                (int shiftY, _snapY) = GuideSnapper.Snap(
                    _dragStartBounds.Y + dy,
                    _dragStartBounds.Y + _dragStartBounds.Height + dy,
                    _snapTargetsY,
                    threshold);
                if (_axisLockY) { shiftX = 0; _snapX = null; }
                if (_axisLockX) { shiftY = 0; _snapY = null; }
                if (SnapToObjects)
                {
                    var moving = new DotRect(_dragStartBounds.X + dx, _dragStartBounds.Y + dy,
                        _dragStartBounds.Width, _dragStartBounds.Height);
                    var guideX = (Shift: shiftX, Target: _snapX);
                    var guideY = (Shift: shiftY, Target: _snapY);
                    bool spacedX = false, spacedY = false;
                    if (!_axisLockY && SpacingGuides.Snap(moving, _spacingNeighbours, true, threshold) is { } spacingX &&
                        (_snapX is null || Math.Abs(spacingX) < Math.Abs(shiftX)))
                    {
                        shiftX = spacingX;
                        _snapX = null;
                        spacedX = true;
                    }
                    if (!_axisLockX && SpacingGuides.Snap(moving, _spacingNeighbours, false, threshold) is { } spacingY &&
                        (_snapY is null || Math.Abs(spacingY) < Math.Abs(shiftY)))
                    {
                        shiftY = spacingY;
                        _snapY = null;
                        spacedY = true;
                    }
                    // Reject spacing that loses its shared lane after the other axis snaps.
                    // A fallback can affect the other axis, so allow one recheck per axis.
                    for (int pass = 0; pass < 2; pass++)
                    {
                        var snapped = moving with { X = moving.X + shiftX, Y = moving.Y + shiftY };
                        if (spacedX && SpacingGuides.Snap(snapped, _spacingNeighbours, true, 0) is null)
                        {
                            (shiftX, _snapX) = guideX;
                            spacedX = false;
                        }
                        snapped = moving with { X = moving.X + shiftX, Y = moving.Y + shiftY };
                        if (spacedY && SpacingGuides.Snap(snapped, _spacingNeighbours, false, 0) is null)
                        {
                            (shiftY, _snapY) = guideY;
                            spacedY = false;
                        }
                    }
                }
                dx += shiftX;
                dy += shiftY;
            }

            (_dragDx, _dragDy) = ClampGroupDelta(doc, dx, dy);
            _spacingGaps = SpacingGuides.Measure(new DotRect(_dragStartBounds.X + _dragDx,
                _dragStartBounds.Y + _dragDy, _dragStartBounds.Width, _dragStartBounds.Height), _spacingNeighbours);

            // Move the model live so the label content follows the pointer.
            foreach ((Element element, int startX, int startY) in _dragItems)
            {
                element.X = startX + _dragDx;
                element.Y = startY + _dragDy;
            }
            SetCurrentValue(GestureOffsetProperty, new Vector(_dragDx, _dragDy));
        }

        LiveEdited?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    /// <summary>Tells whoever is listening where the pointer is. Raised before any of the
    /// early returns in the move handler, so it keeps up during a pan or a guide drag as
    /// well as during a gesture.</summary>
    private void ReportPointer(Point p)
    {
        if (p.X < RulerSize || p.Y < RulerSize)
        {
            PointerLeftLabel?.Invoke(this, EventArgs.Empty);
            return;
        }

        var (scale, origin) = GetTransform();
        PointerDotsChanged?.Invoke((p.X - origin.X) / scale, (p.Y - origin.Y) / scale);
    }

    protected override void OnDoubleTapped(TappedEventArgs e)
    {
        base.OnDoubleTapped(e);

        // Not on the rulers, where a double-click already means "leave a guide here". Doing
        // both would move the caret into a properties field nobody was looking at, and the
        // next keystroke would land in it.
        Point p = e.GetPosition(this);
        if (p.X < RulerSize || p.Y < RulerSize)
        {
            return;
        }

        // A group opens on the first double-click and takes the one member under the
        // pointer; a second double-click on that member is what reaches its text. That is
        // the order Illustrator uses, and it is what lets one gesture mean both.
        if (Document is { } doc && Selection is { } selection)
        {
            var (scale, origin) = GetTransform();
            Element? hit = ElementAt(doc, (p.X - origin.X) / scale, (p.Y - origin.Y) / scale);
            if (hit is { GroupId: { } id } && _enteredGroup != id)
            {
                _enteredGroup = id;
                selection.Set(hit);
                InvalidateVisual();
                e.Handled = true;
                return;
            }
        }

        // The first click of the pair already selected whatever is under the pointer, so
        // there is nothing more to work out: if that landed on an element, edit it.
        if (Selection is { Count: 1 })
        {
            EditRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key == Key.Space)
        {
            ReleaseSpace();
            e.Handled = true;
        }
    }

    private void ReleaseSpace()
    {
        if (!_spaceHeld)
        {
            return;
        }

        _spaceHeld = false;
        if (!_panning)
        {
            Cursor = Cursor.Default;
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _pointerPosition = null;
        _hover = null;
        PointerLeftLabel?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    private void UpdateHoverCursor(Point p)
    {
        // Cleared before any of the early returns below, or the last element hovered stays
        // outlined under a placement cursor or while the pointer sits on a handle.
        Element? wasHover = _hover;
        _hover = null;

        if (Document is { } hoverDoc && p.X >= RulerSize && p.Y >= RulerSize)
        {
            var (hoverScale, hoverOrigin) = GetTransform();
            _hover = ElementAt(
                hoverDoc, (p.X - hoverOrigin.X) / hoverScale, (p.Y - hoverOrigin.Y) / hoverScale);
        }

        if (!ReferenceEquals(wasHover, _hover))
        {
            InvalidateVisual();
        }

        if (IsPlacing)
        {
            _hover = null;
            Cursor = SharedCursor(StandardCursorType.Cross);
            return;
        }

        if (SelectionScreenRect() is { } selRect)
        {
            Rect chrome = SelectionChromeRect(selRect);
            if (Selection is { Count: 1, Primary: { } handlePrimary } &&
                FieldRotation.CanRotate(handlePrimary) &&
                GrabRect(RotationHandleCenter(chrome)).Contains(p))
            {
                Cursor = SharedCursor(StandardCursorType.Hand);
                return;
            }

            if (HandlesFit(selRect))
            {
                foreach ((ResizeHandle kind, Point center) in HandleCenters(chrome))
                {
                    if (GrabRect(center).Contains(p))
                    {
                        Cursor = SharedCursor(HandleCursor(kind));
                        return;
                    }
                }
            }
        }

        if (Document is { } doc && p.X >= RulerSize && p.Y >= RulerSize)
        {
            var (scale, origin) = GetTransform();
            if (FindGuideAt(doc, p, scale, origin) is { } guide)
            {
                Cursor = SharedCursor(guide.Axis == GuideAxis.Vertical
                    ? StandardCursorType.SizeWestEast
                    : StandardCursorType.SizeNorthSouth);
                return;
            }
        }

        Cursor = Cursor.Default;
    }

    /// <summary>The pointer-true gesture rect: the dragged edge or corner follows the
    /// pointer exactly, the opposite side stays anchored, and corners scale both axes
    /// by the smooth distance ratio from the anchor (no dominant-axis flip-flopping).</summary>
    /// <param name="aboutCenter">Ctrl: the element grows from its middle, both sides at
    /// once, instead of pinning the opposite edge. Photoshop puts this on Alt; Alt here
    /// already means ignore snapping and keeps meaning it.</param>
    /// <param name="freeCorner">Shift on a corner: let the two axes go their own way.
    /// Corners are proportional by default here, so Shift is the escape from that rather
    /// than the way into it, which is the opposite of most tools and follows from the
    /// default. Edge handles are one axis already and ignore it.</param>
    private void ComputeGestureRect(double dotX, double dotY, bool aboutCenter, bool freeCorner)
    {
        // Every frame starts from the press-time bounds. In particular, dropping Ctrl
        // mid-resize must discard the previous centre-anchored rectangle before snapping.
        (_gestureX, _gestureY, _gestureW, _gestureH) =
            (_resizeStartBounds.X, _resizeStartBounds.Y, _resizeStartBounds.Width, _resizeStartBounds.Height);
        double startX = _resizeStartBounds.X;
        double startY = _resizeStartBounds.Y;
        double startW = Math.Max(_resizeStartBounds.Width, 1);
        double startH = Math.Max(_resizeStartBounds.Height, 1);
        double right = startX + startW;
        double bottom = startY + startH;
        double midX = startX + startW / 2;
        double midY = startY + startH / 2;

        bool left = _activeHandle is ResizeHandle.TopLeft or ResizeHandle.Left or ResizeHandle.BottomLeft;
        bool top = _activeHandle is ResizeHandle.TopLeft or ResizeHandle.Top or ResizeHandle.TopRight;

        switch (_activeHandle)
        {
            case ResizeHandle.Left:
            case ResizeHandle.Right:
            {
                if (aboutCenter)
                {
                    // Half the new width is the pointer's distance from the middle, so the
                    // far edge moves out by whatever the near one moved in.
                    _gestureW = Math.Max(Math.Abs(dotX - midX) * 2, 4);
                    _gestureX = midX - _gestureW / 2;
                    break;
                }

                if (left)
                {
                    _gestureW = Math.Max(right - dotX, 4);
                    _gestureX = right - _gestureW;
                }
                else
                {
                    _gestureW = Math.Max(dotX - startX, 4);
                }

                break;
            }

            case ResizeHandle.Top:
            case ResizeHandle.Bottom:
            {
                if (aboutCenter)
                {
                    _gestureH = Math.Max(Math.Abs(dotY - midY) * 2, 4);
                    _gestureY = midY - _gestureH / 2;
                    break;
                }

                if (top)
                {
                    _gestureH = Math.Max(bottom - dotY, 4);
                    _gestureY = bottom - _gestureH;
                }
                else
                {
                    _gestureH = Math.Max(dotY - startY, 4);
                }

                break;
            }

            default:
            {
                // Corner. The anchor is the opposite corner, or the middle when Ctrl says
                // to grow both ways; either way the shape scales by the distance ratio
                // anchor -> pointer over anchor -> original corner, which is smooth and
                // monotonic under the cursor. Shift drops the ratio and lets each axis
                // follow the pointer on its own.
                double anchorX = aboutCenter ? midX : left ? right : startX;
                double anchorY = aboutCenter ? midY : top ? bottom : startY;
                double cornerX = left ? startX : right;
                double cornerY = top ? startY : bottom;

                if (freeCorner)
                {
                    if (aboutCenter)
                    {
                        _gestureW = Math.Max(Math.Abs(dotX - midX) * 2, 4);
                        _gestureH = Math.Max(Math.Abs(dotY - midY) * 2, 4);
                        _gestureX = midX - _gestureW / 2;
                        _gestureY = midY - _gestureH / 2;
                    }
                    else
                    {
                        _gestureW = Math.Max(Math.Abs(dotX - anchorX), 4);
                        _gestureH = Math.Max(Math.Abs(dotY - anchorY), 4);
                        _gestureX = left ? anchorX - _gestureW : anchorX;
                        _gestureY = top ? anchorY - _gestureH : anchorY;
                    }

                    break;
                }

                double startDist = Math.Max(
                    Math.Sqrt(Math.Pow(cornerX - anchorX, 2) + Math.Pow(cornerY - anchorY, 2)), 1);
                double nowDist = Math.Sqrt(
                    Math.Pow(dotX - anchorX, 2) + Math.Pow(dotY - anchorY, 2));
                double factor = Math.Max(nowDist / startDist, 0.02);

                _gestureW = Math.Max(startW * factor, 4);
                _gestureH = Math.Max(startH * factor, 4);

                if (aboutCenter)
                {
                    _gestureX = midX - _gestureW / 2;
                    _gestureY = midY - _gestureH / 2;
                }
                else
                {
                    _gestureX = left ? anchorX - _gestureW : anchorX;
                    _gestureY = top ? anchorY - _gestureH : anchorY;
                }

                break;
            }
        }
    }

    /// <summary>Snaps the moving edges of the resize gesture rect to the shared snap
    /// targets. Edge handles snap their single moving edge; corner handles snap
    /// whichever axis has the nearest target and keep the proportional factor, so a
    /// snapped corner resize still scales both axes together.</summary>
    private void SnapResizeGesture(double scale)
    {
        int threshold = Math.Max((int)Math.Round(SnapPx / scale), 1);
        bool left = _activeHandle is ResizeHandle.TopLeft or ResizeHandle.Left or ResizeHandle.BottomLeft;
        bool top = _activeHandle is ResizeHandle.TopLeft or ResizeHandle.Top or ResizeHandle.TopRight;

        if (_activeHandle is ResizeHandle.Left or ResizeHandle.Right)
        {
            int edge = (int)Math.Round(left ? _gestureX : _gestureX + _gestureW);
            (int shift, int? target) = GuideSnapper.Snap(edge, edge, _snapTargetsX, threshold);
            if (target is not null)
            {
                if (left)
                {
                    _gestureX += shift;
                    _gestureW = Math.Max(_gestureW - shift, 4);
                }
                else
                {
                    _gestureW = Math.Max(_gestureW + shift, 4);
                }

                _snapX = target;
            }

            return;
        }

        if (_activeHandle is ResizeHandle.Top or ResizeHandle.Bottom)
        {
            int edge = (int)Math.Round(top ? _gestureY : _gestureY + _gestureH);
            (int shift, int? target) = GuideSnapper.Snap(edge, edge, _snapTargetsY, threshold);
            if (target is not null)
            {
                if (top)
                {
                    _gestureY += shift;
                    _gestureH = Math.Max(_gestureH - shift, 4);
                }
                else
                {
                    _gestureH = Math.Max(_gestureH + shift, 4);
                }

                _snapY = target;
            }

            return;
        }

        // Corner: both edges move; snap the closer one and rescale proportionally
        // from the anchor so the aspect gesture stays intact.
        double startW = Math.Max(_resizeStartBounds.Width, 1);
        double startH = Math.Max(_resizeStartBounds.Height, 1);
        double anchorX = left ? _resizeStartBounds.X + startW : _resizeStartBounds.X;
        double anchorY = top ? _resizeStartBounds.Y + startH : _resizeStartBounds.Y;

        int movingX = (int)Math.Round(left ? _gestureX : _gestureX + _gestureW);
        int movingY = (int)Math.Round(top ? _gestureY : _gestureY + _gestureH);
        (int shiftX, int? targetX) = GuideSnapper.Snap(movingX, movingX, _snapTargetsX, threshold);
        (int shiftY, int? targetY) = GuideSnapper.Snap(movingY, movingY, _snapTargetsY, threshold);

        bool useX = targetX is not null && (targetY is null || Math.Abs(shiftX) <= Math.Abs(shiftY));
        double factor;
        if (useX)
        {
            factor = Math.Abs(targetX!.Value - anchorX) / startW;
            _snapX = targetX;
        }
        else if (targetY is not null)
        {
            factor = Math.Abs(targetY.Value - anchorY) / startH;
            _snapY = targetY;
        }
        else
        {
            return;
        }

        factor = Math.Max(factor, 0.02);
        _gestureW = Math.Max(startW * factor, 4);
        _gestureH = Math.Max(startH * factor, 4);
        _gestureX = left ? anchorX - _gestureW : anchorX;
        _gestureY = top ? anchorY - _gestureH : anchorY;
    }

    /// <summary>Puts the element's origin where the gesture rect says, compensating for
    /// bounds offsets (e.g. the QR vertical offset), so the anchored side never drifts
    /// even when the type-specific resize snaps.</summary>
    private void RepositionToGesture(bool aboutCenter)
    {
        if (Selection?.Primary is not { } primary)
        {
            return;
        }

        DotRect bounds = _bounds.GetBounds(primary);
        int offX = bounds.X - primary.X;
        int offY = bounds.Y - primary.Y;

        if (aboutCenter)
        {
            double centerX = _resizeStartBounds.X + _resizeStartBounds.Width / 2.0;
            double centerY = _resizeStartBounds.Y + _resizeStartBounds.Height / 2.0;
            primary.X = (int)Math.Round(centerX - bounds.Width / 2.0,
                MidpointRounding.AwayFromZero) - offX;
            primary.Y = (int)Math.Round(centerY - bounds.Height / 2.0,
                MidpointRounding.AwayFromZero) - offY;
            return;
        }

        bool left = _activeHandle is ResizeHandle.TopLeft or ResizeHandle.Left or ResizeHandle.BottomLeft;
        bool top = _activeHandle is ResizeHandle.TopLeft or ResizeHandle.Top or ResizeHandle.TopRight;

        // Anchored sides pin the real (possibly snapped) bounds to the anchor edge;
        // free sides keep the original origin.
        int anchorRight = _resizeStartBounds.X + _resizeStartBounds.Width;
        int anchorBottom = _resizeStartBounds.Y + _resizeStartBounds.Height;
        primary.X = left ? anchorRight - bounds.Width - offX : _resizeStartX;
        primary.Y = top ? anchorBottom - bounds.Height - offY : _resizeStartY;
    }

    private void ApplyDrawFrame(Element element, double x, double y, double scale, KeyModifiers modifiers)
    {
        bool constrain = modifiers.HasFlag(KeyModifiers.Shift);
        DrawTarget target = DrawGesture.Calculate(element, _drawAnchorDots.X, _drawAnchorDots.Y, x, y, constrain);
        _snapX = null;
        _snapY = null;
        if (!modifiers.HasFlag(KeyModifiers.Alt))
        {
            bool keepAspect = constrain && element is BoxElement or EllipseElement or DiagonalLineElement or ImageElement;
            target = DrawGesture.Snap(element, target, (int)_drawAnchorDots.X, (int)_drawAnchorDots.Y,
                _snapTargetsX, _snapTargetsY, Math.Max((int)Math.Round(SnapPx / scale), 1),
                keepAspect, out _snapX, out _snapY);
        }

        if (target.Rotation is { } rotation)
        {
            FieldRotation.Set(element, rotation);
        }

        ElementResizer.Resize(element, target.Width, target.Height);
        DotRect bounds = _bounds.GetBounds(element);
        int left = target.Left ? (int)_drawAnchorDots.X - bounds.Width : (int)_drawAnchorDots.X;
        int top = target.Top ? (int)_drawAnchorDots.Y - bounds.Height : (int)_drawAnchorDots.Y;
        element.X += left - bounds.X;
        element.Y += top - bounds.Y;
        _gestureX = left;
        _gestureY = top;
        _gestureW = bounds.Width;
        _gestureH = bounds.Height;
        _candidateWidth = bounds.Width;
        _candidateHeight = bounds.Height;
    }

    private double PointerAngleDeg(double dotX, double dotY) =>
        Math.Atan2(dotY - _rotateCenterDots.Y, dotX - _rotateCenterDots.X) * 180.0 / Math.PI;

    private static int OrientationDegrees(Orientation orientation) => orientation switch
    {
        Orientation.Rotated90 => 90,
        Orientation.Rotated180 => 180,
        Orientation.Rotated270 => 270,
        _ => 0,
    };

    private static Orientation DegreesToOrientation(double degrees)
    {
        int quadrant = ((int)Math.Round(degrees / 90.0) % 4 + 4) % 4;
        return quadrant switch
        {
            1 => Orientation.Rotated90,
            2 => Orientation.Rotated180,
            3 => Orientation.Rotated270,
            _ => Orientation.Normal,
        };
    }

    private int ResizeDirectionX => _activeHandle switch
    {
        ResizeHandle.TopLeft or ResizeHandle.Left or ResizeHandle.BottomLeft => -1,
        ResizeHandle.TopRight or ResizeHandle.Right or ResizeHandle.BottomRight => 1,
        _ => 0,
    };

    private int ResizeDirectionY => _activeHandle switch
    {
        ResizeHandle.TopLeft or ResizeHandle.Top or ResizeHandle.TopRight => -1,
        ResizeHandle.BottomLeft or ResizeHandle.Bottom or ResizeHandle.BottomRight => 1,
        _ => 0,
    };

    /// <summary>Applies the resize gesture to the model. Targets derive from the start
    /// bounds plus the pointer delta, so repeated application is idempotent.</summary>
    private void ApplyCandidateResize(bool aboutCenter, bool freeCorner)
    {
        if (_selectionScale is { } scaling)
        {
            scaling.Apply(new ScaleFrame(_gestureX, _gestureY, _gestureW, _gestureH),
                ResizeDirectionX, ResizeDirectionY, aboutCenter, freeCorner);
            return;
        }
        if (Selection?.Primary is not { } primary)
        {
            return;
        }

        // The gesture targets the on-screen (rotated) footprint; the resizer
        // reasons in the element's intrinsic axes, so swap for 90/270.
        //
        // Element.Orientation and NOT FieldRotation.Get, which is the opposite of the rule on
        // the rotation path and deliberate: a vertical line reads as 90 there, but its drawn
        // footprint already counts its length down the page and ElementResizer already picks
        // the height for it, so swapping here as well would turn it twice and a drag would
        // stretch the thickness.
        (int w, int h) = primary.Orientation is Orientation.Rotated90 or Orientation.Rotated270
            ? (_candidateHeight, _candidateWidth)
            : (_candidateWidth, _candidateHeight);
        if (primary is TextElement text && _textResizeStart is { } start)
        {
            bool turned = primary.Orientation is Orientation.Rotated90 or Orientation.Rotated270;
            TextResizeMode mode = _activeHandle switch
            {
                ResizeHandle.Left or ResizeHandle.Right =>
                    turned ? TextResizeMode.Height : TextResizeMode.Width,
                ResizeHandle.Top or ResizeHandle.Bottom =>
                    turned ? TextResizeMode.Width : TextResizeMode.Height,
                _ => freeCorner ? TextResizeMode.Free : TextResizeMode.Proportional,
            };
            ElementResizer.ResizeText(text, start, w, h, mode, Document?.Dpmm ?? 8);
        }
        else
        {
            ElementResizer.Resize(primary, w, h);
        }
        RepositionToGesture(aboutCenter);
    }

    /// <summary>Clamps a group-move delta so every dragged element stays on the
    /// pasteboard (the label plus its parking margin), preserving the elements'
    /// relative offsets. Leaving the label itself is allowed; the element then shows
    /// dimmed with a warning and is skipped at print time.</summary>
    private (int Dx, int Dy) ClampGroupDelta(LabelDocument doc, int dx, int dy)
    {
        (int marginX, int marginY) = PasteboardDots(doc);
        int dxLow = int.MinValue, dxHigh = int.MaxValue;
        int dyLow = int.MinValue, dyHigh = int.MaxValue;

        foreach ((Element _, int startX, int startY) in _dragItems)
        {
            dxLow = Math.Max(dxLow, -marginX - startX);
            dxHigh = Math.Min(dxHigh, Math.Max(doc.WidthDots - 1, 0) + marginX - startX);
            dyLow = Math.Max(dyLow, -marginY - startY);
            dyHigh = Math.Min(dyHigh, Math.Max(doc.HeightDots - 1, 0) + marginY - startY);
        }

        return (Math.Clamp(dx, dxLow, dxHigh), Math.Clamp(dy, dyLow, dyHigh));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (_drawArmed || _drawing)
        {
            bool commit = _drawing;
            if (commit)
            {
                ApplyGesture(e.GetPosition(this), e.KeyModifiers);
            }

            Point anchor = _drawAnchorDots;
            EndGestureState();
            e.Pointer.Capture(null);
            if (commit)
            {
                DrawCommitted?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                PlaceRequested?.Invoke((int)anchor.X, (int)anchor.Y);
            }

            e.Handled = true;
            InvalidateVisual();
            return;
        }

        if (_panning)
        {
            _panning = false;
            Cursor = Cursor.Default;
            e.Pointer.Capture(null);
            return;
        }

        // The transient ruler-press guide never survives the release.
        if (_tempGuideAxis != GuideAxis.None)
        {
            _tempGuideAxis = GuideAxis.None;
            e.Pointer.Capture(null);
            InvalidateVisual();
            return;
        }

        if (_dragGuideAxis != GuideAxis.None && Document is { } guideDoc)
        {
            ApplyGuideDrag(e.GetPosition(this), guideDoc);
            bool guideChanged;
            if (_dragGuideDelete)
            {
                // Dropped back on its ruler: the guide is removed.
                if (_dragGuideAxis == GuideAxis.Vertical)
                {
                    guideDoc.VerticalGuides.RemoveAt(_dragGuideIndex);
                }
                else
                {
                    guideDoc.HorizontalGuides.RemoveAt(_dragGuideIndex);
                }

                guideChanged = true;
            }
            else
            {
                int now = _dragGuideAxis == GuideAxis.Vertical
                    ? guideDoc.VerticalGuides[_dragGuideIndex]
                    : guideDoc.HorizontalGuides[_dragGuideIndex];
                guideChanged = now != _dragGuideStart;
            }

            _dragGuideAxis = GuideAxis.None;
            _dragGuideDelete = false;
            Cursor = Cursor.Default;
            e.Pointer.Capture(null);
            if (guideChanged)
            {
                DocumentEdited?.Invoke(this, EventArgs.Empty);
            }

            InvalidateVisual();
            return;
        }

        if (_marquee)
        {
            _marqueeCurrent = e.GetPosition(this);
            _marquee = false;
            StopAutoPan();
            e.Pointer.Capture(null);
            CommitMarquee();
            InvalidateVisual();
            return;
        }

        if (_rotating)
        {
            ApplyGesture(e.GetPosition(this), e.KeyModifiers);
            Cursor = Cursor.Default;
            bool turned = Selection?.Primary is { } rotated
                && FieldRotation.Get(rotated) != _rotateGestureStart;
            EndGestureState(turned);
            e.Pointer.Capture(null);
            if (turned)
            {
                DocumentEdited?.Invoke(this, EventArgs.Empty);
            }

            InvalidateVisual();
            return;
        }

        // A press that never travelled far enough to become a drag. This is the click,
        // and it is where a modifier that was held gets to change the selection: taking
        // an element out of a multiple selection, or adding one with Ctrl.
        if (_pressArmed)
        {
            IReadOnlyList<Element>? toggle = _pressPendingToggle;
            e.Pointer.Capture(null);
            EndGestureState();

            if (toggle is not null && Selection is { } toggleSelection)
            {
                TogglePicked(toggleSelection, toggle);
            }

            InvalidateVisual();
            return;
        }

        if (!_dragging && !_resizing)
        {
            return;
        }

        bool wasResizing = _resizing;
        Point releasePoint = e.GetPosition(this);
        // A stationary click on a resize handle must not snap to a nearby guide.
        if (!wasResizing || _resizePointerMoved || ResizePointerMoved(releasePoint))
        {
            ApplyGesture(releasePoint, e.KeyModifiers);
        }

        // The model was updated live during the gesture; the release only decides
        // whether an undo step should be recorded.
        // A duplicating drag changed the document the moment it made the copies, so it
        // records a step whether or not the pointer ended up anywhere new.
        bool changed = wasResizing
            ? _selectionScale?.HasChanged ?? (_gestureBefore is not null &&
              Selection?.Primary is { } r && ElementSnapshot.Capture([r]) != _gestureBefore)
            : _duplicated || _dragDx != 0 || _dragDy != 0;

        EndGestureState(changed);
        e.Pointer.Capture(null);

        if (changed)
        {
            DocumentEdited?.Invoke(this, EventArgs.Empty);
        }

        InvalidateVisual();
    }

    private SelectionMarquee CurrentMarquee()
    {
        var (scale, origin) = GetTransform();
        return new SelectionMarquee(_marqueeStartDots.X, _marqueeStartDots.Y,
            (_marqueeCurrent.X - origin.X) / scale, (_marqueeCurrent.Y - origin.Y) / scale);
    }

    private void EndMarquee(bool restoreSelection)
    {
        _marquee = false;
        StopAutoPan();
        if (restoreSelection) Selection?.SetMany(_marqueeSelection);
        _marqueeSelection = [];
        _marqueeAdditive = false;
        InvalidateVisual();
    }

    private void CommitMarquee()
    {
        if (Document is { } doc && Selection is { } selection)
        {
            IReadOnlyList<Element> hits = CurrentMarquee().Select(doc);
            selection.SetMany(_marqueeAdditive ? _marqueeSelection.Concat(hits) : hits);
        }
        EndMarquee(restoreSelection: false);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        // Space turns the next left drag into a pan, for as long as it is held. Not while
        // a gesture is already running: the hand is in the middle of saying something else.
        if (e.Key == Key.Space && !_dragging && !_resizing && !_rotating && !_marquee)
        {
            if (!_spaceHeld)
            {
                _spaceHeld = true;
                Cursor = SharedCursor(StandardCursorType.SizeAll);
            }

            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape)
        {
            // A gesture in progress outranks everything: it is the thing the key is most
            // likely aimed at, and leaving it running while doing something else would
            // commit it on release.
            if (CancelGesture())
            {
                e.Handled = true;
                return;
            }

            if (IsPlacing)
            {
                CancelRequested?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                return;
            }

            // Inside a group, Escape steps back out of it and leaves the whole group
            // selected, rather than dropping the selection altogether.
            if (_enteredGroup is not null)
            {
                _enteredGroup = null;
                if (Document is { } groupDoc && Selection is { Primary: { } member } groupSelection)
                {
                    groupSelection.SetMany(Groups.Members(groupDoc, member));
                }

                InvalidateVisual();
                e.Handled = true;
                return;
            }

            // Nothing to cancel, so Escape means what it means in every editor.
            if (Selection is { Count: > 0 })
            {
                Selection.Clear();
                e.Handled = true;
            }

            return;
        }

        // Ctrl + Tab belongs to whatever is switching between panes or windows, so only a
        // bare Tab and Shift + Tab step the selection.
        if (e.Key == Key.Tab && !e.KeyModifiers.HasFlag(KeyModifiers.Control) &&
            Document is { } tabDoc && Selection is { } tabSelection)
        {
            // Handled only when there was something to step to. On an empty label Tab keeps
            // its usual meaning and moves focus off the canvas, which is the one way out for
            // someone working without a pointer.
            if (CycleSelection(tabDoc, tabSelection, deeper: !e.KeyModifiers.HasFlag(KeyModifiers.Shift)))
            {
                e.Handled = true;
                return;
            }
        }

        if (Selection is not { Count: > 0 } selection || Document is not { } doc)
        {
            return;
        }

        if (e.Key == Key.Delete)
        {
            DeleteRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
            return;
        }

        // Ctrl with an arrow is not a nudge: it is the z-order step, which the window
        // handles beside the rest of the Ctrl shortcuts. Handling it here would swallow it
        // before it ever got there, since the canvas is what has focus.
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            return;
        }

        int step = DesignGrid.NudgeStep(doc, SnapToGrid,
            e.KeyModifiers.HasFlag(KeyModifiers.Alt), e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        (int dx, int dy) = e.Key switch
        {
            Key.Left => (-step, 0),
            Key.Right => (step, 0),
            Key.Up => (0, -step),
            Key.Down => (0, step),
            _ => (0, 0),
        };

        if (dx == 0 && dy == 0)
        {
            return;
        }

        // Nudge the whole selection with the same clamped delta.
        _dragItems.Clear();
        foreach (Element element in selection.Items.Where(el => !Groups.IsHeld(doc, el)))
        {
            _dragItems.Add((element, element.X, element.Y));
        }

        if (_dragItems.Count == 0)
        {
            return;
        }

        (dx, dy) = ClampGroupDelta(doc, dx, dy);
        foreach ((Element element, int startX, int startY) in _dragItems)
        {
            element.X = startX + dx;
            element.Y = startY + dy;
        }

        _dragItems.Clear();
        DocumentEdited?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
        e.Handled = true;
    }
}
