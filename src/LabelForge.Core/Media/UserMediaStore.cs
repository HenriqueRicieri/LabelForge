using System.Text.Json;

using LabelForge.Core.Io;

namespace LabelForge.Core.Media;

/// <summary>The result of changing the saved presets.</summary>
/// <param name="Entries">The presets after the change, sorted by name.</param>
/// <param name="Error">Why the change could not be persisted, or null on success. The
/// in-memory list is still correct either way, so the UI stays usable and only has to
/// tell the user their preset will not survive a restart.</param>
public readonly record struct UserMediaResult(IReadOnlyList<StockMedia> Entries, string? Error);

/// <summary>
/// The user's own media definitions, stored per machine in local application data.
/// Most print shops run third-party stock whose dimensions are perfectly well known
/// but which no Zebra part number describes, so the designer's picker searches these
/// alongside the official catalog.
///
/// Reading degrades to an empty list on any failure: a missing, unreadable, or corrupt
/// presets file must never stop the app from opening. Writing reports its failure
/// instead, because silently dropping a preset the user just asked to save is a
/// different thing from starting out with none.
/// </summary>
public sealed class UserMediaStore
{
    public static string DefaultFilePath => UserDataPaths.FilePath("user-media.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _path;

    /// <param name="filePath">Override for tests; defaults to the per-user location.</param>
    public UserMediaStore(string? filePath = null) => _path = filePath ?? DefaultFilePath;

    public string FilePath => _path;

    public IReadOnlyList<StockMedia> Load()
    {
        try
        {
            return LocalStoreFile.ReadList<StockMedia>(_path, Options)
                .Where(entry => !string.IsNullOrWhiteSpace(entry.PartNumber))
                .Select(entry => entry with { IsUserDefined = true })
                .OrderBy(entry => entry.PartNumber, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (LocalStoreFile.IsReadError(ex))
        {
            return [];
        }
    }

    /// <summary>Saves a preset, replacing any existing one of the same name so a
    /// correction updates the definition instead of leaving two that differ.</summary>
    public UserMediaResult Add(StockMedia media)
    {
        ArgumentNullException.ThrowIfNull(media);
        if (string.IsNullOrWhiteSpace(media.PartNumber))
        {
            return new UserMediaResult(Load(), "A media needs a name.");
        }

        return Change(media.PartNumber, media with { IsUserDefined = true });
    }

    public UserMediaResult Remove(string name) => Change(name, null);

    private UserMediaResult Change(string name, StockMedia? replacement)
    {
        var result = LocalStoreFile.ChangeList<StockMedia>(_path, entries =>
        {
            entries.RemoveAll(entry => string.Equals(entry.PartNumber?.Trim(), name?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (replacement is not null) entries.Add(replacement);
            entries.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.PartNumber, b.PartNumber));
        }, Options);
        return new(result.Entries.Where(entry => !string.IsNullOrWhiteSpace(entry.PartNumber))
            .Select(entry => entry with { IsUserDefined = true }).ToArray(), result.Error);
    }
}
