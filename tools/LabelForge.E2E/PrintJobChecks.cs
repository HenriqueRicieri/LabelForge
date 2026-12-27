using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LabelForge.App.ViewModels;
using LabelForge.App.Views;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Printing;

/// <summary>
/// What reaches the printer, and what can be sent again later: every check compares the
/// bytes a loopback printer received with the file, the preview values or the first run.
/// </summary>
internal static partial class PrintJobChecks
{
    public static void Run(MainWindow window, MainViewModel vm, string scratch, TestPrintQueues queues,
        Action<string, object?, object?> check)
    {
        string dir = Path.Combine(scratch, "print-jobs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        DesignerViewModel d = vm.Designer;
        ViewerViewModel viewer = vm.Viewer;

        // The viewer: a legacy file leaves as it is on disk.
        vm.SelectedTab = MainViewModel.ViewerTab;
        string legacy = Path.Combine(dir, "legacy.zpl");
        byte[] legacyBytes = Encoding.Latin1.GetBytes("^XA^CI27^PW800^LL400^FO20,20^A0N,30,30^FDSão João^FS^XZ\n");
        File.WriteAllBytes(legacy, legacyBytes);
        viewer.OpenFile(legacy);
        Pump(400);
        byte[] received = Receive(viewer.NetworkPrinter, () => ReviewAndSend(viewer));
        check("a Latin-1 file prints its own bytes", received.SequenceEqual(legacyBytes), true);
        check("a Latin-1 file whose code page matches raises no accent alert", viewer.HasErrors, false);
        Wait(viewer.SaveFileAsync(legacy));
        check("saving a Latin-1 file keeps its bytes", File.ReadAllBytes(legacy).SequenceEqual(legacyBytes), true);

        viewer.LoadZpl("^XA^PW800^LL400^FO20,20^A0N,30,30^FD##CIDADE##^FS^XZ");
        viewer.LoadCsvText("CIDADE\nSão Paulo\n");
        Pump(400);
        received = Receive(viewer.NetworkPrinter, () => ReviewAndSend(viewer));
        check("an accent from a CSV is sent in the code page the printer reads",
            Encoding.UTF8.GetString(received), "^XA^PW800^LL400^FO20,20^A0N,30,30^FH_^FDS_C6o Paulo^FS^XZ");
        viewer.ClearCsvCommand.Execute(null);

        viewer.LoadZpl("^XA^FO20,20^A0N,30,30^FDone^FS^PQ2^XZ^XA^FO20,20^A0N,30,30^FDtwo^FS^PQ5^XZ");
        Pump(400);
        viewer.SelectedLabelIndex = 1;
        received = Receive(viewer.NetworkPrinter, () => ReviewAndSend(viewer));
        check("previewing the second format still sends both", Encoding.UTF8.GetString(received), viewer.ZplText);
        check("the history counts the copies of every block", d.PrintLogs.ReadEntries()[0].Copies, 7);
        check("the viewer states the total before sending",
            FlyoutText(window, "PrintTotalText"), "Prints 7 labels, from 2 formats");

        CheckViewerReview(window, viewer, d.PrintLogs, dir, check);
        CheckWindowsQueues(window, vm, queues, check);

        // The designer: real jobs keep the markers, a test print fills them.
        vm.SelectedTab = MainViewModel.DesignerTab;
        string path = Path.Combine(dir, "label.lfl");
        File.WriteAllText(path, LabelDocumentJson.Serialize(Label("##PRODUTO##", copies: 10)));
        d.OpenLabelFile(path);
        Pump(400);
        byte[] first = Receive(d.NetworkPrinter, () => d.PrintCommand.ExecuteAsync(null));
        check("an ordinary print keeps the markers",
            Encoding.UTF8.GetString(first).Contains("^FD##PRODUTO##^FS", StringComparison.Ordinal), true);
        check("the designer states the total before sending", FlyoutText(window, "PrintTotalText"), "Prints 10 labels");
        check("the designer says the markers print as they are",
            FlyoutText(window, "PrintMarkersText").Contains("2 field(s)", StringComparison.Ordinal), true);

        d.IsTestPrint = true;
        string test = Encoding.UTF8.GetString(Receive(d.NetworkPrinter, () => d.PrintCommand.ExecuteAsync(null)));
        check("a test print sends the preview value, escaped for the printer",
            test.Contains("^FH_^FDPicanha Gr_C6o^FS", StringComparison.Ordinal), true);
        check("a test print leaves no marker or directive", test.Contains("##", StringComparison.Ordinal), false);
        d.LoadCsvText("PRODUTO;PESO\nFilé;1,2\nCostela;3,4\n");
        d.NextCsvRecordCommand.Execute(null);
        Pump(300);
        test = Encoding.UTF8.GetString(Receive(d.NetworkPrinter, () => d.PrintCommand.ExecuteAsync(null)));
        check("a test print sends the CSV record on show", test.Contains("^FDCostela^FS", StringComparison.Ordinal), true);
        check("the flyout names the record a test print uses",
            FlyoutText(window, "PrintMarkersText").Contains("data.csv", StringComparison.Ordinal), true);
        d.IsTestPrint = false;
        check("exporting the print job still keeps the markers",
            d.BuildPrintJob().Zpl.Contains("##PRODUTO##", StringComparison.Ordinal), true);

        // The history: the first job, after its file changed underneath.
        PrintLogEntry entry = d.PrintLogs.ReadEntries().Last(e => e.DocumentPath == path);
        File.WriteAllText(path, LabelDocumentJson.Serialize(Label("REPLACED", copies: 1)));
        var history = new PrintLogWindow(d);
        _ = history.ShowDialog(window);
        Pump(200);
        var entries = history.FindControl<ListBox>("EntriesList")!;
        entries.SelectedItem = entries.Items.OfType<PrintLogEntry>().Single(e => e.TimestampUtc == entry.TimestampUtc);
        Pump();
        check("the history states what a reprint sends",
            history.FindControl<TextBlock>("StatusLabel")!.Text!.StartsWith("Reprints 10 labels", StringComparison.Ordinal), true);
        received = Receive(d.NetworkPrinter, () =>
        {
            Click(history, "ReprintButton");
            return PumpUntil(() => d.PrintLogs.ReadEntries()[0].Source == "Reprint");
        }, entry.Printer);
        check("a reprint sends the first job byte for byte", received.SequenceEqual(first), true);
        PrintLogEntry again = d.PrintLogs.ReadEntries()[0];
        check("a reprint is logged with the same digest and count",
            (again.Source, again.Sha256, again.Copies), ("Reprint", entry.Sha256, entry.Copies));

        CheckInterruptedPrints(d, history, entries, entry, check);

        entries.SelectedItem = entries.Items.OfType<PrintLogEntry>().Single(e => e.TimestampUtc == entry.TimestampUtc);
        (double wide, double tall) = (history.Width, history.Height);
        foreach (string language in new[] { "pt-BR", "es", "en" })
        {
            d.SetLanguagePreference(language);
            foreach (bool minimum in new[] { false, true })
            {
                history.Width = minimum ? history.MinWidth : wide;
                history.Height = minimum ? history.MinHeight : tall;
                Pump(150);
                using (var frame = history.CaptureRenderedFrame())
                {
                    frame?.Save(Path.Combine(dir, $"history-{language}{(minimum ? "-minimum" : "")}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                }

                check($"the history fits in {language}, {(minimum ? "minimum" : "default")} size", Clipped(history), "");
            }
        }

        (history.Width, history.Height) = (wide, tall);
        Click(history, "ViewButton");
        PumpUntil(() => vm.SelectedTab == MainViewModel.ViewerTab).Wait(0);
        check("viewing a job shows what was printed, not the file as it is now",
            viewer.ZplText, Encoding.UTF8.GetString(first));
        check("history keeps the original markers and directives literal in the preview",
            viewer.SubstituteForPreview(viewer.ZplText), Encoding.UTF8.GetString(first));
        history.Close();

        d.PrintLogs.Record("Designer", path, "tcp:127.0.0.1:9", 3, "^XA^FDnot kept^FS^XZ", keepZpl: false);
        history = new PrintLogWindow(d);
        _ = history.ShowDialog(window);
        Pump(200);
        entries = history.FindControl<ListBox>("EntriesList")!;
        entries.SelectedIndex = 0;
        Pump();
        check("a job whose ZPL was not kept cannot be reprinted from the file",
            history.FindControl<Button>("ReprintButton")!.IsEnabled, false);
        history.Close();
        Pump();

        CheckFieldEscapes(vm, dir, check);
    }

    private static void CheckFieldEscapes(MainViewModel vm, string dir, Action<string, object?, object?> check)
    {
        var viewer = vm.Viewer;
        viewer.LoadZpl("^XA^FH_^FD##LOT##^FS^FH|^FVLOT|##TAIL##^FS^XZ");
        viewer.LoadCsvText("LOT;TAIL\nLOTE_41;41\n");
        const string expected = "^XA^FH_^FDLOTE_5F41^FS^FH|^FVLOT|7C41^FS^XZ";
        check("Viewer previews literal data at both indicator boundaries", viewer.SubstituteForPreview(viewer.ZplText), expected);
        byte[] sent = Receive(viewer.NetworkPrinter, () => ReviewAndSend(viewer));
        check("Viewer sends literal data at both indicator boundaries", Encoding.UTF8.GetString(sent), expected);
        string saved = Path.Combine(dir, "template.zpl");
        Wait(viewer.SaveFileAsync(saved));
        check("saving after a send leaves the template intact", File.ReadAllText(saved),
            "^XA^FH_^FD##LOT##^FS^FH|^FVLOT|##TAIL##^FS^XZ");

        var designer = vm.Designer;
        vm.SelectedTab = MainViewModel.DesignerTab;
        LabelDocument label = Label("##PRODUTO##", copies: 1);
        label.Elements[0].FieldHexIndicator = '_';
        label.Elements[1].FieldHexIndicator = '|';
        string project = Path.Combine(dir, "literal.lfl");
        File.WriteAllText(project, LabelDocumentJson.Serialize(label));
        designer.OpenLabelFile(project);
        designer.LoadCsvText("PRODUTO;PESO\nLOTE_41;LOTE|41\n");
        designer.IsTestPrint = true;
        Pump(300);
        sent = Receive(designer.NetworkPrinter, () => designer.PrintCommand.ExecuteAsync(null));
        string stamped = Encoding.UTF8.GetString(sent);
        check("Designer test print protects a literal underscore", stamped.Contains("^FH_^FDLOTE_5F41^FS", StringComparison.Ordinal), true);
        check("Designer test print protects a custom indicator", stamped.Contains("^FH|^FDLOTE|7C41^FS", StringComparison.Ordinal), true);
        check("test print keeps the stamp", stamped.Contains("^FDTEST^FS", StringComparison.Ordinal), true);
        PrintLogEntry entry = designer.PrintLogs.ReadEntries()[0];
        check("the retained test job matches the receiver", designer.PrintLogs.ReadJob(entry)?.SequenceEqual(sent), true);
        designer.IsTestPrint = false;
        check("a normal print keeps the original indicator and marker",
            designer.BuildPrintJob().Zpl.Contains("^FH_^FD##PRODUTO##^FS", StringComparison.Ordinal), true);
    }

    private static Task ReviewAndSend(ViewerViewModel viewer)
    {
        viewer.RefreshPrintSummary();
        return viewer.PrintCommand.ExecuteAsync(null);
    }

    private static void CheckViewerReview(MainWindow window, ViewerViewModel viewer, PrintLogStore log,
        string dir, Action<string, object?, object?> check)
    {
        const string first = "^XA^FD##LOT##^FS^PQ2^XZ";
        const string second = "^XA^FD##CITY##^FS^PQ5^XZ";
        const string rows = "LOT;CITY\nA;Pillar\nB;Park\n";
        string next = Path.Combine(dir, "next.zpl");
        File.WriteAllText(next, second);
        viewer.LoadZpl(first);
        viewer.LoadCsvText(rows);
        viewer.NextCsvRecordCommand.Execute(null);
        viewer.OpenFile(Path.Combine(dir, "missing.zpl"));
        check("failed open keeps the current record", viewer.SubstituteForPreview(viewer.ZplText), "^XA^FDB^FS^PQ2^XZ");
        viewer.OpenFile(next);
        check("opening a compatible file does not silently inherit a CSV", viewer.HasCsvLoaded, false);
        viewer.LoadCsvText(rows);
        viewer.OpenFromDesigner(first, 100, 50, 8, "handoff.lfl");
        check("a Designer handoff starts with its own data context", viewer.HasCsvLoaded, false);

        viewer.LoadCsvText(rows, "lots.csv");
        viewer.NextCsvRecordCommand.Execute(null);
        viewer.ReuseCsv = true;
        viewer.OpenFile(next);
        check("compatible reuse keeps the chosen record", viewer.SubstituteForPreview(second), "^XA^FDPark^FS^PQ5^XZ");
        viewer.LoadZpl(first + "^XA^FD##OTHER##^FS^XZ");
        check("incompatible reuse in a later format detaches the CSV and its preference",
            (viewer.HasCsvLoaded, viewer.ReuseCsv), (false, false));
        viewer.LoadCsvText(rows);
        viewer.ReuseCsv = true;
        viewer.LoadZpl("^XA^FDstatic^FS^XZ");
        check("a job without fields cannot inherit a pinned CSV", viewer.HasCsvLoaded, false);
        viewer.LoadZpl(first);
        viewer.LoadCsvText(rows);
        viewer.ReuseCsv = true;
        byte[] capture = Encoding.UTF8.GetBytes("\uFEFF" + first);
        viewer.LoadCapturedJob(new CapturedPrintJob("raw", DateTimeOffset.UtcNow, "test", capture.Length, capture));
        Pump(350);
        var view = window.GetVisualDescendants().OfType<ViewerView>().Single();
        var editor = view.FindControl<AvaloniaEdit.TextEditor>("ZplEditor")!;
        check("the received editor is read-only and CSV is disabled",
            editor.IsReadOnly && !view.FindControl<Button>("ViewerDataButton")!.IsEffectivelyEnabled, true);
        check("a capture drops the active CSV", viewer.HasCsvLoaded, false);
        check("a capture previews marker syntax literally", viewer.SubstituteForPreview(viewer.ZplText), first);
        check("a capture refuses implicit template mode", viewer.LoadCsvText(rows), false);
        byte[] received = Receive(viewer.NetworkPrinter, () => ReviewAndSend(viewer));
        check("resending a capture preserves the exact bytes including its BOM", received.SequenceEqual(capture), true);
        string saved = Path.Combine(dir, "saved-capture.zpl");
        Wait(viewer.SaveFileAsync(saved));
        check("saving a capture preserves its original bytes", File.ReadAllBytes(saved).SequenceEqual(capture), true);
        viewer.EditReceivedCopyCommand.Execute(null);
        Pump(300);
        check("an editable copy has no original path or stale CSV",
            !editor.IsReadOnly && viewer.OpenedFilePath is null && !viewer.HasCsvLoaded && !viewer.IsReceivedJob, true);
        check("an editable copy opts back into substitution", viewer.LoadCsvText(rows)
            && viewer.SubstituteForPreview(first) == "^XA^FDA^FS^PQ2^XZ", true);
        Wait(viewer.SaveFileAsync(saved));
        check("editing a copy keeps the saved capture protected", File.ReadAllBytes(saved).SequenceEqual(capture), true);
        viewer.LoadZpl(second);
        viewer.LoadCsvText(rows);
        viewer.LoadPrintedJob(Encoding.UTF8.GetBytes(first), "history.zpl");
        check("history drops the active CSV", viewer.HasCsvLoaded, false);
        check("history never substitutes samples", viewer.SubstituteForPreview(viewer.ZplText), first);

        viewer.LoadZpl(first + second);
        viewer.LoadCsvText("LOT\nA\n");
        int before = log.ReadEntries().Count;
        check("a missing column in the second format blocks the whole send", SendsNothing(viewer), true);
        check("the warning names the missing column", viewer.PrintWarningText.Contains("CITY", StringComparison.Ordinal), true);
        check("blocked work leaves the log unchanged", log.ReadEntries().Count == before, true);
        check("a missing column is never filled with a sample in preview",
            viewer.SubstituteForPreview(viewer.ZplText).Contains("123456789012", StringComparison.Ordinal), false);
        viewer.LoadCsvText("LOT;CITY\nA;\nB;Park\n");
        received = Receive(viewer.NetworkPrinter, () => ReviewAndSend(viewer));
        check("an empty cell stays empty in the transmitted job", Encoding.UTF8.GetString(received),
            "^XA^FDA^FS^PQ2^XZ^XA^FD^FS^PQ5^XZ");
        check("the review shows source, record and empty column",
            viewer.PrintSourceText.Contains("data.csv") && viewer.PrintSourceText.Contains("Record 1 / 2")
            && viewer.PrintSourceText.Contains("Empty cells (CITY)"), true);
        check("the receiver got the reviewed ZPL", viewer.ReviewedZpl, Encoding.UTF8.GetString(received));
        check("the review and history agree on the address and byte count",
            viewer.PrintScopeText.Contains(log.ReadEntries()[0].Printer)
            && viewer.PrintScopeText.Contains($"{received.Length} bytes"), true);
        check("changing the row invalidates the review", SendsNothing(viewer, () => viewer.NextCsvRecordCommand.Execute(null)), true);
        check("changing the destination invalidates the review", SendsNothing(viewer, () =>
        {
            decimal port = viewer.NetworkPrinter.Port;
            viewer.NetworkPrinter.Port = 1;
            viewer.NetworkPrinter.Port = port;
        }), true);
        check("changing the ZPL invalidates the review", SendsNothing(viewer, () => viewer.ZplText += "\n"), true);
        check("changing the selected format invalidates the review", SendsNothing(viewer, () => viewer.SelectedLabelIndex = 1), true);
        viewer.ClearCsvCommand.Execute(null);
        check("sample data requires an explicit choice before printing", SendsNothing(viewer), true);
        received = Receive(viewer.NetworkPrinter, () =>
        {
            viewer.RefreshPrintSummary();
            viewer.AllowSamplePrint = true;
            return viewer.PrintCommand.ExecuteAsync(null);
        });
        check("confirmed sample values are sent for both formats", Encoding.UTF8.GetString(received),
            "^XA^FD123456789012^FS^PQ2^XZ^XA^FD123456789012^FS^PQ5^XZ\n");
        check("the sample choice lasts one send", viewer.AllowSamplePrint, false);
        viewer.LoadZpl("^XA^FD##@Plant.City(CODE)##^FS^XZ");
        viewer.LoadCsvText("Plant.City\nHarbor\n");
        check("a script field accepts its supported short header",
            viewer.SubstituteForPreview(viewer.ZplText), "^XA^FDHarbor^FS^XZ");
        const string uncertain = "^XA^FD##LITERAL##^FS^PQ##COUNT##^XZ";
        byte[] original = Encoding.UTF8.GetBytes(uncertain);
        viewer.LoadPrintedJob(original, "unknown.zpl");
        original[0] = 0;
        received = Receive(viewer.NetworkPrinter, () => ReviewAndSend(viewer));
        check("history takes its own copy of an unresolved job", Encoding.UTF8.GetString(received), uncertain);
        check("an unresolved quantity stays unknown in review and history",
            viewer.PrintTotalText.Contains("unknown", StringComparison.OrdinalIgnoreCase)
            && log.ReadEntries()[0].CopiesDisplay == "x?", true);
        viewer.LoadZpl(first);
    }

    private static void CheckInterruptedPrints(DesignerViewModel designer, PrintLogWindow history,
        ListBox entries, PrintLogEntry original, Action<string, object?, object?> check)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var uncheckedPrinter = new NetworkPrinterViewModel((_, _, _) =>
            Task.FromException(new UncertainPrintException(new IOException("Connection reset during write"))))
        {
            Host = "127.0.0.1",
            CheckBeforeSending = false,
        };
        Task<PrintDelivery> interrupted = uncheckedPrinter.SendAsync("^XA^XZ"u8.ToArray());
        Wait(interrupted);
        check("an interrupted unchecked send may have printed", interrupted.Result, PrintDelivery.Uncertain);
        check("the operator is warned before retrying", uncheckedPrinter.StatusText.Contains("before resending"), true);

        // Hold the first ~HS query open while a different history entry is selected.
        using var reprint = new TcpListener(IPAddress.Loopback, int.Parse(original.Printer.Split(':')[^1]));
        reprint.Start();
        designer.NetworkPrinter.CheckBeforeSending = true;
        entries.SelectedItem = entries.Items.OfType<PrintLogEntry>().Single(e => e.TimestampUtc == original.TimestampUtc);
        Click(history, "ReprintButton");
        Task<TcpClient> first = reprint.AcceptTcpClientAsync(deadline.Token).AsTask();
        Wait(first);
        using (TcpClient client = first.Result)
        {
            Wait(client.GetStream().ReadExactlyAsync(new byte[3], deadline.Token).AsTask());
            entries.SelectedItem = entries.Items.OfType<PrintLogEntry>().First(e => e.TimestampUtc != original.TimestampUtc);
            check("a selection change cannot enable a second reprint",
                history.FindControl<Button>("ReprintButton")!.IsEnabled, false);
            Task<string> duplicate = designer.ReprintLogEntryAsync(original);
            Pump(80);
            check("reprint rejects an overlapping call before opening another socket",
                duplicate.IsCompletedSuccessfully && !reprint.Pending(), true);
            if (reprint.Pending()) reprint.AcceptTcpClient().Dispose();
            Wait(duplicate);
        }
        PumpUntil(() => !history.FindControl<TextBlock>("StatusLabel")!.Text!.StartsWith("Reprinting", StringComparison.Ordinal));
        designer.NetworkPrinter.CheckBeforeSending = false;
    }

    private static bool SendsNothing(ViewerViewModel viewer, Action? change = null)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        viewer.NetworkPrinter.Host = "127.0.0.1";
        viewer.NetworkPrinter.Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        viewer.NetworkPrinter.CheckBeforeSending = false;
        viewer.RefreshPrintSummary();
        change?.Invoke();
        Wait(viewer.PrintCommand.ExecuteAsync(null));
        return !listener.Pending();
    }

    /// <summary>The buttons, check boxes and status that do not show all of their text.</summary>
    private static string Clipped(Window window) => string.Join("; ", window.GetVisualDescendants().OfType<Control>()
        .Where(c => c.IsEffectivelyVisible && c is Button or CheckBox or TextBlock { Name: "StatusLabel" })
        .Where(c => c.TranslatePoint(default, window) is not { } at || at.X < 0 || at.Y < 0
            || at.X + c.Bounds.Width > window.Bounds.Width || at.Y + c.Bounds.Height > window.Bounds.Height
            || (c is TextBlock && c.Bounds.Width < 120))
        .Select(c => $"{c.Name ?? c.GetType().Name} {c.Bounds}"));

    private static LabelDocument Label(string text, int copies)
    {
        var label = new LabelDocument { WidthMm = 100, HeightMm = 50, Dpmm = 8, TextEncoding = TextEncodingMode.Legacy850 };
        label.Print.Copies = copies;
        label.Elements.Add(new TextElement { X = 20, Y = 20, Text = text, FontHeightDots = 30 });
        label.Elements.Add(new TextElement { X = 20, Y = 80, Text = "##@SET_PRINTER(1)####PESO##", FontHeightDots = 30 });
        label.SampleValues["PRODUTO"] = "Picanha Grão";
        return label;
    }

    private static string FlyoutText(MainWindow window, string name)
    {
        var button = window.GetVisualDescendants().OfType<Button>()
            .Single(b => b.IsEffectivelyVisible && Equals(b.Content, "Print..."));
        var flyout = (Flyout)button.Flyout!;
        flyout.ShowAt(button);
        Pump();
        string text = ((Control)flyout.Content!).GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(t => t.Name == name && t.IsEffectivelyVisible)?.Text ?? "(not shown)";
        flyout.Hide();
        Pump();
        return text;
    }

    /// <summary>Everything a printer that never answers is sent by <paramref name="print"/>.</summary>
    private static byte[] Receive(NetworkPrinterViewModel printer, Func<Task> print, string? target = null)
    {
        int port = target is null ? 0 : int.Parse(target[(target.LastIndexOf(':') + 1)..]);
        using var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        printer.Host = "127.0.0.1";
        printer.Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        printer.CheckBeforeSending = false;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Task<byte[]> receive = Task.Run(async () =>
        {
            try
            {
                using TcpClient client = await listener.AcceptTcpClientAsync(deadline.Token);
                using var payload = new MemoryStream();
                await client.GetStream().CopyToAsync(payload, deadline.Token);
                return payload.ToArray();
            }
            catch (OperationCanceledException)
            {
                return [];
            }
        });
        Wait(print());
        Wait(receive);
        Pump();
        return receive.Result;
    }

    private static void Click(Window window, string button) =>
        window.FindControl<Button>(button)?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static Task PumpUntil(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(3))
        {
            Pump(20);
        }

        return Task.CompletedTask;
    }

    private static void Wait(Task task)
    {
        var timer = Stopwatch.StartNew();
        while (!task.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(15))
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        task.GetAwaiter().GetResult();
    }

    private static void Pump(int milliseconds = 100)
    {
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < milliseconds)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
    }
}
