using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LabelForge.Core.Io;

/// <param name="SnapshotPath">The file the snapshot lives in, so it can be discarded
/// once the user has decided what to do with it.</param>
/// <param name="Lfl">The document, in exactly the format a .lfl holds.</param>
/// <param name="OriginalPath">Where the document came from, or null when it had never
/// been saved. That is the case worth recovering most, since there is nothing else.</param>
/// <param name="SavedAtUtc">When the snapshot was taken, so the offer can say how much
/// work is in it rather than asking blind.</param>
/// <param name="ProtectedInputs">Local files that a restored copy must not replace.</param>
/// <param name="Latin1">The text came from a Latin-1 ZPL file, whose encoding saving keeps.</param>
/// <param name="BaselineHash">The original file as it was when the work started, so a
/// restored copy can tell whether someone else has changed it since.</param>
public sealed record RecoverySnapshot(
    string SnapshotPath,
    string Lfl,
    string? OriginalPath,
    DateTime SavedAtUtc,
    IReadOnlyList<string>? ProtectedInputs = null,
    string? SavedFileHash = null,
    bool Latin1 = false,
    string? BaselineHash = null);

/// <summary>
/// Periodic snapshots of the open document, so a crash costs the last few seconds rather
/// than the afternoon.
///
/// The whole design rests on one idea: the snapshot file's *existence* is the crash
/// signal. A session that ends properly deletes its own file, so anything left behind
/// belongs to a session that did not. That is why <see cref="Clear"/> matters as much as
/// <see cref="Save"/>, and why saving the document to a real file clears it too: the work
/// is safe elsewhere and a stale offer on next start would be a false alarm.
///
/// Each session owns its own snapshot and holds a lock beside it for as long as it runs.
/// Without that, a second window would find the first one's live snapshot and offer to
/// recover a document nobody lost. A lock that can be taken means its owner is gone.
///
/// Nothing here is allowed to break the app. Writing reports its failure rather than
/// throwing, because a snapshot that cannot be written is a smaller problem than an
/// editor that falls over while someone is working; reading degrades to no offer at all,
/// since a corrupt snapshot is indistinguishable from no snapshot as far as the user's
/// next action goes.
/// </summary>
public sealed class RecoveryStore : IDisposable
{
    internal const string SnapshotExtension = ".recovery.json";
    private const string LockExtension = ".lock";

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private sealed record Envelope(
        string? OriginalPath,
        string Lfl,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        IReadOnlyList<string>? ProtectedInputs = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        string? SavedFileHash = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        bool Latin1 = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        string? BaselineHash = null);

    private readonly string _directory;
    private readonly string _id;
    private readonly string _snapshotPath;
    private readonly string _lockPath;
    private FileStream? _lock;
    private FileStream? _offerLock;
    private RecoverySnapshot? _offered;
    private bool _disposed;

    public static string DefaultDirectory => UserDataPaths.FilePath("recovery");

    /// <param name="directory">Override for tests; defaults to the per-user location.</param>
    /// <param name="sessionId">Names this session's files. Defaults to a fresh identity,
    /// which is what makes two windows independent.</param>
    public RecoveryStore(string? directory = null, string? sessionId = null)
    {
        _directory = directory ?? DefaultDirectory;
        _id = string.IsNullOrWhiteSpace(sessionId) ? Guid.NewGuid().ToString("N") : sessionId;
        _snapshotPath = Path.Combine(_directory, _id + SnapshotExtension);
        _lockPath = Path.Combine(_directory, _id + LockExtension);
    }

    /// <summary>The same session's store for raw ZPL. It has a folder of its own because a
    /// scan offers whatever it finds, and the Designer cannot open ZPL as a label.</summary>
    public RecoveryStore ForViewer() => new(Path.Combine(_directory, "viewer"), _id);

    public string SnapshotPath => _snapshotPath;

    public string? LastReadError { get; private set; }

    /// <summary>
    /// Writes the current document over this session's snapshot.
    /// </summary>
    /// <returns>Why it could not be written, or null. The caller keeps working either
    /// way; all that is lost is the safety net, and saying so once is better than saying
    /// nothing or saying it every thirty seconds.</returns>
    public string? Save(string lfl, string? originalPath, IReadOnlyList<string>? protectedInputs = null,
        string? savedFileHash = null, bool latin1 = false, string? baselineHash = null)
    {
        ArgumentNullException.ThrowIfNull(lfl);
        ObjectDisposedException.ThrowIf(_disposed, this);

        try
        {
            Directory.CreateDirectory(_directory);
            TakeLock();
            // Atomic: a crash during this write is exactly when the previous snapshot is
            // needed, and an overwrite in place would have truncated it.
            AtomicFile.WriteAllText(
                _snapshotPath,
                JsonSerializer.Serialize(new Envelope(originalPath, lfl,
                    protectedInputs is { Count: > 0 } ? protectedInputs : null,
                    string.IsNullOrWhiteSpace(savedFileHash) ? null : savedFileHash,
                    latin1, baselineHash), Options));
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// Drops this session's snapshot, which is what says the work is not lost.
    ///
    /// Called on a clean exit and on every real save. The second is the one that is easy
    /// to forget: a document written to its own file is safe, and leaving the snapshot
    /// behind would greet the next start with an offer to recover something nobody lost.
    /// </summary>
    public void Clear()
    {
        if (_lock is null) return;
        try
        {
            if (File.Exists(_snapshotPath))
            {
                File.Delete(_snapshotPath);
            }
        }
        catch (Exception)
        {
            // A snapshot that cannot be deleted becomes a false offer next time, which is
            // a nuisance rather than a loss, and there is nothing useful to do about it.
        }
    }

    /// <summary>
    /// Snapshots left by sessions that are no longer running, newest first.
    ///
    /// A snapshot whose lock cannot be taken belongs to a window that is still open, so
    /// it is somebody's current work rather than a crash remnant and is left alone.
    /// </summary>
    public IReadOnlyList<RecoverySnapshot> FindAbandoned()
    {
        var found = new List<RecoverySnapshot>();
        LastReadError = null;
        try
        {
            if (!Directory.Exists(_directory))
            {
                return found;
            }

            foreach (string path in Directory.GetFiles(_directory, "*" + SnapshotExtension))
            {
                if (string.Equals(path, _snapshotPath, StringComparison.OrdinalIgnoreCase) ||
                    !IsAbandoned(path))
                {
                    continue;
                }

                if (Read(path, out string? error) is { } snapshot)
                {
                    if (MatchesSavedFile(snapshot))
                    {
                        Discard(path);
                        continue;
                    }

                    found.Add(snapshot);
                }
                else if (error is not null)
                {
                    LastReadError ??= $"{Path.GetFileName(path)}: {error}";
                }
            }
        }
        catch (Exception ex)
        {
            LastReadError ??= ex.Message;
            return found;
        }

        return found.OrderByDescending(s => s.SavedAtUtc).ToArray();
    }

    /// <summary>Hold one offer until a decision or shutdown. A plain directory scan,
    /// such as the migration check, must not claim work on behalf of an editor.</summary>
    public RecoverySnapshot? ClaimLatest()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_offered is not null) return _offered;
        foreach (RecoverySnapshot candidate in FindAbandoned())
        {
            var claim = TryClaim(candidate.SnapshotPath);
            if (claim is null) continue;
            // Another session may have finished with this snapshot since the scan.
            if (Read(candidate.SnapshotPath, out string? error) is not { } current)
            {
                claim.Dispose();
                if (error is not null)
                {
                    LastReadError ??= $"{Path.GetFileName(candidate.SnapshotPath)}: {error}";
                }
                continue;
            }
            _offerLock = claim;
            return _offered = current;
        }
        return null;
    }

    private static FileStream? TryClaim(string path)
    {
        try
        {
            return new FileStream(path[..^SnapshotExtension.Length] + LockExtension,
                FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Removes a snapshot the user has finished with, whether it was recovered
    /// or thrown away. Both are decisions; only an undecided one is worth keeping.</summary>
    public void Discard(string snapshotPath)
    {
        if (!snapshotPath.EndsWith(SnapshotExtension, StringComparison.OrdinalIgnoreCase)
            || !FileIdentity.SamePath(Path.GetDirectoryName(Path.GetFullPath(snapshotPath))!, _directory))
            return;
        bool offered = _offered?.SnapshotPath == snapshotPath;
        using var claim = offered ? _offerLock : TryClaim(snapshotPath);
        if (claim is null) return;
        try
        {
            File.Delete(snapshotPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Same reasoning as Clear: a leftover file is a nuisance, never a loss.
        }
        finally
        {
            if (offered)
            {
                _offerLock = null;
                _offered = null;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Clear();
        Release();
    }

    /// <summary>
    /// Ends the session but leaves its snapshot behind, so the next start offers it.
    ///
    /// For a session that ends with unsaved work nobody chose to throw away, which is what
    /// Windows signing out looks like: there is no chance to ask, and releasing the lock is
    /// exactly what turns the snapshot into a remnant the next start can find.
    /// </summary>
    public void Release()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _offerLock?.Dispose();
        _offerLock = null;
        _offered = null;
        if (_lock is null) return;
        _lock.Dispose();
        _lock = null;

        try
        {
            if (File.Exists(_lockPath))
            {
                File.Delete(_lockPath);
            }
        }
        catch (Exception)
        {
            // The lock is only meaningful while this process lives; a stale one is taken
            // by the next start, which is exactly how abandonment is detected.
        }
    }

    private void TakeLock() =>
        _lock ??= new FileStream(
            _lockPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);

    /// <summary>True when nothing holds the snapshot's lock, which means the session that
    /// wrote it is gone. A snapshot with no lock file at all counts as abandoned: the
    /// process died before it could be created, and the work still deserves offering.</summary>
    private static bool IsAbandoned(string snapshotPath)
    {
        string lockPath = snapshotPath[..^SnapshotExtension.Length] + LockExtension;
        if (!File.Exists(lockPath))
        {
            return true;
        }

        try
        {
            using var _ = new FileStream(
                lockPath, FileMode.Open, FileAccess.Write, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static RecoverySnapshot? Read(string path, out string? error)
    {
        error = null;
        try
        {
            Envelope? envelope =
                JsonSerializer.Deserialize<Envelope>(File.ReadAllText(path), Options);

            if (string.IsNullOrWhiteSpace(envelope?.Lfl))
            {
                error = "The snapshot is empty or has no document.";
                return null;
            }

            return new RecoverySnapshot(
                path, envelope.Lfl, envelope.OriginalPath, File.GetLastWriteTimeUtc(path),
                envelope.ProtectedInputs, envelope.SavedFileHash, envelope.Latin1, envelope.BaselineHash);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    private static bool MatchesSavedFile(RecoverySnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot.OriginalPath) ||
            string.IsNullOrWhiteSpace(snapshot.SavedFileHash))
        {
            return false;
        }

        try
        {
            return File.Exists(snapshot.OriginalPath)
                && string.Equals(
                    Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(snapshot.OriginalPath))),
                    snapshot.SavedFileHash,
                    StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }
}
