using System.Text.Json;
using LabelForge.Core.Io;

namespace LabelForge.Core.Printing;

/// <summary>One raw job captured by <see cref="VirtualZebraPrinter"/>.</summary>
public sealed record CapturedPrintJob(
    string Id,
    DateTimeOffset ReceivedAtUtc,
    string RemoteAddress,
    int ByteCount,
    byte[] RawBytes)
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
        int ByteCount);

    private readonly object _sync = new();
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

    public IReadOnlyList<CapturedPrintJob> LoadAll()
    {
        lock (_sync)
        {
            List<CaptureIndexEntry> index = ReadIndexLocked();
            var jobs = new List<CapturedPrintJob>(index.Count);
            foreach (CaptureIndexEntry entry in index)
            {
                string payloadPath = PayloadPath(entry.Id);
                if (!File.Exists(payloadPath))
                {
                    continue;
                }

                try
                {
                    byte[] raw = File.ReadAllBytes(payloadPath);
                    jobs.Add(new CapturedPrintJob(
                        entry.Id,
                        entry.ReceivedAtUtc,
                        entry.RemoteAddress,
                        raw.Length,
                        raw));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip unreadable capture without failing the whole list.
                }
            }

            return jobs;
        }
    }

    public void Save(CapturedPrintJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        lock (_sync)
        {
            Directory.CreateDirectory(DirectoryPath);
            File.WriteAllBytes(PayloadPath(job.Id), job.RawBytes);

            List<CaptureIndexEntry> index = ReadIndexLocked();
            index.RemoveAll(e => string.Equals(e.Id, job.Id, StringComparison.OrdinalIgnoreCase));
            index.Insert(0, new CaptureIndexEntry(job.Id, job.ReceivedAtUtc, job.RemoteAddress, job.RawBytes.Length));

            EnforceCapLocked(index);
            WriteIndexLocked(index);
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            if (!Directory.Exists(DirectoryPath))
            {
                return;
            }

            foreach (string file in Directory.GetFiles(DirectoryPath))
            {
                try
                {
                    File.Delete(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private void EnforceCapLocked(List<CaptureIndexEntry> index)
    {
        long totalBytes = index.Sum(e => (long)e.ByteCount);
        while (index.Count > 1 && (index.Count > _maxCaptures || totalBytes > _maxTotalBytes))
        {
            CaptureIndexEntry oldest = index[^1];
            index.RemoveAt(index.Count - 1);
            totalBytes -= oldest.ByteCount;
            try
            {
                string path = PayloadPath(oldest.Id);
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private List<CaptureIndexEntry> ReadIndexLocked()
    {
        string path = Path.Combine(DirectoryPath, IndexFileName);
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<CaptureIndexEntry>>(File.ReadAllText(path), JsonOptions) ?? [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    private void WriteIndexLocked(List<CaptureIndexEntry> index)
    {
        string path = Path.Combine(DirectoryPath, IndexFileName);
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(index, JsonOptions));
    }

    private string PayloadPath(string id) => Path.Combine(DirectoryPath, $"{id}.zpl");
}
