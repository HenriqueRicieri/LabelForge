using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace LabelForge.App.Views;

public partial class DesignerView
{
    private void OnFindField(object? sender, RoutedEventArgs e) => ShowFieldSearch();
    private void OnCloseFieldSearch(object? sender, RoutedEventArgs e) => CloseFieldSearch();
    private void OnEditFoundField(object? sender, RoutedEventArgs e) => EditFoundField();
    private void OnPreviousMatch(object? sender, RoutedEventArgs e) => MoveMatch(true);
    private void OnNextMatch(object? sender, RoutedEventArgs e) => MoveMatch(false);

    private void ShowFieldSearch()
    {
        if (ViewModel is not { IsGestureActive: false, IsPlacing: false }) return;
        LabelSetupBar.IsVisible = false;
        FieldSearchBar.IsVisible = true;
        OutlinePane.SearchRow.IsVisible = false;
        UpdateWorkspaceLayout();
        Dispatcher.UIThread.Post(() =>
        {
            if (!FieldSearchBar.IsVisible) return;
            FieldSearchInput.Focus();
            FieldSearchInput.SelectAll();
        }, DispatcherPriority.Loaded);
    }

    private void CloseFieldSearch()
    {
        if (ViewModel is { } vm) vm.OutlineFindText = string.Empty;
        FieldSearchBar.IsVisible = false;
        LabelSetupBar.IsVisible = true;
        OutlinePane.SearchRow.IsVisible = true;
        UpdateWorkspaceLayout();
        Canvas.Focus();
    }

    private void EditFoundField()
    {
        if (ViewModel?.CanEditFoundField != true) return;
        CloseFieldSearch();
        FocusSelectedField();
    }

    private void OnFieldSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Up or Key.Down)) return;
        MoveMatch(e.Key == Key.Up || (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Shift)));
        e.Handled = true;
    }

    private void MoveMatch(bool previous)
    {
        if (ViewModel is not { } vm) return;
        if (previous) vm.FindPreviousOutline();
        else vm.FindNextOutline();
        RevealOutlineSelection();
        FieldSearchInput.Focus();
    }
}
