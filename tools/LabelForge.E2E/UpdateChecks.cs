using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using LabelForge.App.Services;
using LabelForge.App.ViewModels;
using LabelForge.App.Views;
using LabelForge.Core.Io;
using LabelForge.Core.Model;

/// <summary>
/// Help &gt; Check for Updates and About, against a stand-in update source: the real one
/// is the public release feed, and a test run must not call a third party. Covers what
/// each answer says, that an update never restarts over unsaved work without asking, and
/// that a restart leaves no recovery snapshot behind.
/// </summary>
internal static class UpdateChecks
{
    private sealed class FakeUpdates : IAppUpdates
    {
        public bool IsInstalled { get; set; }
        public string CurrentVersion => "0.4.0";
        public AppUpdate? Next { get; set; }
        public Exception? Failure { get; set; }
        public int Checks;
        public int Downloads;
        public int Applies;

        public Task<AppUpdate?> CheckAsync(CancellationToken cancellationToken = default)
        {
            Checks++;
            return Failure is { } failure ? Task.FromException<AppUpdate?>(failure) : Task.FromResult(Next);
        }

        /// <summary>Holds a download open until it is completed, for what happens while
        /// one is in progress.</summary>
        public TaskCompletionSource? Gate { get; set; }

        public Task DownloadAsync(AppUpdate update, Action<int>? progress, CancellationToken cancellationToken = default)
        {
            Downloads++;
            progress?.Invoke(100);
            return Gate?.Task ?? Task.CompletedTask;
        }

        public bool FailRestart { get; set; }
        public void PrepareRestart(AppUpdate update)
        {
            if (FailRestart) throw new IOException("Updater could not start");
            Applies++;
        }
    }

    public static void Run(string scratch, Action<string, object?, object?> check)
    {
        string dir = Path.Combine(scratch, "updates-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string recovery = Path.Combine(dir, "recovery");
        var fake = new FakeUpdates();
        var crashLogs = new CrashLogStore(Path.Combine(dir, "logs"));
        var vm = new MainViewModel(
            new LabelForge.Core.Media.UserMediaStore(Path.Combine(dir, "media.json")),
            new LabelForge.Core.Fields.FieldCatalogStore(Path.Combine(dir, "fields.json")),
            new RecoveryStore(recovery, "updates"),
            () => new LabelForge.Core.Rendering.BinaryKitsRenderer(),
            new LabelForge.Core.Settings.UserSettingsStore(Path.Combine(dir, "settings.json")),
            recentFilesPath: Path.Combine(dir, "recent.json"),
            updates: fake,
            crashLogs: crashLogs,
            userPrinterStore: new LabelForge.Core.Printers.UserPrinterStore(Path.Combine(dir, "printers.json")),
            virtualPrinterStore: new LabelForge.Core.Printing.VirtualPrinterStore(Path.Combine(dir, "virtual-printer")));
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        E2EPump.Pump(300);
        var view = window.GetVisualDescendants().OfType<DesignerView>().Single();
        DesignerViewModel d = vm.Designer;

        check("updates: Help offers Check for Updates, About, Copy Diagnostic Info and Open Logs Folder",
            window.GetLogicalDescendants().OfType<MenuItem>()
                .Where(m => m.Name is "CheckUpdatesMenu" or "AboutMenu" or "CopyDiagnosticsMenu" or "OpenLogsMenu")
                .Select(m => m.Name).Distinct().Count(), 4);

        string diag = view.BuildDiagnosticInfo();
        check("diagnostics: includes version, runtime and scratch logs directory",
            diag.Contains("LabelForge: 0.4.0", StringComparison.Ordinal)
            && diag.Contains("Runtime:", StringComparison.Ordinal)
            && diag.Contains(crashLogs.DirectoryPath, StringComparison.Ordinal), true);
        check("diagnostics: crash log store writes into scratch folder",
            crashLogs.WriteException("Harness", new InvalidOperationException("check"), "0.4.0")
            && File.Exists(crashLogs.ActiveLogPath), true);

        Task run = view.CheckForUpdatesAsync(window);
        E2EPump.Pump(300);
        check("updates: a build folder says updates come with the installed app",
            Heading(window), "Updates come with the installed app");
        check("updates: a build folder never asks the feed", fake.Checks, 0);
        Answer(window, primary: true);
        check("updates: the message closes", run.IsCompleted, true);

        fake.IsInstalled = true;
        run = view.CheckForUpdatesAsync(window);
        E2EPump.Pump(300);
        check("updates: no newer release says it is up to date", Heading(window), "LabelForge is up to date");
        Answer(window, primary: true);

        fake.Failure = new IOException("network unreachable");
        run = view.CheckForUpdatesAsync(window);
        E2EPump.Pump(300);
        check("updates: a failed check says why", Heading(window), "Could not check for updates");
        Answer(window, primary: true);
        fake.Failure = null;

        fake.Next = new AppUpdate("0.5.0", new object());
        run = view.CheckForUpdatesAsync(window);
        E2EPump.Pump(300);
        check("updates: a newer release is offered", Heading(window), "LabelForge 0.5.0 is available");
        Answer(window, primary: false);
        check("updates: Later downloads nothing", fake.Downloads, 0);

        // Unsaved work: Update and restart asks first, and Cancel stops everything.
        d.NewDocumentCommand.Execute(null);
        d.Document.Elements.Add(new TextElement { X = 20, Y = 20, Text = "unsaved", FontHeightDots = 30 });
        d.NotifyDocumentEdited();
        E2EPump.Pump(400);
        run = view.CheckForUpdatesAsync(window);
        E2EPump.Pump(300);
        Answer(window, primary: true);
        Window? unsaved = window.OwnedWindows.FirstOrDefault(w => w is UnsavedChangesWindow && w.IsVisible);
        check("updates: unsaved work is asked about before the restart", unsaved is not null, true);
        unsaved?.GetLogicalDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "CancelButton")
            ?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        E2EPump.Pump(300);
        check("updates: Cancel keeps the work and does not update",
            fake.Downloads == 0 && fake.Applies == 0 && d.Document.Elements.Count == 1, true);

        // A download takes a while and the window stays usable. Edits made meanwhile are
        // asked about again before the restart, and a second Check for Updates waits for
        // the first instead of starting another download.
        d.NewDocumentCommand.Execute(null);
        E2EPump.Pump(400);
        fake.Gate = new TaskCompletionSource();
        run = view.CheckForUpdatesAsync(window);
        E2EPump.Pump(300);
        Answer(window, primary: true);
        int checksSoFar = fake.Checks;
        Task again = view.CheckForUpdatesAsync(window);
        E2EPump.Pump(200);
        check("updates: a second check waits for the download in progress",
            again.IsCompleted && fake.Checks == checksSoFar, true);
        d.Document.Elements.Add(new TextElement { X = 20, Y = 60, Text = "typed meanwhile", FontHeightDots = 30 });
        d.NotifyDocumentEdited();
        E2EPump.Pump(300);
        fake.Gate.SetResult();
        E2EPump.Pump(300);
        unsaved = window.OwnedWindows.FirstOrDefault(w => w is UnsavedChangesWindow && w.IsVisible);
        check("updates: edits made during the download are asked about", unsaved is not null, true);
        unsaved?.GetLogicalDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "CancelButton")
            ?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        E2EPump.Pump(300);
        check("updates: Cancel then keeps them and does not restart",
            fake.Applies == 0 && d.Document.Elements.Count == 1, true);
        fake.Gate = null;
        int downloadsSoFar = fake.Downloads;

        // Clean label: it downloads, ends the session and restarts, leaving nothing to recover.
        d.NewDocumentCommand.Execute(null);
        E2EPump.Pump(400);
        run = view.CheckForUpdatesAsync(window);
        E2EPump.Pump(300);
        Answer(window, primary: true);
        E2EPump.Pump(300);
        check("updates: Update and restart downloads and applies once",
            $"{fake.Downloads - downloadsSoFar},{fake.Applies}", "1,1");
        check("updates: the restart leaves no recovery snapshot",
            Directory.Exists(recovery) ? Directory.GetFiles(recovery, "*.recovery.json").Length : 0, 0);

        // About shows the version the update source reports.
        var about = new AboutWindow(fake.CurrentVersion);
        about.Show(window);
        E2EPump.Pump(200);
        check("updates: About shows the version",
            about.GetLogicalDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Name == "VersionText")?.Text, "Version 0.4.0");
        check("updates: About links the source and both licenses",
            about.GetLogicalDescendants().OfType<Button>().Count(b => b.Name is "GitHubButton" or "LicenseButton" or "NoticesButton"), 3);
        about.Close();
        window.Close();
        E2EPump.Pump(200);

        string blockedSettings = Path.Combine(dir, "blocked-settings.json");
        Directory.CreateDirectory(blockedSettings);
        var silentSource = new FakeUpdates { IsInstalled = true };
        var silentShell = new MainViewModel(
            new LabelForge.Core.Media.UserMediaStore(Path.Combine(dir, "media.json")),
            new LabelForge.Core.Fields.FieldCatalogStore(Path.Combine(dir, "fields.json")),
            new RecoveryStore(Path.Combine(dir, "silent-recovery"), "silent"),
            () => new LabelForge.Core.Rendering.BinaryKitsRenderer(),
            new LabelForge.Core.Settings.UserSettingsStore(blockedSettings),
            recentFilesPath: Path.Combine(dir, "recent.json"), updates: silentSource, crashLogs: crashLogs,
            userPrinterStore: new LabelForge.Core.Printers.UserPrinterStore(Path.Combine(dir, "printers.json")),
            virtualPrinterStore: new LabelForge.Core.Printing.VirtualPrinterStore(Path.Combine(dir, "virtual-printer")),
            printLogStore: new LabelForge.Core.Printing.PrintLogStore(Path.Combine(dir, "history.jsonl")),
            aiSecretStore: new LabelForge.Core.Settings.InMemoryAiSecretStore());
        silentShell.Designer.StatusText = string.Empty;
        silentShell.Designer.CheckForUpdatesSilentlyAsync(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero))
            .GetAwaiter().GetResult();
        string settingsError = LabelForge.App.Localization.Localizer.T("Status.CouldNotSaveSettings");
        string settingsErrorPrefix = settingsError.Split("{0}")[0].TrimEnd(':', ' ');
        check("updates: a failed silent check settings save is reported",
            silentShell.Designer.StatusText.StartsWith(settingsErrorPrefix, StringComparison.Ordinal), true);
        silentShell.Designer.ShutDown();

        CheckRestart("viewer-before", duringDownload: false, fail: false);
        CheckRestart("viewer-during", duringDownload: true, fail: false);
        CheckRestart("restart-failure", duringDownload: false, fail: true);

        void CheckRestart(string name, bool duringDownload, bool fail)
        {
            var source = new FakeUpdates { IsInstalled = true, Next = fake.Next, FailRestart = fail };
            var snapshots = new RecoveryStore(recovery, name);
            var shell = new MainViewModel(
                new LabelForge.Core.Media.UserMediaStore(Path.Combine(dir, "media.json")),
                new LabelForge.Core.Fields.FieldCatalogStore(Path.Combine(dir, "fields.json")),
                snapshots, () => new LabelForge.Core.Rendering.BinaryKitsRenderer(),
                new LabelForge.Core.Settings.UserSettingsStore(Path.Combine(dir, "settings.json")),
                recentFilesPath: Path.Combine(dir, "recent.json"), updates: source, crashLogs: crashLogs,
                userPrinterStore: new LabelForge.Core.Printers.UserPrinterStore(Path.Combine(dir, "printers.json")),
                virtualPrinterStore: new LabelForge.Core.Printing.VirtualPrinterStore(Path.Combine(dir, "virtual-printer")),
                printLogStore: new LabelForge.Core.Printing.PrintLogStore(Path.Combine(dir, "history.jsonl")),
                aiSecretStore: new LabelForge.Core.Settings.InMemoryAiSecretStore());
            var owner = new MainWindow { DataContext = shell };
            owner.Show();
            E2EPump.Pump(200);
            var panel = owner.GetVisualDescendants().OfType<DesignerView>().Single();
            shell.Viewer.LoadZpl("^XA^FDoriginal^FS^XZ");
            const string edit = "^XA^FDuncommitted^FS^XZ";
            if (duringDownload) source.Gate = new TaskCompletionSource();
            else if (!fail) shell.Viewer.ZplText = edit;
            var updating = panel.CheckForUpdatesAsync(owner);
            E2EPump.Pump(300);
            Answer(owner, primary: true);
            if (duringDownload)
            {
                shell.Viewer.ZplText = edit;
                source.Gate!.SetResult();
                E2EPump.Pump(300);
            }
            if (!fail)
            {
                var prompt = owner.OwnedWindows.OfType<UnsavedChangesWindow>().FirstOrDefault(w => w.IsVisible);
                check($"updates: {name} asks about Viewer edits", prompt is not null, true);
                prompt?.GetLogicalDescendants().OfType<Button>().First(b => b.Name == "CancelButton")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                E2EPump.Pump(200);
                check($"updates: {name} Cancel prevents restart and keeps the edit",
                    updating.IsCompletedSuccessfully && source.Applies == 0 && source.Downloads == (duringDownload ? 1 : 0)
                    && shell.Viewer.IsDirty && shell.Viewer.ZplText == edit, true);
            }
            else
            {
                check("updates: the restart error is shown", Heading(owner), "Could not restart into the update");
                Answer(owner, primary: true);
                shell.Designer.Document.Elements.Add(new TextElement { Text = "after restart error", FontHeightDots = 28 });
                shell.Designer.NotifyDocumentEdited();
                E2EPump.Pump(600);
                check("updates: a failed restart keeps recovery active", File.Exists(snapshots.SnapshotPath), true);
            }

            shell.Viewer.LoadZpl("");
            shell.Designer.NewDocumentCommand.Execute(null);
            owner.Close();
            shell.ShutDown();
        }
    }

    private static string? Heading(Window owner) =>
        owner.OwnedWindows.OfType<MessageWindow>().FirstOrDefault(w => w.IsVisible)?
            .GetLogicalDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Name == "HeadingText")?.Text;

    private static void Answer(Window owner, bool primary)
    {
        owner.OwnedWindows.OfType<MessageWindow>().FirstOrDefault(w => w.IsVisible)?
            .GetLogicalDescendants().OfType<Button>()
            .FirstOrDefault(b => b.Name == (primary ? "PrimaryButton" : "SecondaryButton"))
            ?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        E2EPump.Pump(300);
    }
}
