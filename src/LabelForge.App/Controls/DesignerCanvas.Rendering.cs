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
        DotRect bounds = SelectionScale.GetBounds(selection.Items, doc.Dpmm);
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
}
