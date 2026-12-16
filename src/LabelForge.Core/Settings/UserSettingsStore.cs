using System.Text.Json;

using LabelForge.Core.Io;

namespace LabelForge.Core.Settings;

public sealed record DesignerLayout(double InspectorWidth, bool StackPanels, bool InspectorHidden, bool SourceExpanded);

/// <summary>
/// Preferences that belong to the person rather than to the label. Nothing here is ever
/// saved into a .lfl or reaches the ZPL: a label opened on another machine must behave the
/// same whatever that machine snaps to.
/// </summary>
public sealed record UserSettings
{
    public DesignerLayout? HybridLayout { get; init; }

    /// <summary>Align and distribute against the label rather than within the selection,
    /// which is Photoshop's align-to-canvas. Off by default, because aligning several
    /// elements to each other is the commoner ask and is what this app has always done.
    /// </summary>
    public bool AlignToLabel { get; init; }

    /// <summary>Snapping, each on by default: a designer that does not snap is the surprise,
    /// and Alt is still the momentary way out of all three.</summary>
    public bool SnapToGuides { get; init; } = true;

    public bool SnapToGrid { get; init; } = true;

    public bool SnapToObjects { get; init; } = true;

    /// <summary>Show the start screen when the app opens with nothing else to show (no
    /// file handed to it, no work to recover). On by default; the screen itself has the
    /// box that turns it off.</summary>
    public bool ShowStartScreen { get; init; } = true;

    /// <summary>Silently check GitHub Releases at most once every 24 hours on launch.
    /// Never blocks startup and fails silently when offline. Opt-out in Help menu.</summary>
    public bool CheckForUpdatesOnStartup { get; init; } = true;

    /// <summary>UTC timestamp of the last automatic startup update check.</summary>
    public DateTimeOffset? LastUpdateCheckUtc { get; init; }

    /// <summary>Optionally store the full sent ZPL payload inside the local print log.
    /// Off by default so customer label text is not retained unless explicitly opted in.</summary>
    public bool KeepPrintLogZpl { get; init; }

    /// <summary>Allow a local AI assistant (LabelForge.Mcp --attach) to inspect and edit
    /// the open label over a current-user-only named pipe. Off by default.</summary>
    public bool AllowAiControl { get; init; }

    /// <summary>Opt-in in-app assistant provider id ("anthropic" or "openai-compatible").</summary>
    public string AiAssistantProvider { get; init; } = "anthropic";

    /// <summary>Opt-in in-app assistant model id. Defaults to a fast, lower-cost model.</summary>
    public string AiAssistantModel { get; init; } = "claude-haiku-4-5";

    /// <summary>Optional custom endpoint URL for OpenAI-compatible or proxied providers.</summary>
    public string? AiAssistantCustomEndpoint { get; init; }

    /// <summary>Whether to include preview sample values when sending label JSON to the
    /// opt-in in-app assistant. Off by default so customer sample data stays redacted.</summary>
    public bool AiAssistantIncludeSampleValues { get; init; }

    /// <summary>UI language preference ("auto", "en", "pt-BR", or "es"). "auto" follows the
    /// OS UI language on desktop startup and falls back to English for other locales.</summary>
    public string Language { get; init; } = "auto";

    /// <summary>True when a silent startup update check is enabled and at least 24 hours
    /// have elapsed since the previous check.</summary>
    public bool ShouldCheckForUpdatesAtStartup(DateTimeOffset nowUtc) =>
        CheckForUpdatesOnStartup &&
        (LastUpdateCheckUtc is null || nowUtc - LastUpdateCheckUtc.Value >= TimeSpan.FromHours(24));
}

/// <summary>
/// The settings above, stored per machine in local application data, following
/// <see cref="LabelForge.Core.Media.UserMediaStore"/> in every respect that matters.
///
/// Reading degrades to the defaults on any failure: a missing, unreadable or corrupt
/// settings file must never stop the app from opening, and every value in it has a sensible
/// default anyway. Writing reports its failure instead, because a preference silently not
/// sticking is worse than one that says it did not.
/// </summary>
public sealed class UserSettingsStore
{
    public static string DefaultFilePath => UserDataPaths.FilePath("user-settings.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _path;

    /// <param name="filePath">Override for tests and the harness; defaults to the per-user
    /// location. Every per-machine store here is injectable for the same reason: a test run
    /// that writes to the real file overwrites what the user has saved.</param>
    public UserSettingsStore(string? filePath = null) => _path = filePath ?? DefaultFilePath;

    public string FilePath => _path;

    public UserSettings Load()
    {
        try
        {
            return File.Exists(_path)
                ? JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(_path), Options)
                  ?? new UserSettings()
                : new UserSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new UserSettings();
        }
    }

    /// <returns>Why the settings could not be written, or null on success.</returns>
    public string? Save(UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        try
        {
            string? directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(settings, Options));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }
}
