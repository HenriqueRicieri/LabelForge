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
            NetworkStream stream = client.GetStream();
            byte[] query = new byte[3];
            await stream.ReadExactlyAsync(query);
            Assert.Equal("~HS", Encoding.ASCII.GetString(query));
            await stream.WriteAsync(Encoding.ASCII.GetBytes(ReadyStatus));
            using var ms = new MemoryStream();
            byte[] one = new byte[1];
            while (true)
            {
                int read = await stream.ReadAsync(one);
                if (read == 0) break;
                ms.WriteByte(one[0]);
                byte[] bytes = ms.GetBuffer();
                int length = (int)ms.Length;
                if (length >= 6 && bytes[length - 3] == (byte)'~' && bytes[length - 2] == (byte)'H'
                    && bytes[length - 1] == (byte)'S')
                {
                    break;
                }
            }

            await stream.WriteAsync(Encoding.ASCII.GetBytes(ReadyStatus));
            return ms.ToArray()[..^3];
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

    private const string ReadyStatus = "\x02" + "000,0,0,0800,000,0,0,0,000,0,0,0\x03\r\n"
        + "\x02" + "000,0,0,0,0,2,4,0,00000000,1,000\x03\r\n\x02" + "0000,0\x03\r\n";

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

    [Fact]
    public void PendingIntentStaysUncertainUntilCompletedOrCancelled()
    {
        string logPath = Path.Combine(_tempDir, "print-log.jsonl");
        var store = new PrintLogStore(logPath);
        string payload = "^XA^FDPending^FS^XZ";

        PrintIntent cancelled = store.BeginIntent("CLI", "doc.lfl", "tcp:127.0.0.1:9100", 1, ZplTextFile.ToBytes(payload));
        Assert.True(Assert.Single(store.ReadEntries()).Uncertain);
        cancelled.Cancel();
        Assert.Empty(store.ReadEntries());

        PrintIntent sent = store.BeginIntent("CLI", "doc.lfl", "tcp:127.0.0.1:9100", 1,
            ZplTextFile.ToBytes(payload), keepZpl: true);
        Assert.True(Assert.Single(store.ReadEntries()).Uncertain);
        sent.Complete(uncertain: false);
        PrintLogEntry entry = Assert.Single(store.ReadEntries());
        Assert.False(entry.Uncertain);
        Assert.Equal(ZplTextFile.ToBytes(payload), store.ReadJob(entry));
    }

    [Fact]
    public void OversizedJobRecordsWhyItWasNotKept()
    {
        string logPath = Path.Combine(_tempDir, "print-log.jsonl");
        var store = new PrintLogStore(logPath);
        byte[] job = new byte[(16 * 1024 * 1024) + 1];

        PrintLogEntry entry = store.Record("Designer", "big.lfl", "FakeQueue", 1, job, keepZpl: true);

        Assert.Equal(PrintLogStore.JobStoreTooLarge, entry.JobStoreReason);
        Assert.False(store.HasJob(entry));
        Assert.Contains("\"jobStoreReason\":\"TooLarge\"", File.ReadAllText(logPath));
    }

    [Fact]
    public void SweepRemovesOrphanJobFilesAndReportsMissingJobs()
    {
        string logPath = Path.Combine(_tempDir, "print-log.jsonl");
        var store = new PrintLogStore(logPath);
        PrintLogEntry kept = store.Record("Designer", "one.lfl", "FakeQueue", 1, "^XA^FDone^FS^XZ", keepZpl: true);
        Assert.Equal(PrintLogStore.JobStoreStored, kept.JobStoreReason);
        string keptFile = Path.Combine(store.JobsDirectory, kept.Sha256 + ".zpl.gz");
        Assert.True(File.Exists(keptFile));

        PrintLogEntry missing = store.Record("Designer", "two.lfl", "FakeQueue", 1, "^XA^FDtwo^FS^XZ", keepZpl: true);
        string missingFile = Path.Combine(store.JobsDirectory, missing.Sha256 + ".zpl.gz");
        File.Delete(missingFile);
        string orphan = Path.Combine(store.JobsDirectory, new string('A', 64) + ".zpl.gz");
        File.WriteAllBytes(orphan, [1, 2, 3]);

        PrintLogSweep sweep = store.Sweep();

        Assert.Equal(1, sweep.OrphansRemoved);
        Assert.False(File.Exists(orphan));
        Assert.True(File.Exists(keptFile));
        Assert.Contains(missing.Sha256, sweep.MissingJobs);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SweepKeepsJobsWhenTheLogCannotBeFullyRead(bool locked)
    {
        string logPath = Path.Combine(_tempDir, "print-log.jsonl");
        var store = new PrintLogStore(logPath);
        PrintLogEntry kept = store.Record("Designer", "one.lfl", "FakeQueue", 1, "^XA^FDone^FS^XZ", keepZpl: true);
        string keptFile = Path.Combine(store.JobsDirectory, kept.Sha256 + ".zpl.gz");
        if (!locked)
        {
            File.WriteAllText(logPath, "{damaged\n");
        }

        using (locked ? new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.None) : null)
        {
            Assert.Equal(0, store.Sweep().OrphansRemoved);
        }

        Assert.True(File.Exists(keptFile));
    }
}
