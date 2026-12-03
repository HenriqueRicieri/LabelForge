using System.Text;
using LabelForge.Core.Model;
using LabelForge.Core.Templating;

namespace LabelForge.Core.Zpl;

/// <param name="BaseUrl">Scheme, host, and optional custom path prefix (for example "https://id.gs1.org").</param>
/// <param name="PrimaryKey">The leading identification key AI (such as "01" GTIN or "00" SSCC).</param>
/// <param name="Fields">All GS1 application identifiers carried by the URI, in path-then-query order.</param>
/// <param name="Problems">Validation problems found (ordering, check digits, lengths, unknown AIs), or empty.</param>
public sealed record Gs1DigitalLinkReading(
    string BaseUrl,
    Gs1Field PrimaryKey,
    IReadOnlyList<Gs1Field> Fields,
    IReadOnlyList<string> Problems);

/// <summary>
/// Builds, reads back, and validates GS1 Digital Link URIs (GS1 Digital Link URI Syntax
/// 1.2 / Sunrise 2027) carried in QR codes (^BQ).
///
/// A Digital Link URI encodes GS1 application identifiers as a standard HTTPS URL so a
/// retail POS scanner extracts GTIN/lot/expiry data while a consumer phone opens a web
/// page. No special printer firmware is needed because ZPL writes a normal ^BQ QR code.
/// </summary>
public static class Gs1DigitalLink
{
    /// <summary>Default GS1 resolver domain.</summary>
    public const string DefaultDomain = "id.gs1.org";

    /// <summary>Primary identification keys recognized in the URI path, mapped to their
    /// canonical ordered list of key qualifier AIs per GS1 Digital Link URI Syntax.</summary>
    private static readonly Dictionary<string, string[]> PrimaryKeyQualifiers = new(StringComparer.Ordinal)
    {
        ["01"] = ["22", "10", "21"],     // GTIN -> CPV, Batch/Lot, Serial
        ["00"] = [],                      // SSCC
        ["253"] = [],                     // GDTI
        ["255"] = [],                     // GCN
        ["401"] = [],                     // GINC
        ["402"] = [],                     // GSIN
        ["414"] = ["254"],                // Physical GLN -> GLN extension
        ["417"] = [],                     // Party GLN
        ["8003"] = [],                    // GRAI
        ["8004"] = [],                    // GIAI
        ["8006"] = ["22", "10", "21"],    // ITIP -> CPV, Batch/Lot, Serial
        ["8010"] = ["8011"],              // CPID -> CPID serial
        ["8013"] = [],                    // GMN
        ["8017"] = ["8019"],              // GSRN-P -> SRIN
        ["8018"] = ["8019"],              // GSRN -> SRIN
    };

    /// <summary>AIs whose final digit is a GS1 Modulo-10 check digit.</summary>
    private static readonly HashSet<string> CheckDigitAis = new(StringComparer.Ordinal)
    {
        "00", // SSCC (18)
        "01", // GTIN (14)
        "02", // Contained GTIN (14)
        "402", // GSIN (17)
        "410", "411", "412", "413", "414", "415", "416", "417", // GLN (13)
    };

    /// <summary>True when <paramref name="aiCode"/> is a GS1 Digital Link primary identification key.</summary>
    public static bool IsPrimaryKey(string aiCode) =>
        !string.IsNullOrEmpty(aiCode) && PrimaryKeyQualifiers.ContainsKey(aiCode);

    /// <summary>Normalizes a domain or base URL (for example "id.gs1.org" -> "https://id.gs1.org").</summary>
    public static string NormalizeBaseUrl(string? domainOrUrl)
    {
        string raw = string.IsNullOrWhiteSpace(domainOrUrl) ? DefaultDomain : domainOrUrl.Trim();
        if (!raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            raw = "https://" + raw;
        }

        return raw.TrimEnd('/');
    }

    /// <summary>
    /// Builds a canonical GS1 Digital Link URI from <paramref name="fields"/> and
    /// <paramref name="domainOrBaseUrl"/>. Places the primary identification key first,
    /// its allowed key qualifiers in canonical GS1 path order, and remaining data
    /// attributes in the query string. Template markers are preserved verbatim.
    /// </summary>
    public static string Build(
        IEnumerable<Gs1Field> fields,
        string? domainOrBaseUrl = null,
        MarkerSyntax? markers = null)
    {
        ArgumentNullException.ThrowIfNull(fields);
        Gs1Field[] present = fields
            .Where(f => !string.IsNullOrWhiteSpace(f.Code) && !string.IsNullOrEmpty(f.Value))
            .ToArray();
        if (present.Length == 0)
        {
            return string.Empty;
        }

        Gs1Field? primary = present.FirstOrDefault(f => IsPrimaryKey(f.Code));
        if (primary is null)
        {
            throw new ArgumentException(
                "A GS1 Digital Link requires a primary identification key (such as (01) GTIN or (00) SSCC).",
                nameof(fields));
        }

        string[] qualifierOrder = PrimaryKeyQualifiers[primary.Code];
        var qualifiers = new List<Gs1Field>();
        var attributes = new List<Gs1Field>();

        foreach (Gs1Field field in present)
        {
            if (ReferenceEquals(field, primary))
            {
                continue;
            }

            if (Array.IndexOf(qualifierOrder, field.Code) >= 0)
            {
                qualifiers.Add(field);
            }
            else
            {
                attributes.Add(field);
            }
        }

        // Order key qualifiers by the GS1 Digital Link syntax hierarchy (e.g. 22 -> 10 -> 21).
        qualifiers.Sort((a, b) =>
            Array.IndexOf(qualifierOrder, a.Code).CompareTo(Array.IndexOf(qualifierOrder, b.Code)));

        string baseUrl = NormalizeBaseUrl(domainOrBaseUrl);
        var sb = new StringBuilder(baseUrl.Length + 64);
        sb.Append(baseUrl)
          .Append('/')
          .Append(primary.Code)
          .Append('/')
          .Append(EncodeSegment(primary.Value, markers));

        foreach (Gs1Field q in qualifiers)
        {
            sb.Append('/')
              .Append(q.Code)
              .Append('/')
              .Append(EncodeSegment(q.Value, markers));
        }

        for (int i = 0; i < attributes.Count; i++)
        {
            sb.Append(i == 0 ? '?' : '&')
              .Append(attributes[i].Code)
              .Append('=')
              .Append(EncodeSegment(attributes[i].Value, markers));
        }

        return sb.ToString();
    }

    /// <summary>True when <paramref name="data"/> looks like a GS1 Digital Link URI.</summary>
    public static bool IsDigitalLink(string? data) =>
        TryParse(data, out _);

    /// <summary>Parses a GS1 Digital Link URI and runs GS1 AI, check-digit and ordering validation.</summary>
    public static bool TryParse(
        string? data,
        out Gs1DigitalLinkReading? reading,
        MarkerSyntax? markers = null)
    {
        reading = null;
        if (string.IsNullOrWhiteSpace(data))
        {
            return false;
        }

        string trimmed = data.Trim();
        if (!trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Split authority + path from optional query/fragment without Uri failing on template markers.
        int schemeEnd = trimmed.IndexOf("://", StringComparison.Ordinal);
        int pathStart = trimmed.IndexOf('/', schemeEnd + 3);
        if (pathStart < 0)
        {
            return false;
        }

        int fragIndex = trimmed.IndexOf('#', pathStart);
        // Ignore "##" template markers when looking for URL fragment '#'.
        while (fragIndex >= 0 && fragIndex + 1 < trimmed.Length && trimmed[fragIndex + 1] == '#')
        {
            int nextMarkerClose = trimmed.IndexOf("##", fragIndex + 2, StringComparison.Ordinal);
            fragIndex = nextMarkerClose >= 0
                ? trimmed.IndexOf('#', nextMarkerClose + 2)
                : -1;
        }

        string withoutFrag = fragIndex >= 0 ? trimmed[..fragIndex] : trimmed;
        int queryIndex = withoutFrag.IndexOf('?', pathStart);
        string pathPart = queryIndex >= 0 ? withoutFrag[pathStart..queryIndex] : withoutFrag[pathStart..];
        string queryPart = queryIndex >= 0 ? withoutFrag[(queryIndex + 1)..] : string.Empty;
        string authority = withoutFrag[..pathStart];

        string[] segments = pathPart.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2)
        {
            return false;
        }

        // Locate the GS1 primary identification key in the path (supports optional custom prefix segments).
        int primaryIndex = -1;
        for (int i = 0; i + 1 < segments.Length; i++)
        {
            if (IsPrimaryKey(segments[i]))
            {
                primaryIndex = i;
                break;
            }
        }

        if (primaryIndex < 0)
        {
            return false;
        }

        // Path tail from primary key onward must consist of AI/value pairs.
        int tailLength = segments.Length - primaryIndex;
        if (tailLength % 2 != 0)
        {
            return false;
        }

        // Every AI slot in the path tail must be 2..4 ASCII digits.
        for (int i = primaryIndex; i < segments.Length; i += 2)
        {
            if (!IsAiCodeSyntax(segments[i]))
            {
                return false;
            }
        }

        string baseUrl = primaryIndex == 0
            ? authority
            : authority + "/" + string.Join('/', segments[..primaryIndex]);

        var fields = new List<Gs1Field>();
        var problems = new List<string>();
        MarkerSyntax syntax = markers ?? MarkerSyntax.Default;

        string primaryCode = segments[primaryIndex];
        string primaryValue = DecodeSegment(segments[primaryIndex + 1]);
        var primaryField = new Gs1Field(primaryCode, primaryValue);
        fields.Add(primaryField);

        string[] allowedQualifiers = PrimaryKeyQualifiers[primaryCode];
        int lastQualifierOrder = -1;

        for (int i = primaryIndex + 2; i < segments.Length; i += 2)
        {
            string code = segments[i];
            string value = DecodeSegment(segments[i + 1]);
            fields.Add(new Gs1Field(code, value));

            int order = Array.IndexOf(allowedQualifiers, code);
            if (order < 0)
            {
                problems.Add(
                    $"({code}) is not a valid path qualifier for primary key ({primaryCode}); place it in the query string.");
            }
            else if (order <= lastQualifierOrder)
            {
                problems.Add(
                    $"({code}) is out of GS1 Digital Link qualifier order for ({primaryCode}) "
                    + $"(expected order: {string.Join(", ", allowedQualifiers.Select(a => $"({a})"))}).");
            }
            else
            {
                lastQualifierOrder = order;
            }
        }

        if (!string.IsNullOrEmpty(queryPart))
        {
            foreach (string pair in queryPart.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                if (eq <= 0)
                {
                    continue;
                }

                string key = pair[..eq];
                string val = DecodeSegment(pair[(eq + 1)..]);
                if (!IsAiCodeSyntax(key))
                {
                    // Non-AI query parameters (such as linkType or tracking params) are allowed by GS1 Digital Link.
                    continue;
                }

                if (IsPrimaryKey(key))
                {
                    problems.Add($"Primary key ({key}) must be the first path segment, not a query parameter.");
                }

                fields.Add(new Gs1Field(key, val));
            }
        }

        ValidateFields(fields, syntax, problems);
        reading = new Gs1DigitalLinkReading(baseUrl, primaryField, fields, problems);
        return true;
    }

    /// <summary>Validates a list of GS1 fields (for example before building a Digital Link URI).</summary>
    public static IReadOnlyList<string> Validate(
        IEnumerable<Gs1Field> fields,
        MarkerSyntax? markers = null)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var list = fields.Where(f => !string.IsNullOrWhiteSpace(f.Code)).ToList();
        var problems = new List<string>();
        if (list.Count == 0)
        {
            return problems;
        }

        if (!IsPrimaryKey(list[0].Code))
        {
            if (list.Any(f => IsPrimaryKey(f.Code)))
            {
                problems.Add($"Primary identification key must come first (found ({list[0].Code}) before it).");
            }
            else
            {
                problems.Add("GS1 Digital Link requires a primary identification key such as (01) GTIN or (00) SSCC.");
            }
        }

        ValidateFields(list, markers ?? MarkerSyntax.Default, problems);
        return problems;
    }

    private static void ValidateFields(
        IReadOnlyList<Gs1Field> fields,
        MarkerSyntax syntax,
        List<string> problems)
    {
        foreach (Gs1Field field in fields)
        {
            Gs1ApplicationIdentifier? ai = Gs1Catalog.Find(field.Code);
            if (ai is null)
            {
                problems.Add($"({field.Code}) is not an identifier this build knows.");
                continue;
            }

            bool templated = field.Value.Contains(syntax.Open, StringComparison.Ordinal) ||
                             field.Value.Contains('#', StringComparison.Ordinal);
            if (templated)
            {
                continue;
            }

            if (ai.NumericOnly && !field.Value.All(char.IsAsciiDigit))
            {
                problems.Add($"({field.Code}) should be digits only.");
                continue;
            }

            if (field.Code == "01")
            {
                // GS1 Digital Link allows GTIN-8, GTIN-12, GTIN-13, or GTIN-14; 14 is canonical.
                if (field.Value.Length is not (8 or 12 or 13 or 14))
                {
                    problems.Add($"(01) GTIN should carry 14 digits (or 8/12/13) and carries {field.Value.Length}.");
                    continue;
                }
            }
            else if (!ai.IsVariableLength && field.Value.Length != ai.Length)
            {
                problems.Add($"({field.Code}) should carry {ai.Length} characters and carries {field.Value.Length}.");
                continue;
            }
            else if (ai.IsVariableLength && ai.MaxLength > 0 && field.Value.Length > ai.MaxLength)
            {
                problems.Add($"({field.Code}) carries {field.Value.Length} characters and allows at most {ai.MaxLength}.");
            }

            if (CheckDigitAis.Contains(field.Code) && field.Value.Length >= 2)
            {
                int expected = BarcodeCheckDigit.ModuloTen(field.Value[..^1]);
                int actual = field.Value[^1] - '0';
                if (expected != actual)
                {
                    problems.Add(
                        $"({field.Code}) check digit is invalid (expected {expected}, got {actual}).");
                }
            }
            else if (ai.CheckDigitIndex >= 1)
            {
                Gs1Catalog.ValidateFieldRules(ai, field.Value, problems);
                continue;
            }

            if (ai.DateFormat is not null)
            {
                Gs1Catalog.ValidateFieldRules(ai, field.Value, problems);
            }
        }

        Gs1Catalog.ValidateAssociations(fields, problems);
    }

    private static bool IsAiCodeSyntax(string text) =>
        text.Length is >= 2 and <= 4 && text.All(char.IsAsciiDigit);

    private static string EncodeSegment(string value, MarkerSyntax? markers)
    {
        MarkerSyntax syntax = markers ?? MarkerSyntax.Default;
        var sb = new StringBuilder(value.Length);
        foreach (TemplateSegment seg in TemplateScanner.Scan(value, syntax))
        {
            sb.Append(seg.Kind == TemplateSegmentKind.Literal
                ? Uri.EscapeDataString(seg.Text)
                : seg.Text);
        }

        return sb.ToString();
    }

    private static string DecodeSegment(string segment)
    {
        try
        {
            return Uri.UnescapeDataString(segment);
        }
        catch (UriFormatException)
        {
            return segment;
        }
    }
}
