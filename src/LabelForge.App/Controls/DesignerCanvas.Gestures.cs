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
}
