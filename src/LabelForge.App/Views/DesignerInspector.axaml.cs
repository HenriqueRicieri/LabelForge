using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LabelForge.App.ViewModels;

namespace LabelForge.App.Views;

public partial class DesignerInspector : UserControl
{
    public DesignerInspector()
    {
        InitializeComponent();
        PropertiesContent.PropertyChanged += (_, change) =>
        {
            if (change.Property != ContentControl.ContentProperty) return;

            // Undo rebuilds the editor for the same field. Keep its reading position.
            if (change.OldValue is ElementPropertiesViewModel previous &&
                change.NewValue is ElementPropertiesViewModel current &&
                previous.ElementId == current.ElementId) return;

            PropertiesScroll.ScrollToHome();
        };

        // A tab's content joins the visual tree only while that tab is selected.
        AssistantDisclosureText.AttachedToVisualTree += (_, _) => SetDisclosureShown(true);
        AssistantDisclosureText.DetachedFromVisualTree += (_, _) => SetDisclosureShown(false);
        AssistantDisclosureText.DataContextChanged += (_, _) =>
            SetDisclosureShown(AssistantDisclosureText.IsAttachedToVisualTree());
    }

    private void SetDisclosureShown(bool shown)
    {
        if (AssistantDisclosureText.DataContext is DesignerViewModel designer)
        {
            designer.Assistant.IsDisclosureShown = shown;
        }
    }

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
