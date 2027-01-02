namespace LabelForge.Core.Model;

/// <summary>An axis-aligned rectangle in printer dots.</summary>
public readonly record struct DotRect(int X, int Y, int Width, int Height)
{
    public bool Contains(int x, int y) =>
        x >= X && x < X + Width && y >= Y && y < Y + Height;

    public bool Intersects(DotRect other) =>
        X < other.X + other.Width && other.X < X + Width &&
        Y < other.Y + other.Height && other.Y < Y + Height;
}

/// <summary>
/// Computes the approximate footprint of an element in dot space. Used by the
/// designer canvas for hit-testing and selection outlines only; the rendered
/// bitmap remains the visual truth (WYSIWYG rule). Text and barcode widths are
/// heuristics; they are refined as the designer matures.
/// </summary>
public sealed class ElementBoundsCalculator : IElementVisitor
{
    private readonly Func<string, string>? _resolveContent;
    private readonly int _dpmm;
    private DotRect _result;

    /// <param name="resolveContent">Turns stored text into what prints.</param>
    /// <param name="dpmm">The printhead density. It matters only to the OCR fonts, the two
    /// whose cell is a different number of dots at 300 dpi.</param>
    public ElementBoundsCalculator(Func<string, string>? resolveContent = null, int dpmm = 8)
    {
        _resolveContent = resolveContent;
        _dpmm = dpmm;
    }

    /// <summary>Creates a bounds calculator that resolves template markers against the
    /// document's preview samples, counters, clocks, modifiers, and optional CSV record so
    /// selection outlines, snapping, alignment, and placement checks match the rendered
    /// preview rather than raw <c>##MARKER##</c> text.</summary>
    public static ElementBoundsCalculator ForDocument(
        LabelDocument document,
        IReadOnlyDictionary<string, string>? csvPreviewValues = null,
        DateTime? now = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        MarkerSyntax syntax = document.Markers;
        if (!syntax.IsValid)
        {
            return new ElementBoundsCalculator(dpmm: document.Dpmm);
        }

        var substitutor = new Templating.TemplateSubstitutor(syntax);
        DateTime timestamp = now ?? DateTime.Now;
        return new ElementBoundsCalculator(raw =>
            raw.Contains(syntax.Open, StringComparison.Ordinal)
                ? substitutor.Substitute(
                    raw,
                    inner => Templating.VariableValues.ForPreview(document, inner, timestamp, csvPreviewValues))
                : raw, document.Dpmm);
    }

    private string Resolve(string raw) => _resolveContent is null ? raw : _resolveContent(raw);

    public DotRect GetBounds(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);

        DotRect local = GetLocalBounds(element);
        (int x, int y) = FieldTypeset.DrawnTopLeft(element, local, _dpmm);

        // A barcode is the one element that draws outside the box its origin names, and
        // what it draws there turns with the field. Everything else keeps the swap below,
        // whose whole footprint starts at the origin either way.
        DotRect drawn = element is BarcodeElement barcode
            ? Turn(WithSideDigits(barcode, local), local with { Height = barcode.HeightDots },
                barcode.Orientation)
            : Swap(element, local);

        return drawn with { X = drawn.X + x, Y = drawn.Y + y };
    }

    /// <summary>
    /// The drawn box without the digits EAN-13 and UPC-A print outside their guard bars;
    /// the same as <see cref="GetBounds"/> for everything else. What a quiet zone is
    /// measured from, since those digits sit inside the zone by the standard.
    /// </summary>
    public DotRect GetSymbolBounds(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (element is not BarcodeElement barcode)
        {
            return GetBounds(element);
        }

        DotRect local = GetLocalBounds(barcode);
        (int x, int y) = FieldTypeset.DrawnTopLeft(barcode, local, _dpmm);
        DotRect drawn = Turn(local, local with { Height = barcode.HeightDots }, barcode.Orientation);
        return drawn with { X = drawn.X + x, Y = drawn.Y + y };
    }

    /// <summary>
    /// The barcode's drawn box: the symbol, the interpretation line already under it, and
    /// the digit EAN-13 and UPC-A print outside their guard bars.
    ///
    /// Kept out of the local bounds deliberately. That box is what the resizer counts
    /// modules in and what a `^FT` anchor is measured from, and neither of those is about a
    /// digit printed outside the symbol: including it would have a resize gesture reading
    /// 108 modules where an EAN-13 has 95.
    /// </summary>
    private static DotRect WithSideDigits(BarcodeElement element, DotRect local)
    {
        int leading = BarcodeInterpretation.LeadingDigitDots(element);
        int trailing = BarcodeInterpretation.TrailingDigitDots(element);
        return local with
        {
            X = local.X - leading,
            Width = local.Width + leading + trailing,
        };
    }

    /// <summary>
    /// Turns a field's drawn box about the box its origin names, which the printer keeps
    /// pinned at the origin in every orientation (measured: a barcode's bars start on the
    /// field origin and grow right and down at 0, 90, 180 and 270 alike).
    ///
    /// So anything drawn outside that box travels: measured, a barcode's interpretation
    /// line sits below the bars at 0 degrees, to their LEFT at 90, ABOVE them at 180 and to
    /// their right at 270. The width/height swap this replaces kept every appendage where
    /// an upright field puts it, so a rotated barcode's box claimed 21 dots on the side
    /// opposite the ink and missed the side the ink was on.
    /// </summary>
    private static DotRect Turn(DotRect drawn, DotRect anchor, Orientation orientation) =>
        orientation switch
        {
            Orientation.Rotated90 => new DotRect(
                anchor.Height - (drawn.Y + drawn.Height), drawn.X, drawn.Height, drawn.Width),
            Orientation.Rotated180 => new DotRect(
                anchor.Width - (drawn.X + drawn.Width),
                anchor.Height - (drawn.Y + drawn.Height),
                drawn.Width,
                drawn.Height),
            Orientation.Rotated270 => new DotRect(
                drawn.Y, anchor.Width - (drawn.X + drawn.Width), drawn.Height, drawn.Width),
            _ => drawn,
        };

    /// <summary>
    /// ZPL rotates fields around the origin; approximating the rotated footprint as a
    /// width/height swap at the same origin is close enough for selection, and exact for
    /// every element whose whole footprint starts there.
    ///
    /// Only for the fields it rotates, though. The graphic primitives take no orientation
    /// argument at all, so swapping their sides described a shape the ink never took: a 200
    /// by 100 box set to 90 degrees drew 200 by 100 and measured 100 by 200, which is a
    /// selection outline, a snap target and a measured label length all wrong at once.
    /// See FieldRotation.
    /// </summary>
    private static DotRect Swap(Element element, DotRect local) =>
        FieldRotation.Applies(element) &&
        element.Orientation is Orientation.Rotated90 or Orientation.Rotated270
            ? local with { Width = local.Height, Height = local.Width }
            : local;

    /// <summary>The footprint before orientation is applied. Used by resize logic,
    /// which reasons about the element's intrinsic width (e.g. barcode modules).</summary>
    public DotRect GetUnrotatedBounds(Element element)
    {
        DotRect local = GetLocalBounds(element);
        (int x, int y) = FieldTypeset.DrawnTopLeft(element, local, _dpmm);
        return local with { X = local.X + x, Y = local.Y + y };
    }

    /// <summary>
    /// The footprint measured from the field's own origin rather than from the label's,
    /// so it is the element's size and nothing about where it sits.
    ///
    /// Separate from <see cref="GetUnrotatedBounds"/> because placing a field can need
    /// its size first: a `^FT` origin is the field's bottom-left, so working out which
    /// dot its top-left lands on means knowing how tall and wide it is.
    /// <see cref="FieldTypeset"/> asks for this one, and asking for the placed bounds
    /// there would be circular.
    /// </summary>
    public DotRect GetLocalBounds(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.Accept(this);
        return _result;
    }

    public void Visit(TextElement element)
    {
        // Font 0 is proportional, so its width comes from the characters rather than from
        // a count of them; TextMetrics holds the measured advances. The bitmapped fonts
        // are the opposite: fixed pitch, so their width is arithmetic on the count, and
        // ZplFont holds the manual's cells (confirmed against Labelary to the dot).
        //
        // The height stays the font size rather than the ink. The ink is 0.74 of it for
        // capitals and 0.94 once a descender appears, so a box that hugged one string
        // would jump the moment someone typed a "g". The font size is the line the field
        // occupies, and it is the stable answer.
        int naturalWidth = Math.Max(TextMetrics.WidthDots(element, Resolve(element.Text), _dpmm), 1);

        if (!element.IsBlock)
        {
            _result = new DotRect(0, 0, naturalWidth, element.FontHeightDots);
            return;
        }

        // A block's width is declared rather than guessed, which is the one text
        // footprint here that is not a heuristic. The line count still is: it comes from
        // the same average advance, capped by what the block is allowed to print.
        int lines = Math.Clamp(
            (int)Math.Ceiling((double)naturalWidth / Math.Max(element.BlockWidthDots, 1)),
            1,
            Math.Max(element.BlockMaxLines, 1));
        int height = lines * element.FontHeightDots
                     + Math.Max(lines - 1, 0) * element.BlockLineSpacingDots;

        _result = new DotRect(
            0, 0, element.BlockWidthDots, Math.Max(height, element.FontHeightDots));
    }

    public void Visit(BarcodeElement element)
    {
        // Measured against the rendered ink, exactly, for every case tried. The quiet
        // zone is deliberately not in here: it is blank stock rather than symbol, it
        // belongs on both sides rather than only after the last bar, and QuietZone is
        // where it lives now.
        // Interleaved 2 of 5 is the odd one out and has to be worked out in dots rather
        // than in modules, because its wide bar is floor(ratio * module) dots and so is
        // not a whole number of them. Interleaved2of5 also knows the digits the printer
        // encodes, which are not always the digits typed.
        string data = Resolve(element.Data);
        if (element.Symbology == BarcodeSymbology.Interleaved2of5)
        {
            _result = new DotRect(
                0,
                0,
                Interleaved2of5.WidthDots(element, data),
                element.HeightDots + BarcodeInterpretation.HeightDots(element));
            return;
        }

        int modules = element.Symbology switch
        {
            // EAN-13 and UPC-A are fixed-width: 95 modules whatever the data.
            BarcodeSymbology.Ean13 or BarcodeSymbology.UpcA => 95,

            // Code 39: 3 wide and 6 narrow elements plus an inter-character gap, for the
            // data plus the start and stop characters. The last gap is not printed.
            BarcodeSymbology.Code39 => (int)Math.Ceiling(
                (3 * element.WideBarRatio + 7) * (data.Length + 2)) - 1,

            // Code 128: start + one symbol per character + checksum + stop(13). Digits
            // are NOT paired on their own: that needs subset C, and neither the offline
            // renderer nor a printer in ^BC's default mode switches to it unasked. The
            // data can ask, though, and a GS1 payload always does, so the symbol count
            // is worked out by Code128Encoding rather than assumed from the length.
            _ => Zpl.Code128Encoding.WidthModules(data),
        };

        // The interpretation line is the one part of a barcode's footprint that is not the
        // symbol, and it scales with the module rather than being a fixed strip; see
        // BarcodeInterpretation. What it does NOT cover is the leading digit EAN-13 and
        // UPC-A print outside their own guard bars, which is B4a.
        int height = element.HeightDots + BarcodeInterpretation.HeightDots(element);
        _result = new DotRect(0, 0, modules * element.ModuleWidthDots, height);
    }

    public void Visit(QrCodeElement element)
    {
        // The version the renderer's own encoder picks for this data and level.
        int modules = QrSymbol.Modules(Resolve(element.Data), element.ErrorCorrection);
        int side = modules * Math.Max(element.Magnification, 1);

        // BinaryKits' QR drawer paints 10 dots below the field origin. A fixed number of
        // dots rather than a number of modules: measured across magnifications 2, 4 and 8
        // and across symbol versions it never moved, so it is scaled by nothing.
        _result = new DotRect(0, 10, side, side);
    }

    public void Visit(DataMatrixElement element)
    {
        // Square ECC 200 symbols by the codewords they hold, 10x10 through 52x52.
        ReadOnlySpan<(int Modules, int Codewords)> sizes =
        [
            (10, 3), (12, 5), (14, 8), (16, 12), (18, 18), (20, 22), (22, 30),
            (24, 36), (26, 44), (32, 62), (36, 86), (40, 114), (44, 144), (48, 174), (52, 204),
        ];

        // Codewords, not characters. ECC 200's ASCII mode packs a pair of digits into one
        // codeword, so sixteen digits cost eight and fit a symbol that holds eight; taking
        // the character count instead picked a symbol two sizes too big and drew the
        // outline four modules wider than the ink on every numeric code.
        string resolvedData = Resolve(element.Data);
        string raw = element.IsGs1
            ? Zpl.Gs1Payload.NormalizeDataMatrix(resolvedData)
            : resolvedData;
        int codewords = CountDataMatrixCodewords(raw, element.IsGs1);

        // Classic rectangular ECC 200 (ISO/IEC 16022) has six sizes, 8x18 through 16x48.
        // Payloads larger than 49 data codewords exceed classic rectangular capacity and
        // fall back to square symbols.
        int moduleSize = Math.Max(element.ModuleSizeDots, 1);
        if (element.AspectRatio == DataMatrixAspectRatio.Rectangular)
        {
            ReadOnlySpan<(int Rows, int Cols, int Codewords)> rectSizes =
            [
                (8, 18, 5), (8, 32, 10), (12, 26, 16), (12, 36, 22), (16, 36, 32), (16, 48, 49),
            ];
            foreach ((int rows, int cols, int capacity) in rectSizes)
            {
                if (codewords <= capacity)
                {
                    _result = new DotRect(0, 0, cols * moduleSize, rows * moduleSize);
                    return;
                }
            }
        }

        int modules = 52;
        foreach ((int m, int capacity) in sizes)
        {
            if (codewords <= capacity)
            {
                modules = m;
                break;
            }
        }

        int side = modules * moduleSize;
        _result = new DotRect(0, 0, side, side);
    }

    private static int CountDataMatrixCodewords(string data, bool isGs1)
    {
        int codewords = 0;
        for (int i = 0; i < data.Length; i++)
        {
            if (isGs1 && data[i] == Zpl.Gs1Payload.DataMatrixEscape && i + 1 < data.Length)
            {
                char next = data[i + 1];
                if (next is '1' or Zpl.Gs1Payload.DataMatrixEscape)
                {
                    codewords++;
                    i++;
                    continue;
                }
            }

            bool pair = i + 1 < data.Length &&
                        char.IsAsciiDigit(data[i]) &&
                        char.IsAsciiDigit(data[i + 1]);
            if (pair)
            {
                i++;
            }

            codewords++;
        }

        return codewords;
    }

    public void Visit(Pdf417Element element)
    {
        // The one place the symbol's shape is worked out; see Pdf417Metrics for how
        // exact each half of it is.
        Pdf417Shape shape = Pdf417Metrics.Measure(element, Resolve(element.Data));
        _result = new DotRect(0, 0, shape.WidthDots, shape.HeightDots);
    }

    public void Visit(ImageElement element) =>
        _result = new DotRect(0, 0, element.WidthDots, element.HeightDots);

    public void Visit(LineElement element)
    {
        (int w, int h) = element.IsVertical
            ? (element.ThicknessDots, element.LengthDots)
            : (element.LengthDots, element.ThicknessDots);
        _result = GraphicBox(w, h, element.ThicknessDots);
    }

    public void Visit(BoxElement element) =>
        _result = GraphicBox(element.WidthDots, element.HeightDots, element.ThicknessDots);

    /// <summary>^GB draws no side shorter than its thickness, so a border thicker than the
    /// box grows it right and down from the field origin.</summary>
    private static DotRect GraphicBox(int width, int height, int thickness)
    {
        int smallest = Math.Min(thickness, MaxGraphicSideDots);
        return new DotRect(0, 0, Math.Max(width, smallest), Math.Max(height, smallest));
    }

    /// <summary>The largest side and thickness ^GB accepts.</summary>
    private const int MaxGraphicSideDots = 32_000;

    // The ellipse is inscribed in the box it declares: measured against the rendered ink
    // it is exactly WidthDots by HeightDots from the field origin, at every thickness
    // tried, and rounding the corners of a ^GB does not move its edges either.
    public void Visit(EllipseElement element) =>
        _result = new DotRect(0, 0, element.WidthDots, element.HeightDots);

    public void Visit(DiagonalLineElement element)
    {
        // The declared box, which is what ^GD means by its width and height and what a
        // printer draws inside. The offline renderer overshoots it horizontally by up to
        // the line thickness, which is a stroke cap rather than the command: the height is
        // exact at every thickness, and the overshoot grows one dot per dot of thickness
        // on the axis Skia strokes along. Following that artifact would make the label's
        // own measured extent wrong, so the footprint stays the box; DiagonalLineTests
        // pins the artifact so it is not mistaken for a bug later.
        _result = new DotRect(0, 0, element.WidthDots, element.HeightDots);
    }
}
