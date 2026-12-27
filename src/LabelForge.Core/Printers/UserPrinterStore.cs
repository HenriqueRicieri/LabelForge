using System.Text.Json;
using LabelForge.Core.Io;

namespace LabelForge.Core.Printers;

/// <summary>Result of changing user-saved printer profiles.</summary>
public readonly record struct UserPrinterResult(IReadOnlyList<PrinterProfile> Entries, string? Error);

/// <summary>
/// Per-machine user printer profiles (identified via <c>~HI</c> or entered manually for
/// Windows print queues), stored outside the installation directory under
/// <see cref="UserDataPaths"/>.
/// </summary>
public sealed class UserPrinterStore
{
    public static string DefaultFilePath => UserDataPaths.FilePath("user-printers.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _path;

    public UserPrinterStore(string? filePath = null) => _path = filePath ?? DefaultFilePath;

    public string FilePath => _path;

    public IReadOnlyList<PrinterProfile> Load()
    {
        try
        {
            return LocalStoreFile.ReadList<PrinterProfile>(_path, Options)
                .Where(entry => !string.IsNullOrWhiteSpace(entry.ModelName) && entry.Dpmm > 0 && entry.MaxPrintWidthMm > 0)
                .Select(entry => entry with { IsUserDefined = true })
                .OrderBy(entry => entry.ModelName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (LocalStoreFile.IsReadError(ex))
        {
            return [];
        }
    }

    public UserPrinterResult Add(PrinterProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(profile.ModelName))
        {
            return new UserPrinterResult(Load(), "A printer profile needs a model name.");
        }

        return Change(profile.Id, profile with { IsUserDefined = true });
    }

    public UserPrinterResult Remove(string id) => Change(id, null);

    private UserPrinterResult Change(string id, PrinterProfile? replacement)
    {
        var result = LocalStoreFile.ChangeList<PrinterProfile>(_path, entries =>
        {
            entries.RemoveAll(entry => string.Equals(entry.Id, id, StringComparison.OrdinalIgnoreCase)
                || (replacement is not null && string.Equals(entry.ModelName, replacement.ModelName, StringComparison.OrdinalIgnoreCase)));
            if (replacement is not null) entries.Add(replacement);
            entries.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.ModelName, b.ModelName));
        }, Options);
        return new(result.Entries.Where(entry => !string.IsNullOrWhiteSpace(entry.ModelName) && entry.Dpmm > 0 && entry.MaxPrintWidthMm > 0)
            .Select(entry => entry with { IsUserDefined = true }).ToArray(), result.Error);
    }
}
