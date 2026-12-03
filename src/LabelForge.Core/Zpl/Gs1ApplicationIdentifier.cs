using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LabelForge.Core.Zpl;

/// <param name="Code">The application identifier itself, as printed in brackets: "01", "10", "3102".</param>
/// <param name="Name">Title from the GS1 Barcode Syntax Dictionary.</param>
/// <param name="Length">Pre-defined fixed length when no FNC1 separator is required, or 0 when
/// an FNC1 separator is required after the field.</param>
/// <param name="NumericOnly">True when all components of the value must be ASCII digits.</param>
/// <param name="MaxLength">Maximum total value length in characters.</param>
/// <param name="ExactLength">Exact total length when all components are fixed-length (even if
/// FNC1 is required, such as AI 402 GSIN), or 0 when variable.</param>
/// <param name="MinLength">Minimum total value length across mandatory components.</param>
/// <param name="CheckDigitIndex">0-based index of the GS1 Mod-10 check digit within the value,
/// or -1 when this AI has no Mod-10 check digit.</param>
/// <param name="DateFormat">Date format linter ("yymmd0" allowing DD=00, or "yymmdd"), or null.</param>
/// <param name="DateOffset">0-based start index of the 6-digit date component, or -1.</param>
/// <param name="Requires">Mandatory association groups (every outer group must have at least
/// one inner alternative satisfied; '+' joins AIs that must appear together).</param>
/// <param name="Excludes">AI codes or wildcard patterns (such as "310n") mutually exclusive
/// with this AI.</param>
public sealed record Gs1ApplicationIdentifier(
    string Code,
    string Name,
    int Length,
    bool NumericOnly,
    int MaxLength = 0,
    int ExactLength = 0,
    int MinLength = 0,
    int CheckDigitIndex = -1,
    string? DateFormat = null,
    int DateOffset = -1,
    IReadOnlyList<IReadOnlyList<string>>? Requires = null,
    IReadOnlyList<string>? Excludes = null)
{
    /// <summary>True when an FNC1 separator must follow this field whenever another field
    /// follows it (i.e. not a GS1 pre-defined fixed-length AI).</summary>
    public bool IsVariableLength => Length == 0;

    public override string ToString() =>
        IsVariableLength ? $"({Code}) {Name}" : $"({Code}) {Name}, {Length} characters";
}

/// <summary>
/// Full GS1 Application Identifier catalog generated from the official GS1 Barcode Syntax
/// Dictionary (release 2026-01-27, tracking GS1 General Specifications, Apache-2.0) via
/// <c>scripts/export_gs1_catalog.py</c>.
///
/// An unknown AI is still reported rather than rejected so private or future identifiers
/// continue to read and print.
/// </summary>
public static class Gs1Catalog
{
    private const string ResourceName = "LabelForge.Core.Zpl.gs1-ai-catalog.json";

    private static readonly Lazy<LoadedCatalog> Loaded = new(Load);

    /// <summary>Pinned GS1 Barcode Syntax Dictionary release tag this catalog was generated from.</summary>
    public static string SourceRelease => Loaded.Value.SourceRelease;

    /// <summary>Human-readable specification label recorded in the generated catalog.</summary>
    public static string Specification => Loaded.Value.Specification;

    public static IReadOnlyList<Gs1ApplicationIdentifier> All => Loaded.Value.All;

    public static Gs1ApplicationIdentifier? Find(string code) =>
        Loaded.Value.ByCode.TryGetValue(code, out Gs1ApplicationIdentifier? found) ? found : null;

    /// <summary>
    /// Validates a 6-digit GS1 date (YYMMDD). When <paramref name="allowDayZero"/> is true
    /// (the GS1 <c>yymmd0</c> linter used by production/expiry dates), DD=00 is valid and
    /// denotes the end of the stated month.
    /// </summary>
    public static bool IsValidGs1Date(string sixDigits, bool allowDayZero)
    {
        if (sixDigits.Length != 6 || !sixDigits.All(char.IsAsciiDigit))
        {
            return false;
        }

        int yy = int.Parse(sixDigits.AsSpan(0, 2), CultureInfo.InvariantCulture);
        int mm = int.Parse(sixDigits.AsSpan(2, 2), CultureInfo.InvariantCulture);
        int dd = int.Parse(sixDigits.AsSpan(4, 2), CultureInfo.InvariantCulture);

        if (mm is < 1 or > 12)
        {
            return false;
        }

        if (dd == 0)
        {
            return allowDayZero;
        }

        // GS1 General Specifications century rule places 00-99 within +/-50 years, and
        // Gregorian leap years on 2000-2099 match yy % 4 == 0 (2000 is divisible by 400).
        int year = 2000 + yy;
        int maxDay = DateTime.DaysInMonth(year, mm);
        return dd >= 1 && dd <= maxDay;
    }

    /// <summary>True when <paramref name="code"/> matches an AI pattern from the GS1 syntax
    /// dictionary where lowercase 'n' matches any single decimal digit (for example "310n").</summary>
    public static bool MatchesPattern(string code, string pattern)
    {
        if (code.Length != pattern.Length)
        {
            return false;
        }

        for (int i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] == 'n')
            {
                if (!char.IsAsciiDigit(code[i]))
                {
                    return false;
                }
            }
            else if (code[i] != pattern[i])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Validates per-field syntax rules from the GS1 dictionary (check digit at
    /// <see cref="Gs1ApplicationIdentifier.CheckDigitIndex"/> and YYMMDD / YYMMD0 dates).
    /// </summary>
    public static void ValidateFieldRules(Gs1ApplicationIdentifier ai, string value, List<string> problems)
    {
        ArgumentNullException.ThrowIfNull(ai);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(problems);

        if (ai.CheckDigitIndex >= 1 &&
            ai.CheckDigitIndex < value.Length &&
            value.AsSpan(0, ai.CheckDigitIndex + 1).IndexOfAnyExceptInRange('0', '9') < 0)
        {
            int expected = BarcodeCheckDigit.ModuloTen(value[..ai.CheckDigitIndex]);
            int actual = value[ai.CheckDigitIndex] - '0';
            if (expected != actual)
            {
                problems.Add($"({ai.Code}) check digit is invalid (expected {expected}, got {actual}).");
            }
        }

        if (ai.DateFormat is not null && ai.DateOffset >= 0 && ai.DateOffset + 6 <= value.Length)
        {
            string datePart = value.Substring(ai.DateOffset, 6);
            bool allowDayZero = string.Equals(ai.DateFormat, "yymmd0", StringComparison.Ordinal);
            if (!IsValidGs1Date(datePart, allowDayZero))
            {
                string rule = allowDayZero ? "YYMMDD (DD=00 allowed)" : "YYMMDD";
                problems.Add($"({ai.Code}) carries an invalid date '{datePart}' (expected {rule}).");
            }
        }
    }

    /// <summary>
    /// Validates cross-field mandatory associations (<c>req=</c>) and mutual exclusions
    /// (<c>ex=</c>) across all AIs present in a GS1 payload.
    /// </summary>
    public static void ValidateAssociations(IReadOnlyList<Gs1Field> fields, List<string> problems)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(problems);

        if (fields.Count == 0)
        {
            return;
        }

        string[] presentCodes = fields.Select(f => f.Code).Distinct(StringComparer.Ordinal).ToArray();
        var reportedExclusions = new HashSet<string>(StringComparer.Ordinal);

        foreach (string code in presentCodes)
        {
            Gs1ApplicationIdentifier? ai = Find(code);
            if (ai is null)
            {
                continue;
            }

            if (ai.Requires is { Count: > 0 })
            {
                foreach (IReadOnlyList<string> group in ai.Requires)
                {
                    bool satisfied = group.Any(alt =>
                        alt.Split('+').All(reqPattern =>
                            presentCodes.Any(c => MatchesPattern(c, reqPattern))));
                    if (!satisfied)
                    {
                        string options = string.Join(" or ", group.Select(FormatAlternative));
                        problems.Add($"({code}) requires {options} in the same payload.");
                    }
                }
            }

            if (ai.Excludes is { Count: > 0 })
            {
                foreach (string pattern in ai.Excludes)
                {
                    foreach (string other in presentCodes)
                    {
                        // Per GS1 Syntax Dictionary: an AI is not exclusive of itself even if
                        // it matches a wildcard pattern (for example 3102 with ex=310n).
                        if (string.Equals(other, code, StringComparison.Ordinal) ||
                            !MatchesPattern(other, pattern))
                        {
                            continue;
                        }

                        string pairKey = string.CompareOrdinal(code, other) < 0
                            ? $"{code}|{other}"
                            : $"{other}|{code}";
                        if (reportedExclusions.Add(pairKey))
                        {
                            problems.Add($"({code}) and ({other}) cannot be combined in the same payload.");
                        }
                    }
                }
            }
        }
    }

    private static string FormatAlternative(string alternative) =>
        string.Join(" + ", alternative.Split('+').Select(a => $"({a})"));

    private static LoadedCatalog Load()
    {
        using Stream stream = typeof(Gs1Catalog).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Missing embedded GS1 AI catalog resource '{ResourceName}'.");

        CatalogDocument doc = JsonSerializer.Deserialize<CatalogDocument>(stream, JsonOptions)
            ?? throw new InvalidOperationException("Failed to deserialize GS1 AI catalog.");

        var all = new List<Gs1ApplicationIdentifier>(doc.Entries.Count);
        var byCode = new Dictionary<string, Gs1ApplicationIdentifier>(doc.Entries.Count, StringComparer.Ordinal);

        foreach (CatalogEntry e in doc.Entries)
        {
            int length = e.RequiresFnc1 ? 0 : e.ExactLength;
            IReadOnlyList<IReadOnlyList<string>>? req = e.Requires is { Count: > 0 }
                ? e.Requires.Select(g => (IReadOnlyList<string>)g.ToArray()).ToArray()
                : null;
            IReadOnlyList<string>? ex = e.Excludes is { Count: > 0 }
                ? e.Excludes.ToArray()
                : null;

            var ai = new Gs1ApplicationIdentifier(
                e.Code,
                e.Name,
                length,
                e.NumericOnly,
                e.MaxLength,
                e.ExactLength,
                e.MinLength,
                e.CheckDigitIndex ?? -1,
                e.DateFormat,
                e.DateFormat is null ? -1 : (e.DateOffset ?? 0),
                req,
                ex);

            all.Add(ai);
            byCode[e.Code] = ai;
        }

        return new LoadedCatalog(doc.SourceRelease, doc.Specification, all, byCode);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private sealed record LoadedCatalog(
        string SourceRelease,
        string Specification,
        IReadOnlyList<Gs1ApplicationIdentifier> All,
        Dictionary<string, Gs1ApplicationIdentifier> ByCode);

    private sealed class CatalogDocument
    {
        [JsonPropertyName("sourceRelease")]
        public string SourceRelease { get; set; } = string.Empty;

        [JsonPropertyName("specification")]
        public string Specification { get; set; } = string.Empty;

        [JsonPropertyName("entries")]
        public List<CatalogEntry> Entries { get; set; } = [];
    }

    private sealed class CatalogEntry
    {
        [JsonPropertyName("code")]
        public string Code { get; set; } = string.Empty;

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("requiresFnc1")]
        public bool RequiresFnc1 { get; set; }

        [JsonPropertyName("exactLength")]
        public int ExactLength { get; set; }

        [JsonPropertyName("minLength")]
        public int MinLength { get; set; }

        [JsonPropertyName("maxLength")]
        public int MaxLength { get; set; }

        [JsonPropertyName("numericOnly")]
        public bool NumericOnly { get; set; }

        [JsonPropertyName("checkDigitIndex")]
        public int? CheckDigitIndex { get; set; }

        [JsonPropertyName("dateFormat")]
        public string? DateFormat { get; set; }

        [JsonPropertyName("dateOffset")]
        public int? DateOffset { get; set; }

        [JsonPropertyName("requires")]
        public List<List<string>>? Requires { get; set; }

        [JsonPropertyName("excludes")]
        public List<string>? Excludes { get; set; }
    }
}
