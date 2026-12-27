using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LabelForge.App.ViewModels;
using LabelForge.App.Views;
using LabelForge.Core.Editing;
using LabelForge.Core.Model;
using SkiaSharp;

internal static class PropertyEditorChecks
{
    public static void Run(MainWindow window, DesignerViewModel designer, Action<string, bool> check, Action<int> pump)
    {
        window.Width = 1024;
        window.Height = 640;
        var inspector = window.FindControl<DesignerView>("DesignerPane")!.InspectorPane;
        var scroll = inspector.FindControl<ScrollViewer>("PropertiesScroll")!;
        var content = inspector.FindControl<ContentControl>("PropertiesContent")!;
        var name = inspector.FindControl<TextBox>("ElementNameInput")!;
        var appearance = scroll.GetVisualDescendants().OfType<Expander>().Last();
        using var bitmap = new SKBitmap(16, 16);
        bitmap.Erase(SKColors.Black);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        Element[] fields =
        [
            new TextElement { Text = "##LOT##", BlockWidthDots = 240 },
            new BarcodeElement { Data = "123456" },
            new QrCodeElement { Data = "LOT" },
            new DataMatrixElement { Data = "LOT" },
            new Pdf417Element { Data = "LOT" },
            new LineElement(), new BoxElement(), new EllipseElement(), new DiagonalLineElement(),
            new ImageElement { ImageData = png.ToArray(), SourcePixelWidth = 16, SourcePixelHeight = 16 }
        ];
        var document = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8, Elements = [.. fields] };
        for (int i = 0; i < document.Elements.Count; i++)
        {
            document.Elements[i].ZOrder = i;
            document.Elements[i].Name = $"Item {i}";
        }
        document.Elements[0].GroupId = document.Elements[1].GroupId = Guid.NewGuid();
        document.Elements[0].IsLocked = true;
        designer.LoadDocument(document, path: null);
        void WaitForSource(Func<bool> ready)
        {
            pump(100);
            for (int attempt = 0; attempt < 30 && !ready(); attempt++) pump(50);
        }
        WaitForSource(() => designer.GeneratedZpl.Contains("##LOT##", StringComparison.Ordinal));
        string original = designer.GeneratedZpl;
        check("Synthetic label rendered before editing", original.Contains("##LOT##", StringComparison.Ordinal));
        for (int i = 0; i < document.Elements.Count; i++)
        {
            var element = designer.Document.Elements[i];
            string type = element.GetType().Name;
            designer.Selection.Set(element);
            pump(180);
            var editor = designer.SelectionProperties!;
            editor.UseDots = true;
            pump(100);
            check($"{type} opens at the field name", name.Text == element.Name && scroll.Offset.Y == 0 &&
                name.TranslatePoint(default, scroll) is { } p && p.Y >= 0 && p.Y < scroll.Viewport.Height);
            var input = content.GetVisualDescendants().OfType<NumericUpDown>().First(n => n.IsEffectivelyVisible);
            input.BringIntoView();
            pump(100);
            check($"{type} primary measurement is reachable", input.IsEffectivelyEnabled &&
                input.TranslatePoint(default, scroll) is { } pos && pos.Y >= 0 && pos.Y + input.Bounds.Height <= scroll.Viewport.Height);
            input.SetCurrentValue(NumericUpDown.ValueProperty, input.Value + 1);
            WaitForSource(() => designer.GeneratedZpl != original);
            check($"{type} edits model and generated source", designer.GeneratedZpl != original &&
                input.Value == (element switch
                {
                    TextElement t => t.FontHeightDots,
                    BarcodeElement b => b.HeightDots,
                    QrCodeElement q => q.Magnification,
                    DataMatrixElement m => m.ModuleSizeDots,
                    Pdf417Element f => f.DataColumns,
                    LineElement l => l.LengthDots,
                    BoxElement b => b.WidthDots,
                    EllipseElement e => e.WidthDots,
                    DiagonalLineElement d => d.WidthDots,
                    ImageElement image => image.WidthDots,
                    _ => throw new InvalidOperationException()
                }));
            scroll.ScrollToEnd();
            pump(100);
            double offset = scroll.Offset.Y;
            designer.UndoCommand.Execute(null);
            WaitForSource(() => designer.GeneratedZpl == original);
            check($"{type} undo keeps the same field in view", offset > 0 && Math.Abs(scroll.Offset.Y - offset) < 1);
            check($"{type} undo restores source and selection", designer.GeneratedZpl == original &&
                designer.SelectedElement?.Id == element.Id && !designer.CanUndo);
            appearance.IsExpanded = true;
            pump(250);
            scroll.ScrollToEnd();
            pump(100);
            check($"{type} appearance controls remain accessible", scroll.Offset.Y > 0 &&
                appearance.GetVisualDescendants().OfType<CheckBox>().Count(c => c.IsEffectivelyVisible &&
                    c.TranslatePoint(default, scroll) is { } point && point.Y >= 0 &&
                    point.Y + c.Bounds.Height <= scroll.Viewport.Height) == 3);
        }
        var items = designer.Document.Elements;
        designer.Selection.SetMany([items[0], items[1]]);
        pump(150);
        check("Locked mixed group hides individual editors and holds both members",
            designer.HasMultiSelection && designer.SelectionProperties is null && !name.IsEffectivelyVisible &&
            Groups.IsHeld(designer.Document, items[1]) && designer.GeneratedZpl == original && !designer.CanUndo);

        // Code 128's extra digit: shown when a label asks for it, and only then.
        CheckBox? Request() => content.GetVisualDescendants().OfType<CheckBox>()
            .FirstOrDefault(c => Equals(c.Content, "Printer adds a check digit") && c.IsEffectivelyVisible);
        void Open(char asked)
        {
            designer.LoadDocument(LabelForge.Core.Io.ZplDocumentImport.FromZpl(
                $"^XA^PW800^LL480^FO40,40^BCN,60,Y,N,{asked}^FD>;246810^FS^XZ").Document, path: null);
            designer.Selection.Set(designer.Document.Elements[0]);
            WaitForSource(() => designer.GeneratedZpl.Contains(">;246810", StringComparison.Ordinal));
            pump(180);
        }
        Open('N');
        check("Code 128 without the extra digit shows no option for it", Request() is null);
        Open('Y');
        check("Code 128 asking for an extra digit says so and keeps it", Request() is { IsChecked: true } &&
            designer.GeneratedZpl.Contains("^BCN,60,Y,N,Y", StringComparison.Ordinal));
        Request()?.SetCurrentValue(CheckBox.IsCheckedProperty, false);
        WaitForSource(() => designer.GeneratedZpl.Contains("^BCN,60,Y,N,N", StringComparison.Ordinal));
        check("Clearing the extra digit reaches the source and keeps the option in view",
            designer.GeneratedZpl.Contains("^BCN,60,Y,N,N", StringComparison.Ordinal) && Request() is not null);
        CheckFieldSearch(window, designer, check, pump);
    }

    private static void CheckFieldSearch(MainWindow window, DesignerViewModel designer, Action<string, bool> check, Action<int> pump)
    {
        var view = window.FindControl<DesignerView>("DesignerPane")!;
        var tabs = view.InspectorPane.FindControl<TabControl>("InspectorTabs")!;
        var source = view.SourcePane.FindControl<Expander>("ZplPanel")!;
        var bar = view.FindControl<Border>("FieldSearchBar")!;
        var input = view.FindControl<TextBox>("FieldSearchInput")!;
        var x = view.FindControl<NumericUpDown>("QuickPositionX")!;
        var y = view.FindControl<NumericUpDown>("QuickPositionY")!;
        var height = view.FindControl<NumericUpDown>("QuickFontHeight")!;
        var edit = view.FindControl<Button>("EditFoundFieldButton")!;
        var close = view.FindControl<Button>("CloseFieldSearchButton")!;
        var lot = new TextElement { Name = "Lot", Text = "##LOT##", X = 36, Y = 281, FontHeightDots = 36 };
        var second = new TextElement { Name = "Copy", Text = "##LOT##", X = 96, Y = 100, ZOrder = 1 };
        var locked = new TextElement { Name = "Held", Text = "Locked", IsLocked = true, ZOrder = 2 };
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8, Elements = [lot, second, locked] };
        designer.LoadDocument(doc, path: null);
        window.Width = 1024;
        window.Height = 640;
        tabs.SelectedIndex = 0;
        source.IsExpanded = true;
        designer.Selection.Set(lot);
        designer.SelectionProperties!.UseDots = false;
        pump(450);
        string original = designer.GeneratedZpl;
        string readout = designer.CanvasReadout;
        designer.SelectionProperties.X = 1;
        pump(350);
        check("a position edit in Properties updates the canvas readout before moving the mouse",
            designer.CanvasReadout != readout && designer.CanvasReadout.StartsWith("selection 1, "));
        designer.UndoCommand.Execute(null);
        pump(300);
        void KeyDown(Key key, PhysicalKey code, RawInputModifiers flags = RawInputModifiers.None)
        {
            window.KeyPress(key, flags, code, null);
            pump(130);
        }
        void Open()
        {
            view.FindControl<Button>("FindFieldButton")!.Focus();
            KeyDown(Key.F, PhysicalKey.F, RawInputModifiers.Control);
        }
        Open();
        check("Ctrl+F focuses the field finder without opening Elements", input.IsFocused && tabs.SelectedIndex == 0);
        input.Text = "lot";
        pump(250);
        check("an exact field name wins over duplicate marker content", designer.SelectedElement?.Id == lot.Id
            && designer.OutlineFindStatus == "1/2" && designer.CanEditFoundField);
        KeyDown(Key.Enter, PhysicalKey.Enter);
        check("Enter selects the other match", designer.SelectedElement?.Id == second.Id && designer.OutlineFindStatus == "2/2");
        KeyDown(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
        check("Shift+Enter returns to the original match", designer.SelectedElement?.Id == lot.Id);
        bool Fits(Control c) => c.IsEffectivelyVisible && c.Bounds.Width > 0 &&
            c.TranslatePoint(new Point(c.Bounds.Width, c.Bounds.Height), bar) is { } p &&
            p.X <= bar.Bounds.Width + 1 && p.Y <= bar.Bounds.Height + 1;
        check("find, position, height and close fit in one row at 1024", Fits(input) && Fits(x)
            && Fits(y) && Fits(height) && Fits(edit) && Fits(close) && bar.Bounds.Height < 56);
        check("the quick editor uses physical coordinates and the exact printer font height",
            x.Value == 0.45m && y.Value is { } top && Math.Abs(top - 3.5125m) <= 0.0005m && height.Value == 36m);
        check("drawn and entered coordinates round the same way at half a thousandth",
            designer.CanvasReadout.StartsWith($"selection 0.45, {y.Value?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} "));
        check("quick measurements leave room for all digits", new[] { x, y, height }.All(control =>
            control.GetVisualDescendants().OfType<TextBox>().FirstOrDefault() is { } box && box.Bounds.Width >= 65));
        height.SetCurrentValue(NumericUpDown.ValueProperty, 40m);
        x.SetCurrentValue(NumericUpDown.ValueProperty, 1m);
        pump(450);
        check("the reference edit reaches ZPL without switching tabs or closing source",
            designer.GeneratedZpl.Contains("^FO80,281") && designer.SelectedElement is TextElement { FontHeightDots: 40 }
            && tabs.SelectedIndex == 0 && source.IsExpanded && designer.Document.Elements.Single(e => e.Id == second.Id).X == 96);
        designer.UndoCommand.Execute(null);
        pump(200);
        check("one undo restores only the position", x.Value == 0.45m && height.Value == 40m);
        designer.UndoCommand.Execute(null);
        pump(400);
        check("the second undo restores field, bytes and history",
            designer.GeneratedZpl == original && designer.SelectedElement?.Id == lot.Id && height.Value == 36m && !designer.CanUndo);
        input.Text = "absent";
        pump(150);
        check("a missing result cannot edit the previous selection", !x.IsEffectivelyVisible && !edit.IsEffectivelyEnabled);
        input.Text = "Held";
        pump(150);
        check("locked fields can be found without offering quick edits", designer.SelectedElement?.Id == locked.Id
            && !x.IsEffectivelyVisible && !edit.IsEffectivelyEnabled);
        input.Text = "Lot";
        var dock = view.FindControl<Border>("OutlineDock")!;
        var layout = view.FindControl<Grid>("WorkspaceGrid")!;
        double initialWidth = layout.ColumnDefinitions[1].ActualWidth;
        bool split = dock.IsVisible;
        check("the workspace presents only one search box at a time",
            !view.InspectorPane.OutlinePane.FindControl<TextBox>("OutlineFindBox")!.IsEffectivelyVisible || !split);
        source.IsExpanded = false;
        pump(200);
        check("quick edits reclaim the outline width with source closed on a small split workspace",
            !split || (!dock.IsVisible && layout.ColumnDefinitions[1].ActualWidth > initialWidth + 150 && input.IsFocused));
        window.Width = 740;
        pump(300);
        check("narrow layouts keep find, X, height and close accessible", input.Bounds.Width >= 70 && Fits(x) && Fits(height) && Fits(close));
        input.Focus();
        KeyDown(Key.Escape, PhysicalKey.Escape);
        check("Escape returns the toolbar and preserves selection and closed source",
            !bar.IsVisible && designer.OutlineFindText.Length == 0 && designer.SelectedElement?.Id == lot.Id && !source.IsExpanded);
        window.Width = 1024;
        pump(150);
        check("leaving search restores the original panel arrangement", dock.IsVisible == split);
        Open();
        input.Text = "Lot";
        pump(150);
        KeyDown(Key.F2, PhysicalKey.F2);
        check("F2 leaves search with the current content ready to edit",
            !bar.IsVisible && view.InspectorPane.FindControl<ContentControl>("PropertiesContent")!.IsKeyboardFocusWithin
            && tabs.SelectedIndex == 0 && !designer.IsDirty && !source.IsExpanded);
    }
}
