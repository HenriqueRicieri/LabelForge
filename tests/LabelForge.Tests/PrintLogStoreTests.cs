using System.Net;
using System.Net.Sockets;
using System.Text;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Printing;

namespace LabelForge.Tests;

public sealed class PrintLogStoreTests : IDisposable
{
    private readonly string _tempDir;

    public PrintLogStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "lf-printlog-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup race.
        }
    }

    [Fact]
    public async Task CliPrint_LogHashMatchesExactBytesReceivedByFakePrinter()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        doc.Elements.Add(new TextElement { X = 20, Y = 20, Text = "LOG CHECK", FontHeightDots = 30 });
        string lflPath = Path.Combine(_tempDir, "label.lfl");
        File.WriteAllText(lflPath, LabelDocumentJson.Serialize(doc), Encoding.UTF8);

        var logStore = new PrintLogStore(Path.Combine(_tempDir, "print-log.jsonl"));

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        Task<byte[]> receiveTask = Task.Run(async () =>
        {
            using TcpClient client = await listener.AcceptTcpClientAsync();
            using var ms = new MemoryStream();
            await client.GetStream().CopyToAsync(ms);
            return ms.ToArray();
        });

        int exit = await BatchCli.RunAsync(
            ["print", lflPath, "--printer", $"tcp:127.0.0.1:{port}", "--copies", "3"],
            new StringWriter(),
            new StringWriter(),
            onPrinted: (path, printer, copies, job) => logStore.Record("CLI", path, printer, copies, job, keepZpl: false));

        Assert.Equal(CliExitCode.Ok, exit);
        byte[] receivedBytes = await receiveTask;

        PrintLogEntry entry = Assert.Single(logStore.ReadEntries());
        Assert.Equal("CLI", entry.Source);
        Assert.Equal(lflPath, entry.DocumentPath);
        Assert.Equal($"tcp:127.0.0.1:{port}", entry.Printer);
        Assert.Equal(3, entry.Copies);
        Assert.Equal(receivedBytes.Length, entry.ByteCount);
        Assert.Equal(PrintLogStore.ComputeSha256(receivedBytes), entry.Sha256);
        Assert.False(logStore.HasJob(entry));
    }

    [Fact]
    public void Rotation_CapsLogFileSizeAndRepeatedJobsAreKeptOnce()
    {
        string logPath = Path.Combine(_tempDir, "print-log.jsonl");
        var store = new PrintLogStore(logPath, maxFileBytes: 4096);

        string payload = "^XA^FO20,20^A0N,30,30^FD" + new string('A', 200) + "^FS^PQ2^XZ";
        for (int i = 0; i < 40; i++)
        {
            store.Record("Designer", $"doc-{i}.lfl", "FakeQueue", 2, payload, keepZpl: true);
        }

        Assert.True(File.Exists(store.RotatedFilePath), "Log should have rotated once size cap was exceeded.");
        Assert.True(new FileInfo(logPath).Length <= 4096, "Active log file must stay under maxFileBytes.");

        IReadOnlyList<PrintLogEntry> entries = store.ReadEntries();
        Assert.NotEmpty(entries);
        Assert.Equal("doc-39.lfl", entries[0].DocumentPath);
        Assert.Equal(ZplTextFile.ToBytes(payload), store.ReadJob(entries[0]));
        Assert.Single(Directory.GetFiles(store.JobsDirectory));
    }

    [Fact]
    public void KeepsTheNewestJobEvenWhenItExceedsTheKeptBytesCap()
    {
        string logPath = Path.Combine(_tempDir, "print-log.jsonl");
        var store = new PrintLogStore(logPath, maxKeptBytes: 1);
        string payload = "^XA^FO20,20^A0N,30,30^FDkeep me^FS^XZ";

        PrintLogEntry entry = store.Record("Designer", "doc.lfl", "FakeQueue", 1, payload, keepZpl: true);

        Assert.True(store.HasJob(entry));
        Assert.Equal(ZplTextFile.ToBytes(payload), store.ReadJob(entry));
    }

    [Fact]
    public void CorruptedStoredJobIsNotReportedAsAvailableForReprint()
    {
        string logPath = Path.Combine(_tempDir, "print-log.jsonl");
        var store = new PrintLogStore(logPath);
        string payload = "^XA^FDIntegrity^FS^XZ";
        PrintLogEntry entry = store.Record("Designer", "doc.lfl", "FakeQueue", 1, payload, keepZpl: true);
        Assert.True(store.HasJob(entry));

        string jobFile = Assert.Single(Directory.GetFiles(store.JobsDirectory));
        File.WriteAllBytes(jobFile, [1, 2, 3]);

        Assert.False(store.HasJob(entry));
    }
}
