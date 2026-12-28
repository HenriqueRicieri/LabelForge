using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using LabelForge.App.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LabelForge.App.ViewModels;
using LabelForge.App.Views;
using LabelForge.Core.Model;
using LabelForge.Core.Zpl;

internal static class UiLayoutChecks
{
    public static int Run(MainWindow window, MainViewModel main, bool baseline)
    {
        int checks = 0, failures = 0;
        var view = window.GetVisualDescendants().OfType<DesignerView>().Single();
        var d = main.Designer;
        string output = Path.Combine(AppContext.BaseDirectory, baseline ? "ui-before" : "ui-after");
        Directory.CreateDirectory(output);

        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            RecoveryContrastChecks.Run(window, main, Check);
            foreach (var size in new[] { (1024, 640), (1200, 760), (1440, 900) })
            {
                window.Width = size.Item1;
                window.Height = size.Item2;
                E2EPump.Pump(100);

                // The pointer entering the canvas must not resize it: the readout strip
                // used to grow from nothing to two lines, taller than the zoom row, and
                // the fitted zoom followed it.
                var readoutCanvas = view.FindControl<DesignerCanvas>("Canvas")!;
                d.Selection.Clear();
                d.ReportPointerLeft();
                E2EPump.Pump(150);
                double heightWithout = readoutCanvas.Bounds.Height;
                double zoomWithout = readoutCanvas.GetZoom();
                d.ReportPointer(80, 80);
                E2EPump.Pump(150);
                Check($"{size.Item1}x{size.Item2} {theme}: canvas keeps its height when the readout appears",
                    readoutCanvas.Bounds.Height == heightWithout && readoutCanvas.GetZoom() == zoomWithout);
                d.ReportPointerLeft();
                E2EPump.Pump(100);

                // The work area: the fitted label sits in the middle of the canvas, the
                // wheel stops at the pasteboard's edge, and the scrollbars describe the
                // same space the view can reach.
                string at = $"{size.Item1}x{size.Item2} {theme}";
                readoutCanvas.ResetView();
                E2EPump.Pump(100);
                Point topLeft = readoutCanvas.DotsToView(0, 0);
                Point bottomRight = readoutCanvas.DotsToView(d.Document.WidthDots, d.Document.HeightDots);
                var (hInfo, vInfo) = readoutCanvas.GetScrollInfo();
                double rulerX = readoutCanvas.Bounds.Width - hInfo.Viewport;
                double rulerY = readoutCanvas.Bounds.Height - vInfo.Viewport;
                Check($"{at}: the fitted label is centered across",
                    Math.Abs((topLeft.X - rulerX) - (readoutCanvas.Bounds.Width - bottomRight.X)) <= 1);
                Check($"{at}: the fitted label is centered down",
                    Math.Abs((topLeft.Y - rulerY) - (readoutCanvas.Bounds.Height - bottomRight.Y)) <= 1);

                Point wheelAt = readoutCanvas.TranslatePoint(
                    new Point(readoutCanvas.Bounds.Width / 2, readoutCanvas.Bounds.Height / 2), window)!.Value;
                for (int tick = 0; tick < 60; tick++)
                {
                    window.MouseWheel(wheelAt, new Vector(0, -1));
                }
                E2EPump.Pump(150);
                var (_, vDown) = readoutCanvas.GetScrollInfo();
                var vScroll = view.FindControl<ScrollBar>("CanvasVScroll")!;
                Check($"{at}: the wheel stops at the bottom of the pasteboard",
                    Math.Abs(vDown.Offset - (vDown.Extent - vDown.Viewport)) <= 0.5);
                Check($"{at}: the scrollbar ends where the wheel does",
                    Math.Abs(vScroll.Value - vScroll.Maximum) <= 0.5
                    && Math.Abs(vScroll.Maximum - Math.Max(vDown.Extent - vDown.Viewport, 0)) <= 0.5);
                for (int tick = 0; tick < 120; tick++)
                {
                    window.MouseWheel(wheelAt, new Vector(0, 1));
                }
                E2EPump.Pump(150);
                Check($"{at}: the wheel stops at the top of the pasteboard",
                    Math.Abs(readoutCanvas.GetScrollInfo().Vertical.Offset) <= 0.5);
                for (int tick = 0; tick < 30; tick++)
                {
                    window.MouseWheel(wheelAt, new Vector(0, -1), RawInputModifiers.Control);
                }
                E2EPump.Pump(150);
                var (hOut, vOut) = readoutCanvas.GetScrollInfo();
                Point outTopLeft = readoutCanvas.DotsToView(0, 0);
                Point outBottomRight = readoutCanvas.DotsToView(d.Document.WidthDots, d.Document.HeightDots);
                Check($"{at}: zoomed out past the pasteboard, the label stays centered",
                    hOut.Extent <= hOut.Viewport && vOut.Extent <= vOut.Viewport
                    && Math.Abs((outTopLeft.X - rulerX) - (readoutCanvas.Bounds.Width - outBottomRight.X)) <= 1
                    && Math.Abs((outTopLeft.Y - rulerY) - (readoutCanvas.Bounds.Height - outBottomRight.Y)) <= 1);
                readoutCanvas.Focus();
                window.KeyPress(Key.D0, RawInputModifiers.Control, PhysicalKey.Digit0, "0");
                E2EPump.Pump(100);
                Check($"{at}: Ctrl+0 returns to the centered fit",
                    readoutCanvas.DotsToView(0, 0) == topLeft);
                if (!baseline)
                {
                    view.FindControl<Button>("LabelSetupButton")!.RaiseEvent(
                        new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    E2EPump.Pump(100);
                    var setupWindow = window.OwnedWindows.OfType<LabelSetupWindow>().Single();
                    Check("setup uses the active document", ReferenceEquals(setupWindow.DataContext, d));
                    Check("setup fits its owner", setupWindow.Width <= window.Width && setupWindow.Height <= window.Height);
                    var width = setupWindow.FindControl<NumericUpDown>("LabelWidthInput")!;
                    width.Value = 10;
                    E2EPump.Pump(30);
                    width.Value = 11;
                    E2EPump.Pump(60);
                    Check("setup width accepts centimeters", d.WidthMm == 110);
                    Check("setup width displays centimeters", width.Value == 11);
                    Check("media picker remains available", setupWindow.FindControl<AutoCompleteBox>("MediaBox") is not null);
                    if (size.Item1 >= 1024)
                    {
                        Check("setup density visible without scrolling",
                            Within(setupWindow.FindControl<ComboBox>("DensityInput")!, setupWindow));
                        Check("setup printer visible without scrolling",
                            setupWindow.FindControl<ComboBox>("PrinterInput") is { } printer &&
                            Within(printer, setupWindow));
                    }
                    using var setupFrame = setupWindow.CaptureRenderedFrame();
                    setupFrame?.Save(Path.Combine(output, $"{theme}-{size.Item1}x{size.Item2}-setup.png"), PngBitmapEncoderOptions.Default);
                    setupWindow.Close();
                }
                foreach (string scene in new[] { "blank", "text", "barcode", "image", "multiple", "data" })
                {
                    d.NewDocumentCommand.Execute(null);
                    if (scene != "blank")
                    {
                        var group = Guid.NewGuid();
                        for (int i = 0; i < (scene == "data" ? 18 : 1); i++)
                        {
                            d.Document.Elements.Add(new TextElement
                            {
                                X = 30, Y = 30 + i * 25, FontHeightDots = 20,
                                Text = scene == "data" ? $"Field ##SAMPLE_{i}##" : "Label content",
                                Name = "A long element name that must leave room for the visibility and lock controls",
                                BlockWidthDots = 280, BlockMaxLines = 3,
                                GroupId = scene == "data" ? group : null,
                            });
                        }
                        if (scene == "barcode")
                            d.Document.Elements.Add(new BarcodeElement { X = 50, Y = 110, Data = "ABC123" });
                        if (scene == "image")
                        {
                            using var bitmap = new SkiaSharp.SKBitmap(40, 20);
                            bitmap.Erase(SkiaSharp.SKColors.Black);
                            using var png = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                            d.Document.Elements.Add(new ImageElement
                            {
                                X = 100, Y = 100, WidthDots = 160, HeightDots = 80,
                                ImageData = png.ToArray(), SourcePixelWidth = 40, SourcePixelHeight = 20,
                            });
                        }
                        if (scene == "multiple")
                            d.Document.Elements.Add(new BoxElement { X = 180, Y = 120 });
                        if (scene == "data")
                        {
                            d.IsContinuous = true;
                            d.LabelsAcross = 3;
                            d.Document.Variables["SAMPLE_0"] = new() { Kind = VariableKind.Counter };
                            d.Document.Variables["SAMPLE_1"] = new() { Kind = VariableKind.Clock };
                        }
                        d.NotifyDocumentEdited();
                        if (scene == "multiple") d.Selection.SetMany(d.Document.Elements);
                        else d.Selection.Set(d.Document.Elements[^1]);
                    }
                    var inspectorTabs = view.InspectorPane.FindControl<TabControl>("InspectorTabs");
                    if (inspectorTabs is not null) inspectorTabs.SelectedIndex = scene == "data" ? 2 : 0;
                    var zpl = view.SourcePane.FindControl<Expander>("ZplPanel")!;
                    zpl.IsExpanded = scene == "data";
                    E2EPump.Pump(400);
                    string tag = $"{theme}-{size.Item1}x{size.Item2}-{scene}";
                    var rail = view.FindControl<Border>("CreationRail")!;
                    var setup = view.FindControl<Border>("LabelSetupBar")!;
                    var inspector = view.InspectorPane;
                    var region = view.FindControl<Grid>("CanvasRegion")!;
                    var tools = rail.GetVisualDescendants().OfType<Button>()
                        .Where(b => b.Classes.Contains("tool")).ToArray();
                    bool railScrollable = rail.GetVisualDescendants().OfType<ScrollViewer>()
                        .Any(s => s.Extent.Height <= s.Viewport.Height || s.VerticalScrollBarVisibility != Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
                    Check($"{tag}: creation tools contained or scrollable",
                        railScrollable || tools.All(b => Within(b, rail)));
                    Check($"{tag}: setup controls contained",
                        setup.GetVisualDescendants().OfType<Control>()
                            .Where(c => c is NumericUpDown or ComboBox or AutoCompleteBox)
                            .Where(c => c.IsEffectivelyVisible).All(c => Within(c, setup)));
                    Check($"{tag}: canvas has usable area", region.Bounds.Width >= 360 && region.Bounds.Height >= 180);
                    Check($"{tag}: inspector stays in window", Within(inspector, window));
                    using var frame = window.CaptureRenderedFrame();
                    Check($"{tag}: screenshot available", frame is not null);
                    frame?.Save(Path.Combine(output, $"{tag}.png"), PngBitmapEncoderOptions.Default);
                    if (!baseline && scene == "data")
                    {
                        var variableEditors = view.GetVisualDescendants().OfType<Expander>()
                            .Where(e => e.DataContext is VariableSampleViewModel).ToArray();
                        var counter = variableEditors.Single(e => ((VariableSampleViewModel)e.DataContext!).Name == "SAMPLE_0");
                        var clock = variableEditors.Single(e => ((VariableSampleViewModel)e.DataContext!).Name == "SAMPLE_1");
                        counter.IsExpanded = true;
                        clock.IsExpanded = true;
                        E2EPump.Pump(100);
                        counter.GetVisualDescendants().OfType<NumericUpDown>().Single(c => c.Name == "CounterStartInput").Value = 42;
                        clock.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "ClockFormatInput").Text = "yyyy-MM-dd";
                        E2EPump.Pump(100);
                        Check($"{tag}: Data edits counter start", d.Document.Variables["SAMPLE_0"].CounterStart == 42);
                        Check($"{tag}: Data edits clock format", d.Document.Variables["SAMPLE_1"].ClockFormat == "yyyy-MM-dd");
                        string document = d.SerializeDocument();
                        bool undo = d.CanUndo;
                        inspectorTabs!.SelectedIndex = 1;
                        E2EPump.Pump(100);
                        var outline = view.InspectorPane.OutlinePane.FindControl<ListBox>("ElementsList")!;
                        outline.SelectedIndex = 1;
                        Check($"{tag}: outline selection keeps Elements open", inspectorTabs.SelectedIndex == 1 && d.HasSelection);
                        Check($"{tag}: outline toggles fit their row",
                            outline.GetVisualDescendants().OfType<CheckBox>()
                                .Where(c => c.Parent is Grid).All(c => Within(c, (Control)c.Parent!)));
                        using var outlineFrame = window.CaptureRenderedFrame();
                        outlineFrame?.Save(Path.Combine(output, $"{tag}-elements.png"), PngBitmapEncoderOptions.Default);
                        inspectorTabs.SelectedIndex = 0;
                        view.InspectorPane.FindControl<Button>("HideInspectorButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                        E2EPump.Pump(60);
                        Check($"{tag}: inspector hides", !inspector.IsVisible);
                        view.FindControl<Button>("ShowInspectorButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                        E2EPump.Pump(60);
                        Check($"{tag}: inspector reopens", inspector.IsVisible);
                        Check($"{tag}: navigation preserves document and undo", d.SerializeDocument() == document && d.CanUndo == undo);
                    }
                }
            }
        }
        if (!baseline)
        {
            foreach (var narrowWidth in new[] { 700, 500 })
            {
                window.Width = narrowWidth;
                window.Height = 480;
                E2EPump.Pump(100);
                view.FindControl<Button>("LabelSetupButton")!.RaiseEvent(
                    new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                E2EPump.Pump(100);
                var narrowSetup = window.OwnedWindows.OfType<LabelSetupWindow>().Single();
                var scroll = narrowSetup.FindControl<ScrollViewer>("SetupScroll")!;
                var printer = narrowSetup.FindControl<ComboBox>("PrinterInput")!;
                Check($"setup {narrowWidth}: fits owner",
                    narrowSetup.Width <= window.Width && narrowSetup.Height <= window.Height);
                Check($"setup {narrowWidth}: media search visible",
                    Within(narrowSetup.FindControl<AutoCompleteBox>("MediaBox")!, scroll));
                scroll.Offset = new Vector(0, scroll.Extent.Height);
                E2EPump.Pump(100);
                Check($"setup {narrowWidth}: printer reachable by scrolling",
                    Within(printer, scroll));
                using var narrowFrame = narrowSetup.CaptureRenderedFrame();
                narrowFrame?.Save(Path.Combine(output, $"setup-{narrowWidth}x480-bottom.png"),
                    PngBitmapEncoderOptions.Default);
                narrowSetup.Close();
            }
            foreach (var helpWidth in new[] { 700, 500 })
            {
                window.Width = helpWidth;
                window.Height = 480;
                E2EPump.Pump(100);
                d.NewDocumentCommand.Execute(null);
                view.InspectorPane.FindControl<Button>("ShortcutHelpButton")!.RaiseEvent(
                    new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                E2EPump.Pump(100);
                var help = window.OwnedWindows.OfType<ShortcutsWindow>().Single();
                Check($"help {helpWidth}: fits owner",
                    help.Width <= window.ClientSize.Width - 40 &&
                    help.Height <= window.ClientSize.Height - 40);
                var helpScroll = help.FindControl<ScrollViewer>("ShortcutsScroll")!;
                Check($"help {helpWidth}: no horizontal overflow",
                    helpScroll.Extent.Width <= helpScroll.Viewport.Width + 1);
                using var helpFrame = help.CaptureRenderedFrame();
                helpFrame?.Save(Path.Combine(output, $"help-{helpWidth}x480.png"),
                    PngBitmapEncoderOptions.Default);
                help.Close();
            }
            window.Width = 1200;
            window.Height = 760;
            E2EPump.Pump(100);
            d.NewDocumentCommand.Execute(null);
            var inspector = view.InspectorPane;
            var inspectorTabs = view.InspectorPane.FindControl<TabControl>("InspectorTabs")!;
            var canvas = view.FindControl<DesignerCanvas>("Canvas")!;
            inspectorTabs.SelectedIndex = 1;
            view.InspectorPane.FindControl<Button>("HideInspectorButton")!.RaiseEvent(
                new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            d.AddTextCommand.Execute(null);
            E2EPump.Pump(100);
            Point placement = canvas.TranslatePoint(canvas.DotsToView(150, 140), window)!.Value;
            window.MouseDown(placement, MouseButton.Left);
            window.MouseUp(placement, MouseButton.Left);
            E2EPump.Pump(400);
            Check("placing text creates a selected field",
                d.Document.Elements.Count == 1 && d.SelectedElement is TextElement);
            Check("placing text reveals Properties", inspector.IsVisible && inspectorTabs.SelectedIndex == 0);
            var contentBox = view.InspectorPane.FindControl<ContentControl>("PropertiesContent")!
                .GetVisualDescendants().OfType<AutoCompleteBox>().FirstOrDefault();
            Check("placing text focuses content", contentBox?.IsKeyboardFocusWithin == true);
            var textInput = contentBox?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
            Check("placing text selects starter content",
                textInput is not null && textInput.SelectionStart == 0 &&
                textInput.SelectionEnd == textInput.Text?.Length);
            window.KeyTextInput("a");
            E2EPump.Pump(100);
            Check("typing replaces starter text", ((TextElement)d.SelectedElement!).Text == "a");
            Check("new text declares the width shown in the preview",
                ((TextElement)d.SelectedElement!).FontWidthDots == 40 &&
                new ZplGenerator().Generate(d.Document).Contains(
                    "^A0N,40,40^FDa", StringComparison.Ordinal));
            using (var placementFrame = window.CaptureRenderedFrame())
                placementFrame?.Save(Path.Combine(output, "place-and-type.png"), PngBitmapEncoderOptions.Default);

            d.NewDocumentCommand.Execute(null);
            var text = new TextElement { X = 150, Y = 140, Text = "Focus this text", FontHeightDots = 40 };
            d.Document.Elements.Add(text);
            d.NotifyDocumentEdited();
            E2EPump.Pump(400);

            inspectorTabs.SelectedIndex = 2;
            view.InspectorPane.FindControl<Button>("HideInspectorButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            E2EPump.Pump(100);
            Point at = canvas.TranslatePoint(canvas.DotsToView(190, 155), window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            E2EPump.Pump(300);
            Check("double-click reveals Properties", inspector.IsVisible && inspectorTabs.SelectedIndex == 0);
            Check("double-click focuses the content editor",
                view.InspectorPane.FindControl<ContentControl>("PropertiesContent")!.GetVisualDescendants()
                    .OfType<AutoCompleteBox>().Any(b => b.IsKeyboardFocusWithin));
            Check("position defaults to centimeters", d.SelectionProperties!.UnitSuffix == "cm");
            var positionX = view.InspectorPane.FindControl<NumericUpDown>("PositionXInput")!;
            var positionY = view.InspectorPane.FindControl<NumericUpDown>("PositionYInput")!;
            positionX.SetCurrentValue(NumericUpDown.ValueProperty, 2.5m);
            positionY.SetCurrentValue(NumericUpDown.ValueProperty, 2m);
            E2EPump.Pump(100);
            Check("Properties accepts centimeter positions", text.X == 200 && text.Y == 160);
            var xEditor = positionX.GetVisualDescendants().OfType<TextBox>().First();
            var yEditor = positionY.GetVisualDescendants().OfType<TextBox>().First();
            xEditor.Focus();
            positionX.SetCurrentValue(NumericUpDown.ValueProperty, 2.501m);
            yEditor.Focus();
            E2EPump.Pump(100);
            Check("Position shows the stored centimeter value after dot rounding",
                text.X == 200 && positionX.Value == 2.5m);
            positionY.SetCurrentValue(NumericUpDown.ValueProperty, 2.001m);
            xEditor.Focus();
            E2EPump.Pump(100);
            Check("Y shows the stored centimeter value after dot rounding",
                text.Y == 160 && positionY.Value == 2m);
            Check("canvas readout uses centimeters", d.CanvasReadout.Contains("cm"));
            var fontWidthInput = view.InspectorPane.FindControl<ContentControl>("PropertiesContent")!
                .GetVisualDescendants().OfType<NumericUpDown>()
                .FirstOrDefault(input => input.Name == "FontWidthInput");
            var autoWidth = view.InspectorPane.FindControl<ContentControl>("PropertiesContent")!
                .GetVisualDescendants().OfType<CheckBox>()
                .FirstOrDefault(box => box.Name == "FontWidthAutoInput");
            Check("automatic text shows a preview width instead of zero",
                fontWidthInput?.Value == 0.5m && !fontWidthInput.IsEnabled && autoWidth?.IsChecked == true);
            if (autoWidth is not null && fontWidthInput is not null)
            {
                autoWidth.IsChecked = false;
                E2EPump.Pump(100);
                Check("disabling automatic width makes the current width editable",
                    text.FontWidthDots == 40 && fontWidthInput.IsEnabled &&
                    fontWidthInput.Value == 0.5m);
                autoWidth.IsChecked = true;
                E2EPump.Pump(100);
                Check("automatic width restores the printer default without showing zero",
                    text.FontWidthDots == 0 && !fontWidthInput.IsEnabled &&
                    fontWidthInput.Value == 0.5m);
            }
            var fontSwitchDocument = new LabelDocument { Dpmm = 8 };
            var autoFontText = new TextElement { X = 30, Y = 30, Text = "Auto",
                FontHeightDots = 40, FontWidthDots = 0 };
            fontSwitchDocument.Elements.Add(autoFontText);
            var fontSwitch = new TextPropertiesViewModel(autoFontText, fontSwitchDocument, _ => { });
            fontSwitch.SelectedFont = fontSwitch.Fonts.First(font => font.Value == 'A');
            Check("switching to a bitmap font keeps Auto width selected",
                autoFontText.Font == 'A' && autoFontText.FontWidthDots == 0 &&
                fontSwitch.IsFontWidthAutomatic);
            Check("bitmap font with Auto omits width from generated ZPL",
                new ZplGenerator().Generate(fontSwitchDocument).Contains(
                    "^AAN,36^FDAuto", StringComparison.Ordinal));

            var importedTinyText = new TextElement { X = 30, Y = 30, Text = "Legacy",
                FontHeightDots = 6, FontWidthDots = 4 };
            d.Document.Elements.Add(importedTinyText);
            d.NotifyDocumentEdited();
            d.Selection.Set(importedTinyText);
            E2EPump.Pump(150);
            var tinyMeasures = view.InspectorPane.FindControl<ContentControl>("PropertiesContent")!
                .GetVisualDescendants().OfType<NumericUpDown>()
                .Where(input => ReferenceEquals(input.DataContext, d.SelectionProperties)).ToArray();
            Check("selecting a legacy tiny font preserves its stored dimensions",
                importedTinyText.FontHeightDots == 6 && importedTinyText.FontWidthDots == 4 &&
                tinyMeasures.FirstOrDefault(input => input.Name == "FontHeightInput")?.Value == 0.075m &&
                tinyMeasures.FirstOrDefault(input => input.Name == "FontWidthInput")?.Value == 0.05m);

            var bitmapText = new TextElement { X = 30, Y = 60, Text = "Bitmap",
                Font = 'A', FontHeightDots = 27, FontWidthDots = 15 };
            d.Document.Elements.Add(bitmapText);
            d.NotifyDocumentEdited();
            d.Selection.Set(bitmapText);
            E2EPump.Pump(150);
            var bitmapControls = view.InspectorPane.FindControl<ContentControl>("PropertiesContent")!
                .GetVisualDescendants().OfType<NumericUpDown>().ToArray();
            var bitmapHeight = bitmapControls.FirstOrDefault(input => input.Name == "BitmapHeightInput");
            var bitmapWidth = bitmapControls.FirstOrDefault(input => input.Name == "BitmapWidthInput");
            Check("bitmap font exposes separate height and width multiples",
                bitmapHeight?.Value == 3 && bitmapWidth?.Value == 3);
            if (bitmapHeight is not null && bitmapWidth is not null)
            {
                bitmapHeight.SetCurrentValue(NumericUpDown.ValueProperty, 4m);
                bitmapWidth.SetCurrentValue(NumericUpDown.ValueProperty, 5m);
                E2EPump.Pump(100);
                Check("bitmap font dimensions edit independently",
                    bitmapText.FontHeightDots == 36 && bitmapText.FontWidthDots == 25);
                bitmapWidth.ApplyTemplate();
                bitmapHeight.ApplyTemplate();
                var bitmapWidthEditor = bitmapWidth.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
                var bitmapHeightEditor = bitmapHeight.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
                if (bitmapWidthEditor is not null && bitmapHeightEditor is not null)
                {
                    bitmapWidthEditor.Focus();
                    bitmapWidth.SetCurrentValue(NumericUpDown.ValueProperty, 5.1m);
                    bitmapHeightEditor.Focus();
                    E2EPump.Pump(100);
                    Check("bitmap width shows the actual whole-cell multiple",
                        bitmapText.FontWidthDots == 25 && bitmapWidth.Value == 5m);
                }
                var bitmapAuto = view.InspectorPane.FindControl<ContentControl>("PropertiesContent")!
                    .GetVisualDescendants().OfType<CheckBox>()
                    .FirstOrDefault(box => box.Name == "FontWidthAutoInput");
                if (bitmapAuto is not null)
                {
                    bitmapAuto.IsChecked = true;
                    E2EPump.Pump(100);
                    Check("bitmap automatic width follows its height multiple",
                        bitmapText.FontWidthDots == 0 && bitmapWidth.Value == 4m &&
                        !bitmapWidth.IsEnabled);
                    bitmapAuto.IsChecked = false;
                    E2EPump.Pump(100);
                    Check("bitmap explicit width starts at the current cell multiple",
                        bitmapText.FontWidthDots == 20 && bitmapWidth.Value == 4m &&
                        bitmapWidth.IsEnabled);
                }
            }

            var measuredLine = new LineElement { X = 80, Y = 80, LengthDots = 200, ThicknessDots = 4 };
            d.Document.Elements.Add(measuredLine);
            d.NotifyDocumentEdited();
            d.Selection.Set(measuredLine);
            inspectorTabs.SelectedIndex = 0;
            E2EPump.Pump(200);
            var measuredFields = view.InspectorPane.FindControl<ContentControl>("PropertiesContent")!
                .GetVisualDescendants().OfType<NumericUpDown>()
                .Where(input => ReferenceEquals(input.DataContext, d.SelectionProperties)).ToArray();
            Check("line exposes length and thickness in centimeters",
                measuredFields.Length == 2 && measuredFields[0].Value == 2.5m &&
                measuredFields[1].Value == 0.05m);
            if (measuredFields.Length == 2)
            {
                measuredFields[0].ApplyTemplate();
                measuredFields[1].ApplyTemplate();
                var lengthEditor = measuredFields[0].GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
                var thicknessEditor = measuredFields[1].GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
                Check("line measure editors are available", lengthEditor is not null && thicknessEditor is not null);
                if (lengthEditor is not null && thicknessEditor is not null)
                {
                    string unchangedLine = d.SerializeDocument();
                    lengthEditor.Focus();
                    measuredFields[0].SetCurrentValue(NumericUpDown.ValueProperty, 2.501m);
                    thicknessEditor.Focus();
                    E2EPump.Pump(100);
                    Check("line length shows the printable centimeter value after rounding",
                        measuredLine.LengthDots == 200 && measuredFields[0].Value == 2.5m);
                    measuredFields[1].SetCurrentValue(NumericUpDown.ValueProperty, 0.051m);
                    lengthEditor.Focus();
                    E2EPump.Pump(100);
                    Check("line thickness shows the printable centimeter value after rounding",
                        measuredLine.ThicknessDots == 4 && measuredFields[1].Value == 0.05m);
                    Check("unprintable centimeter changes leave label data alone",
                        d.SerializeDocument() == unchangedLine);
                    measuredFields[0].SetCurrentValue(NumericUpDown.ValueProperty, 2.63m);
                    thicknessEditor.Focus();
                    E2EPump.Pump(100);
                    Check("changed line length shows its rounded printer size",
                        measuredLine.LengthDots == 210 && measuredFields[0].Value == 2.625m);
                }
            }

            var measuredBox = new BoxElement { X = 80, Y = 120, WidthDots = 100, HeightDots = 80 };
            d.Document.Elements.Add(measuredBox);
            d.NotifyDocumentEdited();
            d.Selection.Set(measuredBox);
            E2EPump.Pump(200);
            var boxMeasures = view.InspectorPane.FindControl<ContentControl>("PropertiesContent")!
                .GetVisualDescendants().OfType<NumericUpDown>()
                .Where(input => ReferenceEquals(input.DataContext, d.SelectionProperties)).ToArray();
            Check("box exposes width and height in centimeters",
                boxMeasures.Length == 4 && boxMeasures[0].Value == 1.25m &&
                boxMeasures[1].Value == 1m);
            if (boxMeasures.Length == 4)
            {
                boxMeasures[0].ApplyTemplate();
                boxMeasures[1].ApplyTemplate();
                var widthEditor = boxMeasures[0].GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
                var heightEditor = boxMeasures[1].GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
                Check("box measure editors are available", widthEditor is not null && heightEditor is not null);
                if (widthEditor is not null && heightEditor is not null)
                {
                    widthEditor.Focus();
                    boxMeasures[0].SetCurrentValue(NumericUpDown.ValueProperty, 1.251m);
                    heightEditor.Focus();
                    E2EPump.Pump(100);
                    Check("box width shows the printable centimeter value after rounding",
                        measuredBox.WidthDots == 100 && boxMeasures[0].Value == 1.25m);
                }
            }

            string original = d.SerializeDocument();
            bool undo = d.CanUndo;
            var splitter = view.FindControl<GridSplitter>("InspectorSplitter")!;
            splitter.Focus();
            double widthBefore = inspector.Bounds.Width;
            window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
            E2EPump.Pump(100);
            Check("keyboard resizes the inspector", Math.Abs(inspector.Bounds.Width - widthBefore) >= 1);
            double resizedWidth = inspector.Bounds.Width;
            window.Width = 700;
            window.Height = 480;
            E2EPump.Pump(150);
            Check("compact window starts with inspector collapsed", !inspector.IsVisible);
            Check("short window preserves canvas space",
                view.FindControl<Grid>("CanvasRegion")!.Bounds.Height >= 180);
            view.FindControl<Button>("ShowInspectorButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            E2EPump.Pump(100);
            Check("compact inspector opens inside the window", inspector.IsVisible && Within(inspector, window));
            using var compactFrame = window.CaptureRenderedFrame();
            compactFrame?.Save(Path.Combine(output, "compact-inspector.png"), PngBitmapEncoderOptions.Default);
            view.InspectorPane.FindControl<Button>("HideInspectorButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            window.Width = 1200;
            window.Height = 760;
            E2EPump.Pump(150);
            Check("leaving compact mode restores the session width", Math.Abs(inspector.Bounds.Width - resizedWidth) < 1);
            Check("resizing preserves document and undo", d.SerializeDocument() == original && d.CanUndo == undo);

            d.NewDocumentCommand.Execute(null);
            inspectorTabs.SelectedIndex = 1;
            view.InspectorPane.FindControl<Button>("HideInspectorButton")!.RaiseEvent(
                new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            d.AddBoxCommand.Execute(null);
            E2EPump.Pump(100);
            Point boxPoint = canvas.TranslatePoint(canvas.DotsToView(100, 100), window)!.Value;
            window.MouseDown(boxPoint, MouseButton.Left);
            window.MouseUp(boxPoint, MouseButton.Left);
            E2EPump.Pump(150);
            Check("placing a shape keeps the canvas wide", !inspector.IsVisible && inspectorTabs.SelectedIndex == 1);

            d.AddBarcodeCommand.Execute(null);
            E2EPump.Pump(100);
            Point barcodeStart = canvas.TranslatePoint(canvas.DotsToView(400, 300), window)!.Value;
            Point barcodeEnd = canvas.TranslatePoint(canvas.DotsToView(650, 400), window)!.Value;
            window.MouseDown(barcodeStart, MouseButton.Left, RawInputModifiers.Alt);
            window.MouseMove(barcodeEnd, RawInputModifiers.Alt);
            window.MouseUp(barcodeEnd, MouseButton.Left, RawInputModifiers.Alt);
            E2EPump.Pump(400);
            Check("drawing a barcode creates a selected field", d.SelectedElement is BarcodeElement);
            Check("drawing a barcode reveals Properties", inspector.IsVisible && inspectorTabs.SelectedIndex == 0);
            var barcodeBox = view.InspectorPane.FindControl<ContentControl>("PropertiesContent")!
                .GetVisualDescendants().OfType<AutoCompleteBox>().FirstOrDefault();
            Check("drawing a barcode focuses data", barcodeBox?.IsKeyboardFocusWithin == true);
            window.KeyTextInput("987");
            E2EPump.Pump(500);
            Check("typing replaces starter barcode data",
                (d.SelectedElement as BarcodeElement)?.Data == "987" &&
                d.GeneratedZpl.Contains("^FD987", StringComparison.Ordinal));
            using (var barcodeFrame = window.CaptureRenderedFrame())
                barcodeFrame?.Save(Path.Combine(output, "barcode-place-and-edit.png"), PngBitmapEncoderOptions.Default);

            d.NewDocumentCommand.Execute(null);
            window.Width = 700;
            window.Height = 480;
            inspectorTabs.SelectedIndex = 1;
            E2EPump.Pump(150);
            d.AddTextCommand.Execute(null);
            E2EPump.Pump(100);
            Point compactPoint = canvas.TranslatePoint(canvas.DotsToView(100, 100), window)!.Value;
            window.MouseDown(compactPoint, MouseButton.Left);
            window.MouseUp(compactPoint, MouseButton.Left);
            E2EPump.Pump(400);
            Check("compact placement opens Properties", inspector.IsVisible && inspectorTabs.SelectedIndex == 0);
            Check("compact placement focuses content",
                view.InspectorPane.FindControl<ContentControl>("PropertiesContent")!
                    .GetVisualDescendants().OfType<AutoCompleteBox>()
                    .Any(box => box.IsKeyboardFocusWithin));
            using (var compactPlacementFrame = window.CaptureRenderedFrame())
                compactPlacementFrame?.Save(Path.Combine(output, "compact-place-and-type.png"), PngBitmapEncoderOptions.Default);

            // Rail captions must fit their tools: the split buttons gave their caption about
            // 30 px beside a 32 px arrow, so "Shapes" was cut off.
            window.Width = 1200;
            window.Height = 760;
            E2EPump.Pump(150);
            var railTools = view.FindControl<Border>("CreationRail")!;
            foreach (var split in railTools.GetVisualDescendants().OfType<SplitButton>())
            {
                var arrow = split.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "PART_SecondaryButton");
                double arrowLeft = arrow?.TranslatePoint(default, split)?.X ?? split.Bounds.Width;
                foreach (var caption in split.GetVisualDescendants().OfType<TextBlock>()
                    .Where(t => !string.IsNullOrEmpty(t.Text)))
                {
                    var layout = new Avalonia.Media.TextFormatting.TextLayout(
                        caption.Text, new Avalonia.Media.Typeface(caption.FontFamily, caption.FontStyle, caption.FontWeight),
                        caption.FontSize, null);
                    double textLeft = caption.TranslatePoint(
                        new Point((caption.Bounds.Width - layout.Width) / 2, 0), split)?.X ?? 0;
                    Check($"rail caption '{caption.Text}' clears the dropdown arrow",
                        layout.Width <= caption.Bounds.Width && textLeft >= 0
                        && textLeft + layout.Width <= arrowLeft - 2);
                }
            }

            // Every tool icon in the rail (regular buttons and split buttons alike) must
            // share the same horizontal center axis so split arrows never shift icons left.
            double[] toolIconCenters = railTools.GetVisualDescendants()
                .OfType<PathIcon>()
                .Where(p => p.FindAncestorOfType<ToggleButton>() is null &&
                            p.FindAncestorOfType<Avalonia.Controls.Primitives.ScrollBar>() is null)
                .Select(p => p.TranslatePoint(new Point(p.Bounds.Width / 2, 0), railTools)!.Value.X)
                .ToArray();
            Check("all creation rail tool icons align on one vertical center axis",
                toolIconCenters.Length == 6 &&
                toolIconCenters.Max() - toolIconCenters.Min() <= 0.5);

            // One split button holds the three 2D symbols; its menu arms each, and the
            // button shows the armed state for all three.
            var codes = railTools.GetVisualDescendants().OfType<SplitButton>()
                .FirstOrDefault(b => b.Name == "Codes2DButton");
            Check("2D codes share one split button", codes is not null);
            var codeItems = (codes?.Flyout as MenuFlyout)?.Items.OfType<MenuItem>().ToArray() ?? [];
            Check("2D codes menu offers QR code, Data Matrix and PDF417",
                string.Join(",", codeItems.Select(i => i.Header)) == "QR code,Data Matrix,PDF417");
            Check("the rail no longer repeats Data Matrix and PDF417 as their own tools",
                !railTools.GetVisualDescendants().OfType<Button>().Any(b =>
                    Avalonia.Automation.AutomationProperties.GetName(b) is "Data Matrix" or "PDF417"));
            foreach (var item in codeItems)
            {
                // Opened first, as a person would: the items bind to the designer only
                // once the menu is shown.
                codes!.Flyout!.ShowAt(codes);
                E2EPump.Pump(100);
                item.Command?.Execute(null);
                codes.Flyout.Hide();
                E2EPump.Pump(100);
                Check($"{item.Header} from the menu highlights the 2D button",
                    d.ArmedTool is "QR" or "DataMatrix" or "Pdf417" && codes!.Classes.Contains("armed"));
                d.CancelInsert();
                E2EPump.Pump(50);
            }

            // Repeat reads as a centered control rather than text in a box's corner.
            var repeatCaption = view.FindControl<ToggleButton>("RepeatToolButton")?
                .GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text == "Repeat");
            var repeatHost = view.FindControl<ToggleButton>("RepeatToolButton");
            Check("repeat caption is centered in its button",
                repeatCaption is not null && repeatHost is not null
                && repeatCaption.TranslatePoint(new Point(0, repeatCaption.Bounds.Height / 2), repeatHost) is { } captionMiddle
                && Math.Abs(captionMiddle.Y - repeatHost.Bounds.Height / 2) <= 1
                && captionMiddle.X > repeatHost.Bounds.Width / 4);

            // The bottom bar shows what changes; the size stays in the setup bar.
            d.NewDocumentCommand.Execute(null);
            E2EPump.Pump(600);
            Check("bottom bar does not repeat the label size",
                !d.WorkspaceStatus.Contains(" cm") && d.SetupSummary.Contains(" cm"));
            Check("bottom bar Details hides with nothing to report", !d.HasWorkspaceMessages);

            // Image dithering from the inspector: six modes, a threshold that reaches the
            // ZPL and is stored as unset again at its default, and inversion with undo.
            d.NewDocumentCommand.Execute(null);
            E2EPump.Pump(200);
            byte[] gradient;
            using (var ramp = new SkiaSharp.SKBitmap(64, 32))
            {
                for (int y = 0; y < 32; y++)
                {
                    for (int x = 0; x < 64; x++)
                    {
                        byte level = (byte)(x * 4);
                        ramp.SetPixel(x, y, new SkiaSharp.SKColor(level, level, level));
                    }
                }

                using var encoded = ramp.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                gradient = encoded.ToArray();
            }

            var picture = new ImageElement
            {
                ImageData = gradient, SourcePixelWidth = 64, SourcePixelHeight = 32,
                WidthDots = 256, HeightDots = 128, X = 40, Y = 40,
            };
            d.Document.Elements.Add(picture);
            d.NotifyDocumentEdited();
            d.Selection.Set(picture);
            E2EPump.Pump(400);
            var imagePanel = view.InspectorPane.FindControl<ContentControl>("PropertiesContent")!;
            var modeInput = imagePanel.GetVisualDescendants().OfType<ComboBox>().FirstOrDefault(c => c.Name == "DitherModeInput");
            var thresholdInput = imagePanel.GetVisualDescendants().OfType<Slider>().FirstOrDefault(s => s.Name == "ImageThresholdInput");
            var invertInput = imagePanel.GetVisualDescendants().OfType<CheckBox>().FirstOrDefault(c => c.Name == "ImageInvertInput");
            Check("image dithering offers Atkinson, Stucki and Sierra",
                modeInput?.Items.Cast<object>().Select(o => o.ToString()).ToArray() is { } modes
                && string.Join(",", modes) == "Threshold,Ordered,FloydSteinberg,Atkinson,Stucki,Sierra");
            string defaultZpl = d.GeneratedZpl;
            modeInput?.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, DitherMode.Atkinson);
            E2EPump.Pump(400);
            Check("choosing Atkinson changes the graphic", d.GeneratedZpl != defaultZpl && picture.Dithering == DitherMode.Atkinson);
            modeInput?.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, DitherMode.FloydSteinberg);
            E2EPump.Pump(400);
            thresholdInput?.SetCurrentValue(RangeBase.ValueProperty, 200d);
            E2EPump.Pump(400);
            Check("a higher threshold darkens the graphic in the ZPL",
                thresholdInput is not null && picture.Threshold == 200 && d.GeneratedZpl != defaultZpl);
            thresholdInput?.SetCurrentValue(RangeBase.ValueProperty, 128d);
            E2EPump.Pump(400);
            Check("returning the threshold to 128 stores it as unset and restores the ZPL",
                thresholdInput is not null && picture.Threshold is null && d.GeneratedZpl == defaultZpl);
            invertInput?.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
            E2EPump.Pump(400);
            Check("Invert reaches the ZPL", invertInput is not null && picture.Invert && d.GeneratedZpl != defaultZpl);
            d.UndoCommand.Execute(null);
            E2EPump.Pump(400);
            Check("undo turns Invert back off",
                invertInput is not null && d.Document.Elements.OfType<ImageElement>().Single().Invert == false
                && d.GeneratedZpl == defaultZpl);

            var repeatButton = view.FindControl<ToggleButton>("RepeatToolButton");
            Check("repeat placement control is available", repeatButton is not null);
            if (repeatButton is not null)
            {
                window.Width = 1200;
                window.Height = 760;
                d.NewDocumentCommand.Execute(null);
                E2EPump.Pump(150);
                Check("repeat placement starts off", !d.RepeatInsert && repeatButton.IsChecked != true);
                string beforeRepeat = d.SerializeDocument();
                bool undoBeforeRepeat = d.CanUndo;
                Point toggle = repeatButton.TranslatePoint(
                    new Point(repeatButton.Bounds.Width / 2, repeatButton.Bounds.Height / 2), window)!.Value;
                window.MouseDown(toggle, MouseButton.Left);
                window.MouseUp(toggle, MouseButton.Left);
                E2EPump.Pump(100);
                Check("repeat button turns on session mode", d.RepeatInsert && repeatButton.IsChecked == true);
                Check("repeat button leaves label and undo alone",
                    d.SerializeDocument() == beforeRepeat && d.CanUndo == undoBeforeRepeat);
                var insertMenu = view.FindControl<MenuItem>("InsertOptionsMenu")!;
                var repeatMenu = view.FindControl<MenuItem>("RepeatPlacementMenu")!;
                Check("Insert menu reflects repeat button", repeatMenu.IsChecked);
                insertMenu.Open();
                E2EPump.Pump(100);
                repeatMenu.Focus();
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
                E2EPump.Pump(100);
                insertMenu.Close();
                Check("Insert menu turns repeat off", !d.RepeatInsert && repeatButton.IsChecked != true);
                insertMenu.Open();
                E2EPump.Pump(100);
                repeatMenu.Focus();
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
                E2EPump.Pump(100);
                insertMenu.Close();
                Check("Insert menu turns repeat back on", d.RepeatInsert && repeatButton.IsChecked == true);
                Check("Insert menu leaves label and undo alone",
                    d.SerializeDocument() == beforeRepeat && d.CanUndo == undoBeforeRepeat);

                d.AddBoxCommand.Execute(null);
                Point firstBox = canvas.TranslatePoint(canvas.DotsToView(100, 100), window)!.Value;
                window.MouseDown(firstBox, MouseButton.Left);
                window.MouseUp(firstBox, MouseButton.Left);
                E2EPump.Pump(150);
                Check("repeat keeps box tool after first click",
                    d.Document.Elements.Count == 1 && d.IsPlacing && d.ArmedTool == "Box");
                Point secondBox = canvas.TranslatePoint(canvas.DotsToView(400, 300), window)!.Value;
                window.MouseDown(secondBox, MouseButton.Left);
                window.MouseUp(secondBox, MouseButton.Left);
                E2EPump.Pump(150);
                Check("repeat places another box with same tool",
                    d.Document.Elements.Count == 2 && d.Document.Elements.All(e => e is BoxElement) &&
                    d.IsPlacing && d.ArmedTool == "Box");
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                E2EPump.Pump(100);
                Check("Escape stops tool but keeps repeat preference", !d.IsPlacing && d.RepeatInsert);
                d.UndoCommand.Execute(null);
                Check("first undo removes only second placement", d.Document.Elements.Count == 1);
                d.UndoCommand.Execute(null);
                Check("second undo removes first placement", d.Document.Elements.Count == 0);

                d.AddTextCommand.Execute(null);
                Point firstText = canvas.TranslatePoint(canvas.DotsToView(100, 100), window)!.Value;
                window.MouseDown(firstText, MouseButton.Left);
                window.MouseUp(firstText, MouseButton.Left);
                E2EPump.Pump(400);
                window.KeyTextInput("First");
                E2EPump.Pump(150);
                Point secondText = canvas.TranslatePoint(canvas.DotsToView(450, 300), window)!.Value;
                window.MouseDown(secondText, MouseButton.Left);
                window.MouseUp(secondText, MouseButton.Left);
                E2EPump.Pump(400);
                window.KeyTextInput("Second");
                E2EPump.Pump(500);
                Check("repeat text can be typed after each placement",
                    d.Document.Elements.OfType<TextElement>().Select(e => e.Text)
                        .SequenceEqual(new[] { "First", "Second" }) && d.IsPlacing);
                using (var repeatFrame = window.CaptureRenderedFrame())
                    repeatFrame?.Save(Path.Combine(output, "repeat-place-and-type.png"), PngBitmapEncoderOptions.Default);

                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                d.InsertAt(d.AddBoxCommand, 600, 350);
                E2EPump.Pump(150);
                Check("Insert Here remains one-shot in repeat mode",
                    d.Document.Elements.Count == 3 && d.Document.Elements[^1] is BoxElement &&
                    !d.IsPlacing && d.RepeatInsert);

                d.NewDocumentCommand.Execute(null);
                d.AddBoxCommand.Execute(null);
                Point drawStart = canvas.TranslatePoint(canvas.DotsToView(120, 120), window)!.Value;
                Point drawEnd = canvas.TranslatePoint(canvas.DotsToView(330, 230), window)!.Value;
                window.MouseDown(drawStart, MouseButton.Left);
                window.MouseMove(drawEnd);
                window.MouseUp(drawEnd, MouseButton.Left);
                E2EPump.Pump(150);
                Check("repeat keeps tool after drawing",
                    d.Document.Elements.Count == 1 && d.Document.Elements[0] is BoxElement &&
                    d.IsPlacing && d.ArmedTool == "Box");
                window.MouseDown(drawStart, MouseButton.Left);
                window.MouseMove(drawEnd);
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                window.MouseUp(drawEnd, MouseButton.Left);
                E2EPump.Pump(150);
                Check("Escape discards unfinished repeat draw",
                    d.Document.Elements.Count == 1 && !d.IsPlacing && d.RepeatInsert);
                window.Width = 700;
                window.Height = 480;
                d.NewDocumentCommand.Execute(null);
                E2EPump.Pump(150);
                d.AddBoxCommand.Execute(null);
                Point compactFirst = canvas.TranslatePoint(canvas.DotsToView(80, 80), window)!.Value;
                window.MouseDown(compactFirst, MouseButton.Left);
                window.MouseUp(compactFirst, MouseButton.Left);
                E2EPump.Pump(150);
                Point compactSecond = canvas.TranslatePoint(canvas.DotsToView(420, 250), window)!.Value;
                window.MouseDown(compactSecond, MouseButton.Left);
                window.MouseUp(compactSecond, MouseButton.Left);
                E2EPump.Pump(150);
                Check("repeat placement works in compact window",
                    Within(repeatButton, view.FindControl<Border>("CreationRail")!) &&
                    d.Document.Elements.Count == 2 && d.IsPlacing);
                using (var compactRepeatFrame = window.CaptureRenderedFrame())
                    compactRepeatFrame?.Save(Path.Combine(output, "compact-repeat.png"), PngBitmapEncoderOptions.Default);
                d.NewDocumentCommand.Execute(null);
                Check("new label cancels armed tool but keeps repeat preference",
                    !d.IsPlacing && d.Document.Elements.Count == 0 && d.RepeatInsert);
                d.AddBoxCommand.Execute(null);
                repeatButton.IsChecked = false;
                E2EPump.Pump(100);
                Point oneShot = canvas.TranslatePoint(canvas.DotsToView(200, 150), window)!.Value;
                window.MouseDown(oneShot, MouseButton.Left);
                window.MouseUp(oneShot, MouseButton.Left);
                E2EPump.Pump(150);
                Check("turning repeat off makes armed tool one-shot",
                    !d.RepeatInsert && !d.IsPlacing && d.Document.Elements.Count == 1);
            }
            var findBox = view.InspectorPane.OutlinePane.FindControl<TextBox>("OutlineFindBox");
            Check("Elements has a field finder", findBox is not null);
            if (findBox is not null)
            {
                d.NewDocumentCommand.Execute(null);
                window.Width = 1200;
                window.Height = 760;
                E2EPump.Pump(150);
                TextElement? firstMatch = null, secondMatch = null;
                for (int i = 0; i < 30; i++)
                {
                    var field = new TextElement
                    {
                        X = 20, Y = 10 + i * 15, FontHeightDots = 12, ZOrder = 30 - i,
                        Name = i == 4 ? "Shipping field" : i == 22 ? "Backup field" : $"Item {i}",
                        Text = i == 4 ? "ZX-410" : i == 22 ? "ZX-410\nspare" : $"Value {i}",
                    };
                    d.Document.Elements.Add(field);
                    if (i == 4) firstMatch = field;
                    if (i == 22) secondMatch = field;
                }
                var namedBarcode = new BarcodeElement
                {
                    X = 300, Y = 30, ZOrder = 0, Name = "Tracking code", Data = "INV-999",
                };
                d.Document.Elements.Add(namedBarcode);
                d.NotifyDocumentEdited();
                inspectorTabs.SelectedIndex = 1;
                if (!inspector.IsVisible)
                {
                    view.FindControl<Button>("ShowInspectorButton")!.RaiseEvent(
                        new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                }
                E2EPump.Pump(400);
                string beforeFind = d.SerializeDocument();
                string zplBeforeFind = d.GeneratedZpl;
                bool undoBeforeFind = d.CanUndo;
                int rowsBeforeFind = d.Outline.Count;
                findBox.Focus();
                window.KeyTextInput("ZX-410");
                E2EPump.Pump(250);
                Check("finder searches full content behind names",
                    ReferenceEquals(d.SelectedElement, firstMatch) && d.OutlineFindStatus == "1/2");
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
                E2EPump.Pump(300);
                Check("Enter advances to the next matching field",
                    ReferenceEquals(d.SelectedElement, secondMatch) && d.OutlineFindStatus == "2/2");
                var outline = view.InspectorPane.OutlinePane.FindControl<ListBox>("ElementsList")!;
                Check("finder scrolls the matching row into view",
                    outline.GetVisualDescendants().OfType<ListBoxItem>().Any(item =>
                        ReferenceEquals(item.DataContext, d.SelectedOutlineRow) && Within(item, outline)));
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
                E2EPump.Pump(150);
                Check("finder wraps after the last match",
                    ReferenceEquals(d.SelectedElement, firstMatch) && d.OutlineFindStatus == "1/2");
                findBox.Text = "shipping";
                E2EPump.Pump(150);
                Check("finder matches user names", ReferenceEquals(d.SelectedElement, firstMatch) &&
                    d.OutlineFindStatus == "1/1");
                findBox.Text = "410 spare";
                E2EPump.Pump(150);
                Check("finder matches across content line breaks",
                    ReferenceEquals(d.SelectedElement, secondMatch) && d.OutlineFindStatus == "1/1");
                findBox.Text = "shipping";
                E2EPump.Pump(100);
                findBox.Text = "zzmissing";
                E2EPump.Pump(150);
                Check("missing query keeps the selected field", d.OutlineFindStatus == "No matches" &&
                    ReferenceEquals(d.SelectedElement, firstMatch));
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                E2EPump.Pump(150);
                Check("Escape clears find without dropping selection",
                    findBox.Text == string.Empty && d.OutlineFindStatus == string.Empty &&
                    ReferenceEquals(d.SelectedElement, firstMatch));
                Check("finding keeps all stacking rows", d.Outline.Count == rowsBeforeFind);
                Check("finding leaves label, ZPL and undo alone",
                    d.SerializeDocument() == beforeFind && d.GeneratedZpl == zplBeforeFind &&
                    d.CanUndo == undoBeforeFind);
                findBox.Text = "INV-999";
                E2EPump.Pump(150);
                Check("finder searches barcode data behind its name",
                    ReferenceEquals(d.SelectedElement, namedBarcode) && d.OutlineFindStatus == "1/1");

                window.Width = 700;
                window.Height = 480;
                E2EPump.Pump(150);
                if (!inspector.IsVisible)
                {
                    view.FindControl<Button>("ShowInspectorButton")!.RaiseEvent(
                        new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    E2EPump.Pump(100);
                }
                findBox.Text = "Backup";
                E2EPump.Pump(200);
                Check("compact finder stays visible and selects the field",
                    inspector.IsVisible && Within(findBox, inspector) &&
                    ReferenceEquals(d.SelectedElement, secondMatch));
                using (var findFrame = window.CaptureRenderedFrame())
                    findFrame?.Save(Path.Combine(output, "compact-elements-find.png"), PngBitmapEncoderOptions.Default);
                view.InspectorPane.OutlinePane.FindControl<Button>("OutlineFindClearButton")!.RaiseEvent(
                    new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                E2EPump.Pump(100);
                Check("Clear button returns focus to empty search", d.OutlineFindText == string.Empty &&
                    findBox.IsKeyboardFocusWithin);
                findBox.Text = "Backup";
                d.NewDocumentCommand.Execute(null);
                E2EPump.Pump(150);
                Check("new label clears finder", findBox.Text == string.Empty &&
                    d.OutlineFindStatus == string.Empty);
            }
            var editButton = view.InspectorPane.OutlinePane.FindControl<Button>("EditSelectedButton");
            Check("Elements has an Edit action", editButton is not null);
            if (editButton is not null && findBox is not null)
            {
                var editMenu = view.FindControl<MenuItem>("EditSelectedMenu")!;
                Check("Edit is disabled with no selection", !editButton.IsEnabled && !editMenu.IsEnabled);
                int tabWithoutSelection = inspectorTabs.SelectedIndex;
                window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null);
                E2EPump.Pump(100);
                Check("F2 without selection leaves the inspector alone",
                    inspectorTabs.SelectedIndex == tabWithoutSelection && !d.HasSelection);

                window.Width = 1200;
                window.Height = 760;
                d.NewDocumentCommand.Execute(null);
                var parcel = new TextElement { X = 120, Y = 100, Text = "Old value", Name = "Parcel ID" };
                d.Document.Elements.Add(parcel);
                d.NotifyDocumentEdited();
                inspectorTabs.SelectedIndex = 1;
                if (!inspector.IsVisible)
                {
                    view.FindControl<Button>("ShowInspectorButton")!.RaiseEvent(
                        new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                }
                E2EPump.Pump(350);
                findBox.Text = "Parcel ID";
                findBox.Focus();
                E2EPump.Pump(150);
                Check("finder selection enables Edit", editButton.IsEnabled && editMenu.IsEnabled &&
                    ReferenceEquals(d.SelectedElement, parcel));
                string beforeEdit = d.SerializeDocument();
                bool undoBeforeEdit = d.CanUndo;
                window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null);
                E2EPump.Pump(400);
                var contentEditor = view.InspectorPane.FindControl<ContentControl>("PropertiesContent")!
                    .GetVisualDescendants().OfType<AutoCompleteBox>().FirstOrDefault();
                var innerEditor = contentEditor?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
                Check("F2 opens Properties from finder and focuses content",
                    inspector.IsVisible && inspectorTabs.SelectedIndex == 0 &&
                    contentEditor?.IsKeyboardFocusWithin == true);
                Check("F2 selects existing content without editing it",
                    innerEditor is not null && innerEditor.SelectionStart == 0 &&
                    innerEditor.SelectionEnd == innerEditor.Text?.Length &&
                    d.SerializeDocument() == beforeEdit && d.CanUndo == undoBeforeEdit);
                window.KeyTextInput("SHIP");
                E2EPump.Pump(500);
                Check("typing after F2 replaces the selected field's content",
                    parcel.Text == "SHIP" && d.GeneratedZpl.Contains("^FDSHIP", StringComparison.Ordinal));

                inspectorTabs.SelectedIndex = 1;
                findBox.Focus();
                view.FindControl<MenuItem>("EditOptionsMenu")!.Open();
                E2EPump.Pump(100);
                editMenu.Focus();
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
                E2EPump.Pump(350);
                Check("Edit menu opens the selected field's content editor",
                    inspectorTabs.SelectedIndex == 0 &&
                    view.InspectorPane.FindControl<ContentControl>("PropertiesContent")!
                        .GetVisualDescendants().OfType<AutoCompleteBox>()
                        .Any(box => box.IsKeyboardFocusWithin));
                view.FindControl<MenuItem>("EditOptionsMenu")!.Close();

                d.NewDocumentCommand.Execute(null);
                var shape = new BoxElement { X = 80, Y = 80, Name = "Old box" };
                d.Document.Elements.Add(shape);
                d.NotifyDocumentEdited();
                d.Selection.Set(shape);
                inspectorTabs.SelectedIndex = 1;
                E2EPump.Pump(300);
                string shapeZpl = d.GeneratedZpl;
                editButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                E2EPump.Pump(350);
                var nameEditor = view.InspectorPane.FindControl<TextBox>("ElementNameInput")!;
                Check("Edit button focuses shape name",
                    inspectorTabs.SelectedIndex == 0 && nameEditor.IsKeyboardFocusWithin &&
                    nameEditor.SelectionStart == 0 && nameEditor.SelectionEnd == nameEditor.Text?.Length);
                window.KeyTextInput("Frame");
                E2EPump.Pump(500);
                Check("renaming a shape leaves printable ZPL alone",
                    shape.Name == "Frame" && d.GeneratedZpl == shapeZpl);

                d.NewDocumentCommand.Execute(null);
                var compactField = new TextElement { X = 100, Y = 100, Text = "Compact" };
                d.Document.Elements.Add(compactField);
                d.NotifyDocumentEdited();
                d.Selection.Set(compactField);
                inspectorTabs.SelectedIndex = 1;
                window.Width = 700;
                window.Height = 480;
                E2EPump.Pump(150);
                if (inspector.IsVisible)
                {
                    view.InspectorPane.FindControl<Button>("HideInspectorButton")!.RaiseEvent(
                        new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                }
                canvas.Focus();
                window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null);
                E2EPump.Pump(400);
                Check("F2 reveals compact inspector and content editor",
                    inspector.IsVisible && Within(inspector, window) && inspectorTabs.SelectedIndex == 0 &&
                    view.InspectorPane.FindControl<ContentControl>("PropertiesContent")!
                        .GetVisualDescendants().OfType<AutoCompleteBox>()
                        .Any(box => box.IsKeyboardFocusWithin));
                using (var editFrame = window.CaptureRenderedFrame())
                    editFrame?.Save(Path.Combine(output, "compact-edit-selected.png"), PngBitmapEncoderOptions.Default);
                Check("keyboard help documents F2",
                    new ShortcutsViewModel().Groups.SelectMany(g => g.Entries)
                        .Any(entry => entry.Keys == "F2"));
            }
            var quickEditor = view.InspectorPane.OutlinePane.FindControl<ContentControl>("QuickContentEditor");
            Check("Elements has a quick content editor", quickEditor is not null);
            if (quickEditor is not null && findBox is not null)
            {
                window.Width = 1200;
                window.Height = 760;
                d.NewDocumentCommand.Execute(null);
                var job = new TextElement { X = 100, Y = 100, Text = "Old job", Name = "Job" };
                var sku = new BarcodeElement { X = 100, Y = 180, Data = "ABC123", Name = "SKU" };
                d.Document.Elements.Add(job);
                d.Document.Elements.Add(sku);
                d.NotifyDocumentEdited();
                E2EPump.Pump(250);
                inspectorTabs.SelectedIndex = 1;
                if (!inspector.IsVisible)
                {
                    view.FindControl<Button>("ShowInspectorButton")!.RaiseEvent(
                        new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                }
                string beforeQuickNavigation = d.SerializeDocument();
                bool undoBeforeQuickNavigation = d.CanUndo;
                findBox.Text = "Job";
                E2EPump.Pump(350);
                var jobBox = quickEditor.GetVisualDescendants().OfType<AutoCompleteBox>().FirstOrDefault();
                Check("text selection shows quick content while Elements stays open",
                    quickEditor.IsEffectivelyVisible && jobBox?.Text == "Old job" &&
                    inspectorTabs.SelectedIndex == 1 && ReferenceEquals(d.SelectedElement, job));
                Check("quick editor navigation leaves document and undo alone",
                    d.SerializeDocument() == beforeQuickNavigation && d.CanUndo == undoBeforeQuickNavigation);
                Check("quick editor filters marker suggestions",
                    jobBox?.FilterMode == AutoCompleteFilterMode.Custom &&
                    jobBox.ItemFilter?.Invoke("##CO", "##CODIGO##") == true &&
                    jobBox.ItemFilter?.Invoke("plain", "##CODIGO##") == false &&
                    jobBox.ItemFilter?.Invoke("##PESO@0", new FieldSuggestionItem("@0,000", "@0,000", "Number", IsModifier: true)) == true);
                jobBox?.Focus();
                var jobInner = jobBox?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
                jobInner?.SelectAll();
                window.KeyTextInput("PACKED");
                E2EPump.Pump(450);
                Check("quick text edit writes ZPL without leaving Elements",
                    job.Text == "PACKED" && d.GeneratedZpl.Contains("^FDPACKED", StringComparison.Ordinal) &&
                    inspectorTabs.SelectedIndex == 1 && jobBox?.IsKeyboardFocusWithin == true);
                Check("quick edit changes the document",
                    d.SerializeDocument() != beforeQuickNavigation);

                findBox.Text = "SKU";
                E2EPump.Pump(350);
                var skuBox = quickEditor.GetVisualDescendants().OfType<AutoCompleteBox>().FirstOrDefault();
                Check("finding another field updates quick content",
                    ReferenceEquals(d.SelectedElement, sku) && quickEditor.IsVisible &&
                    skuBox?.Text == "ABC123" && inspectorTabs.SelectedIndex == 1 &&
                    job.Text == "PACKED");
                skuBox?.Focus();
                skuBox?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.SelectAll();
                window.KeyTextInput("ZX900");
                E2EPump.Pump(450);
                Check("quick barcode edit writes data without changing the chosen row",
                    sku.Data == "ZX900" && d.GeneratedZpl.Contains("^FDZX900", StringComparison.Ordinal) &&
                    ReferenceEquals(d.SelectedElement, sku) && inspectorTabs.SelectedIndex == 1);
                d.UndoCommand.Execute(null);
                E2EPump.Pump(350);
                Check("undo restores quick barcode data",
                    d.Document.Elements.OfType<BarcodeElement>().FirstOrDefault(e => e.Name == "SKU")?.Data == "ABC123" &&
                    d.Document.Elements.OfType<TextElement>().FirstOrDefault(e => e.Name == "Job")?.Text == "PACKED");
                d.RedoCommand.Execute(null);
                E2EPump.Pump(350);
                Check("redo restores quick barcode data",
                    d.Document.Elements.OfType<BarcodeElement>().FirstOrDefault(e => e.Name == "SKU")?.Data == "ZX900");
                job = d.Document.Elements.OfType<TextElement>().FirstOrDefault(e => e.Name == "Job") ?? job;
                var unnamed = new TextElement { X = 100, Y = 250, Text = "Draft" };
                d.Document.Elements.Add(unnamed);
                d.NotifyDocumentEdited();
                E2EPump.Pump(250);
                d.Selection.Set(unnamed);
                E2EPump.Pump(250);
                var unnamedBox = quickEditor.GetVisualDescendants().OfType<AutoCompleteBox>().FirstOrDefault();
                unnamedBox?.Focus();
                unnamedBox?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.SelectAll();
                window.KeyTextInput("Ready");
                E2EPump.Pump(450);
                Check("editing an unnamed field keeps its row and focus",
                    unnamed.Text == "Ready" && ReferenceEquals(d.SelectedElement, unnamed) &&
                    unnamedBox?.IsKeyboardFocusWithin == true &&
                    d.SelectedOutlineRow?.Display.Contains("Ready", StringComparison.Ordinal) == true);

                var qr = new QrCodeElement { X = 250, Y = 180, Data = "OLD2D", Name = "Route" };
                d.Document.Elements.Add(qr);
                d.NotifyDocumentEdited();
                E2EPump.Pump(250);
                d.Selection.Set(qr);
                E2EPump.Pump(250);
                var qrBox = quickEditor.GetVisualDescendants().OfType<AutoCompleteBox>().FirstOrDefault();
                qrBox?.Focus();
                qrBox?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.SelectAll();
                window.KeyTextInput("NEW2D");
                E2EPump.Pump(450);
                Check("quick editor writes 2D data",
                    qrBox?.IsKeyboardFocusWithin == true && qr.Data == "NEW2D" &&
                    d.GeneratedZpl.Contains("NEW2D", StringComparison.Ordinal));

                var frame = new BoxElement { X = 250, Y = 80, Name = "Frame" };
                d.Document.Elements.Add(frame);
                d.NotifyDocumentEdited();
                d.Selection.Set(frame);
                E2EPump.Pump(250);
                Check("shape selection hides quick content", !d.HasQuickContent && !quickEditor.IsEffectivelyVisible);
                d.Selection.SetMany(new Element[] { unnamed, qr });
                E2EPump.Pump(150);
                Check("multi-selection hides quick content", !d.HasQuickContent && !quickEditor.IsEffectivelyVisible);
                d.Selection.Clear();
                E2EPump.Pump(150);
                Check("empty selection hides quick content", !d.HasQuickContent && !quickEditor.IsEffectivelyVisible);

                d.Selection.Set(job);
                window.Width = 700;
                window.Height = 480;
                E2EPump.Pump(150);
                view.FindControl<Button>("ShowInspectorButton")!.RaiseEvent(
                    new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                E2EPump.Pump(350);
                Check("quick content fits the compact inspector",
                    inspector.IsEffectivelyVisible && quickEditor.IsEffectivelyVisible &&
                    Within(quickEditor, window) && inspectorTabs.SelectedIndex == 1 &&
                    quickEditor.GetVisualDescendants().OfType<AutoCompleteBox>().Any());
                using (var quickFrame = window.CaptureRenderedFrame())
                    quickFrame?.Save(Path.Combine(output, "compact-quick-content.png"), PngBitmapEncoderOptions.Default);
            }
            var nextQuick = view.InspectorPane.OutlinePane.FindControl<Button>("NextQuickFieldButton");
            var previousQuick = view.InspectorPane.OutlinePane.FindControl<Button>("PreviousQuickFieldButton");
            Check("Elements offers Previous and Next fields",
                nextQuick is not null && previousQuick is not null);
            if (nextQuick is not null && previousQuick is not null && findBox is not null)
            {
                window.Width = 1200;
                window.Height = 760;
                d.NewDocumentCommand.Execute(null);
                var firstQuick = new TextElement { X = 80, Y = 80, Text = "First value", Name = "First" };
                var boxBetween = new BoxElement { X = 180, Y = 80 };
                var groupId = Guid.NewGuid();
                var groupedA = new TextElement { X = 80, Y = 130, Text = "Group A", GroupId = groupId };
                var groupedB = new TextElement { X = 80, Y = 170, Text = "Group B", GroupId = groupId };
                var secondQuick = new BarcodeElement { X = 80, Y = 210, Data = "ABC123", Name = "Second" };
                var thirdQuick = new QrCodeElement { X = 80, Y = 300, Data = "Route", Name = "Third" };
                foreach (var element in new Element[] { firstQuick, boxBetween, groupedA, groupedB, secondQuick, thirdQuick })
                    d.Document.Elements.Add(element);
                d.NotifyDocumentEdited();
                E2EPump.Pump(300);
                inspectorTabs.SelectedIndex = 1;
                if (!inspector.IsVisible)
                {
                    view.FindControl<Button>("ShowInspectorButton")!.RaiseEvent(
                        new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                }
                findBox.Text = "First";
                E2EPump.Pump(300);
                Check("field navigation is enabled for selected content",
                    nextQuick.IsEnabled && previousQuick.IsEnabled &&
                    ReferenceEquals(d.SelectedElement, firstQuick));
                string beforeQuickStep = d.SerializeDocument();
                bool undoBeforeQuickStep = d.CanUndo;
                nextQuick.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                E2EPump.Pump(350);
                var quickValue = view.InspectorPane.OutlinePane.FindControl<ContentControl>("QuickContentEditor")!;
                var stepBox = quickValue.GetVisualDescendants().OfType<AutoCompleteBox>().FirstOrDefault();
                var stepInner = stepBox?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
                Check("Next skips shapes and grouped fields, then selects the value",
                    ReferenceEquals(d.SelectedElement, secondQuick) &&
                    d.OutlineFindText == string.Empty && inspectorTabs.SelectedIndex == 1 &&
                    stepBox?.IsKeyboardFocusWithin == true &&
                    stepInner?.SelectionStart == 0 && stepInner.SelectionEnd == stepInner.Text?.Length);
                Check("field navigation leaves document and undo alone",
                    d.SerializeDocument() == beforeQuickStep && d.CanUndo == undoBeforeQuickStep);
                window.KeyTextInput("SKU9");
                E2EPump.Pump(450);
                Check("typing after Next edits the selected field",
                    secondQuick.Data == "SKU9" && d.GeneratedZpl.Contains("^FDSKU9", StringComparison.Ordinal));

                window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, "\r");
                E2EPump.Pump(350);
                Check("Ctrl+Enter advances to the next editable field",
                    ReferenceEquals(d.SelectedElement, thirdQuick) &&
                    quickValue.GetVisualDescendants().OfType<AutoCompleteBox>()
                        .Any(box => box.IsKeyboardFocusWithin));
                window.KeyPress(Key.Enter, RawInputModifiers.Control | RawInputModifiers.Shift,
                    PhysicalKey.Enter, "\r");
                E2EPump.Pump(350);
                Check("Ctrl+Shift+Enter returns to the previous editable field",
                    ReferenceEquals(d.SelectedElement, secondQuick) &&
                    quickValue.GetVisualDescendants().OfType<AutoCompleteBox>()
                        .Any(box => box.IsKeyboardFocusWithin));
                previousQuick.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                E2EPump.Pump(300);
                Check("Previous selects the earlier field", ReferenceEquals(d.SelectedElement, firstQuick));
                previousQuick.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                E2EPump.Pump(300);
                Check("Previous wraps to the last editable field",
                    ReferenceEquals(d.SelectedElement, thirdQuick));
                nextQuick.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                E2EPump.Pump(300);
                Check("Next wraps to the first editable field",
                    ReferenceEquals(d.SelectedElement, firstQuick));

                window.Width = 700;
                window.Height = 480;
                E2EPump.Pump(150);
                view.FindControl<Button>("ShowInspectorButton")!.RaiseEvent(
                    new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                E2EPump.Pump(200);
                previousQuick.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                E2EPump.Pump(350);
                var outlineList = view.InspectorPane.OutlinePane.FindControl<ListBox>("ElementsList")!;
                Check("compact navigation keeps the selected row visible",
                    inspector.IsEffectivelyVisible && Within(previousQuick, inspector) &&
                    Within(nextQuick, inspector) && ReferenceEquals(d.SelectedElement, thirdQuick) &&
                    outlineList.GetVisualDescendants().OfType<ListBoxItem>().Any(item =>
                        ReferenceEquals(item.DataContext, d.SelectedOutlineRow) && Within(item, outlineList)));
                using (var navigationFrame = window.CaptureRenderedFrame())
                    navigationFrame?.Save(Path.Combine(output, "compact-quick-navigation.png"), PngBitmapEncoderOptions.Default);
                d.Selection.Clear();
                E2EPump.Pump(150);
                Check("field navigation disables without a quick value",
                    !nextQuick.IsEnabled && !previousQuick.IsEnabled);
                var shortcutEntries = new ShortcutsViewModel().Groups.SelectMany(g => g.Entries).ToArray();
                Check("keyboard help documents quick field navigation",
                    shortcutEntries.Any(entry => entry.Keys == "Ctrl + Enter") &&
                    shortcutEntries.Any(entry => entry.Keys == "Ctrl + Shift + Enter"));

                // Preflight panel (J6): clickable findings select affected elements.
                window.Width = 1200;
                window.Height = 760;
                d.NewDocumentCommand.Execute(null);
                var badBarcode = new BarcodeElement
                {
                    Name = "BadEAN",
                    X = 120,
                    Y = 100,
                    Symbology = BarcodeSymbology.Ean13,
                    Data = "ABC",
                    HeightDots = 80,
                };
                var finePrint = new TextElement
                {
                    Name = "FinePrint",
                    X = 120,
                    Y = 40,
                    Text = "tiny",
                    FontHeightDots = 8,
                };
                d.Document.Elements.Add(badBarcode);
                d.Document.Elements.Add(finePrint);
                d.NotifyDocumentEdited();
                E2EPump.Pump(400);
                var preflightBtn = view.FooterPane.FindControl<Button>("PreflightStatusButton")!;
                view.InspectorPane.FindControl<Button>("HideInspectorButton")!.RaiseEvent(
                    new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                E2EPump.Pump(100);
                preflightBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                E2EPump.Pump(200);
                Check("Preflight status button opens Preflight tab",
                    inspector.IsVisible && inspectorTabs.SelectedIndex == 3);
                Check("Preflight counts barcode error and small-text info",
                    d.ErrorFindingCount >= 1 && d.InfoFindingCount >= 1 && d.PreflightSummary.Contains("error"));
                var barcodeRow = view.InspectorPane.FindControl<ItemsControl>("PreflightList")!
                    .GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(b => b.Tag is PreflightItemViewModel item && item.Code == LabelForge.Core.Checks.FindingCodes.BarcodeData);
                Check("Preflight lists the barcode.data finding", barcodeRow is not null);
                if (barcodeRow is not null)
                {
                    d.Selection.Clear();
                    barcodeRow.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    E2EPump.Pump(150);
                    Check("clicking a Preflight finding selects the affected element",
                        d.SelectedElement == badBarcode);
                }
            }
        }
        d.ShutDown();
        window.Close();
        Console.WriteLine($"{checks} layout checks graded, {failures} disagreed");
        if (baseline)
            Console.WriteLine("Baseline failures describe the old layout; they are not passing checks.");
        return failures == 0 ? 0 : 1;

        void Check(string label, bool found)
        {
            checks++;
            if (!found) failures++;
            Console.WriteLine($"{label}: {found} (expected True)");
        }
    }

    private static bool Within(Control child, Control parent)
    {
        if (child.TranslatePoint(default, parent) is not { } point) return false;
        return point.X >= -1 && point.Y >= -1 &&
            point.X + child.Bounds.Width <= parent.Bounds.Width + 1 &&
            point.Y + child.Bounds.Height <= parent.Bounds.Height + 1;
    }
}
