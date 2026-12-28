using System.Globalization;
using System.Text;
using LabelForge.Core.Checks;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;

namespace LabelForge.Core.Printing;

/// <summary>Script-friendly exit codes returned by the headless LabelForge CLI.</summary>
public static class CliExitCode
{
    public const int Ok = 0;
    public const int BadArguments = 1;
    public const int BadInput = 2;
    public const int BadData = 3;
    public const int PrinterError = 4;
    public const int DeliveryUncertain = 5;
}

/// <summary>
/// Headless CLI entry point supporting batch printing and ZPL export without launching
/// the desktop UI:
///   LabelForge print &lt;file.lfl|file.zpl&gt; --printer &lt;tcp:host[:port]|queue&gt; [--data values.csv] [--copies n]
///   LabelForge export &lt;file.lfl|file.zpl&gt; [--data values.csv] [--copies n] [--output out.zpl]
/// </summary>
public static class BatchCli
{
    public static bool IsCliInvocation(string[] args) =>
        args.Length > 0 &&
        args[0].ToLowerInvariant() is "print" or "export" or "--help" or "-h";

    public static async Task<int> RunAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        Func<string, int, byte[], CancellationToken, Task>? tcpSender = null,
        Action<string, byte[]>? windowsQueueSender = null,
        Action<string, string, int, byte[]>? onPrinted = null,
        CancellationToken cancellationToken = default,
        Action<string, string, int, byte[]>? onUncertain = null,
        Func<string, string, int, byte[], PrintIntent?>? beginIntent = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        if (args.Length == 0 || args[0] is "--help" or "-h")
        {
            WriteUsage(stdout);
            return CliExitCode.Ok;
        }

        string verb = args[0].ToLowerInvariant();
        if (verb is not ("print" or "export"))
        {
            await stderr.WriteLineAsync($"Unknown command '{args[0]}'.").ConfigureAwait(false);
            WriteUsage(stderr);
            return CliExitCode.BadArguments;
        }

        if (!TryParseArgs(args[1..], verb, out CliOptions? options, out string? argError))
        {
            await stderr.WriteLineAsync(argError ?? "Invalid arguments.").ConfigureAwait(false);
            WriteUsage(stderr);
            return CliExitCode.BadArguments;
        }

        if (!File.Exists(options!.InputPath))
        {
            await stderr.WriteLineAsync($"Input file not found: {options.InputPath}").ConfigureAwait(false);
            return CliExitCode.BadInput;
        }

        bool isLfl = options.InputPath.EndsWith(".lfl", StringComparison.OrdinalIgnoreCase);
        LabelDocument? document = null;
        string? rawZpl = null;
        bool recovered = false;

        try
        {
            if (isLfl)
            {
                string json = await File.ReadAllTextAsync(options.InputPath, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
                document = LabelDocumentJson.Deserialize(json);
            }
            else
            {
                ZplTextRead read = ZplTextFile.ReadFile(options.InputPath);
                (rawZpl, recovered) = (read.Text, read.Recovered);
            }
        }
        catch (Exception ex)
        {
            await stderr.WriteLineAsync($"Could not read input file '{options.InputPath}': {ex.Message}").ConfigureAwait(false);
            return CliExitCode.BadInput;
        }

        string finalZpl;
        long? labelCount;

        if (!string.IsNullOrEmpty(options.DataPath))
        {
            CsvTable table;
            try
            {
                table = CsvTable.LoadFile(options.DataPath);
            }
            catch (Exception ex)
            {
                await stderr.WriteLineAsync($"Could not read CSV '{options.DataPath}': {ex.Message}").ConfigureAwait(false);
                return CliExitCode.BadData;
            }

            CsvBatchResult batch = document is not null
                ? CsvBatchEngine.BuildBatch(document, table, options.Copies)
                : CsvBatchEngine.BuildRawZplBatch(rawZpl!, table, copiesOverride: options.Copies);

            if (!batch.Success)
            {
                await stderr.WriteLineAsync(
                    $"CSV validation failed ({batch.FailingRows.Count} of {batch.TotalRows} row(s) have errors). Nothing was sent.")
                    .ConfigureAwait(false);
                foreach (CsvRowResult row in batch.FailingRows)
                {
                    foreach (string err in row.Errors)
                    {
                        await stderr.WriteLineAsync($"  Row {row.RecordIndex} (line {row.LineNumber}): {err}").ConfigureAwait(false);
                    }

                    foreach (LabelFinding finding in row.Findings.Where(f => f.Severity == FindingSeverity.Error))
                    {
                        await stderr.WriteLineAsync($"  Row {row.RecordIndex} (line {row.LineNumber}) [{finding.Code}]: {finding.Message}")
                            .ConfigureAwait(false);
                    }
                }

                return CliExitCode.BadData;
            }

            finalZpl = batch.Zpl;
            labelCount = batch.TotalLabels;
        }
        else if (document is not null)
        {
            if (options.Copies is { } copies)
            {
                document.Print.Copies = copies;
            }

            PrintJobResult built = PrintJob.Build(document, DateTime.Now);
            finalZpl = built.Zpl;
            labelCount = built.Labels;
        }
        else
        {
            int copies = Math.Max(1, options.Copies ?? 1);
            if (copies == 1)
            {
                finalZpl = rawZpl!;
            }
            else
            {
                var sb = new StringBuilder(rawZpl!.Length * copies);
                for (int i = 0; i < copies; i++)
                {
                    if (sb.Length > 0 && sb[^1] != '\n')
                    {
                        sb.Append('\n');
                    }

                    sb.Append(rawZpl);
                }

                finalZpl = sb.ToString();
            }

            labelCount = copies;
        }

        // A raw file states its own quantities, which --copies multiplies.
        if (rawZpl is not null)
        {
            labelCount = ZplJobSize.Read(finalZpl).Labels;
        }

        string quantity = labelCount is { } count ? $"{count} label(s)" : "a job with unknown label count";
        int logCount = labelCount is > 0 and <= int.MaxValue ? (int)labelCount.Value : 0;
        byte[] job = ZplTextFile.ToBytes(finalZpl, recovered);
        if (verb == "export")
        {
            try
            {
                if (!string.IsNullOrEmpty(options.OutputPath))
                {
                    string output = Path.GetFullPath(options.OutputPath);
                    if (FileIdentity.SameFile(output, options.InputPath) ||
                        (!string.IsNullOrEmpty(options.DataPath) && FileIdentity.SameFile(output, options.DataPath)))
                    {
                        await stderr.WriteLineAsync("--output must be a different file from the input and --data CSV.")
                            .ConfigureAwait(false);
                        return CliExitCode.BadInput;
                    }

                    await AtomicFile.WriteAllBytesAsync(output, job, cancellationToken)
                        .ConfigureAwait(false);
                    await stdout.WriteLineAsync($"Exported {quantity} to {options.OutputPath}.").ConfigureAwait(false);
                }
                else
                {
                    await stdout.WriteAsync(finalZpl).ConfigureAwait(false);
                }

                return CliExitCode.Ok;
            }
            catch (Exception ex)
            {
                await stderr.WriteLineAsync($"Could not write output: {ex.Message}").ConfigureAwait(false);
                return CliExitCode.BadInput;
            }
        }

        string printerTarget = options.Printer!;
        bool tcp = TryParseTcpTarget(printerTarget, out string host, out int port);
        string destination = tcp ? $"tcp:{host}:{port}" : printerTarget;
        PrintIntent? intent = null;

        void CompleteLog(Action<string, string, int, byte[]>? callback, bool uncertain)
        {
            if (intent is not null) intent.Complete(uncertain);
            else Record(callback);
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            intent = beginIntent?.Invoke(options.InputPath, destination, logCount, job);
            if (tcp && tcpSender is null)
            {
                NetworkPrintResult result = await RawNetworkPrinter
                    .SendWithStatusAsync(host, port, job, cancellationToken)
                    .ConfigureAwait(false);
                if (result.Delivery == PrintDelivery.NotSent)
                {
                    intent?.Cancel();
                    string reason = result.Before is { } status && !status.IsReady
                        ? "The printer is not ready. Job was not sent."
                        : result.Error ?? "The printer status check failed. Job was not sent.";
                    await stderr.WriteLineAsync($"Print failed for '{printerTarget}': {reason}")
                        .ConfigureAwait(false);
                    return CliExitCode.PrinterError;
                }

                if (result.Delivery == PrintDelivery.Uncertain)
                {
                    CompleteLog(onUncertain, uncertain: true);
                    await stderr.WriteLineAsync(
                        $"Delivery to '{destination}' is uncertain. Check the printer before retrying. {result.Error}")
                        .ConfigureAwait(false);
                    return CliExitCode.DeliveryUncertain;
                }

                CompleteLog(onPrinted, uncertain: false);
            }
            else if (tcp)
            {
                await tcpSender!(host, port, job, cancellationToken).ConfigureAwait(false);
                CompleteLog(onPrinted, uncertain: false);
            }
            else if (windowsQueueSender is not null)
            {
                windowsQueueSender(printerTarget, job);
                CompleteLog(onPrinted, uncertain: false);
            }
            else if (OperatingSystem.IsWindows())
            {
                WindowsRawPrinter.Send(printerTarget, job);
                CompleteLog(onPrinted, uncertain: false);
            }
            else
            {
                intent?.Cancel();
                await stderr.WriteLineAsync("Windows print queues are supported on Windows only; use tcp:host[:port].")
                    .ConfigureAwait(false);
                return CliExitCode.PrinterError;
            }
        }
        catch (UncertainPrintException ex)
        {
            CompleteLog(onUncertain, uncertain: true);
            await stderr.WriteLineAsync($"Delivery to '{destination}' is uncertain. Check the printer before retrying. {ex.Message}")
                .ConfigureAwait(false);
            return CliExitCode.DeliveryUncertain;
        }
        catch (Exception ex)
        {
            intent?.Cancel();
            await stderr.WriteLineAsync($"Print failed for '{printerTarget}': {ex.Message}").ConfigureAwait(false);
            return CliExitCode.PrinterError;
        }

        await stdout.WriteLineAsync($"Sent {quantity} to {(tcp ? destination : $"'{destination}'")}.").ConfigureAwait(false);
        return CliExitCode.Ok;

        void Record(Action<string, string, int, byte[]>? callback)
        {
            try
            {
                callback?.Invoke(options.InputPath, destination, logCount, job);
            }
            catch (Exception ex)
            {
                // A local logging failure must not tell the caller to resend an accepted job.
                stderr.WriteLine($"Could not save print history: {ex.Message}");
            }
        }
    }

    public static bool TryParseTcpTarget(string target, out string host, out int port)
    {
        host = string.Empty;
        port = RawNetworkPrinter.DefaultPort;
        if (!target.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string rest = target[4..].Trim();
        if (string.IsNullOrEmpty(rest))
        {
            return false;
        }

        int colon = rest.LastIndexOf(':');
        if (colon > 0 && int.TryParse(rest[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedPort) &&
            parsedPort is >= 1 and <= 65535)
        {
            host = rest[..colon].Trim();
            port = parsedPort;
            return !string.IsNullOrEmpty(host);
        }

        host = rest;
        return true;
    }

    private static bool TryParseArgs(string[] args, string verb, out CliOptions? options, out string? error)
    {
        options = null;
        error = null;

        string? inputPath = null;
        string? printer = null;
        string? dataPath = null;
        string? outputPath = null;
        int? copies = null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--printer":
                case "-p":
                    if (i + 1 >= args.Length)
                    {
                        error = "Missing value for --printer.";
                        return false;
                    }

                    printer = args[++i];
                    break;
                case "--data":
                case "-d":
                    if (i + 1 >= args.Length)
                    {
                        error = "Missing value for --data.";
                        return false;
                    }

                    dataPath = args[++i];
                    break;
                case "--copies":
                case "-c":
                    if (i + 1 >= args.Length ||
                        !int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int c) ||
                        c < 1 || c > PrintJob.MaxSoftwareCopies)
                    {
                        error = $"--copies must be an integer between 1 and {PrintJob.MaxSoftwareCopies}.";
                        return false;
                    }

                    copies = c;
                    break;
                case "--output":
                case "-o":
                    if (i + 1 >= args.Length)
                    {
                        error = "Missing value for --output.";
                        return false;
                    }

                    outputPath = args[++i];
                    break;
                default:
                    if (arg.StartsWith('-'))
                    {
                        error = $"Unknown option '{arg}'.";
                        return false;
                    }

                    if (inputPath is not null)
                    {
                        error = $"Unexpected argument '{arg}'.";
                        return false;
                    }

                    inputPath = arg;
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(inputPath))
        {
            error = "Missing input file (<file.lfl|file.zpl>).";
            return false;
        }

        if (verb == "print" && string.IsNullOrWhiteSpace(printer))
        {
            error = "Missing required option --printer <tcp:host[:port]|queue name>.";
            return false;
        }

        options = new CliOptions(inputPath, printer, dataPath, outputPath, copies);
        return true;
    }

    private static void WriteUsage(TextWriter writer)
    {
        writer.WriteLine("Usage:");
        writer.WriteLine("  LabelForge.App print <file.lfl|file.zpl> --printer <tcp:host[:port]|queue> [--data values.csv] [--copies n]");
        writer.WriteLine("  LabelForge.App export <file.lfl|file.zpl> [--data values.csv] [--copies n] [--output out.zpl]");
        writer.WriteLine("  Choose an --output distinct from all inputs, or omit it to write ZPL to stdout.");
        writer.WriteLine();
        writer.WriteLine("Exit codes: 0 ok, 1 bad arguments, 2 bad input, 3 bad CSV/data, 4 not sent, 5 delivery uncertain.");
        writer.WriteLine("For code 5 check the printer before retrying. Some labels may have printed.");
    }

    private sealed record CliOptions(
        string InputPath,
        string? Printer,
        string? DataPath,
        string? OutputPath,
        int? Copies);
}
