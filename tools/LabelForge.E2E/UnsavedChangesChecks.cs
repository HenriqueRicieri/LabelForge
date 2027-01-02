using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using LabelForge.App.ViewModels;
using LabelForge.App.Views;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Printing;

/// <summary>
/// Unsaved work is asked about before anything replaces or closes it, and the window title
/// says which label is open and whether it has changes.
///
/// Runs in a window of its own with its own scratch stores, because the point is to close
/// that window, and closing the harness's main window would end the rest of the pass. The
/// prompt is found the way a user meets it: as a window owned by the editor, opened by the
/// same key or menu item a person would use.
/// </summary>
internal static class UnsavedChangesChecks
{
    private const string TwoLabels =
        "^XA^FO20,20^A0N,30,30^FDfirst^FS^XZ\n^XA^FO20,20^A0N,30,30^FDsecond^FS^XZ\n";

    public static void Run(string scratch, Action<string, object?, object?> check)
    {
        string dir = Path.Combine(scratch, "unsaved-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string recovery = Path.Combine(dir, "recovery");

        var captures = new VirtualPrinterStore(Path.Combine(dir, "captures"));
        byte[] raw = ZplTextFile.ToBytes("^XA^FDcapture^FS^XZ");
        captures.Save(new CapturedPrintJob("test", DateTimeOffset.UtcNow, "localhost", raw.Length, raw));
        MainViewModel NewShell(string session) => new(
            new LabelForge.Core.Media.UserMediaStore(Path.Combine(dir, "media.json")),
            new LabelForge.Core.Fields.FieldCatalogStore(Path.Combine(dir, "fields.json")),
            new RecoveryStore(recovery, session),
            () => new LabelForge.Core.Rendering.BinaryKitsRenderer(),
            new LabelForge.Core.Settings.UserSettingsStore(Path.Combine(dir, "settings.json")),
            recentFilesPath: Path.Combine(dir, "recent.json"),
            userPrinterStore: new LabelForge.Core.Printers.UserPrinterStore(Path.Combine(dir, "printers.json")),
            virtualPrinterStore: captures,
            printLogStore: new PrintLogStore(Path.Combine(dir, "log.jsonl")));

        var vm = NewShell("unsaved");
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        E2EPump.Pump(400);
        DesignerViewModel d = vm.Designer;

        d.NewDocumentCommand.Execute(null);
        E2EPump.Pump(300);
        check("unsaved: a new label is titled Untitled", window.Title, "Untitled - LabelForge");

        AddText(d, "keep me");
        check("unsaved: an edit marks the title", window.Title, "Untitled* - LabelForge");

        // Ctrl+N is how most people reach New; the menu item runs the same handler.
        Press(window, Avalonia.Input.Key.N, RawInputModifiers.Control, PhysicalKey.N, "n");
        Window? prompt = Prompt(window);
        check("unsaved: Ctrl+N on unsaved work asks first", prompt is not null, true);
        check("unsaved: the question names the label",
            Text(prompt, "QuestionText"), "Save changes to Untitled?");
        check("unsaved: nothing is replaced while it asks", d.Document.Elements.Count, 1);

        if (prompt is not null)
        {
            Press(prompt, Avalonia.Input.Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        }

        check("unsaved: Escape cancels the question", Prompt(window) is null, true);
        check("unsaved: Cancel keeps the work", d.Document.Elements.Count, 1);
        check("unsaved: Cancel keeps the title marked", window.Title, "Untitled* - LabelForge");

        Press(window, Avalonia.Input.Key.N, RawInputModifiers.Control, PhysicalKey.N, "n");
        Click(Prompt(window), "DontSaveButton");
        check("unsaved: Don't Save goes ahead with New", d.Document.Elements.Count, 0);
        check("unsaved: the new label starts unmarked", window.Title, "Untitled - LabelForge");

        // Saving to a known path: Ctrl+S writes it and the title follows the file.
        string path = Path.Combine(dir, "saved-check.lfl");
        AddText(d, "saved text");
        d.CurrentFilePath = path;
        Press(window, Avalonia.Input.Key.S, RawInputModifiers.Control, PhysicalKey.S, "s");

        // The write is asynchronous; a slow machine (CI) can still hold the file open after
        // a fixed pump, so wait for the save to land, which is when the label turns clean.
        PumpUntil(() => !d.IsDirty, 5000);
        check("unsaved: Ctrl+S writes the label",
            File.Exists(path) && File.ReadAllText(path).Contains("saved text"), true);
        check("unsaved: saving clears the mark", window.Title, "saved-check.lfl - LabelForge");

        AddText(d, "undone later");
        check("unsaved: an edit after saving marks it again", window.Title, "saved-check.lfl* - LabelForge");
        d.UndoCommand.Execute(null);
        E2EPump.Pump(300);
        check("unsaved: undoing back to the saved label clears the mark",
            window.Title, "saved-check.lfl - LabelForge");
        check("unsaved: an unmodified label opens New without asking",
            NewWithoutPrompt(window, d), true);

        // A save that fails says so first, ahead of a standing warning, and the message
        // outlives the render that follows instead of being wiped by it.
        string readOnly = Path.Combine(dir, "read-only.lfl");
        File.WriteAllText(readOnly, "previous");
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        var parked = new TextElement
        {
            X = d.Document.WidthDots + 40, Y = 20, Text = "parked", FontHeightDots = 30,
        };
        d.Document.Elements.Add(parked);
        d.NotifyDocumentEdited();
        E2EPump.Pump(600);
        check("unsaved: a standing warning is showing", string.IsNullOrEmpty(d.PlacementWarning), false);
        d.CurrentFilePath = readOnly;
        Press(window, Avalonia.Input.Key.S, RawInputModifiers.Control, PhysicalKey.S, "s");
        PumpUntil(() => d.StatusText.StartsWith("Could not save", StringComparison.Ordinal), 5000);
        check("unsaved: a failed save leads the status bar",
            d.WorkspaceStatus.StartsWith("Could not save", StringComparison.Ordinal), true);
        d.WidthMm = 100;
        d.WidthMm = 120;
        Press(window, Avalonia.Input.Key.S, RawInputModifiers.Control, PhysicalKey.S, "s");
        E2EPump.Pump(800);
        check("unsaved: a failed save survives the render after it",
            d.WorkspaceStatus.StartsWith("Could not save", StringComparison.Ordinal), true);
        check("unsaved: a failed save leaves the old file", File.ReadAllText(readOnly), "previous");
        check("unsaved: a failed save keeps the label marked", d.IsDirty, true);
        File.SetAttributes(readOnly, FileAttributes.Normal);
        d.WidthMm = 100;
        d.Document.Elements.Remove(parked);
        d.NotifyDocumentEdited();
        E2EPump.Pump(300);

        // Save in the question itself, the default button: it writes the label and the
        // action goes ahead. A Save that fails must not go ahead, or the work it was meant
        // to keep is replaced anyway.
        string viaPrompt = Path.Combine(dir, "via-prompt.lfl");
        d.CurrentFilePath = viaPrompt;
        AddText(d, "saved from the question");
        Press(window, Avalonia.Input.Key.N, RawInputModifiers.Control, PhysicalKey.N, "n");
        E2EPump.Pump(200);
        Click(Prompt(window), "SaveButton");
        PumpUntil(() => d.Document.Elements.Count == 0, 5000);
        check("unsaved: Save in the question writes the label",
            File.Exists(viaPrompt) && File.ReadAllText(viaPrompt).Contains("saved from the question"), true);
        check("unsaved: Save in the question then goes ahead with New", d.Document.Elements.Count, 0);

        AddText(d, "must survive");
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        d.CurrentFilePath = readOnly;
        Press(window, Avalonia.Input.Key.N, RawInputModifiers.Control, PhysicalKey.N, "n");
        E2EPump.Pump(200);
        Click(Prompt(window), "SaveButton");
        PumpUntil(() => d.StatusText.StartsWith("Could not save", StringComparison.Ordinal), 5000);
        E2EPump.Pump(300);
        check("unsaved: a Save that fails does not go ahead",
            d.Document.Elements.OfType<TextElement>().Any(t => t.Text == "must survive"), true);
        check("unsaved: a Save that fails says why",
            d.WorkspaceStatus.StartsWith("Could not save", StringComparison.Ordinal), true);
        File.SetAttributes(readOnly, FileAttributes.Normal);

        // The other ways of replacing the label: Open Recent and another label of an
        // imported file. Both have to ask, and Cancel has to leave everything as it was.
        d.OpenLabelFile(path);
        E2EPump.Pump(300);
        AddText(d, "recent guard");
        var recent = window.GetVisualDescendants().OfType<DesignerView>().Single()
            .FindControl<MenuItem>("RecentMenu")!.Items.OfType<MenuItem>().First();
        recent.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        E2EPump.Pump(200);
        check("unsaved: Open Recent asks first", Prompt(window) is not null, true);
        Click(Prompt(window), "CancelButton");
        check("unsaved: Cancel keeps the label Open Recent would replace",
            d.Document.Elements.Count, 2);

        d.ImportZplDocument(TwoLabels, "two-labels.zpl");
        E2EPump.Pump(300);
        AddText(d, "picker guard");
        var picker = window.GetVisualDescendants().OfType<ComboBox>()
            .Single(c => c.Name == "ImportedBlockPicker");
        var first = d.SelectedImportedBlock;
        picker.SelectedIndex = 1;
        E2EPump.Pump(200);
        check("unsaved: picking another imported label asks first", Prompt(window) is not null, true);
        Click(Prompt(window), "CancelButton");
        check("unsaved: Cancel keeps the imported label on the canvas",
            ReferenceEquals(d.SelectedImportedBlock, first) && d.Document.Elements.Count == 2, true);
        check("unsaved: Cancel puts the picker back", ReferenceEquals(picker.SelectedItem, first), true);

        // The strip naming the imported file belongs to that file. Moving on to another
        // label lets go of it, or picking a block there would re-import the old file over
        // whatever is open now.
        d.NewDocumentCommand.Execute(null);
        E2EPump.Pump(200);
        check("unsaved: a new label lets go of the imported file",
            d.HasImportedBlocks || d.ImportedFrom.Length > 0, false);
        d.ImportZplDocument(TwoLabels, "two-labels.zpl");
        E2EPump.Pump(200);
        d.OpenLabelFile(path);
        E2EPump.Pump(200);
        check("unsaved: opening a label lets go of the imported file",
            d.HasImportedBlocks || d.ImportedFrom.Length > 0, false);
        d.ImportZplDocument(TwoLabels, "two-labels.zpl");
        E2EPump.Pump(200);
        check("unsaved: an import still offers its other labels", d.HasImportedBlocks, true);
        AddText(d, "picker guard");

        // The title follows the tab on show.
        vm.SelectedTab = MainViewModel.ViewerTab;
        E2EPump.Pump(200);
        check("unsaved: the viewer's sample leaves the title plain", window.Title, "LabelForge");
        string zpl = Path.Combine(dir, "viewer-check.zpl");
        File.WriteAllText(zpl, TwoLabels);
        vm.Viewer.OpenFile(zpl);
        E2EPump.Pump(200);
        check("unsaved: the viewer names its file", window.Title, "viewer-check.zpl - LabelForge");

        var viewer = vm.Viewer;
        viewer.LoadZplRead(ZplTextFile.Read(raw));
        check("unsaved: a stream detaches the previous save path", viewer.OpenedFilePath is null, true);
        viewer.OpenFile(zpl);
        string edited = TwoLabels + " ";
        viewer.ZplText = edited;
        check("unsaved: viewer edit marks the title", window.Title, "viewer-check.zpl* - LabelForge");
        viewer.ZplText = TwoLabels;
        check("unsaved: reverting clears the mark", window.Title, "viewer-check.zpl - LabelForge");
        viewer.ZplText = edited;
        E2EPump.Pump(350);
        viewer.SelectedLabelIndex = 1;
        viewer.LoadCsvText("LOT\nA\nB\n", "before-cancel.csv");
        viewer.NextCsvRecordCommand.Execute(null);
        var capture = viewer.VirtualPrinter.Captures.First();
        capture.OpenCommand.Execute(null);
        E2EPump.Pump(150);
        check("unsaved: capture asks before replacing Viewer", Prompt(window) is not null, true);
        Click(Prompt(window), "CancelButton");
        check("unsaved: cancelled capture retains the active CSV record",
            (viewer.CsvSourceName, viewer.CsvRecordLabel), ("before-cancel.csv", "Record 2 / 2"));
        check("unsaved: cancel retains text, selected block, path and disk bytes",
            viewer.ZplText == edited && viewer.SelectedLabelIndex == 1 && viewer.OpenedFilePath == zpl
            && File.ReadAllBytes(zpl).SequenceEqual(ZplTextFile.ToBytes(TwoLabels)), true);
        d.Selection.Set(d.Document.Elements.Last());
        var selected = d.SelectedElement;
        string before = d.SerializeDocument();
        viewer.ImportIntoDesignerCommand.Execute(null);
        E2EPump.Pump(150);
        check("unsaved: handoff asks before replacing Designer", Prompt(window) is not null, true);
        Click(Prompt(window), "CancelButton");
        check("unsaved: cancelled import preserves Designer selection and session",
            d.SelectedElement == selected && d.HasUnsavedChanges && d.SerializeDocument() == before
            && vm.SelectedTab == MainViewModel.ViewerTab, true);
        vm.SelectedTab = MainViewModel.DesignerTab;
        d.OpenInViewerCommand.Execute(null);
        E2EPump.Pump(150);
        check("unsaved: handoff asks before replacing Viewer", Prompt(window) is not null, true);
        Click(Prompt(window), "CancelButton");
        check("unsaved: cancelled handoff retains the Viewer edit", viewer.ZplText == edited, true);
        vm.SelectedTab = MainViewModel.ViewerTab;
        viewer.OpenFile(zpl);
        viewer.ZplText = edited;
        AddText(d, "close guard");

        d.PrintLogs.Record("Designer", path, "test", 1, TwoLabels);
        d.PrintLogs.Record("Viewer", zpl, "test", 1, TwoLabels);
        var history = new PrintLogWindow(d);
        _ = history.ShowDialog(window);
        E2EPump.Pump(200);
        var entries = history.FindControl<ListBox>("EntriesList")!;
        foreach (var entry in entries.Items.OfType<PrintLogEntry>())
        {
            entries.SelectedItem = entry;
            Click(history, "OpenButton");
            check($"unsaved: history asks about {entry.Source}", Prompt(history) is not null, true);
            Click(Prompt(history), "CancelButton");
            check($"unsaved: history Cancel retains {entry.Source} and stays open",
                history.IsVisible && viewer.ZplText == edited && d.HasUnsavedChanges, true);
        }

        history.Close();
        E2EPump.Pump(200);
        var output = new MemoryStream(new byte[512]);
        var pending = new TaskCompletionSource<Stream>();
        var write = viewer.SaveStreamAsync("copy.zpl", () => pending.Task);
        viewer.ZplText += "later";
        pending.SetResult(output);
        PumpUntil(() => write.IsCompleted, 3000);
        check("unsaved: stream truncates old bytes and saves only the snapshot",
            output.ToArray().SequenceEqual(ZplTextFile.ToBytes(edited)), true);
        check("unsaved: edit during Save As blocks replacement and detaches original",
            !write.Result && viewer.IsDirty && viewer.OpenedFilePath is null, true);
        viewer.OpenFile(zpl);
        viewer.ZplText = edited;
        using (var locked = File.Open(zpl, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            capture.OpenCommand.Execute(null);
            E2EPump.Pump(200);
            Click(Prompt(window), "SaveButton");
            PumpUntil(() => viewer.StatusText.Contains("viewer-check.zpl"), 3000);
            check("unsaved: failed save blocks capture and retains original bytes",
                viewer.IsDirty && viewer.ZplText == edited && viewer.OpenedFilePath == zpl
                && File.ReadAllBytes(zpl).SequenceEqual(ZplTextFile.ToBytes(TwoLabels)), true);
        }

        var editor = window.GetVisualDescendants().OfType<ViewerView>().Single()
            .FindControl<AvaloniaEdit.TextEditor>("ZplEditor")!;
        editor.Select(edited.IndexOf("second", StringComparison.Ordinal), 6);

        // Closing from the viewer tab still asks, in front of the label it is about.
        window.Close();
        E2EPump.Pump(300);
        check("unsaved: closing with unsaved work asks first", Prompt(window) is not null, true);
        check("unsaved: the question is asked on the Designer tab", vm.SelectedTab, MainViewModel.DesignerTab);
        Click(Prompt(window), "CancelButton");
        check("unsaved: Cancel keeps the window open", window.IsVisible, true);
        check("unsaved: Cancel restores the active editor selection", editor.SelectedText, "second");

        window.Close();
        E2EPump.Pump(300);
        Click(Prompt(window), "DontSaveButton");
        check("unsaved: closing asks about both sessions", Text(Prompt(window), "QuestionText"),
            "Save changes to viewer-check.zpl?");
        Click(Prompt(window), "CancelButton");
        check("unsaved: second cancel retains both sessions",
            window.IsVisible && d.HasUnsavedChanges && viewer.ZplText == edited, true);
        if (window.IsVisible)
        {
            window.Close();
            E2EPump.Pump(200);
            Click(Prompt(window), "DontSaveButton");
            Click(Prompt(window), "SaveButton");
            PumpUntil(() => !window.IsVisible, 5000);
        }
        check("unsaved: close saves the Viewer edit", File.ReadAllText(zpl) == edited, true);
        check("unsaved: Don't Save closes the window", window.IsVisible, false);
        d.ShutDown();
        check("unsaved: Don't Save leaves nothing to recover", Snapshots(recovery), 0);

        // Windows signing out closes without anyone to ask. The work is kept for the next
        // start instead, and arrives there marked as unsaved.
        var signOut = NewShell("signed-out");
        signOut.Designer.NewDocumentCommand.Execute(null);
        AddText(signOut.Designer, "kept for later");
        signOut.Designer.ShutDown();
        var next = NewShell("next-start");
        check("unsaved: work ended without an answer is offered next start",
            next.Designer.HasRecoveryOffer, true);
        var other = NewShell("second-window");
        check("unsaved: only one window offers a particular crash snapshot",
            other.Designer.HasRecoveryOffer, false);
        other.ShutDown();
        next.Designer.RecoverDocumentCommand.Execute(null);
        E2EPump.Pump(200);
        check("unsaved: recovered work starts marked", next.WindowTitle, "Untitled* - LabelForge");
        next.Designer.AcceptDiscard();
        next.Designer.ShutDown();
        check("unsaved: discarding recovered work leaves nothing", Snapshots(recovery), 0);

        // Recover replaces the label on the canvas, and the offer stays up while the user
        // works, so clicking it later asks first, like every other way of replacing it.
        var crashed = NewShell("crashed");
        crashed.Designer.NewDocumentCommand.Execute(null);
        AddText(crashed.Designer, "recover me");
        crashed.Designer.ShutDown();
        var restarted = NewShell("restarted");
        var restartedWindow = new MainWindow { DataContext = restarted, Width = 1200, Height = 760 };
        restartedWindow.Show();
        E2EPump.Pump(400);
        restarted.Designer.NewDocumentCommand.Execute(null);
        AddText(restarted.Designer, "typed since");
        Button recover = restartedWindow.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Name == "RecoverButton");
        recover.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        E2EPump.Pump(300);
        check("unsaved: Recover over unsaved work asks first", Prompt(restartedWindow) is not null, true);
        Click(Prompt(restartedWindow), "CancelButton");
        check("unsaved: Cancel keeps the work Recover would replace",
            restarted.Designer.Document.Elements.OfType<TextElement>().Single().Text, "typed since");
        check("unsaved: Cancel keeps the recovery offer", restarted.Designer.HasRecoveryOffer, true);
        recover.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        E2EPump.Pump(300);
        Click(Prompt(restartedWindow), "DontSaveButton");
        E2EPump.Pump(300);
        check("unsaved: Don't Save then recovers",
            restarted.Designer.Document.Elements.OfType<TextElement>().Single().Text, "recover me");
        restarted.Designer.AcceptDiscard();
        restartedWindow.Close();
        E2EPump.Pump(300);
        restarted.Designer.ShutDown();

        ViewerRecoveryChecks.Run(recovery, NewShell, check);
        CheckSourceProtection(NewShell("sources"), dir, check);
        CheckDesignerConflicts(NewShell("conflicts"), dir, check);

        const string legacy = """
            {"SchemaVersion":1,"Document":{"Elements":[
              {"$type":"barcode","Id":"9cc248e3-b66c-4673-920e-d694267fc163","Symbology":"Code128","Data":"246810","AddCheckDigit":true},
              {"$type":"barcode","Id":"8208f1ea-9926-4da5-b2e2-01623cc28dd0","Symbology":"Interleaved2of5","Data":"12345","AddCheckDigit":true}
            ]}}
            """;
        string original = Path.Combine(dir, "old.lfl");
        File.WriteAllText(original, legacy);
        using var abandoned = new RecoveryStore(recovery, "old-label");
        abandoned.Save(legacy, original);
        abandoned.Release();
        string duplicate = Path.Combine(dir, "duplicate.lfl");
        File.Copy(original, duplicate);
        CheckProjectReview(NewShell("review"), original, duplicate, legacy, Path.Combine(recovery, "review.recovery.json"), check);

        var resumed = NewShell("review-resumed").Designer;
        resumed.RecoverDocumentCommand.Execute(null);
        E2EPump.Pump(300);
        check("project: a reviewed copy survives another restart without a second decision",
            resumed.HasUnsavedChanges && resumed.CurrentFilePath is null &&
            resumed.GeneratedZpl.Contains(",N,Y^FD246810"), true);
        check("project: restarting keeps the original protected",
            !Finish(resumed.SaveToAsync(duplicate)) && File.ReadAllText(duplicate) == legacy, true);
        resumed.AcceptDiscard();
        resumed.ShutDown();

        // A directory in place of this session's file simulates a failed atomic save.
        using var previous = new RecoveryStore(recovery, "only-copy");
        previous.Save(File.ReadAllText(Path.ChangeExtension(original, ".mod10.lfl")), null);
        previous.Release();
        Directory.CreateDirectory(Path.Combine(recovery, "blocked.recovery.json"));
        var blocked = NewShell("blocked").Designer;
        blocked.RecoverDocumentCommand.Execute(null);
        E2EPump.Pump(300);
        check("project: a failed recovery handoff keeps the readable snapshot",
            blocked.HasUnsavedChanges && blocked.HasRecoveryOffer && File.Exists(previous.SnapshotPath), true);
        blocked.AcceptDiscard();
        blocked.ShutDown();
        previous.Discard(previous.SnapshotPath);

        var handoff = NewShell("handoff-fresh");
        handoff.Designer.NewDocumentCommand.Execute(null);
        E2EPump.Pump(350);
        handoff.Designer.Document.Elements.Add(new TextElement
        {
            X = 30, Y = 30, Text = "fresh handoff", FontHeightDots = 30,
        });
        handoff.Designer.NotifyDocumentEdited();
        handoff.Designer.OpenInViewerCommand.Execute(null);
        E2EPump.Pump(50);
        check("handoff: a fresh edit reaches Viewer before the preview debounce",
            handoff.Viewer.ZplText.Contains("fresh handoff", StringComparison.Ordinal), true);
        handoff.Designer.AcceptDiscard();
        handoff.Designer.ShutDown();
    }

    private static void CheckProjectReview(MainViewModel vm, string path, string duplicate, string legacy,
        string snapshotPath, Action<string, object?, object?> check)
    {
        var window = new MainWindow { DataContext = vm, Width = 1024, Height = 640 };
        window.Show();
        E2EPump.Pump(300);
        var designer = vm.Designer;
        var initial = designer.Document;
        Window? Review() => window.OwnedWindows.OfType<Code128ReviewWindow>().FirstOrDefault(w => w.IsVisible);

        check("project: non-interactive open refuses an ambiguous flag",
            !designer.OpenLabelFile(path) && ReferenceEquals(initial, designer.Document) && Review() is null, true);
        designer.RecoverDocumentCommand.Execute(null);
        E2EPump.Pump(250);
        check("project: recovery asks about Mod 10 before replacing anything",
            Review() is not null && designer.HasRecoveryOffer && ReferenceEquals(initial, designer.Document), true);
        check("project: the safe choice starts focused",
            Review()?.FindControl<Button>("CancelButton")?.IsFocused, true);
        Click(Review(), "CancelButton");
        check("project: cancelling keeps the original snapshot and current label",
            designer.HasRecoveryOffer && ReferenceEquals(initial, designer.Document), true);
        designer.RecoverDocumentCommand.Execute(null);
        E2EPump.Pump(250);
        Click(Review(), "WithoutDigitButton");
        check("project: release behavior changes only the Code 128 flag",
            designer.Document.Elements.OfType<BarcodeElement>().Select(b => b.AddCheckDigit).SequenceEqual([false, true]), true);
        check("project: reviewed recovery opens as an unsaved copy",
            designer.CurrentFilePath is null && designer.HasUnsavedChanges && !designer.HasRecoveryOffer, true);
        check("project: reviewed copy cannot replace its source",
            !Finish(designer.SaveToAsync(path)) && File.ReadAllText(path) == legacy, true);
        string copy = Path.ChangeExtension(path, ".reviewed.lfl");
        check("project: release behavior saves a compatible copy", Finish(designer.SaveToAsync(copy))
            && File.ReadAllText(copy).Contains("\"SchemaVersion\": 1"), true);
        designer.OpenRecentCommand.Execute(path);
        E2EPump.Pump(250);
        check("project: recent file prompts with the saved copy still open", Review() is not null
            && designer.CurrentFilePath == copy, true);
        Click(Review(), "WithDigitButton");
        check("project: keeping the digit opens an unsaved copy with the request intact",
            designer.CurrentFilePath is null && designer.HasUnsavedChanges && designer.GeneratedZpl.Contains(",N,Y^FD246810"), true);
        string mod10 = Path.ChangeExtension(path, ".mod10.lfl");
        check("project: Mod 10 saves a protected copy", Finish(designer.SaveToAsync(mod10))
            && File.ReadAllText(mod10).Contains("\"SchemaVersion\": 2") && File.ReadAllText(path) == legacy, true);
        check("project: a reviewed file reopens without asking",
            designer.OpenLabelFile(mod10) && Review() is null && !designer.HasUnsavedChanges, true);

        var opened = vm.OpenStartupFileAsync(new StartupFile(path, StartupFileKind.Label));
        E2EPump.Pump(250);
        if (Review() is { } fromShell)
        {
            Press(fromShell, Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        }
        check("project: Escape cancels a shell open without changing the label",
            opened.IsCompletedSuccessfully && !opened.Result && Review() is null && designer.CurrentFilePath == mod10, true);

        var fromLog = vm.OpenPrintLogFileAsync(new PrintLogEntry(DateTimeOffset.UtcNow, "Designer", path, "test", 1, 1, "test"));
        E2EPump.Pump(250);
        bool prompted = Review() is not null;
        Review()?.Close();
        E2EPump.Pump(250);
        check("project: closing the review from print history makes no choice",
            prompted && fromLog.IsCompletedSuccessfully && fromLog.Result is null && designer.CurrentFilePath == mod10, true);

        var duringEdit = designer.OpenLabelFileAsync(path);
        E2EPump.Pump(250);
        AddText(designer, "edit while reviewing");
        Click(Review(), "WithoutDigitButton");
        check("project: a delayed decision never replaces a newer edit",
            duringEdit.IsCompletedSuccessfully && duringEdit.Result is null && designer.CurrentFilePath == mod10 &&
            designer.GeneratedZpl.Contains("edit while reviewing"), true);

        var again = designer.OpenLabelFileAsync(path);
        E2EPump.Pump(250);
        Click(Review(), "WithDigitButton");
        check("project: an explicit choice is required again for the unchanged original",
            again.IsCompletedSuccessfully && again.Result == true, true);

        // A crash can interrupt the session before shutdown takes its final snapshot.
        bool Protects(string source) => File.Exists(snapshotPath) &&
            JsonSerializer.Deserialize<RecoverySnapshot>(File.ReadAllText(snapshotPath))?.ProtectedInputs is [var input]
            && input == source;
        PumpUntil(() => Protects(path), 3000);
        check("project: the running session protects the reviewed source", Protects(path), true);
        var second = designer.OpenLabelFileAsync(duplicate);
        E2EPump.Pump(250);
        Click(Review(), "WithDigitButton");
        PumpUntil(() => Protects(duplicate), 3000);
        check("project: identical documents keep the latest source after a crash",
            second.IsCompletedSuccessfully && second.Result == true && Protects(duplicate), true);
        designer.ShutDown();
        window.Close();
        E2EPump.Pump(200);
        Click(Prompt(window), "DontSaveButton");
    }

    private static void CheckSourceProtection(MainViewModel vm, string dir, Action<string, object?, object?> check)
    {
        var window = new MainWindow { DataContext = vm, Width = 1100, Height = 720 };
        window.Show();
        vm.SelectedTab = MainViewModel.ViewerTab;
        E2EPump.Pump(300);
        var viewer = vm.Viewer;
        var designer = vm.Designer;
        string source = Path.Combine(dir, "original.zpl");
        string copy = Path.Combine(dir, "copy.zpl");
        const string original = "^XA^CI28^FO1,2^FDcafé^FS^FO1,2^FDcafé^FS^ZZunknown^XZ\n" + TwoLabels;
        const string edited = original + " ";
        string external = original.Replace("first", "other", StringComparison.Ordinal);
        File.WriteAllText(source, original);
        DateTime stamp = File.GetLastWriteTimeUtc(source);
        viewer.OpenFile(source);
        viewer.ZplText = edited;
        File.WriteAllText(source, external);
        File.SetLastWriteTimeUtc(source, stamp);
        Press(window, Key.S, RawInputModifiers.Control, PhysicalKey.S, "s");
        PumpUntil(() => Prompt(window) is not null || !viewer.IsDirty, 3000);
        check("sources: Save detects same-length changes even at the same timestamp",
            Prompt(window) is not null && File.ReadAllText(source) == external, true);
        Click(Prompt(window), "CancelButton");
        check("sources: cancelling a conflict preserves both versions",
            viewer.IsDirty && viewer.ZplText == edited && File.ReadAllText(source) == external, true);
        Press(window, Key.S, RawInputModifiers.Control, PhysicalKey.S, "s");
        PumpUntil(() => Prompt(window) is not null || !viewer.IsDirty, 3000);
        Click(Prompt(window), "DontSaveButton");
        check("sources: reload reads the external version and resets the baseline",
            !viewer.IsDirty && viewer.ZplText == external && viewer.OpenedFilePath == source, true);

        viewer.ZplText = edited;
        File.WriteAllText(source, original);
        check("sources: a conflicting direct save is refused",
            !Finish(viewer.SaveFileAsync(source)) && viewer.IsDirty && File.ReadAllText(source) == original, true);
        check("sources: a separate copy retains every block, duplicate field, accent and unknown command",
            Finish(viewer.SaveFileAsync(copy)) && File.ReadAllBytes(copy).SequenceEqual(ZplTextFile.ToBytes(edited))
            && viewer.OpenedFilePath == copy && File.ReadAllText(source) == original, true);
        check("sources: Save As remembers the conflicting source",
            !Finish(viewer.SaveFileAsync(source)) && File.ReadAllText(source) == original, true);
        viewer.ZplText = original;
        check("sources: a normal save updates the copy", Finish(viewer.SaveFileAsync(copy))
            && File.ReadAllText(copy) == original, true);
        viewer.ZplText = external;
        check("sources: the next save uses the last successful write", Finish(viewer.SaveFileAsync(copy))
            && File.ReadAllText(copy) == external, true);
        File.Delete(copy);
        viewer.ZplText = edited;
        check("sources: a deleted file is not silently recreated",
            !Finish(viewer.SaveFileAsync(copy)) && !File.Exists(copy) && viewer.IsDirty, true);

        File.WriteAllBytes(source, System.Text.Encoding.Latin1.GetBytes("^XA^FDcafé^FS^XZ"));
        viewer.OpenFile(source);
        viewer.ZplText = "^XA^FDação^FS^XZ";
        check("sources: Latin-1 edits that fit still save in place", Finish(viewer.SaveFileAsync(source))
            && File.ReadAllBytes(source).SequenceEqual(System.Text.Encoding.Latin1.GetBytes(viewer.ZplText)), true);

        foreach (var (name, bytes) in new (string, byte[])[]
        {
            ("BOM", [0xef, 0xbb, 0xbf, .. ZplTextFile.ToBytes(original)]),
            ("UTF-16", [0xff, 0xfe, .. System.Text.Encoding.Unicode.GetBytes(original)]),
            ("Latin-1", System.Text.Encoding.Latin1.GetBytes("^XA^FDcafé^FS^XZ")),
        })
        {
            File.WriteAllBytes(source, bytes);
            viewer.OpenFile(source);
            viewer.ZplText += "^XA^CI28^FD€^FS^XZ";
            check($"sources: {name} conversion requires a new destination", !Finish(viewer.SaveFileAsync(source))
                && viewer.IsDirty && File.ReadAllBytes(source).SequenceEqual(bytes), true);
            check($"sources: {name} conversion can save a UTF-8 copy", Finish(viewer.SaveFileAsync(copy))
                && File.ReadAllBytes(copy).SequenceEqual(ZplTextFile.ToBytes(viewer.ZplText)), true);
        }

        File.WriteAllText(source, original);
        viewer.OpenFile(source);
        string csv = Path.Combine(dir, "input.csv");
        File.WriteAllText(csv, "NAME\nMilk\n");
        viewer.LoadCsvFile(csv);
        check("sources: Viewer cannot save over the data file",
            !Finish(viewer.SaveFileAsync(csv)) && File.ReadAllText(csv) == "NAME\nMilk\n", true);
        viewer.OpenFile(source);
        viewer.ImportIntoDesignerCommand.Execute(null);
        E2EPump.Pump(300);
        designer.SelectedImportedBlock = designer.ImportedBlocks.Last();
        check("sources: saving a selected format cannot replace the imported original",
            !Finish(designer.SaveToAsync(source)) && File.ReadAllText(source) == original, true);
        designer.CloseImportedFileCommand.Execute(null);
        bool RefusesExport(DocumentSources sources, string destination)
        {
            byte[] before = File.ReadAllBytes(destination);
            var task = sources.WriteExportAsync(destination, ZplTextFile.ToBytes(designer.GeneratedZpl));
            PumpUntil(() => task.IsCompleted, 5000);
            return task.Exception?.GetBaseException() is IOException
                && File.ReadAllBytes(destination).SequenceEqual(before);
        }
        check("sources: hiding the block picker still protects the original on export",
            RefusesExport(designer.Sources, source), true);
        designer.LoadCsvFile(csv);
        check("sources: exported templates cannot replace the CSV", RefusesExport(designer.Sources, csv), true);
        var export = designer.Sources.WriteExportAsync(copy, ZplTextFile.ToBytes(designer.GeneratedZpl));
        PumpUntil(() => export.IsCompleted, 5000);
        check("sources: export to a separate path writes the selected format", export.IsCompletedSuccessfully
            && File.ReadAllText(copy) == designer.GeneratedZpl && File.ReadAllText(source) == original, true);
        File.WriteAllText(source, original);
        string native = Path.Combine(dir, "import.lfl");
        check("sources: the selected format can save as a project", Finish(designer.SaveToAsync(native)), true);
        byte[] project = File.ReadAllBytes(native);
        check("sources: export cannot replace the active project", RefusesExport(designer.Sources, native), true);
        designer.OpenInViewerCommand.Execute(null);
        E2EPump.Pump(300);
        check("sources: a round trip between editors keeps the original protected",
            !Finish(viewer.SaveFileAsync(source)) && File.ReadAllText(source) == original, true);
        check("sources: generated ZPL cannot replace its native project",
            !Finish(viewer.SaveFileAsync(native)) && File.ReadAllBytes(native).SequenceEqual(project), true);
        check("sources: generated ZPL can be saved separately", Finish(viewer.SaveFileAsync(copy)), true);
        check("sources: Save As does not drop protection for the import",
            !Finish(viewer.SaveFileAsync(source)) && File.ReadAllText(source) == original, true);
        window.Close();
        E2EPump.Pump(200);
        designer.ShutDown();
    }

    private static void CheckDesignerConflicts(MainViewModel vm, string dir, Action<string, object?, object?> check)
    {
        DesignerViewModel d = vm.Designer;
        string path = Path.Combine(dir, "concurrent.lfl");
        string copy = Path.Combine(dir, "kept.lfl");
        AddText(d, "first");
        check("conflict: initial project saved", Finish(d.SaveToAsync(path)), true);
        string initial = File.ReadAllText(path);
        string outside = initial.Replace("first", "other", StringComparison.Ordinal);
        DateTime stamp = File.GetLastWriteTimeUtc(path);
        AddText(d, "second");
        File.WriteAllText(path, outside);
        File.SetLastWriteTimeUtc(path, stamp);
        check("conflict: a same-length edit in another window survives Save",
            !Finish(d.SaveToAsync(path)) && File.ReadAllText(path) == outside && d.HasUnsavedChanges, true);
        check("conflict: Save As keeps the pending edit",
            Finish(d.SaveToAsync(copy)) && File.ReadAllText(copy).Contains("second") && !d.HasUnsavedChanges, true);
        check("conflict: the saved copy can be opened", d.OpenLabelFile(copy), true);
        AddText(d, "third");
        File.Delete(copy);
        check("conflict: saving an opened label cannot silently recreate a removed file",
            !Finish(d.SaveToAsync(copy)) && !File.Exists(copy) && d.HasUnsavedChanges, true);
        d.AcceptDiscard();
        vm.Viewer.ShutDown();
        d.ShutDown();
    }

    private static bool Finish(Task<bool> task)
    {
        PumpUntil(() => task.IsCompleted, 5000);
        return task.IsCompletedSuccessfully && task.Result;
    }

    private static void AddText(DesignerViewModel d, string text)
    {
        d.Document.Elements.Add(new TextElement { X = 30, Y = 30, Text = text, FontHeightDots = 30 });
        d.NotifyDocumentEdited();
        E2EPump.Pump(400);
    }

    private static bool NewWithoutPrompt(Window window, DesignerViewModel d)
    {
        Press(window, Avalonia.Input.Key.N, RawInputModifiers.Control, PhysicalKey.N, "n");
        bool asked = Prompt(window) is not null;
        return !asked && d.Document.Elements.Count == 0;
    }

    private static Window? Prompt(Window owner) =>
        owner.OwnedWindows.FirstOrDefault(w => w.GetType().Name == "UnsavedChangesWindow" && w.IsVisible);

    private static string? Text(Window? prompt, string name) =>
        prompt?.GetLogicalDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Name == name)?.Text;

    private static void Click(Window? prompt, string button)
    {
        prompt?.GetLogicalDescendants().OfType<Button>().FirstOrDefault(b => b.Name == button)
            ?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        E2EPump.Pump(300);
    }

    private static int Snapshots(string directory) => Directory.Exists(directory)
        ? Directory.GetFiles(directory, "*.recovery.json").Length
        : 0;

    private static void Press(Window target, Key key, RawInputModifiers modifiers, PhysicalKey physical, string? symbol)
    {
        target.KeyPress(key, modifiers, physical, symbol);
        E2EPump.Pump(300);
    }

    private static void PumpUntil(Func<bool> done, int timeoutMilliseconds)
    {
        var timer = Stopwatch.StartNew();
        while (!done() && timer.ElapsedMilliseconds < timeoutMilliseconds)
        {
            E2EPump.Pump(20);
        }
    }
}
