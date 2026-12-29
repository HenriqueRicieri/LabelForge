using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Threading;
using LabelForge.Ai;
using LabelForge.Ai.Bridge;
using LabelForge.App.ViewModels;
using LabelForge.App.Views;
using LabelForge.Core.Editing;
using LabelForge.Core.Model;

/// <summary>
/// Graded end-to-end checks for AI10/AI11/AI12 (live named-pipe bridge into the running Designer):
/// connection refusal when disabled, discovery, AI connected badge, single-step undo on apply_ops,
/// render update, locked element refusal, busy refusal during a simulated drag gesture,
/// stale epoch rejection after New, save/open root confinement, and clean disconnect.
/// </summary>
internal static class AiBridgeChecks
{
    public static int Run(MainWindow window, MainViewModel main, string pipePrefix, string scratchRoot)
    {
        int graded = 0;
        var disagreed = new List<string>();

        void Check<T>(string label, T actual, T expected)
        {
            graded++;
            bool ok = EqualityComparer<T>.Default.Equals(actual, expected);
            Console.WriteLine($"{label}: {actual} (expected {expected})");
            if (!ok)
            {
                disagreed.Add($"{label}: got '{actual}', expected '{expected}'");
            }
        }

        void Pump(int count = 4)
        {
            for (int i = 0; i < count; i++)
            {
                Dispatcher.UIThread.RunJobs();
            }
        }

        T RunWithPump<T>(Func<Task<T>> action)
        {
            Task<T> task = Task.Run(action);
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!task.IsCompleted && DateTime.UtcNow < deadline)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(5);
            }

            if (!task.IsCompleted)
            {
                throw new TimeoutException("Timed out waiting for AI bridge request while pumping UI thread.");
            }

            Pump();
            return task.GetAwaiter().GetResult();
        }

        DesignerViewModel d = main.Designer;
        var view = window.FindControl<DesignerView>("DesignerPane")!;
        var aiBadge = view.FooterPane.FindControl<Button>("AiConnectedButton")!;
        var allowMenu = view.FindControl<MenuItem>("AllowAiControlMenu")!;

        string allowedRoot = Path.Combine(scratchRoot, "ai-workspace");
        Directory.CreateDirectory(allowedRoot);

        using var pool = new AiBridgeClientPool(pipePrefix, connectTimeoutMs: 600);
        IReadOnlyList<IAiTool> bridgeTools = AiBridgeToolRegistry.CreateTools(pool);
        var aiCtx = new AiToolContext(allowedRoots: [allowedRoot]);
        IAiTool Tool(string name) => bridgeTools.Single(t => t.Name == name);

        Pump();

        // 1. Off by default: connection refused and no windows discovered.
        Check("AllowAiControl defaults to false", d.AllowAiControl, false);
        Check("AllowAiControl menu unchecked by default", allowMenu.IsChecked, false);
        Check("AI connected badge hidden by default", aiBadge.IsVisible, false);

        AiToolResult listOff = RunWithPump(() => Task.FromResult(Tool("list_windows").Execute(new JsonObject(), aiCtx)));
        Check("list_windows finds 0 windows when disabled", listOff.Payload["count"]!.GetValue<int>(), 0);

        AiToolResult refusedOff = RunWithPump(() => Task.FromResult(Tool("get_open_label").Execute(new JsonObject(), aiCtx)));
        Check("get_open_label refused when disabled", refusedOff.IsError, true);

        // 2. Enable Tools > Allow AI control -> discovers window and shows AI connected badge once attached.
        d.AllowAiControl = true;
        Pump();
        Check("AllowAiControl menu reflects enabled state", allowMenu.IsChecked, true);

        AiToolResult listOn = RunWithPump(() => Task.FromResult(Tool("list_windows").Execute(new JsonObject(), aiCtx)));
        Check("list_windows discovers open window", listOn.Payload["count"]!.GetValue<int>(), 1);
        string pipeName = listOn.Payload["windows"]![0]!["pipe_name"]!.GetValue<string>();
        Check("discovered pipe matches host pipe", pipeName, d.AiBridgePipeName);

        AiToolResult openResp = RunWithPump(() => Task.FromResult(Tool("get_open_label").Execute(new JsonObject(), aiCtx)));
        Check("get_open_label succeeds", openResp.IsError, false);
        long epoch1 = openResp.Payload["epoch"]!.GetValue<long>();
        Check("AI connected badge visible after attach", d.IsAiConnected && aiBadge.IsVisible, true);

        // 3. apply_ops adds two elements atomically -> model + render updated, ONE undo step reverts both.
        int beforeCount = d.Document.Elements.Count;
        var applyArgs = new JsonObject
        {
            ["epoch"] = epoch1,
            ["ops"] = new JsonArray
            {
                new JsonObject
                {
                    ["op"] = "add",
                    ["element"] = new JsonObject
                    {
                        ["$type"] = "text",
                        ["X"] = 40,
                        ["Y"] = 30,
                        ["Text"] = "BRIDGE LIVE",
                        ["FontHeightDots"] = 40,
                    },
                },
                new JsonObject
                {
                    ["op"] = "add",
                    ["element"] = new JsonObject
                    {
                        ["$type"] = "box",
                        ["X"] = 30,
                        ["Y"] = 20,
                        ["WidthDots"] = 300,
                        ["HeightDots"] = 100,
                        ["BorderThicknessDots"] = 3,
                    },
                },
            },
        };

        applyArgs["idempotency_key"] = "two-fields";
        AiToolResult applyRes = RunWithPump(() => Task.FromResult(Tool("apply_ops").Execute(applyArgs, aiCtx)));
        Check("apply_ops succeeds", applyRes.IsError, false);
        Check("apply_ops returns PNG render evidence", applyRes.ImagePng is { Length: > 0 }, true);
        Check("model has two new elements", d.Document.Elements.Count, beforeCount + 2);
        Check("document marked dirty", d.IsDirty, true);
        Check("generated ZPL includes BRIDGE LIVE", d.GeneratedZpl.Contains("BRIDGE LIVE", StringComparison.Ordinal), true);

        long acceptedEpoch = d.DocumentEpoch;
        AiToolResult receipt = RunWithPump(() => Task.FromResult(Tool("apply_ops").Execute(applyArgs, aiCtx)));
        Check("an identical keyed retry identifies the original result and makes no second edit",
            !receipt.IsError && receipt.Payload["replayed"]?.GetValue<bool>() == true &&
            receipt.Payload["epoch"]?.GetValue<long>() == acceptedEpoch && d.DocumentEpoch == acceptedEpoch, true);

        var different = applyArgs.DeepClone().AsObject();
        different["ops"]![0]!["element"]!["Text"] = "DIFFERENT PROPOSAL";
        AiToolResult conflict = RunWithPump(() => Task.FromResult(Tool("apply_ops").Execute(different, aiCtx)));
        Check("a reused key cannot acknowledge different operations",
            conflict.IsError && conflict.Payload["code"]?.GetValue<string>() == "idempotency_conflict" &&
            conflict.ImagePng == null && d.DocumentEpoch == acceptedEpoch, true);

        // Single undo reverts BOTH ops at once.
        Check("CanUndo is true after apply_ops", d.CanUndo, true);
        d.UndoCommand.Execute(null);
        Pump();
        Check("one undo step reverts entire apply_ops batch", d.Document.Elements.Count, beforeCount);
        AiToolResult afterUndo = RunWithPump(() => Task.FromResult(Tool("apply_ops").Execute(applyArgs, aiCtx)));
        Check("a replay after undo is historical and keeps the edit undone",
            !afterUndo.IsError && afterUndo.Payload["replayed"]?.GetValue<bool>() == true &&
            afterUndo.Payload["epoch"]?.GetValue<long>() != d.DocumentEpoch && d.Document.Elements.Count == beforeCount, true);
        applyArgs["epoch"] = d.DocumentEpoch;
        AiToolResult newEpoch = RunWithPump(() => Task.FromResult(Tool("apply_ops").Execute(applyArgs, aiCtx)));
        Check("a different reviewed epoch needs its own key",
            newEpoch.IsError && newEpoch.Payload["code"]?.GetValue<string>() == "idempotency_conflict" &&
            d.Document.Elements.Count == beforeCount, true);
        applyArgs.Remove("idempotency_key");
        d.RedoCommand.Execute(null);
        Pump();
        Check("redo restores apply_ops batch", d.Document.Elements.Count, beforeCount + 2);
        Check("an edit, undo and redo advance the document epoch", d.DocumentEpoch > epoch1, true);
        epoch1 = d.DocumentEpoch;

        // 4. select + get_selection round-trip.
        Element firstElem = d.Document.Elements[0];
        AiToolResult selRes = RunWithPump(() => Task.FromResult(Tool("select").Execute(
            new JsonObject { ["ids"] = new JsonArray(firstElem.Id.ToString()), ["epoch"] = epoch1 }, aiCtx)));
        Check("select succeeds", selRes.IsError, false);
        Check("Designer SelectedElement matches", d.SelectedElement?.Id, firstElem.Id);

        AiToolResult getSelRes = RunWithPump(() => Task.FromResult(Tool("get_selection").Execute(new JsonObject(), aiCtx)));
        Check("get_selection reports selected element", getSelRes.Payload["selected_ids"]![0]!.GetValue<string>(), firstElem.Id.ToString());

        // 5. Locked element is refused atomically.
        firstElem.IsLocked = true;
        int lockedX = firstElem.X;
        AiToolResult lockedRes = RunWithPump(() => Task.FromResult(Tool("apply_ops").Execute(
            new JsonObject
            {
                ["epoch"] = epoch1,
                ["ops"] = new JsonArray
                {
                    new JsonObject { ["op"] = "move", ["id"] = firstElem.Id.ToString(), ["dx"] = 50, ["dy"] = 0 },
                },
            }, aiCtx)));
        Check("locked element refused", lockedRes.IsError, true);
        Check("locked element position unchanged", firstElem.X, lockedX);
        firstElem.IsLocked = false;

        // 6. Simulated drag gesture -> busy refusal, then succeeds after gesture ends.
        d.BeginGesturePreview(GestureKind.Move, [firstElem], ElementSnapshot.Capture([firstElem]));
        AiToolResult busyRes = RunWithPump(() => Task.FromResult(Tool("apply_ops").Execute(
            new JsonObject
            {
                ["epoch"] = epoch1,
                ["ops"] = new JsonArray
                {
                    new JsonObject { ["op"] = "move", ["id"] = firstElem.Id.ToString(), ["dx"] = 20, ["dy"] = 0 },
                },
            }, aiCtx)));
        Check("apply_ops refused during active gesture", busyRes.IsError, true);
        Check("busy error code returned", busyRes.Payload["code"]?.GetValue<string>(), "busy");
        d.EndGesturePreview(committed: false);
        Pump();

        // 7. save (inside --root) and open_file flow.
        string savedPath = Path.Combine(allowedRoot, "bridge-saved.lfl");
        AiToolResult saveRes = RunWithPump(() => Task.FromResult(Tool("save").Execute(
            new JsonObject { ["path"] = "bridge-saved.lfl", ["epoch"] = epoch1 }, aiCtx)));
        Check("save inside --root succeeds", saveRes.IsError, false);
        Check("saved file exists on disk", File.Exists(savedPath), true);
        Check("document clean after save", d.IsDirty, false);

        AiToolResult escapedSave = RunWithPump(() => Task.FromResult(Tool("save").Execute(
            new JsonObject { ["path"] = Path.Combine(scratchRoot, "outside.lfl") }, aiCtx)));
        Check("save outside --root refused", escapedSave.IsError, true);

        // 8. Replacing document (NewDocument) bumps epoch -> stale epoch rejected.
        d.NewDocumentCommand.Execute(null);
        Pump();
        Check("NewLabel bumped DocumentEpoch", d.DocumentEpoch > epoch1, true);
        AiToolResult staleRes = RunWithPump(() => Task.FromResult(Tool("apply_ops").Execute(
            new JsonObject
            {
                ["epoch"] = epoch1,
                ["ops"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["op"] = "set_label",
                        ["widthMm"] = 80,
                    },
                },
            }, aiCtx)));
        Check("stale epoch rejected after New", staleRes.IsError, true);
        Check("epoch_mismatch code returned", staleRes.Payload["code"]?.GetValue<string>(), "epoch_mismatch");

        // 9. open_file reloads saved label and bumps epoch again.
        long epochBeforeOpen = d.DocumentEpoch;
        AiToolResult openFileRes = RunWithPump(() => Task.FromResult(Tool("open_file").Execute(
            new JsonObject { ["path"] = "bridge-saved.lfl" }, aiCtx)));
        Check("open_file succeeds", openFileRes.IsError, false);
        Check("open_file restored saved elements", d.Document.Elements.Count, beforeCount + 2);
        Check("open_file bumped DocumentEpoch", d.DocumentEpoch > epochBeforeOpen, true);

        long cleanEpoch = d.DocumentEpoch;
        d.Document.Elements.Add(new TextElement { Text = "operator edit", FontHeightDots = 30 });
        d.NotifyDocumentEdited();
        string edited = d.SerializeDocument();
        AiToolResult replace = RunWithPump(() => Task.FromResult(Tool("open_file").Execute(
            new JsonObject { ["path"] = "bridge-saved.lfl" }, aiCtx)));
        Check("open_file protects unsaved operator edits",
            replace.IsError && replace.Payload["code"]?.GetValue<string>() == "unsaved_changes"
            && d.SerializeDocument() == edited, true);
        applyArgs["epoch"] = cleanEpoch;
        AiToolResult changed = RunWithPump(() => Task.FromResult(Tool("apply_ops").Execute(applyArgs, aiCtx)));
        Check("stale edits are rejected within the same label",
            changed.IsError && changed.Payload["code"]?.GetValue<string>() == "epoch_mismatch", true);

        applyArgs["epoch"] = d.DocumentEpoch;
        AiToolResult fresh = RunWithPump(() => Task.FromResult(Tool("apply_ops").Execute(applyArgs, aiCtx)));
        int afterOnce = d.Document.Elements.Count;
        AiToolResult replay = RunWithPump(() => Task.FromResult(Tool("apply_ops").Execute(applyArgs, aiCtx)));
        Check("retrying the same edit cannot add the elements twice",
            !fresh.IsError && replay.IsError && d.Document.Elements.Count == afterOnce, true);
        applyArgs.Remove("epoch");
        AiToolResult missing = RunWithPump(() => Task.FromResult(Tool("apply_ops").Execute(applyArgs, aiCtx)));
        Check("a live edit requires the reviewed epoch", missing.IsError && d.Document.Elements.Count == afterOnce, true);
        d.NewDocumentCommand.Execute(null);

        // 10. Clicking Disconnect hides badge; disabling AllowAiControl refuses new connections.
        aiBadge.Command!.Execute(null);
        Pump();
        Check("Disconnect hides AI connected badge", d.IsAiConnected || aiBadge.IsVisible, false);

        d.AllowAiControl = false;
        Pump();
        AiToolResult afterDisable = RunWithPump(() => Task.FromResult(Tool("list_windows").Execute(new JsonObject(), aiCtx)));
        Check("disabling AllowAiControl stops listener", afterDisable.Payload["count"]!.GetValue<int>(), 0);

        Console.WriteLine($"{graded} ai-bridge checks graded, {disagreed.Count} disagreed");
        foreach (string item in disagreed)
        {
            Console.WriteLine("  FAIL: " + item);
        }

        d.ShutDown();
        window.Close();
        return disagreed.Count == 0 ? 0 : 1;
    }
}
