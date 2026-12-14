using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;

namespace LabelForge.App.Views;

public partial class DesignerView
{
    private readonly bool _hybrid = Environment.GetEnvironmentVariable("LABELFORGE_HYBRID") == "1";
    private bool _arrangingInspector;
    private bool _shortWorkspace;
    private double _inspectorWidth = 320;
    private bool _inspectorCollapsed;
    private bool _compactInspector;
    private bool _compactInspectorOpen;

    private void InitializeWorkspace()
    {
        if (_hybrid)
        {
            StackPanelsMenu.IsVisible = true;
            WorkspaceGrid.Classes.Add("hybrid");
            WorkspaceGrid.RowDefinitions = new RowDefinitions("*,Auto");
            BottomRegion.Children.Remove(SourcePane);
            Grid.SetColumn(SourcePane, 1);
            Grid.SetRow(SourcePane, 1);
            WorkspaceGrid.Children.Add(SourcePane);
            foreach (Control panel in new Control[] { CreationRail, OutlineDock, InspectorSplitter, InspectorPane })
                Grid.SetRowSpan(panel, 2);

            CreationRail.HorizontalAlignment = HorizontalAlignment.Left;
            CreationRail.Width = 72;
            CreationRail.Padding = new Thickness(4, 6);
            RepeatToolButton.Width = 64;
            _inspectorWidth = 296;
            OutlinePane.UseSidebarLayout();
            SourcePane.ZplPanel.IsExpanded = true;
        }

        SizeChanged += (_, _) =>
        {
            bool shortWorkspace = Bounds.Height < 520;
            if (shortWorkspace && !_shortWorkspace) SourcePane.ZplPanel.IsExpanded = false;
            _shortWorkspace = shortWorkspace;
            SourcePane.ZplText.Height = _hybrid
                ? Math.Clamp((Bounds.Height - 420) * 0.36, 56, 140)
                : Math.Clamp(Bounds.Height * 0.22, 50, 140);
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

    private void OnStackPanels(object? sender, RoutedEventArgs e) => UpdateWorkspaceLayout();

    private void DockOutline(bool split)
    {
        CancelOutlineDrag();
        bool selected = InspectorPane.InspectorTabs.SelectedItem == InspectorPane.ElementsTab;
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        bool restoreFocus = OutlinePane.IsKeyboardFocusWithin;
        if (split)
        {
            if (selected) InspectorPane.InspectorTabs.SelectedIndex = 0;
            InspectorPane.ElementsTab.Content = null;
            OutlineDock.Child = OutlinePane;
        }
        else
        {
            OutlineDock.Child = null;
            InspectorPane.ElementsTab.Content = OutlinePane;
        }
        InspectorPane.ElementsTab.IsVisible = !split;
        OutlineDock.IsVisible = split;
        if (!split && restoreFocus) InspectorPane.InspectorTabs.SelectedItem = InspectorPane.ElementsTab;
        Dispatcher.UIThread.Post(() =>
        {
            if (restoreFocus) focused?.Focus();
            RevealOutlineSelection();
        }, DispatcherPriority.Loaded);
    }

    private void RevealOutlineSelection()
    {
        if (OutlineDock.IsVisible && ViewModel?.SelectedOutlineRow is { } row)
            OutlinePane.ElementsList.ScrollIntoView(row);
    }

    private void UpdateWorkspaceLayout()
    {
        double available = WorkspaceGrid.Bounds.Width;
        if (available <= 0) return;

        double left = _hybrid ? 72 : 88;
        if (_hybrid)
        {
            StackPanelsMenu.IsEnabled = available >= 942;
            bool split = StackPanelsMenu.IsEnabled && !StackPanelsMenu.IsChecked;
            if (OutlineDock.IsVisible != split) DockOutline(split);
            if (split) left += available >= 1360 ? 226 : 190;
            WorkspaceGrid.ColumnDefinitions[0].Width = new GridLength(left);
        }

        bool compact = available < (_hybrid ? 716 : 728);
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
            column.MaxWidth = docked ? Math.Min(420, available - left - 364) : double.PositiveInfinity;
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
