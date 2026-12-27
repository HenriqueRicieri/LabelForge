using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LabelForge.Core.Io;

/// <summary>Coordinates short synchronous read/change/write operations across app and CLI instances.</summary>
public static class LocalStoreFile
{
    public static void WithLock(string path, Action action) =>
        WithLock(path, () => { action(); return true; });

    // Named mutexes release on process exit and leave no lock file in a data or capture folder.
    public static T WithLock<T>(string path, Func<T> action)
    {
        string full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows()) full = full.ToUpperInvariant();
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)));
        using var mutex = new Mutex(false, "LabelForge.Store." + id);
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(2)))
                throw new IOException($"Another process is updating {Path.GetFileName(path)}.");
        }
        catch (AbandonedMutexException)
        {
            // The previous owner exited. We now hold the mutex and must reread the file.
        }

        try { return action(); }
        finally { mutex.ReleaseMutex(); }
    }

    /// <summary>Missing is the only case where starting a fresh store is safe.</summary>
    public static string? ReadText(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    public static bool IsReadError(Exception error) =>
        error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException
            or ArgumentException or System.Security.SecurityException;

    public static List<T> ReadList<T>(string path, JsonSerializerOptions? options = null)
    {
        if (ReadText(path) is not { } text) return [];
        List<T>? entries = JsonSerializer.Deserialize<List<T>>(text, options);
        if (entries is null || entries.Any(item => item is null))
            throw new InvalidDataException($"Invalid entries in {Path.GetFileName(path)}.");
        return entries;
    }

    /// <summary>Return the in-session change even on a write failure. Never persist a
    /// fallback list when the previous data could not be read.</summary>
    public static (List<T> Entries, string? Error) ChangeList<T>(
        string path, Action<List<T>> change, JsonSerializerOptions? options = null)
    {
        List<T>? entries = null;
        try
        {
            WithLock(path, () =>
            {
                entries = ReadList<T>(path, options);
                change(entries);
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                AtomicFile.WriteAllText(path, JsonSerializer.Serialize(entries, options));
            });
            return (entries!, null);
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            if (entries is null)
            {
                entries = [];
                change(entries);
            }
            return (entries, ex.Message);
        }
    }
}
