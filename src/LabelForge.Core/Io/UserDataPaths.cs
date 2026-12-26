namespace LabelForge.Core.Io;

public static class UserDataPaths
{
    private static readonly string[] LegacyFiles =
        ["recent-files.json", "user-settings.json", "user-media.json", "field-catalogs.json"];

    public static string DirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LabelForge.UserData");

    public static string FilePath(string name) => Path.Combine(DirectoryPath, name);

    public static IReadOnlyList<string> MigrateLegacy(string? localApplicationData = null)
    {
        string local = localApplicationData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string legacy = Path.Combine(local, "LabelForge");
        string target = Path.Combine(local, "LabelForge.UserData");
        var errors = new List<string>();
        foreach (string name in LegacyFiles)
        {
            Move(Path.Combine(legacy, name), Path.Combine(target, name));
        }
        using var recovery = new RecoveryStore(Path.Combine(legacy, "recovery"));
        foreach (RecoverySnapshot snapshot in recovery.FindAbandoned())
        {
            Move(snapshot.SnapshotPath, Path.Combine(target, "recovery", Path.GetFileName(snapshot.SnapshotPath)));
        }
        return errors;

        void Move(string from, string to)
        {
            if (!File.Exists(from) || File.Exists(to))
            {
                return;
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Move(from, to);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                errors.Add($"Could not migrate {Path.GetFileName(from)}: {exception.Message}");
            }
        }
    }

    /// <summary>Setup can replace the legacy directory. Startup can skip a
    /// conflicting file or a live session, but an explicit migration must
    /// report any user files it leaves at risk.</summary>
    public static IReadOnlyList<string> MigrateBeforeInstall(string? localApplicationData = null)
    {
        string local = localApplicationData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local))
        {
            return ["Cannot locate the local application data directory."];
        }

        var errors = MigrateLegacy(local);
        if (errors.Count > 0)
        {
            return errors;
        }

        string legacy = Path.Combine(local, "LabelForge");
        var remaining = new List<string>();
        CheckDirectory(legacy, name => LegacyFiles.Contains(name, StringComparer.OrdinalIgnoreCase));
        CheckDirectory(Path.Combine(legacy, "recovery"),
            name => name.EndsWith(RecoveryStore.SnapshotExtension, StringComparison.OrdinalIgnoreCase));
        return remaining;

        void CheckDirectory(string directory, Func<string, bool> isUserFile)
        {
            try
            {
                foreach (string file in Directory.EnumerateFiles(directory))
                {
                    string name = Path.GetFileName(file);
                    if (isUserFile(name))
                    {
                        remaining.Add($"Close LabelForge and back up {name} before installing. Migration left it in {directory}.");
                    }
                }
            }
            catch (DirectoryNotFoundException)
            {
                // A clean profile has no legacy directory.
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                remaining.Add($"Could not check {directory} before installation: {exception.Message}");
            }
        }
    }
}
