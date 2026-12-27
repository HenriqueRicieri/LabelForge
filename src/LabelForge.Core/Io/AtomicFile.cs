using System.Text;

namespace LabelForge.Core.Io;

/// <summary>
/// Writes a file so that, whatever happens during the write, the path holds either the
/// previous contents or the new ones, never a truncated mix.
///
/// File.WriteAllText opens the target truncated and then writes, so a full disk, a
/// dropped network share or a crash part way leaves an empty or half-written file where
/// the last good version was. Here the text goes to a temporary file beside the target
/// (same directory, so the same volume) and only a complete file replaces it.
/// </summary>
public static class AtomicFile
{
    /// <summary>Writes UTF-8 without a byte order mark, as File.WriteAllText does.</summary>
    public static void WriteAllText(string path, string contents)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(contents);

        string temporary = TemporaryFor(path);
        try
        {
            EnsureDirectory(temporary);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var writer = new StreamWriter(
                    stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 1024, leaveOpen: true))
                {
                    writer.Write(contents);
                    writer.Flush();
                }

                stream.Flush(flushToDisk: true);
            }

            Commit(temporary, path);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <summary>Atomically writes raw bytes via a sibling temporary file.</summary>
    public static void WriteAllBytes(string path, byte[] bytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(bytes);

        string temporary = TemporaryFor(path);
        try
        {
            EnsureDirectory(temporary);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            Commit(temporary, path);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <summary>Preserves the exact bytes of a captured job or encoded ZPL. A guard
    /// can reject the staged write just before replacement by throwing an exception.</summary>
    public static Task WriteAllBytesAsync(
        string path, byte[] bytes, CancellationToken cancellationToken = default, Action? beforeCommit = null)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return WriteAsync(path, (stream, ct) => stream.WriteAsync(bytes, ct).AsTask(),
            cancellationToken, beforeCommit);
    }

    /// <inheritdoc cref="WriteAllText"/>
    public static Task WriteAllTextAsync(
        string path, string contents, CancellationToken cancellationToken = default, Action? beforeCommit = null)
    {
        ArgumentNullException.ThrowIfNull(contents);
        return WriteAsync(path, async (stream, ct) =>
            {
                await using var writer = new StreamWriter(
                    stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 1024, leaveOpen: true);
                await writer.WriteAsync(contents.AsMemory(), ct).ConfigureAwait(false);
                await writer.FlushAsync(ct).ConfigureAwait(false);
            },
            cancellationToken, beforeCommit);
    }

    private static async Task WriteAsync(
        string path, Func<FileStream, CancellationToken, Task> write, CancellationToken cancellationToken,
        Action? beforeCommit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string temporary = TemporaryFor(path);
        try
        {
            EnsureDirectory(temporary);
            await using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            {
                await write(stream, cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            if (beforeCommit is null) Finish();
            else LocalStoreFile.WithLock(path, Finish);

            void Finish()
            {
                // Two editor windows must not both pass the same disk check and
                // then commit different versions over each other.
                beforeCommit?.Invoke();
                cancellationToken.ThrowIfCancellationRequested();
                Commit(temporary, path);
            }
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private static string TemporaryFor(string path)
    {
        string full = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(full) ?? ".";
        return Path.Combine(directory, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");
    }

    private static void EnsureDirectory(string path)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    private static void Commit(string temporary, string path)
    {
        if (File.Exists(path))
        {
            // Replace keeps the target's attributes and permissions, which a plain move
            // would lose.
            try
            {
                File.Replace(temporary, path, destinationBackupFileName: null);
                return;
            }
            catch (FileNotFoundException)
            {
                // The target disappeared between the check and the replace.
            }
            catch (IOException) when (!File.Exists(path))
            {
                // Same race reported as a generic I/O error.
            }
        }

        File.Move(temporary, path, overwrite: true);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A temporary file left behind is clutter, not a loss.
        }
    }
}
