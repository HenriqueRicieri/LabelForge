using LabelForge.Core.Io;
using LabelForge.Core.Templating;

namespace LabelForge.Core.Checks;

/// <summary>Walks a folder offline. No project is opened in the editor,
/// no path from a project is followed and no cache is written into the collection.</summary>
public static class LabelLibrary
{
    private const int MaxFileBytes = 8 * 1024 * 1024;
    private const int MaxScanBytes = 64 * 1024 * 1024;
    private const int MaxFiles = 5000;

    public static LibrarySnapshot Scan(string folder, bool useCsv = false,
        CancellationToken cancellationToken = default, IProgress<int>? progress = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        cancellationToken.ThrowIfCancellationRequested();
        var root = new DirectoryInfo(folder);
        if (!root.Exists) throw new DirectoryNotFoundException(folder);
        if (root.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new IOException("Choose the original directory instead of a linked folder.");
        }

        var pending = new Stack<DirectoryInfo>();
        pending.Push(root);
        var files = new List<LibraryFile>();
        int remaining = MaxScanBytes;
        while (pending.TryPop(out DirectoryInfo? directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileSystemInfo[] entries;
            try
            {
                entries = directory.GetFileSystemInfos();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (directory == root) throw;
                files.Add(Failed(Relative(directory) + "/", ex.Message));
                continue;
            }

            var csv = entries.OfType<FileInfo>()
                .Where(f => useCsv && f.Extension.Equals(".csv", StringComparison.OrdinalIgnoreCase))
                .ToLookup(f => Path.GetFileNameWithoutExtension(f.Name), StringComparer.OrdinalIgnoreCase);
            foreach (FileSystemInfo entry in entries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry is DirectoryInfo child)
                {
                    if (!child.Attributes.HasFlag(FileAttributes.ReparsePoint)) pending.Push(child);
                    continue;
                }

                string extension = entry.Extension.ToLowerInvariant();
                if (extension is not (StartupFile.LabelExtension or ".zpl" or ".prn")) continue;
                if (files.Count >= MaxFiles)
                {
                    throw new IOException("This scan exceeds 5,000 files. Choose a smaller folder.");
                }

                string relative = Relative(entry);
                string searchText = "";
                try
                {
                    var inspection = new LibraryInspection(Read(entry), extension);
                    searchText = inspection.SearchText;
                    CsvTable? table = null;
                    if (extension != ".prn")
                    {
                        FileInfo[] matches = csv[Path.GetFileNameWithoutExtension(entry.Name)].ToArray();
                        if (matches.Length > 1) throw new FormatException("More than one matching CSV file.");
                        if (matches.Length == 1)
                        {
                            table = CsvTable.Parse(CsvTable.DecodeBytes(Read(matches[0])), delimiter: null,
                                maxColumns: 256, maxRecords: 2000);
                            if (table.Rows.Count == 0) throw new FormatException("CSV contains no data rows.");
                        }
                    }

                    files.Add(inspection.Inspect(relative, extension == ".prn", table, cancellationToken));
                }
                catch (Exception ex) when (remaining >= 0 && ex is not (OperationCanceledException or OutOfMemoryException))
                {
                    // One unreadable project, broken graphic or malformed CSV must not
                    // discard the results for its neighbours.
                    files.Add(Failed(relative, ex.Message, searchText));
                }
                progress?.Report(files.Count);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new(Path.TrimEndingDirectorySeparator(root.FullName), useCsv, files);

        string Relative(FileSystemInfo entry) =>
            Path.GetRelativePath(root.FullName, entry.FullName).Replace(Path.DirectorySeparatorChar, '/');

        byte[] Read(FileSystemInfo file)
        {
            file.Refresh();
            if (file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new IOException($"Linked file skipped: {file.Name}");
            }
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxFileBytes) throw new IOException($"{file.Name} exceeds 8 MiB.");
            int length = (int)stream.Length;
            remaining -= length;
            if (remaining < 0) throw new IOException("This scan exceeds 64 MiB. Choose a smaller folder.");
            var data = new byte[length];
            stream.ReadExactly(data);
            return data;
        }
    }

    private static LibraryFile Failed(string relative, string message, string searchText = "") =>
        new(relative, searchText, [], [new LibraryCheck(0, 0, [], message)]);
}
