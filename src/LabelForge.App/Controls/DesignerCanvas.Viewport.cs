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
}
