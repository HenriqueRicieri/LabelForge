using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LabelForge.Core.Io;

namespace LabelForge.Core.Printing;

/// <summary>One local history entry describing a ZPL job sent to a printer.</summary>
/// <param name="Copies">The labels the job prints, or 0 when it states no usable total.</param>
/// <param name="Zpl">The job text as versions up to 0.10 kept it, inside the log. Newer jobs
/// are kept beside it: see <see cref="PrintLogStore.ReadJob"/>.</param>
/// <param name="Uncertain">The connection failed while sending, so some or all of the job
/// may have printed.</param>
public sealed record PrintLogEntry(
    DateTimeOffset TimestampUtc,
    string Source,
    string DocumentPath,
    string Printer,
    int Copies,
    int ByteCount,
    string Sha256,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Zpl = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    bool Uncertain = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? IntentId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? JobStoreReason = null)
{
    [JsonIgnore]
    public string ShortHash => Sha256.Length > 12 ? Sha256[..12] : Sha256;

    [JsonIgnore]
    public string? WriteError { get; init; }

    [JsonIgnore]
    public string DocumentDisplay => string.IsNullOrWhiteSpace(DocumentPath) || DocumentPath == "unsaved"
        ? "unsaved"
        : Path.GetFileName(DocumentPath);

    [JsonIgnore]
    public string CopiesDisplay => Copies > 0 ? $"x{Copies}" : "x?";

    [JsonIgnore]
    public DateTime LocalTime => TimestampUtc.LocalDateTime;
}

/// <summary>
/// Local-only, size-capped JSONL history of printed ZPL jobs stored under
/// <c>%LocalAppData%\LabelForge.UserData\print-log.jsonl</c>.
///
/// Records timestamp, source (Designer / Viewer / CLI / Reprint), document path (or
/// "unsaved"), printer target, label count, byte count, and SHA-256 hash of the exact
/// bytes sent.
///
/// The bytes themselves are kept in a folder beside the log, compressed and named by that
/// hash, so a job can be sent again exactly as it was and repeating one costs no space. The
/// folder has a size of its own: past it the oldest jobs go, and their entries stay.
/// </summary>
public sealed class PrintLogStore
{
    public const long DefaultMaxFileBytes = 512 * 1024;
    public const string JobStoreStored = "Stored";
    public const string JobStoreTooLarge = "TooLarge";

    /// <summary>What the kept jobs may occupy on disk, together.</summary>
    public const long DefaultMaxKeptBytes = 20 * 1024 * 1024;

    /// <summary>The largest single job worth keeping. A run numbered by this machine has one
    /// block per label and can reach hundreds of megabytes.</summary>
    private const int MaxJobBytes = 16 * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _filePath;
    private readonly long _maxFileBytes;
    private readonly long _maxKeptBytes;

    public static string DefaultFilePath => UserDataPaths.FilePath("print-log.jsonl");

    public PrintLogStore(string? filePath = null, long maxFileBytes = DefaultMaxFileBytes,
        long maxKeptBytes = DefaultMaxKeptBytes)
    {
        _filePath = filePath ?? DefaultFilePath;
        _maxFileBytes = Math.Max(maxFileBytes, 4096);
        _maxKeptBytes = maxKeptBytes;
    }

    public string FilePath => _filePath;

    public string RotatedFilePath => Path.Combine(
        Path.GetDirectoryName(_filePath) ?? string.Empty,
        Path.GetFileNameWithoutExtension(_filePath) + ".1" + Path.GetExtension(_filePath));

    /// <summary>The folder holding the bytes of the jobs that were kept.</summary>
    public string JobsDirectory => Path.Combine(
        Path.GetDirectoryName(_filePath) ?? string.Empty,
        Path.GetFileNameWithoutExtension(_filePath) + "-jobs");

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

    /// <summary>Appends one print-job entry, rotating when the active log exceeds its size cap.</summary>
    public PrintLogEntry Record(
        string source,
        string? documentPath,
        string printer,
        int copies,
        string zpl,
        bool keepZpl = false,
        DateTimeOffset? nowUtc = null) =>
        Record(source, documentPath, printer, copies, ZplTextFile.ToBytes(zpl), keepZpl, nowUtc);

    /// <inheritdoc cref="Record(string, string?, string, int, string, bool, DateTimeOffset?)"/>
    /// <param name="job">The bytes that were sent.</param>
    public PrintLogEntry Record(
        string source,
        string? documentPath,
        string printer,
        int copies,
        byte[] job,
        bool keepZpl = false,
        DateTimeOffset? nowUtc = null,
        bool uncertain = false)
    {
        ArgumentNullException.ThrowIfNull(job);
        PrintLogEntry entry = CreateEntry(
            source, documentPath, printer, copies, job, keepZpl, uncertain, nowUtc, intentId: null);
        return Append(entry, job, keepZpl);
    }

    /// <summary>Records an intent before sending so a crash still leaves evidence that the
    /// job may have reached the printer. <see cref="PrintIntent.Complete"/> resolves it and
    /// <see cref="PrintIntent.Cancel"/> removes it when nothing was sent.</summary>
    public PrintIntent BeginIntent(
        string source,
        string? documentPath,
        string printer,
        int copies,
        byte[] job,
        bool keepZpl = false,
        DateTimeOffset? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        string intentId = Guid.NewGuid().ToString("N");
        PrintLogEntry entry = CreateEntry(
            source, documentPath, printer, copies, job, keepZpl, uncertain: true, nowUtc, intentId);
        entry = Append(entry, job, keepZpl: false);
        return new PrintIntent(this, entry, job, keepZpl);
    }

    private static PrintLogEntry CreateEntry(
        string source,
        string? documentPath,
        string printer,
        int copies,
        byte[] job,
        bool keepZpl,
        bool uncertain,
        DateTimeOffset? nowUtc,
        string? intentId) =>
        new(
            nowUtc ?? DateTimeOffset.UtcNow,
            string.IsNullOrWhiteSpace(source) ? "App" : source.Trim(),
            string.IsNullOrWhiteSpace(documentPath) ? "unsaved" : documentPath,
            string.IsNullOrWhiteSpace(printer) ? "unknown" : printer.Trim(),
            Math.Max(copies, 0),
            job.Length,
            ComputeSha256(job),
            Uncertain: uncertain,
            IntentId: intentId,
            JobStoreReason: !keepZpl ? null : job.Length > MaxJobBytes ? JobStoreTooLarge : JobStoreStored);

    private PrintLogEntry Append(PrintLogEntry entry, byte[] job, bool keepZpl)
    {
        string line = JsonSerializer.Serialize(entry, JsonOptions) + "\n";

        try
        {
            LocalStoreFile.WithLock(_filePath, () =>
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
                        File.Move(_filePath, RotatedFilePath, overwrite: true);
                    }
                }

                File.AppendAllText(_filePath, line, Encoding.UTF8);
                if (keepZpl) KeepJob(entry.Sha256, job);
            });
        }
        catch (Exception ex) when (LocalStoreFile.IsReadError(ex))
        {
            return entry with { WriteError = ex.Message };
        }

        return entry;
    }

    internal void ResolveIntent(PrintLogEntry pending, bool uncertain, byte[] job, bool keepZpl)
    {
        if (pending.IntentId is not { Length: > 0 } id) return;
        PrintLogEntry updated = pending with { Uncertain = uncertain, IntentId = null, WriteError = null };
        try
        {
            LocalStoreFile.WithLock(_filePath, () =>
            {
                if (!RewriteLine(id, JsonSerializer.Serialize(updated, JsonOptions))) return;
                if (keepZpl) KeepJob(updated.Sha256, job);
            });
        }
        catch (Exception ex) when (LocalStoreFile.IsReadError(ex))
        {
        }
    }

    internal void CancelIntent(PrintLogEntry pending)
    {
        if (pending.IntentId is not { Length: > 0 } id) return;
        try
        {
            LocalStoreFile.WithLock(_filePath, () => RewriteLine(id, replacement: null));
        }
        catch (Exception ex) when (LocalStoreFile.IsReadError(ex))
        {
        }
    }

    private bool RewriteLine(string intentId, string? replacement)
    {
        foreach (string path in new[] { _filePath, RotatedFilePath })
        {
            if (!File.Exists(path)) continue;
            string[] lines = File.ReadAllLines(path, Encoding.UTF8);
            for (int i = 0; i < lines.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i])) continue;
                try
                {
                    PrintLogEntry? entry = JsonSerializer.Deserialize<PrintLogEntry>(lines[i], JsonOptions);
                    if (!string.Equals(entry?.IntentId, intentId, StringComparison.Ordinal)) continue;
                }
                catch (JsonException)
                {
                    continue;
                }

                if (replacement is null)
                {
                    IEnumerable<string> remaining = lines.Where((_, index) => index != i);
                    string text = string.Join("\n", remaining);
                    AtomicFile.WriteAllText(path, text.Length == 0 ? string.Empty : text + "\n");
                }
                else
                {
                    lines[i] = replacement;
                    AtomicFile.WriteAllText(path, string.Join("\n", lines) + "\n");
                }

                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the bytes of <paramref name="entry"/> were kept and are still there.</summary>
    public bool HasJob(PrintLogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return ReadJob(entry) is not null;
    }

    /// <summary>The bytes that were sent for <paramref name="entry"/>, or null when they are
    /// not available. Bytes that no longer match the digest count as not available.</summary>
    public byte[]? ReadJob(PrintLogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        try
        {
            byte[] job;
            if (string.IsNullOrEmpty(entry.Zpl))
            {
                using FileStream file = File.OpenRead(JobPath(entry.Sha256));
                using var unzip = new GZipStream(file, CompressionMode.Decompress);
                using var bytes = new MemoryStream();
                unzip.CopyTo(bytes);
                job = bytes.ToArray();
            }
            else
            {
                job = ZplTextFile.ToBytes(entry.Zpl);
            }

            return string.Equals(ComputeSha256(job), entry.Sha256, StringComparison.OrdinalIgnoreCase) ? job : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>What the kept jobs occupy on disk.</summary>
    public long KeptBytes()
    {
        try
        {
            return KeptFiles().Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>Removes job files no log entry references and reports entries whose
    /// stored job file has disappeared.</summary>
    public PrintLogSweep Sweep()
    {
        try
        {
            return LocalStoreFile.WithLock(_filePath, () =>
            {
                // Deleting is only safe when every line was read: a locked or damaged log
                // would otherwise make its jobs look like orphans.
                var entries = new List<PrintLogEntry>();
                foreach (string log in new[] { RotatedFilePath, _filePath })
                {
                    if (!File.Exists(log)) continue;
                    foreach (string line in File.ReadLines(log, Encoding.UTF8))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        if (JsonSerializer.Deserialize<PrintLogEntry>(line, JsonOptions) is { } read) entries.Add(read);
                    }
                }

                var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (PrintLogEntry entry in entries)
                {
                    string file = Path.GetFileName(JobPath(entry.Sha256));
                    if (!string.IsNullOrEmpty(entry.Sha256))
                    {
                        referenced.Add(file);
                    }

                    if (string.IsNullOrEmpty(entry.Zpl) &&
                        entry.JobStoreReason == JobStoreStored &&
                        !File.Exists(JobPath(entry.Sha256)))
                    {
                        missing.Add(entry.Sha256);
                    }
                }

                int removed = 0;
                if (Directory.Exists(JobsDirectory))
                {
                    foreach (string path in Directory.GetFiles(JobsDirectory, "*.zpl.gz"))
                    {
                        if (referenced.Contains(Path.GetFileName(path))) continue;
                        try
                        {
                            File.Delete(path);
                            removed++;
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                        }
                    }
                }

                return new PrintLogSweep(removed, missing.OrderBy(hash => hash, StringComparer.Ordinal).ToArray());
            });
        }
        catch (Exception ex) when (ex is JsonException || LocalStoreFile.IsReadError(ex))
        {
            return new PrintLogSweep(0, []);
        }
    }

    /// <summary>The digest comes from a file anybody can edit, so only its hex digits ever
    /// reach a path.</summary>
    private string JobPath(string? sha256) => Path.Combine(
        JobsDirectory, string.Concat((sha256 ?? string.Empty).Where(char.IsAsciiHexDigit)) + ".zpl.gz");

    private FileInfo[] KeptFiles() => Directory.Exists(JobsDirectory)
        ? new DirectoryInfo(JobsDirectory).GetFiles("*.zpl.gz")
        : [];

    private void KeepJob(string sha256, byte[] job)
    {
        if (job.Length > MaxJobBytes)
        {
            return;
        }

        try
        {
            using var zipped = new MemoryStream();
            using (var zip = new GZipStream(zipped, CompressionLevel.Optimal, leaveOpen: true))
            {
                zip.Write(job);
            }

            Directory.CreateDirectory(JobsDirectory);
            string currentPath = JobPath(sha256);
            AtomicFile.WriteAllBytes(currentPath, zipped.ToArray());
            File.SetLastWriteTimeUtc(currentPath, DateTime.UtcNow);

            FileInfo[] kept = KeptFiles();
            long total = kept.Sum(f => f.Length);
            foreach (FileInfo oldest in kept.OrderBy(f => f.LastWriteTimeUtc))
            {
                if (total <= _maxKeptBytes)
                {
                    break;
                }

                if (string.Equals(oldest.FullName, currentPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                total -= oldest.Length;
                oldest.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Logging must never break printing.
        }
    }

    /// <summary>Reads recorded entries (active log plus rotated backup), newest first.</summary>
    public IReadOnlyList<PrintLogEntry> ReadEntries()
    {
        var entries = new List<PrintLogEntry>();
        try
        {
            LocalStoreFile.WithLock(_filePath, () =>
            {
                ReadFile(RotatedFilePath, entries);
                ReadFile(_filePath, entries);
            });
        }
        catch (Exception ex) when (LocalStoreFile.IsReadError(ex))
        {
            return [];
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

public sealed record PrintLogSweep(int OrphansRemoved, IReadOnlyList<string> MissingJobs);

/// <summary>A print job recorded before its bytes go out, resolved once the transport says
/// what happened. An unresolved intent stays in the log as uncertain.</summary>
public sealed class PrintIntent
{
    private readonly PrintLogStore _store;
    private readonly byte[] _job;
    private readonly bool _keepZpl;
    private bool _done;

    internal PrintIntent(PrintLogStore store, PrintLogEntry entry, byte[] job, bool keepZpl)
    {
        _store = store;
        Entry = entry;
        _job = job;
        _keepZpl = keepZpl;
    }

    public PrintLogEntry Entry { get; }

    public void Complete(bool uncertain)
    {
        if (_done) return;
        _done = true;
        _store.ResolveIntent(Entry, uncertain, _job, _keepZpl);
    }

    public void Cancel()
    {
        if (_done) return;
        _done = true;
        _store.CancelIntent(Entry);
    }
}
