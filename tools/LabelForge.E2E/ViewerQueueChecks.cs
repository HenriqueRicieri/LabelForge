using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LabelForge.App.Services;
using LabelForge.App.ViewModels;
using LabelForge.App.Views;
using LabelForge.Core.Printing;

internal sealed class TestPrintQueues : IWindowsPrintQueues
{
    public IReadOnlyList<string> Names { get; set; } = [];
    public List<(string Queue, byte[] Bytes)> Submitted { get; } = [];
    public Task<IReadOnlyList<string>>? Listing { get; set; }
    public Task? Write { get; set; }
    public Task<IReadOnlyList<string>> ListAsync() => Listing ?? Task.FromResult(Names);
    public Task SendAsync(string queue, byte[] bytes)
    {
        Submitted.Add((queue, bytes));
        return Write ?? Task.CompletedTask;
    }
}

internal static partial class PrintJobChecks
{
    private static void CheckWindowsQueues(MainWindow window, MainViewModel vm, TestPrintQueues queues,
        Action<string, object?, object?> check)
    {
        const string target = "Shipping desk ZPL";
        var viewer = vm.Viewer;
        var log = vm.Designer.PrintLogs;
        var original = (window.Width, window.Height, vm.Designer.KeepPrintLogZpl);
        window.Width = 1024;
        window.Height = 640;
        vm.Designer.KeepPrintLogZpl = true;
        viewer.LoadZpl("^XA^FD##ITEM##^FS^PQ3^XZ^XA^FDStock^FS^PQ2^XZ");
        viewer.LoadCsvText("ITEM\nRose\nTulip\n");
        Pump(400);
        int count = log.ReadEntries().Count;
        var button = window.GetVisualDescendants().OfType<Button>()
            .Single(b => b.IsEffectivelyVisible && Equals(b.Content, "Print..."));
        var flyout = (Flyout)button.Flyout!;
        flyout.ShowAt(button);
        Pump();
        var scroll = (ScrollViewer)flyout.Content!;
        var controls = scroll.GetVisualDescendants().OfType<Control>().ToList();
        var raw = controls.OfType<RadioButton>().Single(c => c.Name == "UseWindowsQueue");
        var picker = controls.OfType<ComboBox>().Single(c => c.Name == "ViewerQueue");
        var send = controls.OfType<Button>().Single(b => b.Command == viewer.PrintCommand);
        var cancel = controls.OfType<Button>().Single(b => b.Command == viewer.CancelQueueCheckCommand);
        void Review() { viewer.RefreshPrintSummary(); Pump(); }
        void Refresh() { Wait(viewer.RefreshQueuesCommand.ExecuteAsync(null)); Pump(); }
        Task Submit() => viewer.PrintCommand.ExecuteAsync(null);
        try
        {
            check("Viewer starts on TCP", viewer.UseTcp && !picker.IsEffectivelyVisible, true);
            raw.IsChecked = true;
            Pump();
            check("empty Windows list explains how to proceed", viewer.UseWindowsQueue && picker.IsEffectivelyVisible
                && viewer.NetworkPrinter.StatusText.Contains("No installed") && !send.IsEffectivelyEnabled, true);
            queues.Names = [target, "Packing"];
            Refresh();
            check("no Windows queue is selected automatically", picker.SelectedItem, null);
            picker.SelectedItem = target;
            Review();
            check("queue, CSV row and total are reviewed together", viewer.PrintScopeText.Contains(target)
                && viewer.PrintSourceText.Contains("Record 1 / 2") && viewer.PrintTotalText.Contains("5 labels")
                && send.IsEffectivelyEnabled, true);
            bool Visible(Control c) => c.IsEffectivelyVisible && c.Bounds.Height > 0
                && c.TranslatePoint(new Point(0, c.Bounds.Height), scroll) is { Y: > 0 } p && p.Y <= scroll.Bounds.Height + 1;
            check("at 1024 x 640 the queue, review and send fit without scrolling",
                Visible(picker) && Visible(send) && scroll.Bounds.Height <= 540
                && controls.Where(c => c.Name is "PrintTotalText" or "PrintSourceText" or "PrintScopeText").Count(Visible) == 3, true);
            picker.SelectedItem = "Packing";
            check("changing the queue invalidates the review", viewer.ReviewNeeded && !send.IsEffectivelyEnabled, true);
            picker.SelectedItem = target;
            Review();
            queues.Names = ["Packing"];
            Wait(Submit());
            check("a missing queue never falls back to a different destination", viewer.SelectedWindowsQueue is null
                && viewer.NetworkPrinter.StatusText.Contains("unavailable") && queues.Submitted.Count == 0, true);
            queues.Listing = Task.FromException<IReadOnlyList<string>>(new IOException("offline spooler"));
            Refresh();
            check("a failed refresh clears stale queues and reports the error",
                picker.ItemCount == 0 && viewer.NetworkPrinter.StatusText.Contains("offline spooler"), true);
            queues.Listing = null;
            queues.Names = [target];
            Refresh();
            picker.SelectedItem = target;
            Review();
            var listing = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
            queues.Listing = listing.Task;
            Task cancelled = Submit();
            Pump();
            check("the operator can cancel while Windows is being checked", Visible(cancel) && !raw.IsEffectivelyEnabled, true);
            viewer.CancelQueueCheckCommand.Execute(null);
            Wait(cancelled);
            check("cancelling the queue check reports no submission", viewer.NetworkPrinter.StatusText.Contains("Cancelled"), true);
            Task changed = Submit();
            viewer.NextCsvRecordCommand.Execute(null);
            Wait(changed);
            listing.SetResult(queues.Names);
            queues.Listing = null;
            Pump();
            check("late queue results after cancellation or a record change do nothing",
                viewer.ReviewNeeded && queues.Submitted.Count == 0 && log.ReadEntries().Count == count, true);
            Review();
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            queues.Write = pending.Task;
            Task first = Submit();
            Pump();
            check("spooling disables cancel, target and send", !cancel.IsEffectivelyVisible && !picker.IsEffectivelyEnabled
                && !send.IsEffectivelyEnabled, true);
            Wait(Submit());
            viewer.ZplText = "^XA^FDchanged^FS^XZ";
            pending.SetResult();
            Wait(first);
            var entry = log.ReadEntries()[0];
            check("one RAW job reaches the reviewed queue", queues.Submitted.Count == 1 && queues.Submitted[0].Queue == target, true);
            check("the spooler receives the exact reviewed CSV job", Encoding.UTF8.GetString(queues.Submitted[0].Bytes),
                "^XA^FDTulip^FS^PQ3^XZ^XA^FDStock^FS^PQ2^XZ");
            check("history retains the original Windows job despite editing during delivery",
                entry.Printer == target && entry.Copies == 5 && entry.Source == "Viewer" && !entry.Uncertain
                && log.ReadJob(entry)?.SequenceEqual(queues.Submitted[0].Bytes) == true, true);
            queues.Write = Task.FromException(new IOException("queue closed"));
            Review();
            Wait(Submit());
            check("failure before writing adds no history entry", log.ReadEntries().Count == count + 1
                && viewer.NetworkPrinter.StatusText.Contains("queue closed"), true);
            queues.Write = Task.FromException(new UncertainPrintException(new IOException("short write")));
            Wait(Submit());
            check("partial RAW delivery records one uncertain job and requires a new review",
                log.ReadEntries().Count == count + 2 && log.ReadEntries()[0].Uncertain && viewer.ReviewNeeded
                && viewer.NetworkPrinter.StatusText.Contains("before resending") && !viewer.PrintCommand.CanExecute(null), true);
            queues.Write = null;
            byte[] bytes = [.. "^XA^FD"u8, 0x82, .. "^FS^XZ"u8];
            viewer.LoadPrintedJob(bytes, "queue.zpl");
            Review();
            Wait(Submit());
            check("original captured bytes reach RAW without transcoding", bytes.SequenceEqual(queues.Submitted[^1].Bytes), true);
            viewer.ClearCsvCommand.Execute(null);
            viewer.LoadZpl("^XA^FD##NAME##^FS^XZ");
            Review();
            check("RAW sample data needs consent", !send.IsEffectivelyEnabled && viewer.UsesSampleData, true);
            viewer.AllowSamplePrint = true;
            viewer.UseTcp = true;
            check("switching back to TCP discards queue review and consent", viewer.ReviewNeeded && !viewer.AllowSamplePrint, true);
        }
        finally
        {
            flyout.Hide();
            (window.Width, window.Height, vm.Designer.KeepPrintLogZpl) = original;
            Pump();
        }
    }
}
