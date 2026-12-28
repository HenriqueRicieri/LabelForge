using System.Text;
using LabelForge.Core.Model;

namespace LabelForge.Core.Zpl;

/// <summary>The bytes a print run sends, and what they will produce.</summary>
/// <param name="Zpl">The complete job: one label block, or one per row of the web.</param>
/// <param name="Labels">How many labels the printer will produce, which on multi-across
/// stock can be more than the copies asked for: a row cannot be part printed.</param>
/// <param name="CountedByPrinter">True when the printer serializes the run itself (^SN).</param>
/// <param name="Warnings">Reasons a printer-side feature was not used, plus any cap
/// applied to the run. Empty on an ordinary job.</param>
public sealed record PrintJobResult(
    string Zpl,
    int Labels,
    bool CountedByPrinter,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Builds the exact ZPL a print run sends, which is not always a single label block.
///
/// A counter the printer can serialize stays one block plus ^PQ: the printer produces
/// every copy at full speed and we send one small job. A counter numbered here cannot,
/// because the number is baked into the field data, so the run becomes one ^XA block
/// per copy. That difference is why ^SN is preferred and why a fallback is worth
/// telling the user about rather than silently sending ten thousand blocks.
///
/// It is also where multi-across stock is applied. The design is one label and the ZPL
/// pane shows one label; how many of it sit side by side on the web is a fact about the
/// run, so the layout happens here and <see cref="ZplGenerator.Generate(LabelDocument)"/>
/// keeps producing the single label that parses back into the document it came from.
/// </summary>
public static class PrintJob
{
    /// <summary>Ceiling on a run expanded here, matching the copy count the designer
    /// accepts. A document that somehow carries more is built up to this and says so.</summary>
    public const int MaxSoftwareCopies = 9999;

    /// <summary>Text stamped in the corner when <c>draftTestMark</c> is enabled.</summary>
    public const string DraftTestMarkerText = "TEST";

    public static PrintJobResult Build(LabelDocument document, DateTime now) =>
        Build(document, now, draftTestMark: false);

    /// <param name="draftTestMark">When true, appends a small corner "TEST" stamp inside the
    /// printable area for this print job only, never mutating <paramref name="document"/>.</param>
    public static PrintJobResult Build(LabelDocument document, DateTime now, bool draftTestMark) =>
        Build(document, now, draftTestMark, new ZplGenerator());

    internal static PrintJobResult Build(
        LabelDocument document, DateTime now, bool draftTestMark, ZplGenerator generator)
    {
        ArgumentNullException.ThrowIfNull(document);

        LabelDocument source = document;
        if (draftTestMark)
        {
            source = document.ShallowCopy();
            source.Elements.Add(CreateDraftTestStamp(source));
        }

        int columns = AcrossLayout.Columns(source);
        var context = new GenerationContext { Now = now, Columns = columns };
        string single = generator.Generate(source, context);
        GenerationInfo info = generator.LastRun;
        int copies = Math.Max(1, source.Print.Copies);
        int rows = AcrossLayout.Rows(copies, columns);

        var warnings = new List<string>(info.Warnings);

        // A row is one pull of the media and cannot be part printed, so asking for 10 on
        // 3-across stock produces 12. Better said than discovered on the roll.
        int produced = CountLabels(source);
        if (produced > copies)
        {
            warnings.Add(
                $"{columns} across: {copies} copies takes {rows} rows and prints {produced} labels.");
        }

        // Every label identical, or the printer doing the counting: one block, ^PQ and
        // ^SN carry the run. The block already holds every column.
        if (!info.UsesSoftwareCounter || (copies == 1 && columns == 1))
        {
            return new PrintJobResult(single, produced, info.UsesPrinterCounter, warnings);
        }

        // The cut group rides ^PQ, and blocks that each hold different labels carry none,
        // so the printer never hears about it.
        if (source.Print.CutAfterLabels > 0)
        {
            warnings.Add(
                $"The cut after every {source.Print.CutAfterLabels} labels is not sent: a run "
                + "numbered by the PC is one block per label with no ^PQ, which is where the "
                + "cut group is stated.");
        }

        int builtRows = Math.Min(rows, MaxSoftwareCopies);
        if (builtRows < rows)
        {
            warnings.Add(
                $"Built the first {AcrossLayout.LabelsInRows(builtRows, columns)} of {produced} labels: a run numbered by the PC is capped at {MaxSoftwareCopies} blocks.");
        }

        var sb = new StringBuilder((int)Math.Min((long)single.Length * builtRows, 1 << 20));
        for (int row = 0; row < builtRows; row++)
        {
            sb.Append(generator.Generate(
                source,
                context with
                {
                    CopyIndex = row * columns,
                    EmitCopies = false,
                    IncludeGraphicDownloads = row == 0,
                    EmitStateReset = row == builtRows - 1,
                }));
            sb.Append('\n');
        }

        return new PrintJobResult(
            sb.ToString(),
            AcrossLayout.LabelsInRows(builtRows, columns),
            CountedByPrinter: false,
            warnings);
    }

    /// <summary>
    /// Builds a run with its markers filled by the values the preview shows: the label's
    /// samples, or the CSV record on show. Counters and clocks stay those of a real run.
    /// </summary>
    public static PrintJobResult BuildTest(
        LabelDocument document, DateTime now, IReadOnlyDictionary<string, string>? csvPreviewValues = null)
    {
        PrintJobResult job = Build(document, now, draftTestMark: true);
        return job with
        {
            Zpl = Templating.ZplTemplateFiller.Fill(
                job.Zpl,
                inner => Templating.VariableValues.ForPreview(document, inner, now, csvPreviewValues),
                document.Markers),
        };
    }

    /// <summary>How many labels a run of <paramref name="document"/> prints. On multi-across
    /// stock that is every label of the last row, wanted or not.</summary>
    public static int CountLabels(LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        int columns = AcrossLayout.Columns(document);
        return AcrossLayout.LabelsInRows(AcrossLayout.Rows(Math.Max(1, document.Print.Copies), columns), columns);
    }

    /// <summary>Creates the transient corner "TEST" stamp positioned safely inside the
    /// printable area of <paramref name="document"/>.</summary>
    public static TextElement CreateDraftTestStamp(LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        int dpmm = Math.Max(document.Dpmm, 1);
        int inset = Math.Max(Units.MmToDots(1.5, dpmm), 4);
        int height = Math.Clamp(Units.MmToDots(2.2, dpmm), 12, Math.Max(12, document.HeightDots / 4));
        int x = Math.Clamp(inset, 0, Math.Max(0, document.WidthDots - height * 2));
        int y = Math.Clamp(inset, 0, Math.Max(0, document.HeightDots - height));
        int nextZ = document.Elements.Count == 0 ? 0 : document.Elements.Max(e => e.ZOrder) + 1;

        return new TextElement
        {
            Name = "Test print stamp",
            Text = DraftTestMarkerText,
            Font = ZplFont.Scalable,
            FontHeightDots = height,
            X = x,
            Y = y,
            ZOrder = nextZ,
        };
    }
}
