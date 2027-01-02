using System;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LabelForge.App.Localization;
using LabelForge.Core.Io;
using LabelForge.Core.Printing;

namespace LabelForge.App.ViewModels;

/// <summary>The application shell: a designer tab and a raw ZPL viewer tab.</summary>
public partial class MainViewModel : ViewModelBase
{
    /// <summary>Tab indices, in the order the shell declares them.</summary>
    public const int DesignerTab = 0;

    public const int ViewerTab = 1;

    private bool _shutDown;

    public void ShutDown()
    {
        if (_shutDown) return;
        _shutDown = true;
        Viewer.ShutDown();
        Designer.ShutDown();
    }

    /// <param name="userMediaStore">Where the user's own media presets live.</param>
    /// <param name="fieldCatalogStore">Where the imported field catalogs live.</param>
    /// <param name="recoveryStore">Where crash snapshots live, the Viewer's included.</param>
    /// <param name="comparisonRenderer">What the viewer's compare mode measures against.</param>
    /// <param name="userSettingsStore">Where per-machine editing preferences live.</param>
    /// <param name="clipboard">The platform element clipboard; null keeps copies within this designer.</param>
    /// <param name="recentFilesPath">Scratch recent-file storage for QA; null uses the per-user file.</param>
    /// <param name="updates">Where updates are checked; null uses the GitHub Releases feed.</param>
    /// <remarks>Inject scratch stores and an offline comparison renderer in the harness.
    /// Clipboard checks use Avalonia's headless clipboard, never the user's OS clipboard.</remarks>
    public MainViewModel(
        LabelForge.Core.Media.UserMediaStore? userMediaStore = null,
        LabelForge.Core.Fields.FieldCatalogStore? fieldCatalogStore = null,
        LabelForge.Core.Io.RecoveryStore? recoveryStore = null,
        Func<LabelForge.Core.Rendering.IZplRenderer>? comparisonRenderer = null,
        LabelForge.Core.Settings.UserSettingsStore? userSettingsStore = null,
        Services.IElementClipboard? clipboard = null,
        string? recentFilesPath = null,
        Services.IAppUpdates? updates = null,
        CrashLogStore? crashLogs = null,
        LabelForge.Core.Printers.UserPrinterStore? userPrinterStore = null,
        LabelForge.Core.Printing.VirtualPrinterStore? virtualPrinterStore = null,
        LabelForge.Core.Printing.PrintLogStore? printLogStore = null,
        string? aiBridgePipePrefix = null,
        LabelForge.Core.Settings.IAiSecretStore? aiSecretStore = null,
        LabelForge.Ai.Assistant.IAiChatClientFactory? aiChatClientFactory = null,
        Services.IWindowsPrintQueues? viewerQueues = null)
    {
        LabelForge.Core.Printing.PrintLogStore sharedPrintLogs = printLogStore ?? new LabelForge.Core.Printing.PrintLogStore();
        recoveryStore ??= new RecoveryStore();
        Designer = new DesignerViewModel(
            userMediaStore, fieldCatalogStore, recoveryStore, userSettingsStore, clipboard, recentFilesPath, updates, crashLogs, userPrinterStore, sharedPrintLogs, aiBridgePipePrefix, aiSecretStore, aiChatClientFactory);
        Viewer = new ViewerViewModel(
            comparisonRenderer,
            virtualPrinterStore,
            sharedPrintLogs,
            () => Designer.KeepPrintLogZpl,
            () => Designer.GetViewerFieldCompletions(),
            windowsQueues: viewerQueues,
            recoveryStore: recoveryStore.ForViewer());
        Viewer.ImportIntoDesignerRequested += async (zpl, name, sources) =>
        {
            if (!await CanReplaceDesignerAsync())
            {
                return;
            }

            Designer.ImportZplDocument(zpl, name, sources);
            SelectedTab = DesignerTab;
        };
        Designer.OpenInViewerRequested += async (zpl, widthMm, heightMm, dpmm, name) =>
        {
            DocumentSources sources = Designer.Sources;
            if (!await Viewer.CanReplaceAsync())
            {
                return;
            }

            Viewer.OpenFromDesigner(zpl, widthMm, heightMm, dpmm, name, sources);
            SelectedTab = ViewerTab;
        };

        Designer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(DesignerViewModel.DocumentName) or nameof(DesignerViewModel.IsDirty))
            {
                OnPropertyChanged(nameof(WindowTitle));
            }
        };
        Viewer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ViewerViewModel.DocumentName) or nameof(ViewerViewModel.IsDirty))
            {
                OnPropertyChanged(nameof(WindowTitle));
            }
        };
    }

    [RelayCommand]
    private async Task RecoverZplAsync()
    {
        if (await Viewer.RecoverAsync())
        {
            SelectedTab = ViewerTab;
        }
    }

    internal Func<Task<bool>>? ConfirmDesignerReplacement { get; set; }

    private Task<bool> CanReplaceDesignerAsync() => Designer.HasUnsavedChanges
        ? ConfirmDesignerReplacement?.Invoke() ?? Task.FromResult(false)
        : Task.FromResult(true);

    /// <summary>Opens the file a job was printed from, as it is now.</summary>
    /// <returns>Whether it opened, or null when the user kept the work already open.</returns>
    public async Task<bool?> OpenPrintLogFileAsync(PrintLogEntry entry)
    {
        string path = entry.DocumentPath;
        bool label = path.EndsWith(".lfl", StringComparison.OrdinalIgnoreCase);
        if (!await (label ? CanReplaceDesignerAsync() : Viewer.CanReplaceAsync()))
        {
            return null;
        }

        bool? opened = label ? await Designer.OpenLabelFileAsync(path) : Viewer.OpenFile(path) is not null;
        if (opened != true)
        {
            return opened;
        }

        SelectedTab = label ? DesignerTab : ViewerTab;
        return true;
    }

    /// <summary>Shows the ZPL a job sent, whatever its file holds now.</summary>
    /// <returns>As in <see cref="OpenPrintLogFileAsync"/>.</returns>
    public async Task<bool?> ViewPrintedJobAsync(PrintLogEntry entry)
    {
        if (Designer.PrintLogs.ReadJob(entry) is not { } job)
        {
            return false;
        }

        if (!await Viewer.CanReplaceAsync())
        {
            return null;
        }

        Viewer.LoadPrintedJob(job, $"print-{entry.ShortHash}.zpl");
        SelectedTab = ViewerTab;
        return true;
    }

    public DesignerViewModel Designer { get; }

    public ViewerViewModel Viewer { get; }

    /// <summary>Which tab is showing. A property rather than a view concern because
    /// opening a file decides where it belongs, and only the shell knows both halves.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    public partial int SelectedTab { get; set; }

    /// <summary>
    /// The window title follows the tab on show: the label's name with an asterisk while
    /// it has unsaved changes, or the ZPL file the viewer opened. Name first, as Windows
    /// editors do, so the taskbar still tells two windows apart when it truncates.
    /// </summary>
    public string WindowTitle => SelectedTab == ViewerTab
        ? Viewer.IsDirty
            ? $"{Viewer.DocumentName ?? Localizer.T("Common.Untitled")}* - LabelForge"
            : Viewer.DocumentName is { } zpl ? $"{zpl} - LabelForge" : "LabelForge"
        : $"{Designer.DocumentName}{(Designer.IsDirty ? "*" : string.Empty)} - LabelForge";

    /// <summary>
    /// Opens a file the app was started with: a double-clicked .lfl, a file dropped on the
    /// executable, or "Open with".
    ///
    /// The kind decides the tab, because the two are genuinely different acts. A label is
    /// the thing the designer edits. A ZPL file goes to the viewer rather than through the
    /// designer's ZPL import, which has choices attached (which block, which density) that
    /// nobody asked to make by double-clicking something.
    ///
    /// A crash-recovery offer already on screen is deliberately left alone. It is an offer,
    /// so it changes nothing until it is taken, and discarding somebody's unsaved work
    /// because they opened an unrelated file would be the worse mistake by far.
    /// </summary>
    /// <returns>True when the file was opened.</returns>
    public async Task<bool> OpenStartupFileAsync(StartupFile file)
    {
        switch (file.Kind)
        {
            case StartupFileKind.Label:
                SelectedTab = DesignerTab;
                return await Designer.OpenLabelFileAsync(file.Path) == true;

            case StartupFileKind.Zpl:
                SelectedTab = ViewerTab;
                return Viewer.OpenFile(file.Path) is not null;

            default:
                // Named, not ignored. A file handed to the app and silently dropped looks
                // exactly like the app failing to start.
                SelectedTab = DesignerTab;
                Designer.StatusText = Localizer.F(
                    "Status.UnsupportedStartupFile",
                    System.IO.Path.GetExtension(file.Path),
                    StartupFile.LabelExtension);
                return false;
        }
    }
}
