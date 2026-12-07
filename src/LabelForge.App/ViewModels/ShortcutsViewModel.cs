using System.Collections.Generic;
using LabelForge.App.Localization;

namespace LabelForge.App.ViewModels;

/// <param name="Keys">The keys or the gesture, written the way a person says them.</param>
/// <param name="Does">What it does, in the same words the menus use for it.</param>
public sealed record ShortcutEntry(string Keys, string Does);

/// <param name="Note">Something the list itself cannot say, or empty.</param>
public sealed record ShortcutGroup(string Title, string Note, IReadOnlyList<ShortcutEntry> Entries)
{
    public bool HasNote => Note.Length > 0;
}

/// <summary>
/// What the designer answers to, written down in the active UI language.
/// </summary>
public sealed class ShortcutsViewModel
{
    private static string T(string key) => Localizer.T(key);

    public IReadOnlyList<ShortcutGroup> Groups { get; } =
    [
        new(T("Shortcuts.Group.File"), string.Empty,
        [
            new("Ctrl + N", T("Shortcuts.File.New")),
            new("Ctrl + O", T("Shortcuts.File.Open")),
            new("Ctrl + S", T("Shortcuts.File.Save")),
        ]),

        new(T("Shortcuts.Group.Editing"), T("Shortcuts.Group.Editing.Note"),
        [
            new("Ctrl + Z", T("Shortcuts.Edit.Undo")),
            new("Ctrl + Y  /  Ctrl + Shift + Z", T("Shortcuts.Edit.Redo")),
            new("Ctrl + X", T("Shortcuts.Edit.Cut")),
            new("Ctrl + C", T("Shortcuts.Edit.Copy")),
            new("Ctrl + V", T("Shortcuts.Edit.Paste")),
            new("Ctrl + Shift + V", T("Shortcuts.Edit.PasteInPlace")),
            new("Ctrl + D", T("Shortcuts.Edit.Duplicate")),
            new("F2", T("Shortcuts.Edit.F2")),
            new("Ctrl + Enter", T("Shortcuts.Edit.NextField")),
            new("Ctrl + Shift + Enter", T("Shortcuts.Edit.PrevField")),
            new("Ctrl + ]  /  Ctrl + [", T("Shortcuts.Edit.ZOrder")),
            new("Ctrl + Shift + Up / Down", T("Shortcuts.Edit.ZOrderAlt")),
            new("Delete", T("Shortcuts.Edit.Delete")),
            new("Escape", T("Shortcuts.Edit.EscInsert")),
        ]),

        new(T("Shortcuts.Group.Moving"), T("Shortcuts.Group.Moving.Note"),
        [
            new(T("Shortcuts.Keys.Arrows"), T("Shortcuts.Move.Arrows")),
            new(T("Shortcuts.Keys.ShiftArrows"), T("Shortcuts.Move.ShiftArrows")),
            new(T("Shortcuts.Keys.AltArrows"), T("Shortcuts.Move.AltArrows")),
            new(T("Shortcuts.Keys.Drag"), T("Shortcuts.Move.Drag")),
            new(T("Shortcuts.Keys.ShiftDrag"), T("Shortcuts.Move.ShiftDrag")),
            new(T("Shortcuts.Keys.CtrlDrag"), T("Shortcuts.Move.CtrlDrag")),
            new(T("Shortcuts.Keys.AltDrag"), T("Shortcuts.Move.AltDrag")),
            new(T("Shortcuts.Keys.DragHandle"), T("Shortcuts.Move.DragHandle")),
            new(T("Shortcuts.Keys.DragMultiHandle"), T("Shortcuts.Move.DragMultiHandle")),
            new(T("Shortcuts.Keys.CtrlDragHandle"), T("Shortcuts.Move.CtrlDragHandle")),
            new(T("Shortcuts.Keys.ShiftDragCorner"), T("Shortcuts.Move.ShiftDragCorner")),
            new(T("Shortcuts.Keys.DragRoundHandle"), T("Shortcuts.Move.DragRoundHandle")),
            new("Ctrl + R", T("Shortcuts.Move.CtrlR")),
            new(T("Shortcuts.Keys.EscDrag"), T("Shortcuts.Move.EscDrag")),
        ]),

        new(T("Shortcuts.Group.Drawing"), T("Shortcuts.Group.Drawing.Note"),
        [
            new(T("Shortcuts.Keys.ArmedTool"), T("Shortcuts.Draw.Armed")),
            new(T("Shortcuts.Keys.ShiftAltDraw"), T("Shortcuts.Draw.Modifiers")),
        ]),

        new(T("Shortcuts.Group.Selecting"), T("Shortcuts.Group.Selecting.Note"),
        [
            new(T("Shortcuts.Keys.Click"), T("Shortcuts.Select.Click")),
            new(T("Shortcuts.Keys.DoubleClick"), T("Shortcuts.Select.DoubleClick")),
            new(T("Shortcuts.Keys.CtrlShiftClick"), T("Shortcuts.Select.CtrlShiftClick")),
            new(T("Shortcuts.Keys.AltClick"), T("Shortcuts.Select.AltClick")),
            new("Ctrl + A", T("Shortcuts.Select.CtrlA")),
            new("Ctrl + G", T("Shortcuts.Select.CtrlG")),
            new("Ctrl + Shift + G", T("Shortcuts.Select.CtrlShiftG")),
            new(T("Shortcuts.Keys.DoubleClickGroup"), T("Shortcuts.Select.DoubleClickGroup")),
            new(T("Shortcuts.Keys.AltClickGroup"), T("Shortcuts.Select.AltClickGroup")),
            new("Tab  /  Shift + Tab", T("Shortcuts.Select.Tab")),
            new("Esc", T("Shortcuts.Select.Esc")),
            new(T("Shortcuts.Keys.DragRight"), T("Shortcuts.Select.DragRight")),
            new(T("Shortcuts.Keys.DragLeft"), T("Shortcuts.Select.DragLeft")),
            new(T("Shortcuts.Keys.CtrlShiftArea"), T("Shortcuts.Select.CtrlShiftArea")),
            new(T("Shortcuts.Keys.EscArea"), T("Shortcuts.Select.EscArea")),
            new(T("Shortcuts.Keys.RightClickElem"), T("Shortcuts.Select.RightClickElem")),
            new(T("Shortcuts.Keys.RightClickEmpty"), T("Shortcuts.Select.RightClickEmpty")),
        ]),

        new(T("Shortcuts.Group.View"), T("Shortcuts.Group.View.Note"),
        [
            new(T("Shortcuts.Keys.CtrlWheel"), T("Shortcuts.View.CtrlWheel")),
            new(T("Shortcuts.Keys.Wheel"), T("Shortcuts.View.Wheel")),
            new(T("Shortcuts.Keys.ShiftWheel"), T("Shortcuts.View.ShiftWheel")),
            new(T("Shortcuts.Keys.MiddleDrag"), T("Shortcuts.View.MiddleDrag")),
            new("Ctrl + =  /  Ctrl + -", T("Shortcuts.View.CtrlPlusMinus")),
            new("Ctrl + 1", T("Shortcuts.View.Ctrl1")),
            new(T("Shortcuts.Keys.SpaceDrag"), T("Shortcuts.View.SpaceDrag")),
            new("Ctrl + 0", T("Shortcuts.View.Ctrl0")),
            new("Ctrl + Shift + 0", T("Shortcuts.View.CtrlShift0")),
        ]),

        new(T("Shortcuts.Group.Rulers"), T("Shortcuts.Group.Rulers.Note"),
        [
            new(T("Shortcuts.Keys.HoldRuler"), T("Shortcuts.Rulers.Hold")),
            new(T("Shortcuts.Keys.DoubleClickRuler"), T("Shortcuts.Rulers.DoubleClick")),
            new(T("Shortcuts.Keys.RightClickRuler"), T("Shortcuts.Rulers.RightClick")),
            new(T("Shortcuts.Keys.DragGuide"), T("Shortcuts.Rulers.DragGuide")),
            new(T("Shortcuts.Keys.RightClickGuide"), T("Shortcuts.Rulers.RightClickGuide")),
        ]),
    ];
}
