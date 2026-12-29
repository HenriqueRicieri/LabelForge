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
    public static CsvTable Parse(string text, char? delimiter = null) =>
        Parse(text, delimiter, int.MaxValue, int.MaxValue);

    // Folder scans pick up neighbouring CSVs automatically. Bound both axes before
    // padding sparse rows out to the full header width.
    internal static CsvTable Parse(string text, char? delimiter, int maxColumns, int maxRecords)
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
        using var rows = ReadRows(text, sep, maxColumns).GetEnumerator();
        if (!rows.MoveNext())
        {
            throw new FormatException("CSV header row is missing.");
        }

        string[] headers = rows.Current.Select(h => h.Trim()).ToArray();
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

        var records = new List<CsvRecord>();
        for (int r = 1; rows.MoveNext(); r++)
        {
            List<string> cells = rows.Current;
            if (cells.Count == 1 && string.IsNullOrWhiteSpace(cells[0]))
            {
                continue;
            }

            if (records.Count >= maxRecords)
            {
                throw new FormatException($"CSV exceeds {maxRecords} data records.");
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

    private static IEnumerable<List<string>> ReadRows(string text, char delimiter, int maxColumns)
    {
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
                if (row.Count >= maxColumns)
                {
                    throw new FormatException($"CSV exceeds {maxColumns} columns.");
                }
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
                yield return row;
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
            yield return row;
        }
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
/// Shared CSV record validation and batch ZPL engine for the CLI, Designer and MCP.
///
/// Validates every row up front before producing printable output: a batch with even one
/// bad row returns the complete row-by-row report and emits no ZPL so nothing partial is
/// ever sent to a printer.
/// </summary>
public static class CsvBatchEngine
{
    /// <summary>External variables and canonical script calls required by a CSV batch.
    /// Counters and clocks are supplied by LabelForge.</summary>
    public static IReadOnlyList<string> GetRequiredVariables(LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return TemplateVariables.DiscoverAllPreviewKeys(document)
            .Where(key => TemplateScanner.IsFunctionCall(key, document.Markers) ||
                !document.Variables.TryGetValue(key, out VariableDefinition? def) ||
                def.Kind is not (VariableKind.Counter or VariableKind.Clock))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyList<string> ValidateColumns(
        IReadOnlyList<string> required, MarkerSyntax syntax, IReadOnlySet<string> headers, CsvRecord row)
    {
        var errors = new List<string>();
        foreach (string key in required)
        {
            string? value = VariableValues.FromCsv(syntax, key, row.Values, out string column);
            if (value is null || !headers.Contains(column))
            {
                errors.Add($"Missing CSV column '{key}'.");
            }
        }

        return errors;
    }

    /// <summary>Returns a cloned <see cref="LabelDocument"/> whose external markers have been
    /// substituted with <paramref name="values"/> (preserving counters and clocks).</summary>
    public static LabelDocument FillDocument(LabelDocument document, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(values);

        return Fill(Isolate(document), values);
    }

    /// <summary>A validated copy that shares nothing with the caller's document. The JSON
    /// round trip encodes every image, so a batch does it once and copies rows from it.</summary>
    private static LabelDocument Isolate(LabelDocument document) =>
        LabelDocumentJson.Deserialize(LabelDocumentJson.Serialize(document));

    /// <summary>Substitutes the markers in place and returns the same document.</summary>
    private static LabelDocument Fill(LabelDocument clone, IReadOnlyDictionary<string, string> values)
    {
        string Resolve(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (TemplateSegment segment in TemplateScanner.Scan(text, clone.Markers))
            {
                if (segment.Kind == TemplateSegmentKind.Variable &&
                    VariableValues.Find(clone, segment.Inner)?.Kind is VariableKind.Counter or VariableKind.Clock)
                {
                    sb.Append(segment.Text);
                }
                else if (segment.Kind is (TemplateSegmentKind.Variable or TemplateSegmentKind.FunctionCall) &&
                    VariableValues.FromCsv(clone, segment.Inner, values) is { } value)
                {
                    sb.Append(TemplateModifier.Apply(value, segment.Inner, clone.Markers));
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
        LabelCheckOptions? checkOptions = null) =>
        ValidateAllRows(document, table, checkOptions, default);

    internal static IReadOnlyList<CsvRowResult> ValidateAllRows(
        LabelDocument document, CsvTable table, LabelCheckOptions? checkOptions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(table);

        return table.Rows.Count == 0 ? [] : ValidateRows(document, Isolate(document), table, checkOptions, cancellationToken);
    }

    private static List<CsvRowResult> ValidateRows(
        LabelDocument document, LabelDocument template, CsvTable table, LabelCheckOptions? checkOptions,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> requiredVars = GetRequiredVariables(document);
        var results = new List<CsvRowResult>(table.Rows.Count);
        var headerSet = new HashSet<string>(table.Headers, StringComparer.OrdinalIgnoreCase);

        foreach (CsvRecord row in table.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<string> errors = ValidateColumns(requiredVars, document.Markers, headerSet, row);
            LabelDocument filled = Fill(template.CopyForRow(), row.Values);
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

        LabelDocument template = Isolate(document);
        IReadOnlyList<CsvRowResult> rowResults = ValidateRows(document, template, table, checkOptions);
        if (rowResults.Any(r => r.HasErrors))
        {
            return new CsvBatchResult(false, string.Empty, table.Rows.Count, 0, rowResults, []);
        }

        DateTime timestamp = now ?? DateTime.Now;
        var sb = new StringBuilder();
        var warnings = new List<string>();
        int totalLabels = 0;

        // Every row shares the template's image arrays, and nothing outside sees them.
        var generator = new ZplGenerator { ReuseImageDigests = true };

        foreach (CsvRecord row in table.Rows)
        {
            LabelDocument filled = Fill(template.CopyForRow(), row.Values);
            if (copiesOverride is { } copies && copies > 0)
            {
                filled.Print.Copies = copies;
            }

            PrintJobResult job = PrintJob.Build(filled, timestamp, draftTestMark: false, generator);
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

        string[] requiredVars = RawColumns(zplTemplate, syntax, includeFunctionCalls: true).ToArray();
        var headerSet = new HashSet<string>(table.Headers, StringComparer.OrdinalIgnoreCase);
        var rowResults = new List<CsvRowResult>(table.Rows.Count);
        foreach (CsvRecord row in table.Rows)
        {
            IReadOnlyList<string> errors = ValidateColumns(requiredVars, syntax, headerSet, row);
            rowResults.Add(new CsvRowResult(row.RecordIndex, row.LineNumber, errors, []));
        }

        if (rowResults.Any(r => r.HasErrors))
        {
            return new CsvBatchResult(false, string.Empty, table.Rows.Count, 0, rowResults, []);
        }

        int copies = Math.Max(1, copiesOverride ?? 1);
        var sb = new StringBuilder();

        foreach (CsvRecord row in table.Rows)
        {
            // Null requests a preview sample. A batch must never use that fallback.
            string filled = ZplTemplateFiller.Fill(zplTemplate,
                inner => VariableValues.FromCsv(syntax, inner, row.Values, out _) ?? string.Empty, syntax);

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

        // Preserve the existing template CSV order, with calls after plain variables.
        List<string> columns = GetRequiredVariables(document)
            .Where(key => includeFunctionCalls || !TemplateScanner.IsFunctionCall(key, document.Markers))
            .OrderBy(key => TemplateScanner.IsFunctionCall(key, document.Markers))
            .ToList();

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
        List<string> columns = RawColumns(zpl, syntax, includeFunctionCalls)
            .Where(key => key.Length > 0)
            .ToList();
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

    private static IEnumerable<string> RawColumns(string zpl, MarkerSyntax syntax, bool includeFunctionCalls) =>
        TemplateScanner.Scan(zpl, syntax)
            .Where(s => s.Kind == TemplateSegmentKind.Variable ||
                (includeFunctionCalls && s.Kind == TemplateSegmentKind.FunctionCall))
            .Select(s => s.Kind == TemplateSegmentKind.FunctionCall
                ? TemplateScanner.FunctionCallKey(s.Inner, syntax)
                : syntax.NameOf(s.Inner))
            .Distinct(StringComparer.OrdinalIgnoreCase);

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
                // A single-column file has no separator to guide delimiter detection.
                // Protect both supported separators, including commas in call arguments.
                bool needsQuotes = cell.Contains(delimiter) || cell.AsSpan().IndexOfAny(",;\"\r\n") >= 0;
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
