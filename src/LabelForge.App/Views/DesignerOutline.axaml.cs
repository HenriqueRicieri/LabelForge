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
