using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LabelForge.App.ViewModels;
using LabelForge.App.Views;
using LabelForge.Core.Io;

/// <summary>Unsaved ZPL in the Viewer has to survive a session that ends without an answer.</summary>
internal static class ViewerRecoveryChecks
{
    private const string Edited = "^XA^FO20,20^A0N,30,30^FDedited^FS^XZ";

    public static void Run(string recovery, Func<string, MainViewModel> newShell, Action<string, object?, object?> check)
    {
        string viewerStore = Path.Combine(recovery, "viewer");
        int Snapshots() => Directory.Exists(viewerStore)
            ? Directory.GetFiles(viewerStore, "*.recovery.json").Length
            : 0;

        var crashed = newShell("viewer-crashed");
        crashed.Viewer.ZplText = Edited;
        E2EPump.Pump(600);
        check("viewer recovery: an edit is snapshotted", Snapshots(), 1);
        crashed.ShutDown();
        check("viewer recovery: a session ended without an answer keeps it", Snapshots(), 1);

        // Never saved: the offer names it as such, belongs to one window, and is not the Designer's.
        var next = newShell("viewer-next");
        check("viewer recovery: offered on the next start", next.Viewer.HasRecoveryOffer, true);
        check("viewer recovery: the offer says it was never saved",
            next.Viewer.RecoveryOffer.Contains("ZPL that was never saved"), true);
        check("viewer recovery: the Designer does not take it", next.Designer.HasRecoveryOffer, false);
        var second = newShell("viewer-second");
        check("viewer recovery: only one window offers it", second.Viewer.HasRecoveryOffer, false);
        second.ShutDown();

        var window = new MainWindow { DataContext = next, Width = 1200, Height = 760 };
        window.Show();
        E2EPump.Pump(400);
        check("viewer recovery: the offer shows while the Designer is open",
            next.SelectedTab == MainViewModel.DesignerTab && Banner(window).IsEffectivelyVisible, true);

        // Work typed since is asked about before the recovered ZPL replaces it.
        next.Viewer.ZplText = "^XA^FDtyped since^FS^XZ";
        E2EPump.Pump(400);
        Press(window, "RecoverZplButton");
        check("viewer recovery: Recover over unsaved ZPL asks first", window.OwnedWindows.Count, 1);
        Press(window.OwnedWindows.FirstOrDefault(), "CancelButton");
        check("viewer recovery: Cancel keeps the typed ZPL and the offer",
            next.Viewer.ZplText.Contains("typed since") && next.Viewer.HasRecoveryOffer, true);
        Press(window, "RecoverZplButton");
        Press(window.OwnedWindows.FirstOrDefault(), "DontSaveButton");
        check("viewer recovery: the ZPL is back, unsaved, on the Viewer tab",
            next.Viewer.ZplText == Edited && next.Viewer.IsDirty && next.SelectedTab == MainViewModel.ViewerTab, true);
        check("viewer recovery: the banner goes", Banner(window).IsVisible, false);
        check("viewer recovery: this session now holds the only copy", Snapshots(), 1);

        window.Close();
        E2EPump.Pump(300);
        Press(window.OwnedWindows.FirstOrDefault(), "DontSaveButton");
        next.ShutDown();
        check("viewer recovery: Don't Save leaves nothing to recover", Snapshots(), 0);

        // Work on a file: Latin-1, derived from another file, and the file unchanged since.
        string dir = Path.Combine(recovery, "..", "viewer-files");
        Directory.CreateDirectory(dir);
        string file = Path.GetFullPath(Path.Combine(dir, "latin.zpl"));
        string csv = Path.GetFullPath(Path.Combine(dir, "data.csv"));
        byte[] original = Encoding.Latin1.GetBytes("^XA^FO20,20^FDa\u00e7\u00e3o^FS^XZ");
        File.WriteAllBytes(file, original);
        File.WriteAllText(csv, "SKU\n1\n");
        MainViewModel CrashOn(string session)
        {
            var shell = newShell(session);
            shell.Viewer.OpenFile(file);
            shell.Viewer.LoadCsvFile(csv);
            shell.Viewer.ZplText = shell.Viewer.ZplText.Replace("20,20", "40,40");
            shell.ShutDown();
            return newShell(session + "-next");
        }

        var same = CrashOn("viewer-file");
        same.RecoverZplCommand.Execute(null);
        E2EPump.Pump(300);
        check("viewer recovery: the file's path and name return",
            same.Viewer.OpenedFilePath == file && same.WindowTitle == "latin.zpl* - LabelForge", true);
        check("viewer recovery: the CSV it used stays protected",
            Wait(same.Viewer.SaveFileAsync(csv)), false);
        check("viewer recovery: an unchanged file saves without a conflict",
            Wait(same.Viewer.SaveFileAsync(file)), true);
        check("viewer recovery: the file keeps its Latin-1 bytes",
            File.ReadAllBytes(file).SequenceEqual(Encoding.Latin1.GetBytes("^XA^FO40,40^FDa\u00e7\u00e3o^FS^XZ")), true);
        check("viewer recovery: a real save clears the snapshot", Snapshots(), 0);
        same.ShutDown();

        File.WriteAllBytes(file, original);
        var changed = CrashOn("viewer-changed");
        File.WriteAllText(file, "^XA^FDsomeone else^FS^XZ");
        changed.RecoverZplCommand.Execute(null);
        E2EPump.Pump(300);
        check("viewer recovery: a file changed since is not overwritten",
            !Wait(changed.Viewer.SaveFileAsync(file)) && changed.Viewer.IsDirty
            && File.ReadAllText(file).Contains("someone else"), true);
        changed.Viewer.AcceptDiscard();
        changed.ShutDown();

        // A snapshot that cannot be written says so, and the warning outlives the render.
        Directory.CreateDirectory(Path.Combine(viewerStore, "viewer-blocked.recovery.json"));
        var blocked = newShell("viewer-blocked");
        blocked.Viewer.ZplText = Edited;
        E2EPump.Pump(1200);
        check("viewer recovery: a failed snapshot warns", blocked.Viewer.RecoveryNote.Length > 0, true);
        blocked.Viewer.AcceptDiscard();
        blocked.ShutDown();

        // Undoing back to the opened text, or dismissing the offer, leaves nothing behind.
        var undone = newShell("viewer-undone");
        string sample = undone.Viewer.ZplText;
        undone.Viewer.ZplText = Edited;
        E2EPump.Pump(600);
        undone.Viewer.ZplText = sample;
        E2EPump.Pump(600);
        check("viewer recovery: undoing the edit clears the snapshot", Snapshots(), 0);
        undone.Viewer.ZplText = Edited;
        undone.ShutDown();
        var dismissed = newShell("viewer-dismissed");
        dismissed.Viewer.DismissRecoveryCommand.Execute(null);
        check("viewer recovery: Discard removes the offer and the copy",
            !dismissed.Viewer.HasRecoveryOffer && Snapshots() == 0, true);
        dismissed.ShutDown();
    }

    private static Border Banner(Window window) => window.FindControl<Border>("ViewerRecoveryBanner")!;

    private static void Press(Window? window, string name)
    {
        Button? button = window?.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == name);
        button?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        button?.Command?.Execute(button.CommandParameter);
        E2EPump.Pump(300);
    }

    private static bool Wait(Task<bool> task)
    {
        for (int i = 0; i < 50 && !task.IsCompleted; i++) E2EPump.Pump(50);
        return task.IsCompletedSuccessfully && task.Result;
    }
}
