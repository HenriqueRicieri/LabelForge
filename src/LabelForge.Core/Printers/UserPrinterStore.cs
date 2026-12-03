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
            if (!File.Exists(_path))
            {
                return [];
            }

            List<PrinterProfile>? entries =
                JsonSerializer.Deserialize<List<PrinterProfile>>(File.ReadAllText(_path), Options);
            if (entries is null)
            {
                return [];
            }

            return entries
                .Where(e => !string.IsNullOrWhiteSpace(e.ModelName) && e.Dpmm > 0 && e.MaxPrintWidthMm > 0)
                .Select(e => e with { IsUserDefined = true })
                .OrderBy(e => e.ModelName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception)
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

        List<PrinterProfile> entries = Load()
            .Where(e => !string.Equals(e.Id, profile.Id, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(e.ModelName, profile.ModelName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        entries.Add(profile with { IsUserDefined = true });
        return Write(entries);
    }

    public UserPrinterResult Remove(string id)
    {
        List<PrinterProfile> entries = Load()
            .Where(e => !string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return Write(entries);
    }

    private UserPrinterResult Write(List<PrinterProfile> entries)
    {
        PrinterProfile[] sorted = entries
            .OrderBy(e => e.ModelName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        try
        {
            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(sorted, Options));
            return new UserPrinterResult(sorted, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new UserPrinterResult(sorted, $"Could not save printer profiles: {ex.Message}");
        }
    }
}
