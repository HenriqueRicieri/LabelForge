using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace LabelForge.App.Views;

public partial class DesignerView
{
    private bool _arrangingInspector;
    private bool _shortWorkspace;
    private double _inspectorWidth = 320;
    private bool _inspectorCollapsed;
    private bool _compactInspector;
    private bool _compactInspectorOpen;

    private void InitializeWorkspace()
    {
        SizeChanged += (_, _) =>
        {
            bool shortWorkspace = Bounds.Height < 520;
            if (shortWorkspace && !_shortWorkspace) SourcePane.ZplPanel.IsExpanded = false;
            _shortWorkspace = shortWorkspace;
            SourcePane.ZplText.Height = Math.Clamp(Bounds.Height * 0.22, 50, 140);
            UpdateWorkspaceLayout();
        };
        WorkspaceGrid.SizeChanged += (_, _) => UpdateWorkspaceLayout();
        WorkspaceGrid.ColumnDefinitions[3].PropertyChanged += (_, change) =>
        {
            if (change.Property == ColumnDefinition.WidthProperty && !_arrangingInspector &&
                !_compactInspector && !_inspectorCollapsed)
                _inspectorWidth = WorkspaceGrid.ColumnDefinitions[3].Width.Value;
        };
    }

    internal void OnHideInspector(object? sender, RoutedEventArgs e)
    {
        if (_compactInspector) _compactInspectorOpen = false;
        else _inspectorCollapsed = true;
        UpdateWorkspaceLayout();
    }

    private void OnToggleInspector(object? sender, RoutedEventArgs e)
    {
        if (_compactInspector) _compactInspectorOpen = !_compactInspectorOpen;
        else _inspectorCollapsed = !_inspectorCollapsed;
        UpdateWorkspaceLayout();
    }

    private void RevealInspector()
    {
        if (_compactInspector) _compactInspectorOpen = true;
        else _inspectorCollapsed = false;
        UpdateWorkspaceLayout();
    }

    private void UpdateWorkspaceLayout()
    {
        double available = WorkspaceGrid.Bounds.Width;
        if (available <= 0) return;

        bool compact = available < 728; // 84 rail + 4 divider + 280 inspector + 360 canvas.
        if (compact != _compactInspector)
        {
            _compactInspector = compact;
            _compactInspectorOpen = false;
        }

        bool docked = !compact && !_inspectorCollapsed;
        var column = WorkspaceGrid.ColumnDefinitions[3];
        _arrangingInspector = true;
        try
        {
            column.MinWidth = docked ? 280 : 0;
            column.MaxWidth = docked ? Math.Min(420, available - 448) : double.PositiveInfinity;
            column.Width = new GridLength(docked ? Math.Clamp(_inspectorWidth, 280, column.MaxWidth) : 0);
            WorkspaceGrid.ColumnDefinitions[2].Width = new GridLength(docked ? 4 : 0);
        }
        finally
        {
            _arrangingInspector = false;
        }
        InspectorSplitter.IsVisible = docked;

        Grid.SetColumn(InspectorPane, compact ? 0 : 3);
        Grid.SetColumnSpan(InspectorPane, compact ? 4 : 1);
        InspectorPane.ZIndex = compact ? 10 : 0;
        InspectorPane.Width = compact ? Math.Max(0, Math.Min(_inspectorWidth, available - 16)) : double.NaN;
        InspectorPane.HorizontalAlignment = compact ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        InspectorPane.IsVisible = compact ? _compactInspectorOpen : !_inspectorCollapsed;
        ShowInspectorButton.IsVisible = !InspectorPane.IsVisible;
    }
}
