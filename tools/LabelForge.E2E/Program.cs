using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LabelForge.App.Controls;
using LabelForge.App.ViewModels;
using LabelForge.App.Views;
using LabelForge.Core.Rendering;

// The end-to-end harness. It drives the real windows through Avalonia's headless platform
// and prints one line per check, each carrying the value it found beside the value expected,
// so a run reads as a transcript rather than a pass count.
//
// How it is meant to be read:
//   - a check written through Check() or CheckVerdict() grades itself. It prints the same
//     line as any other, compares the two halves as well, and the run exits 1 if any of them
//     disagreed, with the summary at the end naming each one
//   - every other line is transcript only, and there are still far more of those. Migration
//     is incremental: a new check uses the helpers from its first line, an old free-text line
//     moves to them when the check beside it is touched. So exit 0 means no GRADED check
//     disagreed, not that every line held
//   - which is why the diff stays. A run is diffed against the previous one and only the
//     lines the change was meant to touch may differ (the crash-recovery line carries a
//     timestamp and always does). The grade catches what was already wrong when the last run
//     was taken; the diff catches what changed on purpose
//   - a check written for a bug is run against the code BEFORE the fix first, and the line it
//     prints then has to visibly disagree with its own "expected". A check that cannot fail
//     is not a check
//
// Three things that have caught people out in here:
//   - undo deserializes a whole new document, so an Element held across an undo is a
//     detached object; re-fetch from Document.Elements after every undo
//   - a click and a drag close together are a double-click, exactly as in the real editor,
//     so two gestures meant to be separate need a Pump() between them
//   - decimals go out through a formatter that pins InvariantCulture: this is built on a
//     pt-BR machine, and a decimal comma would make two machines' runs differ for no reason
// Pass synthetic with designer to use the committed import fixture even when the local
// corpus is present, reproducing the input available on CI.

Environment.SetEnvironmentVariable("LABELFORGE_HYBRID", args.FirstOrDefault() == "hybrid" ? "1" : null);

AppBuilder.Configure<LabelForge.App.App>()
    .UseSkia()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .SetupWithoutStarting();

if (args.Contains("dark"))
{
    Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
}

// Media presets, field catalogs and crash snapshots all live per machine. Point every
// one of them at scratch locations, so a harness run never touches what the person using
// the app has saved.
string scratchRoot = args.FirstOrDefault() is "hybrid" or "diagnostics" or "properties" or "ui-layout" or "recovery-ui" or "canvas-display" or "menu-options" or "quiet-zone-frames" or "outline-reorder" or "canvas-paint" or "gesture-layers" or "marquee-selection" or "clipboard" or "selection-scale" or "transform-gestures" or "data-context" or "spacing" or "printer-status" or "print-jobs" or "viewer-size" or "viewer-compare" or "viewer-layout" or "cm-units" or "unsaved-changes" or "start-screen" or "updates" or "audit" or "ai-bridge" or "localization"
    ? Path.Combine(AppContext.BaseDirectory, args[0] + "-scratch")
    : AppContext.BaseDirectory;
Directory.CreateDirectory(scratchRoot);
string presetsPath = Path.Combine(scratchRoot, "e2e-user-media.json");
string catalogsPath = Path.Combine(scratchRoot, "e2e-field-catalogs.json");
string recoveryDir = Path.Combine(scratchRoot, "e2e-recovery");
string settingsPath = Path.Combine(scratchRoot, "e2e-user-settings.json");
File.Delete(presetsPath);
File.Delete(catalogsPath);
File.Delete(settingsPath);
if (Directory.Exists(recoveryDir))
{
    Directory.Delete(recoveryDir, recursive: true);
}

// The viewer's compare mode measures against Labelary, which means sending the label
// over the internet. A harness run must not: the same rule as the scratch store paths
// above, and a harder one, because the recipient is a third party rather than a file.
// The offline engine stands in for it, so what is exercised is the comparison rather
// than the service.
string aiBridgePrefix = $"LabelForge.Ai.E2E.{Guid.NewGuid():N}.";
var viewerQueues = new TestPrintQueues();
MainViewModel CreateShell() => new MainViewModel(
    new LabelForge.Core.Media.UserMediaStore(presetsPath),
    new LabelForge.Core.Fields.FieldCatalogStore(catalogsPath),
    new LabelForge.Core.Io.RecoveryStore(recoveryDir, "e2e"),
    () => new LabelForge.Core.Rendering.BinaryKitsRenderer(),
    new LabelForge.Core.Settings.UserSettingsStore(settingsPath),
    recentFilesPath: Path.Combine(scratchRoot, "e2e-recent-files.json"),
    crashLogs: new LabelForge.Core.Io.CrashLogStore(Path.Combine(scratchRoot, "e2e-logs")),
    userPrinterStore: new LabelForge.Core.Printers.UserPrinterStore(Path.Combine(scratchRoot, "e2e-user-printers.json")),
    virtualPrinterStore: new LabelForge.Core.Printing.VirtualPrinterStore(Path.Combine(scratchRoot, "e2e-virtual-printer")),
    printLogStore: new LabelForge.Core.Printing.PrintLogStore(Path.Combine(scratchRoot, "e2e-print-log.jsonl")),
    aiBridgePipePrefix: aiBridgePrefix,
    viewerQueues: viewerQueues,
    aiSecretStore: new LabelForge.Core.Settings.InMemoryAiSecretStore());
ViewerViewModel CreateViewer(Func<IZplRenderer> comparison, IZplRenderer? offline = null) => new(
    comparison,
    new LabelForge.Core.Printing.VirtualPrinterStore(Path.Combine(scratchRoot, "viewer-captures")),
    new LabelForge.Core.Printing.PrintLogStore(Path.Combine(scratchRoot, "viewer-print-log.jsonl")),
    offlineRenderer: offline);
var vm = CreateShell();
var window = new MainWindow { DataContext = vm };
window.Show();

if (args.FirstOrDefault() == "ai-assistant")
{
    vm.Designer.ShutDown();
    window.Close();
    return AiAssistantChecks.Run(scratchRoot);
}

if (args.FirstOrDefault() == "ai-bridge")
{
    return AiBridgeChecks.Run(window, vm, aiBridgePrefix, scratchRoot);
}

if (args.FirstOrDefault() == "ui-layout")
{
    return UiLayoutChecks.Run(window, vm, args.Contains("baseline"));
}

if (args.FirstOrDefault() == "localization")
{
    return LocalizationChecks.Run(window, vm, settingsPath);
}

// The grade. Declared before either mode's block, because the helpers that raise it close
// over these two and a captured local has to be assigned at every place it is called from.
int graded = 0;
var disagreed = new List<string>();
if (args.FirstOrDefault() == "properties" || args is ["hybrid", "properties", ..])
{
    PropertyEditorChecks.Run(window, vm.Designer, (label, held) => Check(label, held, true), Pump);
    Console.WriteLine($"{graded} property editor checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}

if (args is ["diagnostics"] or ["hybrid", "diagnostics"])
{
    var designer = vm.Designer;
    var view = window.FindControl<DesignerView>("DesignerPane")!;
    var diagnosticTabs = view.InspectorPane.FindControl<TabControl>("InspectorTabs")!;
    designer.NewDocumentCommand.Execute(null);
    for (int attempt = 0; attempt < 30 && designer.PreflightSummary == "Checking preview..."; attempt++)
        Pump(100);
    Check("blank preview", designer.PreflightSummary, "Empty preview");
    var barcode = new LabelForge.Core.Model.BarcodeElement
    {
        X = 120, Y = 100, HeightDots = 80, Data = "ABC",
        Symbology = LabelForge.Core.Model.BarcodeSymbology.Ean13,
    };
    designer.Document.Elements.Add(barcode);
    designer.NotifyDocumentEdited();
    Check("pending preview", designer.PreflightSummary, "Checking preview...");
    diagnosticTabs.SelectedIndex = 3;
    Pump(500);
    Button? BarcodeFinding() => view.InspectorPane.FindControl<ItemsControl>("PreflightList")!
        .GetVisualDescendants().OfType<Button>().FirstOrDefault(b =>
            b.Tag is PreflightItemViewModel item && item.Code == LabelForge.Core.Checks.FindingCodes.BarcodeData);
    Check("invalid barcode reported", BarcodeFinding() is { IsEnabled: true } && designer.ErrorFindingCount > 0, true);
    Check("failed preview keeps error count", designer.PreflightSummary.StartsWith("Preview failed") &&
        designer.PreflightSummary.Contains("error"), true);
    designer.NotifyDocumentEdited();
    Pump(400);
    Check("unchanged failure stays visible", designer.PreflightSummary.StartsWith("Preview failed"), true);
    BarcodeFinding()?.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    Pump(150);
    Check("one click opens affected properties", diagnosticTabs.SelectedIndex == 0 && designer.SelectedElement == barcode, true);
    var canvas = view.GetVisualDescendants().OfType<DesignerCanvas>().Single();
    double zoom = canvas.GetZoom();
    if (designer.SelectionProperties is BarcodePropertiesViewModel editor)
        editor.Data = "4006381333931";
    Pump(500);
    Check("repair clears error", designer.ErrorFindingCount == 0 && designer.Underlay is not null, true);
    Check("repair retains editor and zoom", diagnosticTabs.SelectedIndex == 0 && designer.SelectedElement == barcode && canvas.GetZoom() == zoom, true);
    Check("valid preview", designer.PreflightSummary, "Preflight OK");
    RenderConsistencyChecks.Run(designer, scratchRoot, (name, ok) => Check(name, ok, true), Pump);
    designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}

if (args.FirstOrDefault() == "data-context" || args is ["hybrid", "data-context", ..])
{
    var designer = vm.Designer;
    static LabelForge.Core.Model.LabelDocument DataLabel(string sample)
    {
        var label = new LabelForge.Core.Model.LabelDocument();
        label.Elements.Add(new LabelForge.Core.Model.TextElement { Text = "##SKU## ##LOT## ##DATE##" });
        label.SampleValues["LOT"] = sample;
        return label;
    }

    designer.LoadDocument(DataLabel("A"), null);
    Check("CSV attaches to first label", designer.LoadCsvText("SKU\n100\n200", "orders.csv"), true);
    designer.JumpToCsvRecord(2);
    designer.LoadDocument(DataLabel("B"), null);
    Check("same keys in another label detach CSV", !designer.HasCsvLoaded && designer.ActiveCsvValues is null, true);
    string Preview(string name) => designer.Variables.Single(v => v.Name == name).PreviewValue;
    Check("new label supplies its own sample", Preview("LOT"), "Sample · B");
    Check("missing sample is identified", Preview("DATE"), "No sample");
    designer.LoadCsvText("SKU,DATE\n100,one\n200,", "orders.csv");
    var inspector = window.FindControl<DesignerView>("DesignerPane")!.InspectorPane;
    inspector.FindControl<TabControl>("InspectorTabs")!.SelectedIndex = 2;
    Pump(100);
    var pin = inspector.FindControl<CheckBox>("PinCsvCheck")!;
    pin.IsChecked = true;
    Check("data tab pins the current CSV", designer.IsCsvPinned, true);
    designer.NextCsvRecordCommand.Execute(null);
    Check("record updates the variable preview", Preview("SKU"), "CSV · 200");
    Check("empty cell differs from missing sample", Preview("DATE"), "CSV · Empty cell");
    designer.CheckAllCsvRowsCommand.Execute(null);
    Check("batch results available before switching", designer.HasCsvCheckSummary, true);
    designer.LoadDocument(DataLabel("C"), null);
    Check("pinned CSV keeps filename and record", (designer.CsvSourceName, designer.CsvRecordLabel), ("orders.csv", "Record 2 / 2"));
    Check("pinned CSV uses new label fallback", Preview("LOT"), "Sample · C");
    Check("previous batch results cleared", !designer.HasCsvCheckSummary && designer.CsvIssueRows.Count == 0, true);
    designer.Variables.Single(v => v.Name == "LOT").Sample = "edited";
    Check("sample updates immediately", Preview("LOT"), "Sample · edited");
    designer.UndoCommand.Execute(null);
    Check("undo preserves CSV", designer.IsCsvPinned && Preview("SKU") == "CSV · 200", true);
    designer.LoadCsvText("SKU\n300", "other.csv");
    Check("replacement starts unpinned", pin.IsChecked == false && !designer.IsCsvPinned && Preview("SKU") == "CSV · 300", true);
    designer.IsCsvPinned = true;
    designer.ClearCsvCommand.Execute(null);
    Check("clear removes pin and record", !designer.IsCsvPinned && Preview("SKU") == "No sample", true);
    Console.WriteLine($"{graded} data context checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}
if (args.FirstOrDefault() == "spacing" || args is ["hybrid", "spacing", ..])
{
    SpacingChecks.Run(window, vm.Designer, (label, held) => Check(label, held, true));
    Console.WriteLine($"{graded} spacing checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}
if (args.FirstOrDefault() == "hybrid")
{
    HybridChecks.Run(window, vm.Designer, CreateShell, (label, held) => Check(label, held, true), Pump);
    Console.WriteLine($"{graded} Hybrid checks graded, {disagreed.Count} disagreed");
    return disagreed.Count == 0 ? 0 : 1;
}

if (args.FirstOrDefault() == "recovery-ui")
{
    foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
    {
        Application.Current!.RequestedThemeVariant = theme;
        RecoveryContrastChecks.Run(window, vm, (label, held) => Check(label, held, true));
    }
    Console.WriteLine($"{graded} recovery UI checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}

if (args.FirstOrDefault() == "cm-units")
{
    foreach (int dpmm in new[] { 8, 12, 24 })
    {
        var document = new LabelForge.Core.Model.LabelDocument { Dpmm = dpmm };
        var box = new LabelForge.Core.Model.BoxElement { X = 1, WidthDots = 80, HeightDots = 40 };
        int edits = 0;
        var boxEditor = new BoxPropertiesViewModel(box, document, _ => edits++);
        Check($"{dpmm} dpmm: measured lengths default to cm", boxEditor.UnitSuffix, "cm");

        boxEditor.X = 2.5m;
        Check($"{dpmm} dpmm: 2.5 cm position converts to dots", box.X, 25 * dpmm);
        boxEditor.BoxWidth = 1.25m;
        Check($"{dpmm} dpmm: 1.25 cm width converts to dots", box.WidthDots, 125 * dpmm / 10);

        box.X = 1;
        int before = edits;
        decimal oneDotCm = boxEditor.X;
        boxEditor.X = oneDotCm;
        Check($"{dpmm} dpmm: displayed one-dot position round trips", box.X, 1);
        Check($"{dpmm} dpmm: redisplaying one dot records no edit", edits, before);
        boxEditor.UseDots = true;
        Check($"{dpmm} dpmm: printer-dot switch shows exact position", boxEditor.X, 1m);
        boxEditor.UseDots = false;

        var textElement = new LabelForge.Core.Model.TextElement();
        var textEditor = new TextPropertiesViewModel(textElement, document, _ => { });
        textEditor.FontHeight = 0.5m;
        Check($"{dpmm} dpmm: 0.5 cm font height converts to dots",
            textElement.FontHeightDots, 5 * dpmm);

        var barcode = new LabelForge.Core.Model.BarcodeElement();
        var barcodeEditor = new BarcodePropertiesViewModel(barcode, document, _ => { });
        barcodeEditor.Height = 1.25m;
        Check($"{dpmm} dpmm: 1.25 cm bar height converts to dots",
            barcode.HeightDots, 125 * dpmm / 10);

        var ellipse = new LabelForge.Core.Model.EllipseElement
        {
            WidthDots = 20 * dpmm,
            HeightDots = 5 * dpmm,
        };
        var ellipseEditor = new EllipsePropertiesViewModel(ellipse, document, _ => { });
        ellipseEditor.MakeCircleCommand.Execute(null);
        Check($"{dpmm} dpmm: Make Circle preserves the physical width",
            ellipse.HeightDots, ellipse.WidthDots);
    }

    vm.Designer.WidthCm = 5.08m;
    Check("designer label size accepts centimeters", vm.Designer.WidthCm, 5.08m);
    Check("designer keeps millimeters in the document", vm.Designer.Document.WidthMm, 50.8);

    // Decimal formatting consistency under a comma-decimal OS locale (J2).
    var previousCulture = System.Globalization.CultureInfo.CurrentCulture;
    try
    {
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");
        Pump(150);
        var designerView = window.GetVisualDescendants().OfType<DesignerView>().Single();
        var canvas = designerView.FindControl<LabelForge.App.Controls.DesignerCanvas>("Canvas")!;
        vm.Designer.AddTextCommand.Execute(null);
        Pump(100);
        var placement = canvas.TranslatePoint(canvas.DotsToView(150, 140), window)!.Value;
        window.MouseDown(placement, Avalonia.Input.MouseButton.Left);
        window.MouseUp(placement, Avalonia.Input.MouseButton.Left);
        Pump(200);
        var posX = designerView.InspectorPane.FindControl<NumericUpDown>("PositionXInput")!;
        posX.SetCurrentValue(NumericUpDown.ValueProperty, 1.5m);
        Pump(100);
        string displayedX = posX.GetVisualDescendants().OfType<TextBox>().First().Text ?? string.Empty;
        Check("NumericUpDown formats decimals with dot under pt-BR locale", displayedX, "1.5");
        Check("NumericUpDown uses invariant decimal separator", posX.NumberFormat?.NumberDecimalSeparator, ".");
        Check("NumericUpDown disallows thousands grouping",
            (posX.ParsingNumberStyle & System.Globalization.NumberStyles.AllowThousands) == 0, true);
        var gridMenu = designerView.FindControl<MenuItem>("GridMenu")!;
        gridMenu.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
        string[] gridHeaders = gridMenu.Items.OfType<MenuItem>()
            .Select(item => item.Header?.ToString() ?? string.Empty).ToArray();
        Check("Grid menu formats 0.25 cm with dot under pt-BR locale",
            gridHeaders.Contains("0.25 cm") && !gridHeaders.Any(h => h.Contains(',')), true);
    }
    finally
    {
        System.Globalization.CultureInfo.CurrentCulture = previousCulture;
    }

    Console.WriteLine($"{graded} centimeter checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}
if (args.FirstOrDefault() == "viewer-layout")
{
    vm.SelectedTab = MainViewModel.ViewerTab;
    Pump(100);
    var view = window.GetVisualDescendants().OfType<ViewerView>().Single();
    vm.Viewer.LoadZpl("^XA^PW800^LL480^FO20,20^GB100,100,2^FS^XZ"
        + "^XA^FO40,40^GB100,100,2^FS^XZ");
    Pump(500);

    bool WithinViewer(Control child)
    {
        if (child.TranslatePoint(default, view) is not { } point) return false;
        return point.X >= -1 && point.Y >= -1 &&
            point.X + child.Bounds.Width <= view.Bounds.Width + 1 &&
            point.Y + child.Bounds.Height <= view.Bounds.Height + 1;
    }

    Button Action(string label) => view.GetVisualDescendants().OfType<Button>()
        .Single(button => Equals(button.Content, label));

    string output = Path.Combine(AppContext.BaseDirectory, "viewer-layout");
    Directory.CreateDirectory(output);
    foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
    {
        Application.Current!.RequestedThemeVariant = theme;
        foreach (var size in new[] { (1200, 760), (1024, 640), (700, 480) })
        {
            window.Width = size.Item1;
            window.Height = size.Item2;
            Pump(250);
            string tag = $"{theme}-{size.Item1}x{size.Item2}";
            Check($"{tag}: Open stays in viewer", WithinViewer(Action("Open...")), true);
            Check($"{tag}: Print stays in viewer", WithinViewer(Action("Print...")), true);
            var sizeInputs = view.GetVisualDescendants().OfType<NumericUpDown>().ToArray();
            var choices = view.GetVisualDescendants().OfType<ComboBox>().ToArray();
            Check($"{tag}: size and density stay in viewer",
                sizeInputs.Length == 2 && choices.Length == 2 &&
                sizeInputs.All(WithinViewer) && choices.All(WithinViewer), true);
            Check($"{tag}: Compare stays in viewer", WithinViewer(Action("Compare...")), true);
            var preview = view.FindControl<ScrollViewer>("PreviewScroll")!;
            Check($"{tag}: preview stays usable", preview.Bounds.Height >= 180, true);
            using var frame = window.CaptureRenderedFrame();
            Check($"{tag}: screenshot available", frame is not null, true);
            frame?.Save(Path.Combine(output, $"{tag}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
    }

    Console.WriteLine($"{graded} viewer layout checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}
if (args.FirstOrDefault() == "viewer-compare")
{
    var viewer = vm.Viewer;
    viewer.AutoSize = false;
    viewer.WidthMm = 10m;
    viewer.HeightMm = 20m;
    viewer.AutoSize = true;
    viewer.SelectedDensity = viewer.Densities.First(option => option.Dpmm == 24);
    viewer.LoadZpl("^PW241^LL481^XA^FO0,0^GB20,20,1^FS^XZ");
    viewer.CompareCommand.Execute(null);
    Pump(1500);
    Check("compare uses current ZPL width before preview debounce",
        viewer.ComparisonImage?.PixelSize.Width, 241);
    Check("compare uses current ZPL height before preview debounce",
        viewer.ComparisonImage?.PixelSize.Height, 481);
    Check("offline side shows the compared label", viewer.PreviewImage?.PixelSize.Width, 241);
    Check("comparison appears", viewer.HasComparison, true);

    bool outboundDescriptionNotified = false;
    viewer.PropertyChanged += (_, e) =>
    {
        if (e.PropertyName == nameof(ViewerViewModel.OutboundDescription))
        {
            outboundDescriptionNotified = true;
        }
    };
    viewer.ZplText = "^PW250^LL480^XA^FO0,0^GB20,20,1^FS^XZ";
    Check("editing updates the outgoing byte description", outboundDescriptionNotified, true);
    Check("editing clears the old comparison", viewer.HasComparison, false);
    Check("editing releases the old comparison image", viewer.ComparisonImage is null, true);
    Pump(700);
    Check("old comparison stays closed after preview updates", viewer.HasComparison, false);

    viewer.LoadZpl("^PW240^LL480^XA^FO0,0^GB20,20,1^FS^XZ"
        + "^XA^FO10,10^GB20,20,1^FS^XZ");
    Pump(700);
    viewer.CompareCommand.Execute(null);
    Pump(1200);
    Check("multi-label comparison appears", viewer.HasComparison, true);
    viewer.SelectedLabelIndex = 1;
    Check("switching labels clears the old comparison", viewer.HasComparison, false);

    const string markedZpl = "^XA^FO0,0^A0N,30^FD##X##^FS^XZ";
    viewer.ZplText = markedZpl;
    string sentZpl = new LabelForge.Core.Templating.TemplateSubstitutor().Substitute(markedZpl);
    int sentBytes = LabelForge.Core.Io.ZplTextFile.ToBytes(sentZpl).Length;
    Check("outbound description counts the substituted bytes",
        viewer.OutboundDescription.Contains($"{sentBytes:N0} bytes", StringComparison.Ordinal), true);
    Check("outbound description explains sample values",
        viewer.OutboundDescription.Contains("sample values", StringComparison.OrdinalIgnoreCase), true);

    var slow = CreateViewer(() => new DelayedComparisonRenderer());
    slow.LoadZpl("^XA^FO0,0^GB20,20,1^FS^XZ");
    slow.CompareCommand.Execute(null);
    slow.ZplText = "^XA^FO10,10^GB20,20,1^FS^XZ";
    Pump(1500);
    Check("edit during compare discards the stale response", slow.HasComparison, false);
    Check("stale response has no comparison image", slow.ComparisonImage is null, true);
    slow.ShutDown();

    var recording = new DelayedComparisonRenderer(delayMs: 0);
    var shrinking = CreateViewer(() => recording);
    shrinking.LoadZpl("^XA^FO0,0^GB20,20,1^FS^XZ"
        + "^XA^FO10,10^GB20,20,1^FS^XZ"
        + "^XA^FO20,20^GB20,20,1^FS^XZ");
    Pump(700);
    shrinking.SelectedLabelIndex = 2;
    Pump(700);
    shrinking.ZplText = "^XA^FO0,0^GB20,20,1^FS^XZ"
        + "^XA^FO10,10^GB20,20,1^FS^XZ";
    shrinking.CompareCommand.Execute(null);
    Pump(1200);
    Check("compare sends the rendered label index after blocks shrink",
        recording.LastLabelIndex, 1);

    Check("shrinking label comparison cleans up", shrinking.HasComparison, true);
    shrinking.ShutDown();

    // Offline two-label comparison check (I14).
    viewer.LoadZpl("^XA^PW800^LL480^FO40,40^A0N,30,30^FDLOT: ##LOTE##^FS^XZ");
    Pump(400);
    var diffTask = viewer.CompareWithZplAsync("^XA^PW800^LL480^FO80,40^A0N,30,30^FDLOT: NW-99^FS^XZ", "capture.zpl");
    for (var i = 0; i < 40 && !diffTask.IsCompleted; i++) Pump(100);
    diffTask.GetAwaiter().GetResult();
    Pump(100);
    Check("offline label diff shows overlay image", viewer.HasLabelDiff && viewer.LabelDiffOverlayImage is not null, true);
    Check("offline label diff reports command changes", viewer.LabelDiffCommandsText.Contains("- ^FO40,40") && viewer.LabelDiffCommandsText.Contains("+ ^FO80,40"), true);
    Check("offline label diff extracts filled marker value",
        viewer.LabelDiffMarkers.Any(m => m.Marker == "LOTE" && m.FilledValue == "NW-99"), true);
    viewer.ClearLabelDiffCommand.Execute(null);
    Check("closing offline diff clears overlay", viewer.HasLabelDiff, false);

    var controlled = new ViewerRenderChecks.ControlledRenderer();
    var offline = CreateViewer(() => new DelayedComparisonRenderer(), controlled);
    try
    {
        const string multi = "^XA^PW800^LL400^FO20,20^FDHeader^FS^XZ^XA^FO20,40^FD##LOT##^FS^XZ";
        string filled = multi.Replace("##LOT##", "B-02");
        offline.LoadZpl(multi);
        offline.LoadCsvText("LOT\nA-01\nB-02\n");
        offline.NextCsvRecordCommand.Execute(null);
        offline.SelectedLabelIndex = 1;
        Pump(650);
        var gate = controlled.HoldNext();
        var compare = offline.CompareWithZplAsync(filled, "batch.zpl");
        var snapshot = gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        gate.Release.SetResult();
        for (int i = 0; i < 80 && !compare.IsCompleted; i++) Pump(50);
        compare.GetAwaiter().GetResult();
        Check("offline comparison renders the selected CSV record", snapshot.Text == filled, true);
        Check("offline comparison renders the selected format", snapshot.Index, 1);
        Check("resolved fields do not appear as differences", !offline.LabelDiffCommandsText.Contains("^FD"), true);
        var late = controlled.HoldNext();
        compare = offline.CompareWithZplAsync(filled, "obsolete.zpl");
        late.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        offline.ZplText = "^XA^FDreplacement^FS^XZ";
        late.Release.SetResult();
        for (int i = 0; i < 80 && !compare.IsCompleted; i++) Pump(50);
        compare.GetAwaiter().GetResult();
        Check("a delayed offline result cannot replace the current preview", !offline.HasLabelDiff, true);
        offline.LoadPrintedJob(System.Text.Encoding.UTF8.GetBytes(multi), "received.zpl");
        Pump(650);
        var literal = controlled.HoldNext();
        compare = offline.CompareWithZplAsync(multi, "received-copy.zpl");
        snapshot = literal.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        literal.Release.SetResult();
        for (int i = 0; i < 80 && !compare.IsCompleted; i++) Pump(50);
        compare.GetAwaiter().GetResult();
        Check("a captured job stays literal during offline comparison", snapshot.Text, multi);
    }
    finally
    {
        offline.ShutDown();
    }

    DifferenceChecks.Run(window, vm, (label, held) => Check(label, held, true), Pump);
    Console.WriteLine($"{graded} viewer compare checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}
if (args.FirstOrDefault() == "viewer-size")
{
    const string sizedLabels = "^PW800^LL1200^XA^FO0,0^GB20,20,1^FS^XZ"
        + "^XA^PW400^FO0,0^GB20,20,1^FS^XZ"
        + "^LL600^XA^FO0,0^GB20,20,1^FS^XZ";
    var viewer = vm.Viewer;
    viewer.LoadZpl(sizedLabels);
    Pump(700);
    Check("viewer finds three labels", viewer.LabelCount, 3);
    Check("first label width", viewer.WidthMm, 100m);
    Check("first label height", viewer.HeightMm, 150m);

    viewer.SelectedLabelIndex = 1;
    Pump(700);
    Check("second label width", viewer.WidthMm, 50m);
    Check("second label inherits height", viewer.HeightMm, 150m);
    Check("second preview physical size", viewer.StatusText, "5 x 15 cm");

    viewer.SelectedLabelIndex = 2;
    Pump(700);
    Check("third label inherits width", viewer.WidthMm, 50m);
    Check("third label height", viewer.HeightMm, 75m);
    Check("third preview physical size", viewer.StatusText, "5 x 7.5 cm");

    viewer.ZplText = "^PW800^LL1200^XA^FO0,0^GB20,20,1^FS^XZ"
        + "^XA^PW400^LL600^FO0,0^GB20,20,1^FS^XZ";
    Pump(700);
    Check("removed label selects rendered last label", viewer.SelectedLabelIndex, 1);
    Check("removed label physical size", viewer.StatusText, "5 x 7.5 cm");

    viewer.AutoSize = false;
    viewer.WidthCm = 9m;
    viewer.HeightCm = 8m;
    viewer.SelectedLabelIndex = 0;
    Pump(700);
    Check("manual width survives label switch", viewer.WidthMm, 90m);
    Check("manual height survives label switch", viewer.HeightMm, 80m);

    viewer.AutoSize = true;
    viewer.SelectedDensity = viewer.Densities.First(option => option.Dpmm == 24);
    viewer.LoadZpl("^PW241^LL481^XA^FO0,0^GB20,20,1^FS^XZ");
    Pump(700);
    Check("24 dpmm preview shows physical size", viewer.StatusText, "1.004 x 2.004 cm");
    Check("24 dpmm auto size appears in centimeters", viewer.WidthCm, 1.004m);
    Check("handled ^PW/^LL commands are not reported as unsupported", viewer.InfoText, "All commands supported");
    Check("handled ^PW/^LL commands stay visible in tooltip",
        viewer.InfoToolTip.Contains("^PW241", StringComparison.Ordinal)
        && viewer.InfoToolTip.Contains("^LL481", StringComparison.Ordinal), true);

    viewer.LoadZpl("^XA^PW800^LL480^MUM^RFW,H^FO20,20^GB40,40,2^FS^XZ");
    Pump(700);
    Check("unsupported and preview-unrendered commands are reported separately",
        viewer.InfoText, "1 unsupported: ^RFW,H · Not drawn in preview: ^MUM");

    // Clickable Viewer diagnostics jump to exact line (J7).
    viewer.LoadZpl("^XA\n^PW800\n^LL480\n^MUM\n^RFW,H\n^FO20,20^GB40,40,2^FS\n^XZ");
    Pump(700);
    Check("viewer exposes clickable diagnostic items", viewer.HasDiagnosticItems && viewer.DiagnosticItems.Count >= 2, true);
    var rfDiag = viewer.DiagnosticItems.FirstOrDefault(i => i.Message.Contains("^RF", StringComparison.OrdinalIgnoreCase));
    Check("diagnostic item locates exact ^RF line", rfDiag?.Line, 5);
    vm.SelectedTab = MainViewModel.ViewerTab;
    Pump(150);
    var viewerView = window.GetVisualDescendants().OfType<LabelForge.App.Views.ViewerView>().FirstOrDefault();
    var zplEditor = viewerView?.FindControl<AvaloniaEdit.TextEditor>("ZplEditor");
    if (rfDiag is not null && zplEditor is not null)
    {
        viewer.JumpToDiagnosticCommand.Execute(rfDiag);
        Pump(100);
        Check("clicking diagnostic moves ZPL editor caret to line 5", zplEditor.TextArea.Caret.Line, 5);
    }

    // The preview draws both of these identically, so the pill is the only thing that tells
    // a label that prints from one that does not.
    viewer.LoadZpl("^XA^PW800^LL480\n^FO20,20^A0N,30,30^FDP\u00e3o ##NOME##^FS\n^XZ");
    Pump(700);
    Check("an accent the printer reads wrong is not shown as no errors",
        (viewer.HasErrors, viewer.ErrorText), (true, "Accents will print wrong in 1 field(s)"));
    var accentDiag = viewer.DiagnosticItems.FirstOrDefault(i => i.Severity == "Encoding");
    Check("the accent diagnostic names the escape and the line",
        (accentDiag?.Message.Contains("_C6", StringComparison.Ordinal), accentDiag?.Line), (true, 2));
    viewer.LoadZpl("^XA^PW800^LL480\n^FO20,20^A0N,30,30^FH_^FDP_C6o ##NOME##^FS\n^XZ");
    Pump(700);
    Check("the same accent as an escape is clean", (viewer.HasErrors, viewer.ErrorText), (false, "No errors"));

    // Designer <-> Viewer one-click bridge and Generated ZPL element highlight (J7).
    vm.SelectedTab = MainViewModel.DesignerTab;
    Pump(150);
    vm.Designer.NewDocumentCommand.Execute(null);
    var bridgeText = new LabelForge.Core.Model.TextElement { X = 40, Y = 50, Text = "BRIDGE-TEST", FontHeightDots = 32 };
    vm.Designer.Document.Elements.Add(bridgeText);
    vm.Designer.NotifyDocumentEdited();
    Pump(400);
    var designerView = window.GetVisualDescendants().OfType<LabelForge.App.Views.DesignerView>().First();
    var zplPanel = designerView.SourcePane.FindControl<Expander>("ZplPanel")!;
    var zplTextBox = designerView.SourcePane.FindControl<TextBox>("ZplText")!;
    zplPanel.IsExpanded = true;
    vm.Designer.Selection.Set(bridgeText);
    Pump(150);
    string highlighted = zplTextBox.SelectionEnd > zplTextBox.SelectionStart && zplTextBox.Text is not null
        ? zplTextBox.Text[zplTextBox.SelectionStart..zplTextBox.SelectionEnd]
        : string.Empty;
    Check("selecting an element highlights its lines in Generated ZPL",
        highlighted.Contains("^FDBRIDGE-TEST^FS", StringComparison.Ordinal), true);
    zplPanel.IsExpanded = false;

    vm.Designer.OpenInViewerCommand.Execute(null);
    Pump(300);
    Check("Open in Viewer switches to Viewer tab with generated ZPL",
        vm.SelectedTab == MainViewModel.ViewerTab && viewer.ZplText.Contains("^FDBRIDGE-TEST^FS", StringComparison.Ordinal), true);

    viewer.ImportIntoDesignerCommand.Execute(null);
    Pump(150);
    if (window.OwnedWindows.OfType<LabelForge.App.Views.UnsavedChangesWindow>().FirstOrDefault() is { } prompt)
    {
        prompt.FindControl<Button>("DontSaveButton")!.RaiseEvent(
            new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    }
    Pump(300);
    Check("Edit in Designer switches to Designer tab and imports the ZPL",
        vm.SelectedTab == MainViewModel.DesignerTab && vm.Designer.Document.Elements.OfType<LabelForge.Core.Model.TextElement>().Any(t => t.Text == "BRIDGE-TEST"), true);

    // Virtual printer loopback capture check (I13).
    viewer.VirtualPrinter.Start(port: 0, allowLan: false);
    int vpPort = viewer.VirtualPrinter.BoundPort;
    Check("virtual printer listens on loopback", viewer.VirtualPrinter.IsListening && vpPort > 0, true);
    const string capturedZpl = "^XA^PW800^LL480^FO40,40^A0N,30,30^FDVirtual Capture^FS^XZ";
    var vpSend = LabelForge.Core.Printing.RawNetworkPrinter.SendWithStatusAsync("127.0.0.1", vpPort, capturedZpl).GetAwaiter().GetResult();
    Check("virtual printer answers ~HS and accepts job", vpSend.Delivery, LabelForge.Core.Printing.PrintDelivery.Sent);
    Pump(400);
    Check("virtual printer records captured job", viewer.VirtualPrinter.Captures.Count >= 1, true);
    if (viewer.VirtualPrinter.Captures.Count > 0)
    {
        viewer.VirtualPrinter.Captures[0].OpenCommand.Execute(null);
        Pump(400);
        Check("opening a captured job loads its exact ZPL", viewer.ZplText, capturedZpl);
    }
    viewer.VirtualPrinter.Stop();

    var controlled = new ViewerRenderChecks.ControlledRenderer();
    var rendering = CreateViewer(() => new BinaryKitsRenderer(), controlled);
    try
    {
        ViewerRenderChecks.Run(rendering, controlled, (name, held) => Check(name, held, true), Pump);
    }
    finally
    {
        rendering.ShutDown();
    }

    Console.WriteLine($"{graded} viewer size checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}
if (args.FirstOrDefault() == "printer-status")
{
    PrinterStatusChecks.Run(window, vm, (label, held) => Check(label, held, true));
    Console.WriteLine($"{graded} printer status checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}
if (args.FirstOrDefault() == "print-jobs")
{
    PrintJobChecks.Run(window, vm, scratchRoot, viewerQueues, (label, found, wanted) => Check(label, found, wanted));
    Console.WriteLine($"{graded} print job checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}
if (args.FirstOrDefault() == "transform-gestures")
{
    TransformGestureChecks.Run(window, vm.Designer, (label, held) => Check(label, held, true));
    Console.WriteLine($"{graded} transform gesture checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}
if (args.FirstOrDefault() == "selection-scale")
{
    SelectionScaleChecks.Run(window, vm.Designer, (label, held) => Check(label, held, true));
    Console.WriteLine($"{graded} selection scaling checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}
if (args.FirstOrDefault() == "clipboard")
{
    ClipboardChecks.Run(window, scratchRoot, (label, held) => Check(label, held, true));
    Console.WriteLine($"{graded} clipboard checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}
if (args.FirstOrDefault() == "marquee-selection")
{
    MarqueeSelectionChecks.Run(window, vm.Designer, (label, held) => Check(label, held, true));
    Console.WriteLine($"{graded} marquee checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}
if (args.FirstOrDefault() == "gesture-layers")
{
    GesturePreviewChecks.Run(window, vm.Designer, (label, held) => Check(label, held, true));
    Console.WriteLine($"{graded} gesture layer checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}
if (args.FirstOrDefault() == "canvas-paint")
{
    CanvasPaintChecks.Run(window, vm.Designer, (label, held) => Check(label, held, true), reportTimings: true);
    Console.WriteLine($"{graded} paint checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}
if (args.FirstOrDefault() == "outline-reorder")
{
    OutlineReorderChecks.Run(window, vm.Designer, (label, held) => Check(label, held, true));
    Console.WriteLine($"{graded} outline checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}
if (args.FirstOrDefault() == "quiet-zone-frames")
{
    QuietZoneFrameChecks.Run(window, vm.Designer, (label, held) => Check(label, held, true));
    Console.WriteLine($"{graded} frame checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}
if (args.FirstOrDefault() == "updates")
{
    UpdateChecks.Run(scratchRoot, (label, found, wanted) => Check(label, found, wanted));
    Console.WriteLine($"{graded} update checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}
if (args.FirstOrDefault() == "start-screen")
{
    string recent = Path.Combine(scratchRoot, "damaged-recent.json");
    File.WriteAllText(recent, "[");
    LabelForge.App.Services.RecentFilesStore.Add("second.lfl", recent);
    Check("opening another label preserves a damaged recent list", File.ReadAllText(recent), "[");
    File.WriteAllText(recent, "[");
    LabelForge.App.Services.RecentFilesStore.Remove("second.lfl", recent);
    Check("removing a recent file preserves a damaged list", File.ReadAllText(recent), "[");
    StartScreenChecks.Run(scratchRoot, (label, found, wanted) => Check(label, found, wanted));
    Console.WriteLine($"{graded} start-screen checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}
if (args.FirstOrDefault() == "audit")
{
    AuditChecks.Run(scratchRoot, (label, found, wanted) => Check(label, found, wanted));
    Console.WriteLine($"{graded} audit checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}
if (args.FirstOrDefault() == "unsaved-changes")
{
    UnsavedChangesChecks.Run(scratchRoot, (label, found, wanted) => Check(label, found, wanted));
    Console.WriteLine($"{graded} unsaved-changes checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}
if (args.FirstOrDefault() == "menu-options")
{
    MenuOptionChecks.Run(window, vm.Designer, settingsPath, (label, held) => Check(label, held, true));
    Console.WriteLine($"{graded} menu checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}
if (args.FirstOrDefault() == "canvas-display")
{
    CanvasDisplayChecks.Run(window, vm.Designer, (label, held) => Check(label, held, true));
    Console.WriteLine($"{graded} display checks graded, {disagreed.Count} disagreed");
    vm.Designer.ShutDown();
    window.Close();
    return disagreed.Count == 0 ? 0 : 1;
}

if (args.FirstOrDefault() == "snapshot" && args.Length >= 3)
{
    if (LabelForge.Core.Io.StartupFile.FromArguments([args[1]]) is { } sf)
    {
        var opened = vm.OpenStartupFileAsync(sf);
        if (!opened.IsCompletedSuccessfully || !opened.Result)
        {
            Console.Error.WriteLine("The requested file could not open without user input.");
            return 1;
        }
    }
    var d = vm.Designer;
    var pick = d.Document.Elements.FirstOrDefault(e => e is LabelForge.Core.Model.BarcodeElement)
        ?? d.Document.Elements.FirstOrDefault();
    if (pick is not null)
    {
        d.Selection.Set(pick);
    }
    var options = args.Skip(3).ToArray();
    var csvArg = options.FirstOrDefault(a => a.StartsWith("csv=", StringComparison.OrdinalIgnoreCase));
    if (csvArg is not null)
    {
        var csvPath = csvArg["csv=".Length..];
        if (vm.SelectedTab == 1)
        {
            vm.Viewer.LoadCsvFile(csvPath);
        }
        else
        {
            d.LoadCsvFile(csvPath);
        }
    }
    Pump(300);
    var designerView = window.FindControl<DesignerView>("DesignerPane");
    var tabArg = options.FirstOrDefault(a => a.StartsWith("tab=", StringComparison.OrdinalIgnoreCase));
    if (tabArg is not null && designerView?.InspectorPane.FindControl<TabControl>("InspectorTabs") is { } inspectorTabs)
    {
        int tabIndex = tabArg["tab=".Length..].ToLowerInvariant() switch
        {
            "properties" => 0,
            "elements" => 1,
            "data" => 2,
            "preflight" => 3,
            "assistant" => 4,
            _ => -1,
        };
        if (tabIndex >= 0 && tabIndex < inspectorTabs.ItemCount)
        {
            inspectorTabs.SelectedIndex = tabIndex;
        }
    }
    if (options.Any(a => a.Equals("expand-zpl", StringComparison.OrdinalIgnoreCase))
        && designerView?.SourcePane.FindControl<Expander>("ZplPanel") is { } zplPanel)
    {
        zplPanel.IsExpanded = true;
    }
    if (options.Any(a => a.Equals("verify-barcodes", StringComparison.OrdinalIgnoreCase)))
    {
        d.VerifyBarcodesCommand.Execute(null);
        Pump(400);
    }
    var compareArg = options.FirstOrDefault(a => a.StartsWith("compare=", StringComparison.OrdinalIgnoreCase));
    if (compareArg is not null && vm.SelectedTab == 1)
    {
        var otherPath = compareArg["compare=".Length..];
        var otherRead = LabelForge.Core.Io.ZplTextFile.Read(File.ReadAllBytes(otherPath));
        var diffTask = vm.Viewer.CompareWithZplAsync(otherRead.Text, Path.GetFileName(otherPath));
        for (int i = 0; i < 60 && !diffTask.IsCompleted; i++)
        {
            Pump(100);
        }
        diffTask.GetAwaiter().GetResult();
        vm.Viewer.ShowLabelDiffOverlay = true;
        Pump(300);
    }
    designerView?.FindControl<DesignerCanvas>("Canvas")?.ResetView();
    Pump(350);
    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    window.CaptureRenderedFrame()?.Save(args[2], Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    d.ShutDown();
    window.Close();
    return 0;
}

var tabs = window.FindControl<TabControl>("MainTabs")!;
string mode = args.Length > 0 ? args[0] : "designer";
if (mode == "viewer")
{
    tabs.SelectedIndex = 1;
    if (args.Length > 1)
    {
        // Same reader the file picker uses, so the harness exercises encoding
        // detection rather than a lenient decode that only the harness would do.
        var read = LabelForge.Core.Io.ZplTextFile.Read(File.ReadAllBytes(args[1]));
        Console.WriteLine(
            $"opened as {read.EncodingName}, inferred={read.Recovered}, "
            + $"replacement chars={read.Text.Contains('�')} (expected False)");
        vm.Viewer.LoadZplRead(read);
    }
}
else
{
    tabs.SelectedIndex = 0;
    var d = vm.Designer;

    Console.WriteLine($"blank start: {d.Document.Elements.Count} elements (expected 0)");
    d.LoadStarter(LabelForge.Core.Starters.StarterCatalog.Tour);

    // Exercise undo/redo end to end and report each check.
    int baseline = d.Document.Elements.Count;
    d.AddTextCommand.Execute(null);
    Console.WriteLine($"arm insert: IsPlacing={d.IsPlacing} (expected True), count still {d.Document.Elements.Count}");
    d.PlaceAt(200, 100);
    Console.WriteLine($"add: {baseline} -> {d.Document.Elements.Count} (expected {baseline + 1}), placed at {d.SelectedElement!.X},{d.SelectedElement!.Y} (expected 200,100), IsPlacing={d.IsPlacing}");

    d.Selection.Set(d.Document.Elements[^1]);
    d.SelectionProperties!.X = 300m / (d.Document.Dpmm * 10m);
    Check("move via centimeter panel", d.Document.Elements[^1].X, 300);

    d.UndoCommand.Execute(null);
    d.UndoCommand.Execute(null);
    Console.WriteLine($"undo x2: {d.Document.Elements.Count} elements (expected {baseline}), CanRedo={d.CanRedo}");

    d.RedoCommand.Execute(null);
    Console.WriteLine($"redo: {d.Document.Elements.Count} elements (expected {baseline + 1})");

    d.UndoCommand.Execute(null);
    Console.WriteLine($"undo again: {d.Document.Elements.Count} elements (expected {baseline}), CanUndo={d.CanUndo}");

    // Select the barcode and edit type-specific properties through the panel.
    // Clipboard and z-order.
    d.Selection.Set(d.Document.Elements[1]); // Title text at X=50
    d.CopyCommand.Execute(null);
    d.PasteCommand.Execute(null);
    Console.WriteLine($"paste: {d.Document.Elements.Count} elements (expected 5), X={d.SelectedElement!.X} (expected 70)");
    d.DuplicateCommand.Execute(null);
    Console.WriteLine($"duplicate: {d.Document.Elements.Count} elements (expected 6), X={d.SelectedElement!.X} (expected 90)");
    d.SendToBackCommand.Execute(null);
    Console.WriteLine($"send to back: ZOrder={d.SelectedElement!.ZOrder} (expected -1)");
    d.BringToFrontCommand.Execute(null);
    Console.WriteLine($"bring to front: ZOrder={d.SelectedElement!.ZOrder} (expected 5)");
    d.UndoCommand.Execute(null);
    d.UndoCommand.Execute(null);
    d.UndoCommand.Execute(null);
    d.UndoCommand.Execute(null);
    Console.WriteLine($"undo x4 back to loaded: {d.Document.Elements.Count} elements (expected 4)");

    d.Selection.Set(d.Document.Elements[2]);
    var barcodePanel = (BarcodePropertiesViewModel)d.SelectionProperties!;
    barcodePanel.ModuleWidth = 4;
    barcodePanel.Interpretation = false;
    var barcodeModel = (LabelForge.Core.Model.BarcodeElement)d.Document.Elements[2];
    Console.WriteLine($"panel edits: module={barcodeModel.ModuleWidthDots} (expected 4), interp={barcodeModel.PrintInterpretationLine} (expected False)");

    // Undo is identity-based: two edits to different properties are two undo steps,
    // so the first undo reverts only the interpretation toggle.
    d.UndoCommand.Execute(null);
    var afterInterpUndo = (LabelForge.Core.Model.BarcodeElement)d.Document.Elements[2];
    Console.WriteLine($"undo interp edit: module={afterInterpUndo.ModuleWidthDots} (expected 4), interp={afterInterpUndo.PrintInterpretationLine} (expected True)");
    d.UndoCommand.Execute(null);
    Console.WriteLine($"undo module edit: module={((LabelForge.Core.Model.BarcodeElement)d.Document.Elements[2]).ModuleWidthDots} (expected 3)");

    // Save/load round trip through the VM (same path the dialogs use).
    string lfl = d.SerializeDocument();
    d.NewDocumentCommand.Execute(null);
    Console.WriteLine($"new: {d.Document.Elements.Count} elements (expected 0), CanUndo={d.CanUndo} (expected False)");
    d.LoadDocument(LabelForge.Core.Io.LabelDocumentJson.Deserialize(lfl), @"C:\tmp\test.lfl");
    Console.WriteLine($"load: {d.Document.Elements.Count} elements (expected 4), path={d.CurrentFilePath}");

    // Printer profile validation.
    d.SelectedPrinter = LabelForge.Core.Printers.PrinterCatalog.All[1]; // ZD421 203
    d.WidthMm = 120;
    Console.WriteLine($"warning @120mm: '{d.PrinterWarning}' (expect head warning)");
    d.WidthMm = 100;
    Console.WriteLine($"warning @100mm: '{d.PrinterWarning}' (expect empty)");

    // Media catalog: applying a stock sets both dimensions as ONE undo step, and a
    // manual size edit clears the picked media so the field never lies.
    //
    // This stock is continuous, so since A3 its height is MEASURED from the content
    // rather than being the catalog's 101.6: a roll has no die cut to match. The width
    // is the one the catalog states, and the flag coming across is the other half of
    // what applying a continuous media has to do.
    var media = LabelForge.Core.Media.StockCatalog.Search("3007301-T")[0];
    d.SelectedMedia = media;
    Console.WriteLine(FormattableString.Invariant(
        $"media apply: {d.WidthMm} mm wide, continuous={d.IsContinuous}, length measured at {d.HeightMm} mm (expected 75.4, True, measured)"));
    d.UndoCommand.Execute(null);
    Console.WriteLine(FormattableString.Invariant(
        $"media undo: {d.WidthMm}x{d.HeightMm} mm (expected 100x60, one step)"));
    d.SelectedMedia = media;
    d.WidthMm = 80;
    Console.WriteLine($"manual edit clears media: {(d.SelectedMedia is null ? "null" : "still set")} (expected null)");
    d.WidthMm = 100;

    // Picking a die-cut stock while the label is continuous: the height box and the setup
    // summary have to show the stock's height, which is what the document now holds,
    // rather than the die-cut height stored before the pick.
    var dieCut = LabelForge.Core.Media.StockCatalog.Search("02D102102400K")[0];
    d.IsContinuous = true;
    d.SelectedMedia = dieCut;
    Check("die-cut pick on a continuous label: height box",
        FormattableString.Invariant($"{d.HeightMm:0.###}"),
        FormattableString.Invariant($"{dieCut.HeightMm:0.###}"));
    Check("die-cut pick on a continuous label: box matches the document",
        (double)d.HeightMm == d.Document.HeightMm, true);
    d.UndoCommand.Execute(null);
    d.UndoCommand.Execute(null);
    d.SelectedMedia = null;

    // Ticking continuous also pre-ticks the preset form, which is not document state
    // and so is not undone; put it back for the preset checks below.
    d.NewMediaContinuous = false;

    // User media presets: save the current size under a name, find it in the same
    // picker as the Zebra catalog, apply it, and remove it again.
    d.WidthMm = 50.8m;
    d.HeightMm = 30m;
    d.NewMediaName = "Etiqueta Filial";
    d.NewMediaMaterial = "Couche";
    Console.WriteLine($"preset size preview: '{d.NewMediaSizeText}' (expected 5.08 x 3 cm)");
    d.SaveUserMediaCommand.Execute(null);
    Console.WriteLine(
        $"save preset: {d.UserMedia.Count} saved, name cleared={d.NewMediaName.Length == 0}, "
        + $"display='{(d.UserMedia.Count > 0 ? d.UserMedia[0].Display : "none")}' "
        + "(expected 1/True/Etiqueta Filial - Couche (5.08 x 3 cm) - my media)");
    Console.WriteLine(
        $"preset leads the picker: {d.MediaCatalog.Count > 0 && d.MediaCatalog[0].IsUserDefined}, "
        + $"entries={d.MediaCatalog.Count} (expected True/798)");
    Console.WriteLine(
        $"preset survives a reload: {new LabelForge.Core.Media.UserMediaStore(presetsPath).Load().Count} "
        + "on disk (expected 1)");

    d.WidthMm = 100m;
    d.HeightMm = 60m;
    d.SelectedMedia = d.MediaCatalog[0];
    Console.WriteLine(FormattableString.Invariant(
        $"apply preset: {d.WidthMm}x{d.HeightMm} mm (expected 50.8x30)"));

    d.UserMedia[0].RemoveCommand.Execute(null);
    Console.WriteLine(
        $"remove preset: {d.UserMedia.Count} saved, picker back to {d.MediaCatalog.Count}, "
        + $"selection cleared={d.SelectedMedia is null} (expected 0/797/True)");
    d.WidthMm = 100m;
    d.HeightMm = 60m;

    // Corner radius: a picked media brings its own die-cut radius onto the document.
    var roundedMedia = LabelForge.Core.Media.StockCatalog.Search("02D102102400K")[0];
    d.SelectedMedia = roundedMedia;
    Console.WriteLine(FormattableString.Invariant(
        $"media brings its die-cut radius: {d.CornerRadiusMm} mm (catalog says {roundedMedia.RadiusMm}), {d.Document.CornerRadiusDots} dots"));
    d.SelectedMedia = null;
    d.WidthMm = 100m;
    d.HeightMm = 60m;
    d.CornerRadiusMm = 0m;

    // Multi-select: group delete + undo, then leave two selected for the capture.
    d.Selection.SetMany([d.Document.Elements[1], d.Document.Elements[2]]);
    Console.WriteLine($"multi: count={d.SelectionCount}, multi={d.HasMultiSelection}, single={d.IsSingleSelection} (expected 2/True/False)");
    d.DeleteSelectedCommand.Execute(null);
    Console.WriteLine($"group delete: {d.Document.Elements.Count} elements (expected 2), HasSelection={d.HasSelection}");
    d.UndoCommand.Execute(null);
    Console.WriteLine($"undo group delete: {d.Document.Elements.Count} elements (expected 4)");

    // Edge cascade: pasting near the border wraps back near the origin instead of
    // clamping, so repeated pastes never pile up on one spot (review finding).
    var edgeElement = d.Document.Elements[0];
    edgeElement.X = d.Document.WidthDots - 5;
    d.Selection.Set(edgeElement);
    d.CopyCommand.Execute(null);
    d.PasteCommand.Execute(null);
    int firstPasteX = d.SelectedElement!.X;
    d.PasteCommand.Execute(null);
    Console.WriteLine($"edge paste wrap: first X={firstPasteX} (expected 20), second X={d.SelectedElement!.X} (expected 40, not stacked)");

    // Off-label placement: park the QR past the right edge. The canvas should show
    // it dimmed on the pasteboard with an amber outline, the toolbar should warn,
    // and the export ZPL should skip it (checked after the render pump below).
    d.Document.Elements[3].X = d.Document.WidthDots + 40;

    // Guides: teal lines with ruler markers, saved with the document.
    d.Document.VerticalGuides.Add(200);
    d.Document.VerticalGuides.Add(d.Document.WidthDots / 2);
    d.Document.HorizontalGuides.Add(240);
    d.NotifyDocumentEdited();

    // Single selection for the capture: shows the 8 handles + rotation handle.
    d.Selection.Set(d.Document.Elements[2]);
}

Pump(2500);

if (mode == "designer")
{
    var d = vm.Designer;
    Console.WriteLine($"placement warning: '{d.PlacementWarning}' (expect QR outside, will not print)");
    // The preview reaches as far as the furthest off-label footprint, capped at the
    // pasteboard. The header box moved to the right edge above overflows by about 9.5 cm,
    // past the 5 cm pasteboard of a 10 cm label, so the cap is what applies.
    Console.WriteLine($"underlay margin: {d.UnderlayMarginDots} dots (expected 400 at 8 dpmm: the whole pasteboard)");

    // The canvas draws the underlay into a rectangle taken from Bitmap.Size, which is
    // device-independent pixels, while the label is counted in printer dots. The two are
    // only the same number while the bitmap says 96 dpi, so this is the contract that
    // decides whether a dot is a pixel. It survived the switch from a decoded PNG to a
    // raw pixel buffer because the buffer is built with the same dpi the decoder used;
    // build it with any other and the label silently changes size on screen.
    Console.WriteLine(
        $"underlay is dot for dot: {d.Underlay?.PixelSize} px, {d.Underlay?.Size} dip, "
        + $"{d.Underlay?.Dpi} dpi (expected equal sizes at 96, 96)");

    // A drag is a stream of live frames and one committed edit at the end of it. The
    // recovery snapshot belongs to the edit: it serializes the document and writes it into
    // the user's profile directory, and every frame of a drag changes the document, so
    // before this was gated a drag wrote that file about forty-five times a second.
    {
        d.NotifyDocumentEdited();
        Pump(700);
        string snapshots() => string.Join(
            ";",
            Directory.Exists(recoveryDir)
                ? Directory.GetFiles(recoveryDir)
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .Select(f => $"{Path.GetFileName(f)}@{File.GetLastWriteTimeUtc(f):O}#{new FileInfo(f).Length}")
                : []);

        string before = snapshots();
        var dragged = d.Document.Elements[0];
        int startX = dragged.X;
        for (int frame = 0; frame < 40; frame++)
        {
            dragged.X = startX + frame;
            d.NotifyDocumentPreview();
            Dispatcher.UIThread.RunJobs();
        }

        Pump(700);
        Console.WriteLine(
            $"drag writes no recovery snapshot: {snapshots() == before} (expected True), "
            + $"canvas kept up over 40 frames: {d.CanvasRevision > 0} (expected True)");

        d.NotifyDocumentEdited();
        Pump(700);
        Console.WriteLine(
            $"releasing writes it once: {snapshots() != before} (expected True)");

        dragged.X = startX;
        d.NotifyDocumentEdited();
        Pump(700);
    }
    Console.WriteLine($"export skips parked QR: {!d.GeneratedZpl.Contains("^BQ")} (expected True)");

    var reloaded = LabelForge.Core.Io.LabelDocumentJson.Deserialize(d.SerializeDocument());
    Console.WriteLine($"guides round trip: {reloaded.VerticalGuides.Count} vertical / {reloaded.HorizontalGuides.Count} horizontal (expected 2/1)");

    // Newer features: Data Matrix insert, template variables, job settings.
    int beforeDm = d.Document.Elements.Count;
    d.AddDataMatrixCommand.Execute(null);
    d.PlaceAt(100, 300);
    Console.WriteLine(
        $"datamatrix add: {d.Document.Elements.Count - beforeDm} added, "
        + $"selected type ok={d.SelectedElement is LabelForge.Core.Model.DataMatrixElement} (expected 1/True)");

    // PDF417: inserted from the toolbar, sized by its column count, and drawn by the
    // offline renderer (the canvas underlay is the render of this ZPL).
    int beforePdf = d.Document.Elements.Count;
    d.AddPdf417Command.Execute(null);
    d.PlaceAt(360, 300);
    Pump(700);
    Console.WriteLine(
        $"pdf417 add: {d.Document.Elements.Count - beforePdf} added, "
        + $"selected type ok={d.SelectedElement is LabelForge.Core.Model.Pdf417Element} (expected 1/True)");
    Console.WriteLine($"pdf417 in ZPL: {d.GeneratedZpl.Contains("^B7N,8,2,5,,N")} (expected True)");

    if (d.SelectionProperties is Pdf417PropertiesViewModel pdf)
    {
        Console.WriteLine($"pdf417 shape: '{pdf.ShapeInfo}', warning='{pdf.Warning}' (expect no warning)");

        // Automatic columns hand the shape to the printer, so the panel has to say the
        // preview is one plausible layout rather than the one that will print.
        pdf.Columns = 0;
        Pump(700);
        Console.WriteLine($"pdf417 automatic: '{pdf.ShapeInfo}', warns={pdf.HasWarning} (expected True)");
        Console.WriteLine($"pdf417 automatic in ZPL: {d.GeneratedZpl.Contains("^B7N,8,2,,,N")} (expected True)");
        Capture("designer-pdf417.png");

        pdf.Columns = 5;
        Pump(500);
    }
    else
    {
        Console.WriteLine("pdf417 panel: no Pdf417PropertiesViewModel (expected one)");
    }

    // The graphic primitives ZPL has always had and this designer never offered: the
    // ellipse (which is also how a circle is drawn), the diagonal line, and the corner
    // rounding ^GB takes.
    int beforeEllipse = d.Document.Elements.Count;
    d.AddEllipseCommand.Execute(null);
    d.PlaceAt(560, 300);
    Pump(700);
    Console.WriteLine(
        $"ellipse add: {d.Document.Elements.Count - beforeEllipse} added, "
        + $"selected type ok={d.SelectedElement is LabelForge.Core.Model.EllipseElement} (expected 1/True)");
    Console.WriteLine($"ellipse in ZPL: {d.GeneratedZpl.Contains("^GE200,140,3,B")} (expected True)");

    if (d.SelectionProperties is EllipsePropertiesViewModel ellipse)
    {
        Console.WriteLine(
            $"ellipse panel: '{ellipse.TypeName}', circle={ellipse.IsCircle} (expected Ellipse/False)");

        ellipse.MakeCircleCommand.Execute(null);
        Pump(700);
        Console.WriteLine(
            $"made a circle: '{ellipse.TypeName}', circle={ellipse.IsCircle}, "
            + $"in ZPL={d.GeneratedZpl.Contains("^GE200,200,3,B")} (expected Circle/True/True)");

        // LabelForge.ZplEngine draws white ^GE directly, so no preview-gap warning is shown.
        ellipse.IsWhite = true;
        Pump(500);
        Console.WriteLine(
            $"white ellipse needs no preview warning: {!ellipse.HasWhiteNote} (expected True), "
            + $"prints anyway={d.GeneratedZpl.Contains("^GE200,200,3,W")} (expected True)");
        ellipse.IsWhite = false;
        Pump(300);
    }
    else
    {
        Console.WriteLine("ellipse panel: no EllipsePropertiesViewModel (expected one)");
    }

    int beforeDiagonal = d.Document.Elements.Count;
    d.AddDiagonalCommand.Execute(null);
    d.PlaceAt(560, 120);
    Pump(700);
    Console.WriteLine(
        $"diagonal add: {d.Document.Elements.Count - beforeDiagonal} added, "
        + $"selected type ok={d.SelectedElement is LabelForge.Core.Model.DiagonalLineElement} (expected 1/True)");
    Console.WriteLine($"diagonal in ZPL: {d.GeneratedZpl.Contains("^GD200,140,3,B,R")} (expected True)");

    if (d.SelectionProperties is DiagonalPropertiesViewModel diagonal)
    {
        // The lean is a rotation now rather than a tick box, so the panel offers it in the
        // same slot every other field's rotation sits in, with the diagonal's own two words
        // for its two stops. A quarter turn takes the box with it: "/" across 200 by 140,
        // turned, is "\" across 140 by 200, and flipping only the letter would leave the
        // line crossing a box it no longer fits.
        //
        // A turn is the one panel edit that changes another control ON THE SAME PANEL, so it
        // is also the one that has to say so: the size spinners are bound to width and
        // height, and Edit only announces the property that was set. Watched here rather
        // than assumed, because a stale spinner is exactly the "value you cannot read in the
        // panel" this item existed to stop.
        bool announcedTheRest = false;
        diagonal.PropertyChanged += (_, e) => announcedTheRest |= string.IsNullOrEmpty(e.PropertyName);
        diagonal.SelectedOrientation = diagonal.Orientations[1];
        Pump(500);
        Check(
            "the panel turns a diagonal, box and all",
            d.GeneratedZpl.Contains("^GD140,200,3,B,L"), true,
            "^GD140,200,3,B,L: leaning the other way, in a box on its side");
        Check(
            "and the size boxes are told, not left showing the old numbers",
            announcedTheRest, true, "the sides traded places under them");

        // LabelForge.ZplEngine draws one-dot diagonals directly, so no preview-gap warning is shown.
        decimal oneDotCm = decimal.Round(1m / (d.Document.Dpmm * 10m), 3);
        diagonal.Thickness = oneDotCm;
        Pump(500);
        Check("one-dot diagonal needs no preview warning", diagonal.HasThicknessNote, false);
        Check(
            "and is kept at 1 rather than clamped to what the canvas can draw",
            d.GeneratedZpl.Contains("^GD140,200,1,B,L"), true,
            "^GD140,200,1,B,L, in the box the turn above left it in");
        diagonal.Thickness = decimal.Round(3m / (d.Document.Dpmm * 10m), 3);
        Pump(300);
    }
    else
    {
        Console.WriteLine("diagonal panel: no DiagonalPropertiesViewModel (expected one)");
    }

    d.AddBoxCommand.Execute(null);
    d.PlaceAt(300, 120);
    Pump(500);
    if (d.SelectionProperties is BoxPropertiesViewModel roundedBox)
    {
        // Nothing is emitted below a rounding of 1, so every label saved before this
        // generates the bytes it always did.
        Console.WriteLine(
            $"square box stays square in ZPL: {d.GeneratedZpl.Contains("^GB240,140,3,B^FS")} (expected True)");
        roundedBox.CornerRoundness = 5;
        Pump(700);
        Console.WriteLine(
            $"rounded box in ZPL: {d.GeneratedZpl.Contains("^GB240,140,3,B,5^FS")} (expected True)");
    }
    else
    {
        Console.WriteLine("box panel: no BoxPropertiesViewModel (expected one)");
    }

    Capture("designer-primitives.png");

    // Everything drawn above has to survive a save and a reload, since a new element type
    // that is not registered for the .lfl looks perfect until the file is reopened.
    var withPrimitives = LabelForge.Core.Io.LabelDocumentJson.Deserialize(d.SerializeDocument());
    Console.WriteLine(
        $"primitives round trip: "
        + $"{withPrimitives.Elements.OfType<LabelForge.Core.Model.EllipseElement>().Count()} ellipse, "
        + $"{withPrimitives.Elements.OfType<LabelForge.Core.Model.DiagonalLineElement>().Count()} diagonal, "
        + $"rounding={withPrimitives.Elements.OfType<LabelForge.Core.Model.BoxElement>().Max(b => b.CornerRoundness)} "
        + "(expected 1/1/5)");

    d.Document.Elements.Add(new LabelForge.Core.Model.TextElement
    {
        X = 20, Y = 20, Text = "Lot ##LOTE##", FontHeightDots = 30,
    });
    d.PrintCopies = 3;
    d.NotifyDocumentEdited();
    Pump(700);
    Console.WriteLine(
        $"variables panel: {d.Variables.Count} found, "
        + $"first='{(d.Variables.Count > 0 ? d.Variables[0].Name : "none")}' (expected 1/LOTE)");
    Console.WriteLine($"job settings in ZPL: {d.GeneratedZpl.Contains("^PQ3")} (expected True)");
    Console.WriteLine($"markers stay in export: {d.GeneratedZpl.Contains("##LOTE##")} (expected True)");

    // Counters: switching LOTE to a counter hands the run to the printer (^SN), and
    // turning that off turns the same run into one block per copy.
    var lote = d.Variables[0];
    lote.SelectedKind = VariableKindOption.All[1];
    lote.CounterStart = 41;
    lote.CounterPadding = 4;
    Pump(700);
    Console.WriteLine(
        $"counter kind: {lote.Kind}, preview='{lote.PreviewValue}' "
        + "(expected Counter / 0041, 0042, 0043, ...)");
    Console.WriteLine($"printer counter in ZPL: {d.GeneratedZpl.Contains("^SNLot 0041,1,Y")} (expected True)");

    var printerJob = LabelForge.Core.Zpl.PrintJob.Build(d.Document, DateTime.Now);
    Console.WriteLine(
        $"printer-counted job: {Blocks(printerJob.Zpl)} block(s), {printerJob.Labels} labels, "
        + $"byPrinter={printerJob.CountedByPrinter} (expected 1/3/True)");

    lote.UsePrinterCounter = false;
    Pump(700);
    var pcJob = LabelForge.Core.Zpl.PrintJob.Build(d.Document, DateTime.Now);
    Console.WriteLine(
        $"pc-counted job: {Blocks(pcJob.Zpl)} block(s), {pcJob.Labels} labels, "
        + $"0043 present={pcJob.Zpl.Contains("Lot 0043")} (expected 3/3/True)");

    d.UndoCommand.Execute(null);
    Pump(300);
    Console.WriteLine(
        $"undo the printer-counter toggle: byPrinter={d.Variables[0].UsePrinterCounter} (expected True)");

    // Dates: the printer's own clock becomes ^FC placeholders, and a format it cannot
    // express falls back to this PC's clock with a stated reason.
    d.Document.Elements.Add(new LabelForge.Core.Model.TextElement
    {
        X = 20, Y = 60, Text = "##EMISSAO##", FontHeightDots = 24,
    });
    d.NotifyDocumentEdited();
    Pump(700);
    var emissao = d.Variables.First(v => v.Name == "EMISSAO");
    emissao.SelectedKind = VariableKindOption.All[2];
    emissao.UsePrinterClock = true;
    Pump(700);
    Console.WriteLine(
        $"printer clock in ZPL: {d.GeneratedZpl.Contains("^FC%^FD%d/%m/%Y^FS")} (expected True), "
        + $"warning='{d.VariableWarning}' (expect empty)");

    // Capture the Variables panel: clearing the selection collapses the per-element
    // editor so the counter and date rows are the ones on screen.
    d.Selection.Clear();
    Pump(500);
    Capture("designer-variables.png");

    emissao.ClockFormat = "dd MMM yyyy";
    Pump(700);
    Console.WriteLine($"clock fallback: warning='{d.VariableWarning}' (expect PC clock reason)");
    emissao.SelectedKind = VariableKindOption.All[0];
    Pump(400);

    // Input-path checks through the headless window. Holding the left button on the
    // top ruler shows a transient guide (captured mid-hold); releasing removes it
    // without adding a permanent one. Right-clicking the ruler opens the guide menu.
    var canvas = window.GetVisualDescendants().OfType<DesignerCanvas>().First();
    Avalonia.Point onRuler = canvas.TranslatePoint(new Avalonia.Point(300, 13), window)!.Value;
    window.MouseDown(onRuler, MouseButton.Left);
    window.MouseMove(new Avalonia.Point(onRuler.X + 60, onRuler.Y));
    Pump(300);
    Capture("designer-ruler-hold.png");
    window.MouseUp(new Avalonia.Point(onRuler.X + 60, onRuler.Y), MouseButton.Left);
    Console.WriteLine($"ruler hold released: {d.Document.VerticalGuides.Count} vertical guides (expected 2, transient guide gone)");

    Avalonia.Point menuAt = canvas.TranslatePoint(new Avalonia.Point(500, 13), window)!.Value;
    window.MouseDown(menuAt, MouseButton.Right);
    window.MouseUp(menuAt, MouseButton.Right);
    Pump(400);
    Capture("designer-ruler-menu.png");

    // Click the "Insert guide at N mm" item (first row of the flyout, just under
    // the pointer) and confirm a permanent guide lands.
    var itemAt = new Avalonia.Point(menuAt.X + 60, menuAt.Y + 21);
    window.MouseDown(itemAt, MouseButton.Left);
    window.MouseUp(itemAt, MouseButton.Left);
    Pump(300);
    Console.WriteLine($"menu insert: {d.Document.VerticalGuides.Count} vertical guides (expected 3)");
    window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
    Pump(200);

    // Double click on the top ruler inserts a permanent guide without the menu.
    Avalonia.Point dbl = canvas.TranslatePoint(new Avalonia.Point(700, 13), window)!.Value;
    window.MouseDown(dbl, MouseButton.Left);
    window.MouseUp(dbl, MouseButton.Left);
    window.MouseDown(dbl, MouseButton.Left);
    window.MouseUp(dbl, MouseButton.Left);
    Pump(100);
    Console.WriteLine($"ruler double click: {d.Document.VerticalGuides.Count} vertical guides (expected 4)");

    // Zoom API + floating readout.
    canvas.SetZoom(2.0);
    Pump(200);
    var zoomLabel = window.GetVisualDescendants().OfType<Button>()
        .First(b => b.Name == "ZoomLevelButton");
    Console.WriteLine($"zoom: {canvas.GetZoom():0.##}x, label='{zoomLabel.Content}' (expected 2x / 200%)");
    canvas.ResetView();
    Pump(100);

    // A measured 2.5 cm at 8 dpmm lands on 200 printer dots.
    d.Selection.Set(d.Document.Elements[1]);
    var panel = d.SelectionProperties!;
    panel.X = 2.5m;
    Check("position defaults to centimeters", panel.UnitSuffix, "cm");
    Check("centimeter position reaches printer dots", d.Document.Elements[1].X, 200);
    panel.UseDots = true;
    Check("printer-dot position remains available", panel.X, 200m);
    panel.UseDots = false;
    d.Selection.Set(d.Document.Elements[2]);
    Pump(200);

    // Smart-guide drag: grab the top box copy at (40,55) and move +157 dots right.
    // Its left edge lands 3 dots short of the vertical guide at 200 (snaps to 200)
    // and its top edge sits 5 dots below the Title's top at 50 (snaps to 50).
    //
    // The grab point is taken from the element rather than written down, which is the
    // whole reason this check went quiet: it used to press at a fixed (600,450), and once
    // the ellipse arrived at (560,300) with a 200 by 200 footprint that point was inside
    // the ellipse instead. The drag moved the ellipse, the line printed the box, and the
    // box had never moved. A grab point derived from what it means to grab cannot drift
    // that way again.
    var boxCopy = d.Document.Elements[5];
    var boxBounds = new LabelForge.Core.Model.ElementBoundsCalculator().GetBounds(boxCopy);
    int grabX = boxBounds.X + 60;
    int grabY = boxBounds.Y + 25;
    Avalonia.Point dragFrom = canvas.TranslatePoint(canvas.DotsToView(grabX, grabY), window)!.Value;
    Avalonia.Point dragTo = canvas.TranslatePoint(canvas.DotsToView(grabX + 157, grabY), window)!.Value;
    window.MouseDown(dragFrom, MouseButton.Left);
    window.MouseMove(dragTo);
    window.MouseUp(dragTo, MouseButton.Left);
    Pump(200);
    Check("snap drag, box at", $"{boxCopy.X},{boxCopy.Y}", "200,50", "guide X, Title top Y");

    // Alignment commands: with two elements, align-left pulls the Title (X=200) to
    // the Barcode's left edge (X=50); distribution stays disabled below three.
    d.Selection.SetMany([d.Document.Elements[1], d.Document.Elements[2]]);
    Console.WriteLine($"distribute gating with 2 selected: {d.DistributeHorizontalCommand.CanExecute(null)} (expected False)");
    d.AlignLeftCommand.Execute(null);
    Console.WriteLine($"align left: Title X={d.Document.Elements[1].X} (expected 50)");
    d.Selection.SetMany([d.Document.Elements[1], d.Document.Elements[2], d.Document.Elements[4]]);
    Console.WriteLine($"distribute gating with 3 selected: {d.DistributeHorizontalCommand.CanExecute(null)} (expected True)");

    // A rounded label: the canvas shows the die-cut shape while the ZPL, which has no
    // notion of the label outline, stays exactly as it was.
    // Let the pending render from the alignment above land first, or the comparison
    // would be against a stale ZPL and blame the radius for someone else's edit.
    Pump(600);
    string zplBeforeRadius = d.GeneratedZpl;
    d.CornerRadiusMm = 6m;
    Pump(600);
    Console.WriteLine(
        $"radius on the canvas: {d.Document.CornerRadiusDots} dots (expected 48 at 8 dpmm), "
        + $"ZPL unchanged={d.GeneratedZpl == zplBeforeRadius} (expected True)");
    Capture("designer-rounded.png");
    d.CornerRadiusMm = 0m;
    Pump(300);

    // Continuous stock: no die cut, so the label is exactly as long as its content and
    // the height box becomes a readout rather than something to type into.
    decimal dieCutHeight = d.HeightMm;
    d.IsContinuous = true;
    Pump(600);
    Console.WriteLine(
        $"continuous: height {d.HeightMm} mm, editable={d.HasFixedLength} "
        + $"(expected the content length, False)");
    Console.WriteLine(
        $"continuous in ZPL: ^MNN={d.GeneratedZpl.Contains("^MNN")} "
        + $"^LL{d.Document.HeightDots} present={d.GeneratedZpl.Contains("^LL" + d.Document.HeightDots)} "
        + "(expected True/True)");
    Console.WriteLine(
        $"no rounded corners on a roll: {d.Document.EffectiveCornerRadiusMm} mm (expected 0)");
    Capture("designer-continuous.png");

    // Pushing the bottom-most element down makes the roll longer, which is the whole
    // feature. Measured from the ink, not from the origin: the lowest origin is not
    // necessarily the lowest footprint.
    var bounds = new LabelForge.Core.Model.ElementBoundsCalculator();
    var lowest = d.Document.Elements
        .OrderByDescending(e => bounds.GetBounds(e).Y + bounds.GetBounds(e).Height).First();
    decimal lengthBefore = d.HeightMm;
    lowest.Y += 200;
    d.NotifyDocumentEdited();
    Pump(600);
    Console.WriteLine(
        $"length follows content: {lengthBefore} -> {d.HeightMm} mm "
        + "(expected +25 mm, the 200 dots it moved at 8 dpmm)");

    d.IsContinuous = false;
    Pump(400);
    Console.WriteLine(
        $"back to die cut: height {d.HeightMm} mm (expected {dieCutHeight}, the stored one)");
    lowest.Y -= 200;
    d.NotifyDocumentEdited();
    Pump(300);

    // My media flyout, captured with a preset saved so the list is not empty.
    d.NewMediaName = "Etiqueta Filial";
    d.NewMediaMaterial = "Couche";
    d.SaveUserMediaCommand.Execute(null);
    var setupButton = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "LabelSetupButton");
    setupButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    Pump(200);
    var setupWindow = window.OwnedWindows.OfType<LabelSetupWindow>().Single();
    var myMediaButton = setupWindow.GetVisualDescendants().OfType<Button>()
        .First(b => b.Content as string == "My media...");
    myMediaButton.Flyout?.ShowAt(myMediaButton);
    Pump(500);
    Capture("designer-my-media.png", setupWindow);
    myMediaButton.Flyout?.Hide();
    setupWindow.Close();
    d.UserMedia[0].RemoveCommand.Execute(null);
    Pump(200);

    // Armed tool highlight in the left bar, captured while the Box tool is armed.
    d.AddBoxCommand.Execute(null);
    Pump(150);
    Capture("designer-toolbar-armed.png");
    d.CancelInsert();
    d.Selection.Set(d.Document.Elements[2]);
    Pump(150);

    // Graphic import: pull the logos out of an existing label and check they come back
    // as ordinary images that generate, share one download, and survive a save.
    string graphicSource = FindGraphicSource();
    d.NewDocumentCommand.Execute(null);
    d.WidthMm = 100m;
    d.HeightMm = 150m;
    Pump(200);
    d.ImportGraphicsFromZpl(
        LabelForge.Core.Io.ZplTextFile.ReadFile(graphicSource).Text,
        Path.GetFileName(graphicSource));
    Pump(700);
    Console.WriteLine(
        $"import graphics from {Path.GetFileName(graphicSource)}: {d.Document.Elements.Count} elements, "
        + $"all images={d.Document.Elements.All(e => e is LabelForge.Core.Model.ImageElement)}, "
        + $"status='{d.StatusText}'");

    var firstGraphic = (LabelForge.Core.Model.ImageElement)d.Document.Elements[0];
    Console.WriteLine(
        $"first graphic: '{firstGraphic.Name}' {firstGraphic.WidthDots}x{firstGraphic.HeightDots} dots "
        + $"at {firstGraphic.X},{firstGraphic.Y}, {firstGraphic.ImageData.Length} PNG bytes");
    Console.WriteLine(
        $"import is one undo step: CanUndo={d.CanUndo}, "
        + $"undo empties it={UndoLeavesNothing()} (expected True/True)");

    // Place the same stamp a second time: that one should be downloaded once and
    // recalled twice, while the graphics used once each stay inline.
    var twin = (LabelForge.Core.Model.ImageElement)LabelForge.Core.Io.LabelDocumentJson
        .DeserializeElements(LabelForge.Core.Io.LabelDocumentJson.SerializeElements([firstGraphic]))[0];
    twin.Id = Guid.NewGuid();
    twin.Y = firstGraphic.Y + firstGraphic.HeightDots + 20;
    d.Document.Elements.Add(twin);
    d.NotifyDocumentEdited();
    Pump(900);
    Console.WriteLine(
        $"repeated stamp: ~DG count={Count(d.GeneratedZpl, "~DG")}, "
        + $"^XG count={Count(d.GeneratedZpl, "^XG")}, inline ^GF count={Count(d.GeneratedZpl, "^GFA,")} "
        + "(expected 1/2/2: the doubled stamp shares, the two single ones stay inline)");

    var reimported = LabelForge.Core.Io.LabelDocumentJson.Deserialize(d.SerializeDocument());
    Console.WriteLine(
        $"imported graphics survive a save: {reimported.Elements.Count} elements, "
        + $"bytes kept={((LabelForge.Core.Model.ImageElement)reimported.Elements[0]).ImageData.Length}");

    d.Selection.Clear();
    Pump(400);
    Capture("designer-imported-graphics.png");

    // Whole-label import: read a real ZPL file back into the model, then confirm the
    // round trip by regenerating it and comparing against a re-import of that output.
    d.ImportZplDocument(
        LabelForge.Core.Io.ZplTextFile.ReadFile(graphicSource).Text,
        Path.GetFileName(graphicSource));
    Pump(900);
    Console.WriteLine(
        $"import label from {Path.GetFileName(graphicSource)}: {d.Document.Elements.Count} elements "
        + $"[{string.Join(" ", d.Document.Elements.GroupBy(e => e.GetType().Name).Select(g => $"{g.Key}:{g.Count()}"))}]");
    Console.WriteLine($"import status: '{d.StatusText}'");
    Console.WriteLine(
        $"no file path after a ZPL import: {d.CurrentFilePath is null} (expected True, "
        + "saving must ask where the .lfl goes)");

    string generated = new LabelForge.Core.Zpl.ZplGenerator().Generate(d.Document);
    var again = LabelForge.Core.Io.ZplDocumentImport.FromZpl(generated, d.Document.Dpmm);
    Console.WriteLine(
        $"regenerate and re-import is stable: "
        + $"{generated == new LabelForge.Core.Zpl.ZplGenerator().Generate(again.Document)} (expected True)");

    d.Selection.Clear();
    Pump(500);
    Capture("designer-imported-label.png");

    // The two ways an imported label used to come back wrong, both written the way the
    // corpus writes them: a white ^GB clearing the area in front of a graphic, and a ^FH
    // escape naming a code page byte rather than a code point.
    d.ImportZplDocument(
        "^XA\n^FO40,40^GB0,60,200,W^FS\n^FO40,40^GB200,60,60,B^FS\n"
        + "^FO40,140^A0N,40^FH^FDMinist_82rio^FS\n^XZ",
        "erase-and-escape.zpl");
    Pump(900);
    var erase = (LabelForge.Core.Model.LineElement)d.Document.Elements[0];
    Console.WriteLine(
        $"white erase stays white: IsWhite={erase.IsWhite}, ZPL says "
        + $"'{(d.GeneratedZpl.Contains(",W^FS") ? ",W" : ",B")}' (expected True/,W)");
    Console.WriteLine(
        "outline names it: "
        + $"'{d.Outline.First(r => ReferenceEquals(r.Element, erase)).Display}' "
        + "(expected White line, since it draws nothing the eye can find)");
    Console.WriteLine(
        $"hex escape reads its code page: "
        + $"'{((LabelForge.Core.Model.TextElement)d.Document.Elements[2]).Text}' "
        + "(expected Ministerio with an accented e)");

    d.Selection.Clear();
    Pump(400);
    Capture("designer-erase-and-escape.png");

    // ^FT is how real labels place a field, and it stays a ^FT: where one prints depends
    // on the width of whatever fills its marker, so freezing it into a ^FO would pin it
    // to the marker's own width.
    d.ImportZplDocument(
        "^XA\n^FT340,73^A0I,43,43^FD##PESO_LIQUIDO@0,000##^FS\n"
        + "^FT60,300^A0N,40^FDBaseline^FS\n^FO60,360^A0N,40^FDTop left^FS\n^XZ",
        "typeset.zpl");
    Pump(900);
    Console.WriteLine(
        "anchors read per field: "
        + $"{string.Join(", ", d.Document.Elements.Select(e => e.Anchor))} "
        + "(expected Baseline, Baseline, TopLeft)");
    Console.WriteLine(
        $"and written back as they came: ^FT count={Count(d.GeneratedZpl, "^FT")}, "
        + $"^FO count={Count(d.GeneratedZpl, "^FO")}, keeps ^FT340,73="
        + $"{d.GeneratedZpl.Contains("^FT340,73")} (expected 2/1/True)");

    d.Selection.Set(d.Document.Elements[1]);
    Pump(300);
    Console.WriteLine(
        $"panel names the anchor: '{d.SelectionProperties?.SelectedAnchor}' "
        + "(expected the baseline option)");
    Capture("designer-anchors.png");

    // The printer's built-in fonts. A bitmapped font rides in the command name and only
    // prints whole multiples of its own cell, so the panel edits that multiple.
    d.ImportZplDocument(
        "^XA\n^FO20,20^ADN^FDcell size^FS\n^FO20,80^ADN,36,20^FDdouble^FS\n"
        + "^FO20,160^AGN^FDbig^FS\n^FO20,260^A0N,30^FDscalable^FS\n^XZ",
        "fonts.zpl");
    Pump(900);
    Console.WriteLine(
        "fonts read per field: "
        + $"{string.Join(", ", d.Document.Elements.OfType<LabelForge.Core.Model.TextElement>().Select(t => $"{t.Font}@{t.FontHeightDots}x{t.FontWidthDots}"))} "
        + "(expected D@18x10, D@36x20, G@60x40, 0@30x0)");
    Console.WriteLine(
        $"and written back by name: ^AD count={Count(d.GeneratedZpl, "^AD")}, "
        + $"^AG count={Count(d.GeneratedZpl, "^AG")}, ^A0 count={Count(d.GeneratedZpl, "^A0")} "
        + "(expected 2/1/1)");

    d.Selection.Set(d.Document.Elements[1]);
    Pump(300);
    var textPanel = (LabelForge.App.ViewModels.TextPropertiesViewModel)d.SelectionProperties!;
    Console.WriteLine(
        $"panel offers the multiple: {textPanel.Magnification}x, "
        + $"scalable={textPanel.IsScalableFont}, font='{textPanel.SelectedFont}' "
        + "(expected 2x, False, the D option)");
    Console.WriteLine($"and says what the preview can promise: '{textPanel.FontNote}'");
    Capture("designer-fonts.png");

    // A file that states no ^PW/^LL is measured from what it draws, rather than being
    // floated on a default that silently drops whatever hangs past it.
    d.ImportZplDocument(
        "^XA\n^FO0,0^GB320,1600,4,B^FS\n^FO40,1500^A0N,30^FDpast the old default^FS\n^XZ",
        "unsized.zpl");
    Pump(900);
    Console.WriteLine(
        $"unsized file measured: {d.WidthMm}x{d.HeightMm}mm (expected 40x200)");
    Console.WriteLine(
        $"and the low field still prints: {d.GeneratedZpl.Contains("past the old default")} "
        + $"(expected True), status says so: "
        + $"{d.StatusText.Contains("measured from what the label draws")} (expected True)");

    // Element flags: a locked element resists canvas gestures, a "do not print" one stays
    // on the canvas with its own outline and leaves the exported ZPL.
    d.NewDocumentCommand.Execute(null);
    Pump(200);
    d.Document.Elements.Add(new LabelForge.Core.Model.TextElement
    {
        X = 60, Y = 60, Text = "prints normally", FontHeightDots = 40,
    });
    d.Document.Elements.Add(new LabelForge.Core.Model.TextElement
    {
        X = 60, Y = 160, Text = "internal note", FontHeightDots = 40, DoNotPrint = true,
    });
    d.Document.Elements.Add(new LabelForge.Core.Model.BoxElement
    {
        X = 50, Y = 40, WidthDots = 500, HeightDots = 220, ThicknessDots = 3, IsLocked = true,
    });
    d.NotifyDocumentEdited();
    Pump(900);
    Console.WriteLine(
        $"do-not-print stays off the ZPL: {!d.GeneratedZpl.Contains("internal note")} "
        + $"and on the canvas: {d.PlacementWarning.Contains("set not to print")} (expected True/True)");

    var lockedBox = d.Document.Elements[2];
    int lockedX = lockedBox.X;
    d.Selection.SetMany([d.Document.Elements[0], lockedBox]);
    d.AlignLeftCommand.Execute(null);
    Console.WriteLine(
        $"locked element resists alignment: {lockedBox.X == lockedX} (expected True, still at {lockedX})");

    d.Selection.Set(d.Document.Elements[1]);
    Pump(500);
    Capture("designer-element-flags.png");
    d.Selection.Clear();
    Pump(200);

    // Quiet zone: the blank a barcode needs to scan. A neighbour that never touches the
    // ink can still sit in it, which is exactly the mistake that looks like tidy layout.
    d.NewDocumentCommand.Execute(null);
    Pump(200);
    var scanned = new LabelForge.Core.Model.BarcodeElement
    {
        X = 300, Y = 120, Data = "LF-000123", HeightDots = 120, ModuleWidthDots = 3,
    };
    var neighbour = new LabelForge.Core.Model.BoxElement
    {
        X = 120, Y = 120, WidthDots = 160, HeightDots = 120, ThicknessDots = 3,
    };
    d.Document.Elements.Add(scanned);
    d.Document.Elements.Add(neighbour);
    d.Selection.Set(scanned);
    d.NotifyDocumentEdited();
    Pump(900);
    Console.WriteLine(
        $"quiet zone crowded: '{d.ValidationWarning}' (expect the box named as crowding it)");
    Capture("designer-quiet-zone.png");

    neighbour.X = 60;
    d.NotifyDocumentEdited();
    Pump(900);
    Console.WriteLine(
        $"quiet zone cleared by moving 60 dots: '{d.ValidationWarning}' (expect empty)");

    scanned.X = 0;
    d.NotifyDocumentEdited();
    Pump(900);
    Console.WriteLine(
        $"flush with the stock edge: {d.ValidationWarning.Contains("runs off the label")} (expected True)");

    d.CheckQuietZones = false;
    Pump(900);
    Console.WriteLine(
        $"check turned off: '{d.ValidationWarning}' (expect empty), "
        + $"ZPL untouched={d.GeneratedZpl.Contains("^FO0,120")} (expected True)");
    d.CheckQuietZones = true;
    d.Selection.Clear();
    Pump(200);

    // Field catalog: import a field list, bind the label to it, and check that a marker
    // the catalog does not list is named rather than printed silently.
    d.NewDocumentCommand.Execute(null);
    Pump(200);
    d.NewCatalogName = "Etiqueta externa (caixaria)";
    d.ImportFieldCatalog(
        "- ##CODIGO_BARRAS##\t Tipo: String\t Origem: tbVolume.codigo\r\n"
        + "- ##DATA_PRODUCAO##\t Tipo: DateTime\r\n"
        + "- ##TABELA_NUTRICIONAL##\t Tipo: List<ProdutoTabelaNutricionalPrint>\r\n",
        "TodasMarkupsVolumePrint");
    Pump(400);
    Console.WriteLine(
        $"catalog import: '{d.SelectedFieldCatalog?.Name}' with "
        + $"{d.SelectedFieldCatalog?.Fields.Count} fields, bound={d.Document.FieldCatalog.Length > 0} "
        + "(expected the typed name, 3, True)");
    Console.WriteLine(
        $"completion offers: {string.Join(" ", d.FieldSuggestions.Where(s => !s.IsModifier))} (expected full markers)");
    Console.WriteLine(
        $"modifier offers: {d.FieldSuggestions.Any(s => s.IsModifier && s.InsertText == "@dd/MM/yyyy")} (expected True)");

    var good = new LabelForge.Core.Model.TextElement
    {
        X = 40, Y = 40, Text = "##CODIGO_BARRAS##", FontHeightDots = 30,
    };
    var typo = new LabelForge.Core.Model.TextElement
    {
        X = 40, Y = 100, Text = "##CODIGO_BARAS##", FontHeightDots = 30,
    };
    d.Document.Elements.Add(good);
    d.Document.Elements.Add(typo);
    d.NotifyDocumentEdited();
    Pump(900);
    Console.WriteLine($"unknown marker: '{d.UnknownFieldWarning}' (expect the typo and a suggestion)");
    d.Selection.Set(typo);
    Pump(400);
    Capture("designer-field-catalog.png");

    // A script imported beside the field list adds its calls without wiping the fields,
    // and completion offers them ready to paste.
    d.NewCatalogName = "Etiqueta externa (caixaria)";
    d.ImportFieldCatalog(
        """
        public class Abate
        {
            public string maturidade(string COD_MATURIDADE)
            {
                return "M";
            }
        }
        """,
        "Abate");
    Pump(400);
    Console.WriteLine(
        $"script import: '{d.SelectedFieldCatalog}' "
        + "(expected 3 fields kept, 1 function added)");
    Console.WriteLine(
        $"call offered: {d.FieldSuggestions.Any(s => s.InsertText == "##@Abate.maturidade(COD_MATURIDADE)##")} (expected True)");
    d.CatalogFilterText = "matur";
    Console.WriteLine(
        $"palette filter: {d.FilteredCatalogItems.Count} item(s), first='{d.FilteredCatalogItems.FirstOrDefault()?.InsertText}' (expected 1, ##@Abate.maturidade(COD_MATURIDADE)##)");
    d.CatalogFilterText = string.Empty;

    // A call is a directive rather than a variable, so it is never checked against the
    // field list; nor is a directive the catalog could not possibly list.
    typo.Text = "##@Abate.maturidade(COD_MATURIDADE)## ##@SET_PRINTER(2)##";
    d.NotifyDocumentEdited();
    Pump(900);
    Console.WriteLine($"calls and directives: '{d.UnknownFieldWarning}' (expect empty)");

    // An indexed list field is addressed with [n].Member and must not be flagged.
    typo.Text = "##TABELA_NUTRICIONAL[2].QUANTIDADE##";
    d.NotifyDocumentEdited();
    Pump(900);
    Console.WriteLine($"indexed list field: '{d.UnknownFieldWarning}' (expect empty)");

    // Unbinding the catalog turns the check off; the ZPL never had anything to do with it.
    string zplWithCatalog = d.GeneratedZpl;
    d.SelectedFieldCatalog = null;
    Pump(900);
    Console.WriteLine(
        $"no catalog: '{d.UnknownFieldWarning}' (expect empty), "
        + $"ZPL unchanged={d.GeneratedZpl == zplWithCatalog} (expected True)");

    // GS1-128: the payload is shown broken into its identifiers, and a variable-length
    // field with nothing after it to end it is named, because that does not fail to scan,
    // it scans as one value with the wrong contents.
    d.NewDocumentCommand.Execute(null);
    d.WidthMm = 150m;
    Pump(200);
    var gs1 = new LabelForge.Core.Model.BarcodeElement
    {
        X = 40, Y = 60, Data = ">;>801078912345678953102001234",
        HeightDots = 80, ModuleWidthDots = 2, PrintInterpretationLine = false,
    };
    d.Document.Elements.Add(gs1);
    d.Selection.Set(gs1);
    d.NotifyDocumentEdited();
    Pump(900);
    var gs1Panel = (BarcodePropertiesViewModel)d.SelectionProperties!;
    Console.WriteLine(
        $"gs1 breakdown: '{gs1Panel.Gs1Breakdown}' (expected (01) and (3102) named)");
    Console.WriteLine(
        $"gs1 width honours subset C: {new LabelForge.Core.Model.ElementBoundsCalculator().GetBounds(gs1).Width} dots "
        + "(expected 378, not the 708 a character count would give)");
    Capture("designer-gs1.png");

    gs1Panel.Data = ">;>810LOTE42>:01078912345678953102001234";
    Pump(900);
    Console.WriteLine($"gs1 problem: '{gs1Panel.Gs1Warning}' (expect a separator warning)");

    gs1Panel.Data = "PLAIN12345";
    Pump(900);
    Console.WriteLine(
        $"not gs1: shown={gs1Panel.IsGs1} (expected False), warning='{d.ValidationWarning}' (expect empty)");
    d.Selection.Clear();
    Pump(200);

    // Check digits, through the panel rather than through the math, because the panel is
    // where the offer has to appear and disappear as the data is typed. An EAN-13 carries
    // twelve digits of a thirteen-digit number, so the number that scans is one nobody can
    // read off the screen unless it is worked out and stated.
    d.NewDocumentCommand.Execute(null);
    Pump(200);
    var ean = new LabelForge.Core.Model.BarcodeElement
    {
        X = 40, Y = 60, Symbology = LabelForge.Core.Model.BarcodeSymbology.Ean13,
        Data = "590123412345", HeightDots = 80, ModuleWidthDots = 2,
    };
    d.Document.Elements.Add(ean);
    d.Selection.Set(ean);
    d.NotifyDocumentEdited();
    Pump(900);
    var checkPanel = (BarcodePropertiesViewModel)d.SelectionProperties!;
    Console.WriteLine(
        $"ean check digit: '{checkPanel.CheckDigitInfo}' (expect it scans as 5901234123457), "
        + $"offered={checkPanel.CanAddCheckDigit} (expected True)");

    checkPanel.AppendCheckDigitCommand.Execute(null);
    Pump(900);
    Console.WriteLine(
        $"appended: data={checkPanel.Data} (expected 5901234123457), "
        + $"reaches the ZPL={d.GeneratedZpl.Contains("^FD5901234123457", StringComparison.Ordinal)} (expected True), "
        + $"offered again={checkPanel.CanAddCheckDigit} (expected False)");

    // ^B2 is the one symbology whose check digit is a choice, and the count has to be even
    // or the printer silently pads it. The offline renderer refuses instead, so the
    // preview goes blank and the warning is the only thing that explains why.
    checkPanel.Symbology = LabelForge.Core.Model.BarcodeSymbology.Interleaved2of5;
    checkPanel.Data = "1234567890123";
    Pump(900);
    Console.WriteLine(
        $"itf odd count: '{checkPanel.Warning}' (expect a leading zero and a blank preview), "
        + $"ratio shown={checkPanel.UsesRatio} (expected True)");

    checkPanel.AppendCheckDigitCommand.Execute(null);
    Pump(900);
    Console.WriteLine(
        $"itf-14: data={checkPanel.Data} (expected 12345678901231), "
        + $"warning='{checkPanel.Warning}' (expect empty), "
        + $"^B2 emitted={d.GeneratedZpl.Contains("^B2", StringComparison.Ordinal)} (expected True)");
    Capture("designer-checkdigit.png");
    d.Selection.Clear();
    Pump(200);

    // A file with several labels stays reachable after the import. Real ones routinely
    // hold more than one: this corpus file holds four, and one of them holds twenty-seven.
    d.NewDocumentCommand.Execute(null);
    Pump(200);
    d.ImportZplDocument(
        LabelForge.Core.Io.ZplTextFile.Read(File.ReadAllBytes(graphicSource)).Text,
        Path.GetFileName(graphicSource));
    Pump(900);
    Check("imported file offers its labels", d.ImportedBlocks.Count, 4);
    Check("imported file shows the block picker", d.HasImportedBlocks, true);
    Check("imported file starts with content", d.Document.Elements.Count > 0, true);
    Console.WriteLine(
        $"blocks are described: {string.Join(" | ", d.ImportedBlocks)}");
    Capture("designer-imported-blocks.png");

    // Switching opens that one instead, which is the whole point.
    // Any block but the open one. Most of this file's are the bare configuration blocks
    // real files start with, which is exactly why they are labelled "empty": that is the
    // only way to tell which are worth opening before opening one.
    int elementsBefore = d.Document.Elements.Count;
    var other = d.ImportedBlocks.First(b => b != d.SelectedImportedBlock);
    d.SelectedImportedBlock = other;
    Pump(900);
    Console.WriteLine(
        $"switching opens another label: {elementsBefore} -> {d.Document.Elements.Count} elements, "
        + $"now on '{d.SelectedImportedBlock}' (expected the block's own count)");

    d.CloseImportedFileCommand.Execute(null);
    Pump(300);
    Console.WriteLine(
        $"done with the file: strip shown={d.HasImportedBlocks} (expected False)");

    // Design grid: drawn and snapped to from one source, and a canvas-only change, which
    // is the case the render cache could have stopped repainting.
    d.NewDocumentCommand.Execute(null);
    Pump(200);
    var snapped = new LabelForge.Core.Model.BoxElement
    {
        X = 137, Y = 91, WidthDots = 120, HeightDots = 80, ThicknessDots = 3,
    };
    d.Document.Elements.Add(snapped);
    d.NotifyDocumentEdited();
    Pump(900);
    int revisionBeforeGrid = d.CanvasRevision;
    d.GridPitchMm = 5;
    Pump(900);
    bool repainted = d.CanvasRevision > revisionBeforeGrid;
    Console.WriteLine(FormattableString.Invariant(
        $"grid on: pitch {d.Document.GridPitchMm} mm, canvas told to repaint={repainted} (expected 5, True)"));
    Console.WriteLine(
        $"grid stays out of the ZPL: {!d.GeneratedZpl.Contains("grid", StringComparison.OrdinalIgnoreCase)} "
        + "(expected True)");
    Capture("designer-grid.png");

    // Dragging near a grid line lands on it. 5 mm at 8 dpmm is every 40 dots, and the
    // grid snaps by proximity like the guides do rather than forcing every position onto
    // it, so the drag has to end within the threshold for there to be anything to see.
    snapped.X = 200;
    snapped.Y = 120;
    d.Selection.Set(snapped);
    d.NotifyDocumentEdited();
    Pump(700);
    // Far enough to be a drag and not a click, and far enough that the element ends
    // somewhere it did not start: +45 dots puts it at 245,165, five short of the lines at
    // 240 and 160, which is inside the snap threshold. The old version moved 5 dots and
    // snapped straight back to where it began, so it read as a pass whether the drag had
    // done anything or not.
    var gridFrom = canvas.TranslatePoint(canvas.DotsToView(240, 150), window)!.Value;
    var gridTo = canvas.TranslatePoint(canvas.DotsToView(285, 195), window)!.Value;
    window.MouseDown(gridFrom, MouseButton.Left);
    window.MouseMove(gridTo);
    window.MouseUp(gridTo, MouseButton.Left);
    Pump(700);
    Check(
        "drag near a line lands on it", $"{snapped.X},{snapped.Y}", "240,160",
        "multiples of 40, and moved from 200,120");

    // And a drag that ends well away from any line is left where it was put, because the
    // grid is a hint and not a cage.
    // Chosen so no edge AND no centre of the 120 by 80 box lands within the snap
    // threshold of a line. The centre is the one that catches you out: at 263,183 the box
    // is 17 dots off every line by its edges and 3 dots off one by its middle, so it
    // snapped anyway and the check would have been describing the wrong thing.
    var freeFrom = canvas.TranslatePoint(canvas.DotsToView(280, 200), window)!.Value;
    var freeTo = canvas.TranslatePoint(canvas.DotsToView(290, 220), window)!.Value;
    window.MouseDown(freeFrom, MouseButton.Left);
    window.MouseMove(freeTo);
    window.MouseUp(freeTo, MouseButton.Left);
    Pump(700);
    Check(
        "drag between lines stays put", $"{snapped.X},{snapped.Y}", "250,180",
        "moved, and not forced onto the grid");

    // A press is a click until the pointer travels. Below the threshold it must move
    // nothing and record nothing: an unsteady click at a low zoom used to nudge an element
    // by a few dots and bury the real edit under an undo step for the accident.
    var pressTarget = d.Document.Elements[0];
    pressTarget.X = 200;
    pressTarget.Y = 120;
    d.Selection.Set(pressTarget);
    d.NotifyDocumentEdited();
    Pump(700);

    var tinyFrom = canvas.TranslatePoint(canvas.DotsToView(240, 150), window)!.Value;
    var tinyTo = new Avalonia.Point(tinyFrom.X + 2, tinyFrom.Y + 2);
    window.MouseDown(tinyFrom, MouseButton.Left);
    window.MouseMove(tinyTo);
    window.MouseUp(tinyTo, MouseButton.Left);
    Pump(700);
    Check(
        "a 2 px press moves nothing",
        $"{d.Document.Elements[0].X},{d.Document.Elements[0].Y}", "200,120");

    // Undo has to land on the edit before the press, which is only true if the press
    // recorded nothing of its own.
    d.UndoCommand.Execute(null);
    Pump(700);
    Check(
        "and records no undo step",
        $"{d.Document.Elements[0].X},{d.Document.Elements[0].Y}", "250,180",
        "where it sat before the move that IS a step");
    d.RedoCommand.Execute(null);
    Pump(700);

    // Ctrl decides the selection on the RELEASE now, because the same key means duplicate
    // once a drag begins. Pressing it on something already selected and letting go without
    // moving takes that element out; crossing the threshold instead leaves the selection
    // alone, because the press was a grab.
    var second = new LabelForge.Core.Model.BoxElement
    {
        X = 480, Y = 120, WidthDots = 120, HeightDots = 80, ThicknessDots = 3,
    };
    d.Document.Elements.Add(second);
    d.NotifyDocumentEdited();
    Pump(700);

    void SelectBoth()
    {
        d.Selection.SetMany(d.Document.Elements);
        Pump(200);
    }

    var ctrlOn = canvas.TranslatePoint(canvas.DotsToView(520, 150), window)!.Value;
    SelectBoth();
    window.MouseDown(ctrlOn, MouseButton.Left, RawInputModifiers.Control);
    window.MouseUp(ctrlOn, MouseButton.Left, RawInputModifiers.Control);
    Pump(400);
    Console.WriteLine(
        $"ctrl click in place removes it: {d.Selection.Count} selected (expected 1)");

    // Crossing the threshold means the press was a grab, so the toggle never happens. What
    // the grab then does is H11's business (it duplicates), and is checked below; all this
    // asks is that nothing left the selection.
    SelectBoth();
    window.MouseDown(ctrlOn, MouseButton.Left, RawInputModifiers.Control);
    window.MouseMove(new Avalonia.Point(ctrlOn.X + 30, ctrlOn.Y), RawInputModifiers.Control);
    window.MouseUp(new Avalonia.Point(ctrlOn.X + 30, ctrlOn.Y), MouseButton.Left, RawInputModifiers.Control);
    Pump(700);
    Console.WriteLine(
        $"ctrl drag does not toggle: {d.Selection.Count} selected (expected 2)");

    d.UndoCommand.Execute(null);
    Pump(700);

    // Shift locks a move to whichever axis the pointer commits to. Dragged 60 px right
    // and 12 down, the vertical part is dropped.
    var locked = d.Document.Elements[^1];
    d.Selection.Set(locked);
    d.NotifyDocumentEdited();
    Pump(700);
    int lockStartX = locked.X;
    int lockStartY = locked.Y;
    var lockFrom = canvas.TranslatePoint(canvas.DotsToView(locked.X + 40, locked.Y + 30), window)!.Value;
    window.MouseDown(lockFrom, MouseButton.Left);
    window.MouseMove(new Avalonia.Point(lockFrom.X + 60, lockFrom.Y + 12), RawInputModifiers.Shift);
    window.MouseUp(new Avalonia.Point(lockFrom.X + 60, lockFrom.Y + 12), MouseButton.Left, RawInputModifiers.Shift);
    Pump(700);
    Console.WriteLine(
        $"shift drag locks to one axis: moved x by {locked.X - lockStartX}, "
        + $"y by {locked.Y - lockStartY} (expected a change in x and 0 in y)");

    // Ctrl held across the threshold copies instead of moving: the count goes up, the
    // original stays where it was, and the copies are what is selected.
    int beforeDuplicate = d.Document.Elements.Count;
    var original = locked;
    int originalX = original.X;
    var dupFrom = canvas.TranslatePoint(canvas.DotsToView(original.X + 40, original.Y + 30), window)!.Value;
    d.Selection.Set(original);
    Pump(200);
    window.MouseDown(dupFrom, MouseButton.Left, RawInputModifiers.Control);
    window.MouseMove(new Avalonia.Point(dupFrom.X + 40, dupFrom.Y), RawInputModifiers.Control);
    window.MouseUp(new Avalonia.Point(dupFrom.X + 40, dupFrom.Y), MouseButton.Left, RawInputModifiers.Control);
    Pump(700);
    Console.WriteLine(
        $"ctrl drag duplicates: {beforeDuplicate} -> {d.Document.Elements.Count} elements "
        + $"(expected {beforeDuplicate + 1}), original left at {original.X} (expected {originalX}), "
        + $"the copy is selected: {d.Selection.Count == 1 && !d.Selection.Contains(original)} (expected True)");

    // And one undo step covers the copy and the move together.
    d.UndoCommand.Execute(null);
    Pump(700);
    Console.WriteLine(
        $"one undo takes the copy back out: {d.Document.Elements.Count} elements "
        + $"(expected {beforeDuplicate})");

    // Ctrl-drag on a LOCKED element. A copy of something that cannot be dragged would sit
    // in the document with nothing moving it, so nothing is copied at all.
    var immovable = new LabelForge.Core.Model.BoxElement
    {
        X = 700, Y = 60, WidthDots = 120, HeightDots = 80, ThicknessDots = 3,
        ZOrder = 200, IsLocked = true,
    };
    d.Document.Elements.Add(immovable);
    d.Selection.Clear();
    d.NotifyDocumentEdited();
    Pump(700);

    int beforeLockedDrag = d.Document.Elements.Count;
    var lockedFrom = canvas.TranslatePoint(canvas.DotsToView(760, 100), window)!.Value;
    window.MouseDown(lockedFrom, MouseButton.Left, RawInputModifiers.Control);
    window.MouseMove(new Avalonia.Point(lockedFrom.X + 40, lockedFrom.Y), RawInputModifiers.Control);
    window.MouseUp(
        new Avalonia.Point(lockedFrom.X + 40, lockedFrom.Y), MouseButton.Left, RawInputModifiers.Control);
    Pump(700);
    Console.WriteLine(
        $"ctrl drag on a locked element copies nothing: {d.Document.Elements.Count} elements "
        + $"(expected {beforeLockedDrag}), still at {immovable.X} (expected 700)");
    d.Document.Elements.Remove(immovable);
    d.NotifyDocumentEdited();
    Pump(700);

    // Alt-click walks down the stack instead of picking the top one again. Two boxes are
    // parked on the same spot so there is a stack to walk.
    var lower = new LabelForge.Core.Model.BoxElement
    {
        X = 600, Y = 300, WidthDots = 140, HeightDots = 100, ThicknessDots = 3, ZOrder = 90,
    };
    var upper = new LabelForge.Core.Model.BoxElement
    {
        X = 600, Y = 300, WidthDots = 140, HeightDots = 100, ThicknessDots = 3, ZOrder = 91,
    };
    d.Document.Elements.Add(lower);
    d.Document.Elements.Add(upper);
    d.NotifyDocumentEdited();
    Pump(700);

    var stacked = canvas.TranslatePoint(canvas.DotsToView(660, 340), window)!.Value;
    window.MouseDown(stacked, MouseButton.Left);
    window.MouseUp(stacked, MouseButton.Left);
    Pump(300);
    bool topFirst = ReferenceEquals(d.Selection.Primary, upper);
    window.MouseDown(stacked, MouseButton.Left, RawInputModifiers.Alt);
    window.MouseUp(stacked, MouseButton.Left, RawInputModifiers.Alt);
    Pump(300);
    bool thenBelow = ReferenceEquals(d.Selection.Primary, lower);
    window.MouseDown(stacked, MouseButton.Left, RawInputModifiers.Alt);
    window.MouseUp(stacked, MouseButton.Left, RawInputModifiers.Alt);
    Pump(300);
    Console.WriteLine(
        $"alt click selects through: top first={topFirst}, then the one under it={thenBelow}, "
        + $"then wraps={ReferenceEquals(d.Selection.Primary, upper)} (expected True, True, True)");

    // Escape mid-drag puts the element back where the gesture started and records
    // nothing, so undo still lands on the edit before it rather than on the cancelled
    // gesture. The pointer is never released here: cancelling has to end the gesture on
    // its own, or the release afterwards would commit it.
    d.Selection.Set(upper);
    upper.X = 600;
    upper.Y = 300;
    d.NotifyDocumentEdited();
    Pump(700);

    var escFrom = canvas.TranslatePoint(canvas.DotsToView(660, 340), window)!.Value;
    window.MouseDown(escFrom, MouseButton.Left);
    window.MouseMove(new Avalonia.Point(escFrom.X + 50, escFrom.Y + 40));
    Pump(300);
    bool movedFirst = upper.X != 600 || upper.Y != 300;
    window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
    Pump(700);
    Console.WriteLine(
        $"escape cancels a drag: moved to {movedFirst}, back at {upper.X},{upper.Y} "
        + "(expected True, 600,300)");

    window.MouseUp(new Avalonia.Point(escFrom.X + 50, escFrom.Y + 40), MouseButton.Left);
    Pump(700);
    Console.WriteLine(
        $"and the release does not commit it: {upper.X},{upper.Y} (expected 600,300)");

    // Escape on a duplicating drag has to take the copies back out as well.
    int beforeEscapeDuplicate = d.Document.Elements.Count;
    d.Selection.Set(d.Document.Elements[^1]);
    Pump(200);
    window.MouseDown(escFrom, MouseButton.Left, RawInputModifiers.Control);
    window.MouseMove(new Avalonia.Point(escFrom.X + 50, escFrom.Y), RawInputModifiers.Control);
    Pump(300);
    int duringDuplicate = d.Document.Elements.Count;
    window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
    Pump(700);
    window.MouseUp(new Avalonia.Point(escFrom.X + 50, escFrom.Y), MouseButton.Left, RawInputModifiers.Control);
    Pump(700);
    Console.WriteLine(
        $"escape takes a duplicate back out: {beforeEscapeDuplicate} -> {duringDuplicate} "
        + $"-> {d.Document.Elements.Count} (expected up by one, then back down)");

    // Dragging to the edge scrolls the view and keeps the element following. Both have to
    // move: the view alone means the element was left behind, and the element alone means
    // it stopped at the edge of what was on screen.
    d.Selection.Set(upper);
    upper.X = 600;
    upper.Y = 300;
    d.NotifyDocumentEdited();
    Pump(700);

    double originBeforePan = canvas.DotsToView(0, 0).X;
    // Where the viewport ended before the pan, in dots. That is what the element has to
    // get past for the drag to have reached somewhere the view was not already showing.
    double dotsPerPixel = 100.0 / (canvas.DotsToView(100, 0).X - originBeforePan);
    double edgeDotsBefore = (canvas.Bounds.Width - originBeforePan) * dotsPerPixel;
    var panFrom = canvas.TranslatePoint(canvas.DotsToView(660, 340), window)!.Value;
    // The edge is the CANVAS's edge, and the harness clicks in window coordinates, so it
    // has to be translated like every other point here.
    var panTo = canvas.TranslatePoint(
        new Avalonia.Point(canvas.Bounds.Width - 1, canvas.DotsToView(660, 340).Y), window)!.Value;
    window.MouseDown(panFrom, MouseButton.Left);
    window.MouseMove(panTo);
    Pump(500);
    int xAfterPan = upper.X;
    window.MouseUp(panTo, MouseButton.Left);
    Pump(700);
    // Printed as verdicts rather than distances, and the distances only when one fails.
    // How far the view gets depends on how many timer ticks the pump delivered, which
    // differs from run to run: a line that changes every time is a line nobody reads.
    double originAfterPan = canvas.DotsToView(0, 0).X;
    bool panned = originAfterPan < originBeforePan - 1;
    CheckVerdict(
        "drag at the edge pans the view", panned, "True", panned,
        $"label origin on screen {originBeforePan:0} -> {originAfterPan:0}");
    // What the hand is holding, which started 60 dots into the box and stays there for the
    // whole drag: where THAT ends up is how far the drag reached. It is the quantity to
    // check rather than the box's left edge, because the pointer never leaves the canvas,
    // so a held point past the old edge is only possible if the view moved under it. The
    // left edge would need a longer pan than the harness can drive, since the timer that
    // continues the scroll gets a handful of ticks out of the pump instead of thirty.
    int heldDot = xAfterPan + 60;
    bool reached = heldDot > edgeDotsBefore;
    CheckVerdict(
        $"and the element keeps following: the held point is past the {edgeDotsBefore:0} dots the "
        + "viewport ended at",
        reached, "True", reached, $"held {heldDot}, element x {xAfterPan}");

    // And it stops: nothing keeps scrolling once the button is up.
    double originAtRest = canvas.DotsToView(0, 0).X;
    Pump(500);
    Console.WriteLine(
        $"the pan stops on release: {Math.Abs(canvas.DotsToView(0, 0).X - originAtRest) < 0.5} (expected True)");

    // With no gesture running, Escape clears the selection the way it does everywhere.
    d.Selection.Set(upper);
    Pump(200);
    window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
    Pump(300);
    Console.WriteLine(
        $"escape with nothing running clears the selection: {d.Selection.Count} (expected 0)");

    d.Document.Elements.Remove(lower);
    d.Document.Elements.Remove(upper);
    d.Document.Elements.Remove(second);
    d.NotifyDocumentEdited();
    d.GridPitchMm = 0;
    d.Selection.Clear();
    Pump(400);

    // The readout: where the pointer is, and how big the selection is. The view is put
    // back first, because the auto-pan drag above left it scrolled.
    canvas.ResetView();
    Pump(300);
    var readoutBox = new LabelForge.Core.Model.BoxElement
    {
        X = 200, Y = 100, WidthDots = 300, HeightDots = 150, ThicknessDots = 3,
    };
    d.Document.Elements.Add(readoutBox);
    d.NotifyDocumentEdited();
    Pump(700);

    window.MouseMove(canvas.TranslatePoint(canvas.DotsToView(160, 80), window)!.Value);
    Pump(300);
    string readout = d.CanvasReadout;
    Check("readout follows the pointer in cm", readout, "2, 1 cm");

    d.Selection.Set(readoutBox);
    Pump(300);
    string withSelection = d.CanvasReadout;
    Check("selection readout uses drawn cm bounds", withSelection,
        "2, 1 cm   selection 2.5, 1.25  3.75 x 1.875 cm");

    // The hover outline goes on the element under the pointer while it is NOT selected,
    // which is the state the screenshot has to show. Text rather than the box above: a
    // box's own border sits exactly where its hover outline goes, so the picture would
    // prove nothing.
    var hoverText = new LabelForge.Core.Model.TextElement
    {
        X = 220, Y = 320, Text = "hover me", FontHeightDots = 50,
    };
    d.Document.Elements.Add(hoverText);
    d.Selection.Clear();
    d.NotifyDocumentEdited();
    Pump(700);
    window.MouseMove(canvas.TranslatePoint(canvas.DotsToView(280, 345), window)!.Value);
    Pump(400);
    Capture("designer-hover.png");
    d.Document.Elements.Remove(hoverText);

    // Over a ruler there is no position to report and nothing is selected, so the readout
    // has nothing to say.
    window.MouseMove(canvas.TranslatePoint(new Avalonia.Point(4, 4), window)!.Value);
    Pump(300);
    Console.WriteLine(
        $"readout clears off the label: '{d.CanvasReadout}' (expected empty)");

    d.Document.Elements.Remove(readoutBox);
    d.NotifyDocumentEdited();
    Pump(400);

    // Selection by keyboard. Three elements with stated z-orders, so front to back is a
    // fact rather than whatever order they went into the list.
    d.Document.Elements.Clear();
    var tabBack = new LabelForge.Core.Model.BoxElement
    {
        X = 40, Y = 40, WidthDots = 120, HeightDots = 80, ThicknessDots = 3, ZOrder = 1,
    };
    var tabMiddle = new LabelForge.Core.Model.BoxElement
    {
        X = 200, Y = 40, WidthDots = 120, HeightDots = 80, ThicknessDots = 3, ZOrder = 2,
    };
    var tabFront = new LabelForge.Core.Model.TextElement
    {
        X = 360, Y = 40, Text = "front", FontHeightDots = 40, ZOrder = 3,
    };
    d.Document.Elements.Add(tabBack);
    d.Document.Elements.Add(tabMiddle);
    d.Document.Elements.Add(tabFront);
    d.Selection.Clear();
    d.NotifyDocumentEdited();
    Pump(700);

    window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
    Pump(300);
    Console.WriteLine($"ctrl+a selects all: {d.Selection.Count} (expected 3)");

    // Tab walks down the z-order from the front and wraps; Shift+Tab comes back up. The
    // canvas has to hold focus for it, which a click gives it.
    d.Selection.Clear();
    canvas.Focus();
    Pump(200);
    window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "	");
    Pump(200);
    string tabFirst = d.Selection.Primary is { } a ? a.ZOrder.ToString() : "none";
    window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "	");
    Pump(200);
    string tabSecond = d.Selection.Primary is { } b ? b.ZOrder.ToString() : "none";
    window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "	");
    Pump(200);
    string tabThird = d.Selection.Primary is { } c ? c.ZOrder.ToString() : "none";
    window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "	");
    Pump(200);
    string tabWrapped = d.Selection.Primary is { } e2 ? e2.ZOrder.ToString() : "none";
    Console.WriteLine(
        $"tab walks the z-order: {tabFirst} {tabSecond} {tabThird} then wraps to {tabWrapped} (expected 3 2 1 then 3)");

    window.KeyPress(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, "	");
    Pump(200);
    Console.WriteLine(
        $"shift+tab goes back up: {(d.Selection.Primary is { } f ? f.ZOrder.ToString() : "none")} "
        + "(expected 1, wrapping the other way)");

    // Double-click puts the caret in the field holding that element's content, with the
    // text selected so typing replaces it.
    var editBounds = new LabelForge.Core.Model.ElementBoundsCalculator().GetBounds(tabFront);
    var editPoint = canvas.TranslatePoint(
        canvas.DotsToView(
            editBounds.X + editBounds.Width / 2, editBounds.Y + editBounds.Height / 2),
        window)!.Value;
    window.MouseDown(editPoint, MouseButton.Left);
    window.MouseUp(editPoint, MouseButton.Left);
    Pump(120);
    window.MouseDown(editPoint, MouseButton.Left);
    window.MouseUp(editPoint, MouseButton.Left);
    Pump(600);
    var editFocused = Avalonia.Controls.TopLevel.GetTopLevel(canvas)?.FocusManager?.GetFocusedElement();
    string editSelected = editFocused is Avalonia.Controls.TextBox tb ? tb.SelectedText : "not a text box";
    Console.WriteLine(
        $"double-click edits the content: selected '{editSelected}' (expected 'front'), "
        + $"selection is the text: {d.Selection.Primary == tabFront}");

    // One step through the stacking order. The z-orders in the document have to be the same
    // SET afterwards, only dealt out differently: the command swaps with the neighbour it
    // passes rather than assigning fresh numbers.
    string zBefore = string.Join(
        ",", d.Document.Elements.Select(el => el.ZOrder).OrderBy(z => z));
    d.Selection.Set(tabBack);
    canvas.Focus();
    Pump(300);
    window.KeyPress(
        Key.Up, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.ArrowUp, null);
    Pump(700);
    string zAfter = string.Join(
        ",", d.Document.Elements.Select(el => el.ZOrder).OrderBy(z => z));
    Console.WriteLine(
        $"ctrl+shift+up brings it forward: back is now {tabBack.ZOrder} (expected 2), "
        + $"middle {tabMiddle.ZOrder} (expected 1), z-orders still {zAfter} (expected {zBefore})");

    // And the brackets, pressed the way a real keyboard sends them. This check used to hand
    // the handler a "[" as the key symbol, which is a character Windows does not send, so the
    // character match never fired and the keys did nothing in the running app while this line
    // read as a pass.
    //
    // What a real press does send was measured by injecting one through the OS into a real
    // Avalonia window (the probe is not in the repo; its numbers are in PLAN-NOTES.md 20).
    // On ABNT2 with Ctrl held, "[" arrives as Key.Oem6 carrying U+001B with PhysicalKey
    // BracketRight, and "]" as Key.Oem5 carrying NO SYMBOL AT ALL with PhysicalKey Backslash.
    // Those are the four values below, rather than anything invented here.
    //
    // The keys themselves are whatever the layout in force says carries a bracket, the same
    // question DesignerView asks, so nothing here is written down: the answer is Oem6 and
    // Oem5 on this machine and OemOpenBrackets and Oem6 on a US one, and the check holds
    // either way.
    Key openBracketKey = LabelForge.App.Services.KeyboardLayout.KeyThatTypes('[') ?? Key.None;
    Key closeBracketKey = LabelForge.App.Services.KeyboardLayout.KeyThatTypes(']') ?? Key.None;
    CheckVerdict(
        "the layout carries the brackets",
        $"[ on {openBracketKey}, ] on {closeBracketKey}", "two keys, neither of them None",
        openBracketKey != Key.None && closeBracketKey != Key.None);

    window.KeyPress(
        openBracketKey, RawInputModifiers.Control, PhysicalKey.BracketRight, ControlChar(0x1B));
    Pump(700);
    Check(
        "ctrl+[ sends it back down, back and middle",
        $"{tabBack.ZOrder},{tabMiddle.ZOrder}", "1,2", "where they were before the step up");

    // Nothing to pass: the front element stays where it is and records no undo step.
    d.Selection.Set(tabFront);
    Pump(200);
    int undosBefore = d.Document.Elements.Count;
    window.KeyPress(closeBracketKey, RawInputModifiers.Control, PhysicalKey.Backslash, null);
    Pump(700);
    Console.WriteLine(
        $"and stops at the front: {tabFront.ZOrder} (expected 3), "
        + $"z-orders {string.Join(",", d.Document.Elements.Select(el => el.ZOrder).OrderBy(z => z))} "
        + $"(expected {zBefore})");

    // Cut is a copy and a delete, and it has to be ONE undo step: the copy records nothing,
    // because a clipboard is not part of the document.
    d.Selection.Set(tabMiddle);
    Pump(200);
    int beforeCut = d.Document.Elements.Count;
    window.KeyPress(Key.X, RawInputModifiers.Control, PhysicalKey.X, "x");
    Pump(700);
    int afterCut = d.Document.Elements.Count;
    d.UndoCommand.Execute(null);
    Pump(700);
    Console.WriteLine(
        $"ctrl+x cuts: {beforeCut} -> {afterCut} elements (expected {beforeCut - 1}), "
        + $"one undo brings it back: {d.Document.Elements.Count} (expected {beforeCut})");

    // Paste in place puts the copy exactly where the original was; the plain paste walks it
    // along instead. Cutting again first, so the clipboard holds a known position.
    var placed = d.Document.Elements.First(el => el is LabelForge.Core.Model.BoxElement b && b.X == 200);
    int placedX = placed.X;
    int placedY = placed.Y;
    d.Selection.Set(placed);
    Pump(200);
    window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
    Pump(300);
    window.KeyPress(
        Key.V, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.V, "v");
    Pump(700);
    var inPlace = d.Selection.Primary!;
    Console.WriteLine(
        $"ctrl+shift+v pastes in place: {inPlace.X},{inPlace.Y} (expected {placedX},{placedY}), "
        + $"and it is a copy: {!ReferenceEquals(inPlace, placed)} (expected True)");

    window.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, "v");
    Pump(700);
    var cascaded = d.Selection.Primary!;
    Console.WriteLine(
        $"and plain ctrl+v still walks it along: {cascaded.X},{cascaded.Y} "
        + $"(expected past {placedX},{placedY})");

    d.Selection.Clear();
    Pump(200);

    // Handles that tell the truth. A box carries no orientation in its ZPL, so the rotation
    // handle is not drawn for one and must not be grabbable either: pressing where it would
    // be has to start a MARQUEE, which is what that empty spot means without it.
    var turnable = d.Document.Elements.OfType<LabelForge.Core.Model.TextElement>().First();
    var unturnable = d.Document.Elements.OfType<LabelForge.Core.Model.BoxElement>().First();
    d.Selection.Set(unturnable);
    Pump(400);
    var boxRect = new LabelForge.Core.Model.ElementBoundsCalculator().GetBounds(unturnable);
    var boxTop = canvas.DotsToView(boxRect.X + boxRect.Width / 2, boxRect.Y);
    var rotGrab = canvas.TranslatePoint(new Avalonia.Point(boxTop.X, boxTop.Y - 26), window)!.Value;
    var boxOrientationBefore = unturnable.Orientation;
    window.MouseDown(rotGrab, MouseButton.Left);
    window.MouseMove(new Avalonia.Point(rotGrab.X + 60, rotGrab.Y + 60));
    window.MouseUp(new Avalonia.Point(rotGrab.X + 60, rotGrab.Y + 60), MouseButton.Left);
    Pump(700);
    Console.WriteLine(
        $"no rotation handle on a box: orientation {unturnable.Orientation} "
        + $"(expected {boxOrientationBefore}, unchanged)");

    // The same grab on a field that DOES turn, so the line above is a difference between the
    // two elements rather than a drag the harness aimed wrong.
    d.Selection.Set(turnable);
    Pump(400);
    var textRect = new LabelForge.Core.Model.ElementBoundsCalculator().GetBounds(turnable);
    var textTop = canvas.DotsToView(textRect.X + textRect.Width / 2, textRect.Y);
    var textRotGrab = canvas.TranslatePoint(new Avalonia.Point(textTop.X, textTop.Y - 26), window)!.Value;
    window.MouseDown(textRotGrab, MouseButton.Left);
    window.MouseMove(new Avalonia.Point(textRotGrab.X + 80, textRotGrab.Y + 80));
    window.MouseUp(new Avalonia.Point(textRotGrab.X + 80, textRotGrab.Y + 80), MouseButton.Left);
    Pump(700);
    Console.WriteLine(
        $"but the same grab turns a text field: {turnable.Orientation} (expected not Normal)");
    d.UndoCommand.Execute(null);
    Pump(700);

    // Undo rebuilds the document by deserializing a snapshot, so every element reference
    // taken before it now points at a detached copy that no longer belongs to any document.
    // Anything after an undo has to ask the document again.
    turnable = d.Document.Elements.OfType<LabelForge.Core.Model.TextElement>().First();
    unturnable = d.Document.Elements.OfType<LabelForge.Core.Model.BoxElement>().First();
    Console.WriteLine(
        $"and undo puts it back: {turnable.Orientation} (expected Normal)");

    // An element smaller than its own handles does not get them, so a press on its corner
    // is a press on the ELEMENT and moves it instead of resizing it.
    var tiny = new LabelForge.Core.Model.BoxElement
    {
        X = 600, Y = 400, WidthDots = 10, HeightDots = 10, ThicknessDots = 1, ZOrder = 50,
    };
    d.Document.Elements.Add(tiny);
    d.Selection.Set(tiny);
    d.NotifyDocumentEdited();
    Pump(700);
    var tinyCorner = canvas.TranslatePoint(canvas.DotsToView(601, 401), window)!.Value;
    window.MouseDown(tinyCorner, MouseButton.Left);
    window.MouseMove(new Avalonia.Point(tinyCorner.X + 40, tinyCorner.Y + 40));
    window.MouseUp(new Avalonia.Point(tinyCorner.X + 40, tinyCorner.Y + 40), MouseButton.Left);
    Pump(700);
    Console.WriteLine(
        $"a tiny element has no handles to catch: {tiny.WidthDots}x{tiny.HeightDots} dots "
        + $"(expected 10x10, unresized), moved to {tiny.X},{tiny.Y} (expected past 600,400)");
    d.Document.Elements.Remove(tiny);
    d.NotifyDocumentEdited();
    Pump(400);

    // Ctrl+R turns what can be turned and leaves the rest alone, so a mixed selection is
    // not an all-or-nothing choice.
    d.Selection.SetMany([turnable, unturnable]);
    canvas.Focus();
    Pump(300);
    var textBefore = turnable.Orientation;
    window.KeyPress(Key.R, RawInputModifiers.Control, PhysicalKey.R, "r");
    Pump(700);
    var expectedTurn = (LabelForge.Core.Model.Orientation)(((int)textBefore + 1) % 4);
    Console.WriteLine(
        $"ctrl+r turns the text: {textBefore} -> {turnable.Orientation} (expected {expectedTurn}), "
        + $"and leaves the box at {unturnable.Orientation} (expected {boxOrientationBefore})");
    d.UndoCommand.Execute(null);
    Pump(700);

    d.Selection.Clear();
    Pump(200);

    // A line turns, and it turns through the same handle everything else turns through. It
    // used to be a checkbox, which meant the canvas offered no handle for something the
    // printer draws either way round: `^GB` with its sides swapped IS the vertical line, so
    // the quarter turn was always expressible and only the UI said otherwise.
    //
    // The turn is read off IsVertical rather than Orientation, because Orientation is the
    // property the generator never looks at for a line, and writing it was the bug the
    // read/write pair in FieldRotation exists to prevent.
    var turningLine = new LabelForge.Core.Model.LineElement
    {
        X = 200, Y = 500, LengthDots = 300, ThicknessDots = 6, ZOrder = 60,
    };
    d.Document.Elements.Add(turningLine);
    d.Selection.Set(turningLine);
    d.NotifyDocumentEdited();
    Pump(700);

    var lineRect = new LabelForge.Core.Model.ElementBoundsCalculator().GetBounds(turningLine);
    var lineTop = canvas.DotsToView(lineRect.X + lineRect.Width / 2, lineRect.Y);
    var lineRotGrab = canvas.TranslatePoint(new Avalonia.Point(lineTop.X, lineTop.Y - 26), window)!.Value;
    window.MouseDown(lineRotGrab, MouseButton.Left);
    window.MouseMove(new Avalonia.Point(lineRotGrab.X + 90, lineRotGrab.Y + 90));
    window.MouseUp(new Avalonia.Point(lineRotGrab.X + 90, lineRotGrab.Y + 90), MouseButton.Left);
    Pump(700);
    Check("dragging a line's rotation handle stands it up", turningLine.IsVertical, true);
    Check("the line lands inside the rotated outline", $"{turningLine.X},{turningLine.Y}", "347,353");
    var cancelRect = new LabelForge.Core.Model.ElementBoundsCalculator().GetBounds(turningLine);
    var cancelTop = canvas.DotsToView(cancelRect.X + cancelRect.Width / 2, cancelRect.Y);
    var cancelGrab = canvas.TranslatePoint(new Avalonia.Point(cancelTop.X, cancelTop.Y - 26), window)!.Value;
    window.MouseDown(cancelGrab, MouseButton.Left);
    window.MouseMove(new Avalonia.Point(cancelGrab.X + 160, cancelGrab.Y + 180));
    window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
    window.MouseUp(new Avalonia.Point(cancelGrab.X + 160, cancelGrab.Y + 180), MouseButton.Left);
    Pump(700);
    Check("Escape restores the rotated line's position and direction",
        $"{turningLine.X},{turningLine.Y},{turningLine.IsVertical}", "347,353,True");
    Check(
        "and it says so where the generator reads it, not where it does not",
        $"{turningLine.IsVertical},{turningLine.Orientation}", "True,Normal",
        "IsVertical carries the turn; Orientation is untouched because ^GB ignores it");

    // One undo puts it back, which is also how the turn is shown to be ONE step rather than
    // the drag having recorded several. Fetched from the document rather than through the
    // reference above, because an undo deserializes a whole new document; and reported as
    // missing rather than assumed present, or a run where the drag turned nothing would undo
    // the ADD instead and this line would read a stale object as a pass.
    d.UndoCommand.Execute(null);
    Pump(700);
    var afterUndo = d.Document.Elements
        .OfType<LabelForge.Core.Model.LineElement>().FirstOrDefault(l => l.LengthDots == 300);
    Check(
        "and one undo lays it back down",
        afterUndo is null ? "the line is gone, so the undo took the add" : $"{afterUndo.IsVertical}",
        "False");

    RemoveScratch(60);

    // Ctrl + R reaches it too, which is the other half of the checkbox going away. Its own
    // line rather than the one above, so neither check can be read as a pass on the other's
    // leftovers.
    var keyedLine = new LabelForge.Core.Model.LineElement
    {
        X = 200, Y = 500, LengthDots = 260, ThicknessDots = 6, ZOrder = 63,
    };
    d.Document.Elements.Add(keyedLine);
    d.Selection.Set(keyedLine);
    d.NotifyDocumentEdited();
    canvas.Focus();
    Pump(700);
    window.KeyPress(Key.R, RawInputModifiers.Control, PhysicalKey.R, "r");
    Pump(700);
    Check("ctrl+r turns a line as well", keyedLine.IsVertical, true);
    RemoveScratch(63);

    // A diagonal turns by trading its lean AND its sides in one move, or the line would be
    // left crossing a box it no longer fits.
    var turningDiagonal = new LabelForge.Core.Model.DiagonalLineElement
    {
        X = 200, Y = 500, WidthDots = 240, HeightDots = 80, ThicknessDots = 4, ZOrder = 61,
    };
    d.Document.Elements.Add(turningDiagonal);
    d.Selection.Set(turningDiagonal);
    d.NotifyDocumentEdited();
    canvas.Focus();
    Pump(700);
    window.KeyPress(Key.R, RawInputModifiers.Control, PhysicalKey.R, "r");
    Pump(700);
    Check(
        "ctrl+r turns a diagonal, lean and box together",
        $"{turningDiagonal.LeansRight},{turningDiagonal.WidthDots}x{turningDiagonal.HeightDots}",
        "False,80x240", "a quarter turn of / is \\ in a box on its side");

    // And one undo takes all three fields back, not one of them. The diagonal is the turn
    // worth checking this on: it moves three properties where the line moves one, so it is
    // the one that could record two steps or come back half turned.
    d.UndoCommand.Execute(null);
    Pump(700);
    var diagonalAfterUndo = d.Document.Elements
        .OfType<LabelForge.Core.Model.DiagonalLineElement>().FirstOrDefault(el => el.ZOrder == 61);
    Check(
        "and one undo brings the whole turn back",
        diagonalAfterUndo is null
            ? "the diagonal is gone, so the undo took the add"
            : $"{diagonalAfterUndo.LeansRight},{diagonalAfterUndo.WidthDots}x{diagonalAfterUndo.HeightDots}",
        "True,240x80");
    RemoveScratch(61);

    // The checkbox is gone from the panel, checked in the rendered panel rather than on the
    // view model: a binding to a property that no longer exists fails quietly, so a check
    // that only asked the view model would pass with the box still sitting there.
    var checkboxLine = new LabelForge.Core.Model.LineElement
    {
        X = 200, Y = 500, LengthDots = 300, ThicknessDots = 6, ZOrder = 62,
    };
    d.Document.Elements.Add(checkboxLine);
    d.Selection.Set(checkboxLine);
    d.NotifyDocumentEdited();
    Pump(700);
    Check(
        "the line editor has no tick box for its turn", TurnTickBoxes(), "none",
        "Vertical is a rotation now, in the slot every other field's rotation sits in");

    RemoveScratch(62);
    var checkboxDiagonal = new LabelForge.Core.Model.DiagonalLineElement
    {
        X = 200, Y = 500, WidthDots = 200, HeightDots = 90, ThicknessDots = 4, ZOrder = 62,
    };
    d.Document.Elements.Add(checkboxDiagonal);
    d.Selection.Set(checkboxDiagonal);
    d.NotifyDocumentEdited();
    Pump(700);
    Check(
        "and neither does the diagonal editor", TurnTickBoxes(), "none",
        "its lean went the same way, for the same reason");

    RemoveScratch(62);
    d.Selection.Clear();
    Pump(200);

    // And the two questions stay apart. A box is still not turnable, and the bounds
    // calculator still asks the OTHER one, so nothing started swapping sides that does not
    // swap them in the ink.
    Check(
        "what can be turned, and what carries an orientation letter",
        string.Join(
            ",",
            LabelForge.Core.Model.FieldRotation.CanRotate(new LabelForge.Core.Model.LineElement()),
            LabelForge.Core.Model.FieldRotation.Applies(new LabelForge.Core.Model.LineElement()),
            LabelForge.Core.Model.FieldRotation.CanRotate(new LabelForge.Core.Model.BoxElement())),
        "True,False,False",
        "a line turns but says so elsewhere; a box does neither");

    d.Selection.Clear();
    Pump(200);

    // Groups. Three elements, two of them about to become one thing.
    d.Document.Elements.Clear();
    var gLeft = new LabelForge.Core.Model.BoxElement
    {
        X = 60, Y = 60, WidthDots = 120, HeightDots = 80, ThicknessDots = 3, ZOrder = 1,
    };
    var gRight = new LabelForge.Core.Model.TextElement
    {
        X = 240, Y = 100, Text = "in a group", FontHeightDots = 40, ZOrder = 2,
    };
    var gLoose = new LabelForge.Core.Model.BoxElement
    {
        X = 500, Y = 60, WidthDots = 120, HeightDots = 80, ThicknessDots = 3, ZOrder = 3,
    };
    d.Document.Elements.Add(gLeft);
    d.Document.Elements.Add(gRight);
    d.Document.Elements.Add(gLoose);
    d.Selection.SetMany([gLeft, gRight]);
    canvas.Focus();
    d.NotifyDocumentEdited();
    Pump(700);

    window.KeyPress(Key.G, RawInputModifiers.Control, PhysicalKey.G, "g");
    Pump(700);
    Console.WriteLine(
        $"ctrl+g groups: both carry an id: {gLeft.GroupId is not null && gLeft.GroupId == gRight.GroupId} "
        + $"(expected True), the loose one does not: {gLoose.GroupId is null} (expected True)");

    // Clicking one member takes the whole group, which is the point of having one.
    d.Selection.Clear();
    Pump(200);
    var memberPoint = canvas.TranslatePoint(canvas.DotsToView(120, 100), window)!.Value;
    window.MouseDown(memberPoint, MouseButton.Left);
    window.MouseUp(memberPoint, MouseButton.Left);
    Pump(400);
    Console.WriteLine(
        $"clicking a member takes the group: {d.Selection.Count} selected (expected 2)");

    // And it moves as one thing: dragging one member carries the other by the same amount.
    // Grabbed at another point and after a pause, or the press that starts the drag lands
    // inside the double-click window of the click above and opens the group instead, which
    // is what a real editor does too.
    Pump(900);
    int leftBefore = gLeft.X;
    int rightBefore = gRight.X;
    var dragPoint = canvas.TranslatePoint(canvas.DotsToView(100, 125), window)!.Value;
    window.MouseDown(dragPoint, MouseButton.Left);
    window.MouseMove(new Avalonia.Point(dragPoint.X + 60, dragPoint.Y));
    window.MouseUp(new Avalonia.Point(dragPoint.X + 60, dragPoint.Y), MouseButton.Left);
    Pump(700);
    Console.WriteLine(
        $"dragging one member moves both: left by {gLeft.X - leftBefore}, "
        + $"right by {gRight.X - rightBefore} (expected the same non-zero number twice)");

    // A double-click opens the group and takes the one member under the pointer; a second
    // one on that member is what reaches its text (the H15 gesture, one step further in).
    var textPoint = canvas.TranslatePoint(
        canvas.DotsToView(
            new LabelForge.Core.Model.ElementBoundsCalculator().GetBounds(gRight).X + 40,
            new LabelForge.Core.Model.ElementBoundsCalculator().GetBounds(gRight).Y + 20),
        window)!.Value;
    window.MouseDown(textPoint, MouseButton.Left);
    window.MouseUp(textPoint, MouseButton.Left);
    Pump(120);
    window.MouseDown(textPoint, MouseButton.Left);
    window.MouseUp(textPoint, MouseButton.Left);
    Pump(500);
    Console.WriteLine(
        $"double-click opens the group: {d.Selection.Count} selected (expected 1), "
        + $"and it is the member under the pointer: {d.Selection.Primary == gRight} (expected True)");

    window.MouseDown(textPoint, MouseButton.Left);
    window.MouseUp(textPoint, MouseButton.Left);
    Pump(120);
    window.MouseDown(textPoint, MouseButton.Left);
    window.MouseUp(textPoint, MouseButton.Left);
    Pump(600);
    var groupFocus = Avalonia.Controls.TopLevel.GetTopLevel(canvas)?.FocusManager?.GetFocusedElement();
    Console.WriteLine(
        "a second double-click reaches the text: "
        + $"'{(groupFocus is Avalonia.Controls.TextBox gtb ? gtb.SelectedText : "not a text box")}' "
        + "(expected 'in a group')");

    // Escape steps back out and leaves the whole group selected.
    window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
    Pump(300);
    canvas.Focus();
    Pump(200);
    window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
    Pump(400);
    Console.WriteLine(
        $"escape leaves the group: {d.Selection.Count} selected (expected 2)");

    // One locked member holds all of it, because a group that half moves is not a group.
    gLeft.IsLocked = true;
    d.NotifyDocumentEdited();
    Pump(700);
    int heldLeft = gLeft.X;
    int heldRight = gRight.X;
    var heldPoint = canvas.TranslatePoint(canvas.DotsToView(gLeft.X + 60, gLeft.Y + 40), window)!.Value;
    window.MouseDown(heldPoint, MouseButton.Left);
    window.MouseMove(new Avalonia.Point(heldPoint.X + 60, heldPoint.Y));
    window.MouseUp(new Avalonia.Point(heldPoint.X + 60, heldPoint.Y), MouseButton.Left);
    Pump(700);
    Console.WriteLine(
        $"a locked member holds the group: left {gLeft.X} (expected {heldLeft}), "
        + $"right {gRight.X} (expected {heldRight})");
    gLeft.IsLocked = false;
    d.NotifyDocumentEdited();
    Pump(400);

    // A copy of a group is its own group rather than more members of the original.
    d.Selection.SetMany([gLeft, gRight]);
    Pump(200);
    d.DuplicateCommand.Execute(null);
    Pump(700);
    var copies = d.Selection.Items.ToList();
    Console.WriteLine(
        $"a duplicated group is its own: {copies.Count} copies (expected 2), "
        + $"same id as each other: {copies.Count == 2 && copies[0].GroupId == copies[1].GroupId} "
        + $"(expected True), different from the original: {copies[0].GroupId != gLeft.GroupId} "
        + "(expected True)");
    d.UndoCommand.Execute(null);
    Pump(700);

    // The outline lists a group as a header with its members under it.
    Console.WriteLine(
        $"the outline shows the group: {d.Outline.Count} rows for 3 elements (expected 4), "
        + $"header reads '{d.Outline.FirstOrDefault(r => r.IsGroupHeader)?.Display}' "
        + "(expected Group of 2)");

    // Ungroup puts them back to being separate things.
    d.Selection.SetMany(d.Document.Elements.Where(el => el.GroupId is not null).ToList());
    canvas.Focus();
    Pump(300);
    window.KeyPress(
        Key.G, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.G, "g");
    Pump(700);
    Console.WriteLine(
        $"ctrl+shift+g ungroups: {d.Document.Elements.Count(el => el.GroupId is not null)} still grouped "
        + "(expected 0)");

    d.Selection.Clear();
    Pump(200);

    // Aligning to the LABEL rather than to the rest of the selection, and a size that can
    // be copied from one element to the others.
    d.Document.Elements.Clear();
    var aLeft = new LabelForge.Core.Model.BoxElement
    {
        X = 300, Y = 100, WidthDots = 100, HeightDots = 50, ThicknessDots = 3,
    };
    var aRight = new LabelForge.Core.Model.BoxElement
    {
        X = 500, Y = 200, WidthDots = 240, HeightDots = 120, ThicknessDots = 3,
    };
    d.Document.Elements.Add(aLeft);
    d.Document.Elements.Add(aRight);
    d.Selection.SetMany([aLeft, aRight]);
    d.NotifyDocumentEdited();
    Pump(700);

    d.AlignLeftCommand.Execute(null);
    Pump(500);
    Console.WriteLine(
        $"align to selection: {aLeft.X},{aRight.X} (expected both at 300, the leftmost)");

    d.AlignToLabel = true;
    d.AlignLeftCommand.Execute(null);
    Pump(500);
    Console.WriteLine(
        $"align to label: {aLeft.X},{aRight.X} (expected both at 0), "
        + $"and the setting stuck: {File.Exists(settingsPath)} (expected True)");

    d.CenterOnLabelCommand.Execute(null);
    Pump(500);
    Console.WriteLine(
        $"center on label: first at {aLeft.X},{aLeft.Y} on an "
        + $"{d.Document.WidthDots} x {d.Document.HeightDots} dot label (expected both axes centred)");

    // Same size copies from the LAST element picked, which is the one a person controls.
    d.Selection.SetMany([aLeft, aRight]);
    Pump(300);
    d.MatchSizeCommand.Execute(null);
    Pump(500);
    Console.WriteLine(
        $"same size takes the last picked: {aLeft.WidthDots}x{aLeft.HeightDots} "
        + $"(expected {aRight.WidthDots}x{aRight.HeightDots})");

    d.AlignToLabel = false;

    // Geometric sizes use the same centimeter default as positions.
    d.Selection.Set(aLeft);
    Pump(400);
    var sizeEditor = (LabelForge.App.ViewModels.BoxPropertiesViewModel)d.SelectionProperties!;
    Check("shape size defaults to centimeters", sizeEditor.UnitSuffix, "cm");
    sizeEditor.BoxWidth = 2.5m;
    Pump(500);
    Check("centimeter size reaches printer dots", aLeft.WidthDots, 25 * d.Document.Dpmm);

    sizeEditor.UseDots = true;
    Check("shape size can show exact printer dots", sizeEditor.BoxWidth, (decimal)aLeft.WidthDots);
    sizeEditor.UseDots = false;

    d.Selection.Clear();
    Pump(300);

    // Snap toggles. A grid line to land on, and a drag that ends three dots away from one.
    d.Document.Elements.Clear();
    d.GridPitchMm = 5;
    var snapBox = new LabelForge.Core.Model.BoxElement
    {
        X = 200, Y = 200, WidthDots = 80, HeightDots = 60, ThicknessDots = 3,
    };
    d.Document.Elements.Add(snapBox);
    d.Selection.Set(snapBox);
    d.NotifyDocumentEdited();
    Pump(700);

    var snapFrom = canvas.TranslatePoint(canvas.DotsToView(240, 230), window)!.Value;
    double dotsPerPx = 40.0 / (canvas.DotsToView(240, 230).X - canvas.DotsToView(200, 230).X);
    var snapTo = new Avalonia.Point(snapFrom.X + (37 / dotsPerPx), snapFrom.Y);
    window.MouseDown(snapFrom, MouseButton.Left);
    window.MouseMove(snapTo);
    window.MouseUp(snapTo, MouseButton.Left);
    Pump(700);
    Console.WriteLine(
        $"with grid snapping on, a drag lands on a line: x {snapBox.X} "
        + $"(expected a multiple of {5 * d.Document.Dpmm})");

    d.SnapToGrid = false;
    Pump(300);
    int offGridStart = snapBox.X;
    var offFrom = canvas.TranslatePoint(canvas.DotsToView(snapBox.X + 40, 230), window)!.Value;
    var offTo = new Avalonia.Point(offFrom.X + (37 / dotsPerPx), offFrom.Y);
    window.MouseDown(offFrom, MouseButton.Left);
    window.MouseMove(offTo);
    window.MouseUp(offTo, MouseButton.Left);
    Pump(700);
    Console.WriteLine(
        $"with it off, the same drag does not: moved {snapBox.X - offGridStart} dots "
        + "(expected 37, the distance dragged)");
    Console.WriteLine(
        $"and the status line says which are on: '{d.SnapSummary}' "
        + "(expected guides and objects, not grid)");

    d.SnapToGrid = true;
    d.GridPitchMm = 0;
    d.Selection.Clear();
    Pump(300);

    // Keyboard zoom, about the middle of the view rather than the pointer, and actual size.
    canvas.SetZoom(1);
    canvas.Focus();
    Pump(300);
    double zoomBefore = canvas.GetZoom();
    window.KeyPress(Key.OemPlus, RawInputModifiers.Control, PhysicalKey.Equal, "=");
    Pump(400);
    double zoomedIn = canvas.GetZoom();
    window.KeyPress(Key.OemMinus, RawInputModifiers.Control, PhysicalKey.Minus, "-");
    Pump(400);
    // Invariant, or this line reads 1,00 here and 1.00 on anyone else's machine.
    static string Zoom(double value) =>
        value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
    Console.WriteLine(
        $"ctrl+= and ctrl+- zoom: {Zoom(zoomBefore)} -> {Zoom(zoomedIn)} -> {Zoom(canvas.GetZoom())} "
        + "(expected up then back)");

    // The same two keys with NO character, which is the case the fallback binding exists for
    // and the one a headless run can produce on demand. The check above sends "=" and "-", so
    // it never reaches that binding.
    canvas.SetZoom(1);
    Pump(300);
    window.KeyPress(Key.OemPlus, RawInputModifiers.Control, PhysicalKey.Equal, null);
    Pump(400);
    double mute = canvas.GetZoom();
    window.KeyPress(Key.OemMinus, RawInputModifiers.Control, PhysicalKey.Minus, null);
    Pump(400);
    Console.WriteLine(
        $"and with no character at all: 1.00 -> {Zoom(mute)} -> {Zoom(canvas.GetZoom())} "
        + "(expected up then back, on the key binding rather than the character)");

    canvas.ZoomBy(2);
    Pump(300);
    window.KeyPress(Key.D1, RawInputModifiers.Control, PhysicalKey.Digit1, "1");
    Pump(400);
    Console.WriteLine(
        $"ctrl+1 is actual size: {Zoom(canvas.GetZoom())} (expected 1.00)");

    // Space turns a left drag into a pan, for a mouse with no middle button.
    double panOriginBefore = canvas.DotsToView(0, 0).X;
    var spaceFrom = canvas.TranslatePoint(canvas.DotsToView(200, 200), window)!.Value;
    window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    window.MouseDown(spaceFrom, MouseButton.Left);
    window.MouseMove(new Avalonia.Point(spaceFrom.X - 40, spaceFrom.Y));
    window.MouseUp(new Avalonia.Point(spaceFrom.X - 40, spaceFrom.Y), MouseButton.Left);
    Pump(500);
    Console.WriteLine(
        $"space turns a drag into a pan: label origin {panOriginBefore:0} -> "
        + $"{canvas.DotsToView(0, 0).X:0} (expected to have moved left), "
        + $"and nothing was selected: {d.Selection.Count == 0} (expected True)");

    canvas.ResetView();
    Pump(300);

    // Render caching. Observable without a test hook: a skipped render leaves the very
    // bitmap that is already on screen, so the reference is unchanged.
    d.NewDocumentCommand.Execute(null);
    Pump(200);
    var cached = new LabelForge.Core.Model.TextElement
    {
        X = 60, Y = 60, Text = "cache me", FontHeightDots = 40,
    };
    d.Document.Elements.Add(cached);
    d.NotifyDocumentEdited();
    Pump(900);
    var firstBitmap = d.Underlay;

    // A name and a lock change the document but nothing the renderer is given.
    d.Selection.Set(cached);
    Pump(300);
    d.SelectionProperties!.Name = "named, not redrawn";
    Pump(900);
    Console.WriteLine(
        $"naming skips the render: {ReferenceEquals(d.Underlay, firstBitmap)} (expected True)");

    cached.IsLocked = true;
    d.NotifyDocumentEdited();
    Pump(900);
    Console.WriteLine(
        $"locking skips the render: {ReferenceEquals(d.Underlay, firstBitmap)} (expected True)");

    // Moving it does change what the renderer is given, so the bitmap must be new.
    cached.IsLocked = false;
    cached.X = 200;
    d.NotifyDocumentEdited();
    Pump(900);
    Console.WriteLine(
        $"moving redraws: {!ReferenceEquals(d.Underlay, firstBitmap) && d.Underlay is not null} "
        + "(expected True)");
    d.Selection.Clear();
    Pump(200);

    // Zoom to selection: framing one field out of a dense label, which is the other half
    // of being able to find it in a list.
    d.NewDocumentCommand.Execute(null);
    Pump(200);
    var far = new LabelForge.Core.Model.TextElement
    {
        X = 600, Y = 380, Text = "over here", FontHeightDots = 24,
    };
    d.Document.Elements.Add(far);
    d.NotifyDocumentEdited();
    Pump(700);
    canvas.ResetView();
    Pump(300);
    double fitted = canvas.GetZoom();
    d.Selection.Set(far);
    canvas.ZoomToSelection();
    Pump(400);
    double framed = canvas.GetZoom();
    Console.WriteLine(
        FormattableString.Invariant(
            $"zoom to selection: {fitted:0.00}x -> {framed:0.00}x (expected closer in)"));

    // The element it framed has to be on screen afterwards, which is the entire point.
    var onScreen = canvas.DotsToView(far.X, far.Y);
    bool inView = onScreen.X > 0 && onScreen.X < canvas.Bounds.Width &&
                  onScreen.Y > 0 && onScreen.Y < canvas.Bounds.Height;
    Console.WriteLine($"framed element is in view: {inView} (expected True)");

    // With nothing selected it frames the label rather than doing nothing.
    d.Selection.Clear();
    canvas.ZoomToSelection();
    Pump(300);
    Console.WriteLine(
        FormattableString.Invariant(
            $"nothing selected frames the label: {canvas.GetZoom():0.00}x (expected a sane zoom)"));
    Capture("designer-zoom-selection.png");
    canvas.ResetView();
    Pump(200);

    // The keyboard and mouse reference. Shown in its own window and captured there, so
    // what is checked is the rendered list rather than the view model behind it.
    var shortcuts = new LabelForge.App.Views.ShortcutsWindow();
    shortcuts.Show();
    Pump(600);
    var shortcutModel = new LabelForge.App.ViewModels.ShortcutsViewModel();
    Console.WriteLine(
        $"shortcut reference: {shortcutModel.Groups.Count} groups, "
        + $"{shortcutModel.Groups.Sum(g => g.Entries.Count)} entries "
        + "(expected every group populated)");
    Console.WriteLine(
        $"documents the new one: "
        + $"{shortcutModel.Groups.SelectMany(g => g.Entries).Any(x => x.Keys.Contains("Shift + 0"))} "
        + "(expected True)");
    var shortcutFrame = shortcuts.CaptureRenderedFrame();
    if (shortcutFrame is not null)
    {
        string shortcutPath = Path.Combine(AppContext.BaseDirectory, "designer-shortcuts.png");
        shortcutFrame.Save(shortcutPath, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        Console.WriteLine(shortcutPath);
    }

    shortcuts.Close();
    Pump(300);

    // Right-click menus. Two of them, because the two situations are different questions:
    // over an element it asks about that element, over bare stock it asks what to put there.
    d.NewDocumentCommand.Execute(null);
    Pump(200);
    var target = new LabelForge.Core.Model.TextElement
    {
        X = 120, Y = 120, Text = "right click me", FontHeightDots = 40,
    };
    d.Document.Elements.Add(target);
    d.Selection.Clear();
    d.NotifyDocumentEdited();
    Pump(700);

    // Over an element that is not selected: the menu selects it first, so it is about
    // what was pointed at rather than about whatever was selected before.
    Avalonia.Point overElement =
        canvas.TranslatePoint(canvas.DotsToView(140, 140), window)!.Value;
    window.MouseDown(overElement, MouseButton.Right);
    window.MouseUp(overElement, MouseButton.Right);
    Pump(400);
    Console.WriteLine(
        $"right click selects what it points at: {ReferenceEquals(d.SelectedElement, target)} "
        + "(expected True)");
    Capture("designer-context-element.png");
    window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
    Pump(300);

    // Over bare stock: no element, and the selection is left alone to be cleared by the
    // menu's own actions rather than by opening it.
    d.CopyCommand.Execute(null);
    Avalonia.Point overStock = canvas.TranslatePoint(canvas.DotsToView(500, 350), window)!.Value;
    window.MouseDown(overStock, MouseButton.Right);
    window.MouseUp(overStock, MouseButton.Right);
    Pump(400);
    Capture("designer-context-canvas.png");
    window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
    Pump(300);

    // Paste at the pointer puts the copy where the click landed, not where the cascade
    // would have taken it.
    int beforePaste = d.Document.Elements.Count;
    d.PasteAt(500, 350).GetAwaiter().GetResult();
    Pump(400);
    Console.WriteLine(
        $"paste here: {d.Document.Elements.Count - beforePaste} added at "
        + $"{d.SelectedElement!.X},{d.SelectedElement!.Y} (expected 1 at 500,350)");

    // Insert from the menu places in one step rather than arming and asking again.
    int beforeInsert = d.Document.Elements.Count;
    d.InsertAt(d.AddBoxCommand, 300, 250);
    Pump(400);
    Console.WriteLine(
        $"insert here: {d.Document.Elements.Count - beforeInsert} added at "
        + $"{d.SelectedElement!.X},{d.SelectedElement!.Y}, still placing={d.IsPlacing} "
        + "(expected 1 at 300,250, False)");

    d.SelectAllCommand.Execute(null);
    Console.WriteLine(
        $"select all: {d.SelectionCount} of {d.Document.Elements.Count} (expected all)");
    d.Selection.Clear();
    Pump(200);

    // Element outline: a dense label read as a list, which is the only practical way to
    // pick one field out of a stack of overlapping ones.
    d.NewDocumentCommand.Execute(null);
    Pump(200);
    d.LoadDocument(
        LabelForge.Core.Io.ZplDocumentImport.FromZpl(
            LabelForge.Core.Io.ZplTextFile.Read(File.ReadAllBytes(graphicSource)).Text,
            d.Document.Dpmm).Document,
        null);
    Pump(900);
    Console.WriteLine(
        $"outline: '{d.OutlineHeader}' for {d.Document.Elements.Count} elements "
        + "(expected the same count)");
    Console.WriteLine(
        $"named by content: '{(d.Outline.Count > 0 ? d.Outline[0].Display : "none")}' "
        + "(expect a type and a glimpse of its text)");

    // Front to back, which is the order a click meets them.
    var front = d.Document.Elements.OrderByDescending(e => e.ZOrder).First();
    Console.WriteLine(
        $"front first: {ReferenceEquals(d.Outline[0].Element, front)} (expected True)");

    // Picking in the list selects on the canvas, and selecting on the canvas highlights
    // the row: the same act seen from two places.
    var row = d.Outline[3];
    d.SelectedOutlineRow = row;
    Pump(300);
    Console.WriteLine(
        $"list picks the element: {ReferenceEquals(d.SelectedElement, row.Element)} (expected True)");
    d.Selection.Set(d.Outline[7].Element);
    Pump(300);
    Console.WriteLine(
        $"canvas highlights the row: {ReferenceEquals(d.SelectedOutlineRow, d.Outline[7])} (expected True)");

    // A name typed in the panel is what the row reads as.
    d.Selection.Set(d.Outline[3].Element);
    Pump(300);
    d.SelectionProperties!.Name = "Peso liquido";
    d.NotifyDocumentEdited();
    Pump(900);
    Console.WriteLine(
        $"named row: '{d.Outline.First(r => r.Element == row.Element).Display}' (expected Peso liquido)");

    var inspectorTabs = window.GetVisualDescendants().OfType<TabControl>().Single(t => t.Name == "InspectorTabs");
    inspectorTabs.SelectedIndex = 1;

    Pump(500);
    Capture("designer-outline.png");

    // Hiding from the list takes it off the canvas as well.
    var hidden = d.Outline[0];
    hidden.IsVisible = false;
    Pump(900);
    Console.WriteLine(
        $"hidden from the list: element IsVisible={hidden.Element.IsVisible} (expected False), "
        + $"one undo step={d.CanUndo} (expected True)");
    hidden.IsVisible = true;
    d.Selection.Clear();
    Pump(200);

    // Print-job export: what a print sends, which is not what the ZPL pane shows once a
    // counter this machine expands is in play.
    d.NewDocumentCommand.Execute(null);
    Pump(200);
    d.Document.Elements.Add(new LabelForge.Core.Model.TextElement
    {
        X = 30, Y = 30, Text = "Lote ##SERIE##", FontHeightDots = 30,
    });
    d.Document.Variables["SERIE"] = new LabelForge.Core.Model.VariableDefinition
    {
        Kind = LabelForge.Core.Model.VariableKind.Counter,
        CounterStart = 41,
        CounterPadding = 4,
        UsePrinterCounter = false,
    };
    d.PrintCopies = 3;
    d.NotifyDocumentEdited();
    Pump(900);
    var exported = d.BuildPrintJob();
    Console.WriteLine(
        $"print job export: {d.DescribeJob(exported)} (expected 3 labels in 3 blocks)");
    Console.WriteLine(
        $"every copy numbered: {exported.Zpl.Contains("0041") && exported.Zpl.Contains("0043")} "
        + $"(expected True), pane shows one: {d.GeneratedZpl.Contains("0043")} (expected False)");

    // And the printer-counted form is one block plus a quantity, from the same builder.
    d.Document.Variables["SERIE"].UsePrinterCounter = true;
    d.NotifyDocumentEdited();
    Pump(900);
    var byPrinter = d.BuildPrintJob();
    Console.WriteLine(
        $"printer-counted export: {d.DescribeJob(byPrinter)} "
        + $"^PQ3={byPrinter.Zpl.Contains("^PQ3")} (expected 3 labels in one block, True)");

    // And back in again: ^SN is where a serialized field's data lives, so reading it is
    // what stops the whole field vanishing on import. The counter lands in the panel with
    // the numbers it left with, under a name of the importer's own since ZPL never
    // states one.
    d.ImportZplDocument(byPrinter.Zpl, "counter.zpl");
    Pump(900);
    var serial = d.Variables.FirstOrDefault(
        v => v.Kind == LabelForge.Core.Model.VariableKind.Counter);
    Console.WriteLine(
        $"^SN read back: {d.Document.Elements.Count} element(s), counter="
        + $"{serial?.Name ?? "none"} start={serial?.CounterStart} "
        + $"pad={serial?.CounterPadding} printer={serial?.UsePrinterCounter} "
        + "(expected 1 element, SERIAL 41 4 True)");

    // Multi-across stock. The design stays one label and the canvas keeps drawing one, so
    // the checks that matter are on the run: the columns, the web width, and the fact that
    // a quantity which does not divide by the column count prints a few extra.
    d.NewDocumentCommand.Execute(null);
    d.WidthMm = 25m;
    d.HeightMm = 20m;
    d.AddBoxCommand.Execute(null);
    d.PlaceAt(10, 10);
    d.LabelsAcross = 3m;
    d.AcrossGapMm = 3m;
    d.PrintCopies = 10;
    d.NotifyDocumentEdited();
    Pump(900);
    var web = d.BuildPrintJob();
    Console.WriteLine(
        $"across: {d.AcrossHint}"
        + $" | web {d.Document.WebWidthMm:0.#} mm (expected 81)");
    Console.WriteLine(
        $"across run: {Count(web.Zpl, "^GB")} columns (expected 3), "
        + $"^PW648={web.Zpl.Contains("^PW648")} ^PQ4={web.Zpl.Contains("^PQ4")} "
        + $"labels={web.Labels} (expected True True 12)");
    Console.WriteLine(
        $"across warns about the overshoot: "
        + $"{web.Warnings.Any(w => w.Contains("prints 12 labels", StringComparison.Ordinal))} (expected True)");

    // The pane still shows the single label, which is what keeps the round trip true.
    Console.WriteLine(
        $"pane stays one label: {Count(d.GeneratedZpl, "^GB") == 1} (expected True), "
        + $"^PW200={d.GeneratedZpl.Contains("^PW200")} (expected True)");

    // Each is its own undo step, like every other document edit: the gap comes off
    // without taking the columns with it.
    d.UndoCommand.Execute(null);
    d.UndoCommand.Execute(null);
    Console.WriteLine(
        $"gap undone on its own: {d.LabelsAcross} across, gap {d.AcrossGapMm} (expected 3 0)");
    d.UndoCommand.Execute(null);
    Console.WriteLine($"across undone: {d.LabelsAcross} across (expected 1)");

    // A 4-across stock from the catalog brings its own web with it, which is the mistake
    // this exists to prevent: designing on stock whose other three columns print blank.
    var acrossMedia = LabelForge.Core.Media.StockCatalog.All.First(m => m.Across == 4);
    d.SelectedMedia = acrossMedia;
    Pump(300);
    string acrossGap = FormattableString.Invariant($"{d.AcrossGapMm:0.##}");
    Console.WriteLine(
        $"media {acrossMedia.PartNumber}: {d.LabelsAcross} across, gap {acrossGap} mm, "
        + $"multi={d.IsMultiAcross} (expected 4 3.18 True)");

    // And the printhead check measures the web, not the label: each column fits on its own.
    d.SelectedPrinter = d.Printers.First(p => p.Id == "zd421-203");
    d.WidthMm = 40m;
    d.LabelsAcross = 3m;
    Pump(300);
    Console.WriteLine(
        $"printhead sees the web: {d.PrinterWarning.Contains("Web width", StringComparison.Ordinal)} "
        + "(expected True)");

    // What happens to the media after a label prints. The unit tests cover the bytes; what
    // they cannot reach is the panel, where the point is that choosing a mode is an ordinary
    // undoable edit and that the cut hint answers for the mode beside it rather than for the
    // number alone.
    d.NewDocumentCommand.Execute(null);
    d.WidthMm = 50m;
    d.HeightMm = 30m;
    d.AddTextCommand.Execute(null);
    d.PlaceAt(10, 10);
    d.PrintCopies = 20;
    d.PrintCutAfter = 5;
    Pump(300);
    Console.WriteLine(
        $"a cut group with no cutter: hint mentions the cutter="
        + $"{d.CutHint.Contains("cutter", StringComparison.Ordinal)} (expected True)");

    d.SelectedMediaHandling = d.MediaHandlingOptions.First(
        o => o.Value == LabelForge.Core.Model.MediaHandling.Cutter);
    Pump(300);
    var cutJob = d.BuildPrintJob();
    Console.WriteLine(
        $"cutter picked: ^MMC={cutJob.Zpl.Contains("^MMC", StringComparison.Ordinal)} "
        + $"^PQ20,5,0,Y={cutJob.Zpl.Contains("^PQ20,5,0,Y", StringComparison.Ordinal)} "
        + $"hint says it cuts={d.CutHint.Contains("cuts after each group", StringComparison.Ordinal)} "
        + "(expected True True True)");

    // Peel-off is the only mode with anything to pre-peel, so the checkbox appears with it
    // and with nothing else.
    d.SelectedMediaHandling = d.MediaHandlingOptions.First(
        o => o.Value == LabelForge.Core.Model.MediaHandling.PeelOff);
    Pump(200);
    bool peelShows = d.IsPeelOff;
    d.PrintPrepeel = true;
    d.SelectedMediaHandling = d.MediaHandlingOptions.First(
        o => o.Value == LabelForge.Core.Model.MediaHandling.TearOff);
    Pump(200);
    Console.WriteLine(
        $"prepeel is offered for the peeler only: {peelShows} then {d.IsPeelOff} "
        + "(expected True then False)");

    // And the mode is an undo step of its own, like every other document edit.
    d.UndoCommand.Execute(null);
    Pump(200);
    Console.WriteLine(
        $"mode undone on its own: {d.SelectedMediaHandling.Value} (expected PeelOff)");

    // ^LT rides everything that reaches a printer, which is the pane's exported label and
    // the print job alike. What it must stay out of is the canvas underlay, and that is
    // GeneratePreview rather than anything reachable from here, so a unit test pins it.
    d.PrintLabelTop = 15;
    Pump(500);
    Console.WriteLine(
        $"label top rides what prints: "
        + $"job={d.BuildPrintJob().Zpl.Contains("^LT15", StringComparison.Ordinal)} "
        + $"pane={d.GeneratedZpl.Contains("^LT15", StringComparison.Ordinal)} "
        + "(expected True True)");

    // The two label-wide options, and the difference between them is the thing worth
    // reaching from here: reverse is ink the canvas can draw, so the underlay has to
    // change; mirror is a transform the engine does not implement, so the canvas keeps
    // the picture and the panel says which side it is showing.
    d.NewDocumentCommand.Execute(null);
    d.WidthMm = 50m;
    d.HeightMm = 30m;
    d.Document.Elements.Add(new LabelForge.Core.Model.BoxElement
    {
        X = 20, Y = 20, WidthDots = 240, HeightDots = 80, ThicknessDots = 80,
    });
    d.Document.Elements.Add(new LabelForge.Core.Model.TextElement
    {
        X = 40, Y = 40, Text = "REVERSE", FontHeightDots = 40, ZOrder = 1,
    });
    d.NotifyDocumentEdited();
    Pump(700);
    var beforeReverse = d.Underlay;

    d.PrintReverseAll = true;
    Pump(700);
    Console.WriteLine(
        $"reverse redraws the canvas: {!ReferenceEquals(d.Underlay, beforeReverse) && d.Underlay is not null} "
        + $"preview carries it={d.GeneratedZpl.Contains("^LRY", StringComparison.Ordinal)} "
        + "(expected True True)");

    var beforeMirror = d.Underlay;
    d.PrintMirror = true;
    Pump(700);
    Console.WriteLine(
        $"mirror leaves the picture alone: {ReferenceEquals(d.Underlay, beforeMirror)} "
        + $"and says so={d.MirrorHint.Length > 0} "
        + $"job={d.BuildPrintJob().Zpl.Contains("^PMY", StringComparison.Ordinal)} "
        + "(expected True True True)");

    d.UndoCommand.Execute(null);
    Pump(300);
    Console.WriteLine(
        $"mirror undone on its own: {!d.PrintMirror} still reversed={d.PrintReverseAll} "
        + "(expected True True)");

    // H29 uses real pointer placement; PlaceAt alone cannot exercise the press threshold.
    {
        void BlankDraw()
        {
            d.NewDocumentCommand.Execute(null);
            canvas.ResetView();
            canvas.Focus();
            Pump(700);
        }

        Avalonia.Point DrawPoint(int x, int y) => canvas.TranslatePoint(canvas.DotsToView(x, y), window)!.Value;
        void DrawBox(int x, int y, int endX, int endY, RawInputModifiers modifiers = RawInputModifiers.Alt)
        {
            d.AddBoxCommand.Execute(null);
            Pump(300);
            window.MouseDown(DrawPoint(x, y), MouseButton.Left, modifiers);
            window.MouseMove(DrawPoint(endX, endY), modifiers);
            window.MouseUp(DrawPoint(endX, endY), MouseButton.Left, modifiers);
            Pump(700);
        }

        string RecoveryStamp() => string.Join(";", Directory.Exists(recoveryDir)
            ? Directory.GetFiles(recoveryDir).OrderBy(f => f)
                .Select(f => $"{f}:{File.GetLastWriteTimeUtc(f):O}:{new FileInfo(f).Length}") : []);

        BlankDraw();
        string beforeDrawRecovery = RecoveryStamp();
        d.AddBoxCommand.Execute(null);
        Pump(300);
        window.MouseDown(DrawPoint(100, 100), MouseButton.Left, RawInputModifiers.Alt);
        Check("draw waits for pointer travel", d.Document.Elements.Count, 0);
        window.MouseMove(DrawPoint(400, 300), RawInputModifiers.Alt);
        Pump(700);
        Check("draw previews without saving recovery", RecoveryStamp() == beforeDrawRecovery, true);
        Check("unfinished draw records no undo", d.CanUndo, false);
        Capture("designer-draw-preview.png");
        window.MouseUp(DrawPoint(400, 300), MouseButton.Left, RawInputModifiers.Alt);
        Pump(700);
        var drawnBox = d.Document.Elements.OfType<LabelForge.Core.Model.BoxElement>().Single();
        Check("box drawn between corners", $"{drawnBox.X},{drawnBox.Y},{drawnBox.WidthDots},{drawnBox.HeightDots}", "100,100,300,200");
        Check("draw release saves recovery", RecoveryStamp() != beforeDrawRecovery, true);
        d.UndoCommand.Execute(null);
        Pump(700);
        Check("one undo removes the drawn box", d.Document.Elements.Count, 0);

        BlankDraw();
        d.AddBoxCommand.Execute(null);
        Pump(300);
        var clickDraw = DrawPoint(100, 100);
        window.MouseDown(clickDraw, MouseButton.Left);
        window.MouseMove(new Avalonia.Point(clickDraw.X + 2, clickDraw.Y));
        window.MouseUp(new Avalonia.Point(clickDraw.X + 2, clickDraw.Y), MouseButton.Left);
        Pump(700);
        drawnBox = d.Document.Elements.OfType<LabelForge.Core.Model.BoxElement>().Single();
        Check("small draw press places the default at the press", $"{drawnBox.X},{drawnBox.Y},{drawnBox.WidthDots},{drawnBox.HeightDots}", "100,100,240,140");

        BlankDraw();
        DrawBox(400, 300, 100, 100);
        drawnBox = d.Document.Elements.OfType<LabelForge.Core.Model.BoxElement>().Single();
        Check("drawing up-left normalizes the box", $"{drawnBox.X},{drawnBox.Y},{drawnBox.WidthDots},{drawnBox.HeightDots}", "100,100,300,200");
        BlankDraw();
        DrawBox(100, 100, 300, 200, RawInputModifiers.Alt | RawInputModifiers.Shift);
        drawnBox = d.Document.Elements.OfType<LabelForge.Core.Model.BoxElement>().Single();
        Check("Shift draws a square", $"{drawnBox.WidthDots},{drawnBox.HeightDots}", "200,200");

        foreach (var delta in new[] { (300, 20), (20, 300), (-150, 20) })
        {
            BlankDraw();
            d.AddLineCommand.Execute(null);
            Pump(300);
            window.MouseDown(DrawPoint(200, 100), MouseButton.Left, RawInputModifiers.Alt);
            window.MouseMove(DrawPoint(200 + delta.Item1, 100 + delta.Item2), RawInputModifiers.Alt);
            window.MouseUp(DrawPoint(200 + delta.Item1, 100 + delta.Item2), MouseButton.Left, RawInputModifiers.Alt);
            Pump(700);
            var line = d.Document.Elements.OfType<LabelForge.Core.Model.LineElement>().Single();
            string wanted = delta == (300, 20) ? "200,100,300,False" : delta == (20, 300) ? "200,100,300,True" : "50,100,150,False";
            Check($"line draw {delta}", $"{line.X},{line.Y},{line.LengthDots},{line.IsVertical}", wanted);
        }

        foreach (int endY in new[] { 300, 100 })
        {
            BlankDraw();
            d.AddDiagonalCommand.Execute(null);
            Pump(300);
            window.MouseDown(DrawPoint(100, 200), MouseButton.Left, RawInputModifiers.Alt);
            window.MouseMove(DrawPoint(300, endY), RawInputModifiers.Alt);
            window.MouseUp(DrawPoint(300, endY), MouseButton.Left, RawInputModifiers.Alt);
            Pump(700);
            var diagonalDraw = d.Document.Elements.OfType<LabelForge.Core.Model.DiagonalLineElement>().Single();
            Check($"diagonal drawn towards y={endY}", diagonalDraw.LeansRight, endY == 100);
        }

        BlankDraw();
        d.AddBarcodeCommand.Execute(null);
        Pump(300);
        window.MouseDown(DrawPoint(100, 100), MouseButton.Left, RawInputModifiers.Alt);
        window.MouseMove(DrawPoint(400, 300), RawInputModifiers.Alt);
        window.MouseUp(DrawPoint(400, 300), MouseButton.Left, RawInputModifiers.Alt);
        Pump(700);
        var drawnBarcode = d.Document.Elements.OfType<LabelForge.Core.Model.BarcodeElement>().Single();
        Check("drawn barcode uses whole modules", drawnBarcode.ModuleWidthDots, 3);
        Check("drawn barcode height includes interpretation",
            drawnBarcode.HeightDots + LabelForge.Core.Model.BarcodeInterpretation.HeightDots(drawnBarcode), 200);

        BlankDraw();
        beforeDrawRecovery = RecoveryStamp();
        d.AddBoxCommand.Execute(null);
        Pump(300);
        window.MouseDown(DrawPoint(100, 100), MouseButton.Left);
        window.MouseMove(DrawPoint(300, 300), RawInputModifiers.Alt);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        window.MouseUp(DrawPoint(300, 300), MouseButton.Left);
        Pump(700);
        Check("Escape discards the drawing and disarms", $"{d.Document.Elements.Count},{d.CanUndo},{d.IsPlacing}", "0,False,False");
        Check("cancelled draw leaves recovery unchanged", RecoveryStamp() == beforeDrawRecovery, true);
    }

    {
        var shapes = window.GetVisualDescendants().OfType<SplitButton>().Single(b => b.Name == "ShapesButton");
        var shapeFlyout = (MenuFlyout)shapes.Flyout!;
        shapeFlyout.ShowAt(shapes);
        Pump(500);
        Check("Shapes offers the three planned entries", shapeFlyout.Items.Count, 3);
        foreach (var entry in shapeFlyout.Items.Cast<MenuItem>())
        {
            Check($"Shapes binds {entry.Header}", entry.Command is not null, true);
            entry.Command?.Execute(null);
            string expectedShape = entry.Header?.ToString() == "Diagonal line" ? "Diagonal" : entry.Header!.ToString()!;
            Check($"Shapes arms {entry.Header}", d.ArmedTool, expectedShape);
        }

        d.AddEllipseCommand.Execute(null);
        d.CancelInsert();
        shapes.Command!.Execute(null);
        Check("Shapes main face remembers Ellipse", d.ArmedTool, "Ellipse");
        Check("Shapes highlights an armed shape", d.IsShapeArmed, true);
        Check("no separate diagonal toolbar button",
            window.GetVisualDescendants().OfType<Button>().Any(b => ReferenceEquals(b.Command, d.AddDiagonalCommand)), false);
        Capture("designer-toolbar-shapes.png");
        shapeFlyout.Hide();
        d.CancelInsert();
    }

    foreach (bool cutMembers in new[] { false, true })
    {
        d.NewDocumentCommand.Execute(null);
        Guid groupId = Guid.NewGuid();
        var groupMembers = Enumerable.Range(0, 3).Select(i => new LabelForge.Core.Model.BoxElement
        {
            X = 100 + i * 100, Y = 100, GroupId = groupId, ZOrder = i,
        }).ToArray();
        foreach (var member in groupMembers) d.Document.Elements.Add(member);
        d.NotifyDocumentEdited();
        Pump(700);
        d.Selection.SetMany(groupMembers.Take(2));
        if (cutMembers) d.CutCommand.Execute(null);
        else d.DeleteSelectedCommand.Execute(null);
        Pump(700);
        Check($"{(cutMembers ? "cut" : "delete")} dissolves a singleton group",
            d.Document.Elements.Count == 1 && d.Document.Elements[0].GroupId is null, true);
        Check("outline has no singleton header", d.Outline.Any(row => row.IsGroupHeader), false);
        d.UndoCommand.Execute(null);
        Pump(700);
        Check("undo restores all three group members", d.Document.Elements.Count(e => e.GroupId == groupId), 3);
    }

    {
        string dropPath = Path.Combine(AppContext.BaseDirectory, "e2e-drop.PNG");
        using (var bitmap = new SkiaSharp.SKBitmap(80, 40))
        {
            bitmap.Erase(SkiaSharp.SKColors.Black);
            using var png = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(dropPath, png.ToArray());
        }

        Avalonia.Platform.Storage.IStorageFile DropFile(string path) =>
            window.StorageProvider.TryGetFileFromPathAsync(new Uri(path)).GetAwaiter().GetResult()
            ?? throw new InvalidOperationException($"Storage provider could not open {path}");

        using var imageTransfer = new DataTransfer();
        imageTransfer.Add(DataTransferItem.CreateFile(DropFile(dropPath)));

        DragEventArgs SendDropEvent(Avalonia.Interactivity.RoutedEvent<DragEventArgs> routedEvent,
            IDataTransfer transfer, Point at, DragDropEffects effects = DragDropEffects.Copy)
        {
            var e = new DragEventArgs(routedEvent, transfer, canvas, at, KeyModifiers.None)
            {
                DragEffects = effects,
            };
            canvas.RaiseEvent(e);
            return e;
        }

        Check("image drop enabled on the canvas", DragDrop.GetAllowDrop(canvas), true);
        foreach (int dpmm in new[] { 8, 12, 24 })
        {
            d.NewDocumentCommand.Execute(null);
            d.Document.Dpmm = dpmm;
            d.NotifyDocumentEdited();
            Pump(400);
            canvas.SetZoom(2);

            // Scrolled to just inside the label's corner, wherever the pasteboard puts it.
            (int pasteboardX, int pasteboardY) =
                LabelForge.Core.Model.ElementPlacement.PasteboardMarginDots(d.Document);
            canvas.SetScrollOffsets(pasteboardX * 2 + 100, pasteboardY * 2 + 80);
            Pump(200);
            var at = canvas.DotsToView(100, 100);
            var hover = SendDropEvent(DragDrop.DragOverEvent, imageTransfer, at);
            Check($"image hover at {dpmm} dpmm offers Copy", hover.DragEffects, DragDropEffects.Copy);
            var drop = SendDropEvent(DragDrop.DropEvent, imageTransfer, at);
            Pump(900);
            var image = d.Document.Elements.OfType<LabelForge.Core.Model.ImageElement>().SingleOrDefault();
            Check($"image drop at {dpmm} dpmm is handled", drop.Handled, true);
            Check($"image drop at {dpmm} dpmm follows zoom and pan", $"{image?.X},{image?.Y}", "100,100");
            Check($"image drop at {dpmm} dpmm uses the insert size",
                $"{image?.WidthDots},{image?.HeightDots},{image?.SourcePixelWidth},{image?.SourcePixelHeight}",
                "240,120,80,40");
            Check($"image drop at {dpmm} dpmm preserves the source",
                image?.ImageData.SequenceEqual(File.ReadAllBytes(dropPath)), true);
            Check($"image drop at {dpmm} dpmm selects the image and ends placement",
                image is not null && d.SelectedElement == image && !d.IsPlacing, true);
            Check($"image drop at {dpmm} dpmm reaches the ZPL", d.GeneratedZpl.Contains("^GF"), true);
            d.UndoCommand.Execute(null);
            Pump(300);
            Check($"one undo removes the image at {dpmm} dpmm", d.Document.Elements.Count, 0);
            d.RedoCommand.Execute(null);
            Pump(500);
            image = d.Document.Elements.OfType<LabelForge.Core.Model.ImageElement>().SingleOrDefault();
            Check($"redo restores the image at {dpmm} dpmm", $"{image?.X},{image?.Y}", "100,100");
        }
        Capture("designer-image-drop.png");

        d.NewDocumentCommand.Execute(null);
        Pump(300);
        canvas.ResetView();
        Pump(200);
        var dropPoint = canvas.DotsToView(100, 100);
        foreach (var extension in new[] { ".zpl", ".lfl", ".txt" })
        {
            File.WriteAllText(Path.ChangeExtension(dropPath, extension), "Not an image");
            using var transfer = new DataTransfer();
            transfer.Add(DataTransferItem.CreateFile(DropFile(Path.ChangeExtension(dropPath, extension))));
            Check($"image drop refuses {extension}", SendDropEvent(DragDrop.DropEvent, transfer, dropPoint).DragEffects,
                DragDropEffects.None);
        }

        using var multiple = new DataTransfer();
        multiple.Add(DataTransferItem.CreateFile(DropFile(dropPath)));
        multiple.Add(DataTransferItem.CreateFile(DropFile(dropPath)));
        Check("image drop refuses multiple files",
            SendDropEvent(DragDrop.DropEvent, multiple, dropPoint).DragEffects, DragDropEffects.None);
        Check("image drop refuses move-only transfers",
            SendDropEvent(DragDrop.DropEvent, imageTransfer, dropPoint, DragDropEffects.Move).DragEffects,
            DragDropEffects.None);
        Check("image drop refuses the ruler",
            SendDropEvent(DragDrop.DropEvent, imageTransfer, new Point(100, 13)).DragEffects, DragDropEffects.None);
        Check("image drop refuses the pasteboard",
            SendDropEvent(DragDrop.DropEvent, imageTransfer, canvas.DotsToView(-5, 100)).DragEffects, DragDropEffects.None);
        Pump(300);
        Check("rejected drops leave the document unchanged", d.Document.Elements.Count, 0);

        string brokenPath = Path.Combine(AppContext.BaseDirectory, "e2e-broken-image.png");
        File.WriteAllText(brokenPath, "This is not a PNG");
        using var broken = new DataTransfer();
        broken.Add(DataTransferItem.CreateFile(DropFile(brokenPath)));
        d.AddTextCommand.Execute(null);
        SendDropEvent(DragDrop.DropEvent, broken, dropPoint);
        Pump(500);
        Check("invalid image reports a read failure", d.StatusText.Contains("Could not read"), true);
        Check("invalid image preserves the armed tool", d.ArmedTool, "Text");
        Check("invalid image inserts nothing", d.Document.Elements.Count, 0);

        File.Delete(brokenPath);
        SendDropEvent(DragDrop.DropEvent, broken, dropPoint);
        Pump(500);
        Check("missing image reports a read failure", d.StatusText.Contains("Could not read the image:"), true);
        Check("missing image inserts nothing", d.Document.Elements.Count, 0);
        Check("failed image drops add no undo step", d.CanUndo, false);
        d.CancelInsert();
    }


    // Crash recovery: the snapshot follows the edits, a real save clears it because the
    // work is safe elsewhere, and a snapshot left by a dead session is offered on start.
    d.NewDocumentCommand.Execute(null);
    Pump(200);
    d.Document.Elements.Add(new LabelForge.Core.Model.TextElement
    {
        X = 30, Y = 30, Text = "unsaved work", FontHeightDots = 30,
    });
    d.NotifyDocumentEdited();
    Pump(900);
    string snapshot = Path.Combine(recoveryDir, "e2e.recovery.json");
    Check("recovery: snapshot written", File.Exists(snapshot), true);
    Check("recovery: snapshot holds the edit",
        File.Exists(snapshot) && File.ReadAllText(snapshot).Contains("unsaved work"), true);

    d.ClearRecovery();
    Check("recovery: cleared after a real save", !File.Exists(snapshot), true);

    // What a dead session leaves behind: a snapshot with no lock beside it.
    d.NotifyDocumentEdited();
    Pump(900);
    string remnant = Path.Combine(recoveryDir, "crashed.recovery.json");
    File.Copy(snapshot, remnant, overwrite: true);

    var recovered = new MainViewModel(
        new LabelForge.Core.Media.UserMediaStore(presetsPath),
        new LabelForge.Core.Fields.FieldCatalogStore(catalogsPath),
        new LabelForge.Core.Io.RecoveryStore(recoveryDir, "second-start"),
        userSettingsStore: new LabelForge.Core.Settings.UserSettingsStore(
            Path.Combine(scratchRoot, "second-start-settings.json")),
        recentFilesPath: Path.Combine(scratchRoot, "second-start-recent.json"));
    Check("recovery: offered on next start", recovered.Designer.HasRecoveryOffer, true);
    Console.WriteLine($"  offer: '{recovered.Designer.RecoveryOffer}'");
    recovered.Designer.RecoverDocumentCommand.Execute(null);
    Check("recovery: recovered elements", recovered.Designer.Document.Elements.Count, 1);
    Check("recovery: offer gone after recovering", !recovered.Designer.HasRecoveryOffer, true);
    Check("recovery: remnant discarded", !File.Exists(remnant), true);

    recovered.Designer.AcceptDiscard();
    recovered.Designer.ShutDown();

    // A session that ends properly leaves nothing, so the next start stays quiet. The label
    // still has the edit above, and ending properly with one means the user was asked and
    // chose Don't Save; ending without an answer keeps it (UnsavedChangesChecks).
    d.AcceptDiscard();
    d.ShutDown();
    var afterCleanExit = new MainViewModel(
        new LabelForge.Core.Media.UserMediaStore(presetsPath),
        new LabelForge.Core.Fields.FieldCatalogStore(catalogsPath),
        new LabelForge.Core.Io.RecoveryStore(recoveryDir, "third-start"),
        userSettingsStore: new LabelForge.Core.Settings.UserSettingsStore(
            Path.Combine(scratchRoot, "third-start-settings.json")),
        recentFilesPath: Path.Combine(scratchRoot, "third-start-recent.json"));
    Check("recovery: quiet after a clean exit", !afterCleanExit.Designer.HasRecoveryOffer, true);

    // Opening a file the app was started with: a double-clicked label, "Open with", or a
    // file dropped on the executable. The kind decides the tab, because a label is what the
    // designer edits and a ZPL file is what the viewer reads.
    d.NewDocumentCommand.Execute(null);
    Pump(200);
    string startupLabel = Path.Combine(AppContext.BaseDirectory, "e2e-startup.lfl");
    d.Document.Elements.Add(new LabelForge.Core.Model.TextElement
    {
        X = 30, Y = 30, Text = "opened at startup", FontHeightDots = 30,
    });
    File.WriteAllText(startupLabel, d.SerializeDocument());
    d.NewDocumentCommand.Execute(null);
    Pump(300);

    var labelOpen = vm.OpenStartupFileAsync(new LabelForge.Core.Io.StartupFile(
        startupLabel, LabelForge.Core.Io.StartupFileKind.Label));
    Pump(600);
    Check("startup .lfl: completes without review", labelOpen.IsCompletedSuccessfully && labelOpen.Result, true);
    Check("startup .lfl: opens on the Designer tab", tabs.SelectedIndex, 0);
    Check("startup .lfl: elements", d.Document.Elements.Count, 1);
    Check("startup .lfl: becomes a recent file", d.RecentFiles.Contains(startupLabel), true);

    var zplOpen = vm.OpenStartupFileAsync(new LabelForge.Core.Io.StartupFile(
        FindGraphicSource(), LabelForge.Core.Io.StartupFileKind.Zpl));
    Pump(600);
    Check("startup .zpl: opening completes", zplOpen.IsCompletedSuccessfully && zplOpen.Result, true);
    Check("startup .zpl: opens on the Viewer tab", tabs.SelectedIndex, 1);
    Check("startup .zpl: loads the file", vm.Viewer.ZplText.Contains("^XA"), true);

    var unsupported = vm.OpenStartupFileAsync(new LabelForge.Core.Io.StartupFile(
        @"C:\nowhere\logo.png", LabelForge.Core.Io.StartupFileKind.Unsupported));
    Pump(300);
    Check("startup .png: unsupported file is refused", unsupported.IsCompletedSuccessfully && !unsupported.Result, true);
    Check("startup .png: back on the Designer tab", tabs.SelectedIndex, 0);
    Check("startup .png: says the type is not supported", d.StatusText.Contains(".png"), true);

    // Labelary compare mode, against the offline engine standing in for the service, so
    // the harness never sends a label anywhere. Comparing a renderer with itself is the
    // one case whose answer is known in advance, which makes it a real check: anything
    // but "identical" means the comparison is measuring something other than the ink.
    tabs.SelectedIndex = 1;
    Pump(700);
    var v = vm.Viewer;
    Console.WriteLine(
        $"before comparing: HasComparison={v.HasComparison} (expected False), "
        + $"warns about sending={v.OutboundDescription.Contains("over the internet")} (expected True)");

    v.CompareCommand.Execute(null);
    Pump(2500);
    Console.WriteLine(
        $"compare: HasComparison={v.HasComparison} (expected True), image={v.ComparisonImage != null} "
        + $"(expected True), busy={v.IsComparing} (expected False)");
    Console.WriteLine($"  summary: {v.ComparisonSummary}");
    Console.WriteLine(
        $"  same renderer twice is identical: {v.ComparisonSummary.StartsWith("Identical")} (expected True)");

    v.ClearComparisonCommand.Execute(null);
    Pump(300);
    Console.WriteLine(
        $"close compare: HasComparison={v.HasComparison} (expected False), "
        + $"image={v.ComparisonImage != null} (expected False)");
    tabs.SelectedIndex = 0;
    Pump(300);

    // The .lfl shell association. Pointed at a scratch classes root for the same reason
    // the media, catalog and recovery stores are pointed at scratch files: this is
    // per-machine state, and a harness run must not touch what the user has.
    if (OperatingSystem.IsWindows())
    {
        const string scratchClasses = @"Software\LabelForge.E2E\Classes";
        var association = new LabelForge.App.Services.FileAssociation(scratchClasses);
        association.Register(@"C:\Program Files\LabelForge\LabelForge.App.exe");
        string? handler = Microsoft.Win32.Registry.GetValue(
            $@"HKEY_CURRENT_USER\{scratchClasses}\.lfl", null, null) as string;
        string? verb = Microsoft.Win32.Registry.GetValue(
            $@"HKEY_CURRENT_USER\{scratchClasses}\{LabelForge.App.Services.FileAssociation.ProgId}\shell\open\command",
            null,
            null) as string;
        Check("association: .lfl handler", handler ?? "none", "LabelForge.Label");
        Check("association: command quotes the path",
            verb == "\"C:\\Program Files\\LabelForge\\LabelForge.App.exe\" \"%1\"", true);

        association.Unregister();
        bool gone = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(scratchClasses) is not { } left
            || left.GetSubKeyNames().Length == 0;
        Check("association: removed on uninstall", gone, true);
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\LabelForge.E2E", false);
    }

    // The starter gallery. Every card has to come back with a picture: a starter that
    // renders empty is exactly what the gallery exists to show, and a name alone would
    // hide it. Then the density check, which is the reason a starter is a layout rather
    // than a stored document: picked at 300 dpi it has to be the same physical label, so
    // the millimetres match and the dot coordinates do not.
    d.SelectedDensity = d.Densities.First(o => o.Dpmm == 12);
    Pump(400);
    var gallery = new StarterGalleryViewModel(d.Document.Dpmm);

    // Through the window rather than the view model alone: the pictures are loaded by the
    // window opening, and a gallery whose cards never fill in looks identical to a gallery
    // that has no cards.
    var galleryWindow = new StarterGalleryWindow { DataContext = gallery };
    galleryWindow.Show();
    for (int i = 0; i < 40 && gallery.Cards.Any(c => c.Preview is null); i++)
    {
        Pump(250);
    }

    Pump(400);
    Console.WriteLine(
        $"gallery: {gallery.Cards.Count} starters (expected 5), "
        + $"all drawn={gallery.Cards.All(c => c.Preview is not null)} (expected True), "
        + $"selected={gallery.Selected?.Name}");
    Capture("gallery.png", galleryWindow);
    galleryWindow.Close();
    Pump(200);

    LabelForge.Core.Starters.StarterLabel shipping = gallery.Cards[0].Starter;
    d.LoadStarter(shipping);
    Pump(600);
    var at203 = shipping.Create(8);
    Console.WriteLine(
        $"start from \"{shipping.Name}\": {d.Document.Elements.Count} elements, "
        + $"{d.Document.WidthMm} x {d.Document.HeightMm} mm at {d.Document.Dpmm} dpmm "
        + "(expected 101.6 x 152.4 at 12), "
        + $"file={d.CurrentFilePath ?? "none"} (expected none)");
    Console.WriteLine(
        $"  same label, denser dots: 300 dpi X={d.Document.Elements[1].X} vs 203 dpi "
        + $"X={at203.Elements[1].X} (expected 1.5x), "
        + $"same millimetres={Math.Abs((d.Document.Elements[1].X / 12.0) - (at203.Elements[1].X / 8.0)) < 0.1} "
        + "(expected True)");
    Console.WriteLine(
        $"  markers have samples: {d.Variables.Count} variables (expected 12), "
        + $"every one seeded={d.Variables.All(v => v.Sample.Length > 0)} (expected True)");

    d.NewDocumentCommand.Execute(null);
    Pump(200);
    d.FieldCatalogs[0].RemoveCommand.Execute(null);
    Pump(300);
    Console.WriteLine($"catalog removed: {d.FieldCatalogs.Count} left (expected 0)");
    d.Selection.Clear();
    Pump(200);

    /// <summary>
    /// The tick boxes that used to carry a turn, if the panel is still showing any. Read off
    /// the rendered window rather than the view model, because a binding to a property that
    /// no longer exists fails quietly: a check that asked the view model would pass with the
    /// box still sitting there.
    /// </summary>
    string TurnTickBoxes()
    {
        string[] left = [.. window.GetVisualDescendants().OfType<CheckBox>()
            .Select(c => c.Content as string ?? string.Empty)
            .Where(t => t is "Vertical" or "Leans right (/)")];
        return left.Length == 0 ? "none" : string.Join(" / ", left);
    }

    /// <summary>
    /// Takes a scratch element back out by the z-order it was given, without going through
    /// undo. The checks around it must not lean on undo for cleanup: a run where nothing
    /// turned records no step, so the undo would take the ADD instead and the next check
    /// would read whatever was underneath as though it were its own result. By z-order and
    /// not by type, because the label already carries lines and boxes of its own.
    /// </summary>
    void RemoveScratch(int zOrder)
    {
        foreach (var stale in d.Document.Elements.Where(el => el.ZOrder == zOrder).ToList())
        {
            d.Document.Elements.Remove(stale);
        }

        d.Selection.Clear();
        d.NotifyDocumentEdited();
        Pump(400);
    }


    bool UndoLeavesNothing()
    {
        d.UndoCommand.Execute(null);
        bool empty = d.Document.Elements.Count == 0;
        d.RedoCommand.Execute(null);
        return empty;
    }
}

if (mode == "designer")
{
    GesturePreviewChecks.Run(window, vm.Designer, (label, held) => Check(label, held, true));
    MarqueeSelectionChecks.Run(window, vm.Designer, (label, held) => Check(label, held, true));
    ClipboardChecks.Run(window, Path.Combine(scratchRoot, "clipboard-scratch"), (label, held) => Check(label, held, true));
    SelectionScaleChecks.Run(window, vm.Designer, (label, held) => Check(label, held, true));
    TransformGestureChecks.Run(window, vm.Designer, (label, held) => Check(label, held, true));
    SpacingChecks.Run(window, vm.Designer, (label, held) => Check(label, held, true));
    CanvasPaintChecks.Run(window, vm.Designer, (label, held) => Check(label, held, true));
    OutlineReorderChecks.Run(window, vm.Designer, (label, held) => Check(label, held, true));
    QuietZoneFrameChecks.Run(window, vm.Designer, (label, held) => Check(label, held, true));
    CanvasDisplayChecks.Run(window, vm.Designer, (label, held) => Check(label, held, true));
    MenuOptionChecks.Run(window, vm.Designer, settingsPath, (label, held) => Check(label, held, true));
    PrinterStatusChecks.Run(window, vm, (label, held) => Check(label, held, true));
    UnsavedChangesChecks.Run(scratchRoot, (label, found, wanted) => Check(label, found, wanted));
    StartScreenChecks.Run(scratchRoot, (label, found, wanted) => Check(label, found, wanted));
    UpdateChecks.Run(scratchRoot, (label, found, wanted) => Check(label, found, wanted));
    AuditChecks.Run(scratchRoot, (label, found, wanted) => Check(label, found, wanted));
}

Capture($"{mode}.png");

// The grade. Every line above printed whether it held or not, exactly as it always has;
// this is the part that stops a disagreement depending on somebody noticing it. Only the
// checks written through the helpers are counted, so the number is smaller than the number
// of lines and will stay that way until the migration finishes.
Console.WriteLine();
if (disagreed.Count == 0)
{
    Console.WriteLine($"{graded} checks graded, all agreed");
}
else
{
    Console.WriteLine($"{graded} checks graded, {disagreed.Count} disagreed:");
    foreach (string what in disagreed)
    {
        Console.WriteLine($"  {what}");
    }
}

return disagreed.Count == 0 ? 0 : 1;

int Blocks(string zpl) => zpl.Split("^XA", StringSplitOptions.RemoveEmptyEntries).Length;

int Count(string haystack, string needle) =>
    haystack.Split(needle, StringSplitOptions.None).Length - 1;

/// <summary>A label with downloaded graphics: the real corpus when it is present,
/// otherwise the committed fixture, so the harness runs on a clean clone too.</summary>
string FindGraphicSource()
{
    string fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "designer-import.zpl");
    if (args.Contains("synthetic")) return fixture;

    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null)
    {
        string corpus = Path.Combine(dir.FullName, "exemplos zpl", "440.zpl");
        if (File.Exists(corpus))
        {
            return corpus;
        }

        dir = dir.Parent;
    }

    return fixture;
}

/// <summary>
/// A value against the value it should be. Prints exactly the line a free-text check prints,
/// "what: found (expected wanted)", with <paramref name="why"/> becoming the reason after the
/// colon inside the brackets the way several of these lines already carry one, and compares
/// the two halves instead of leaving that to whoever reads the run.
/// </summary>
void Check(string what, object? found, object? wanted, string? why = null)
{
    string f = Show(found);
    string w = Show(wanted);
    Console.WriteLine($"{what}: {f} (expected {w}{(why is null ? "" : $": {why}")})");
    Grade(what, f == w);
}

/// <summary>
/// A verdict the caller worked out, for an expectation no single value can state: a range
/// ("past the 812 dots the viewport ended at"), a multiple, a shape. <paramref name="detail"/>
/// carries the numbers behind the verdict and prints ONLY when it fails, so a quantity that
/// differs from run to run stays out of a line that is otherwise stable, which is what makes
/// the line worth diffing.
/// </summary>
void CheckVerdict(string what, object? found, string wanted, bool held, string? detail = null)
{
    Console.WriteLine(
        $"{what}: {Show(found)} (expected {wanted})"
        + (held || detail is null ? "" : $" [{detail}]"));
    Grade(what, held);
}

void Grade(string what, bool held)
{
    graded++;
    if (!held)
    {
        disagreed.Add(what);
    }
}

// Invariant, for the reason the header gives: a decimal comma from this pt-BR machine would
// make two machines' runs differ over nothing. A null says so rather than printing as the
// empty string, which would let two nulls agree in silence.
string Show(object? value) => value is null
    ? "null"
    : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "null";

// What a key held with Ctrl actually reports as its symbol on Windows. Named rather than
// written as an escape in the call, because an invisible byte in a source line is exactly
// the kind of thing that gets copied wrong, and because the point of these two is that they
// are NOT the bracket the old check was sending.
static string ControlChar(int code) => ((char)code).ToString();

void Pump(int ms)
{
    var sw = Stopwatch.StartNew();
    while (sw.ElapsedMilliseconds < ms)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Thread.Sleep(50);
    }
}

void Capture(string name, Window? target = null)
{
    var frame = (target ?? window).CaptureRenderedFrame();
    if (frame is null)
    {
        Console.WriteLine($"{name}: CaptureRenderedFrame returned null");
        return;
    }

    string path = Path.Combine(AppContext.BaseDirectory, name);
    frame.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    Console.WriteLine(path);
}
