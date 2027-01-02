using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Media.Imaging;
using LabelForge.App.ViewModels;
using LabelForge.Core.Rendering;

internal static class ViewerRenderChecks
{
    internal sealed class Gate(bool fail)
    {
        public TaskCompletionSource<(string Text, double Width, double Height, int Density, int Index)> Entered { get; } = new();
        public TaskCompletionSource Release { get; } = new();
        public bool Fail => fail;
    }

    internal sealed class ControlledRenderer : IZplRenderer
    {
        private Gate? _next;
        private int _renders;
        public int Renders => Volatile.Read(ref _renders);
        public RenderOutput LastOutput { get; private set; }
        public Gate HoldNext(bool fail = false) => _next = new Gate(fail);

        public RenderResult Render(string zpl, double widthMm, double heightMm, int dpmm, int labelIndex = 0,
            RenderOutput output = RenderOutput.Png)
        {
            Interlocked.Increment(ref _renders);
            LastOutput = output;
            if (Interlocked.Exchange(ref _next, null) is { } gate)
            {
                gate.Entered.SetResult((zpl, widthMm, heightMm, dpmm, labelIndex));
                gate.Release.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
                if (gate.Fail) throw new InvalidOperationException("Delayed render failed");
            }

            return new BinaryKitsRenderer().Render(zpl, widthMm, heightMm, dpmm, labelIndex, output);
        }
    }

    // Wait for the obsolete async void preview to finish publishing, including its catch block.
    private sealed class PreviewContext(SynchronizationContext ui) : SynchronizationContext
    {
        public TaskCompletionSource Finished { get; } = new();
        public override void Post(SendOrPostCallback d, object? state) => ui.Post(d, state);
        public override void OperationCompleted() => Finished.TrySetResult();
    }

    public static void Run(ViewerViewModel viewer, ControlledRenderer renderer, Action<string, bool> check, Action<int> pump)
    {
        void Until(Func<bool> condition)
        {
            var clock = Stopwatch.StartNew();
            while (!condition() && clock.Elapsed < TimeSpan.FromSeconds(10)) pump(50);
            if (!condition()) throw new TimeoutException("Viewer did not finish rendering.");
        }

        const string template = "^XA^FO20,20^A0N,36^FDFirst format^FS^XZ"
            + "^XA^FO20,20^A0N,36^FD##SKU##^FS^XZ";
        string filled = template.Replace("##SKU##", "SECOND", StringComparison.Ordinal);
        byte[] reference = new BinaryKitsRenderer().Render(filled, 100, 60, 8, 1).Png;
        foreach (bool pdf in new[] { false, true })
        {
            string kind = pdf ? "PDF" : "PNG";
            viewer.AutoSize = false;
            viewer.WidthMm = 100;
            viewer.HeightMm = 60;
            viewer.SelectedDensity = viewer.Densities.First(d => d.Dpmm == 8);
            viewer.LoadZpl(template);
            viewer.LoadCsvText("SKU\nFIRST\nSECOND\n");
            viewer.NextCsvRecordCommand.Execute(null);
            viewer.SelectedLabelIndex = 1;

            Gate gate = renderer.HoldNext();
            Task<byte[]> export = pdf ? viewer.RenderExportPdfAsync() : viewer.RenderExportPngAsync();
            var call = gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            viewer.PreviousCsvRecordCommand.Execute(null);
            viewer.SelectedLabelIndex = 0;
            viewer.WidthMm = 70;
            viewer.HeightMm = 30;
            viewer.SelectedDensity = viewer.Densities.First(d => d.Dpmm == 12);
            viewer.ZplText = "^XA^FO10,10^GB40,40,1^FS^XZ";
            gate.Release.SetResult();
            Until(() => export.IsCompleted);
            byte[] bytes = export.GetAwaiter().GetResult();
            check($"{kind} starts with the selected record, format, size and density", call == (filled, 100, 60, 8, 1));
            if (pdf)
            {
                string page = Encoding.ASCII.GetString(bytes);
                check("Viewer PDF keeps the 800 x 480 raster",
                    Regex.IsMatch(page, @"/Width\s+800\b") && Regex.IsMatch(page, @"/Height\s+480\b"));
                check("Viewer PDF keeps the 100 x 60 mm page", HasSize(page, 100, 60));
            }
            else
            {
                check("Viewer PNG matches the selected record and format", reference.Length > 0 && reference.SequenceEqual(bytes));
            }
        }

        viewer.AutoSize = true;
        viewer.SelectedDensity = viewer.Densities.First(d => d.Dpmm == 8);
        viewer.LoadZpl("^XA^PW560^LL240^FO10,10^GB10,10,1^FS^XZ^XA^PW800^LL480^FO10,10^GB10,10,1^FS^XZ");
        viewer.SelectedLabelIndex = 1;
        Task<byte[]> immediate = viewer.RenderExportPdfAsync();
        Until(() => immediate.IsCompleted);
        check("auto-size follows the selected format before the preview debounce",
            HasSize(Encoding.ASCII.GetString(immediate.GetAwaiter().GetResult()), 100, 60));
        Until(() => viewer.PreviewImage?.PixelSize == new PixelSize(800, 480));

        check("the preview draws from raw pixels, without a PNG round trip", renderer.LastOutput == RenderOutput.Pixels);
        check("the preview shows the same pixels as the exported PNG", ShowsExport(viewer, pump, Until));
        Task<byte[]> encoded = viewer.RenderExportPngAsync();
        Until(() => encoded.IsCompleted);
        check("an export still asks for a PNG", renderer.LastOutput == RenderOutput.Png);

        foreach (bool fail in new[] { false, true })
        {
            Gate gate = renderer.HoldNext(fail);
            var ui = SynchronizationContext.Current!;
            var context = new PreviewContext(ui);
            try
            {
                SynchronizationContext.SetSynchronizationContext(context);
                viewer.ZplText = "^XA^PW320^LL160^FO10,10^A0N,20^FD##OLD##^FS^XZ";
            }
            finally { SynchronizationContext.SetSynchronizationContext(ui); }
            Until(() => gate.Entered.Task.IsCompleted);
            viewer.LoadZpl("^XA^PW560^LL240^FO10,10^A0N,20^FD##SKU##^FS^XZ");
            viewer.LoadCsvText("SKU\nCURRENT\n", "active.csv");
            int rendersWhileHeld = renderer.Renders;
            foreach (string next in new[] { "A", "B", "C" })
            {
                viewer.LoadCsvText($"SKU\n{next}\n", "active.csv");
                pump(300);
            }
            check("edits wait for the running preview instead of rendering beside it",
                renderer.Renders == rendersWhileHeld);

            bool showedObsolete = false;
            void Watch(object? sender, System.ComponentModel.PropertyChangedEventArgs e) =>
                showedObsolete |= viewer.PreviewImage?.PixelSize == new PixelSize(320, 160)
                    || viewer.StatusText == "Delayed render failed";
            viewer.PropertyChanged += Watch;
            gate.Release.SetResult();
            Until(() => context.Finished.Task.IsCompleted
                && viewer.PreviewImage?.PixelSize == new PixelSize(560, 240));
            pump(300);
            viewer.PropertyChanged -= Watch;
            check("only the newest waiting preview is rendered", renderer.Renders == rendersWhileHeld + 1);
            check(fail ? "Viewer ignores an obsolete failure" : "Viewer ignores an obsolete image",
                !showedObsolete && viewer.StatusText == "7 x 3 cm"
                && viewer.PreviewDataText.Contains("active.csv", StringComparison.Ordinal));
        }

        Gate failure = renderer.HoldNext(fail: true);
        viewer.LoadZpl("^XA^PW320^LL160^FO10,10^GB20,20,1^FS^XZ");
        Until(() => failure.Entered.Task.IsCompleted);
        failure.Release.SetResult();
        Until(() => viewer.StatusText == "Delayed render failed");
        check("Viewer reports a failure of the current preview", viewer.StatusText == "Delayed render failed");

        const string received = "^XA^PW320^LL160^FO10,10^A0N,20^FD##SKU##^FS^XZ";
        viewer.LoadPrintedJob(Encoding.ASCII.GetBytes(received), "history.zpl");
        Until(() => viewer.PreviewImage?.PixelSize == new PixelSize(320, 160));
        check("the next preview replaces the current error", viewer.StatusText == "4 x 2 cm");
        Task<byte[]> literal = viewer.RenderExportPngAsync();
        viewer.EditReceivedCopyCommand.Execute(null);
        viewer.LoadCsvText("SKU\nEDITED\n");
        Until(() => literal.IsCompleted);
        var expected = new BinaryKitsRenderer().Render(received, 40, 20, 8).Png;
        check("exporting a received job preserves literal markers when a copy starts using CSV",
            !viewer.IsReceivedJob && viewer.HasCsvLoaded && expected.Length > 0
            && expected.SequenceEqual(literal.GetAwaiter().GetResult()));
    }

    private static bool ShowsExport(ViewerViewModel viewer, Action<int> pump, Action<Func<bool>> until)
    {
        const string label = "^XA^PW560^LL240^FO10,10^A0N,40^FDPixels^FS^FO10,80^BY2^BCN,80^FD12345^FS^XZ";
        viewer.LoadZpl(label);
        until(() => viewer.PreviewImage?.PixelSize == new PixelSize(560, 240));
        pump(300);
        Task<byte[]> export = viewer.RenderExportPngAsync();
        until(() => export.IsCompleted);
        using var stream = new MemoryStream(export.GetAwaiter().GetResult());
        using var decoded = new Bitmap(stream);
        byte[] shown = Bytes(viewer.PreviewImage!);
        return viewer.PreviewImage!.Size == decoded.Size
            && shown.Any(b => b == 0) && shown.SequenceEqual(Bytes(decoded));
    }

    private static byte[] Bytes(Bitmap bitmap)
    {
        int stride = bitmap.PixelSize.Width * 4;
        byte[] bytes = new byte[stride * bitmap.PixelSize.Height];
        GCHandle handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            bitmap.CopyPixels(new PixelRect(bitmap.PixelSize), handle.AddrOfPinnedObject(), bytes.Length, stride);
        }
        finally { handle.Free(); }
        return bytes;
    }

    private static bool HasSize(string page, int widthMm, int heightMm)
    {
        Match box = Regex.Match(page, @"/MediaBox\s*\[\s*0\s+0\s+([\d.]+)\s+([\d.]+)\s*\]");
        bool Matches(int group, int mm) => Math.Abs(double.Parse(box.Groups[group].Value,
            CultureInfo.InvariantCulture) - mm * 72 / 25.4) < 1;
        return box.Success && Matches(1, widthMm) && Matches(2, heightMm);
    }
}
