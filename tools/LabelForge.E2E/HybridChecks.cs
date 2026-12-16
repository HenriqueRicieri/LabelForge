using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LabelForge.App.ViewModels;
using LabelForge.App.Views;
using LabelForge.Core.Model;

internal static class HybridChecks
{
    public static void Run(MainWindow window, DesignerViewModel designer, Func<MainViewModel> createShell, Action<string, bool> check, Action<int> pump)
    {
        var view = window.FindControl<DesignerView>("DesignerPane")!;
        var outline = view.InspectorPane.OutlinePane;
        var list = outline.FindControl<ListBox>("ElementsList")!;
        var edit = outline.FindControl<Button>("EditSelectedButton")!;
        var find = outline.FindControl<TextBox>("OutlineFindBox")!;
        var tabs = view.InspectorPane.FindControl<TabControl>("InspectorTabs")!;
        var source = view.SourcePane.FindControl<TextBox>("ZplText")!;
        var document = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        for (int i = 0; i < 19; i++)
            document.Elements.Add(new TextElement { Name = $"Field {i}", X = 36, Y = 20 * i,
                Text = "##LOT##", FontHeightDots = 18, ZOrder = i });
        document.Elements[0].GroupId = document.Elements[1].GroupId = Guid.NewGuid();
        designer.LoadDocument(document, path: null);
        pump(500);
        string original = designer.GeneratedZpl;
        foreach (var (width, height) in new[] { (1024, 640), (1200, 760), (1366, 768), (1440, 900), (941, 640), (942, 640) })
        {
            window.Width = width;
            window.Height = height;
            pump(200);
            if (width == 941)
            {
                tabs.SelectedIndex = 1;
                pump(150);
                check("Narrow windows retain Elements in the inspector", list.IsAttachedToVisualTree() && list.IsEffectivelyVisible);
                continue;
            }
            check($"{width} shows one outline beside Properties and source", tabs.SelectedIndex == 0 &&
                source.IsEffectivelyVisible && view.GetVisualDescendants().Count(c => c is DesignerOutline) == 1 &&
                list.TranslatePoint(default, window)?.X < source.TranslatePoint(default, window)?.X);
            check($"{width} keeps quick actions below the list", edit.TranslatePoint(default, list)?.Y >= list.Bounds.Height);
            check($"{width} shows at least five complete rows", list.GetRealizedContainers().Count(c =>
                c.TranslatePoint(default, list) is { } p && p.Y >= 0 && p.Y + c.Bounds.Height <= list.Bounds.Height) >= 5);
        }
        check("Resizing preserves document and history", designer.GeneratedZpl == original && !designer.CanUndo && !designer.IsDirty);
        window.Height = 900;
        pump(150);
        designer.Selection.Set(designer.Document.Elements[2]);
        pump(150);
        window.Height = 640;
        pump(200);
        var compactText = source.GetVisualDescendants().OfType<TextPresenter>().Single();
        var primaryRect = compactText.TextLayout.HitTestTextPosition(source.SelectionStart);
        check("Compact source keeps the primary field in view",
            compactText.TranslatePoint(primaryRect.Center, source) is { } pointInSource &&
            new Rect(source.Bounds.Size).Contains(pointInSource));
        find.Focus();
        find.Text = "Field 12";
        pump(250);
        check("Search links duplicate markers by identity", designer.SelectedElement?.Name == "Field 12" &&
            source.SelectedText?.Contains("^FO36,240") == true && tabs.SelectedIndex == 0);
        check("Outline highlights the matching field", list.SelectedItem is ElementOutlineViewModel row &&
            ReferenceEquals(row.Element, designer.SelectedElement));
        var elements = designer.Document.Elements;
        void Click(Point point, RawInputModifiers modifiers)
        {
            window.MouseDown(point, MouseButton.Left, modifiers);
            window.MouseUp(point, MouseButton.Left, modifiers);
            pump(180);
        }
        void PickRow(int index, RawInputModifiers modifiers)
        {
            var target = designer.Outline.Single(r => !r.IsGroupHeader && r.Element == elements[index]);
            list.ScrollIntoView(target);
            pump(100);
            var container = list.ContainerFromItem(target)!;
            Click(container.TranslatePoint(new Point(30, container.Bounds.Height / 2), window)!.Value, modifiers);
        }
        PickRow(14, RawInputModifiers.Control);
        check("Ctrl-click adds a nonadjacent row", designer.SelectionCount == 2 &&
            designer.Selection.Contains(elements[12]) && designer.Selection.Contains(elements[14]));
        PickRow(16, RawInputModifiers.Shift);
        check("Shift-click extends a range", designer.SelectionCount >= 3 && designer.Selection.Contains(elements[15]));
        PickRow(1, RawInputModifiers.None);
        check("Group selection marks both members", designer.SelectionCount == 2 && list.SelectedItems?.Count == 2);
        PickRow(0, RawInputModifiers.None);
        check("Plain click on a selected member keeps its group", designer.SelectionCount == 2 && designer.SelectedElement == elements[0]);
        PickRow(0, RawInputModifiers.Control);
        check("Ctrl-click removes a group", designer.SelectionCount == 0);
        designer.Selection.Set(elements[12]);
        find.Focus();
        designer.Selection.SetMany([elements[14], elements[12]]);
        pump(150);
        check("Canvas multi-selection marks both rows and keeps search focused",
            list.SelectedItems?.Count == 2 && find.IsFocused && designer.HasMultiSelection);
        void Follow(int offset, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            source.Focus();
            source.CaretIndex = offset;
            window.KeyPress(Key.Enter, modifiers, PhysicalKey.Enter, null);
            pump(150);
        }
        tabs.SelectedIndex = 2;
        Follow(original.IndexOf("^FO36,40", StringComparison.Ordinal));
        check("Enter follows a duplicate field outside the search without switching tabs",
            designer.SelectedElement == elements[2] && designer.IsSingleSelection && source.IsFocused &&
            find.Text == "Field 12" && tabs.SelectedIndex == 2);
        tabs.SelectedIndex = 0;
        Follow(0);
        check("Global commands preserve selection", designer.SelectedElement == elements[2] && source.CaretIndex == 0);
        Follow(original.IndexOf("^FO36,20^", StringComparison.Ordinal), RawInputModifiers.Control);
        check("Ctrl+Enter adds a whole group", designer.SelectionCount == 3 &&
            elements.Take(3).All(designer.Selection.Contains) && source.IsFocused);
        check("Secondary ranges are visible", view.SourcePane.FindControl<Canvas>("Highlights")!.Children.Count > 0);
        Follow(original.IndexOf("^FO36,0^", StringComparison.Ordinal), RawInputModifiers.Control);
        check("Ctrl+Enter removes a whole group", designer.IsSingleSelection && designer.SelectedElement == elements[2]);
        var presenter = source.GetVisualDescendants().OfType<TextPresenter>().Single();
        var hit = presenter.TextLayout.HitTestTextPosition(original.IndexOf("^FO36,20^", StringComparison.Ordinal) + 3);
        Click(presenter.TranslatePoint(hit.Center, window)!.Value, RawInputModifiers.None);
        check("Clicking generated code follows the clicked group member",
            designer.SelectionCount == 2 && designer.SelectedElement == elements[1] && source.IsFocused);
        var other = presenter.TextLayout.HitTestTextPosition(original.IndexOf("^FO36,40^", StringComparison.Ordinal) + 4);
        Click(presenter.TranslatePoint(other.Center, window)!.Value, RawInputModifiers.Control);
        check("Ctrl-click in source adds a field", designer.SelectionCount == 3 && designer.SelectedElement == elements[2]);
        designer.Selection.Clear();
        pump(100);
        check("Clear removes stale source and list highlights", source.SelectionStart == source.SelectionEnd && list.SelectedItems?.Count == 0);
        designer.Selection.Set(elements[12]);
        pump(150);
        var field = (TextPropertiesViewModel)designer.SelectionProperties!;
        void WaitForField(string command)
        {
            // Rendering runs off-thread and can take longer on a busy build host.
            for (int attempt = 0; attempt < 40; attempt++)
            {
                pump(50);
                if (source.SelectedText?.Contains(command) == true && list.SelectedItem is ElementOutlineViewModel item &&
                    item.Element == designer.SelectedElement) break;
            }
        }
        field.X = field.UseDots ? 80 : 1;
        WaitForField("^FO80,240");
        check("Editing keeps the generated range selected", source.SelectedText?.Contains("^FO80,240") == true);
        designer.UndoCommand.Execute(null);
        WaitForField("^FO36,240");
        check("Undo restores the selected row and source", list.SelectedItem is ElementOutlineViewModel restored &&
            ReferenceEquals(restored.Element, designer.SelectedElement) && source.SelectedText?.Contains("^FO36,240") == true);
        designer.RedoCommand.Execute(null);
        WaitForField("^FO80,240");
        check("Redo keeps outline actions on the live document", list.SelectedItem is ElementOutlineViewModel redone &&
            ReferenceEquals(redone.Element, designer.SelectedElement) && source.SelectedText?.Contains("^FO80,240") == true);
        designer.UndoCommand.Execute(null);
        WaitForField("^FO36,240");
        find.Focus();
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        pump(150);
        check("Escape clears search without losing selection", designer.OutlineFindText == "" && designer.SelectedElement?.Name == "Field 12");
        window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null);
        pump(250);
        check("F2 focuses Properties with the sidebar still open", tabs.SelectedIndex == 0 &&
            view.InspectorPane.IsKeyboardFocusWithin && list.IsEffectivelyVisible);
        var stack = view.FindControl<MenuItem>("StackPanelsMenu")!;
        stack.IsChecked = true;
        stack.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        pump(150);
        check("Stacking returns the same outline to Elements", !list.IsAttachedToVisualTree());
        tabs.SelectedIndex = 1;
        pump(150);
        check("Stacked outline keeps the selected field", list.IsAttachedToVisualTree() &&
            designer.SelectedElement?.Name == "Field 12" && !designer.CanUndo);
        stack.IsChecked = false;
        stack.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        pump(150);
        check("Splitting restores Properties and source without edits", tabs.SelectedIndex == 0 &&
            list.IsAttachedToVisualTree() && source.IsAttachedToVisualTree() && !designer.IsDirty);
        foreach (string language in new[] { "pt-BR", "es", "en" })
        {
            designer.SetLanguagePreference(language);
            Application.Current!.RequestedThemeVariant = language == "es" ? ThemeVariant.Dark : ThemeVariant.Light;
            pump(150);
            check($"{language} retains selected field and quick actions", designer.SelectedElement?.Name == "Field 12" &&
                edit.TranslatePoint(default, outline) is { } point && point.X >= 0 && point.X + edit.Bounds.Width <= outline.Bounds.Width);
        }

        var grid = view.FindControl<Grid>("WorkspaceGrid")!;
        var panel = view.SourcePane.FindControl<Expander>("ZplPanel")!;
        window.Width = 1440;
        window.Height = 900;
        pump(150);
        grid.ColumnDefinitions[3].Width = new GridLength(410);
        find.Focus();
        window.Width = 942;
        pump(150);
        check("Split clamps the inspector to leave 360 logical pixels", grid.ColumnDefinitions[1].ActualWidth >= 360 &&
            grid.ColumnDefinitions[3].ActualWidth == 316);
        window.Width = 700;
        window.Height = 480;
        pump(200);
        check("Compact overlay retains search focus", find.IsFocused && find.IsEffectivelyVisible);
        check("Short workspace collapses source", !panel.IsExpanded);
        window.Width = 1440;
        window.Height = 900;
        pump(200);
        check("Wide workspace restores search focus and width", find.IsFocused && grid.ColumnDefinitions[3].ActualWidth == 410);
        check("Tall workspace restores source", panel.IsExpanded);
        foreach (double scale in new[] { 1.25, 1.5, 1.0 })
        {
            window.SetRenderScaling(scale);
            window.Width = 1380 / scale;
            pump(200);
            check($"Scaling to {scale:P0} preserves search and canvas space", window.RenderScaling == scale &&
                find.IsFocused && grid.ColumnDefinitions[1].ActualWidth >= 359 &&
                view.FindControl<Border>("OutlineDock")!.IsVisible == (grid.Bounds.Width >= 942));
        }
        panel.IsExpanded = false;
        stack.IsChecked = true;
        stack.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        pump(150);
        window.Width = 730;
        pump(150);
        check("Layout leaves selection and history intact", designer.SelectedElement?.Name == "Field 12" &&
            !designer.IsDirty && !designer.CanUndo && designer.GeneratedZpl == original);
        view.InspectorPane.FindControl<Button>("HideInspectorButton")!
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        designer.ShutDown();
        window.Close();
        var next = createShell();
        var reopened = new MainWindow { DataContext = next, Width = 1440, Height = 900 };
        reopened.Show();
        pump(400);
        var restoredView = reopened.FindControl<DesignerView>("DesignerPane")!;
        check("Restart restores user stacking", restoredView.FindControl<MenuItem>("StackPanelsMenu")!.IsChecked);
        check("Restart remembers hidden inspector", !restoredView.InspectorPane.IsVisible);
        restoredView.FindControl<Button>("ShowInspectorButton")!
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        pump(150);
        check("Restart restores preferred width despite compacting", restoredView.FindControl<Grid>("WorkspaceGrid")!
            .ColumnDefinitions[3].ActualWidth == 410);
        check("Restart remembers closed source", !restoredView.SourcePane.FindControl<Expander>("ZplPanel")!.IsExpanded);
        next.Designer.ShutDown();
        reopened.Close();
    }
}
