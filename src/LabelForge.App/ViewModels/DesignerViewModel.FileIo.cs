using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LabelForge.App.Localization;
using LabelForge.Core.Editing;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using LabelForge.Core.Settings;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;

namespace LabelForge.App.ViewModels;

public partial class DesignerViewModel
{
    /// <summary>Recently opened or saved .lfl paths, newest first.</summary>
    public ObservableCollection<string> RecentFiles { get; }

    public bool HasRecentFiles => RecentFiles.Count > 0;


    /// <summary>Path of the open .lfl file; null until first save.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DocumentName))]
    public partial string? CurrentFilePath { get; set; }

    /// <summary>What the window title calls the label: its file name, or Untitled
    /// before it has one.</summary>
    public string DocumentName =>
        CurrentFilePath is { } path ? Path.GetFileName(path) : Localizer.T("Common.Untitled");

    /// <summary>
    /// Whether the label differs from what was last opened or saved.
    ///
    /// A comparison of serialized documents rather than a flag set by every edit, so
    /// undoing back to the saved state reads as unmodified again and no edit path can
    /// forget to set it. It is refreshed from strings the undo history and the recovery
    /// snapshot already produce; <see cref="HasUnsavedChanges"/> is the exact answer at
    /// the moment one is needed.
    /// </summary>
    [ObservableProperty]
    public partial bool IsDirty { get; set; }

    /// <summary>The document as last opened or saved; null when it has never matched
    /// a file, as with recovered work, which stays modified until it is saved.</summary>
    private string? _savedState;
    private byte[]? _savedProjectBytes;
    private bool _savingProject;
    internal SaveConflictException? SaveConflict { get; private set; }

    /// <summary>Set once the user has chosen to throw the changes away, so shutting down
    /// clears the recovery snapshot instead of keeping it for the next start.</summary>
    private bool _discardAccepted;

    /// <summary>True when the label has changes that are in no file. Serializes the
    /// document now, so an edit the render has not reached yet still counts.</summary>
    public bool HasUnsavedChanges
    {
        get
        {
            UpdateDirty(SerializeDocument());
            return IsDirty;
        }
    }

    private void UpdateDirty(string? state) =>
        IsDirty = !string.Equals(state, _savedState, StringComparison.Ordinal);

    /// <summary>Takes the current document as the saved one.</summary>
    private void MarkClean()
    {
        _savedState = _history.Current ?? SerializeDocument();
        _discardAccepted = false;
        IsDirty = false;
    }

    /// <summary>The user answered the close question, so the shutdown that follows clears
    /// the snapshot instead of keeping it for the next start.</summary>
    public void AcceptDiscard() => _discardAccepted = true;

    /// <summary>
    /// Writes the label to <paramref name="path"/> and makes it the open file.
    ///
    /// The string written becomes the saved state, so an edit made while the write was
    /// in progress still reads as unsaved afterwards.
    /// </summary>
    /// <returns>False when the file could not be written; the status line says why and
    /// the label keeps its previous path.</returns>
    public async Task<bool> SaveToAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (_savingProject) return false;
        _savingProject = true;
        SaveConflict = null;
        try
        {
            return await SaveProjectAsync(path);
        }
        finally
        {
            _savingProject = false;
        }
    }

    private async Task<bool> SaveProjectAsync(string path)
    {
        var document = Document;
        string lfl = SerializeDocument();
        byte[] content = Encoding.UTF8.GetBytes(lfl);
        byte[]? baseline = _savedProjectBytes;
        if (IsDirty)
        {
            // Keep the snapshot aligned with what is about to be committed, so a crash
            // between the file write and ClearRecovery cannot offer older work back.
            SaveRecovery(lfl, path, Convert.ToHexString(SHA256.HashData(content)));
        }

        try
        {
            bool inPlace = CurrentFilePath is { } current && FileIdentity.SamePath(path, current);
            bool recovered = _savedState is null;
            DocumentSources inputs = inPlace ? _importSources.Including(_csvPath) : Sources;
            await AtomicFile.WriteAllBytesAsync(path, content, beforeCommit: () =>
            {
                inputs.CheckDestination(path);
                if (!inPlace) return;
                if (baseline is null)
                {
                    // Recovery has the editor contents, not the original disk version.
                    if (recovered) throw new SaveConflictException("SaveConflict.Source");
                    if (File.Exists(path)) throw new IOException(Localizer.T("SaveConflict.Source"));
                    return;
                }
                if (!File.Exists(path)) throw new SaveConflictException("SaveConflict.Deleted");
                if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(baseline))
                    throw new SaveConflictException("SaveConflict.Changed", allowReload: true);
            });
        }
        catch (Exception ex)
        {
            SaveConflict = ex as SaveConflictException;
            // Nothing was committed: point the snapshot back at the file still open.
            if (IsDirty) SaveRecovery(lfl);
            Notify(Localizer.F("Status.CouldNotSave", ex.Message));
            return false;
        }

        if (!ReferenceEquals(Document, document))
        {
            return false;
        }

        _savedState = lfl;
        _savedProjectBytes = content;
        _discardAccepted = false;
        CurrentFilePath = path;
        UpdateDirty(SerializeDocument());
        Notify(Localizer.F("Status.Saved", Path.GetFileName(path)));
        RegisterRecentFile(path);

        // The work is safe in its own file now, so the crash snapshot would only be a
        // false alarm on the next start.
        if (!IsDirty)
        {
            ClearRecovery();
        }

        return true;
    }


    /// <summary>
    /// Work left behind by a session that did not shut down, offered rather than restored.
    ///
    /// Never opened automatically. A snapshot is what someone was in the middle of, and
    /// deciding for them would replace whatever they meant to open this time; the offer
    /// costs one click and the alternative costs the wrong document.
    /// </summary>
    [ObservableProperty]
    public partial string RecoveryOffer { get; set; } = string.Empty;

    private Core.Io.RecoverySnapshot? _pendingRecovery;

    public bool HasRecoveryOffer => _pendingRecovery is not null;

    private void OfferRecovery()
    {
        _pendingRecovery = _recovery.ClaimLatest();
        if (_recovery.LastReadError is { Length: > 0 } readError)
        {
            Notify(Localizer.F("Recovery.ReadError", readError));
        }

        if (_pendingRecovery is null)
        {
            return;
        }

        string origin = _pendingRecovery.OriginalPath is { } path
            ? Path.GetFileName(path)
            : Localizer.T("Recovery.NeverSaved");
        RecoveryOffer = Localizer.F(
            "Recovery.Offer",
            origin,
            _pendingRecovery.SavedAtUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));
        OnPropertyChanged(nameof(HasRecoveryOffer));
    }

    /// <summary>Opens the recovered document. It deliberately arrives with no file path
    /// when it never had one, so saving asks where it goes instead of inventing a
    /// location, and with its original path when it had one.</summary>
    [RelayCommand]
    private async Task RecoverDocumentAsync()
    {
        if (_pendingRecovery is not { } snapshot)
        {
            return;
        }

        try
        {
            DocumentSources sources = DocumentSources.Empty;
            foreach (string input in snapshot.ProtectedInputs ?? [])
            {
                sources = sources.Including(input);
            }

            if (!await RestoreDocumentAsync(snapshot, sources))
            {
                return;
            }

            // Transfer the work to this session before releasing its only other copy.
            if (SaveRecovery(SerializeDocument()) is { } error)
            {
                Notify(Localizer.F("Status.CouldNotSave", error));
                return;
            }

            DismissRecovery();
        }
        catch (Exception ex)
        {
            // Keep unreadable snapshots available for a later build.
            Notify(Localizer.F("Recovery.ReadError", ex.Message));
        }
    }

    private async Task<bool> RestoreDocumentAsync(RecoverySnapshot snapshot, DocumentSources sources)
    {
        try
        {
            LoadDocument(LabelDocumentJson.Deserialize(snapshot.Lfl), snapshot.OriginalPath);
        }
        catch (Code128ReviewRequiredException review)
        {
            return await ReviewCopyAsync(review, snapshot.OriginalPath, sources) == true;
        }

        _importSources = sources;
        _savedState = null;
        IsDirty = true;
        Notify(Localizer.T("Recovery.Recovered"));
        return true;
    }

    /// <summary>Throws the snapshot away. Both answers are decisions, and only an
    /// undecided one is worth keeping for next time.</summary>
    [RelayCommand]
    private void DismissRecovery()
    {
        if (_pendingRecovery is { } snapshot)
        {
            _recovery.Discard(snapshot.SnapshotPath);
        }

        _pendingRecovery = null;
        RecoveryOffer = string.Empty;
        OnPropertyChanged(nameof(HasRecoveryOffer));
    }

    /// <summary>
    /// Takes a snapshot if the document has moved since the last one.
    ///
    /// Driven by the render pass rather than a clock, because that is what already fires
    /// on every edit and is already debounced; a timer would be a second schedule saying
    /// the same thing. Comparing against the last snapshot keeps an idle session from
    /// rewriting the same bytes.
    /// </summary>
    private void SnapshotForRecovery()
    {
        try
        {
            string lfl = SerializeDocument();
            UpdateDirty(lfl);

            // Nothing unsaved means nothing to recover, including after undoing back to
            // the saved state; a snapshot left from the edits in between would be a false
            // alarm on the next start.
            if (!IsDirty)
            {
                if (_lastSnapshot is not null)
                {
                    ClearRecovery();
                }

                return;
            }

            // Identical copies can have different save targets and protected inputs.
            if (_lastSnapshot == (lfl, CurrentFilePath, _importSources))
            {
                return;
            }

            var error = SaveRecovery(lfl);
            if (error is not null && !_snapshotWarningShown)
                Notify(Localizer.F("Recovery.WriteError", error));
            _snapshotWarningShown = error is not null;
        }
        catch (Exception ex)
        {
            if (!_snapshotWarningShown) Notify(Localizer.F("Recovery.WriteError", ex.Message));
            _snapshotWarningShown = true;
        }
    }

    private bool _snapshotWarningShown;

    /// <summary>Called when the document reaches a file of its own, and on shutdown. The
    /// snapshot's existence is what says work was lost, so it has to go the moment that
    /// stops being true.</summary>
    public void ClearRecovery()
    {
        _lastSnapshot = null;
        _recovery.Clear();
    }

    private string? SaveRecovery(string lfl)
        => SaveRecovery(lfl, CurrentFilePath, savedFileHash: null);

    private string? SaveRecovery(string lfl, string? originalPath, string? savedFileHash = null)
    {
        string? error = _recovery.Save(lfl, originalPath, _importSources.Paths, savedFileHash);
        if (error is null)
        {
            _lastSnapshot = (lfl, originalPath, _importSources);
        }

        return error;
    }


    internal string BuildCurrentZpl()
    {
        LabelDocument document = Document.CopyForRender();
        return new ZplGenerator().Generate(document, new GenerationContext { Now = DateTime.Now });
    }

    public Task<byte[]> RenderPngAsync() => RenderPngAsync(CaptureRenderRequest());

    internal Task<byte[]> RenderPngAsync(RenderRequest request) => Task.Run(() => RenderPng(request));

    private byte[] RenderPng(RenderRequest request) =>
        Core.Export.LabelImage.Png(_renderer, request.Document, request.Now, request.CsvPreviewValues);

    /// <summary>Renders the current document to a PDF page at its physical size.</summary>
    public Task<byte[]> RenderPdfAsync() => RenderPdfAsync(CaptureRenderRequest());

    internal Task<byte[]> RenderPdfAsync(RenderRequest request)
    {
        LabelDocument document = request.Document;
        return Task.Run(() => Core.Export.PdfExporter.FromPng(
            RenderPng(request), document.WidthMm, document.HeightMm, document.EffectiveCornerRadiusMm));
    }

    /// <summary>Replaces the document (new file or opened .lfl) and resets history.</summary>
    public void LoadDocument(LabelDocument document, string? path)
    {
        _savedProjectBytes = null;
        SaveConflict = null;
        _drawingElement = null;
        CancelInsert();

        // The strip offering an imported file's other labels belongs to that file. Any
        // other way of replacing the label lets go of it, or picking a block there would
        // re-import the old file over whatever was opened since.
        if (!_openingImportedBlock)
        {
            CloseImportedFile();
            _importSources = DocumentSources.Empty;
        }

        _restoring = true;
        try
        {
            if (IsCsvPinned)
            {
                CsvIssueRows.Clear();
                CsvCheckSummary = string.Empty;
            }
            else if (HasCsvLoaded)
            {
                ResetCsv();
            }

            Document = document;
            WidthMm = (decimal)document.WidthMm;
            HeightMm = (decimal)document.HeightMm;
            SelectedMedia = null;
            SelectedDensity = Densities.FirstOrDefault(d => d.Dpmm == document.Dpmm) ?? Densities[0];
            SelectedTextEncoding = TextEncodings.FirstOrDefault(e => e.Mode == document.TextEncoding) ?? TextEncodings[0];
            Selection.Clear();
        }
        finally
        {
            _restoring = false;
        }

        CurrentFilePath = path;
        OutlineFindText = string.Empty;
        NotifyPrintSettingsChanged();
        RefreshVariables();
        RefreshSampleScenarios();
        RefreshOutline();
        UpdatePrinterWarning();
        _history.Clear();
        _lastRecordTicks = 0;
        _lastCoalesceKey = null;
        RecordUndo();

        // Whatever was just loaded is the saved state: an opened file, and equally a new,
        // starter or imported label, which has nothing in it yet worth asking about.
        MarkClean();
        BumpDocumentEpoch();
        ScheduleRender();
    }


    [RelayCommand]
    private void NewDocument() =>
        LoadDocument(new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 }, path: null);

    /// <summary>
    /// Starts a new label from one of the gallery's starters.
    ///
    /// Built at the density already selected rather than at the one the starter was drawn
    /// against, which is the whole reason a starter is a layout and not a saved document:
    /// the same design has to be the same size on a 203 and a 600 dpi printer. Everything
    /// else is an ordinary new document, file path included, so saving asks where.
    /// </summary>
    public void LoadStarter(Core.Starters.StarterLabel starter)
    {
        ArgumentNullException.ThrowIfNull(starter);
        LoadDocument(starter.Create(Document.Dpmm), path: null);
        Notify(Localizer.F(
            "Status.StartedFrom",
            starter.Name,
            WidthCm.ToString("0.###", CultureInfo.InvariantCulture),
            HeightCm.ToString("0.###", CultureInfo.InvariantCulture)));
    }



    /// <summary>
    /// Replaces the document with a ZPL label read back into the model.
    ///
    /// The file is parsed at the density currently selected here, because ZPL states
    /// ^PW and ^LL in dots and never says which printer it was written for; that is a
    /// fact about the format, not a gap to paper over with a guess. The result is not
    /// given a file path: it came from a .zpl, so saving should ask where the .lfl goes
    /// rather than offering to overwrite the source.
    /// </summary>
    public void ImportZplDocument(string zpl, string sourceName, DocumentSources? sources = null)
    {
        // Parsed before anything is remembered, so a file that cannot be read leaves the
        // previous import's strip exactly as it was.
        ZplDocumentImportResult result = ZplDocumentImport.FromZpl(zpl, Document.Dpmm);
        _importedZpl = zpl;
        _importedName = sourceName;
        _importSources = sources ?? DocumentSources.Empty;
        OpenImportedBlock(result, sourceName);
    }

    /// <summary>The ZPL an import came from, kept so the file's other labels stay
    /// reachable. Real files hold several: one in the corpus holds twenty-seven, and
    /// without this an import is a one-way door onto whichever the parser picked.</summary>
    private string? _importedZpl;
    private string? _importedName;
    private DocumentSources _importSources = DocumentSources.Empty;
    public DocumentSources Sources => _importSources.Including(CurrentFilePath).Including(_csvPath);

    /// <summary>The other labels in the imported file, for the picker. Empty when the
    /// file held one, which is when there is nothing to choose between.</summary>
    public ObservableCollection<ImportedBlockViewModel> ImportedBlocks { get; } = [];

    public bool HasImportedBlocks => ImportedBlocks.Count > 1;

    /// <summary>
    /// Which label of the imported file is open.
    ///
    /// Setting it re-reads that block and replaces the document, which is what importing
    /// did in the first place. It is deliberately an explicit act on a strip that names
    /// the file, rather than something reachable by accident, because it discards whatever
    /// has been done since.
    /// </summary>
    [ObservableProperty]
    public partial ImportedBlockViewModel? SelectedImportedBlock { get; set; }

    partial void OnSelectedImportedBlockChanged(ImportedBlockViewModel? value)
    {
        if (_switchingBlock || value is null || _importedZpl is null || _importedName is null)
        {
            return;
        }

        OpenImportedBlock(
            ZplDocumentImport.FromZpl(_importedZpl, Document.Dpmm, value.Index), _importedName);
    }

    private bool _switchingBlock;

    private bool _openingImportedBlock;

    private void OpenImportedBlock(ZplDocumentImportResult result, string sourceName)
    {
        _openingImportedBlock = true;
        try
        {
            LoadDocument(result.Document, path: null);
        }
        finally
        {
            _openingImportedBlock = false;
        }

        // Rebuilt here rather than only on the first import, because the density can
        // change between one block and the next and the counts come from the parse.
        _switchingBlock = true;
        try
        {
            ImportedBlocks.Clear();
            for (int i = 0; i < result.BlockElementCounts.Count; i++)
            {
                ImportedBlocks.Add(new ImportedBlockViewModel(i, result.BlockElementCounts[i]));
            }

            SelectedImportedBlock = ImportedBlocks.FirstOrDefault(b => b.Index == result.SelectedIndex);
        }
        finally
        {
            _switchingBlock = false;
        }

        ImportedFrom = HasImportedBlocks ? sourceName : string.Empty;
        OnPropertyChanged(nameof(HasImportedBlocks));

        var notes = new List<string>();
        if (result.LabelCount > 1)
        {
            notes.Add(Localizer.F("Import.LabelOf", result.SelectedIndex + 1, result.LabelCount));
        }

        // Ahead of the warnings, because it is the one thing the user most likely has to
        // act on: a size nobody stated is the size we worked out, and only they know the
        // stock. It is kept out of the warning list itself, which is for real losses.
        if (result.MeasuredSize is { } measured)
        {
            notes.Add(measured);
        }

        notes.AddRange(result.Warnings);

        string what = result.Document.Elements.Count == 1
            ? Localizer.T("Import.ElemOne")
            : Localizer.F("Import.ElemMany", result.Document.Elements.Count);
        Notify(result.Document.Elements.Count == 0
            ? Localizer.F("Import.NothingTurned", sourceName, string.Join(" ", result.Warnings)).TrimEnd()
            : Localizer.F("Import.ImportedFrom", what, sourceName, string.Join(" ", notes)).TrimEnd());
    }

    /// <summary>Name of the file the open label came from, while more of it is reachable.</summary>
    [ObservableProperty]
    public partial string ImportedFrom { get; set; } = string.Empty;

    /// <summary>Lets go of the imported file, so the strip stops offering labels from
    /// something the user has moved on from.</summary>
    [RelayCommand]
    private void CloseImportedFile()
    {
        _importedZpl = null;
        _importedName = null;
        _switchingBlock = true;
        ImportedBlocks.Clear();
        SelectedImportedBlock = null;
        _switchingBlock = false;
        ImportedFrom = string.Empty;
        OnPropertyChanged(nameof(HasImportedBlocks));
    }

    /// <summary>
    /// Adds every graphic an existing ZPL label carries to this document as editable
    /// images (the file dialog runs in the view, like the image import).
    ///
    /// Each one lands where the source label drew it rather than under the mouse: a
    /// stamp's position relative to the rest of the layout is usually the reason to
    /// import it at all. On a smaller label some of them will land off the label, which
    /// the pasteboard shows honestly and the status line counts, instead of being
    /// silently shoved inside. The whole import is one undo step.
    /// </summary>
    public void ImportGraphicsFromZpl(string zpl, string sourceName)
    {
        ZplGraphicImportResult result = ZplGraphicImport.FromZpl(zpl);
        if (result.Graphics.Count == 0)
        {
            Notify(result.Warnings.Count > 0
                ? string.Join(" ", result.Warnings)
                : Localizer.F("Import.NoGraphics", sourceName));
            return;
        }

        int nextZ = Document.Elements.Count == 0
            ? 0
            : Document.Elements.Max(e => e.ZOrder) + 1;

        var added = new List<Element>();
        foreach (ImportedGraphic graphic in result.Graphics)
        {
            graphic.Element.ZOrder = nextZ++;
            Document.Elements.Add(graphic.Element);
            added.Add(graphic.Element);
        }

        Selection.SetMany(added);
        RecordUndo();
        ScheduleRender();

        var notes = new List<string>(result.Warnings);
        int offLabel = added.Count(
            e => !ElementPlacement.IsPrintable(e, Document));
        if (offLabel > 0)
        {
            notes.Add(offLabel == added.Count
                ? Localizer.T("Import.GraphicsAllOff")
                : Localizer.F("Import.GraphicsSomeOff", offLabel));
        }

        string what = added.Count == 1
            ? Localizer.T("Import.GraphicOne")
            : Localizer.F("Import.GraphicMany", added.Count);
        Notify(notes.Count == 0
            ? Localizer.F("Import.GraphicsDone", what, sourceName)
            : Localizer.F("Import.GraphicsDoneNotes", what, sourceName, string.Join(" ", notes)));
    }


    /// <summary>Whether the start screen opens with the app. Per machine, like the
    /// snapping preferences.</summary>
    public bool ShowStartScreen
    {
        get => _settings.ShowStartScreen;
        set
        {
            if (_settings.ShowStartScreen == value)
            {
                return;
            }

            _settings = _settings with { ShowStartScreen = value };
            OnPropertyChanged();
            if (_settingsStore.Save(_settings) is { } error)
            {
                Notify(Localizer.F("Status.CouldNotSaveSettings", error));
            }
        }
    }

    public bool CheckForUpdatesOnStartup
    {
        get => _settings.CheckForUpdatesOnStartup;
        set
        {
            if (_settings.CheckForUpdatesOnStartup == value)
            {
                return;
            }

            _settings = _settings with { CheckForUpdatesOnStartup = value };
            OnPropertyChanged();
            if (_settingsStore.Save(_settings) is { } error)
            {
                Notify(Localizer.F("Status.CouldNotSaveSettings", error));
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdateAvailable))]
    public partial string UpdateAvailableMessage { get; set; } = string.Empty;

    public bool HasUpdateAvailable => !string.IsNullOrEmpty(UpdateAvailableMessage);

    /// <summary>
    /// Runs a silent, non-blocking update check on launch at most once per 24 hours when
    /// installed via Setup and enabled in settings. Network failures are swallowed silently.
    /// </summary>
    public async Task<bool> CheckForUpdatesSilentlyAsync(
        DateTimeOffset? nowUtc = null,
        CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
        if (!Updates.IsInstalled || !_settings.ShouldCheckForUpdatesAtStartup(now))
        {
            return false;
        }

        _settings = _settings with { LastUpdateCheckUtc = now };
        if (_settingsStore.Save(_settings) is { } error)
        {
            Notify(Localizer.F("Status.CouldNotSaveSettings", error));
        }

        try
        {
            Services.AppUpdate? update = await Updates.CheckAsync(cancellationToken);
            if (update is not null)
            {
                UpdateAvailableMessage = Localizer.F("Updates.AvailableBadge", update.Version);
                return true;
            }
        }
        catch (Exception)
        {
            // Offline or GitHub unreachable: silent by design.
        }

        return false;
    }


    /// <summary>Moves (or adds) a path to the top of the recent files list.</summary>
    public void RegisterRecentFile(string path)
    {
        SyncRecentFiles(Services.RecentFilesStore.Add(path, _recentFilesPath));
    }

    [RelayCommand]
    private async Task OpenRecentAsync(string? path)
    {
        if (!string.IsNullOrEmpty(path))
        {
            await OpenLabelFileAsync(path);
        }
    }

    internal Func<string, int, Task<bool?>>? ReviewCode128 { get; set; }

    private async Task<bool?> ReviewCopyAsync(Code128ReviewRequiredException review, string? path, DocumentSources sources)
    {
        if (ReviewCode128 is null)
        {
            Notify(review.Message);
            return false;
        }

        long epoch = DocumentEpoch;
        string before = SerializeDocument();
        string name = path is null ? Localizer.T("Common.Untitled") : Path.GetFileName(path);
        bool? choice = await ReviewCode128(name, review.AffectedCount);
        if (choice is null || epoch != DocumentEpoch || before != SerializeDocument())
        {
            return null;
        }

        var inputs = sources.Including(path);
        LoadDocument(review.Resolve(choice.Value), path: null);
        _importSources = inputs;
        _savedState = null;
        IsDirty = true;
        Notify(Localizer.T("Code128Review.Copy"));
        return true;
    }

    /// <summary>Interactive opens may ask how to interpret a v1 Code 128 flag.
    /// Returns null when the user keeps the current label.</summary>
    public async Task<bool?> OpenLabelFileAsync(string path)
    {
        if (TryOpenLabelFile(path, out var review))
        {
            return true;
        }

        if (review is null)
        {
            return false;
        }

        try
        {
            bool? opened = await ReviewCopyAsync(review, path, DocumentSources.Empty);
            if (opened == true)
            {
                RegisterRecentFile(path);
            }

            return opened;
        }
        catch (Exception ex)
        {
            Notify(Localizer.F("Status.CouldNotOpen", ex.Message));
            return false;
        }
    }

    /// <summary>Automation cannot make a printing decision on the user's behalf.</summary>
    public bool OpenLabelFile(string path)
    {
        bool opened = TryOpenLabelFile(path, out var review);
        if (review is not null)
        {
            Notify(review.Message);
        }

        return opened;
    }

    /// <summary>
    /// Opens a .lfl by path. The one implementation: the file picker, the recent files
    /// menu and a path handed to the app at startup all end here, because three ways in
    /// are three ways to disagree about what "opened" means to the recent list and to the
    /// status line.
    /// </summary>
    /// <returns>True when the label opened. A caller that chose the path itself, rather
    /// than being handed one, wants to know.</returns>
    private bool TryOpenLabelFile(string path, out Code128ReviewRequiredException? review)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        review = null;

        try
        {
            byte[] source = File.ReadAllBytes(path);
            using var reader = new StreamReader(new MemoryStream(source));
            LoadDocument(LabelDocumentJson.Deserialize(reader.ReadToEnd()), path);
            _savedProjectBytes = source;
            StatusText = Localizer.F("Status.Opened", Path.GetFileName(path));
            RegisterRecentFile(path);
            return true;
        }
        catch (Code128ReviewRequiredException ex)
        {
            review = ex;
            return false;
        }
        catch (Exception ex)
        {
            Notify(Localizer.F("Status.CouldNotOpen", ex.Message));

            // A path that is gone has no business in a menu of paths to open. One that is
            // only busy (held by another program, a share offline for a moment, a newer
            // format) is still the user's label and stays. Harmless for one that was never
            // in the list.
            if (!File.Exists(path))
            {
                SyncRecentFiles(Services.RecentFilesStore.Remove(path, _recentFilesPath));
            }

            return false;
        }
    }

    private void SyncRecentFiles(IReadOnlyList<string> entries)
    {
        RecentFiles.Clear();
        foreach (string entry in entries)
        {
            RecentFiles.Add(entry);
        }

        OnPropertyChanged(nameof(HasRecentFiles));
    }
}
