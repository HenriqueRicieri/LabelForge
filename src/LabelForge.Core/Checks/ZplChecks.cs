using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;

namespace LabelForge.Core.Checks;

/// <summary>Combined diagnostics for a raw ZPL string: import fidelity, offline renderer
/// errors and command support, inferred dimensions, and document-level checks.</summary>
public sealed record ZplCheckResult(
    IReadOnlyList<LabelFinding> Findings,
    LabelDocument ImportedDocument,
    double WidthMm,
    double HeightMm,
    bool MeasuredSize,
    int LabelCount);

/// <summary>
/// Single-entry check for raw ZPL text, combining <see cref="ZplDocumentImport"/>,
/// <see cref="IZplRenderer"/> / <see cref="ZplCommandDiagnostics"/>, and
/// <see cref="LabelChecks"/>.
/// </summary>
public static class ZplChecks
{
    public static ZplCheckResult Run(
        string zpl,
        int dpmm = 8,
        double? widthMm = null,
        double? heightMm = null,
        IZplRenderer? renderer = null,
        LabelCheckOptions? options = null) =>
        Inspect(zpl, dpmm, widthMm, heightMm, renderer, options, -1, false, null);

    internal static ZplCheckResult Inspect(
        string zpl, int dpmm, double? widthMm, double? heightMm, IZplRenderer? renderer,
        LabelCheckOptions? options, int labelIndex, bool prepared, Dictionary<Guid, ZplLineRange>? sources)
    {
        ArgumentNullException.ThrowIfNull(zpl);
        if (dpmm <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dpmm), "dpmm must be positive.");
        }

        var findings = new List<LabelFinding>();
        ZplDocumentImportResult import = ZplDocumentImport.FromZpl(zpl, dpmm, labelIndex, null, sources);
        LabelDocument document = import.Document;

        foreach (string warning in import.Warnings)
        {
            findings.Add(new LabelFinding(
                FindingCodes.ZplImportLoss,
                FindingSeverity.Warning,
                [],
                warning));
        }

        bool measuredSize = import.MeasuredSize is not null;
        if (import.MeasuredSize is { } measuredNote)
        {
            findings.Add(new LabelFinding(
                FindingCodes.ZplMeasuredSize,
                FindingSeverity.Info,
                [],
                measuredNote));
        }

        int printed = ZplSizeScanner.PrintedLabelsBefore(zpl, import.SelectedIndex);
        ZplLabelSize scanned = ZplSizeScanner.ForLabel(zpl, printed);
        double effectiveWidthMm = widthMm
            ?? (scanned.PrintWidthDots is int pw && pw > 0 ? pw / (double)dpmm : document.WidthMm);
        double effectiveHeightMm = heightMm
            ?? (scanned.LabelLengthDots is int ll && ll > 0 ? ll / (double)dpmm : document.HeightMm);

        IZplRenderer activeRenderer = renderer ?? new BinaryKitsRenderer();
        string previewZpl = prepared ? zpl : new TemplateSubstitutor().Substitute(zpl);
        RenderResult rendered = activeRenderer.Render(
            previewZpl,
            effectiveWidthMm,
            effectiveHeightMm,
            dpmm,
            printed,
            RenderOutput.Pixels);

        foreach (string error in rendered.Errors)
        {
            findings.Add(new LabelFinding(
                FindingCodes.ZplRenderError,
                FindingSeverity.Error,
                [],
                error));
        }

        ZplCommandSummary commands = ZplCommandDiagnostics.Classify(rendered.UnknownCommands);
        foreach (string unsupported in commands.Unsupported)
        {
            findings.Add(new LabelFinding(
                FindingCodes.ZplCommandUnsupported,
                FindingSeverity.Warning,
                [],
                $"Unsupported ZPL command: {unsupported}"));
        }

        foreach (string previewGap in commands.NotDrawnInPreview)
        {
            findings.Add(new LabelFinding(
                FindingCodes.ZplPreviewGap,
                FindingSeverity.Info,
                [],
                $"Command not drawn by offline preview: {previewGap}"));
        }

        foreach (ZplEncodingIssue issue in ZplEncodingChecks.Find(zpl))
        {
            findings.Add(new LabelFinding(
                FindingCodes.EncodingMismatch,
                FindingSeverity.Warning,
                [],
                issue.Describe()));
        }

        findings.AddRange(LabelChecks.Run(document, options));

        return new ZplCheckResult(
            findings,
            document,
            effectiveWidthMm,
            effectiveHeightMm,
            measuredSize,
            Math.Max(import.LabelCount, rendered.LabelCount));
    }
}
