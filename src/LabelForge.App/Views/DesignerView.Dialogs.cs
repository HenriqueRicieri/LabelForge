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
using LabelForge.App.Localization;
using LabelForge.App.Services;
using LabelForge.App.ViewModels;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Templating;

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

    internal void OnEditSelectedField(object? sender, RoutedEventArgs e) => FocusSelectedField();

    internal void OnPreviousQuickField(object? sender, RoutedEventArgs e) => NavigateQuickField(-1);

    internal void OnNextQuickField(object? sender, RoutedEventArgs e) => NavigateQuickField(1);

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
                !OutlinePane.QuickContentEditor.IsAttachedToVisualTree() || !OutlinePane.QuickContentEditor.IsEffectivelyVisible)
            {
                return;
            }

            OutlinePane.ElementsList.ScrollIntoView(row);
            if (OutlinePane.QuickContentEditor.GetVisualDescendants().OfType<AutoCompleteBox>().FirstOrDefault() is { } box)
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
        InspectorPane.InspectorTabs.SelectedIndex = 0;
        if (hasContent)
        {
            InspectorPane.ContentSection.IsExpanded = true;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(ViewModel?.SelectedElement, selected) ||
                !InspectorPane.IsEffectivelyVisible)
            {
                return;
            }

            if (hasContent)
            {
                if (InspectorPane.PropertiesContent.GetVisualDescendants().OfType<AutoCompleteBox>().FirstOrDefault() is not { } box)
                {
                    return;
                }

                box.BringIntoView();
                box.Focus();
                box.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.SelectAll();
            }
            else
            {
                InspectorPane.ElementNameInput.BringIntoView();
                InspectorPane.ElementNameInput.Focus();
                InspectorPane.ElementNameInput.SelectAll();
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
    internal void OnFieldBoxAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is not AutoCompleteBox box)
        {
            return;
        }

        // Track the caret seen during filtering because Avalonia's AutoCompleteBox can
        // update or blur the inner TextBox right before ItemSelector runs.
        string? lastFilterText = null;
        int lastFilterCaret = 0;

        // A hidden editor can receive property changes before it is attached. Set the
        // predicates before enabling Custom, or that notification can throw.
        box.ItemFilter = (search, item) =>
        {
            MarkerCompletionContext? ctx = FindMarkerCompletion(
                box, search, ref lastFilterText, ref lastFilterCaret, recordCaret: true);
            if (ctx is null)
            {
                return false;
            }

            if (item is string plainMarker)
            {
                return ctx.Kind == MarkerCompletionKind.FieldOrFunction &&
                       plainMarker.Contains(ctx.Query, StringComparison.OrdinalIgnoreCase);
            }

            if (item is not FieldSuggestionItem suggestion)
            {
                return false;
            }

            if (ctx.Kind == MarkerCompletionKind.Modifier)
            {
                if (!suggestion.IsModifier)
                {
                    return false;
                }

                char sep = CurrentMarkerSyntax.ModifierSeparator;
                return suggestion.InsertText.Contains(ctx.Query, StringComparison.OrdinalIgnoreCase) ||
                       suggestion.Detail.Contains(ctx.Query.TrimStart(sep), StringComparison.OrdinalIgnoreCase);
            }

            if (suggestion.IsModifier)
            {
                return false;
            }

            return suggestion.InsertText.Contains(ctx.Query, StringComparison.OrdinalIgnoreCase) ||
                   suggestion.DisplayName.Contains(ctx.Query, StringComparison.OrdinalIgnoreCase) ||
                   suggestion.Detail.Contains(ctx.Query, StringComparison.OrdinalIgnoreCase);
        };
        box.TextFilter = (search, text) =>
        {
            if (text is null)
            {
                return false;
            }

            MarkerCompletionContext? ctx = FindMarkerCompletion(
                box, search, ref lastFilterText, ref lastFilterCaret, recordCaret: true);
            return ctx is not null &&
                   ctx.Kind == MarkerCompletionKind.FieldOrFunction &&
                   text.Contains(ctx.Query, StringComparison.OrdinalIgnoreCase);
        };
        box.FilterMode = AutoCompleteFilterMode.Custom;

        box.ItemSelector = (search, item) =>
        {
            if (item is not FieldSuggestionItem suggestion)
            {
                return item?.ToString() ?? string.Empty;
            }

            MarkerCompletionContext? ctx = FindMarkerCompletion(
                box, search, ref lastFilterText, ref lastFilterCaret, recordCaret: false);
            if (search is null || ctx is null)
            {
                return suggestion.InsertText;
            }

            return MarkerCompletion.Apply(
                search, ctx, suggestion.InsertText, suggestion.IsModifier, CurrentMarkerSyntax);
        };
    }

    internal void OnAddCatalogFieldClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FieldSuggestionItem item } && ViewModel is { } vm)
        {
            vm.AddCatalogFieldElement(item);
        }
    }

    internal void OnInsertCatalogMarkerClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FieldSuggestionItem item } && ViewModel is { } vm)
        {
            vm.InsertCatalogMarkerIntoSelection(item);
        }
    }

    /// <summary>Resolves the active marker or trailing-modifier completion context at the
    /// box's current caret using balanced delimiter scanning.</summary>
    private MarkerCompletionContext? FindMarkerCompletion(
        AutoCompleteBox box,
        string? text,
        ref string? lastFilterText,
        ref int lastFilterCaret,
        bool recordCaret)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        TextBox? inner = box.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
        int rawCaret;
        if (inner is not null && string.Equals(inner.Text, text, StringComparison.Ordinal))
        {
            rawCaret = inner.CaretIndex;
        }
        else if (string.Equals(lastFilterText, text, StringComparison.Ordinal))
        {
            rawCaret = lastFilterCaret;
        }
        else
        {
            rawCaret = text.Length;
        }

        int caret = Math.Clamp(rawCaret, 0, text.Length);
        if (recordCaret)
        {
            lastFilterText = text;
            lastFilterCaret = caret;
        }

        return MarkerCompletion.Find(text, caret, CurrentMarkerSyntax);
    }

    private MarkerSyntax CurrentMarkerSyntax => ViewModel?.Document.Markers ?? MarkerSyntax.Default;


    private void OnThemeSystem(object? sender, RoutedEventArgs e) => SetTheme(Avalonia.Styling.ThemeVariant.Default);

    private void OnThemeLight(object? sender, RoutedEventArgs e) => SetTheme(Avalonia.Styling.ThemeVariant.Light);

    private void OnThemeDark(object? sender, RoutedEventArgs e) => SetTheme(Avalonia.Styling.ThemeVariant.Dark);

    private void OnLanguageAuto(object? sender, RoutedEventArgs e) => ViewModel?.SetLanguagePreference(SupportedLanguages.Auto);

    private void OnLanguageEnglish(object? sender, RoutedEventArgs e) => ViewModel?.SetLanguagePreference(SupportedLanguages.English);

    private void OnLanguagePortuguese(object? sender, RoutedEventArgs e) => ViewModel?.SetLanguagePreference(SupportedLanguages.PortugueseBrazil);

    private void OnLanguageSpanish(object? sender, RoutedEventArgs e) => ViewModel?.SetLanguagePreference(SupportedLanguages.Spanish);

    private static void SetTheme(Avalonia.Styling.ThemeVariant variant)
    {
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = variant;
        }
    }

    private static FilePickerFileType LflType =>
        new(Localizer.T("Picker.LflType")) { Patterns = ["*.lfl"] };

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
    public Task<bool> ConfirmDiscardAsync(Window? owner = null) =>
        ViewModel is { } vm && (owner ?? TopLevel.GetTopLevel(this)) is Window window
            ? ConfirmSessionAsync(vm, window)
            : Task.FromResult(false);

    internal static async Task<bool> ConfirmSessionAsync(DesignerViewModel vm, Window owner)
    {
        if (!vm.HasUnsavedChanges)
        {
            return true;
        }

        UnsavedChangesChoice choice = await new UnsavedChangesWindow(vm.DocumentName)
            .ShowDialog<UnsavedChangesChoice>(owner);
        switch (choice)
        {
            case UnsavedChangesChoice.Save:
                return await SaveAsync(vm, owner) && !vm.HasUnsavedChanges;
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
                    await vm.OpenRecentCommand.ExecuteAsync(path);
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
            vm.StatusText = Localizer.T("Status.ClipboardUnavailable");
            return;
        }

        try
        {
            await clipboard.SetTextAsync(BuildDiagnosticInfo());
            vm.StatusText = Localizer.T("Status.DiagnosticsCopied");
        }
        catch (Exception ex)
        {
            vm.StatusText = Localizer.F("Status.DiagnosticsCopyError", ex.Message);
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
            vm.StatusText = Localizer.F("Status.OpenLogsError", ex.Message);
        }
    }

    internal async void OnCheckForUpdates(object? sender, RoutedEventArgs e) => await CheckForUpdatesAsync();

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
            await Tell(owner, Localizer.T("Updates.NotInstalledHeading"),
                Localizer.T("Updates.NotInstalledBody"));
            return;
        }

        AppUpdate? update;
        vm.StatusText = Localizer.T("Updates.Checking");
        try
        {
            update = await updates.CheckAsync();
        }
        catch (Exception ex)
        {
            vm.StatusText = string.Empty;
            await Tell(owner, Localizer.T("Updates.CheckErrorHeading"), ex.Message);
            return;
        }

        vm.StatusText = string.Empty;
        if (update is null)
        {
            await Tell(owner, Localizer.T("Updates.UpToDateHeading"),
                Localizer.F("Updates.UpToDateBody", updates.CurrentVersion));
            return;
        }

        bool install = await new MessageWindow(
                Localizer.F("Updates.AvailableHeading", update.Version),
                Localizer.F("Updates.AvailableBody", updates.CurrentVersion),
                Localizer.T("Updates.InstallNow"), Localizer.T("Updates.Later"))
            .ShowDialog<bool>(owner);
        if (!install || owner is not MainWindow { DataContext: MainViewModel shell } window
            || shell.Designer != vm || !await window.ConfirmEditorsAsync(shell))
        {
            return;
        }

        // What the question above was answered about. The download takes a while and the
        // label stays editable, so anything typed meanwhile is asked about again.
        var answered = MainWindow.ReviewedEdits.Capture(shell);

        try
        {
            await updates.DownloadAsync(update, percent => Dispatcher.UIThread.Post(
                () => vm.StatusText = Localizer.F("Updates.Downloading", percent)));
        }
        catch (Exception ex)
        {
            vm.StatusText = string.Empty;
            await Tell(owner, Localizer.T("Updates.DownloadErrorHeading"), ex.Message);
            return;
        }

        if (!window.IsVisible || window.DataContext != shell || !await window.ConfirmEditorsAsync(shell, answered))
        {
            vm.StatusText = Localizer.T("Updates.RestartCancelled");
            return;
        }

        // First start the updater in wait-for-exit mode. A launch failure leaves both
        // editors, recovery and the assistant running in the existing session.
        try
        {
            updates.PrepareRestart(update);
        }
        catch (Exception ex)
        {
            await Tell(owner, Localizer.T("Updates.RestartErrorHeading"),
                ex.Message + Localizer.T("Updates.RestartErrorSuffix"));
            return;
        }

        vm.AcceptDiscard();
        shell.Viewer.AcceptDiscard();
        shell.ShutDown();
        if (Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }

    private static Task Tell(Window owner, string heading, string body) =>
        new MessageWindow(heading, body, Localizer.T("Common.OK")).ShowDialog(owner);
}
