using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LabelForge.Core.Io;
using LabelForge.Core.Zpl;

namespace LabelForge.Core.Printing;

/// <summary>One local history entry describing a ZPL job sent to a printer.</summary>
public sealed record PrintLogEntry(
    DateTimeOffset TimestampUtc,
    string Source,
    string DocumentPath,
    string Printer,
    int Copies,
    int ByteCount,
    string Sha256,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Zpl = null)
{
    public string ShortHash => Sha256.Length > 12 ? Sha256[..12] : Sha256;

    public string DocumentDisplay => string.IsNullOrWhiteSpace(DocumentPath) || DocumentPath == "unsaved"
        ? "unsaved"
        : Path.GetFileName(DocumentPath);

    public bool HasZpl => !string.IsNullOrEmpty(Zpl);
}

/// <summary>
/// Local-only, size-capped JSONL history of printed ZPL jobs stored under
/// <c>%LocalAppData%\LabelForge.UserData\print-log.jsonl</c>.
///
/// Records timestamp, source (Designer / Viewer / CLI / Reprint), document path (or
/// "unsaved"), printer target, copy count, byte count, and SHA-256 hash of the exact
/// bytes sent. Storing the ZPL body itself is opt-in and off by default.
/// </summary>
public sealed class PrintLogStore
{
    public const long DefaultMaxFileBytes = 512 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _filePath;
    private readonly long _maxFileBytes;
    private readonly Lock _gate = new();

    public static string DefaultFilePath => UserDataPaths.FilePath("print-log.jsonl");

    public PrintLogStore(string? filePath = null, long maxFileBytes = DefaultMaxFileBytes)
    {
        _filePath = filePath ?? DefaultFilePath;
        _maxFileBytes = Math.Max(maxFileBytes, 4096);
    }

    public string FilePath => _filePath;

    public string RotatedFilePath => Path.Combine(
        Path.GetDirectoryName(_filePath) ?? string.Empty,
        Path.GetFileNameWithoutExtension(_filePath) + ".1" + Path.GetExtension(_filePath));

    /// <summary>Computes the uppercase SHA-256 hex digest of the exact bytes sent for <paramref name="zpl"/>.</summary>
    public static string ComputeSha256(string zpl)
    {
        ArgumentNullException.ThrowIfNull(zpl);
        return Convert.ToHexString(SHA256.HashData(ZplTextFile.ToBytes(zpl)));
    }

    /// <summary>Computes the uppercase SHA-256 hex digest of raw bytes.</summary>
    public static string ComputeSha256(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    /// <summary>Extracts the first <c>^PQ</c> quantity parameter from <paramref name="zpl"/>, or 1 if absent.</summary>
    public static int ExtractCopiesFromZpl(string zpl)
    {
        if (string.IsNullOrEmpty(zpl))
        {
            return 1;
        }

        foreach (ZplCommand cmd in ZplCommandReader.Read(zpl))
        {
            if (cmd.Prefix == '^' && cmd.Code == "PQ")
            {
                string first = cmd.Arg(0);
                if (int.TryParse(first, NumberStyles.Integer, CultureInfo.InvariantCulture, out int q) && q > 0)
                {
                    return q;
                }
            }
        }

        return 1;
    }

    /// <summary>Appends one print-job entry, rotating when the active log exceeds its size cap.</summary>
    public PrintLogEntry Record(
        string source,
        string? documentPath,
        string printer,
        int copies,
        string zpl,
        bool keepZpl = false,
        DateTimeOffset? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(zpl);

        byte[] bytes = ZplTextFile.ToBytes(zpl);
        var entry = new PrintLogEntry(
            nowUtc ?? DateTimeOffset.UtcNow,
            string.IsNullOrWhiteSpace(source) ? "App" : source.Trim(),
            string.IsNullOrWhiteSpace(documentPath) ? "unsaved" : documentPath,
            string.IsNullOrWhiteSpace(printer) ? "unknown" : printer.Trim(),
            Math.Max(copies, 1),
            bytes.Length,
            ComputeSha256(bytes),
            keepZpl ? zpl : null);

        string line = JsonSerializer.Serialize(entry, JsonOptions) + "\n";

        lock (_gate)
        {
            try
            {
                string? dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                if (File.Exists(_filePath))
                {
                    long currentSize = new FileInfo(_filePath).Length;
                    if (currentSize + Encoding.UTF8.GetByteCount(line) > _maxFileBytes)
                    {
                        string rotated = RotatedFilePath;
                        if (File.Exists(rotated))
                        {
                            File.Delete(rotated);
                        }

                        File.Move(_filePath, rotated);
                    }
                }

                File.AppendAllText(_filePath, line, Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Logging must never break printing.
            }
        }

        return entry;
    }

    /// <summary>Reads recorded entries (active log plus rotated backup), newest first.</summary>
    public IReadOnlyList<PrintLogEntry> ReadEntries()
    {
        var entries = new List<PrintLogEntry>();
        lock (_gate)
        {
            ReadFile(RotatedFilePath, entries);
            ReadFile(_filePath, entries);
        }

        entries.Reverse();
        return entries;
    }

    private static void ReadFile(string path, List<PrintLogEntry> target)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            foreach (string line in File.ReadLines(path, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                try
                {
                    if (JsonSerializer.Deserialize<PrintLogEntry>(line, JsonOptions) is { } entry)
                    {
                        target.Add(entry);
                    }
                }
                catch (JsonException)
                {
                    // Skip malformed line without losing the rest of the log.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Degrade cleanly if file is temporarily inaccessible.
        }
    }
}
