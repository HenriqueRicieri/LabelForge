using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace LabelForge.Tests;

/// <summary>
/// Guards the embedded .resx translation catalogs against drift:
/// - Every English key must exist and be non-empty in pt-BR and es, with no orphan keys.
/// - Format placeholders ({0}, {1}, ...) must match across all languages.
/// - Every localization key referenced in LabelForge.App XAML or C# must exist in Strings.resx.
/// </summary>
public sealed class LocalizationResourceTests
{
    private static readonly Regex PlaceholderRegex = new(@"\{(\d+)(?:[^}]*)\}", RegexOptions.Compiled);
    private static readonly Regex XamlLocRegex = new(@"\{loc:T\s+([A-Za-z0-9_.]+)\}|<loc:T\s+Key=""([A-Za-z0-9_.]+)""", RegexOptions.Compiled);
    private static readonly Regex CSharpLocRegex = new(@"Localizer\.(?:T|F)\(\s*""([A-Za-z0-9_.]+)""|\bT\(\s*""(Shortcuts\.[A-Za-z0-9_.]+)""", RegexOptions.Compiled);

    private static string FindAppProjectDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "LabelForge.App");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate src/LabelForge.App from test output directory.");
    }

    private static Dictionary<string, string> LoadResx(string path)
    {
        XDocument doc = XDocument.Load(path);
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (XElement data in doc.Root!.Elements("data"))
        {
            string name = data.Attribute("name")?.Value ?? string.Empty;
            string value = data.Element("value")?.Value ?? string.Empty;
            Assert.False(string.IsNullOrWhiteSpace(name), $"Empty data name in {path}");
            Assert.True(entries.TryAdd(name, value), $"Duplicate resource key '{name}' in {path}");
        }

        return entries;
    }

    [Fact]
    public void AllLanguageCatalogsHaveExactKeyAndPlaceholderParity()
    {
        string resourcesDir = Path.Combine(FindAppProjectDirectory(), "Resources");
        Dictionary<string, string> en = LoadResx(Path.Combine(resourcesDir, "Strings.resx"));
        Assert.NotEmpty(en);

        foreach (string file in new[] { "Strings.pt-BR.resx", "Strings.es.resx" })
        {
            Dictionary<string, string> localized = LoadResx(Path.Combine(resourcesDir, file));

            string[] missing = en.Keys.Except(localized.Keys, StringComparer.Ordinal).OrderBy(k => k).ToArray();
            string[] extra = localized.Keys.Except(en.Keys, StringComparer.Ordinal).OrderBy(k => k).ToArray();
            Assert.True(missing.Length == 0, $"{file} is missing keys: {string.Join(", ", missing.Take(10))}");
            Assert.True(extra.Length == 0, $"{file} has orphan keys: {string.Join(", ", extra.Take(10))}");

            foreach ((string key, string enValue) in en)
            {
                string locValue = localized[key];
                Assert.False(string.IsNullOrWhiteSpace(enValue), $"Strings.resx key '{key}' is empty");
                Assert.False(string.IsNullOrWhiteSpace(locValue), $"{file} key '{key}' is empty");
                Assert.DoesNotContain('\u2014', enValue);
                Assert.DoesNotContain('\u2014', locValue);

                string[] enPh = PlaceholderRegex.Matches(enValue).Select(m => m.Groups[1].Value).Distinct().OrderBy(x => x).ToArray();
                string[] locPh = PlaceholderRegex.Matches(locValue).Select(m => m.Groups[1].Value).Distinct().OrderBy(x => x).ToArray();
                Assert.Equal(enPh, locPh);
            }
        }
    }

    [Fact]
    public void AllReferencedKeysInAppExistInNeutralCatalog()
    {
        string appDir = FindAppProjectDirectory();
        Dictionary<string, string> en = LoadResx(Path.Combine(appDir, "Resources", "Strings.resx"));

        var missing = new List<string>();
        foreach (string path in Directory.EnumerateFiles(appDir, "*.*", SearchOption.AllDirectories)
                     .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                                 && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")))
        {
            string ext = Path.GetExtension(path);
            if (!ext.Equals(".axaml", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".cs", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string text = File.ReadAllText(path);
            Regex regex = ext.Equals(".axaml", StringComparison.OrdinalIgnoreCase) ? XamlLocRegex : CSharpLocRegex;
            foreach (Match m in regex.Matches(text))
            {
                string key = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                if (!en.ContainsKey(key))
                {
                    missing.Add($"{Path.GetFileName(path)}: {key}");
                }
            }
        }

        Assert.True(missing.Count == 0, "Undefined localization keys referenced:\n" + string.Join("\n", missing));
    }
}
