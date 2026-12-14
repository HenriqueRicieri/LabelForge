using Avalonia.Controls;
using Avalonia.Interactivity;

namespace LabelForge.App.Views;

public partial class DesignerInspector : UserControl
{
    public DesignerInspector() => InitializeComponent();

    internal DesignerView Host { private get; set; } = null!;

    private void OnHideInspector(object? sender, RoutedEventArgs e) => Host.OnHideInspector(sender, e);

    private void OnShowShortcuts(object? sender, RoutedEventArgs e) => Host.OnShowShortcuts(sender, e);

    private void OnImportFieldCatalog(object? sender, RoutedEventArgs e) => Host.OnImportFieldCatalog(sender, e);

    private void OnAddCatalogFieldClick(object? sender, RoutedEventArgs e) => Host.OnAddCatalogFieldClick(sender, e);

    private void OnInsertCatalogMarkerClick(object? sender, RoutedEventArgs e) => Host.OnInsertCatalogMarkerClick(sender, e);

    private void OnLoadCsvClick(object? sender, RoutedEventArgs e) => Host.OnLoadCsvClick(sender, e);

    private void OnExportTemplateCsvClick(object? sender, RoutedEventArgs e) => Host.OnExportTemplateCsvClick(sender, e);

    private void OnCsvIssueRowClick(object? sender, RoutedEventArgs e) => Host.OnCsvIssueRowClick(sender, e);

    private void OnPreflightItemClick(object? sender, RoutedEventArgs e) => Host.OnPreflightItemClick(sender, e);
}
