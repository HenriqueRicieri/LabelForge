using System.Text;
using LabelForge.Core.Checks;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using SkiaSharp;
using Xunit;

namespace LabelForge.Tests;

public sealed class LabelLibraryTests : IDisposable
{
    private const string Good = "123456789012";
    private const string Raw = "^XA^PW480^LL240\n^FO40,30^A0N,30,30^FD##LOT##^FS^XZ";
    private const string Outside = "^XA^PW480^LL240\n^FO600,30^A0N,30,30^FDBox^FS^XZ";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("lf-library-");

    private string Write(string name, string text)
    {
        string path = Path.Combine(_root.FullName, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private LibrarySnapshot Scan(bool csv = false) => LabelLibrary.Scan(_root.FullName, csv);

    private Dictionary<string, byte[]> Contents() => Directory.GetFiles(_root.FullName, "*", SearchOption.AllDirectories)
        .ToDictionary(path => Path.GetRelativePath(_root.FullName, path), File.ReadAllBytes);

    [Fact]
    public void NestedSearchIncludesNamesTextMarkersAndCommandsWithoutWritingAnything()
    {
        var label = new LabelDocument();
        label.Elements.Add(new TextElement { Name = "Shelf code", Text = "Café ##ITEM##", X = 32, Y = 32 });
        label.Elements.Add(new TextElement { Text = "Hidden note", IsVisible = false });
        File.WriteAllText(Write("North/depot/box.lfl", ""), LabelDocumentJson.Serialize(label), Encoding.UTF8);
        Write("South/box.lfl", LabelDocumentJson.Serialize(new LabelDocument()));
        File.WriteAllBytes(Write("South/box.ZPL", ""), Encoding.Latin1.GetBytes(Raw.Replace("##LOT##", "Ação")));
        Write("North/depot/box.csv", "ITEM\nTea");
        Write("Other/readme.txt", "ignore me");
        Write("Other/bad.lfl", "{");
        Dictionary<string, byte[]> before = Contents();
        LibrarySnapshot snapshot = Scan(true);
        Assert.Equal(4, snapshot.Files.Count);
        Assert.Equal(2, snapshot.Files.Count(f => f.Matches("box.LFL")));
        foreach (string query in new[] { "depot", "Shelf code", "café", "##item##", "Hidden note" })
        {
            Assert.Equal("North/depot/box.lfl", Assert.Single(snapshot.Files, f => f.Matches(query)).RelativePath);
        }
        Assert.Equal("South/box.ZPL", Assert.Single(snapshot.Files, f => f.Matches("ação")).RelativePath);
        Assert.Contains(snapshot.Files, f => f.Matches("^fo40,30"));
        Assert.Contains(snapshot.Files, f => f.Matches("^FO32,32"));
        foreach (LibraryFile file in snapshot.Files.Where(f => !f.Matches("bad.lfl")))
        {
            using SKBitmap thumbnail = SKBitmap.Decode(file.Thumbnail);
            Assert.NotNull(thumbnail);
            Assert.InRange(thumbnail.Width, 1, 256);
            Assert.InRange(thumbnail.Height, 1, 160);
        }
        LibraryReview bad = Assert.Single(snapshot.Compare(), r => r.File.RelativePath == "Other/bad.lfl");
        Assert.Equal(LibraryChange.Inconclusive, Assert.Single(bad.Issues).Change);
        Assert.DoesNotContain(Scan(true).Compare(snapshot), r => r.Issues.Any(i => i.Change == LibraryChange.New));
        Dictionary<string, byte[]> after = Contents();
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        foreach (var (path, bytes) in before) Assert.Equal(bytes, after[path]);
    }

    [Theory]
    [InlineData("lfl")]
    [InlineData("zpl")]
    public void ABetterTotalCannotHideANewFailureOnAnotherRecord(string extension)
    {
        var label = new LabelDocument();
        label.Elements.Add(new BarcodeElement
        {
            Name = "Article", X = 80, Y = 40, Symbology = BarcodeSymbology.Ean13, Data = "##CODE##",
        });
        Write("A/sale." + extension, extension == "lfl" ? LabelDocumentJson.Serialize(label) :
            "^XA^PW800^LL480\n^FO80,40^BEN,80,Y,N^FD##CODE##^FS^XZ");
        Write("A/sale.CSV", $"CODE\n{Good}\nA\nB\nC\n{Good}");
        Write("B/sale.csv", "OTHER\nIgnore");
        LibrarySnapshot first = Scan(true);
        Write("A/sale.CSV", $"CODE\n{Good}\n{Good}\n{Good}\nC\nD");
        LibrarySnapshot second = Scan(true);
        LibraryIssue[] changes = Assert.Single(second.Compare(first)).Issues
            .Where(i => i.Finding.Code == FindingCodes.BarcodeData).OrderBy(i => i.Record).ToArray();
        Assert.Equal([2, 3, 4, 5], changes.Select(i => i.Record));
        Assert.Equal([LibraryChange.Resolved, LibraryChange.Resolved, LibraryChange.Persistent, LibraryChange.New],
            changes.Select(i => i.Change));
        Assert.All(changes, i =>
        {
            Assert.Equal(1, i.Format);
            Assert.Equal(FindingSeverity.Error, i.Finding.Severity);
            Assert.Contains("^BE", i.Finding.Excerpt);
            if (extension == "lfl") Assert.Equal("Article", i.Finding.Field);
        });
        Write("A/sale.CSV", $"CODE\n{Good}");
        var removed = Assert.Single(Scan(true).Compare(second));
        Assert.Contains(removed.Issues, i => i.Record == 5 && i.Change == LibraryChange.Inconclusive);
        Assert.DoesNotContain(removed.Issues, i => i.Change == LibraryChange.Resolved);
    }

    [Fact]
    public void FormatAndLineUseTheFieldThatProducedTheFinding()
    {
        const string job = "^XA^PW480^LL240^XZ\n^XA^FXdriver^FS^FS\n^FT600,40^A0N,24,24^FDBox^FS^XZ";
        Write("pallet.prn", job);
        LibrarySnapshot first = Scan();
        var issue = Assert.Single(Assert.Single(Scan().Compare(first)).Issues,
            i => i.Finding.Code == FindingCodes.PlacementOffLabel);
        Assert.Equal(2, issue.Format);
        Assert.Equal(3, issue.Finding.Line);
        Assert.Equal("^FT600,40^A0N,24,24^FDBox", issue.Finding.Excerpt);
        Assert.Equal(LibraryChange.Persistent, issue.Change);
        Write("pallet.prn", "^XA^PW480^LL240^XZ");
        var missing = Assert.Single(Scan().Compare(first));
        Assert.Contains(missing.Issues, i => i.Format == 2 && i.Change == LibraryChange.Inconclusive);
        Assert.DoesNotContain(missing.Issues, i => i.Change == LibraryChange.Resolved);
    }

    [Fact]
    public void CapturesAndPreviouslyFilledValuesKeepLiteralMarkers()
    {
        Write("actual.prn", Raw);
        Write("actual.csv", "LOT\nreplaced");
        Write("label.zpl", Raw.Replace("##LOT##", "##NAME##"));
        Write("label.csv", "NAME\n##LOT##");
        var renderer = new LibraryRenderer();
        renderer.Render(Raw, 60, 30, 8, output: RenderOutput.Pixels);
        var files = Scan(true).Files;
        Assert.Equal(2, files.Count);
        Assert.All(files, f => Assert.Equal(renderer.Thumbnail(), f.Thumbnail));
        Assert.Equal(0, Assert.Single(files.Single(f => f.Matches(".prn")).Checks).Record);
        Assert.Equal(1, Assert.Single(files.Single(f => f.Matches(".zpl")).Checks).Record);
    }

    [Fact]
    public void MissingBrokenOrLockedSourcesDoNotResolveFindings()
    {
        string locked = Write("x/c.zpl", Outside);
        Write("x/a.zpl", Outside);
        string removed = Write("x/b.zpl", Outside);
        Write("y/a.zpl", Outside);
        LibrarySnapshot first = Scan();
        File.Delete(removed);
        Write("x/a.zpl", "^XA");
        Write("y/a.zpl", Raw);
        using var stream = File.Open(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var delta = Scan().Compare(first);
        Assert.Equal("x/b.zpl", Assert.Single(delta, f => f.Missing).File.RelativePath);
        Assert.Equal("y/a.zpl", Assert.Single(delta, f =>
            f.Issues.Any(i => i.Change == LibraryChange.Resolved)).File.RelativePath);
        Assert.All(delta.Where(f => f.File.RelativePath.StartsWith("x/")), f =>
            Assert.Contains(f.Issues, i => i.Change == LibraryChange.Inconclusive &&
                i.Finding.Code == FindingCodes.PlacementOffLabel));
    }

    [Fact]
    public void InvalidOrMissingSidecarsCannotEraseFailuresAndCsvIsOptIn()
    {
        Write("a.zpl", Outside);
        Write("a.csv", "LOT\nA");
        LibrarySnapshot before = Scan(true);
        Write("a.csv", "LOT\n\"unfinished");
        var broken = Assert.Single(Scan(true).Compare(before));
        Assert.Contains(broken.Issues, i => i.Change == LibraryChange.Inconclusive && i.Finding.Message.Contains("CSV"));
        Assert.Contains(broken.Issues, i => i.Record == 1 && i.Change == LibraryChange.Inconclusive);
        Assert.DoesNotContain(broken.Issues, i => i.Change == LibraryChange.Resolved);
        LibraryReview optOut = Assert.Single(Scan().Compare(before));
        Assert.All(optOut.Issues, i => Assert.Equal(LibraryChange.Current, i.Change));
        Assert.NotEmpty(optOut.File.Thumbnail);
        File.Delete(Path.Combine(_root.FullName, "a.csv"));
        Assert.Contains(Assert.Single(Scan(true).Compare(before)).Issues,
            i => i.Record == 1 && i.Change == LibraryChange.Inconclusive);
    }

    [Fact]
    public void MissingColumnDoesNotSubstituteSamplesOrReportAResolution()
    {
        Write("sale.zpl", Raw);
        Write("sale.csv", "OTHER\n001\n002");
        LibraryReview file = Assert.Single(Scan(true).Compare());
        Assert.Empty(file.File.Thumbnail);
        Assert.Equal([1, 2], file.Issues.Select(i => i.Record));
        Assert.All(file.Issues, i =>
        {
            Assert.Equal(LibraryChange.Inconclusive, i.Change);
            Assert.Contains("LOT", i.Finding.Message);
        });
    }

    [Fact]
    public void InvalidDataDoesNotHideTheUnfilledTemplateFromSearch()
    {
        Write("box.zpl", Raw);
        Write("box.csv", "LOT\n\"unterminated");
        var label = new LabelDocument { Elements = [new TextElement { Name = "Lot number", Text = "##LOT##" }] };
        Write("box.lfl", LabelDocumentJson.Serialize(label));
        Write("incomplete.zpl", "^XA^FO20,20^FD##LOT##");
        LibrarySnapshot result = Scan(true);
        Assert.Equal(3, result.Files.Count(f => f.Matches("##LOT##")));
        Assert.Equal("box.lfl", Assert.Single(result.Files, f => f.Matches("Lot number")).RelativePath);
        Assert.All(result.Compare(), f =>
        {
            Assert.Empty(f.File.Thumbnail);
            Assert.Equal(LibraryChange.Inconclusive, Assert.Single(f.Issues).Change);
        });
    }

    [Fact]
    public void AutomaticCsvInspectionBoundsTheTableBeforeFillingSparseRecords()
    {
        Write("oversize.zpl", Raw);
        string headers = string.Join(",", Enumerable.Range(1, 257).Select(n => "H" + n));
        Write("oversize.csv", headers + ",LOT\nA\nB");
        var report = Assert.Single(Scan(true).Compare());
        Assert.Contains("256", Assert.Single(report.Issues).Finding.Message);
        Assert.Contains("##LOT##", report.File.SearchText);
        Assert.Equal(2, LabelForge.Core.Templating.CsvTable.Parse(headers + "\nA\nB").Rows.Count);
    }

    [Fact]
    public void AFailedPreviewDoesNotHideANewProblemOnAnAddedRecord()
    {
        var label = new LabelDocument { Elements = [new BarcodeElement
        {
            X = 80, Y = 32, Symbology = BarcodeSymbology.Ean13, Data = "##CODE##",
        }] };
        Write("box.lfl", LabelDocumentJson.Serialize(label));
        Write("box.csv", $"CODE\nBAD\n{Good}");
        var before = Scan(true);
        Write("box.csv", $"CODE\nBAD\n{Good}\nBAD");
        var after = Assert.Single(Scan(true).Compare(before));
        Assert.Contains(after.Issues, i => i.Record == 3 && i.Change == LibraryChange.New &&
            i.Finding.Code == FindingCodes.BarcodeData);
    }

    [Fact]
    public void ADisappearingInvalidFileStillHasAnInconclusiveResult()
    {
        string file = Write("incomplete.zpl", "^XA^FDX^FS");
        var before = Scan();
        File.Delete(file);
        LibraryReview removed = Assert.Single(Scan().Compare(before));
        Assert.True(removed.Missing);
        Assert.Equal(LibraryChange.Inconclusive, Assert.Single(removed.Issues).Change);
    }

    [Fact]
    public void FilesAreComparedByPathAndFindingsByFieldEvenForRepeatedCodes()
    {
        var first = new TextElement { X = 900, Y = 30, Text = "One" };
        var second = new TextElement { X = 900, Y = 100, Text = "Two" };
        var document = new LabelDocument { Elements = [first, second] };
        Write("a.lfl", LabelDocumentJson.Serialize(document));
        LibrarySnapshot before = Scan();
        first.X = 50;
        document.Elements.Insert(0, new TextElement { X = 900, Y = 200, Text = "Three" });
        Write("a.lfl", LabelDocumentJson.Serialize(document));
        Write("sub/a.lfl", LabelDocumentJson.Serialize(document));
        var after = Scan();
        var rows = after.Compare(before);
        var changes = rows[0].Issues.Where(i => i.Finding.Code == FindingCodes.PlacementOffLabel).ToList();
        Assert.Equal(3, changes.Count);
        Assert.Contains(changes, i => i.Change == LibraryChange.Resolved && i.Finding.Excerpt.Contains("One"));
        Assert.Contains(changes, i => i.Change == LibraryChange.Persistent && i.Finding.Excerpt.Contains("Two"));
        Assert.Contains(changes, i => i.Change == LibraryChange.New && i.Finding.Excerpt.Contains("Three"));
        Assert.All(rows[1].Issues, i => Assert.Equal(LibraryChange.New, i.Change));
        Assert.All(after.Compare(before with { Folder = "elsewhere" }).SelectMany(f => f.Issues),
            i => Assert.Equal(LibraryChange.Current, i.Change));
    }

    [Theory]
    [InlineData("^XA^PW999999^LL900000^FO20,30^FDa^FS^XZ")]
    [InlineData("^XA^FO40,30^FDa^FS^XZ^XA")]
    [InlineData("a binary capture")]
    [InlineData("^XA^XA^XZ^XZ")]
    public void InvalidStreamsAreIsolatedFromTheirNeighbours(string source)
    {
        Write("1.prn", source);
        Write("2.zpl", Raw);
        var rows = Scan().Compare();
        Assert.Equal(LibraryChange.Inconclusive, Assert.Single(rows[0].Issues).Change);
        Assert.NotEmpty(rows[1].File.Thumbnail);
    }

    [Fact]
    public void CancellingAProgressingScanDoesNotReturnAPartialSnapshot()
    {
        Write("a.zpl", Raw);
        Write("b.zpl", Outside);
        using var cancellation = new CancellationTokenSource();
        var progress = new CancelAfterFirst(cancellation);
        Assert.Throws<OperationCanceledException>(() =>
            LabelLibrary.Scan(_root.FullName, cancellationToken: cancellation.Token, progress: progress));
        Assert.Equal(1, progress.Count);
        Assert.Equal(2, Scan().Files.Count);
    }

    private sealed class CancelAfterFirst(CancellationTokenSource cancellation) : IProgress<int>
    {
        public int Count { get; private set; }
        public void Report(int value)
        {
            Count = value;
            cancellation.Cancel();
        }
    }

    public void Dispose() => _root.Delete(recursive: true);
}
