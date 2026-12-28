using Avalonia.Controls;
using Avalonia.VisualTree;
using LabelForge.App.ViewModels;
using LabelForge.App.Views;

internal static class DifferenceChecks
{
    public static void Run(MainWindow window, MainViewModel vm, Action<string, bool> check, Action<int> pump)
    {
        vm.SelectedTab = MainViewModel.ViewerTab;
        window.Width = 1024;
        window.Height = 640;
        var viewer = vm.Viewer;
        viewer.SelectedDensity = viewer.Densities[0];
        const string source = "^XA^PW800^LL400\n^FO40,20^FD##ITEM##^FS\n^FO40,80^FDLOT ##LOT##^FS\n^FO40,140^FD##LOT##^FS^XZ";
        string expected = source.Replace("##ITEM##", "Paper").Replace("##LOT##", "B-02");
        viewer.LoadZpl(source);
        viewer.LoadCsvText("ITEM,LOT\nPencil,A-01\nPaper,B-02\n");
        viewer.NextCsvRecordCommand.Execute(null);
        pump(600);
        var view = window.GetVisualDescendants().OfType<ViewerView>().Single();
        var editor = view.FindControl<AvaloniaEdit.TextEditor>("ZplEditor")!;
        var preview = view.FindControl<ScrollViewer>("PreviewScroll")!;
        var link = view.FindControl<Button>("JumpToDifferenceButton")!;
        void Compare(string received)
        {
            Task result = viewer.CompareWithZplAsync(received, "received.zpl");
            for (int i = 0; i < 100 && !result.IsCompleted; i++) pump(50);
            result.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            pump(250);
        }
        Compare(expected.Replace("LOT B-02", "LOT C-03"));
        check("the data difference names the field and selected record", viewer.LabelDiffSummary.Contains("Data changed")
            && viewer.LabelDiffSummary.Contains("Field 2") && viewer.LabelDiffSummary.Contains("LOT")
            && viewer.DifferenceData.Contains("Record 2 / 2") && viewer.DifferenceDetail.Contains("B-02")
            && viewer.DifferenceDetail.Contains("C-03"));
        link.Command?.Execute(null);
        pump(150);
        check("the editor selects the changed marker occurrence", link.IsEffectivelyVisible &&
            editor.SelectedText == "^FDLOT ##LOT##" && editor.SelectionStart == source.IndexOf("^FDLOT", StringComparison.Ordinal));
        bool Fits() => preview.Viewport.Height >= 160 && preview.Extent.Height <= preview.Viewport.Height + 1
            && preview.Extent.Width <= preview.Viewport.Width + 1;
        check("Fit keeps the entire overlay in view beside a compact diagnosis", Fits());
        var details = view.FindControl<Button>("DifferenceDetailsButton")!;
        var flyout = (Flyout)details.Flyout!;
        flyout.ShowAt(details);
        pump(150);
        var panel = (ScrollViewer)flyout.Content!;
        check("the details show the active format and changed commands", panel.IsEffectivelyVisible &&
            panel.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == viewer.DifferenceStats && t.Text.Length > 0) &&
            panel.GetVisualDescendants().OfType<TextBox>().Any(t => t.Text?.Contains("LOT C-03") == true));
        flyout.Hide();
        viewer.ShowLabelDiffOverlay = false;
        pump(300);
        check("Fit also keeps both labels visible side by side", Fits());
        viewer.ShowLabelDiffOverlay = true;
        Compare(expected.Replace("LOT B-02", "LOT B-02 "));
        check("a trailing printable space is visible", viewer.DifferenceDetail.Contains("B-02␠"));
        viewer.LoadZpl(expected.Replace("LOT B-02", new string('X', 140) + "B-02"));
        Compare(viewer.ZplText.Replace("B-02^FS\n", "C-03^FS\n"));
        check("long common prefixes do not hide the changed value", viewer.DifferenceDetail.Contains("B-02")
            && viewer.DifferenceDetail.Contains("C-03"));
        viewer.LoadZpl(source);
        viewer.LoadCsvText("ITEM,LOT\nPencil,A-01\nPaper,B-02\n");
        viewer.NextCsvRecordCommand.Execute(null);
        pump(500);
        Compare(expected.Replace("^FO40,80", "^FO75,80"));
        link.Command?.Execute(null);
        pump(150);
        check("a placement difference jumps to the changed origin", viewer.LabelDiffSummary.Contains("Position changed")
            && editor.SelectedText == "^FO40,80" && viewer.LabelDiffSummary.Contains("LOT"));
        Compare(expected);
        check("identical data advises checking physical conditions without assigning blame",
            !link.IsEffectivelyVisible && viewer.LabelDiffSummary.Contains("No difference")
            && viewer.DifferenceDetail.Contains("calibration"));
        viewer.PreviousCsvRecordCommand.Execute(null);
        check("changing data clears both the comparison and its link", !viewer.HasLabelDiff && viewer.DifferenceLink == "");
        viewer.LoadCsvText("ITEM\nPaper\n");
        Compare(expected);
        check("a missing CSV column never looks like a confirmed mismatch",
            viewer.LabelDiffSummary.Contains("inconclusive") && viewer.DifferenceDetail.Contains("LOT"));
        viewer.ClearLabelDiffCommand.Execute(null);
    }
}
