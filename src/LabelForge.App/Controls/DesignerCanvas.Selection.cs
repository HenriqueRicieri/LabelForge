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
            Header = Localization.Localizer.F("Ruler.InsertGuideAt", CmText(guideDots, doc)),
        };
        insert.Click += (_, _) => InsertGuide(doc, axis, guideDots);
        menu.Items.Add(insert);

        if (doc.VerticalGuides.Count + doc.HorizontalGuides.Count > 0)
        {
            var removeAll = new MenuItem { Header = Localization.Localizer.T("Ruler.RemoveAllGuides") };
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
        var remove = new MenuItem { Header = Localization.Localizer.F("Ruler.RemoveGuideAt", CmText(guides[index], doc)) };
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
}
