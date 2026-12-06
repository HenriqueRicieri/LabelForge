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
