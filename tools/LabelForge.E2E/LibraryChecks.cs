using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using LabelForge.App.Localization;
using LabelForge.App.ViewModels;
using LabelForge.App.Views;
using LabelForge.Core.Checks;

/// <summary>Exercise the File menu with a dirty label. Supply the path at the
/// folder picker boundary so everything stays inside the E2E scratch directory.</summary>
internal static class LibraryChecks
{
    public static void Run(Window window, DesignerViewModel designer, string scratch, Action<string, object?, object?> check)
    {
        string original = designer.SerializeDocument();
        string[] recent = designer.RecentFiles.ToArray();
        string root = Directory.CreateDirectory(Path.Combine(scratch, "library")).FullName;
        string inner = Directory.CreateDirectory(Path.Combine(root, "South")).FullName;
        const string template = "^XA^PW800^LL400\n^FO80,60^BEN,90,Y,N^FD##CODE##^FS^XZ";
        const string valid = "123456789012";
        string csv = Path.Combine(inner, "box.csv");
        File.WriteAllText(Path.Combine(inner, "box.zpl"), template);
        File.WriteAllText(csv, $"CODE\n{valid}\nX\nY\n{valid}");
        File.WriteAllText(Path.Combine(root, "box.lfl"), original);
        File.WriteAllText(Path.Combine(root, "broken.prn"), "^XA");

        MenuItem? menu = window.GetLogicalDescendants().OfType<MenuItem>().FirstOrDefault(m => m.Name == "LibraryMenu");
        menu?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        E2EPump.Pump(180);
        var dialog = window.OwnedWindows.OfType<LabelLibraryWindow>().SingleOrDefault();
        check("library: File opens a separate read-only dialog", dialog?.IsVisible, true);
        if (dialog?.DataContext is not LabelLibraryViewModel library) return;
        var refresh = dialog.FindControl<Button>("LibraryRefresh")!;
        var useCsv = dialog.FindControl<CheckBox>("LibraryCsv")!;
        var search = dialog.FindControl<TextBox>("LibrarySearch")!;
        var filter = dialog.FindControl<ComboBox>("LibraryFilter")!;
        var list = dialog.FindControl<ListBox>("LibraryFiles")!;
        check("library: CSV is opt-in and refresh needs a folder", !library.UseCsv && !refresh.IsEffectivelyEnabled, true);

        void WaitForScan()
        {
            for (int i = 0; i < 200 && library.IsScanning; i++) E2EPump.Pump(50);
            E2EPump.Pump(120);
            check("library: scan returns control", library.IsScanning, false);
        }

        useCsv.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        _ = library.ScanAsync(root);
        WaitForScan();
        check("library: includes a broken file beside two labels", list.Items.Count, 3);
        check("library: two usable previews", library.Files.Count(f => f.Preview != null), 2);
        search.SetCurrentValue(TextBox.TextProperty, "##code##");
        E2EPump.Pump(120);
        check("library: marker search selects the nested path", (list.SelectedItem as LibraryEntry)?.Path, "South/box.zpl");
        check("library: findings refer to the original command", library.Selected?.Issues.Any(i =>
            i.Code == FindingCodes.BarcodeData && i.Source.Contains("^BE")), true);
        File.WriteAllText(csv, $"CODE\n{valid}\n{valid}\nY\nZ");
        refresh.Command!.Execute(null);
        WaitForScan();
        check("library: refresh keeps the query and selection", search.Text == "##code##" &&
            library.Selected?.Path == "South/box.zpl", true);
        check("library: reports the new record first", library.Selected?.Issues.FirstOrDefault()?.Change, LibraryChange.New);
        search.SetCurrentValue(TextBox.TextProperty, "");
        foreach (int index in new[] { 2, 3, 4, 5 })
        {
            filter.SetCurrentValue(SelectingItemsControl.SelectedIndexProperty, index);
            E2EPump.Pump(70);
            check($"library: filter {index} isolates the matching file", string.Join(",", library.Files.Select(f => f.Path)),
                index == 5 ? "broken.prn" : "South/box.zpl");
        }

        string summary = library.Summary;
        _ = library.ScanAsync(Path.Combine(root, "absent"));
        WaitForScan();
        check("library: failed scans keep the last report", library.Notice.Length > 0 && library.Summary == summary &&
            library.Folder == root, true);
        _ = library.ScanAsync(inner);
        library.CancelCommand.Execute(null);
        WaitForScan();
        check("library: cancel keeps the complete report", library.Summary == summary && library.Folder == root &&
            library.Filter == 5, true);
        useCsv.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
        WaitForScan();
        check("library: changing CSV mode starts a fresh comparison", library.Filter == 0 && list.Items.Count == 3 &&
            library.Files.All(f => f.Issues.All(i => i.Change is LibraryChange.Current or LibraryChange.Inconclusive)), true);
        File.WriteAllText(Path.Combine(root, "broken.prn"), "^XA^PW400^LL240^FO500,30^FDBox^FS^XZ");
        refresh.Command!.Execute(null);
        WaitForScan();
        var nowReadable = library.Files.First(f => f.Path == "broken.prn");
        check("library: the summary counts findings without a readable baseline", nowReadable.Issues.Count > 0 &&
            library.Summary.Contains(Localizer.F("Library.Uncompared", nowReadable.Issues.Count)), true);
        search.SetCurrentValue(TextBox.TextProperty, "no such file");
        E2EPump.Pump(60);
        check("library: no matches clears the details", library.NoMatches && library.Selected == null, true);
        check("library: no matches replaces both empty columns", list.IsEffectivelyVisible, false);
        dialog.FindControl<Button>("LibraryClose")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        E2EPump.Pump(100);
        check("library: close releases the report", !dialog.IsVisible && !library.HasFolder && library.Files.Count == 0, true);
        check("library: unsaved work and recent files are untouched", designer.HasUnsavedChanges &&
            designer.SerializeDocument() == original && designer.RecentFiles.SequenceEqual(recent), true);
        check("library: no extra files and no write to the template", Directory.GetFiles(root, "*",
            SearchOption.AllDirectories).Length == 4 && File.ReadAllText(Path.Combine(inner, "box.zpl")) == template, true);
    }
}
