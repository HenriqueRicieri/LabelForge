using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LabelForge.App.Localization;
using LabelForge.App.ViewModels;

namespace LabelForge.App.Views;

public partial class DesignerOutline : UserControl
{
    private bool _updatingList;
    private DesignerViewModel? _owner;

    public DesignerOutline()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_owner != null)
            {
                _owner.Selection.Changed -= QueueSelection;
                _owner.PropertyChanged -= OutlineChanged;
            }
            _owner = ViewModel;
            if (_owner != null)
            {
                _owner.Selection.Changed += QueueSelection;
                _owner.PropertyChanged += OutlineChanged;
                QueueSelection(null, EventArgs.Empty);
            }
        };
        bool toggle = false;
        ElementsList.AddHandler(PointerPressedEvent, (_, e) => toggle = e.KeyModifiers == KeyModifiers.Control,
            RoutingStrategies.Tunnel);
        ElementsList.AddHandler(KeyDownEvent, (_, e) => toggle = e.KeyModifiers == KeyModifiers.Control,
            RoutingStrategies.Tunnel);
        ElementsList.SelectionChanged += (_, e) =>
        {
            if (_updatingList || _owner is null || e.Source != ElementsList) return;
            _owner.SelectOutlineRows(ElementsList.SelectedItems!.OfType<ElementOutlineViewModel>(),
                e.AddedItems.OfType<ElementOutlineViewModel>().LastOrDefault(),
                toggle ? e.RemovedItems.OfType<ElementOutlineViewModel>().FirstOrDefault() : null);
        };
    }

    private void OutlineChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DesignerViewModel.OutlineHeader)) QueueSelection(sender, e);
    }

    // Let ListBox finish its input transaction before reflecting expanded groups.
    private void QueueSelection(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_owner is not { } vm || ElementsList.SelectedItems is not { } items) return;
        _updatingList = true;
        try
        {
            var rows = vm.Outline.Where(r => !r.IsGroupHeader && vm.Selection.Contains(r.Element)).ToHashSet();
            for (int i = items.Count - 1; i >= 0; i--)
                if (!rows.Remove((ElementOutlineViewModel)items[i]!)) items.RemoveAt(i);
            foreach (var row in rows) items.Add(row);
            if (ElementsList.IsEffectivelyVisible && vm.SelectedOutlineRow is { } primary)
                ElementsList.ScrollIntoView(primary);
        }
        finally
        {
            _updatingList = false;
        }
    });

    internal void UseSidebarLayout()
    {
        var grid = (Grid)Content!;
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        OutlineActions.LastChildFill = false;
        OutlineActions.Children.Remove(OutlineTitle);
        OutlineTitle.Opacity = 1;
        OutlineTitle.FontWeight = Avalonia.Media.FontWeight.SemiBold;
        OutlineTitle.Margin = new Thickness(4, 6, 4, 8);
        grid.Children.Add(OutlineTitle);
        Grid.SetRow(OutlineActions, 4);

        SearchRow.RowDefinitions = new RowDefinitions("Auto,Auto");
        Grid.SetColumn(SearchStatus, 0);
        Grid.SetRow(SearchStatus, 1);
        Grid.SetColumnSpan(SearchStatus, 3);
    }

    internal DesignerView Host { private get; set; } = null!;

    private void OnEditSelectedField(object? sender, RoutedEventArgs e) => Host.OnEditSelectedField(sender, e);

    private void OnNextQuickField(object? sender, RoutedEventArgs e) => Host.OnNextQuickField(sender, e);

    private void OnPreviousQuickField(object? sender, RoutedEventArgs e) => Host.OnPreviousQuickField(sender, e);

    private DesignerViewModel? ViewModel => DataContext as DesignerViewModel;

    private void OnOutlineFindTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (sender is TextBox box && ViewModel is { } vm)
        {
            vm.OutlineFindText = box.Text ?? string.Empty;
            ScrollToFoundOutline();
        }
    }

    private void OnOutlineFindKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) vm.FindPreviousOutline();
            else vm.FindNextOutline();
            ScrollToFoundOutline();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.OutlineFindText = string.Empty;
            e.Handled = true;
        }
    }

    private void OnClearOutlineFind(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            vm.OutlineFindText = string.Empty;
            OutlineFindBox.Focus();
        }
    }

    private void ScrollToFoundOutline()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (ElementsList.IsEffectivelyVisible &&
                ViewModel is { SelectedOutlineRow: { } row } vm &&
                !string.IsNullOrWhiteSpace(vm.OutlineFindText) &&
                vm.OutlineFindStatus != Localizer.T("Outline.NoMatches"))
            {
                ElementsList.ScrollIntoView(row);
            }
        }, DispatcherPriority.Background);
    }

    private void OnFieldBoxAttached(object? sender, VisualTreeAttachmentEventArgs e) => Host.OnFieldBoxAttached(sender, e);
}
