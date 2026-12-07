using System.Text;
using LabelForge.Core.Checks;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Zpl;

namespace LabelForge.Core.Templating;

/// <summary>One parsed CSV table with header names and 1-based data rows.</summary>
public sealed class CsvTable
{
    public IReadOnlyList<string> Headers { get; }

    public IReadOnlyList<CsvRecord> Rows { get; }

    public char Delimiter { get; }

    public CsvTable(IReadOnlyList<string> headers, IReadOnlyList<CsvRecord> rows, char delimiter)
    {
        Headers = headers;
        Rows = rows;
        Delimiter = delimiter;
    }

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly UTF8Encoding LenientUtf8 = new(
        encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    private static readonly Encoding Cp1252 =
        CodePagesEncodingProvider.Instance.GetEncoding(1252) ?? Encoding.Latin1;

    public static CsvTable LoadFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        byte[] bytes = File.ReadAllBytes(path);
        string text = DecodeBytes(bytes);
        return Parse(text);
    }

    /// <summary>Decodes CSV bytes with BOM detection, strict UTF-8, and Windows-1252
    /// fallback so Excel exports from pt-BR/European locales keep accented characters.</summary>
    public static string DecodeBytes(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return LenientUtf8.GetString(bytes, 3, bytes.Length - 3);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Cp1252.GetString(bytes);
        }
    }

    /// <summary>
    /// Parses RFC 4180 CSV text. Automatically detects semicolon delimiters when the header
    /// line contains ';' and no ',' (common on European/Brazilian Excel exports).
    /// </summary>
    public static CsvTable Parse(string text, char? delimiter = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text[1..];
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new FormatException("CSV input is empty.");
        }

        char sep = delimiter ?? DetectDelimiter(text);
        List<List<string>> rawRows = ReadRows(text, sep);
        if (rawRows.Count == 0)
        {
            throw new FormatException("CSV header row is missing.");
        }

        string[] headers = rawRows[0].Select(h => h.Trim()).ToArray();
        if (headers.Length == 0 || headers.All(string.IsNullOrEmpty))
        {
            throw new FormatException("CSV header row contains no column names.");
        }

        var seenHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < headers.Length; i++)
        {
            if (string.IsNullOrEmpty(headers[i]))
            {
                throw new FormatException($"CSV header column {i + 1} is empty.");
            }

            if (!seenHeaders.Add(headers[i]))
            {
                throw new FormatException($"CSV header contains duplicate column '{headers[i]}'.");
            }
        }

        var records = new List<CsvRecord>(Math.Max(0, rawRows.Count - 1));
        for (int r = 1; r < rawRows.Count; r++)
        {
            List<string> cells = rawRows[r];
            if (cells.Count == 1 && string.IsNullOrWhiteSpace(cells[0]))
            {
                continue;
            }

            if (cells.Count > headers.Length)
            {
                throw new FormatException(
                    $"CSV row {r + 1} has {cells.Count} columns, but the header defines {headers.Length}.");
            }

            var values = new Dictionary<string, string>(headers.Length, StringComparer.OrdinalIgnoreCase);
            for (int c = 0; c < headers.Length; c++)
            {
                values[headers[c]] = c < cells.Count ? cells[c] : string.Empty;
            }

            records.Add(new CsvRecord(records.Count + 1, r + 1, values));
        }

        return new CsvTable(headers, records, sep);
    }

    private static char DetectDelimiter(string text)
    {
        bool inQuotes = false;
        int commas = 0;
        int semis = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (!inQuotes)
            {
                if (c is '\r' or '\n')
                {
                    break;
                }

                if (c == ',')
                {
                    commas++;
                }
                else if (c == ';')
                {
                    semis++;
                }
            }
        }

        return semis > 0 && commas == 0 ? ';' : ',';
    }

    private static List<List<string>> ReadRows(string text, char delimiter)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        cell.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    cell.Append(c);
                }

                continue;
            }

            if (c == '"' && cell.Length == 0)
            {
                inQuotes = true;
            }
            else if (c == delimiter)
            {
                row.Add(cell.ToString());
                cell.Clear();
            }
            else if (c == '\r' || c == '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                row.Add(cell.ToString());
                cell.Clear();
                rows.Add(row);
                row = [];
            }
            else
            {
                cell.Append(c);
            }
        }

        if (inQuotes)
        {
            throw new FormatException("CSV input contains an unterminated quoted field.");
        }

        if (cell.Length > 0 || row.Count > 0)
        {
            row.Add(cell.ToString());
            rows.Add(row);
        }

        return rows;
    }
}

/// <param name="RecordIndex">1-based data record index (first data row = 1).</param>
/// <param name="LineNumber">1-based CSV file line number (header = 1, first data row = 2).</param>
/// <param name="Values">Case-insensitive column-to-value map for this record.</param>
public sealed record CsvRecord(
    int RecordIndex,
    int LineNumber,
    IReadOnlyDictionary<string, string> Values);

/// <summary>Validation result for a single CSV record filled into a label.</summary>
public sealed record CsvRowResult(
    int RecordIndex,
    int LineNumber,
    IReadOnlyList<string> Errors,
    IReadOnlyList<LabelFinding> Findings)
{
    public bool HasErrors => Errors.Count > 0 || Findings.Any(f => f.Severity == FindingSeverity.Error);

    public bool HasWarnings => Findings.Any(f => f.Severity == FindingSeverity.Warning);

    public bool HasIssues => HasErrors || HasWarnings;
}

/// <summary>Result of validating and optionally generating ZPL for a CSV batch.</summary>
public sealed record CsvBatchResult(
    bool Success,
    string Zpl,
    int TotalRows,
    int TotalLabels,
    IReadOnlyList<CsvRowResult> RowResults,
    IReadOnlyList<string> Warnings)
{
    public IReadOnlyList<CsvRowResult> FailingRows => RowResults.Where(r => r.HasErrors).ToArray();

    public IReadOnlyList<CsvRowResult> IssueRows => RowResults.Where(r => r.HasIssues).ToArray();
}

/// <summary>
/// Shared CSV record validation and batch ZPL engine used by the headless CLI (I5),
/// the Designer record browser (J9), and future MCP tools (AI32).
///
/// Validates every row up front before producing printable output: a batch with even one
/// bad row returns the complete row-by-row report and emits no ZPL so nothing partial is
/// ever sent to a printer.
/// </summary>
public static class CsvBatchEngine
{
    /// <summary>Returns the external template variable names referenced by <paramref name="document"/>
    /// (excluding counters and clocks handled by LabelForge itself).</summary>
    public static IReadOnlyList<string> GetRequiredVariables(LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var required = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string name in TemplateVariables.Discover(document))
        {
            if (document.Variables.TryGetValue(name, out VariableDefinition? def) &&
                def.Kind is VariableKind.Counter or VariableKind.Clock)
            {
                continue;
            }

            if (seen.Add(name))
            {
                required.Add(name);
            }
        }

        return required;
    }

    /// <summary>Returns a cloned <see cref="LabelDocument"/> whose external markers have been
    /// substituted with <paramref name="values"/> (preserving counters and clocks).</summary>
    public static LabelDocument FillDocument(LabelDocument document, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(values);

        LabelDocument clone = LabelDocumentJson.Deserialize(LabelDocumentJson.Serialize(document));

        string Resolve(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (TemplateSegment segment in TemplateScanner.Scan(text, clone.Markers))
            {
                if (segment.Kind == TemplateSegmentKind.Variable)
                {
                    string name = clone.Markers.NameOf(segment.Inner);
                    if (clone.Variables.TryGetValue(name, out VariableDefinition? def) &&
                        def.Kind is VariableKind.Counter or VariableKind.Clock)
                    {
                        sb.Append(segment.Text);
                    }
                    else if (values.TryGetValue(name, out string? value))
                    {
                        sb.Append(TemplateModifier.Apply(value, segment.Inner, clone.Markers));
                    }
                    else
                    {
                        sb.Append(segment.Text);
                    }
                }
                else if (segment.Kind == TemplateSegmentKind.FunctionCall)
                {
                    string callKey = TemplateScanner.FunctionCallKey(segment.Inner, clone.Markers);
                    string shortName = TemplateScanner.FunctionCallShortName(segment.Inner, clone.Markers);
                    if (values.TryGetValue(callKey, out string? callVal))
                    {
                        sb.Append(TemplateModifier.Apply(callVal, segment.Inner, clone.Markers));
                    }
                    else if (shortName.Length > 0 && values.TryGetValue(shortName, out string? shortVal))
                    {
                        sb.Append(TemplateModifier.Apply(shortVal, segment.Inner, clone.Markers));
                    }
                    else
                    {
                        sb.Append(segment.Text);
                    }
                }
                else
                {
                    sb.Append(segment.Text);
                }
            }

            return sb.ToString();
        }

        foreach (Element element in clone.Elements)
        {
            switch (element)
            {
                case TextElement t:
                    t.Text = Resolve(t.Text);
                    break;
                case BarcodeElement b:
                    b.Data = Resolve(b.Data);
                    break;
                case QrCodeElement q:
                    q.Data = Resolve(q.Data);
                    break;
                case DataMatrixElement dm:
                    dm.Data = Resolve(dm.Data);
                    break;
                case Pdf417Element p:
                    p.Data = Resolve(p.Data);
                    break;
            }
        }

        return clone;
    }

    /// <summary>Validates every row in <paramref name="table"/> against <paramref name="document"/>
    /// without generating print output (used by Designer "Check all rows").</summary>
    public static IReadOnlyList<CsvRowResult> ValidateAllRows(
        LabelDocument document,
        CsvTable table,
        LabelCheckOptions? checkOptions = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(table);

        IReadOnlyList<string> requiredVars = GetRequiredVariables(document);
        var results = new List<CsvRowResult>(table.Rows.Count);
        var headerSet = new HashSet<string>(table.Headers, StringComparer.OrdinalIgnoreCase);

        foreach (CsvRecord row in table.Rows)
        {
            var errors = new List<string>();
            foreach (string varName in requiredVars)
            {
                if (!headerSet.Contains(varName))
                {
                    errors.Add($"Missing CSV column '{varName}'.");
                }
            }

            LabelDocument filled = FillDocument(document, row.Values);
            IReadOnlyList<LabelFinding> findings = LabelChecks.Run(filled, checkOptions);
            results.Add(new CsvRowResult(row.RecordIndex, row.LineNumber, errors, findings));
        }

        return results;
    }

    /// <summary>
    /// Validates all rows in <paramref name="table"/> and builds the combined ZPL batch for
    /// <paramref name="document"/>. If any row has an error, returns <c>Success = false</c>
    /// with empty ZPL so nothing is ever printed or written partially.
    /// </summary>
    public static CsvBatchResult BuildBatch(
        LabelDocument document,
        CsvTable table,
        int? copiesOverride = null,
        DateTime? now = null,
        LabelCheckOptions? checkOptions = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(table);

        if (table.Rows.Count == 0)
        {
            return new CsvBatchResult(
                false,
                string.Empty,
                0,
                0,
                [new CsvRowResult(0, 1, ["CSV contains no data rows."], [])],
                []);
        }

        IReadOnlyList<CsvRowResult> rowResults = ValidateAllRows(document, table, checkOptions);
        if (rowResults.Any(r => r.HasErrors))
        {
            return new CsvBatchResult(false, string.Empty, table.Rows.Count, 0, rowResults, []);
        }

        DateTime timestamp = now ?? DateTime.Now;
        var sb = new StringBuilder();
        var warnings = new List<string>();
        int totalLabels = 0;

        foreach (CsvRecord row in table.Rows)
        {
            LabelDocument filled = FillDocument(document, row.Values);
            if (copiesOverride is { } copies && copies > 0)
            {
                filled.Print.Copies = copies;
            }

            PrintJobResult job = PrintJob.Build(filled, timestamp);
            if (sb.Length > 0 && sb[^1] != '\n')
            {
                sb.Append('\n');
            }

            sb.Append(job.Zpl);
            totalLabels += job.Labels;
            warnings.AddRange(job.Warnings);
        }

        return new CsvBatchResult(true, sb.ToString(), table.Rows.Count, totalLabels, rowResults, warnings);
    }

    /// <summary>Validates and expands a raw ZPL template with a CSV table.</summary>
    public static CsvBatchResult BuildRawZplBatch(
        string zplTemplate,
        CsvTable table,
        MarkerSyntax? markers = null,
        int? copiesOverride = null)
    {
        ArgumentNullException.ThrowIfNull(zplTemplate);
        ArgumentNullException.ThrowIfNull(table);

        MarkerSyntax syntax = markers ?? MarkerSyntax.Default;
        if (table.Rows.Count == 0)
        {
            return new CsvBatchResult(
                false,
                string.Empty,
                0,
                0,
                [new CsvRowResult(0, 1, ["CSV contains no data rows."], [])],
                []);
        }

        string[] requiredVars = TemplateScanner.Scan(zplTemplate, syntax)
            .Where(s => s.Kind == TemplateSegmentKind.Variable)
            .Select(s => syntax.NameOf(s.Inner))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var headerSet = new HashSet<string>(table.Headers, StringComparer.OrdinalIgnoreCase);
        var rowResults = new List<CsvRowResult>(table.Rows.Count);
        foreach (CsvRecord row in table.Rows)
        {
            var errors = new List<string>();
            foreach (string req in requiredVars)
            {
                if (!headerSet.Contains(req))
                {
                    errors.Add($"Missing CSV column '{req}'.");
                }
            }

            rowResults.Add(new CsvRowResult(row.RecordIndex, row.LineNumber, errors, []));
        }

        if (rowResults.Any(r => r.HasErrors))
        {
            return new CsvBatchResult(false, string.Empty, table.Rows.Count, 0, rowResults, []);
        }

        var substitutor = new TemplateSubstitutor(syntax);
        int copies = Math.Max(1, copiesOverride ?? 1);
        var sb = new StringBuilder();

        foreach (CsvRecord row in table.Rows)
        {
            string filled = substitutor.Substitute(zplTemplate, inner =>
            {
                if (TemplateScanner.IsFunctionCall(inner, syntax))
                {
                    string callKey = TemplateScanner.FunctionCallKey(inner, syntax);
                    if (row.Values.TryGetValue(callKey, out string? callVal))
                    {
                        return callVal;
                    }

                    string shortName = TemplateScanner.FunctionCallShortName(inner, syntax);
                    if (shortName.Length > 0 && row.Values.TryGetValue(shortName, out string? shortVal))
                    {
                        return shortVal;
                    }

                    return null;
                }

                string name = syntax.NameOf(inner);
                return row.Values.TryGetValue(name, out string? val) ? val : string.Empty;
            });

            for (int c = 0; c < copies; c++)
            {
                if (sb.Length > 0 && sb[^1] != '\n')
                {
                    sb.Append('\n');
                }

                sb.Append(filled);
            }
        }

        return new CsvBatchResult(true, sb.ToString(), table.Rows.Count, table.Rows.Count * copies, rowResults, []);
    }

    /// <summary>Builds a ready-to-edit template CSV (header row + 1 sample row) from all
    /// external variables (and optional script function calls) on <paramref name="document"/>.</summary>
    public static string BuildTemplateCsv(
        LabelDocument document,
        char delimiter = ';',
        bool includeFunctionCalls = true)
    {
        ArgumentNullException.ThrowIfNull(document);

        var columns = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string name in GetRequiredVariables(document))
        {
            if (seen.Add(name))
            {
                columns.Add(name);
            }
        }

        if (includeFunctionCalls)
        {
            foreach (string key in TemplateVariables.DiscoverAllPreviewKeys(document))
            {
                if (TemplateScanner.IsFunctionCall(key, document.Markers) && seen.Add(key))
                {
                    columns.Add(key);
                }
            }
        }

        if (columns.Count == 0)
        {
            return string.Empty;
        }

        var sampleRow = new List<string>(columns.Count);
        foreach (string col in columns)
        {
            if (document.SampleValues.TryGetValue(col, out string? supplied) && supplied.Length > 0)
            {
                sampleRow.Add(supplied);
            }
            else if (TemplateScanner.IsFunctionCall(col, document.Markers))
            {
                sampleRow.Add(TemplateModifier.DefaultPreviewForFunctionCall(col, document.Markers));
            }
            else
            {
                sampleRow.Add(TemplateSubstitutor.DefaultSampleValue);
            }
        }

        return FormatCsvRows([columns, sampleRow], delimiter);
    }

    /// <summary>Builds a ready-to-edit template CSV (header row + 1 sample row) from all
    /// template variables (and optional script function calls) discovered in raw ZPL.</summary>
    public static string BuildTemplateCsvFromZpl(
        string zpl,
        MarkerSyntax? markers = null,
        char delimiter = ';',
        bool includeFunctionCalls = true)
    {
        ArgumentNullException.ThrowIfNull(zpl);
        MarkerSyntax syntax = markers ?? MarkerSyntax.Default;

        var columns = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (TemplateSegment seg in TemplateScanner.Scan(zpl, syntax))
        {
            if (seg.Kind == TemplateSegmentKind.Variable)
            {
                string name = syntax.NameOf(seg.Inner);
                if (name.Length > 0 && seen.Add(name))
                {
                    columns.Add(name);
                }
            }
            else if (includeFunctionCalls && seg.Kind == TemplateSegmentKind.FunctionCall)
            {
                string key = TemplateScanner.FunctionCallKey(seg.Inner, syntax);
                if (key.Length > 0 && seen.Add(key))
                {
                    columns.Add(key);
                }
            }
        }

        if (columns.Count == 0)
        {
            return string.Empty;
        }

        var sampleRow = columns
            .Select(col => TemplateScanner.IsFunctionCall(col, syntax)
                ? TemplateModifier.DefaultPreviewForFunctionCall(col, syntax)
                : TemplateSubstitutor.DefaultSampleValue)
            .ToList();

        return FormatCsvRows([columns, sampleRow], delimiter);
    }

    /// <summary>Encodes CSV text as UTF-8 with BOM so spreadsheet apps (including pt-BR Excel)
    /// open accented headers and values cleanly without encoding prompts.</summary>
    public static byte[] EncodeTemplateCsvUtf8Bom(string csv)
    {
        ArgumentNullException.ThrowIfNull(csv);
        byte[] body = Encoding.UTF8.GetBytes(csv);
        byte[] result = new byte[3 + body.Length];
        result[0] = 0xEF;
        result[1] = 0xBB;
        result[2] = 0xBF;
        Buffer.BlockCopy(body, 0, result, 3, body.Length);
        return result;
    }

    private static string FormatCsvRows(IReadOnlyList<IReadOnlyList<string>> rows, char delimiter)
    {
        var sb = new StringBuilder();
        foreach (IReadOnlyList<string> row in rows)
        {
            for (int i = 0; i < row.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(delimiter);
                }

                string cell = row[i] ?? string.Empty;
                bool needsQuotes = cell.Contains(delimiter) || cell.Contains('"') || cell.Contains('\n') || cell.Contains('\r');
                if (needsQuotes)
                {
                    sb.Append('"');
                    sb.Append(cell.Replace("\"", "\"\"", StringComparison.Ordinal));
                    sb.Append('"');
                }
                else
                {
                    sb.Append(cell);
                }
            }

            sb.Append("\r\n");
        }

        return sb.ToString();
    }
}
