using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LabelForge.App.ViewModels;
using LabelForge.Core.Model;

internal static class RenderConsistencyChecks
{
    // Hold a completed worker's continuation until a newer edit has been scheduled.
    private sealed class HeldCompletion : SynchronizationContext
    {
        public TaskCompletionSource<Action> Posted { get; } = new();
        public override void Post(SendOrPostCallback callback, object? state) =>
            Posted.SetResult(() => callback(state));
    }

    public static void Run(DesignerViewModel designer, string root, Action<string, bool> check, Action<int> pump)
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        var field = new TextElement { Text = "##SKU##", X = 20, Y = 20, FontHeightDots = 40 };
        doc.Elements.Add(field);
        designer.LoadDocument(doc, null);
        string path = Path.Combine(root, "render.csv");
        File.WriteAllText(path, "sku\nFIRST\nSECOND\n");
        check("load render rows", designer.LoadCsvFile(path));
        pump(500);
        var original = designer.Underlay;
        string code = designer.GeneratedZpl;
        foreach (bool invalid in new[] { false, true })
        {
            doc.Elements.Clear();
            doc.Elements.Add(invalid
                ? new BarcodeElement { Data = "ABC", Symbology = BarcodeSymbology.Ean13, HeightDots = 80 }
                : new TextElement { Text = "obsolete" });
            var held = new HeldCompletion();
            var previous = SynchronizationContext.Current;
            try
            {
                SynchronizationContext.SetSynchronizationContext(held);
                designer.NotifyDocumentPreview();
            }
            finally { SynchronizationContext.SetSynchronizationContext(previous); }
            Action publish = held.Posted.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            doc.Elements.Clear();
            doc.Elements.Add(field);
            designer.NotifyDocumentEdited();
            string status = designer.StatusText;
            publish();
            check(invalid ? "ignore obsolete failure" : "ignore obsolete image",
                designer.Underlay == original && designer.GeneratedZpl == code && designer.StatusText == status);
            pump(400);
            original = designer.Underlay;
        }

        designer.JumpToCsvRecord(2);
        var png = designer.RenderPngAsync();
        var pdf = designer.RenderPdfAsync();
        designer.JumpToCsvRecord(1);
        designer.WidthMm = 70;
        designer.HeightMm = 30;
        designer.SelectedDensity = designer.Densities.First(option => option.Dpmm == 12);
        var expected = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        expected.Elements.Add(new TextElement { Text = "SECOND", X = 20, Y = 20, FontHeightDots = 40 });
        byte[] reference = LabelForge.Core.Export.LabelImage.Png(
            new LabelForge.Core.Rendering.BinaryKitsRenderer(), expected, DateTime.Now);
        check("PNG retains requested size and CSV row", png.GetAwaiter().GetResult().SequenceEqual(reference));
        string page = Encoding.ASCII.GetString(pdf.GetAwaiter().GetResult());
        var box = Regex.Match(page, @"/MediaBox\s*\[\s*0\s+0\s+([\d.]+)\s+([\d.]+)\s*\]");
        bool matches(int group, int mm) => Math.Abs(double.Parse(box.Groups[group].Value,
            CultureInfo.InvariantCulture) - mm * 72 / 25.4) < 1;
        check("PDF retains requested physical size", box.Success && matches(1, 100) && matches(2, 60));
        pump(500);
        check("latest edit reaches canvas", designer.Underlay?.PixelSize == new Avalonia.PixelSize(840, 360)
            && designer.GeneratedZpl.Contains("##SKU##"));
    }
}
