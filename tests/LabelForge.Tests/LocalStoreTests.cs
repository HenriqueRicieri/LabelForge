using System.Text.Json;
using LabelForge.Core.Fields;
using LabelForge.Core.Media;
using LabelForge.Core.Printers;
using LabelForge.Core.Printing;
using LabelForge.Core.Settings;

namespace LabelForge.Tests;

public sealed class LocalStoreTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("lf-local-stores-");
    private string FilePath => Path.Combine(_root.FullName, "store.json");
    private static PrinterProfile Profile => new("desk", "Desk", 203, 8, 104);

    public void Dispose() => _root.Delete(recursive: true);

    [Theory]
    [InlineData("media")]
    [InlineData("profiles")]
    [InlineData("catalogs")]
    [InlineData("settings")]
    [InlineData("keys")]
    public void UnreadableContentsAreNeverReplacedWithAnEmptyStore(string kind)
    {
        File.WriteAllText(FilePath, "{unfinished");
        string? error = kind switch
        {
            "media" => new UserMediaStore(FilePath).Add(StockMedia.UserDefined("New", 50, 30)).Error,
            "profiles" => new UserPrinterStore(FilePath).Add(Profile).Error,
            "catalogs" => new FieldCatalogStore(FilePath).Add(new FieldCatalog("Test", [new("ID")])).Error,
            "settings" => new UserSettingsStore(FilePath).Save(new UserSettings { Language = "es" }),
            _ => new DpapiAiSecretStore(FilePath).DeleteSecret("absent"),
        };
        Assert.Equal("{unfinished", File.ReadAllText(FilePath));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void PrinterProfilesCreateTheirParentDirectory()
    {
        var store = new UserPrinterStore(Path.Combine(_root.FullName, "new", "profiles.json"));
        Assert.Null(store.Add(Profile).Error);
        Assert.Equal(Profile.Id, Assert.Single(store.Load()).Id);
    }

    [Fact]
    public void IndependentWindowsKeepUnrelatedPreferencesAndUnknownFields()
    {
        File.WriteAllText(FilePath, """{"language":"en","future":{"kind":3},"KeepPrintLogZpl":false}""");
        var first = new UserSettingsStore(FilePath);
        var second = new UserSettingsStore(FilePath);
        UserSettings a = first.Load();
        UserSettings b = second.Load();
        Assert.Null(first.Save(a with { Language = "es" }));
        Assert.Null(second.Save(b with { SnapToGrid = false }));
        Assert.Null(first.Save(a with { Language = "es", AlignToLabel = true }));
        UserSettings saved = first.Load();
        Assert.Equal("es", saved.Language);
        Assert.True(saved.AlignToLabel);
        Assert.False(saved.SnapToGrid);
        Assert.False(saved.KeepPrintLogZpl);
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(FilePath));
        Assert.Equal(3, json.RootElement.GetProperty("future").GetProperty("kind").GetInt32());
    }

    [Fact]
    public void ATemporaryReadFailureCannotResetSettingsOnTheNextSave()
    {
        var store = new UserSettingsStore(FilePath);
        File.WriteAllText(FilePath, """{"Language":"pt-BR","KeepPrintLogZpl":false}""");
        UserSettings fallback;
        using (File.Open(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            fallback = store.Load();
            Assert.Equal("auto", fallback.Language);
            Assert.NotNull(store.Save(fallback));
        }
        Assert.Null(store.Save(fallback with { AlignToLabel = true }));
        Assert.Equal("pt-BR", store.Load().Language);
        Assert.False(store.Load().KeepPrintLogZpl);
    }

    [Fact]
    public void ConcurrentPresetEditorsKeepAllNames()
    {
        Parallel.For(0, 16, i =>
        {
            var store = new UserMediaStore(FilePath);
            Assert.Null(store.Add(StockMedia.UserDefined($"label-{i}", 50, 30)).Error);
        });
        Assert.Equal(16, new UserMediaStore(FilePath).Load().Count);
    }

    [Fact]
    public void IndependentPrintLogsKeepEveryAcceptedJob()
    {
        Parallel.For(0, 32, i =>
            new PrintLogStore(FilePath).Record("CLI", $"doc-{i}", "queue", 1, $"^XA^FD{i}^FS^XZ", keepZpl: true));
        var log = new PrintLogStore(FilePath);
        var entries = log.ReadEntries();
        Assert.Equal(32, entries.Select(e => e.DocumentPath).Distinct().Count());
        Assert.All(entries, entry => Assert.NotNull(log.ReadJob(entry)));
    }

    [Fact]
    public void DamagedCaptureIndexCannotBeReplacedByOneNewJob()
    {
        string index = Path.Combine(_root.FullName, "index.json");
        File.WriteAllText(index, "[");
        var store = new VirtualPrinterStore(_root.FullName);
        Assert.Empty(store.LoadAll());
        Assert.NotNull(Record.Exception(() => store.Save(new("job", DateTimeOffset.UtcNow, "loopback", 3, [1,2,3]))));
        Assert.Equal("[", File.ReadAllText(index));
        Assert.False(File.Exists(Path.Combine(_root.FullName, "job.zpl")));
    }

    [Fact]
    public void TruncatedCapturesAreNotDisplayedAsCompleteJobs()
    {
        var store = new VirtualPrinterStore(_root.FullName);
        store.Save(new("job", DateTimeOffset.UtcNow, "loopback", 3, [1,2,3]));
        File.WriteAllBytes(Path.Combine(_root.FullName, "job.zpl"), [1,2]);
        Assert.Empty(store.LoadAll());
    }

    [Fact]
    public void ClearOnlyRemovesOwnedCaptures()
    {
        var store = new VirtualPrinterStore(_root.FullName);
        File.WriteAllText(FilePath, "unrelated");
        store.Save(new("job", DateTimeOffset.UtcNow, "loopback", 3, [1,2,3]));
        store.Clear();
        Assert.Equal("unrelated", File.ReadAllText(FilePath));
        Assert.Empty(store.LoadAll());
        Assert.False(File.Exists(Path.Combine(_root.FullName, "job.zpl")));
    }
}
