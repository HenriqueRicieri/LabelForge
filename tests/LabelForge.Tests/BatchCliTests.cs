using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Printing;
using LabelForge.Core.Templating;

namespace LabelForge.Tests;

public sealed class BatchCliTests : IDisposable
{
    private readonly string _tempDir;

    public BatchCliTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "labelforge-cli-tests-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
    }

    private sealed class InterruptedWrite : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span[..6]);
            return ValueTask.FromException(new IOException("Connection reset during write"));
        }
    }

    [Fact]
    public async Task ResetAfterReceivingAPrefixRequiresCheckingThePrinterBeforeRetry()
    {
        const string target = "tcp:127.0.0.1:9100";
        string path = Path.Combine(_tempDir, "one.zpl");
        File.WriteAllText(path, "^XA^FDitem^FS^PQ2^XZ");
        using var stream = new InterruptedWrite();
        using var error = new StringWriter();
        using var output = new StringWriter();
        int successes = 0;
        var log = new PrintLogStore(Path.Combine(_tempDir, "print-log.jsonl"));
        int result = await BatchCli.RunAsync(["print", path, "--printer", target], output, error,
            tcpSender: (_, _, job, ct) => RawNetworkPrinter.WriteJobAsync(stream, job, ct),
            onPrinted: (_, _, _, _) => successes++,
            onUncertain: (file, printer, copies, job) =>
                log.Record("CLI", file, printer, copies, job, keepZpl: true, uncertain: true));

        Assert.Equal("^XA^FD"u8.ToArray(), stream.ToArray());
        Assert.Equal(5, result);
        Assert.Contains("before retrying", error.ToString());
        Assert.Equal(0, successes);
        Assert.Empty(output.ToString());
        PrintLogEntry entry = Assert.Single(log.ReadEntries());
        Assert.True(entry.Uncertain);
        Assert.Equal((path, target, 2), (entry.DocumentPath, entry.Printer, entry.Copies));
        Assert.Equal(File.ReadAllBytes(path), log.ReadJob(entry));
    }

    [Fact]
    public async Task UncertainQueueDoesNotCallSuccessHandler()
    {
        string path = Path.Combine(_tempDir, "one.zpl");
        File.WriteAllText(path, "^XA^FDitem^FS^XZ");
        int successes = 0, uncertain = 0;
        int result = await BatchCli.RunAsync(["print", path, "--printer", "local"], new StringWriter(), new StringWriter(),
            windowsQueueSender: (_, _) => throw new UncertainPrintException(new IOException("Partial write")),
            onPrinted: (_, _, _, _) => successes++, onUncertain: (_, _, _, _) => uncertain++);
        Assert.Equal((5, 0, 1), (result, successes, uncertain));
    }

    [Fact]
    public async Task FailedHistoryWriteDoesNotTurnAnAcceptedJobIntoAPrinterFailure()
    {
        string path = Path.Combine(_tempDir, "one.zpl");
        File.WriteAllText(path, "^XA^FDok^FS^XZ");
        using var error = new StringWriter();
        int sent = 0;
        int exit = await BatchCli.RunAsync(["print", path, "--printer", "local"], new StringWriter(), error,
            windowsQueueSender: (_, _) => sent++, onPrinted: (_, _, _, _) => throw new IOException("disk full"));
        Assert.Equal(1, sent);
        Assert.Equal(CliExitCode.Ok, exit);
        Assert.Contains("history", error.ToString());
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
            // Ignore temp cleanup race on Windows.
        }
    }

    [Fact]
    public async Task AmbiguousCode128_NeverPrintsOrOverwritesAnExport()
    {
        string input = WriteFile("legacy.lfl", """
            {"SchemaVersion":1,"Document":{"Elements":[
              {"$type":"barcode","Symbology":"Code128","AddCheckDigit":true,"Data":"246810"}
            ]}}
            """);
        string output = WriteFile("result.zpl", "keep");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int sent = 0;
        int printed = await BatchCli.RunAsync(["print", input, "--printer", "TestQueue"], stdout, stderr,
            windowsQueueSender: (_, _) => sent++);
        int exported = await BatchCli.RunAsync(["export", input, "--output", output], stdout, stderr);
        Assert.Equal(0, sent);
        Assert.Equal("keep", await File.ReadAllTextAsync(output));
        Assert.Equal(CliExitCode.BadInput, printed);
        Assert.Equal(CliExitCode.BadInput, exported);
        Assert.Empty(stdout.ToString());
        Assert.Contains("Mod 10", stderr.ToString(), StringComparison.Ordinal);
        Assert.Contains("Designer", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void CsvTable_ParsesCommaSemicolonAndQuotedFields()
    {
        CsvTable comma = CsvTable.Parse("ITEM,DESC\r\n001,\"Box, \"\"Large\"\"\"\r\n002,Plain\r\n");
        Assert.Equal(',', comma.Delimiter);
        Assert.Equal(2, comma.Rows.Count);
        Assert.Equal("Box, \"Large\"", comma.Rows[0].Values["DESC"]);

        CsvTable semi = CsvTable.Parse("\uFEFFITEM;EAN\n001;7891234567895\n");
        Assert.Equal(';', semi.Delimiter);
        Assert.Single(semi.Rows);
        Assert.Equal("7891234567895", semi.Rows[0].Values["EAN"]);
    }

    [Theory]
    [InlineData("##COUNT##", 0, "unknown")]
    [InlineData("bogus", 0, "unknown")]
    [InlineData("5", 7, "7 label(s)")]
    public async Task RawJob_ReportsActualQuantityOrUnknown(string quantity, int expectedLogCount, string expected)
    {
        string zpl = $"^XA^FDfirst^FS^PQ2^XZ^XA^FDsecond^FS^PQ{quantity}^XZ";
        string input = WriteFile("multi.zpl", zpl);
        string output = Path.Combine(_tempDir, "out.zpl");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int logged = -1;
        byte[]? received = null;
        int exit = await BatchCli.RunAsync(["print", input, "--printer", "TestQueue"], stdout, stderr,
            windowsQueueSender: (_, bytes) => received = bytes, onPrinted: (_, _, count, _) => logged = count);
        Assert.Equal(CliExitCode.Ok, exit);
        Assert.Equal(Encoding.UTF8.GetBytes(zpl), received);
        Assert.Equal(expectedLogCount, logged);
        Assert.Contains(expected, stdout.ToString(), StringComparison.OrdinalIgnoreCase);

        stdout.GetStringBuilder().Clear();
        exit = await BatchCli.RunAsync(["export", input, "--output", output], stdout, stderr);
        Assert.Equal(CliExitCode.Ok, exit);
        Assert.Equal(zpl, await File.ReadAllTextAsync(output));
        Assert.Contains(expected, stdout.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Print_SendsBatchToLoopbackTcpPrinter()
    {
        string lflPath = WriteSampleTemplateLfl();
        string csvPath = WriteFile("rows.csv", "PRODUCT,EAN\nApple,789123456789\nPear,789123456789\n");

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        Task<string> serverTask = Task.Run(async () =>
        {
            using TcpClient client = await listener.AcceptTcpClientAsync();
            return await ReadStatusJobExchangeAsync(client.GetStream());
        });

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int exit = await BatchCli.RunAsync(
            ["print", lflPath, "--printer", $"tcp:127.0.0.1:{port}", "--data", csvPath],
            stdout,
            stderr);

        Assert.Equal(CliExitCode.Ok, exit);
        string received = await serverTask;
        Assert.Contains("^FDApple^FS", received, StringComparison.Ordinal);
        Assert.Contains("^FDPear^FS", received, StringComparison.Ordinal);
        Assert.Empty(stderr.ToString());
    }

    private const string ReadyStatus = "\x02" + "000,0,0,0800,000,0,0,0,000,0,0,0\x03\r\n"
        + "\x02" + "000,0,0,0,0,2,4,0,00000000,1,000\x03\r\n\x02" + "0000,0\x03\r\n";

    private static async Task<string> ReadStatusJobExchangeAsync(Stream stream)
    {
        byte[] query = new byte[3];
        await stream.ReadExactlyAsync(query);
        Assert.Equal("~HS", Encoding.ASCII.GetString(query));
        await stream.WriteAsync(Encoding.ASCII.GetBytes(ReadyStatus));

        using var all = new MemoryStream();
        byte[] one = new byte[1];
        while (true)
        {
            int read = await stream.ReadAsync(one);
            if (read == 0) break;
            all.WriteByte(one[0]);
            byte[] bytes = all.GetBuffer();
            int length = (int)all.Length;
            if (length >= 6 && bytes[length - 3] == (byte)'~' && bytes[length - 2] == (byte)'H'
                && bytes[length - 1] == (byte)'S')
            {
                break;
            }
        }

        await stream.WriteAsync(Encoding.ASCII.GetBytes(ReadyStatus));
        byte[] job = all.ToArray();
        return Encoding.UTF8.GetString(job, 0, job.Length - 3);
    }

    [Fact]
    public async Task Print_ChecksPrinterStatusBeforeSendingOverTcp()
    {
        string path = Path.Combine(_tempDir, "one.zpl");
        File.WriteAllText(path, "^XA^FDitem^FS^XZ");
        string notReady = "\x02" + "000,1,0,0800,000,0,0,0,000,0,0,0\x03\r\n"
            + "\x02" + "000,0,0,0,0,2,4,0,00000000,1,000\x03\r\n\x02" + "0001,0\x03\r\n";

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task<byte[]> serverTask = Task.Run(async () =>
        {
            using TcpClient client = await listener.AcceptTcpClientAsync();
            NetworkStream stream = client.GetStream();
            var received = new MemoryStream();
            byte[] probe = new byte[3];
            await stream.ReadExactlyAsync(probe);
            if (Encoding.ASCII.GetString(probe) == "~HS")
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes(notReady));
            }
            else
            {
                received.Write(probe);
            }

            byte[] buffer = new byte[256];
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            try
            {
                while (true)
                {
                    int read = await stream.ReadAsync(buffer, cts.Token);
                    if (read == 0) break;
                    received.Write(buffer, 0, read);
                }
            }
            catch (OperationCanceledException)
            {
            }

            return received.ToArray();
        });

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int printed = 0;
        int exit = await BatchCli.RunAsync(["print", path, "--printer", $"tcp:127.0.0.1:{port}"],
            stdout, stderr, onPrinted: (_, _, _, _) => printed++);

        Assert.Equal(CliExitCode.PrinterError, exit);
        Assert.Equal(0, printed);
        Assert.Empty(stdout.ToString());
        Assert.Empty(await serverTask);
        Assert.Contains("not ready", stderr.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Print_SendsToWindowsQueueDelegate()
    {
        string lflPath = WriteSampleTemplateLfl();
        string csvPath = WriteFile("rows.csv", "PRODUCT,EAN\nMilk,789123456789\n");

        string? capturedPrinter = null;
        string? capturedZpl = null;
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        int exit = await BatchCli.RunAsync(
            ["print", lflPath, "--printer", "ZDesigner ZD421", "--data", csvPath, "--copies", "2"],
            stdout,
            stderr,
            windowsQueueSender: (printer, zpl) =>
            {
                capturedPrinter = printer;
                capturedZpl = System.Text.Encoding.UTF8.GetString(zpl);
            });

        Assert.Equal(CliExitCode.Ok, exit);
        Assert.Equal("ZDesigner ZD421", capturedPrinter);
        Assert.NotNull(capturedZpl);
        Assert.Contains("^FDMilk^FS", capturedZpl, StringComparison.Ordinal);
        Assert.Contains("^PQ2", capturedZpl, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Print_RecordsPendingIntentBeforeSendingAndResolvesIt()
    {
        string path = Path.Combine(_tempDir, "one.zpl");
        File.WriteAllText(path, "^XA^FDitem^FS^XZ");
        var log = new PrintLogStore(Path.Combine(_tempDir, "print-log.jsonl"));
        PrintLogEntry? duringSend = null;

        int exit = await BatchCli.RunAsync(["print", path, "--printer", "local"],
            new StringWriter(), new StringWriter(),
            windowsQueueSender: (_, _) => duringSend = Assert.Single(log.ReadEntries()),
            beginIntent: (file, printer, copies, job) => log.BeginIntent("CLI", file, printer, copies, job));

        Assert.Equal(CliExitCode.Ok, exit);
        Assert.NotNull(duringSend);
        Assert.True(duringSend!.Uncertain);
        PrintLogEntry final = Assert.Single(log.ReadEntries());
        Assert.False(final.Uncertain);
        Assert.NotEqual(duringSend.Sha256, string.Empty);
    }

    [Fact]
    public async Task Print_CancelsPendingIntentWhenSendingFailsBeforeDelivery()
    {
        string path = Path.Combine(_tempDir, "one.zpl");
        File.WriteAllText(path, "^XA^FDitem^FS^XZ");
        var log = new PrintLogStore(Path.Combine(_tempDir, "print-log.jsonl"));

        int exit = await BatchCli.RunAsync(["print", path, "--printer", "local"],
            new StringWriter(), new StringWriter(),
            windowsQueueSender: (_, _) => throw new InvalidOperationException("Offline"),
            beginIntent: (file, printer, copies, job) => log.BeginIntent("CLI", file, printer, copies, job));

        Assert.Equal(CliExitCode.PrinterError, exit);
        Assert.Empty(log.ReadEntries());
    }

    [Theory]
    [InlineData("zpl")]
    [InlineData("lfl")]
    public async Task MissingFunctionColumn_BlocksPrintAndExportAcrossTheWholeBatch(string extension)
    {
        const string call = "##@Label.Code(ID)@000##";
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        doc.Elements.Add(new TextElement { Text = "##ITEM## " + call, X = 20, Y = 40 });
        doc.SampleValues["@Label.Code(ID)"] = "123";
        string input = extension == "lfl"
            ? WriteFile("model.lfl", LabelDocumentJson.Serialize(doc))
            : WriteFile("model.zpl", $"^XA^FD##ITEM##^FS^XZ^XA^FD{call}^FS^XZ");
        string csv = WriteFile("items.csv", "ITEM\nPEAR\nAPPLE\n");
        string output = WriteFile("output.zpl", "keep");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int sent = 0;

        int printed = await BatchCli.RunAsync(["print", input, "--data", csv, "--printer", "TestQueue"],
            stdout, stderr, windowsQueueSender: (_, _) => sent++);
        int exported = await BatchCli.RunAsync(["export", input, "--data", csv, "--output", output], stdout, stderr);

        Assert.Equal(0, sent);
        Assert.Equal("keep", await File.ReadAllTextAsync(output));
        Assert.Equal(CliExitCode.BadData, printed);
        Assert.Equal(CliExitCode.BadData, exported);
        Assert.Empty(stdout.ToString());
        Assert.Contains("Row 1 (line 2): Missing CSV column '@Label.Code(ID)'.", stderr.ToString());
        Assert.Contains("Row 2 (line 3): Missing CSV column '@Label.Code(ID)'.", stderr.ToString());
    }

    [Fact]
    public async Task Print_BadCsvRowReportsErrorsAndSendsNothing()
    {
        string lflPath = WriteSampleTemplateLfl();
        // Row 2 has non-numeric EAN-13 data, which fails BarcodeValidator with an Error finding.
        string csvPath = WriteFile("bad.csv", "PRODUCT,EAN\nGood,789123456789\nBad,NOT-DIGITS\n");

        bool sent = false;
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        int exit = await BatchCli.RunAsync(
            ["print", lflPath, "--printer", "FakeQueue", "--data", csvPath],
            stdout,
            stderr,
            windowsQueueSender: (_, _) => sent = true);

        Assert.Equal(CliExitCode.BadData, exit);
        Assert.False(sent, "Printer must not receive anything when any CSV row is invalid.");
        Assert.Contains("Row 2", stderr.ToString(), StringComparison.Ordinal);
        Assert.Contains("Nothing was sent", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Export_WritesZplToFileAndHandlesErrorExitCodes()
    {
        string lflPath = WriteSampleTemplateLfl();
        string csvPath = WriteFile("rows.csv", "PRODUCT,EAN\nCheese,789123456789\n");
        string outPath = Path.Combine(_tempDir, "out.zpl");

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int ok = await BatchCli.RunAsync(["export", lflPath, "--data", csvPath, "--output", outPath], stdout, stderr);
        Assert.Equal(CliExitCode.Ok, ok);
        Assert.Contains("^FDCheese^FS", File.ReadAllText(outPath), StringComparison.Ordinal);

        int missingFile = await BatchCli.RunAsync(["export", Path.Combine(_tempDir, "nope.lfl")], stdout, stderr);
        Assert.Equal(CliExitCode.BadInput, missingFile);

        int missingPrinter = await BatchCli.RunAsync(["print", lflPath], stdout, stderr);
        Assert.Equal(CliExitCode.BadArguments, missingPrinter);

        int printerFail = await BatchCli.RunAsync(
            ["print", lflPath, "--printer", "DeadQueue"],
            stdout,
            stderr,
            windowsQueueSender: (_, _) => throw new InvalidOperationException("Offline"));
        Assert.Equal(CliExitCode.PrinterError, printerFail);
    }

    [Theory]
    [InlineData("project")]
    [InlineData("template")]
    [InlineData("data")]
    [InlineData("relative")]
    [InlineData("case")]
    [InlineData("template-link")]
    [InlineData("data-link")]
    public async Task Export_RejectsTheInputOrCsvEvenByAnotherName(string destination)
    {
        if (destination is "case" or "template-link" or "data-link" && !OperatingSystem.IsWindows())
        {
            return;
        }

        string input = destination == "project" ? WriteSampleTemplateLfl()
            : WriteFile("template.zpl", "^XA^FD##PRODUCT##^FS^XZ");
        string data = WriteFile("rows.csv", "PRODUCT,EAN\nMilk,789123456789\n");
        byte[] original = File.ReadAllBytes(input);
        byte[] rows = File.ReadAllBytes(data);
        string output = destination switch
        {
            "data" => data,
            "relative" => Path.Combine(Path.GetRelativePath(Environment.CurrentDirectory, _tempDir),
                "out", "..", "template.zpl"),
            "case" => Path.Combine(_tempDir, "TEMPLATE.ZPL"),
            "template-link" or "data-link" => Path.Combine(_tempDir, "alias.zpl"),
            _ => input,
        };
        if (destination is "template-link" or "data-link")
        {
            Assert.True(CreateHardLink(output, destination == "data-link" ? data : input, IntPtr.Zero),
                $"Could not create hard link: {Marshal.GetLastWin32Error()}");
        }

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int exit = await BatchCli.RunAsync(["export", input, "--data", data, "--output", output], stdout, stderr);

        Assert.Equal(original, File.ReadAllBytes(input));
        Assert.Equal(rows, File.ReadAllBytes(data));
        Assert.Equal(CliExitCode.BadInput, exit);
        Assert.Empty(stdout.ToString());
        Assert.Contains("--output", stderr.ToString(), StringComparison.Ordinal);
        Assert.Equal(destination is "template-link" or "data-link" ? 3 : 2, Directory.GetFiles(_tempDir).Length);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string newName, string existingName, IntPtr securityAttributes);

    [Fact]
    public async Task Export_ReplacesADistinctDestinationWithoutTruncatingAnOpenReader()
    {
        string input = WriteFile("label.zpl", "^XA^FD##PRODUCT##^FS^XZ");
        string data = WriteFile("rows.csv", "PRODUCT\nMilk\n");
        string directory = Directory.CreateDirectory(Path.Combine(_tempDir, "out")).FullName;
        string output = Path.Combine(directory, "label.zpl");
        await File.WriteAllBytesAsync(output, [0xff, 0x00]);
        using var reader = File.Open(output, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        int exit = await BatchCli.RunAsync(["export", input, "-d", data, "-o", output], TextWriter.Null, TextWriter.Null);

        Assert.Equal(CliExitCode.Ok, exit);
        Assert.Equal("^XA^FDMilk^FS^XZ", ZplTextFile.ReadFile(output).Text.TrimEnd());
        Assert.Equal(0xff, reader.ReadByte());
        Assert.Single(Directory.GetFiles(directory));
        Assert.Contains("##PRODUCT##", ZplTextFile.ReadFile(input).Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Export_FailureOrCancellationKeepsTheExistingOutput(bool cancel)
    {
        if (!cancel && !OperatingSystem.IsWindows()) return;
        string input = WriteFile("label.zpl", "^XA^FDnew^FS^XZ");
        string output = WriteFile("old.zpl", "previous job");
        byte[] original = File.ReadAllBytes(output);
        // Allow truncation but deny replacement, so a failed commit must discard the temporary file.
        using var reader = cancel ? null : File.Open(output, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var stdout = new StringWriter();
        int exit = await BatchCli.RunAsync(["export", input, "-o", output], stdout, TextWriter.Null,
            cancellationToken: new CancellationToken(cancel));

        Assert.Equal(CliExitCode.BadInput, exit);
        Assert.Empty(stdout.ToString());
        Assert.Equal(original, File.ReadAllBytes(output));
        Assert.Equal(2, Directory.GetFiles(_tempDir).Length);
    }

    [Fact]
    public async Task Export_WithoutOutputWritesOnlyZplToStdout()
    {
        const string zpl = "^XA^FDok^FS^XZ";
        string input = WriteFile("label.zpl", zpl);
        var stdout = new StringWriter();
        int exit = await BatchCli.RunAsync(["export", input], stdout, TextWriter.Null);

        Assert.Equal(CliExitCode.Ok, exit);
        Assert.Equal(zpl, stdout.ToString());
        Assert.Single(Directory.GetFiles(_tempDir));
    }

    [Fact]
    public void SampleScenarios_RoundTripInLflAndValidateAllRowsFlagsBadRecords()
    {
        var doc = new LabelDocument
        {
            WidthMm = 80,
            HeightMm = 40,
            Dpmm = 8,
            TextEncoding = TextEncodingMode.Legacy850,
        };
        doc.Elements.Add(new TextElement { Name = "Title", X = 20, Y = 20, Text = "##PRODUCT##", FontHeightDots = 30 });
        doc.Elements.Add(new BarcodeElement
        {
            Name = "EAN",
            X = 20, Y = 80,
            Symbology = BarcodeSymbology.Ean13,
            Data = "##EAN##",
            HeightDots = 70, ModuleWidthDots = 2,
        });

        doc.GetOrCreateSampleScenarios().Add(new SampleScenario("Default", new Dictionary<string, string>
        {
            ["PRODUCT"] = "Milk",
            ["EAN"] = "789123456789",
        }));
        doc.GetOrCreateSampleScenarios().Add(new SampleScenario("Accents", new Dictionary<string, string>
        {
            ["PRODUCT"] = "Pao de Queijo",
            ["EAN"] = "789123456789",
        }));

        string json = LabelDocumentJson.Serialize(doc);
        LabelDocument reloaded = LabelDocumentJson.Deserialize(json);
        Assert.NotNull(reloaded.SampleScenarios);
        Assert.Equal(2, reloaded.SampleScenarios.Count);
        Assert.Equal("Accents", reloaded.SampleScenarios[1].Name);

        // Row 1 valid; Row 2 has euro sign (unencodable in Legacy CP850); Row 3 has invalid EAN.
        CsvTable table = CsvTable.Parse("PRODUCT,EAN\nOK,789123456789\nPrice \u20AC10,789123456789\nBadCode,ABC\n");
        IReadOnlyList<CsvRowResult> results = CsvBatchEngine.ValidateAllRows(reloaded, table);

        Assert.Equal(3, results.Count);
        Assert.False(results[0].HasErrors);
        Assert.True(results[1].HasErrors);
        Assert.Contains(results[1].Findings, f => f.Code == LabelForge.Core.Checks.FindingCodes.EncodingUnencodable);
        Assert.True(results[2].HasErrors);
        Assert.Contains(results[2].Findings, f => f.Code == LabelForge.Core.Checks.FindingCodes.BarcodeData);
    }

    private string WriteSampleTemplateLfl()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        doc.Elements.Add(new TextElement { Name = "Product", X = 40, Y = 40, Text = "##PRODUCT##", FontHeightDots = 36 });
        doc.Elements.Add(new BarcodeElement
        {
            Name = "EAN",
            X = 40, Y = 120,
            Symbology = BarcodeSymbology.Ean13,
            Data = "##EAN##",
            HeightDots = 80, ModuleWidthDots = 2,
        });
        return WriteFile("template.lfl", LabelDocumentJson.Serialize(doc));
    }

    private string WriteFile(string name, string content)
    {
        string path = Path.Combine(_tempDir, name);
        File.WriteAllText(path, content, Encoding.UTF8);
        return path;
    }
}
