using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LabelForge.App.Services;
using LabelForge.App.ViewModels;
using LabelForge.Core.Io;
using LabelForge.Core.Model;

namespace LabelForge.App.Views;

public partial class DesignerView
{
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null)
        {
            _topLevel.KeyDown += OnTopLevelKeyDown;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel is not null)
        {
            _topLevel.KeyDown -= OnTopLevelKeyDown;
            _topLevel = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void OnTopLevelKeyDown(object? sender, KeyEventArgs e)
    {
        // The handler sits on the window; ignore shortcuts while another tab is
        // active. Text boxes handle their own Ctrl+Z and mark the event handled
        // before it bubbles up here.
        if (!IsEffectivelyVisible || ViewModel is not { } vm)
        {
            return;
        }

        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            ShowFieldSearch();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && vm.IsPlacing)
        {
            if (!Canvas.CancelPendingDraw())
            {
                vm.CancelInsert();
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && FieldSearchBar.IsVisible)
        {
            CloseFieldSearch();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F2 && e.KeyModifiers == KeyModifiers.None && vm.IsSingleSelection)
        {
            if (FieldSearchBar.IsVisible) EditFoundField();
            else FocusSelectedField();
            e.Handled = true;
            return;
        }

        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            return;
        }

        switch (e.KeySymbol)
        {
            case "=" or "+":
                Canvas.ZoomBy(1.25);
                e.Handled = true;
                return;

            case "-" or "_":
                Canvas.ZoomBy(1 / 1.25);
                e.Handled = true;
                return;
        }

        // The brackets are the convention for stepping through the stacking order, and they
        // are the one binding that cannot be written down as a key: Windows names these keys
        // after a US keyboard, and on the ABNT2 layout this app is written for the key it
        // calls OEM_6 types "[" while on a US layout the same name types "]". Binding the key
        // would swap the two commands depending on whose keyboard it is.
        //
        // Matching the character instead was the first answer and it is wrong on Windows,
        // where a bracket held with Ctrl arrives as a control character and KeySymbol is
        // never a bracket at all: measured, and confirmed by the keys doing nothing. So on
        // Windows the layout is asked which key carries the bracket, per keydown because a
        // layout switch needs no restart, and that is what e.Key is compared against.
        // Everywhere else the character does arrive and the character is matched. Where
        // neither answers, Ctrl+Shift+Up and Down are bound beside them.
        if (BracketPressed(e, '[', "{"))
        {
            if (vm.SendBackwardCommand.CanExecute(null))
            {
                vm.SendBackwardCommand.Execute(null);
            }

            e.Handled = true;
            return;
        }

        if (BracketPressed(e, ']', "}"))
        {
            if (vm.BringForwardCommand.CanExecute(null))
            {
                vm.BringForwardCommand.Execute(null);
            }

            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            // The zoom keys' fallback, for the same case the brackets have Ctrl+Shift+Up and
            // Down for. Unlike the brackets these two ARE safe to bind by key: minus and
            // equals sit on the same keys under both the US layout Windows names them after
            // and the ABNT2 one this app is written for, so the name and the character agree.
            // Never reached while the character comes through, and the only thing standing
            // between the shortcuts window and a key that does nothing when it does not.
            case Key.OemPlus or Key.Add:
                Canvas.ZoomBy(1.25);
                e.Handled = true;
                break;

            case Key.OemMinus or Key.Subtract:
                Canvas.ZoomBy(1 / 1.25);
                e.Handled = true;
                break;

            case Key.Up when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                if (vm.BringForwardCommand.CanExecute(null))
                {
                    vm.BringForwardCommand.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.Down when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                if (vm.SendBackwardCommand.CanExecute(null))
                {
                    vm.SendBackwardCommand.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.N:
                OnNewFile(sender, new RoutedEventArgs());
                e.Handled = true;
                break;

            case Key.O:
                OnOpenFile(sender, new RoutedEventArgs());
                e.Handled = true;
                break;

            case Key.S:
                OnSaveFile(sender, new RoutedEventArgs());
                e.Handled = true;
                break;

            case Key.C:
                if (vm.CopyCommand.CanExecute(null))
                {
                    vm.CopyCommand.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.X:
                if (vm.CutCommand.CanExecute(null))
                {
                    vm.CutCommand.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.V when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                if (vm.PasteInPlaceCommand.CanExecute(null))
                {
                    vm.PasteInPlaceCommand.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.V:
                if (vm.PasteCommand.CanExecute(null))
                {
                    vm.PasteCommand.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.D:
                if (vm.DuplicateCommand.CanExecute(null))
                {
                    vm.DuplicateCommand.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.A:
                if (vm.SelectAllCommand.CanExecute(null))
                {
                    vm.SelectAllCommand.Execute(null);
                }

                e.Handled = true;
                break;

            // Ctrl + R is the ruler toggle in most tools, which is why the plan left this
            // key open. Here the rulers are permanent and have no command at all, so the key
            // is free and it is the one R suggests.
            case Key.G when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                if (vm.UngroupSelectionCommand.CanExecute(null))
                {
                    vm.UngroupSelectionCommand.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.G:
                if (vm.GroupSelectionCommand.CanExecute(null))
                {
                    vm.GroupSelectionCommand.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.R:
                if (vm.Rotate90Command.CanExecute(null))
                {
                    vm.Rotate90Command.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.D0 or Key.NumPad0 when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                Canvas.ZoomToSelection();
                e.Handled = true;
                break;

            case Key.D0 or Key.NumPad0:
                Canvas.ResetView();
                e.Handled = true;
                break;

            case Key.D1 or Key.NumPad1:
                Canvas.SetZoom(1);
                e.Handled = true;
                break;

            case Key.Z when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
            case Key.Y:
                if (vm.RedoCommand.CanExecute(null))
                {
                    vm.RedoCommand.Execute(null);
                }

                e.Handled = true;
                break;

            case Key.Z:
                if (vm.UndoCommand.CanExecute(null))
                {
                    vm.UndoCommand.Execute(null);
                }

                e.Handled = true;
                break;
        }
    }

    /// <summary>
    /// Whether this keydown is the bracket key, asked the way the platform can answer it.
    /// On Windows the character is gone by the time the event arrives, so the layout is
    /// asked which key carries <paramref name="character"/> and that key is compared;
    /// elsewhere the character is there and it is compared, shifted form included.
    /// </summary>
    private static bool BracketPressed(KeyEventArgs e, char character, string shifted) =>
        OperatingSystem.IsWindows()
            ? KeyboardLayout.KeyThatTypes(character) is { } key && e.Key == key
            : e.KeySymbol == character.ToString() || e.KeySymbol == shifted;
}
