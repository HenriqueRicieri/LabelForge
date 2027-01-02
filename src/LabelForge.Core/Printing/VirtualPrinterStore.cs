using System.Text.Json;
using LabelForge.Core.Io;

namespace LabelForge.Core.Printing;

/// <summary>How reception of a captured job ended.</summary>
public enum CaptureEnding
{
    /// <summary>The sender closed the connection and every byte was kept.</summary>
    Complete = 0,

    /// <summary>The job was larger than the capture limit, so its end is missing.</summary>
    Truncated = 1,

    /// <summary>The connection dropped or listening stopped before the sender finished.</summary>
    Interrupted = 2,
}

/// <summary>One raw job captured by <see cref="VirtualZebraPrinter"/>.</summary>
public sealed record CapturedPrintJob(
    string Id,
    DateTimeOffset ReceivedAtUtc,
    string RemoteAddress,
    int ByteCount,
    byte[] RawBytes,
    CaptureEnding Ending = CaptureEnding.Complete)
{
    /// <summary>Decodes the captured raw bytes with the exact same reader used for file open
    /// so encoding issues surface instead of being hidden.</summary>
    public ZplTextRead Decode() => ZplTextFile.Read(RawBytes);
}

/// <summary>
/// Local, size-capped persistence for jobs captured by <see cref="VirtualZebraPrinter"/>.
/// Stored under <see cref="UserDataPaths"/>; captured customer data never leaves the machine.
/// </summary>
public sealed class VirtualPrinterStore
{
    public const int DefaultMaxCaptures = 50;
    public const long DefaultMaxTotalBytes = 20L * 1024 * 1024;
    private const string IndexFileName = "index.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private sealed record CaptureIndexEntry(
        string Id,
        DateTimeOffset ReceivedAtUtc,
        string RemoteAddress,
        int ByteCount,
        CaptureEnding Ending = CaptureEnding.Complete);

    private readonly int _maxCaptures;
    private readonly long _maxTotalBytes;

    public static string DefaultDirectoryPath => UserDataPaths.FilePath("virtual-printer-captures");

    public VirtualPrinterStore(
        string? directoryPath = null,
        int maxCaptures = DefaultMaxCaptures,
        long maxTotalBytes = DefaultMaxTotalBytes)
    {
        DirectoryPath = string.IsNullOrWhiteSpace(directoryPath) ? DefaultDirectoryPath : directoryPath;
        _maxCaptures = Math.Max(maxCaptures, 1);
        _maxTotalBytes = Math.Max(maxTotalBytes, 1024);
    }

    public string DirectoryPath { get; }

    private string IndexPath => Path.Combine(DirectoryPath, IndexFileName);

    public IReadOnlyList<CapturedPrintJob> LoadAll()
    {
        try
        {
            return LocalStoreFile.WithLock(IndexPath, () =>
            {
                var jobs = new List<CapturedPrintJob>();
                foreach (CaptureIndexEntry entry in ReadIndex())
                {
                    try
                    {
                        string path = PayloadPath(entry.Id);
                        if (new FileInfo(path).Length != entry.ByteCount) continue;
                        byte[] raw = File.ReadAllBytes(path);
                        if (raw.Length == entry.ByteCount)
                            jobs.Add(new(entry.Id, entry.ReceivedAtUtc, entry.RemoteAddress, raw.Length, raw, entry.Ending));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Other jobs can still be inspected.
                    }
                }
                return jobs;
            });
        }
        catch (Exception ex) when (LocalStoreFile.IsReadError(ex))
        {
            return [];
        }
    }

    public void Save(CapturedPrintJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        LocalStoreFile.WithLock(IndexPath, () =>
        {
            List<CaptureIndexEntry> index = ReadIndex();
            string path = PayloadPath(job.Id);
            Directory.CreateDirectory(DirectoryPath);

            // Captures have immutable ids. Never replace another payload while its
            // previous index entry is still live.
            if (File.Exists(path))
            {
                if (!index.Any(e => e.Id == job.Id) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(job.RawBytes))
                    throw new IOException("A different capture already has this name.");
                return;
            }

            index.RemoveAll(e => string.Equals(e.Id, job.Id, StringComparison.OrdinalIgnoreCase));
            index.Insert(0, new(job.Id, job.ReceivedAtUtc, job.RemoteAddress, job.RawBytes.Length, job.Ending));
            long totalBytes = index.Sum(e => (long)e.ByteCount);
            var expired = new List<CaptureIndexEntry>();
            while (index.Count > 1 && (index.Count > _maxCaptures || totalBytes > _maxTotalBytes))
            {
                expired.Add(index[^1]);
                totalBytes -= index[^1].ByteCount;
                index.RemoveAt(index.Count - 1);
            }

            AtomicFile.WriteAllBytes(path, job.RawBytes);
            try
            {
                AtomicFile.WriteAllText(IndexPath, JsonSerializer.Serialize(index, JsonOptions));
            }
            catch
            {
                File.Delete(path);
                throw;
            }

            // Only evict after the replacement index has committed.
            foreach (CaptureIndexEntry entry in expired) File.Delete(PayloadPath(entry.Id));
        });
    }

    public void Clear()
    {
        LocalStoreFile.WithLock(IndexPath, () =>
        {
            if (!Directory.Exists(DirectoryPath)) return;
            List<CaptureIndexEntry> index = ReadIndex();
            foreach (CaptureIndexEntry entry in index) File.Delete(PayloadPath(entry.Id));
            File.Delete(IndexPath);
        });
    }

    private List<CaptureIndexEntry> ReadIndex()
    {
        List<CaptureIndexEntry> entries = LocalStoreFile.ReadList<CaptureIndexEntry>(IndexPath, JsonOptions);
        foreach (CaptureIndexEntry entry in entries)
        {
            _ = PayloadPath(entry.Id);
            if (entry.ByteCount < 0) throw new InvalidDataException("Invalid capture size.");
        }
        return entries;
    }

    private string PayloadPath(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
            throw new InvalidDataException("Invalid capture id.");
        return Path.Combine(DirectoryPath, $"{id}.zpl");
    }
}
