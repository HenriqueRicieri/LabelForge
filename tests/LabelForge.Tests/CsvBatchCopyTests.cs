using System.Text;
using System.Text.Json;
using LabelForge.Core.Checks;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;
using SkiaSharp;

namespace LabelForge.Tests;

/// <summary>
/// A batch copies each row from one template and reuses encoded images, so these compare
/// it with rows filled and generated one at a time, and check what a cached image is
/// allowed to stand in for.
/// </summary>
public sealed class CsvBatchCopyTests
{
    private static readonly DateTime When = new(2026, 1, 1);

    private static readonly CsvTable Rows = CsvTable.Parse("name,code\nA,1001\nLonger name,1002\nC,1003\n");

    private static int _seed;

    /// <summary>A PNG no other test uses, so its first encoding is never a cached one.</summary>
    private static byte[] NewPng()
    {
        var random = new Random(Interlocked.Increment(ref _seed));
        using var bitmap = new SKBitmap(24, 24);
        for (int i = 0; i < 24 * 24; i++)
        {
            byte gray = (byte)random.Next(256);
            bitmap.SetPixel(i % 24, i / 24, new SKColor(gray, gray, gray));
        }

        using SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static ImageElement Image(byte[] data, int x) =>
        new() { ImageData = data, X = x, Y = 300, WidthDots = 48, HeightDots = 48 };

    private static LabelDocument Label(params Element[] images)
    {
        var document = new LabelDocument
        {
            WidthMm = 100, HeightMm = 80, Dpmm = 8, Markers = new MarkerSyntax("{{", "}}", '@'),
        };
        document.Elements.Add(new TextElement { X = 10, Y = 10, Text = "{{name}} {{n}}" });
        document.Elements.Add(new BarcodeElement { X = 10, Y = 60, Data = "{{code}}" });
        document.Elements.Add(new QrCodeElement { X = 400, Y = 10, Data = "{{code}}" });
        document.Elements.Add(new DataMatrixElement { X = 600, Y = 10, Data = "{{code}}" });
        document.Elements.Add(new Pdf417Element { X = 300, Y = 400, Data = "{{code}}" });
        document.Elements.Add(new BoxElement { X = 5, Y = 5 });
        document.Variables["n"] = new VariableDefinition { Kind = VariableKind.Counter, UsePrinterCounter = false };
        foreach (Element image in images)
        {
            document.Elements.Add(image);
        }

        return document;
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(3, false)]
    [InlineData(1, true)]
    public void ABatchMatchesRowsBuiltOneAtATime(int across, bool continuous)
    {
        byte[] stamp = NewPng();
        LabelDocument document = Label(Image(stamp, 10), Image(stamp, 100), Image(NewPng(), 200));
        document.LabelsAcross = across;
        document.IsContinuous = continuous;
        string before = LabelDocumentJson.Serialize(document);

        CsvBatchResult batch = CsvBatchEngine.BuildBatch(document, Rows, copiesOverride: 2, When);

        var expected = new StringBuilder();
        foreach (CsvRecord row in Rows.Rows)
        {
            LabelDocument filled = CsvBatchEngine.FillDocument(document, row.Values);
            Assert.Equal(
                LabelChecks.Run(filled).Select(f => f.ToString()),
                batch.RowResults[row.RecordIndex - 1].Findings.Select(f => f.ToString()));
            filled.Print.Copies = 2;
            if (expected.Length > 0 && expected[^1] != '\n')
            {
                expected.Append('\n');
            }

            expected.Append(PrintJob.Build(filled, When).Zpl);
        }

        Assert.True(batch.Success);
        Assert.Equal(expected.ToString(), batch.Zpl);
        Assert.Equal(before, LabelDocumentJson.Serialize(document));
    }

    [Fact]
    public void ABatchStillRejectsWhatTheLoaderRejects()
    {
        LabelDocument document = Label(new ImageElement { ImageData = NewPng(), Threshold = 300 });

        Assert.Throws<JsonException>(() => CsvBatchEngine.BuildBatch(document, Rows, now: When));
        Assert.Throws<JsonException>(() => CsvBatchEngine.ValidateAllRows(document, Rows));
    }

    [Fact]
    public void AFilledDocumentOwnsItsImageBytes()
    {
        LabelDocument document = Label(Image(NewPng(), 10));

        LabelDocument filled = CsvBatchEngine.FillDocument(document, Rows.Rows[0].Values);

        Assert.NotSame(
            document.Elements.OfType<ImageElement>().Single().ImageData,
            filled.Elements.OfType<ImageElement>().Single().ImageData);
    }

    [Fact]
    public void AnImageEditedInPlaceIsEncodedAgain()
    {
        byte[] data = NewPng();
        byte[] other = NewPng();
        LabelDocument document = Label(new ImageElement { ImageData = data, WidthDots = 48, HeightDots = 48 });
        var generator = new ZplGenerator();
        string first = generator.Generate(document);

        // Trailing bytes after a PNG's end are ignored, so both images fit one array.
        var buffer = new byte[Math.Max(data.Length, other.Length)];
        data.CopyTo(buffer, 0);
        ((ImageElement)document.Elements[^1]).ImageData = buffer;
        Assert.Equal(first, generator.Generate(document));
        Array.Clear(buffer);
        other.CopyTo(buffer, 0);

        Assert.NotEqual(first, generator.Generate(document));
    }

    [Fact]
    public void ACachedImageKeepsItsOwnSettings()
    {
        byte[] data = NewPng();
        string Zpl(Action<ImageElement> change)
        {
            ImageElement image = Image(data, 10);
            change(image);
            return new ZplGenerator().Generate(Label(image));
        }

        string[] variants =
        [
            Zpl(_ => { }),
            Zpl(i => i.Invert = true),
            Zpl(i => i.Threshold = 60),
            Zpl(i => i.Dithering = DitherMode.Ordered),
            Zpl(i => i.WidthDots = 56),
            Zpl(i => i.HeightDots = 56),
        ];

        Assert.Equal(variants.Length, variants.Distinct().Count());
        Assert.Equal(variants[0], Zpl(_ => { }));
    }

    [Fact]
    public void ACachedDownloadCarriesTheNameItsLabelGaveIt()
    {
        byte[] a = NewPng();
        byte[] b = NewPng();

        string ab = new ZplGenerator().Generate(Label(Image(a, 10), Image(a, 100), Image(b, 200), Image(b, 300)));
        string ba = new ZplGenerator().Generate(Label(Image(b, 10), Image(b, 100), Image(a, 200), Image(a, 300)));

        string[] first = ab.Split('\n');
        string[] second = ba.Split('\n');
        Assert.StartsWith("~DGR:LFG0.GRF,", second[0], StringComparison.Ordinal);
        Assert.StartsWith("~DGR:LFG1.GRF,", second[1], StringComparison.Ordinal);
        Assert.Equal(first[0].Replace("LFG0", "LFG1"), second[1]);
        Assert.Equal(first[1].Replace("LFG1", "LFG0"), second[0]);
    }
}
