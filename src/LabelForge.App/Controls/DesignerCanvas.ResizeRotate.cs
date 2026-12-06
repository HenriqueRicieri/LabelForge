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
}
