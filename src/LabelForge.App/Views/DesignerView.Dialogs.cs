using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LabelForge.App.Services;
using LabelForge.App.ViewModels;
using LabelForge.Core.Io;
using LabelForge.Core.Model;

namespace LabelForge.App.Views;

public partial class DesignerView
{
    /// <summary>Content fields become ready to type after placement; shapes stay on the canvas.</summary>
    private void FocusPlacedContent()
    {
        if (HasEditableContent(ViewModel?.SelectedElement))
        {
            FocusSelectedField();
        }
    }

    private static bool HasEditableContent(Element? element) => element is
        TextElement or BarcodeElement or QrCodeElement or DataMatrixElement or Pdf417Element;

    private void OnEditSelectedField(object? sender, RoutedEventArgs e) => FocusSelectedField();

    private void OnPreviousQuickField(object? sender, RoutedEventArgs e) => NavigateQuickField(-1);

    private void OnNextQuickField(object? sender, RoutedEventArgs e) => NavigateQuickField(1);

    private void OnQuickContentKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers is not (KeyModifiers.Control or
            (KeyModifiers.Control | KeyModifiers.Shift)))
        {
            return;
        }

        NavigateQuickField(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
        e.Handled = true;
    }

    private void NavigateQuickField(int direction)
    {
        if (ViewModel?.SelectAdjacentQuickField(direction) is not { } row)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(ViewModel?.SelectedElement, row.Element) ||
                InspectorTabs.SelectedIndex != 1 || !QuickContentEditor.IsEffectivelyVisible)
            {
                return;
            }

            ElementsList.ScrollIntoView(row);
            if (QuickContentEditor.GetVisualDescendants().OfType<AutoCompleteBox>().FirstOrDefault() is { } box)
            {
                box.Focus();
                box.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.SelectAll();
            }
        }, DispatcherPriority.Background);
    }

    /// <summary>Reveals Properties and selects the selected field's content or name.</summary>
    private void FocusSelectedField()
    {
        if (ViewModel is not { IsSingleSelection: true, SelectedElement: { } selected })
        {
            return;
        }

        bool hasContent = HasEditableContent(selected);
        RevealInspector();
        InspectorTabs.SelectedIndex = 0;
        if (hasContent)
        {
            ContentSection.IsExpanded = true;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(ViewModel?.SelectedElement, selected) ||
                !InspectorPanel.IsEffectivelyVisible)
            {
                return;
            }

            if (hasContent)
            {
                if (PropertiesContent.GetVisualDescendants().OfType<AutoCompleteBox>().FirstOrDefault() is not { } box)
                {
                    return;
                }

                box.BringIntoView();
                box.Focus();
                box.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.SelectAll();
            }
            else
            {
                ElementNameInput.BringIntoView();
                ElementNameInput.Focus();
                ElementNameInput.SelectAll();
            }
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// Turns a data box into a marker-completing one.
    ///
    /// The default AutoCompleteBox behaviour replaces the whole box with the chosen
    /// item, which is wrong here: real fields read "MA,##CODIGO_BARRAS##" or "Lote
    /// ##LOTE## / ##SERIE##", and completing one marker must not delete the rest of the
    /// field. So both halves are marker-aware. The filter only offers anything while the
    /// caret is inside an unterminated marker, and the selector splices the chosen field
    /// into that marker and leaves everything around it alone.
    /// </summary>
    private void OnFieldBoxAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is not AutoCompleteBox box)
        {
            return;
        }

        // A hidden editor can receive property changes before it is attached. Set the
        // predicates before enabling Custom, or that notification can throw.
        box.ItemFilter = (search, item) =>
        {
            if (!TryGetOpenMarker(box, search, out _, out _, out string fragment))
            {
                return false;
            }

            if (item is string plainMarker)
            {
                return plainMarker.Contains(fragment, StringComparison.OrdinalIgnoreCase);
            }

            if (item is not FieldSuggestionItem suggestion)
            {
                return false;
            }

            char sep = ModifierSeparator;
            int modifierAt = fragment.IndexOf(sep);
            if (modifierAt > 0)
            {
                // User typed "##FIELD@..." -> offer marker modifiers only.
                if (!suggestion.IsModifier)
                {
                    return false;
                }

                string modQuery = fragment[modifierAt..];
                return suggestion.InsertText.Contains(modQuery, StringComparison.OrdinalIgnoreCase) ||
                       suggestion.Detail.Contains(modQuery.TrimStart(sep), StringComparison.OrdinalIgnoreCase);
            }

            // User typed "##..." or "##@Class..." -> offer fields and script macros.
            if (suggestion.IsModifier)
            {
                return false;
            }

            return suggestion.InsertText.Contains(fragment, StringComparison.OrdinalIgnoreCase) ||
                   suggestion.DisplayName.Contains(fragment, StringComparison.OrdinalIgnoreCase) ||
                   suggestion.Detail.Contains(fragment, StringComparison.OrdinalIgnoreCase);
        };
        box.TextFilter = (search, text) =>
        {
            if (text is null || !TryGetOpenMarker(box, search, out _, out _, out string fragment))
            {
                return false;
            }

            return text.Contains(fragment, StringComparison.OrdinalIgnoreCase);
        };
        box.FilterMode = AutoCompleteFilterMode.Custom;

        box.ItemSelector = (search, item) =>
        {
            if (item is not FieldSuggestionItem suggestion)
            {
                return item?.ToString() ?? string.Empty;
            }

            if (search is null || !TryGetOpenMarker(box, search, out int openStart, out int caret, out string fragment))
            {
                return suggestion.InsertText;
            }

            string prefix = search[..openStart];
            string suffix = caret < search.Length ? search[caret..] : string.Empty;

            if (suggestion.IsModifier)
            {
                char sep = ModifierSeparator;
                int modifierAt = fragment.IndexOf(sep);
                string fieldPart = modifierAt > 0 ? fragment[..modifierAt] : fragment;
                string closing = suffix.StartsWith(Close, StringComparison.Ordinal) ? string.Empty : Close;
                return prefix + Open + fieldPart + suggestion.InsertText + closing + suffix;
            }

            return prefix + suggestion.InsertText + suffix;
        };
    }

    private void OnAddCatalogFieldClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FieldSuggestionItem item } && ViewModel is { } vm)
        {
            vm.AddCatalogFieldElement(item);
        }
    }

    private void OnInsertCatalogMarkerClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FieldSuggestionItem item } && ViewModel is { } vm)
        {
            vm.InsertCatalogMarkerIntoSelection(item);
        }
    }

    /// <summary>Finds an unterminated marker immediately before the caret (or end of text).
    /// Returns false when the caret is outside a marker so ordinary typing stays quiet.</summary>
    private bool TryGetOpenMarker(
        AutoCompleteBox box,
        string? text,
        out int openStart,
        out int caret,
        out string fragment)
    {
        openStart = -1;
        caret = 0;
        fragment = string.Empty;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        TextBox? inner = box.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
        int rawCaret = inner is not null && string.Equals(inner.Text, text, StringComparison.Ordinal)
            ? inner.CaretIndex
            : text.Length;
        caret = Math.Clamp(rawCaret, 0, text.Length);

        string beforeCaret = text[..caret];
        int start = beforeCaret.LastIndexOf(Open, StringComparison.Ordinal);
        if (start < 0)
        {
            return false;
        }

        string tail = beforeCaret[(start + Open.Length)..];
        if (tail.Contains(Close, StringComparison.Ordinal))
        {
            return false;
        }

        openStart = start;
        fragment = tail;
        return true;
    }

    private string Open => ViewModel?.Document.Markers.Open ?? "##";

    private string Close => ViewModel?.Document.Markers.Close ?? "##";

    private char ModifierSeparator => ViewModel?.Document.Markers.ModifierSeparator ?? '@';


    private void OnThemeSystem(object? sender, RoutedEventArgs e) => SetTheme(Avalonia.Styling.ThemeVariant.Default);

    private void OnThemeLight(object? sender, RoutedEventArgs e) => SetTheme(Avalonia.Styling.ThemeVariant.Light);

    private void OnThemeDark(object? sender, RoutedEventArgs e) => SetTheme(Avalonia.Styling.ThemeVariant.Dark);

    private static void SetTheme(Avalonia.Styling.ThemeVariant variant)
    {
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = variant;
        }
    }

    private static FilePickerFileType LflType { get; } =
        new("LabelForge label") { Patterns = ["*.lfl"] };

    /// <summary>
    /// Asks what to do with unsaved changes before the label is replaced or the window
    /// closes. Every way of losing the label comes through here: New, Open, Open Recent,
    /// New from Sample, Import ZPL, another label of an imported file, and closing.
    /// </summary>
    /// <returns>True when the caller may go ahead: nothing was unsaved, the label was
    /// saved, or the user chose not to save. False on Cancel, and when saving did not
    /// happen (the Save As picker was dismissed or the write failed), because going
    /// ahead then would lose exactly what the user asked to keep.</returns>
    /// <param name="owner">The window to ask in front of. Given by the shell when it
    /// closes, since this pane is out of the visual tree while another tab is showing.</param>
    public async Task<bool> ConfirmDiscardAsync(Window? owner = null)
    {
        if (ViewModel is not { } vm || !vm.HasUnsavedChanges)
        {
            return true;
        }

        owner ??= TopLevel.GetTopLevel(this) as Window;
        if (owner is null)
        {
            return false;
        }

        UnsavedChangesChoice choice = await new UnsavedChangesWindow(vm.DocumentName)
            .ShowDialog<UnsavedChangesChoice>(owner);
        switch (choice)
        {
            case UnsavedChangesChoice.Save:
                return await SaveAsync(owner);
            case UnsavedChangesChoice.DontSave:
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Shows the start screen and does what it was asked. Every choice that replaces the
    /// label goes through <see cref="ConfirmDiscardAsync"/> like the menu does; closing the
    /// screen changes nothing.
    /// </summary>
    /// <param name="owner">The window to show it over; the shell passes its own at launch.</param>
    public async Task ShowStartScreenAsync(Window? owner = null)
    {
        owner ??= TopLevel.GetTopLevel(this) as Window;
        if (owner is null || ViewModel is not { } vm)
        {
            return;
        }

        var start = new StartWindow
        {
            DataContext = new StartScreenViewModel(vm),
            Width = Math.Max(320, Math.Min(900, owner.ClientSize.Width - 40)),
            Height = Math.Max(300, Math.Min(600, owner.ClientSize.Height - 40)),
        };
        if (await start.ShowDialog<StartChoice?>(owner) is not { } choice)
        {
            return;
        }

        switch (choice.Kind)
        {
            case StartChoiceKind.Blank:
                if (await ConfirmDiscardAsync(owner))
                {
                    vm.NewDocumentCommand.Execute(null);
                }

                break;
            case StartChoiceKind.Open:
                OnOpenFile(this, new RoutedEventArgs());
                break;
            case StartChoiceKind.Recent when choice.Path is { } path:
                if (await ConfirmDiscardAsync(owner))
                {
                    vm.OpenRecentCommand.Execute(path);
                }

                break;
            case StartChoiceKind.Starter when choice.Starter is { } starter:
                if (await ConfirmDiscardAsync(owner))
                {
                    vm.LoadStarter(starter);
                }

                break;
        }
    }

    private async void OnShowStartScreen(object? sender, RoutedEventArgs e) => await ShowStartScreenAsync();

    private async void OnShowAbout(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window owner && ViewModel is { } vm)
        {
            await new AboutWindow(vm.Updates.CurrentVersion).ShowDialog(owner);
        }
    }

    public string BuildDiagnosticInfo()
    {
        TopLevel? top = TopLevel.GetTopLevel(this);
        DesignerViewModel? vm = ViewModel;
        return DiagnosticInfo.Format(
            appVersion: vm?.Updates.CurrentVersion ?? AppVersion.Display,
            osDescription: System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            frameworkDescription: System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            processArchitecture: System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            renderScaling: top?.RenderScaling,
            printerProfile: vm?.SelectedPrinter?.ToString(),
            logsDirectory: vm?.CrashLogs.DirectoryPath ?? CrashLogStore.Default.DirectoryPath);
    }

    private async void OnCopyDiagnosticInfo(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            vm.StatusText = "Clipboard is unavailable.";
            return;
        }

        try
        {
            await clipboard.SetTextAsync(BuildDiagnosticInfo());
            vm.StatusText = "Diagnostic info copied to clipboard.";
        }
        catch (Exception ex)
        {
            vm.StatusText = $"Could not copy diagnostic info: {ex.Message}";
        }
    }

    private async void OnOpenLogsFolder(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        try
        {
            string dir = vm.CrashLogs.EnsureDirectory();
            if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
            {
                await launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(dir));
            }
        }
        catch (Exception ex)
        {
            vm.StatusText = $"Could not open logs folder: {ex.Message}";
        }
    }

    private async void OnCheckForUpdates(object? sender, RoutedEventArgs e) => await CheckForUpdatesAsync();

    /// <summary>
    /// Help &gt; Check for Updates. Only an installed copy can update itself, so a build
    /// folder says so without touching the network. An update asks before it restarts,
    /// and goes through the unsaved-changes question first, because applying it ends the
    /// process.
    /// </summary>
    public async Task CheckForUpdatesAsync(Window? owner = null)
    {
        owner ??= TopLevel.GetTopLevel(this) as Window;
        if (owner is null || ViewModel is not { } vm)
        {
            return;
        }

        // One at a time: the window stays usable during a download, and a second check
        // would start a second download of the same release.
        if (_checkingForUpdates)
        {
            return;
        }

        _checkingForUpdates = true;
        try
        {
            await CheckForUpdatesCoreAsync(owner, vm);
        }
        finally
        {
            _checkingForUpdates = false;
        }
    }

    private bool _checkingForUpdates;

    private async Task CheckForUpdatesCoreAsync(Window owner, DesignerViewModel vm)
    {
        IAppUpdates updates = vm.Updates;
        if (!updates.IsInstalled)
        {
            await Tell(owner, "Updates come with the installed app",
                "This copy runs from a build or portable folder, so there is nothing to update in place. "
                + "Install LabelForge with its Setup to get updates.");
            return;
        }

        AppUpdate? update;
        vm.StatusText = "Checking for updates...";
        try
        {
            update = await updates.CheckAsync();
        }
        catch (Exception ex)
        {
            vm.StatusText = string.Empty;
            await Tell(owner, "Could not check for updates", ex.Message);
            return;
        }

        vm.StatusText = string.Empty;
        if (update is null)
        {
            await Tell(owner, "LabelForge is up to date", $"Version {updates.CurrentVersion} is the latest release.");
            return;
        }

        bool install = await new MessageWindow(
                $"LabelForge {update.Version} is available",
                $"You have version {updates.CurrentVersion}. Download it and restart LabelForge now?",
                "Update and restart", "Later")
            .ShowDialog<bool>(owner);
        if (!install || !await ConfirmDiscardAsync(owner))
        {
            return;
        }

        // What the question above was answered about. The download takes a while and the
        // label stays editable, so anything typed meanwhile is asked about again.
        string answered = LabelForge.Core.Io.LabelDocumentJson.Serialize(vm.Document);

        try
        {
            await updates.DownloadAsync(update, percent => Dispatcher.UIThread.Post(
                () => vm.StatusText = $"Downloading the update... {percent}%"));
        }
        catch (Exception ex)
        {
            vm.StatusText = string.Empty;
            await Tell(owner, "Could not download the update", ex.Message);
            return;
        }

        if (LabelForge.Core.Io.LabelDocumentJson.Serialize(vm.Document) != answered &&
            !await ConfirmDiscardAsync(owner))
        {
            vm.StatusText = "Restart cancelled to keep your changes. Check for Updates again when you are ready.";
            return;
        }

        // The restart ends the process without the window closing, so the session is ended
        // here: the question above was answered, and a snapshot left behind would greet the
        // updated app with an offer to recover work nobody lost.
        vm.AcceptDiscard();
        vm.ShutDown();
        try
        {
            updates.ApplyAndRestart(update);
        }
        catch (Exception ex)
        {
            // The session is already ended, so the crash snapshot is off from here on.
            await Tell(owner, "Could not restart into the update",
                ex.Message + " The label is still open; save it before closing LabelForge.");
        }
    }

    private static Task Tell(Window owner, string heading, string body) =>
        new MessageWindow(heading, body, "OK").ShowDialog(owner);
}
