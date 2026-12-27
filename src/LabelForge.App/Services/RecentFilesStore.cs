using System;
using System.Collections.Generic;

using LabelForge.Core.Io;

namespace LabelForge.App.Services;

/// <summary>
/// Persists the recently opened .lfl paths (newest first, capped) in the user's
/// local application data. Read and write failures degrade to an empty list: the
/// recent menu is a convenience and must never block opening the app.
/// </summary>
public static class RecentFilesStore
{
    private const int MaxEntries = 10;

    private static string FilePath => UserDataPaths.FilePath("recent-files.json");

    public static IReadOnlyList<string> Load(string? storagePath = null)
    {
        try
        {
            return LocalStoreFile.ReadList<string>(storagePath ?? FilePath);
        }
        catch (Exception ex) when (LocalStoreFile.IsReadError(ex))
        {
            return [];
        }
    }

    public static IReadOnlyList<string> Add(string path, string? storagePath = null) =>
        Change(path, storagePath, add: true);

    public static IReadOnlyList<string> Remove(string path, string? storagePath = null) =>
        Change(path, storagePath, add: false);

    private static IReadOnlyList<string> Change(string path, string? storagePath, bool add) =>
        LocalStoreFile.ChangeList<string>(storagePath ?? FilePath, entries =>
        {
            entries.RemoveAll(e => string.Equals(e, path, StringComparison.OrdinalIgnoreCase));
            if (add) entries.Insert(0, path);
            if (entries.Count > MaxEntries) entries.RemoveRange(MaxEntries, entries.Count - MaxEntries);
        }).Entries;
}
