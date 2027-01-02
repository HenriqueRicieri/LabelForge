using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LabelForge.Ai.Assistant;
using LabelForge.App.ViewModels;
using LabelForge.App.Views;
using LabelForge.Core.Model;
using LabelForge.Core.Settings;

/// <summary>
/// Graded end-to-end checks for AI20/AI21 (opt-in in-app AI assistant panel):
/// offline empty state, missing-key fast-fail with zero client calls, DPAPI key storage,
/// live disclosure line updates, scripted tool error recovery, before/after thumbnails,
/// Discard leaving the label untouched, Apply in a single undo step (Ctrl+Z reverts all ops),
/// mid-loop cancellation, and stale proposal clearing on New document.
/// </summary>
internal static class AiAssistantChecks
{
    private sealed class FakeChatClient : IAiChatClient
    {
        private readonly Queue<Func<AiChatRequest, CancellationToken, Task<AiChatResponse>>> _handlers = new();

        public void Enqueue(AiChatResponse response) =>
            _handlers.Enqueue((_, _) => Task.FromResult(response));

        public void Enqueue(Func<AiChatRequest, CancellationToken, Task<AiChatResponse>> handler) =>
            _handlers.Enqueue(handler);

        public Task<AiChatResponse> CompleteAsync(AiChatRequest request, CancellationToken cancellationToken = default)
        {
            if (_handlers.Count == 0)
            {
                throw new InvalidOperationException("No fake AI response queued.");
            }

            return _handlers.Dequeue()(request, cancellationToken);
        }
    }

    private sealed class FakeChatClientFactory(FakeChatClient client) : IAiChatClientFactory
    {
        public int CreateCount { get; private set; }

        public string? LastApiKey { get; private set; }

        public IAiChatClient Create(AiProviderKind provider, string apiKey, string? customEndpoint = null)
        {
            CreateCount++;
            LastApiKey = apiKey;
            return client;
        }
    }

    public static int Run(string scratchRoot)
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

        void WaitForTask(Task task, int timeoutSeconds = 10)
        {
            var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (!task.IsCompleted && DateTime.UtcNow < deadline)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(5);
            }

            if (!task.IsCompleted)
            {
                throw new TimeoutException("Timed out waiting for assistant task.");
            }

            Pump();
            task.GetAwaiter().GetResult();
        }

        string secretsPath = Path.Combine(scratchRoot, $"assistant-secrets-{Guid.NewGuid():N}.dat");
        string settingsPath = Path.Combine(scratchRoot, $"assistant-settings-{Guid.NewGuid():N}.json");
        var secretStore = new DpapiAiSecretStore(secretsPath);
        var fakeClient = new FakeChatClient();
        var fakeFactory = new FakeChatClientFactory(fakeClient);

        var vm = new MainViewModel(
            new LabelForge.Core.Media.UserMediaStore(Path.Combine(scratchRoot, "assistant-media.json")),
            new LabelForge.Core.Fields.FieldCatalogStore(Path.Combine(scratchRoot, "assistant-catalogs.json")),
            new LabelForge.Core.Io.RecoveryStore(Path.Combine(scratchRoot, "assistant-recovery"), "assistant-e2e"),
            () => new LabelForge.Core.Rendering.BinaryKitsRenderer(),
            new UserSettingsStore(settingsPath),
            recentFilesPath: Path.Combine(scratchRoot, "assistant-recent.json"),
            crashLogs: new LabelForge.Core.Io.CrashLogStore(Path.Combine(scratchRoot, "assistant-logs")),
            userPrinterStore: new LabelForge.Core.Printers.UserPrinterStore(Path.Combine(scratchRoot, "assistant-printers.json")),
            virtualPrinterStore: new LabelForge.Core.Printing.VirtualPrinterStore(Path.Combine(scratchRoot, "assistant-virtual-printer")),
            printLogStore: new LabelForge.Core.Printing.PrintLogStore(Path.Combine(scratchRoot, "assistant-print-log.jsonl")),
            aiSecretStore: secretStore,
            aiChatClientFactory: fakeFactory);

        var window = new MainWindow { DataContext = vm };
        window.Show();
        Pump(6);

        try
        {
            DesignerViewModel designer = vm.Designer;
            AiAssistantViewModel assistant = designer.Assistant;

            var designerView = window.GetVisualDescendants().OfType<DesignerView>().Single();
            var inspectorTabs = designerView.InspectorPane.FindControl<TabControl>("InspectorTabs")!;

            // An edit with the assistant out of sight must not measure its payload, and opening
            // the tab must still show the label as it is now.
            var disclosure = designerView.InspectorPane.FindControl<TextBlock>("AssistantDisclosureText")!;
            int disclosureChanges = 0;
            assistant.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AiAssistantViewModel.DisclosureText)) disclosureChanges++;
            };
            void AddNote(string text)
            {
                designer.Document.Elements.Add(new TextElement { Text = text, X = 10, Y = 10, FontHeightDots = 20 });
                designer.NotifyDocumentEdited();
                Pump();
            }
            string Expected() => LabelForge.Ai.Assistant.AssistantDisclosure.Describe(
                designer.Document, assistant.IncludeSampleValues, assistant.IncludeLabelImage,
                assistant.SelectedProvider.Kind, assistant.SelectedModel!.Id).Summary;
            AddNote(new string('A', 3000));
            Check("hidden assistant does not measure the payload on an edit", disclosureChanges, 0);
            inspectorTabs.SelectedIndex = 4; // Assistant tab
            Pump(4);
            Check("opening the assistant shows the current payload size", disclosure.Text, Expected());
            AddNote(new string('B', 3000));
            Check("an edit updates the payload size on screen", disclosure.Text, Expected());
            inspectorTabs.SelectedIndex = 0;
            Pump(4);
            disclosureChanges = 0;
            AddNote(new string('C', 3000));
            Check("leaving the assistant stops measuring again", disclosureChanges, 0);
            inspectorTabs.SelectedIndex = 4;
            Pump(4);
            Check("returning to the assistant shows the latest payload size", disclosure.Text, Expected());

            Check("Assistant tab is present at index 4", inspectorTabs.SelectedIndex == 4 && inspectorTabs.ItemCount == 5, true);
            Check("empty state shown when no key is saved", assistant.ShowEmptyState && !assistant.HasApiKey, true);
            Check("settings start expanded without key", assistant.IsSettingsExpanded, true);
            Check("disclosure defaults to redacted sample values and no image",
                assistant.DisclosureText.Contains("sample values redacted", StringComparison.Ordinal) &&
                assistant.DisclosureText.Contains("no image", StringComparison.Ordinal), true);

            // 1. Missing API key must fail fast with zero network/client calls.
            assistant.PromptText = "Add a title";
            WaitForTask(assistant.SendPromptAsync());
            Check("missing key makes zero client calls", fakeFactory.CreateCount, 0);
            Check("missing key records an error message", assistant.Messages.Any(m => m.IsError && m.Text.Contains("API key is missing", StringComparison.Ordinal)), true);

            // 2. Save key via DPAPI store and verify ciphertext + cleared input box.
            assistant.ApiKeyInput = "sk-ant-e2e-fake-key-98765";
            assistant.SaveApiKeyCommand.Execute(null);
            Pump();
            Check("key saved sets HasApiKey and clears plaintext input", assistant.HasApiKey && string.IsNullOrEmpty(assistant.ApiKeyInput), true);
            Check("DPAPI file on disk does not contain plaintext key",
                File.Exists(secretsPath) && !File.ReadAllText(secretsPath).Contains("sk-ant-e2e-fake-key-98765", StringComparison.Ordinal), true);

            // 3. Toggle disclosure flags and confirm summary reflects both.
            assistant.IncludeSampleValues = true;
            assistant.IncludeLabelImage = true;
            Pump();
            Check("disclosure updates for samples and image",
                assistant.DisclosureText.Contains("sample values included", StringComparison.Ordinal) &&
                assistant.DisclosureText.Contains("image attached", StringComparison.Ordinal), true);
            assistant.IncludeSampleValues = false;
            assistant.IncludeLabelImage = false;
            Pump();

            // 4. Scripted tool-error recovery -> proposal with before/after thumbnails -> Discard leaves label untouched.
            var locked = new TextElement { Text = "LOCKED HEADER", X = 20, Y = 20, FontHeightDots = 30, IsLocked = true };
            designer.Document.Elements.Add(locked);
            designer.NotifyDocumentEdited();
            int initialCount = designer.Document.Elements.Count;

            fakeClient.Enqueue(new AiChatResponse("Trying to move locked field.",
            [
                new AiToolCall("c1", "propose_edit", new JsonObject
                {
                    ["ops"] = new JsonArray
                    {
                        new JsonObject { ["op"] = "move", ["id"] = locked.Id.ToString(), ["x"] = 99, ["y"] = 20 },
                    },
                }),
            ]));
            fakeClient.Enqueue(new AiChatResponse("Locked; adding two new elements instead.",
            [
                new AiToolCall("c2", "propose_edit", new JsonObject
                {
                    ["ops"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["op"] = "add",
                            ["element"] = new JsonObject
                            {
                                ["$type"] = "text",
                                ["X"] = 20,
                                ["Y"] = 80,
                                ["Text"] = "SKU-100",
                                ["FontHeightDots"] = 32,
                            },
                        },
                        new JsonObject
                        {
                            ["op"] = "add",
                            ["element"] = new JsonObject
                            {
                                ["$type"] = "text",
                                ["X"] = 20,
                                ["Y"] = 130,
                                ["Text"] = "LOT-42",
                                ["FontHeightDots"] = 28,
                            },
                        },
                    },
                }),
            ]));
            fakeClient.Enqueue(new AiChatResponse("Prepared SKU and LOT fields.", []));

            assistant.PromptText = "Add SKU and LOT fields";
            WaitForTask(assistant.SendPromptAsync());

            Check("proposal ready with 2 ops after error recovery", assistant.HasPendingProposal && assistant.ProposalOps.Count == 2, true);
            Check("before and after thumbnails decoded", assistant.BeforePreview is not null && assistant.AfterPreview is not null, true);
            Check("open document untouched before Apply", designer.Document.Elements.Count, initialCount);

            // Capture screenshots of the Assistant tab with a live before/after proposal at maximized and reduced sizes.
            SaveWindowShot(window, 1920, 1040, Path.Combine(AppContext.BaseDirectory, "assistant-maximized.png"));
            SaveWindowShot(window, 1024, 680, Path.Combine(AppContext.BaseDirectory, "assistant-reduced.png"));

            assistant.DiscardProposalCommand.Execute(null);
            Pump();
            Check("Discard clears proposal and keeps document unchanged", !assistant.HasPendingProposal && designer.Document.Elements.Count == initialCount, true);

            // 5. New proposal -> Apply in 1 undo step -> single Undo reverts both added elements.
            fakeClient.Enqueue(new AiChatResponse("Adding two fields.",
            [
                new AiToolCall("c3", "propose_edit", new JsonObject
                {
                    ["ops"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["op"] = "add",
                            ["element"] = new JsonObject
                            {
                                ["$type"] = "text",
                                ["X"] = 20,
                                ["Y"] = 80,
                                ["Text"] = "SKU-200",
                                ["FontHeightDots"] = 32,
                            },
                        },
                        new JsonObject
                        {
                            ["op"] = "add",
                            ["element"] = new JsonObject
                            {
                                ["$type"] = "text",
                                ["X"] = 20,
                                ["Y"] = 130,
                                ["Text"] = "LOT-99",
                                ["FontHeightDots"] = 28,
                            },
                        },
                    },
                }),
            ]));
            fakeClient.Enqueue(new AiChatResponse("Ready to apply.", []));

            assistant.PromptText = "Add SKU-200 and LOT-99";
            WaitForTask(assistant.SendPromptAsync());
            Check("second proposal ready", assistant.HasPendingProposal, true);

            assistant.ApplyProposalCommand.Execute(null);
            Pump(4);
            Check("Apply adds both elements", designer.Document.Elements.Count, initialCount + 2);
            Check("Apply clears pending proposal", !assistant.HasPendingProposal, true);

            designer.UndoCommand.Execute(null);
            Pump(4);
            Check("single Undo reverts entire assistant proposal", designer.Document.Elements.Count, initialCount);

            // 6. Cancel mid-loop leaves document untouched and exits busy state.
            var started = new ManualResetEventSlim(false);
            fakeClient.Enqueue(async (_, ct) =>
            {
                started.Set();
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return new AiChatResponse("Should not complete", []);
            });

            assistant.PromptText = "Long running request";
            Task slowTask = assistant.SendPromptAsync();
            Check("mid-loop cancel triggers while busy", started.Wait(TimeSpan.FromSeconds(3)) && assistant.IsBusy, true);
            assistant.CancelTurnCommand.Execute(null);
            WaitForTask(slowTask);
            Check("cancel resets busy state with no proposal", !assistant.IsBusy && !assistant.HasPendingProposal, true);
            Check("cancel leaves document unchanged", designer.Document.Elements.Count, initialCount);

            // 7. New document clears any pending proposal from the previous epoch.
            var pending = new AiChatResponse("Adding temp element.",
            [
                new AiToolCall("c4", "propose_edit", new JsonObject
                {
                    ["ops"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["op"] = "add",
                            ["element"] = new JsonObject
                            {
                                ["$type"] = "text",
                                ["X"] = 10,
                                ["Y"] = 10,
                                ["Text"] = "STALE",
                                ["FontHeightDots"] = 24,
                            },
                        },
                    },
                }),
            ]);
            fakeClient.Enqueue(pending);
            fakeClient.Enqueue(new AiChatResponse("Proposed.", []));
            assistant.PromptText = "Add a temporary field";
            WaitForTask(assistant.SendPromptAsync());
            designer.Document.Elements.Add(new LabelForge.Core.Model.TextElement { Text = "operator" });
            designer.NotifyDocumentEdited();
            string afterEdit = designer.SerializeDocument();
            assistant.ApplyProposalCommand.Execute(null);
            Check("editing the same label invalidates the proposed operation",
                !assistant.HasPendingProposal && designer.SerializeDocument() == afterEdit, true);
            var delayed = new TaskCompletionSource<AiChatResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            fakeClient.Enqueue((_, ct) => delayed.Task.WaitAsync(ct));
            fakeClient.Enqueue(new AiChatResponse("Proposed.", []));
            assistant.PromptText = "Wait while the label changes";
            Task waiting = assistant.SendPromptAsync();
            designer.Document.Elements.Add(new LabelForge.Core.Model.TextElement { Text = "newer" });
            designer.NotifyDocumentEdited();
            delayed.SetResult(pending);
            WaitForTask(waiting);
            Check("a delayed response cannot offer a stale edit", assistant.HasPendingProposal, false);
            fakeClient.Enqueue(pending);
            fakeClient.Enqueue(new AiChatResponse("Proposed.", []));
            assistant.PromptText = "Add temp";
            WaitForTask(assistant.SendPromptAsync());
            Check("proposal created before New", assistant.HasPendingProposal, true);
            designer.NewDocumentCommand.Execute(null);
            Pump(4);
            Check("New document clears stale proposal", !assistant.HasPendingProposal, true);

            // 8. Clear API key removes secret from DPAPI store.
            assistant.ClearApiKeyCommand.Execute(null);
            Pump();
            Check("Clear key removes DPAPI secret", !assistant.HasApiKey && !secretStore.HasSecret(AiModelCatalog.SecretKeyName(AiProviderKind.Anthropic)), true);

            // 9. A settings save failure is reported instead of silently dropped.
            var saveErrors = new List<string>();
            using var failingAssistant = new AiAssistantViewModel(
                getDocument: () => new LabelDocument(),
                getEpoch: () => 0,
                getCheckOptions: () => new LabelForge.Core.Checks.LabelCheckOptions(),
                applyProposal: _ => null,
                getSettings: () => new UserSettings(),
                saveSettings: _ => "disk full",
                notify: saveErrors.Add,
                renderer: new LabelForge.Core.Rendering.BinaryKitsRenderer(),
                secretStore: new InMemoryAiSecretStore());
            failingAssistant.IncludeSampleValues = true;
            Pump();
            Check("settings save failure is reported by the assistant",
                saveErrors.Any(message => message.Contains("disk full", StringComparison.Ordinal)), true);
        }
        finally
        {
            vm.Designer.ShutDown();
            window.Close();
            if (File.Exists(secretsPath))
            {
                File.Delete(secretsPath);
            }
        }

        Console.WriteLine($"{graded} ai-assistant checks graded, {disagreed.Count} disagreed");
        foreach (string d in disagreed)
        {
            Console.WriteLine($"DISAGREED: {d}");
        }

        return disagreed.Count == 0 ? 0 : 1;
    }

    private static void SaveWindowShot(Window window, int width, int height, string path)
    {
        window.Width = width;
        window.Height = height;
        window.UpdateLayout();
        for (int i = 0; i < 4; i++)
        {
            Dispatcher.UIThread.RunJobs();
        }

        using var rtb = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
        rtb.Render(window);
        rtb.Save(path, PngBitmapEncoderOptions.Default);
    }
}
