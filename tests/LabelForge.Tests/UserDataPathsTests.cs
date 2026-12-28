using LabelForge.Core.Fields;
using LabelForge.Core.Io;
using LabelForge.Core.Media;
using LabelForge.Core.Settings;

namespace LabelForge.Tests;

public sealed class UserDataPathsTests : IDisposable
{
    private readonly string _local = Path.Combine(Path.GetTempPath(), $"lf-user-data-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_local))
        {
            Directory.Delete(_local, recursive: true);
        }
    }

    [Theory]
    [InlineData("media")]
    [InlineData("catalogs")]
    [InlineData("settings")]
    [InlineData("recovery")]
    public void DefaultStoresStayOutsideInstallerDirectory(string store)
    {
        string path = store switch
        {
            "media" => UserMediaStore.DefaultFilePath,
            "catalogs" => FieldCatalogStore.DefaultFilePath,
            "settings" => UserSettingsStore.DefaultFilePath,
            _ => RecoveryStore.DefaultDirectory,
        };
        string dataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LabelForge.UserData");
        Assert.Equal(dataDirectory, Path.GetDirectoryName(path));
    }

    [Fact]
    public void MigratedDataSurvivesRemovalOfInstallerDirectory()
    {
        string legacy = Path.Combine(_local, "LabelForge");
        Directory.CreateDirectory(legacy);
        foreach (string name in new[] { "recent-files.json", "user-settings.json", "user-media.json", "field-catalogs.json" })
        {
            File.WriteAllText(Path.Combine(legacy, name), $"synthetic {name}");
        }
        File.WriteAllText(Path.Combine(legacy, "Update.exe"), "installer binary");

        Assert.Empty(UserDataPaths.MigrateLegacy(_local));
        Directory.Delete(legacy, recursive: true);

        foreach (string name in new[] { "recent-files.json", "user-settings.json", "user-media.json", "field-catalogs.json" })
        {
            Assert.Equal($"synthetic {name}", File.ReadAllText(Path.Combine(_local, "LabelForge.UserData", name)));
        }
        Assert.False(File.Exists(Path.Combine(_local, "LabelForge.UserData", "Update.exe")));
        Assert.Empty(UserDataPaths.MigrateLegacy(_local));
    }

    [Fact]
    public void MigrationDoesNotReplaceNewerData()
    {
        string legacy = Path.Combine(_local, "LabelForge");
        string current = Path.Combine(_local, "LabelForge.UserData");
        Directory.CreateDirectory(legacy);
        Directory.CreateDirectory(current);
        File.WriteAllText(Path.Combine(legacy, "user-settings.json"), "older");
        File.WriteAllText(Path.Combine(current, "user-settings.json"), "newer");

        Assert.Empty(UserDataPaths.MigrateLegacy(_local));

        Assert.Equal("newer", File.ReadAllText(Path.Combine(current, "user-settings.json")));
        Assert.Equal("older", File.ReadAllText(Path.Combine(legacy, "user-settings.json")));
    }

    [Fact]
    public void MigrationMovesAbandonedRecoveryButLeavesLiveSessions()
    {
        string recoveryDirectory = Path.Combine(_local, "LabelForge", "recovery");
        string envelope;
        using (var fixture = new RecoveryStore(recoveryDirectory, "fixture"))
        {
            Assert.Null(fixture.Save("synthetic label", null));
            envelope = File.ReadAllText(fixture.SnapshotPath);
        }
        string abandoned = Path.Combine(recoveryDirectory, "abandoned.recovery.json");
        File.WriteAllText(abandoned, envelope);
        File.SetLastWriteTimeUtc(abandoned, DateTime.UtcNow.AddDays(-1));
        DateTime savedAt = File.GetLastWriteTimeUtc(abandoned);
        using var live = new RecoveryStore(recoveryDirectory, "live");
        Assert.Null(live.Save("active synthetic label", null));

        Assert.Empty(UserDataPaths.MigrateLegacy(_local));
        string migrated = Path.Combine(_local, "LabelForge.UserData", "recovery", "abandoned.recovery.json");
        Assert.Equal(envelope, File.ReadAllText(migrated));
        Assert.Equal(savedAt, File.GetLastWriteTimeUtc(migrated));
        Assert.False(File.Exists(abandoned));
        Assert.True(File.Exists(live.SnapshotPath));
        Assert.False(File.Exists(Path.Combine(_local, "LabelForge.UserData", "recovery", "live.recovery.json")));
    }

    [Fact]
    public void InstallerCheckAcceptsAFreshProfileWithoutCreatingDirectories()
    {
        Assert.Empty(UserDataPaths.MigrateBeforeInstall(_local));
        Assert.False(Directory.Exists(_local));
        Assert.Single(UserDataPaths.MigrateBeforeInstall(string.Empty));
    }

    [Fact]
    public void InstallerCheckFlagsAConflictAndMovesOtherDataWithoutOverwriting()
    {
        string legacy = Directory.CreateDirectory(Path.Combine(_local, "LabelForge")).FullName;
        string current = Directory.CreateDirectory(Path.Combine(_local, "LabelForge.UserData")).FullName;
        string old = Path.Combine(legacy, "user-settings.json");
        string newer = Path.Combine(current, "user-settings.json");
        File.WriteAllText(old, "old settings");
        File.WriteAllText(newer, "new settings");
        File.WriteAllText(Path.Combine(legacy, "user-media.json"), "legacy media");
        File.WriteAllText(Path.Combine(legacy, "other.json"), "unrelated");

        string issue = Assert.Single(UserDataPaths.MigrateBeforeInstall(_local));

        Assert.Contains("user-settings.json", issue);
        Assert.DoesNotContain("old settings", issue);
        Assert.Equal("old settings", File.ReadAllText(old));
        Assert.Equal("new settings", File.ReadAllText(newer));
        Assert.Equal("legacy media", File.ReadAllText(Path.Combine(current, "user-media.json")));
        Assert.Equal("unrelated", File.ReadAllText(Path.Combine(legacy, "other.json")));
        File.Move(old, Path.Combine(_local, "old-settings-backup.json"));
        Assert.Empty(UserDataPaths.MigrateBeforeInstall(_local));
    }

    [Fact]
    public void InstallerCheckReportsLiveAndUnreadableRecoveryUntilResolved()
    {
        string directory = Directory.CreateDirectory(Path.Combine(_local, "LabelForge", "recovery")).FullName;
        string damaged = Path.Combine(directory, "damaged.recovery.json");
        File.WriteAllText(damaged, "{broken");
        using var live = new RecoveryStore(directory, "live");
        Assert.Null(live.Save("active label", null));
        string original = File.ReadAllText(live.SnapshotPath);

        var issues = UserDataPaths.MigrateBeforeInstall(_local);

        Assert.Equal(2, issues.Count);
        Assert.Contains(issues, e => e.Contains("live.recovery.json", StringComparison.Ordinal));
        Assert.Contains(issues, e => e.Contains("damaged.recovery.json", StringComparison.Ordinal));
        Assert.Equal("{broken", File.ReadAllText(damaged));
        Assert.Equal(original, File.ReadAllText(live.SnapshotPath));
        live.Release();
        File.Move(damaged, Path.Combine(_local, "damaged-backup.json"));
        Assert.Empty(UserDataPaths.MigrateBeforeInstall(_local));
        Assert.Equal(original, File.ReadAllText(Path.Combine(_local, "LabelForge.UserData", "recovery", "live.recovery.json")));
        Assert.Empty(UserDataPaths.MigrateBeforeInstall(_local));
    }

    [Fact]
    public void InstallerCheckPreservesBothRecoveryFilesWithTheSameName()
    {
        string legacy = Path.Combine(_local, "LabelForge", "recovery");
        string current = Path.Combine(_local, "LabelForge.UserData", "recovery");
        using var old = new RecoveryStore(legacy, "same");
        using var newer = new RecoveryStore(current, "same");
        Assert.Null(old.Save("unsaved original", null));
        old.Release();
        Assert.Null(newer.Save("another label", null));
        newer.Release();
        string first = File.ReadAllText(old.SnapshotPath);
        string second = File.ReadAllText(newer.SnapshotPath);

        string issue = Assert.Single(UserDataPaths.MigrateBeforeInstall(_local));

        Assert.Contains("same.recovery.json", issue);
        Assert.Equal(first, File.ReadAllText(old.SnapshotPath));
        Assert.Equal(second, File.ReadAllText(newer.SnapshotPath));
    }

    [Fact]
    public void FailedMigrationPreservesOriginalAndReportsError()
    {
        string legacy = Path.Combine(_local, "LabelForge");
        Directory.CreateDirectory(legacy);
        string file = Path.Combine(legacy, "recent-files.json");
        File.WriteAllText(file, "synthetic recent files");
        File.WriteAllText(Path.Combine(_local, "LabelForge.UserData"), "blocks target directory");

        Assert.Single(UserDataPaths.MigrateLegacy(_local));
        Assert.Single(UserDataPaths.MigrateBeforeInstall(_local));
        Assert.Equal("synthetic recent files", File.ReadAllText(file));
    }

    [Fact]
    public void MigrationMovesEveryStoreFileAndDirectory()
    {
        string legacy = Path.Combine(_local, "LabelForge");
        string current = Path.Combine(_local, "LabelForge.UserData");
        Directory.CreateDirectory(legacy);
        string[] files =
        [
            "recent-files.json", "user-settings.json", "user-media.json", "field-catalogs.json",
            "user-printers.json", "print-log.jsonl", "print-log.1.jsonl", "ai-secrets.dat",
        ];
        foreach (string name in files)
        {
            File.WriteAllText(Path.Combine(legacy, name), $"synthetic {name}");
        }

        string[][] folderFiles =
        [
            ["print-log-jobs", "saved.zpl.gz"],
            ["virtual-printer-captures", "index.json"],
            ["virtual-printer-captures", "captured.zpl"],
            ["logs", "labelforge.log"],
        ];
        foreach (string[] entry in folderFiles)
        {
            string directory = Path.Combine(legacy, entry[0]);
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, entry[1]), $"synthetic {entry[0]}/{entry[1]}");
        }

        Assert.Empty(UserDataPaths.MigrateLegacy(_local));

        foreach (string name in files)
        {
            Assert.Equal($"synthetic {name}", File.ReadAllText(Path.Combine(current, name)));
            Assert.False(File.Exists(Path.Combine(legacy, name)));
        }

        foreach (string[] entry in folderFiles)
        {
            Assert.Equal(
                $"synthetic {entry[0]}/{entry[1]}",
                File.ReadAllText(Path.Combine(current, entry[0], entry[1])));
            Assert.False(File.Exists(Path.Combine(legacy, entry[0], entry[1])));
        }

        Assert.Empty(UserDataPaths.MigrateBeforeInstall(_local));
    }

    [Fact]
    public void InstallerCheckReportsNewStoreFilesAndFoldersLeftBehind()
    {
        string legacy = Path.Combine(_local, "LabelForge");
        string current = Path.Combine(_local, "LabelForge.UserData");
        Directory.CreateDirectory(legacy);
        Directory.CreateDirectory(current);
        File.WriteAllText(Path.Combine(legacy, "user-printers.json"), "old printers");
        File.WriteAllText(Path.Combine(current, "user-printers.json"), "new printers");
        string legacyCaptures = Directory.CreateDirectory(Path.Combine(legacy, "virtual-printer-captures")).FullName;
        string currentCaptures = Directory.CreateDirectory(Path.Combine(current, "virtual-printer-captures")).FullName;
        File.WriteAllText(Path.Combine(legacyCaptures, "index.json"), "old captures");
        File.WriteAllText(Path.Combine(currentCaptures, "index.json"), "new captures");
        string legacyLogs = Directory.CreateDirectory(Path.Combine(legacy, "logs")).FullName;
        File.WriteAllText(Path.Combine(legacyLogs, "labelforge.log"), "old log");
        File.WriteAllText(Path.Combine(legacyCaptures, "captured.zpl"), "old capture");
        File.WriteAllText(Path.Combine(legacy, "print-log.jsonl"), "old history");
        File.WriteAllText(Path.Combine(current, "print-log.jsonl"), "new history");
        string legacyJobs = Directory.CreateDirectory(Path.Combine(legacy, "print-log-jobs")).FullName;
        File.WriteAllText(Path.Combine(legacyJobs, "saved.zpl.gz"), "old job");

        Assert.Empty(UserDataPaths.MigrateLegacy(_local));

        Assert.Equal("old printers", File.ReadAllText(Path.Combine(legacy, "user-printers.json")));
        Assert.Equal("new printers", File.ReadAllText(Path.Combine(current, "user-printers.json")));
        Assert.Equal("old captures", File.ReadAllText(Path.Combine(legacyCaptures, "index.json")));
        Assert.Equal("new captures", File.ReadAllText(Path.Combine(currentCaptures, "index.json")));
        Assert.Equal("old log", File.ReadAllText(Path.Combine(current, "logs", "labelforge.log")));

        var issues = UserDataPaths.MigrateBeforeInstall(_local);

        Assert.True(File.Exists(Path.Combine(legacyCaptures, "captured.zpl")));
        Assert.True(File.Exists(Path.Combine(legacyJobs, "saved.zpl.gz")));
        Assert.Equal(5, issues.Count);
        Assert.Contains(issues, issue => issue.Contains("user-printers.json", StringComparison.Ordinal));
        Assert.Contains(issues, issue => issue.Contains("index.json", StringComparison.Ordinal));
    }
}
