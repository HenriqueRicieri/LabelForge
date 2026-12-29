using System.Text;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;

namespace LabelForge.Core.Checks;

internal sealed class LibraryInspection
{
    private readonly LabelDocument? _document;
    private readonly ZplGenerator? _generator;
    private readonly string _source;
    public string SearchText { get; }

    // Index the unfilled source once, before opening any optional data file.
    public LibraryInspection(byte[] bytes, string extension)
    {
        if (extension != StartupFile.LabelExtension)
        {
            _source = SearchText = ZplTextFile.Read(bytes).Text;
            return;
        }

        using var reader = new StreamReader(new MemoryStream(bytes));
        _document = LabelDocumentJson.Deserialize(reader.ReadToEnd());
        _generator = new ZplGenerator();
        _source = _generator.GeneratePreview(_document, 0);
        var index = new StringBuilder(_source);
        foreach (Element element in _document.Elements)
        {
            index.AppendLine().AppendLine(element.Name).Append(element switch
            {
                TextElement text => text.Text,
                BarcodeElement barcode => barcode.Data,
                QrCodeElement qr => qr.Data,
                DataMatrixElement matrix => matrix.Data,
                Pdf417Element pdf => pdf.Data,
                _ => "",
            });
        }

        SearchText = index.ToString();
    }

    public LibraryFile Inspect(string path, bool captured, CsvTable? table, CancellationToken cancellationToken)
    {
        if (_document is not { } document || _generator == null)
        {
            return Raw(path, _source, captured, table, cancellationToken);
        }

        var checks = new List<LibraryCheck>();
        IReadOnlyList<CsvRowResult> rows = table == null
            ? [new CsvRowResult(0, 0, [], LabelChecks.Run(document))]
            : CsvBatchEngine.ValidateAllRows(document, table, null, cancellationToken);
        foreach (CsvRowResult row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            checks.Add(row.Errors.Count != 0
                ? CsvFailure(row)
                : new(row.RecordIndex, 1, Findings(row.Findings, document, _source, _generator.LastElementSpans, false)));
        }

        var renderer = new LibraryRenderer();
        if (rows[0].Errors.Count == 0)
        {
            var now = DateTime.Now;
            string preview = new TemplateSubstitutor(document.Markers).Substitute(_source,
                inner => VariableValues.ForPreview(document, inner, now, table?.Rows[0].Values));
            RenderResult rendered = renderer.Render(preview, document.WidthMm, document.HeightMm,
                document.Dpmm, output: RenderOutput.Pixels);
            if (!rendered.HasImage || rendered.Errors.Count > 0)
            {
                checks[0] = checks[0] with
                {
                    Failure = rendered.Errors.Count > 0 ? string.Join(" ", rendered.Errors) : "No preview available.",
                };
            }
        }
        return new(path, SearchText, renderer.Thumbnail(), checks);
    }

    private static LibraryFile Raw(string path, string source, bool captured, CsvTable? table,
        CancellationToken cancellationToken)
    {
        int formats = CountFormats(source);
        if (formats > 100 || formats * (table?.Rows.Count ?? 1) > 2000)
        {
            throw new FormatException("Job exceeds 100 formats or 2,000 record and format combinations.");
        }

        var checks = new List<LibraryCheck>();
        var renderer = new LibraryRenderer();
        byte[] thumbnail = [];
        if (table == null)
        {
            CheckRecord(source, 0);
        }
        else
        {
            foreach (CsvRecord row in table.Rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var single = new CsvTable(table.Headers, [row], table.Delimiter);
                CsvBatchResult batch = CsvBatchEngine.BuildRawZplBatch(source, single);
                if (batch.Success) CheckRecord(batch.Zpl, row.RecordIndex);
                else checks.Add(CsvFailure(batch.RowResults[0]));
            }
        }
        return new(path, source, thumbnail, checks);

        void CheckRecord(string zpl, int record)
        {
            // Import the whole stream at each index. A setup block can supply the
            // dimensions, encoding or downloaded graphics used by a later format.
            for (int i = 0; i < formats; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var spans = new Dictionary<Guid, ZplLineRange>();
                ZplCheckResult result = ZplChecks.Inspect(zpl, 8, null, null, renderer, null,
                    i, captured || table != null, spans);
                if (thumbnail.Length == 0 && (result.ImportedDocument.Elements.Count != 0 || i == formats - 1))
                {
                    thumbnail = renderer.Thumbnail();
                }

                var findings = result.Findings.Where(f => i == 0 ||
                    f.Code is not (FindingCodes.ZplCommandUnsupported or FindingCodes.EncodingMismatch));
                checks.Add(new(record, i + 1, Findings(findings, result.ImportedDocument, zpl, spans, true)));
            }
        }
    }

    private static int CountFormats(string zpl)
    {
        int count = 0;
        bool open = false;
        foreach (ZplCommand command in ZplCommandReader.Read(zpl))
        {
            if (command.Code is not ("XA" or "XZ")) continue;
            if (open == (command.Code == "XA")) throw new FormatException("Unbalanced ^XA and ^XZ commands.");
            open = !open;
            if (open) count++;
        }
        if (count == 0 || open) throw new FormatException("No complete ^XA...^XZ job.");
        return count;
    }

    private static LibraryCheck CsvFailure(CsvRowResult row) =>
        new(row.RecordIndex, 0, [], string.Join(" ", row.Errors));

    private static List<LibraryFinding> Findings(IEnumerable<LabelFinding> findings,
        LabelDocument document, string source, IReadOnlyDictionary<Guid, ZplLineRange> spans, bool raw)
    {
        var result = new List<LibraryFinding>();
        foreach (LabelFinding finding in findings)
        {
            if (finding.Severity == FindingSeverity.Info) continue;
            string target = finding.ElementIds.Count == 0 ? finding.Message :
                string.Join(",", finding.ElementIds.Select(id => raw
                    ? document.Elements.First(e => e.Id == id).ZOrder.ToString()
                    : id.ToString()));
            Guid first = finding.ElementIds.FirstOrDefault();
            Element? element = document.Elements.FirstOrDefault(e => e.Id == first);
            string field = element == null ? "" : LabelChecks.ElementDisplayName(element);
            int? line = null;
            string excerpt = "";
            if (spans.TryGetValue(first, out ZplLineRange range))
            {
                line = range.StartLine;
                excerpt = source[range.StartOffset..Math.Min(range.EndOffset, range.StartOffset + 300)].Trim();
            }
            result.Add(new(finding.Code, finding.Severity, finding.Message, target, field, line, excerpt));
        }
        return result;
    }
}
