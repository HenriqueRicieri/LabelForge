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

    private static readonly ElementBoundsCalculator FallbackBounds = new();

    private ElementBoundsCalculator _bounds => Document is { } document
        ? ElementBoundsCalculator.ForDocument(
            document,
            (DataContext as ViewModels.DesignerViewModel)?.ActiveCsvValues)
        : FallbackBounds;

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
}
