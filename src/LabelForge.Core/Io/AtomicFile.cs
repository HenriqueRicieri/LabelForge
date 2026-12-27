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
            File.WriteAllText(temporary, contents);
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
            File.WriteAllBytes(temporary, bytes);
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
        return WriteAsync(path, temporary => File.WriteAllBytesAsync(temporary, bytes, cancellationToken),
            cancellationToken, beforeCommit);
    }

    /// <inheritdoc cref="WriteAllText"/>
    public static Task WriteAllTextAsync(
        string path, string contents, CancellationToken cancellationToken = default, Action? beforeCommit = null)
    {
        ArgumentNullException.ThrowIfNull(contents);
        return WriteAsync(path, temporary => File.WriteAllTextAsync(temporary, contents, cancellationToken),
            cancellationToken, beforeCommit);
    }

    private static async Task WriteAsync(
        string path, Func<string, Task> write, CancellationToken cancellationToken, Action? beforeCommit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string temporary = TemporaryFor(path);
        try
        {
            await write(temporary).ConfigureAwait(false);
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

    private static void Commit(string temporary, string path)
    {
        if (File.Exists(path))
        {
            // Replace keeps the target's attributes and permissions, which a plain move
            // would lose.
            File.Replace(temporary, path, destinationBackupFileName: null);
        }
        else
        {
            File.Move(temporary, path);
        }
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
