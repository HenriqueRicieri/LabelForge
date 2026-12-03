using System.Net;
using System.Net.Sockets;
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
            using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
            return await reader.ReadToEndAsync();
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
                capturedZpl = zpl;
            });

        Assert.Equal(CliExitCode.Ok, exit);
        Assert.Equal("ZDesigner ZD421", capturedPrinter);
        Assert.NotNull(capturedZpl);
        Assert.Contains("^FDMilk^FS", capturedZpl, StringComparison.Ordinal);
        Assert.Contains("^PQ2", capturedZpl, StringComparison.Ordinal);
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
