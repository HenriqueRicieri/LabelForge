using Avalonia.Controls;
using Avalonia.Interactivity;

namespace LabelForge.App.Views;

public partial class DesignerFooter : UserControl
{
    public DesignerFooter() => InitializeComponent();

    internal DesignerView Host { private get; set; } = null!;

    private void OnCheckForUpdates(object? sender, RoutedEventArgs e) => Host.OnCheckForUpdates(sender, e);

    private void OnOpenPreflight(object? sender, RoutedEventArgs e) => Host.OnOpenPreflight(sender, e);
}
