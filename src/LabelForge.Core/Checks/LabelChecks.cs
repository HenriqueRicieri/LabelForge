using LabelForge.Core.Fields;
using LabelForge.Core.Model;
using LabelForge.Core.Printers;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;

namespace LabelForge.Core.Checks;

/// <summary>
/// Document-wide validation engine shared by the designer UI, Preflight panel, CLI batch
/// jobs, raw-ZPL checks and future MCP tools. Pure Core logic with zero UI dependencies.
/// </summary>
public static class LabelChecks
{
    /// <summary>Minimum text cap height in millimeters below which thermal print legibility
    /// degrades on typical 203-300 dpi media.</summary>
    public const double SmallTextThresholdMm = 1.5;

    /// <summary>Minimum clearance in millimeters from a die-cut edge before feed/registration
    /// drift risks clipping ink.</summary>
    public const double EdgeProximityThresholdMm = 1.0;

    /// <summary>Runs every applicable check on <paramref name="document"/> and returns
    /// structured findings in deterministic order (Errors, then Warnings, then Info within
    /// each category).</summary>
    public static IReadOnlyList<LabelFinding> Run(LabelDocument document, LabelCheckOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        options ??= new LabelCheckOptions();

        var findings = new List<LabelFinding>();
        var bounds = ElementBoundsCalculator.ForDocument(document);

        CollectBarcodeFindings(document, findings);
        CollectGs1Findings(document, findings);
        CollectQuietZoneFindings(document, findings);
        CollectEncodingFindings(document, findings);
        CollectMalformedMarkerFindings(document, findings);
        CollectUnknownFieldFindings(document, options.FieldCatalog, findings);
        CollectPlacementFindings(document, bounds, options.IncludeAdvisoryChecks, findings);
        if (options.IncludeAdvisoryChecks)
        {
            CollectSmallTextFindings(document, findings);
        }

        CollectPrinterFindings(document, options.PrinterProfile, findings);
        return findings;
    }

    /// <summary>Runs only the fast barcode-data validation check, used mid-gesture to
    /// diagnose a failed render without scanning quiet zones or catalogs.</summary>
    public static IReadOnlyList<LabelFinding> RunBarcodeDataOnly(LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var findings = new List<LabelFinding>();
        CollectBarcodeFindings(document, findings);
        return findings;
    }

    /// <summary>Formats the designer's single-line validation summary (barcode data, GS1 and
    /// quiet zones) identically to the historic status line.</summary>
    public static string FormatValidationSummary(IEnumerable<LabelFinding> findings)
    {
        ArgumentNullException.ThrowIfNull(findings);
        string[] problems = findings
            .Where(f => f.Code is FindingCodes.BarcodeData
                or FindingCodes.Gs1Structure
                or FindingCodes.QuietZoneCrowded
                or FindingCodes.QuietZoneOffLabel
                or FindingCodes.EncodingUnencodable
                or FindingCodes.MarkerMalformed)
            .Select(f => f.Message)
            .ToArray();

        return problems.Length switch
        {
            0 => string.Empty,
            1 => problems[0],
            _ => $"{problems.Length} things need attention: {string.Join("; ", problems)}",
        };
    }

    /// <summary>Formats unknown-field findings into the designer's single-line warning.</summary>
    public static string FormatUnknownFieldSummary(LabelDocument document, FieldCatalog? catalog)
    {
        ArgumentNullException.ThrowIfNull(document);
        IReadOnlyList<UnknownField> unknown = UnknownFieldCheck.Check(document, catalog);
        if (unknown.Count == 0)
        {
            return string.Empty;
        }

        string catalogName = $"'{catalog?.Name}'";
        return unknown.Count == 1
            ? $"{Describe(unknown[0])} is not in {catalogName}, so it will print as written instead of being filled in."
            : $"{unknown.Count} markers are not in {catalogName}, so they will print as written instead of being filled in: "
              + string.Join(", ", unknown.Select(Describe));

        static string Describe(UnknownField field) =>
            field.Suggestion is null
                ? $"'{field.Name}'"
                : $"'{field.Name}' (did you mean {field.Suggestion}?)";
    }

    /// <summary>Formats placement findings (outside, clipped, suppressed) into the designer's
    /// single-line placement summary.</summary>
    public static string FormatPlacementSummary(
        IReadOnlyList<(Element Element, PlacementStatus Status)> offLabel)
    {
        ArgumentNullException.ThrowIfNull(offLabel);

        var outside = offLabel.Where(t => t.Status == PlacementStatus.NotPrintable).ToList();
        var clipped = offLabel.Where(t => t.Status == PlacementStatus.Clipped).ToList();
        var suppressed = offLabel.Where(t => t.Status == PlacementStatus.Suppressed).ToList();

        var parts = new List<string>(3);
        if (outside.Count == 1)
        {
            parts.Add($"'{ElementDisplayName(outside[0].Element)}' is outside the label and will not print");
        }
        else if (outside.Count > 1)
        {
            parts.Add($"{outside.Count} elements are outside the label and will not print");
        }

        if (clipped.Count == 1)
        {
            parts.Add($"'{ElementDisplayName(clipped[0].Element)}' extends past the label edge and will be clipped");
        }
        else if (clipped.Count > 1)
        {
            parts.Add($"{clipped.Count} elements extend past the label edge and will be clipped");
        }

        if (suppressed.Count == 1)
        {
            parts.Add($"'{ElementDisplayName(suppressed[0].Element)}' is set not to print");
        }
        else if (suppressed.Count > 1)
        {
            parts.Add($"{suppressed.Count} elements are set not to print");
        }

        return string.Join("; ", parts);
    }

    /// <summary>Human-readable element label used consistently across warnings, outlines and
    /// Preflight rows. White shapes announce themselves because they paint stock clear.</summary>
    public static string ElementDisplayName(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return !string.IsNullOrEmpty(element.Name)
            ? element.Name
            : element switch
            {
                TextElement => "Text",
                BarcodeElement => "Barcode",
                QrCodeElement => "QR code",
                DataMatrixElement => "Data Matrix",
                Pdf417Element => "PDF417",
                ImageElement => "Image",
                LineElement { IsWhite: true } => "White line",
                LineElement => "Line",
                BoxElement { IsWhite: true } => "White box",
                BoxElement => "Box",
                EllipseElement { IsWhite: true } => "White ellipse",
                EllipseElement e when e.WidthDots == e.HeightDots => "Circle",
                EllipseElement => "Ellipse",
                DiagonalLineElement { IsWhite: true } => "White diagonal",
                DiagonalLineElement => "Diagonal line",
                _ => "Element",
            };
    }

    private static void CollectBarcodeFindings(LabelDocument document, List<LabelFinding> findings)
    {
        foreach (BarcodeElement barcode in document.Elements.OfType<BarcodeElement>().Where(b => b.IsVisible))
        {
            if (BarcodeValidator.Validate(barcode, document.Markers) is { } warning)
            {
                string name = string.IsNullOrEmpty(barcode.Name) ? barcode.Symbology.ToString() : barcode.Name;
                findings.Add(new LabelFinding(
                    FindingCodes.BarcodeData,
                    FindingSeverity.Error,
                    [barcode.Id],
                    $"Barcode '{name}': {warning}"));
            }
        }
    }

    private static void CollectGs1Findings(LabelDocument document, List<LabelFinding> findings)
    {
        foreach (BarcodeElement barcode in document.Elements
                     .OfType<BarcodeElement>()
                     .Where(b => b.IsVisible &&
                                 b.Symbology == BarcodeSymbology.Code128 &&
                                 Gs1Payload.IsGs1(b.Data)))
        {
            foreach (string problem in Gs1Payload.Read(barcode.Data).Problems)
            {
                findings.Add(new LabelFinding(
                    FindingCodes.Gs1Structure,
                    FindingSeverity.Warning,
                    [barcode.Id],
                    $"GS1 barcode '{ElementDisplayName(barcode)}': {problem}"));
            }
        }

        foreach (DataMatrixElement dm in document.Elements
                     .OfType<DataMatrixElement>()
                     .Where(d => d.IsVisible && d.IsGs1))
        {
            Gs1Reading reading = Gs1Payload.ReadDataMatrix(dm.Data, Gs1Payload.DataMatrixEscape, document.Markers);
            foreach (string problem in reading.Problems)
            {
                findings.Add(new LabelFinding(
                    FindingCodes.Gs1Structure,
                    FindingSeverity.Warning,
                    [dm.Id],
                    $"GS1 DataMatrix '{ElementDisplayName(dm)}': {problem}"));
            }
        }

        foreach (QrCodeElement qr in document.Elements
                     .OfType<QrCodeElement>()
                     .Where(q => q.IsVisible && Gs1DigitalLink.TryParse(q.Data, out _, document.Markers)))
        {
            if (Gs1DigitalLink.TryParse(qr.Data, out Gs1DigitalLinkReading? dl, document.Markers) && dl is not null)
            {
                foreach (string problem in dl.Problems)
                {
                    findings.Add(new LabelFinding(
                        FindingCodes.Gs1Structure,
                        FindingSeverity.Warning,
                        [qr.Id],
                        $"GS1 Digital Link QR '{ElementDisplayName(qr)}': {problem}"));
                }
            }
        }
    }

    private static void CollectQuietZoneFindings(LabelDocument document, List<LabelFinding> findings)
    {
        foreach (var group in QuietZoneChecker.Check(document).GroupBy(f => f.Code))
        {
            string name = ElementDisplayName(group.Key);
            Element[] intruderElements = group
                .Where(f => f.Intruder is not null)
                .Select(f => f.Intruder!)
                .Distinct()
                .ToArray();

            if (intruderElements.Length > 0)
            {
                string[] intruderNames = intruderElements
                    .Select(ElementDisplayName)
                    .Distinct()
                    .ToArray();
                Guid[] ids = [group.Key.Id, .. intruderElements.Select(e => e.Id)];
                findings.Add(new LabelFinding(
                    FindingCodes.QuietZoneCrowded,
                    FindingSeverity.Warning,
                    ids,
                    $"Quiet zone of '{name}' is crowded by {string.Join(", ", intruderNames.Select(i => $"'{i}'"))}: "
                    + "a scanner needs that margin blank to find the symbol."));
            }

            if (group.Any(f => f.Intruder is null))
            {
                findings.Add(new LabelFinding(
                    FindingCodes.QuietZoneOffLabel,
                    FindingSeverity.Warning,
                    [group.Key.Id],
                    $"Quiet zone of '{name}' runs off the label: move it in so the blank "
                    + "margin fits on the stock."));
            }
        }
    }

    private static void CollectEncodingFindings(LabelDocument document, List<LabelFinding> findings)
    {
        if (document.TextEncoding != TextEncodingMode.Legacy850)
        {
            return;
        }

        foreach (Element element in document.Elements.Where(e => e.IsVisible && !e.DoNotPrint))
        {
            string? content = element switch
            {
                TextElement t => t.Text,
                BarcodeElement b => b.Data,
                QrCodeElement q => q.Data,
                DataMatrixElement dm => dm.Data,
                Pdf417Element p => p.Data,
                _ => null,
            };

            if (string.IsNullOrEmpty(content))
            {
                continue;
            }

            IReadOnlyList<char> badChars = ZplCodePage.FindUnencodableCp850(content, document.Markers);
            if (badChars.Count == 0)
            {
                continue;
            }

            string listed = string.Join(", ", badChars.Take(6).Select(c => FormattableString.Invariant($"'{c}' (U+{(int)c:X4})")));
            findings.Add(new LabelFinding(
                FindingCodes.EncodingUnencodable,
                FindingSeverity.Error,
                [element.Id],
                $"'{ElementDisplayName(element)}' has character(s) not available in Legacy CP850: {listed}."));
        }
    }

    private static void CollectMalformedMarkerFindings(LabelDocument document, List<LabelFinding> findings)
    {
        MarkerSyntax syntax = document.Markers;
        if (!syntax.IsValid)
        {
            return;
        }

        foreach (Element element in document.Elements.Where(e => e.IsVisible && !e.DoNotPrint))
        {
            string? content = element switch
            {
                TextElement t => t.Text,
                BarcodeElement b => b.Data,
                QrCodeElement q => q.Data,
                DataMatrixElement dm => dm.Data,
                Pdf417Element p => p.Data,
                _ => null,
            };

            if (string.IsNullOrEmpty(content))
            {
                continue;
            }

            TemplateSegment[] segments = TemplateScanner.Scan(content, syntax).ToArray();
            for (int i = 0; i < segments.Length; i++)
            {
                if (segments[i].Kind != TemplateSegmentKind.Literal)
                {
                    continue;
                }

                string literal = segments[i].Text;
                int openIdx = literal.IndexOf(syntax.Open, StringComparison.Ordinal);
                int closeIdx = literal.IndexOf(syntax.Close, StringComparison.Ordinal);
                if (openIdx < 0 && closeIdx < 0)
                {
                    continue;
                }

                string name = ElementDisplayName(element);
                if (i > 0 &&
                    segments[i - 1].Kind is TemplateSegmentKind.Variable or TemplateSegmentKind.FunctionCall &&
                    literal.Length > 1 &&
                    literal[0] == syntax.ModifierSeparator &&
                    closeIdx > 1)
                {
                    string misplacedModifier = literal[..closeIdx];
                    string written = segments[i - 1].Text + literal[..(closeIdx + syntax.Close.Length)];
                    string fixedMarker = syntax.Open + segments[i - 1].Inner + misplacedModifier + syntax.Close;
                    findings.Add(new LabelFinding(
                        FindingCodes.MarkerMalformed,
                        FindingSeverity.Warning,
                        [element.Id],
                        $"'{name}' has a modifier outside its marker ('{written}'): write '{fixedMarker}' instead."));
                    break;
                }

                string delimiter = openIdx >= 0 ? syntax.Open : syntax.Close;
                findings.Add(new LabelFinding(
                    FindingCodes.MarkerMalformed,
                    FindingSeverity.Warning,
                    [element.Id],
                    $"'{name}' has an unmatched marker delimiter ('{delimiter}') that will print literally."));
                break;
            }
        }
    }

    private static void CollectUnknownFieldFindings(
        LabelDocument document, FieldCatalog? catalog, List<LabelFinding> findings)
    {
        IReadOnlyList<UnknownField> unknown = UnknownFieldCheck.Check(document, catalog);
        if (unknown.Count == 0 || catalog is null)
        {
            return;
        }

        foreach (UnknownField field in unknown)
        {
            Guid[] elementIds = FindElementsUsingMarker(document, field.Name);
            string suffix = field.Suggestion is null
                ? string.Empty
                : $" (did you mean {field.Suggestion}?)";
            findings.Add(new LabelFinding(
                FindingCodes.FieldUnknown,
                FindingSeverity.Warning,
                elementIds,
                $"'{field.Name}'{suffix} is not in '{catalog.Name}', so it will print as written instead of being filled in."));
        }
    }

    private static void CollectPlacementFindings(
        LabelDocument document,
        ElementBoundsCalculator boundsCalculator,
        bool includeAdvisoryChecks,
        List<LabelFinding> findings)
    {
        int edgeMarginDots = Units.MmToDots(EdgeProximityThresholdMm, Math.Max(document.Dpmm, 1));
        int labelWidth = document.WidthDots;
        int labelHeight = document.HeightDots;

        foreach (Element element in document.Elements.Where(e => e.IsVisible))
        {
            DotRect box = boundsCalculator.GetBounds(element);
            PlacementStatus status = ElementPlacement.Classify(element, box, document);
            switch (status)
            {
                case PlacementStatus.NotPrintable:
                    findings.Add(new LabelFinding(
                        FindingCodes.PlacementOffLabel,
                        FindingSeverity.Warning,
                        [element.Id],
                        $"'{ElementDisplayName(element)}' is outside the label and will not print."));
                    break;
                case PlacementStatus.Clipped:
                    findings.Add(new LabelFinding(
                        FindingCodes.PlacementClipped,
                        FindingSeverity.Warning,
                        [element.Id],
                        $"'{ElementDisplayName(element)}' extends past the label edge and will be clipped."));
                    break;
                case PlacementStatus.Suppressed:
                    findings.Add(new LabelFinding(
                        FindingCodes.PlacementSuppressed,
                        FindingSeverity.Info,
                        [element.Id],
                        $"'{ElementDisplayName(element)}' is set not to print."));
                    break;
                case PlacementStatus.Inside when includeAdvisoryChecks && edgeMarginDots > 0:
                    // Skip hollow outer frame borders that intentionally sit along the perimeter.
                    if (element is BoxElement b &&
                        b.ThicknessDots < Math.Min(b.WidthDots, b.HeightDots) / 2 &&
                        box.Width >= labelWidth * 0.85 && box.Height >= labelHeight * 0.85)
                    {
                        break;
                    }

                    bool nearLeft = box.X < edgeMarginDots;
                    bool nearTop = box.Y < edgeMarginDots;
                    bool nearRight = labelWidth - (box.X + box.Width) < edgeMarginDots;
                    bool nearBottom = !document.IsContinuous && labelHeight - (box.Y + box.Height) < edgeMarginDots;
                    if (nearLeft || nearTop || nearRight || nearBottom)
                    {
                        findings.Add(new LabelFinding(
                            FindingCodes.PlacementEdge,
                            FindingSeverity.Info,
                            [element.Id],
                            FormattableString.Invariant(
                                $"'{ElementDisplayName(element)}' is within {EdgeProximityThresholdMm:0.#} mm of the label edge.")));
                    }
                    break;
            }
        }
    }

    private static void CollectSmallTextFindings(LabelDocument document, List<LabelFinding> findings)
    {
        if (document.Dpmm <= 0)
        {
            return;
        }

        foreach (TextElement text in document.Elements.OfType<TextElement>().Where(t => t.IsVisible && !t.DoNotPrint))
        {
            if (string.IsNullOrWhiteSpace(text.Text))
            {
                continue;
            }

            int heightDots = ZplFont.IsScalable(text.Font)
                ? text.FontHeightDots
                : ZplFont.Cell(text.Font, document.Dpmm) is { } cell
                    ? Math.Clamp(text.FontHeightDots / Math.Max(cell.HeightDots, 1), 1, ZplFont.MaxMagnification) * cell.HeightDots
                    : text.FontHeightDots;

            double heightMm = heightDots / (double)document.Dpmm;
            if (heightMm > 0 && heightMm < SmallTextThresholdMm)
            {
                findings.Add(new LabelFinding(
                    FindingCodes.TextSmall,
                    FindingSeverity.Info,
                    [text.Id],
                    FormattableString.Invariant(
                        $"Text '{ElementDisplayName(text)}' is {heightMm:0.##} mm tall (under {SmallTextThresholdMm:0.#} mm) and may be hard to read.")));
            }
        }
    }

    private static void CollectPrinterFindings(
        LabelDocument document, PrinterProfile? printer, List<LabelFinding> findings)
    {
        if (printer is null || printer.IsAny)
        {
            return;
        }

        if (document.Dpmm != printer.Dpmm)
        {
            findings.Add(new LabelFinding(
                FindingCodes.PrinterDensity,
                FindingSeverity.Warning,
                [],
                $"Label density ({document.Dpmm} dpmm) differs from the printer ({printer.Dpmm} dpmm)"));
        }

        double webMm = document.WebWidthMm;
        if (webMm > printer.MaxPrintWidthMm)
        {
            int columns = AcrossLayout.Columns(document);
            string message = columns > 1
                ? FormattableString.Invariant(
                    $"Web width {webMm / 10:0.###} cm ({columns} across) exceeds the print head ({printer.MaxPrintWidthMm / 10:0.###} cm)")
                : FormattableString.Invariant(
                    $"Label width {webMm / 10:0.###} cm exceeds the print head ({printer.MaxPrintWidthMm / 10:0.###} cm)");
            findings.Add(new LabelFinding(
                FindingCodes.PrinterHeadWidth,
                FindingSeverity.Warning,
                [],
                message));
        }

        findings.AddRange(FirmwareRules.CheckDocument(document, printer));
    }

    private static Guid[] FindElementsUsingMarker(LabelDocument document, string markerName)
    {
        var ids = new List<Guid>();
        foreach (Element element in document.Elements)
        {
            string? content = element switch
            {
                TextElement t => t.Text,
                BarcodeElement b => b.Data,
                QrCodeElement q => q.Data,
                DataMatrixElement dm => dm.Data,
                Pdf417Element p => p.Data,
                _ => null,
            };

            if (string.IsNullOrEmpty(content))
            {
                continue;
            }

            foreach (TemplateSegment segment in TemplateScanner.Scan(content, document.Markers))
            {
                if (segment.Kind != TemplateSegmentKind.Variable)
                {
                    continue;
                }

                int at = segment.Inner.IndexOf('@');
                string name = (at < 0 ? segment.Inner : segment.Inner[..at]).Trim();
                if (string.Equals(name, markerName, StringComparison.OrdinalIgnoreCase))
                {
                    ids.Add(element.Id);
                    break;
                }
            }
        }

        return ids.ToArray();
    }
}
