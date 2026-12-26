using System.Text;
using LabelForge.Core.Checks;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Printing;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;

namespace LabelForge.Tests;

/// <summary>What a print sends, how many labels it makes, and what is kept to send it again.</summary>
public sealed class PrintedBytesTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 21, 10, 0, 0);

    private readonly string _dir = Directory.CreateTempSubdirectory("lf-printed-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData("^XA^CI27^FDSão^FS^XZ", true)]
    [InlineData("^XA^FDSão^FS^XZ", true)]
    [InlineData("^XA^CI28^FDSão^FS^XZ", false)]
    [InlineData("^XA^CI27^FDSão 5 €^FS^XZ", false)]
    public void Latin1Text_KeepsItsBytesUnlessItNeedsUtf8(string zpl, bool kept)
    {
        byte[] expected = kept ? Encoding.Latin1.GetBytes(zpl) : Encoding.UTF8.GetBytes(zpl);

        Assert.Equal(expected, ZplTextFile.ToBytes(zpl, recovered: true));
        Assert.Equal(Encoding.UTF8.GetBytes(zpl), ZplTextFile.ToBytes(zpl, recovered: false));
    }

    [Theory]
    [InlineData("^XA^CI27^FDSão^FS^XZ", 0)]
    [InlineData("^XA^FDSão^FS^XZ", 1)]
    public void Latin1Bytes_AreMisreadOnlyOutsideCodePage1252(string zpl, int issues)
    {
        Assert.Equal(issues, ZplEncodingChecks.Find(zpl, latin1: true).Count);
        Assert.Single(ZplEncodingChecks.Find(zpl));
    }

    [Theory]
    [InlineData("^XA^FDx^FS^XZ", 1, 1L)]
    [InlineData("^XA^FDx^FS^PQ2^XZ^XA^FDy^FS^PQ5,0,0,Y^XZ", 2, 7L)]
    [InlineData("^XA^PQ,0,0,Y^FDx^FS^XZ", 1, 1L)]
    [InlineData("^XA^PQ##QTD##^FDx^FS^XZ^XA^FDy^FS^XZ", 2, null)]
    [InlineData("^XA^PQ123456789012^FDx^FS^XZ", 1, null)]
    [InlineData("^XA^JUS^XZ^XA^FDx^FS^XZ", 1, 1L)]
    [InlineData("^XA^DFR:A.ZPL^FDx^FS^PQ9^XZ^XA^XFR:A.ZPL^PQ3^XZ", 1, 3L)]
    [InlineData("^XA^FDx^FS^ISR:A.GRF,N^XZ^XA^ILR:A.GRF^PQ4^XZ", 1, 4L)]
    [InlineData("~DGR:A.GRF,2,1,FFFF^XA^XGR:A.GRF^PQ2^XZ", 1, 2L)]
    [InlineData("^XA^FDnever closed", 0, 0L)]
    [InlineData("", 0, 0L)]
    public void JobSize_AddsUpTheQuantityOfEveryPrintedBlock(string zpl, int formats, long? labels) =>
        Assert.Equal(new ZplJobSize(formats, labels), ZplJobSize.Read(zpl));

    [Theory]
    [InlineData("^XA^FD##V##^FS^XZ", "São", "^XA^FH_^FDS_C6o^FS^XZ")]
    [InlineData("^XA^CI27^FD##V##^FS^XZ", "São", "^XA^CI27^FH_^FDS_E3o^FS^XZ")]
    [InlineData("^XA^CI28^FD##V##^FS^XZ", "São", "^XA^CI28^FDSão^FS^XZ")]
    [InlineData("^XA^FH\\^FDJo\\C6o ##V##^FS^XZ", "São", "^XA^FH\\^FDJo\\C6o S\\C6o^FS^XZ")]
    [InlineData("^XA^FDa_b ##V##^FS^XZ", "São", "^XA^FH\\^FDa_b S\\C6o^FS^XZ")]
    [InlineData("^XA^FD##V##^FS^XZ", "1^2", "^XA^FH_^FD1_5E2^FS^XZ")]
    [InlineData("^XA^FH_^FD##V##^FS^XZ", "S_C6o", "^XA^FH_^FDS_5FC6o^FS^XZ")]
    [InlineData("^XA^FD##V##^FS^FD##V##^FS##@SET_PRINTER(1)##^XZ", "plain", "^XA^FDplain^FS^FDplain^FS^XZ")]
    public void FilledValue_IsWrittenInTheCodePageThePrinterReads(string template, string value, string expected)
    {
        string filled = ZplTemplateFiller.Fill(template, _ => value);

        Assert.Equal(expected, filled);
        Assert.Empty(ZplEncodingChecks.Find(filled));
    }

    [Theory]
    [InlineData(TextEncodingMode.Legacy850, "^FH_^FDGr_C6o 12^FS")]
    [InlineData(TextEncodingMode.Utf8, "^FDGrão 12^FS")]
    public void TestJob_FillsMarkersWithThePreviewValuesAndLeavesTheDocumentAlone(
        TextEncodingMode encoding, string field)
    {
        var label = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8, TextEncoding = encoding };
        label.Print.Copies = 3;
        label.SampleValues["PRODUTO"] = "Picanha";
        label.Elements.Add(new TextElement { X = 10, Y = 10, Text = "##PRODUTO## ##LOTE##", FontHeightDots = 30 });
        string before = LabelDocumentJson.Serialize(label);
        var row = new Dictionary<string, string> { ["PRODUTO"] = "Grão", ["LOTE"] = "12" };

        PrintJobResult samples = PrintJob.BuildTest(label, Now);
        PrintJobResult csv = PrintJob.BuildTest(label, Now, row);

        Assert.Contains($"^FDPicanha {TemplateSubstitutor.DefaultSampleValue}^FS", samples.Zpl, StringComparison.Ordinal);
        Assert.Contains(field, csv.Zpl, StringComparison.Ordinal);
        Assert.Contains("^FDTEST^FS", csv.Zpl, StringComparison.Ordinal);
        Assert.Equal(3, csv.Labels);
        Assert.Equal(before, LabelDocumentJson.Serialize(label));
        Assert.Contains("##PRODUTO## ##LOTE##", PrintJob.Build(label, Now).Zpl, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(10, 1, 10)]
    [InlineData(10, 3, 12)]
    public void StatedTotal_IsWhatTheRunProduces(int copies, int across, int expected)
    {
        var label = new LabelDocument { WidthMm = 30, HeightMm = 20, Dpmm = 8, LabelsAcross = across };
        label.Print.Copies = copies;
        label.Elements.Add(new TextElement { X = 5, Y = 5, Text = "A", FontHeightDots = 20 });

        Assert.Equal(expected, PrintJob.CountLabels(label));
        Assert.Equal(expected, PrintJob.Build(label, Now).Labels);
    }

    [Fact]
    public void KeptJob_ComesBackByteForByteAndOnlyWhileItMatchesItsDigest()
    {
        var store = new PrintLogStore(Path.Combine(_dir, "log.jsonl"));
        byte[] job = Encoding.Latin1.GetBytes("^XA^CI27^FDSão^FS^XZ");
        store.Record("Viewer", "a.zpl", "tcp:h:9100", 0, job, keepZpl: true, uncertain: true);

        PrintLogEntry entry = Assert.Single(store.ReadEntries());
        Assert.Equal(job, store.ReadJob(entry));
        Assert.Equal((0, "x?", true), (entry.Copies, entry.CopiesDisplay, entry.Uncertain));

        string file = Assert.Single(Directory.GetFiles(store.JobsDirectory));
        File.WriteAllBytes(file, [1, 2, 3]);
        Assert.Null(store.ReadJob(entry));
        Assert.Null(store.ReadJob(entry with { Sha256 = "..\\..\\x" }));
    }

    [Fact]
    public void KeptJobs_StayUnderTheirLimitByDroppingTheOldest()
    {
        const int limit = 10_000;
        var store = new PrintLogStore(Path.Combine(_dir, "log.jsonl"), maxKeptBytes: limit);
        var random = new Random(1);
        for (int i = 0; i < 12; i++)
        {
            byte[] job = new byte[2_000];
            random.NextBytes(job);
            store.Record("Designer", $"{i}.lfl", "Queue", 1, job, keepZpl: true);
            Assert.InRange(store.KeptBytes(), 1, limit);
            Thread.Sleep(20);
        }

        IReadOnlyList<PrintLogEntry> entries = store.ReadEntries();
        Assert.Equal(12, entries.Count);
        Assert.True(store.HasJob(entries[0]));
        Assert.False(store.HasJob(entries[^1]));
    }

    [Fact]
    public void OversizedJob_IsLoggedButNotKept()
    {
        var store = new PrintLogStore(Path.Combine(_dir, "log.jsonl"));
        store.Record("Designer", "run.lfl", "Queue", 9999, new byte[17 * 1024 * 1024], keepZpl: true);

        Assert.False(store.HasJob(Assert.Single(store.ReadEntries())));
    }

    [Fact]
    public void JobKeptInsideTheLogByOlderVersions_CanStillBeReprinted()
    {
        const string zpl = "^XA^FDold^FS^XZ";
        string path = Path.Combine(_dir, "log.jsonl");
        File.WriteAllText(path,
            $$"""{"timestampUtc":"2026-12-10T10:00:00+00:00","source":"Designer","documentPath":"a.lfl","printer":"Q","copies":2,"byteCount":15,"sha256":"{{PrintLogStore.ComputeSha256(zpl)}}","zpl":"{{zpl}}","shortHash":"x","hasZpl":true}""" + "\n");
        var store = new PrintLogStore(path);

        Assert.Equal(Encoding.UTF8.GetBytes(zpl), store.ReadJob(Assert.Single(store.ReadEntries())));
    }

    [Fact]
    public async Task Cli_SendsALatin1FileAsItIsAndCountsEveryLabel()
    {
        string path = Path.Combine(_dir, "legacy.zpl");
        byte[] file = Encoding.Latin1.GetBytes("^XA^CI27^FDSão^FS^PQ2^XZ^XA^FDb^FS^PQ5^XZ");
        await File.WriteAllBytesAsync(path, file);
        byte[]? sent = null;
        var output = new StringWriter();

        int exit = await BatchCli.RunAsync(
            ["print", path, "--printer", "Queue"], output, new StringWriter(),
            windowsQueueSender: (_, job) => sent = job);

        Assert.Equal(CliExitCode.Ok, exit);
        Assert.Equal(file, sent);
        Assert.Contains("Sent 7 label(s)", output.ToString(), StringComparison.Ordinal);
    }
}
