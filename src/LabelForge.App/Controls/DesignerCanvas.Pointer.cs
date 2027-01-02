using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LabelForge.Core.Editing;
using LabelForge.Core.Model;

namespace LabelForge.App.Controls;

public sealed partial class DesignerCanvas
{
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
                    ? ElementResizer.CaptureText(text, doc.Dpmm) : null;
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
}
