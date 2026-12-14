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
    public DesignerOutline() => InitializeComponent();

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
            vm.FindNextOutline();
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
