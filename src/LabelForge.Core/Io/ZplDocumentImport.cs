using System.Globalization;
using LabelForge.Core.Imaging;
using LabelForge.Core.Model;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;

namespace LabelForge.Core.Io;

/// <param name="Document">The label that was recovered. Never null: a stream with
/// nothing we can model still gives an empty document of the declared size.</param>
/// <param name="LabelCount">How many ^XA blocks the stream holds, so a caller can offer
/// the others.</param>
/// <param name="SelectedIndex">Which block the document came from, so a caller can say
/// which one of several it is showing.</param>
/// <param name="Warnings">What did not survive, in encounter order. A ZPL file can say
/// things this model has no room for, and the honest answer is to name them rather than
/// hand back a label that quietly lost a field.</param>
/// <param name="BlockElementCounts">How much each ^XA block in the file holds, in order.
/// Reported because one block is all a caller gets back, and without this it has no way
/// to offer the others or to say which of them are worth opening. Counted during the same
/// pass, since every block is built anyway.</param>
/// <param name="MeasuredSize">Set when the file stated no size and one was measured from
/// its content, describing what was worked out; null when the file said so itself.
///
/// Deliberately not a warning. `^PW` and `^LL` are optional and real files leave them out
/// - 28 of the 29 in the sample corpus state neither - so putting this in the warning list
/// would fire on nearly every import and bury the entries that name real losses. It is the
/// same kind of thing as an inferred text encoding, and it is reported the same way: beside
/// the result, for the caller to state once.</param>
public sealed record ZplDocumentImportResult(
    LabelDocument Document,
    int LabelCount,
    int SelectedIndex,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<int> BlockElementCounts,
    string? MeasuredSize = null);

/// <summary>
/// Reads a ZPL label back into the document model: the inverse of
/// <see cref="ZplGenerator"/>.
///
/// Scope is deliberately staged. This round covers the commands our own generator emits,
/// so our files round-trip exactly, and that property is what the tests pin: generate,
/// parse, generate again, and the bytes must match. Foreign labels are read as far as
/// those commands take them and everything else is reported, which is the honest state
/// to ship rather than a parser that pretends to understand a whole corpus.
///
/// One thing ZPL genuinely does not say is the print density: ^PW and ^LL are in dots,
/// and only the operator knows which printer the file was written for. The caller
/// supplies dpmm and the millimetre size follows from it.
/// </summary>
public static partial class ZplDocumentImport
{
    /// <summary>Commands this importer consumes. Either they produce an element, or they
    /// are structural, or the generator re-emits them from the document.</summary>
    private static readonly HashSet<string> Handled = new(StringComparer.Ordinal)
    {
        "XA", "XZ", "CI", "FS", "FH", "LH", "PW", "LL", "BY", "PQ", "MD", "PR", "MM", "LT",
        "PM", "LR",
        "DG", "FO", "FT", "FD", "FB", "TB", "FC", "FR", "SN", "GB", "GE", "GC", "GD", "GF", "XG",
        "BC", "B3", "BE", "BU", "BX", "BQ", "B7",
    };

    /// <summary>Media tracking modes that mean continuous stock: no gaps, notches or
    /// marks to sense, the printer advances by ^LL alone. "N" is what the generator
    /// writes; a real printer also accepts the variable-length form.</summary>
    private static readonly HashSet<string> ContinuousTracking = new(StringComparer.OrdinalIgnoreCase)
    {
        "N", "V",
    };

    /// <summary>
    /// Commands that configure the printer rather than describe the label: media type,
    /// tear-off position, darkness curves, the printer's own defaults.
    ///
    /// Dropping these is correct, not a shortfall. They belong to whoever set the printer
    /// up, and a label the designer re-emits should not be carrying someone else's tear
    /// offset. Naming them separately keeps the warning list to actual losses, which is
    /// the only way that list stays worth reading.
    /// </summary>
    /// Kept deliberately narrow. Commands that change what the label looks like or where
    /// it prints stay off this list even when they look like setup, because losing one of
    /// those is a real loss the user has to hear about: ^LS shifts every field, ^DF stores
    /// the format on the printer, and ^CC and ^CT redefine the characters this parser reads.
    /// ^LR and ^PM used to be named here as examples and are now modelled, which is how a
    /// command leaves this list: by being written back, not by being reclassified.
    /// ^MN is the one that moved off this list conditionally rather than wholesale.
    /// Gap and mark sensing stay printer setup, because several modes are valid and the
    /// operator's matches what is loaded; continuous is different, because a roll with
    /// no gaps is a fact about the label's own stock and about how long it prints.
    /// ^MM and ^LT came off it outright, and belong with ^PQ, ^MD and ^PR rather than
    /// here: whether a run is torn, peeled or cut is what this label is for, not how
    /// somebody's printer happens to be set, and the generator emits both, which makes
    /// reading them the difference between a round trip and a label that quietly stops
    /// cutting.
    private static readonly HashSet<string> PrinterConfiguration = new(StringComparer.Ordinal)
    {
        "MT", "MP", "MU", "MF", "MC", "MW", "CO",
        "IS", "ID", "JU", "JA", "SS", "SZ", "SC", "ST", "XS", "SX",
        "NI", "NC", "NR", "NS", "WD", "KL", "KN", "KP", "HS", "HH", "HW", "HM",
    };

    /// <param name="labelIndex">Which ^XA block to import, or -1 to take the first block
    /// that holds anything. Real files routinely open with a bare configuration block,
    /// so counting from zero would hand back an empty label for the commonest shape.</param>
    /// <param name="markers">Delimiters this file writes its template markers with.
    /// Needed because a marker must survive ^FH hex escaping verbatim; see Unescape.</param>
    public static ZplDocumentImportResult FromZpl(
        string zpl, int dpmm = 8, int labelIndex = -1, MarkerSyntax? markers = null) =>
        FromZpl(zpl, dpmm, labelIndex, markers, null);

    internal static ZplDocumentImportResult FromZpl(
        string zpl, int dpmm, int labelIndex, MarkerSyntax? markers, Dictionary<Guid, ZplLineRange>? sources)
    {
        ArgumentNullException.ThrowIfNull(zpl);
        MarkerSyntax syntax = markers ?? MarkerSyntax.Default;
        var state = new ParseState(dpmm, labelIndex, syntax, sources);

        // Downloaded graphics are defined outside the block that recalls them, so they
        // are collected up front by the same scanner the viewer and the graphic import
        // use rather than by a second pass written here.
        state.SetGraphics(ZplGraphicScanner.Scan(zpl));

        // A ^SN counter needs a marker name of its own, and the only names it must not
        // take are the ones the file already writes. Collected up front because a field
        // further down the file is just as much a collision as one already read.
        state.ReservedNames = TemplateScanner.Scan(zpl, syntax)
            .Where(s => s.Kind == TemplateSegmentKind.Variable)
            .Select(s => syntax.NameOf(s.Inner))
            .ToHashSet(StringComparer.Ordinal);

        foreach (ZplCommandSpan span in ZplCommandReader.ReadWithSpans(zpl))
        {
            state.Apply(span);
        }

        return state.Build();
    }

    /// <summary>Everything one pass needs to remember. ZPL is a stream of modal
    /// commands, so an element only exists once the field that owns it is closed.</summary>
    private sealed partial class ParseState(int dpmm, int labelIndex, MarkerSyntax markers,
        Dictionary<Guid, ZplLineRange>? sources)
    {
        private ZplCommandSpan? _origin;
        private ZplCommandSpan _command;

        /// <summary>What a counter recovered from ^SN is called, after ZPL's own name for
        /// the command. A second one that is not the same counter gets a number after it.</summary>
        private const string SerialVariableName = "SERIAL";

        private const string ClockVariableName = "CLOCK";


        /// <summary>One ^XA block's worth of findings. Every block is built, because
        /// which one is the label cannot be known until they have all been seen.</summary>
        private sealed class BlockDraft
        {
            public List<Element> Elements { get; } = [];

            public List<string> Warnings { get; } = [];

            public HashSet<string> SeenWarnings { get; } = new(StringComparer.Ordinal);

            /// <summary>Printer setup seen and deliberately left behind, kept apart from
            /// the warnings so the list of real losses stays worth reading.</summary>
            public SortedSet<string> IgnoredConfiguration { get; } = new(StringComparer.Ordinal);

            /// <summary>Counters recovered from ^SN, by the marker name standing in for
            /// each one in the field it came from.</summary>
            public Dictionary<string, VariableDefinition> Variables { get; } =
                new(StringComparer.Ordinal);

            public int? WidthDots { get; set; }

            public int? HeightDots { get; set; }

            public bool IsContinuous { get; set; }

            public PrintSettings Print { get; } = new();

            /// <summary>Whether each element carried an ^FR of its own, kept beside the
            /// elements rather than on them so a label-wide ^LR can be lifted back out
            /// again without taking a field's own reverse with it.</summary>
            public List<bool> OwnReverse { get; } = [];

            /// <summary>Whether ^LR was in force when this block's first field was added.
            /// A block drawn entirely under it is one that can carry the flag.</summary>
            public bool ReverseFromFirstField { get; set; }

            /// <summary>Whether ^LR changed while the block was drawing, which is the one
            /// shape a single document-wide flag cannot express.</summary>
            public bool ReverseMixed { get; set; }

            /// <summary>The encoding in force for this block's text. Starts from whatever
            /// ^CI the file last stated, since it is a printer setting that outlives the
            /// block, and from code page 850 when it never stated one: that is what the
            /// printer uses, and writing ^CI28 instead would demand newer firmware and
            /// change how the filled-in marker values are read.</summary>
            public TextEncodingMode TextEncoding { get; set; }
        }

        private readonly List<BlockDraft> _blocks = [];
        private BlockDraft? _current;

        /// <summary>
        /// The label size in force, which outlives the block that set it.
        ///
        /// `^LL` is "retained until you turn off the printer or send a new ^LL", and `^PW`
        /// defaults to "the last permanently saved value": both are printer settings rather
        /// than properties of one `^XA` block. A driver states them once in a setup block at
        /// the top of the file and never again, so scoping them to their own block leaves
        /// every real label after it with no stated size at all.
        /// </summary>
        private int? _widthDots;
        private int? _heightDots;

        /// <summary>Print mode and label-top offset in force, persistent across blocks
        /// for the reason the size is: real files state them once in a setup block.</summary>
        private MediaHandling _mediaHandling = MediaHandling.PrinterDefault;
        private bool _prepeel;
        private int _labelTop;

        /// <summary>Mirror and label reverse in force. Persistent for the same reason and
        /// on the manual's own word: each "remains active" until its own N form arrives or
        /// the printer is turned off.</summary>
        private bool _mirror;
        private bool _reverseAll;

        private int _homeX;
        private int _homeY;
        private int? _originX;
        private int? _originY;
        private bool _typeset;
        private Orientation _orientation = Orientation.Normal;
        private bool _hexEscapes;
        private char _hexMarker = '_';
        private bool _reversed;

        // Font state. ^BY is not here on purpose: in ZPL it is a format-level default
        // that outlives the field that set it.
        private bool _haveFont;
        private char _font = ZplFont.Scalable;
        private int _fontHeight;
        private int _fontWidth;

        private int _moduleWidth = 2;
        private double _wideRatio = 3.0;

        private BarcodeSymbology? _symbology;
        private int _barcodeHeight;
        private bool _interpretation = true;
        private bool _addCheckDigit;

        private int? _dataMatrixModule;
        private char? _dataMatrixEscape;
        private DataMatrixAspectRatio _dataMatrixAspect;
        private int? _qrMagnification;
        private Pdf417Element? _pdf417;

        /// <summary>The ^CI in force. Zero is the printer's own default, and most real
        /// labels never say otherwise, which is why the default has to be right rather
        /// than merely documented.</summary>
        private int _internationalSet;
        private bool _statedInternationalSet;

        private TextEncodingMode TextEncodingInForce =>
            _internationalSet is >= 0 and <= 13 ? TextEncodingMode.Legacy850 : TextEncodingMode.Utf8;

        /// <summary>The ^FH indicator of a field that holds a marker, null otherwise. See
        /// <see cref="Element.FieldHexIndicator"/> for why only those need it kept.</summary>
        private char? _markerHexIndicator;

        // ^FC state, block-level until ^XZ or another ^FC command.
        private char? _clockIndicator;
        private char? _clockSecondaryIndicator;
        private char? _clockTertiaryIndicator;

        // ^FB state, field-level like the font.
        private int _blockWidth;
        private int _blockMaxLines = 1;
        private int _blockSpacing;
        private int _blockIndent;
        private TextJustification _justification = TextJustification.Left;

        private Dictionary<string, Queue<ZplGraphicDefinition?>> _graphicRecalls =
            new(StringComparer.Ordinal);

        public void SetGraphics(ZplGraphicScan scan)
        {
            _graphicRecalls = scan.Placements
                .Where(placement => placement.Name is not null)
                .GroupBy(placement => placement.Name!, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => new Queue<ZplGraphicDefinition?>(
                        group.Select(placement => placement.Recalled)),
                    StringComparer.Ordinal);
        }

        /// <summary>Marker names the file already writes, which a recovered ^SN counter
        /// must not take for itself.</summary>
        public HashSet<string> ReservedNames { get; set; } = new(StringComparer.Ordinal);

        public void Apply(ZplCommandSpan span)
        {
            ZplCommand command = span.Command;
            if (sources != null)
            {
                _command = span;
                if (command.Code is "FO" or "FT") _origin = span;
                if (command.Code is "XA" or "FS") _origin = null;
            }

            if (command.Code == "XA")
            {
                // The size in force carries into the new block: a block that states its own
                // overwrites it below, one that does not inherits what the file last said.
                _current = new BlockDraft
                {
                    WidthDots = _widthDots,
                    HeightDots = _heightDots,
                    TextEncoding = TextEncodingInForce,
                };
                _current.Print.MediaHandling = _mediaHandling;
                _current.Print.Prepeel = _prepeel;
                _current.Print.LabelTopDots = _labelTop;
                _current.Print.Mirror = _mirror;
                _current.Print.ReverseAll = _reverseAll;
                _blocks.Add(_current);
                ResetField();
                _homeX = 0;
                _homeY = 0;
                _clockIndicator = null;
                _clockSecondaryIndicator = null;
                _clockTertiaryIndicator = null;
                return;
            }

            // Read before the preamble guard below, because these are printer modes rather
            // than parts of a label: they can be set outside any ^XA block and they stay set
            // across the ones that follow. ^PW and ^LL are here for the reason the manual
            // gives and a driver relies on, stated on the fields they set.
            switch (command.Code)
            {
                case "CI":
                    _internationalSet = command.Int(0);
                    _statedInternationalSet = true;
                    if (_current is not null)
                    {
                        _current.TextEncoding = TextEncodingInForce;
                    }

                    return;

                case "PW":
                    _widthDots = command.Int(0);
                    if (_current is { } widthBlock)
                    {
                        widthBlock.WidthDots = _widthDots;
                    }

                    return;

                case "LL":
                    _heightDots = command.Int(0);
                    if (_current is { } heightBlock)
                    {
                        heightBlock.HeightDots = _heightDots;
                    }

                    return;

                case "MM":
                    // Persistent for the same reason ^PW and ^LL are, and the corpus is
                    // what settles it rather than the manual's "the current value remains
                    // unchanged": 440.zpl and 208v1.ZPL both state ^MMT in a bare setup
                    // block of their own and never mention it again, so a per-block
                    // reading would drop the mode from the only block that draws anything.
                    if (PrintSettings.FromLetter(command.Arg(0)) is { } mode)
                    {
                        _mediaHandling = mode;

                        // The prepeel flag only reaches a peeler, so it is remembered only
                        // where it can mean something.
                        _prepeel = mode == MediaHandling.PeelOff
                            && command.Arg(1).Equals("Y", StringComparison.OrdinalIgnoreCase);
                    }
                    else
                    {
                        // RFID, kiosk and the two reserved letters. Not modes an ordinary
                        // label chooses, and guessing one of them wrong would change what
                        // the printer does with the media.
                        Warn($"{command.Prefix}{command.Code}{command.Arg(0)} is a print mode "
                            + "this designer does not model and was dropped.");
                    }

                    if (_current is { } modeBlock)
                    {
                        modeBlock.Print.MediaHandling = _mediaHandling;
                        modeBlock.Print.Prepeel = _prepeel;
                    }

                    return;

                case "LT":
                    _labelTop = command.Int(0);
                    if (_current is { } topBlock)
                    {
                        topBlock.Print.LabelTopDots = _labelTop;
                    }

                    return;

                case "PM":
                    // "If the parameter is missing or invalid, the command is ignored",
                    // which the manual says of this one and of no other here, so an
                    // unreadable ^PM leaves the mirror where it was rather than
                    // clearing it.
                    if (Flag(command.Arg(0)) is { } mirror)
                    {
                        _mirror = mirror;
                    }

                    if (_current is { } mirrorBlock)
                    {
                        mirrorBlock.Print.Mirror = _mirror;
                    }

                    return;

                case "LR":
                    // A bare ^LR turns reverse off. The manual gives the default as "N or
                    // last permanently saved value", which decides nothing on its own, so
                    // this follows the renderer the canvas draws with: measured, it prints
                    // ^LR with no parameter exactly as ^LRN.
                    _reverseAll = Flag(command.Arg(0)) ?? false;
                    if (_current is { } reverseBlock)
                    {
                        // What a block with no fields of its own carries. Which fields it
                        // reaches is worked out as they arrive, in Add, since "only fields
                        // following this command are affected".
                        reverseBlock.Print.ReverseAll = _reverseAll;
                    }

                    return;
            }

            // Anything before the first ^XA is preamble: printer configuration, and the
            // ~DG downloads that the graphic scan already collected.
            if (_current is not { } block)
            {
                return;
            }

            switch (command.Code)
            {
                case "LH":
                    _homeX = command.Int(0);
                    _homeY = command.Int(1);
                    return;

                case "FO":
                    _originX = command.Int(0);
                    _originY = command.Int(1);
                    _typeset = false;
                    WarnOnJustification(command);
                    return;

                case "FT":
                    // Remembered rather than converted here: ^FT is the field's bottom
                    // left, and how far that is from the top depends on what the field
                    // turns out to be, which ^FD has not said yet.
                    _originX = command.Int(0);
                    _originY = command.Int(1);
                    _typeset = true;
                    WarnOnJustification(command);
                    return;

                case "FS":
                    ResetField();
                    return;

                case "FH":
                    _hexEscapes = true;
                    // A hand-formatted file puts ^FH on a line of its own, and the line
                    // break is formatting rather than the indicator.
                    string indicator = command.Parameters.Trim();
                    _hexMarker = indicator.Length > 0 ? indicator[0] : '_';
                    return;

                case "FR":
                    _reversed = true;
                    return;

                case "FB":
                    // ^FBwidth,maxLines,lineSpacing,justification,hangingIndent. Every
                    // argument is optional in the wild ("^FB931,1,,C" is the commonest
                    // corpus form), so each falls back to the ZPL default on its own.
                    _blockWidth = command.Int(0);
                    _blockMaxLines = Math.Max(command.Int(1, 1), 1);
                    _blockSpacing = command.Int(2);
                    _justification = command.Arg(3).ToUpperInvariant() switch
                    {
                        "C" => TextJustification.Center,
                        "R" => TextJustification.Right,
                        "J" => TextJustification.Justified,
                        _ => TextJustification.Left,
                    };
                    _blockIndent = command.Int(4);
                    return;

                case "TB":
                    if (command.Arg(0).Length > 0)
                    {
                        _orientation = ToOrientation(command.Arg(0));
                    }

                    _blockWidth = Math.Max(command.Int(1, 1), 1);
                    int tbHeight = Math.Max(command.Int(2, 1), 1);
                    int lineH = Math.Max(_fontHeight > 0 ? _fontHeight : 30, 1);
                    _blockMaxLines = Math.Max(tbHeight / lineH, 1);
                    _blockSpacing = 0;
                    _justification = TextJustification.Left;
                    _blockIndent = 0;
                    Warn("^TB text block was imported as a wrapped text block (^FB): overflow clipping is approximated by maximum lines.");
                    return;

                case "BY":
                    _moduleWidth = command.Int(0, _moduleWidth);
                    if (double.TryParse(command.Arg(1), NumberStyles.Float,
                            CultureInfo.InvariantCulture, out double ratio) && ratio > 0)
                    {
                        _wideRatio = ratio;
                    }

                    return;

                case "BC":
                    // Kept as asked even though neither renderer draws it: dropping it
                    // would make the same label scan as another number.
                    StartBarcode(
                        BarcodeSymbology.Code128, command,
                        heightIndex: 1, printIndex: 2, checkDigitIndex: 4);
                    return;

                case "B3":
                    StartBarcode(BarcodeSymbology.Code39, command, heightIndex: 2, printIndex: 3);
                    return;

                case "BE":
                    StartBarcode(BarcodeSymbology.Ean13, command, heightIndex: 1, printIndex: 2);
                    return;

                case "BU":
                    StartBarcode(BarcodeSymbology.UpcA, command, heightIndex: 1, printIndex: 2);
                    return;

                case "B2":
                    // ^B2's fifth argument asks the printer to work out a Mod 10 check
                    // digit. It falls back to ZPL's own default rather than to this
                    // model's, which is the call ^B7 already makes: an imported label has
                    // to keep printing what it printed.
                    StartBarcode(
                        BarcodeSymbology.Interleaved2of5, command,
                        heightIndex: 1, printIndex: 2, checkDigitIndex: 4);
                    return;

                case "BX":
                {
                    _orientation = ToOrientation(command.Arg(0));

                    // Zero or nothing hands the size to ^BY's bar height, which the model
                    // does not carry, so the module this assumes is said out loud.
                    int module = command.Int(1, 0);
                    if (module <= 0)
                    {
                        Warn("A Data Matrix (^BX) states no module size, so the printer sizes "
                             + "it from ^BY's bar height. It was imported at 4 dots per module; "
                             + "check its size.");
                        module = 4;
                    }

                    _dataMatrixModule = Math.Clamp(module, 1, 20);
                    string escapeArg = command.Arg(6);
                    _dataMatrixEscape = escapeArg.Length > 0 ? escapeArg[0] : null;
                    _dataMatrixAspect = command.Arg(7).Trim() == "2"
                        ? DataMatrixAspectRatio.Rectangular
                        : DataMatrixAspectRatio.Square;
                    return;
                }

                case "BQ":
                    _orientation = ToOrientation(command.Arg(0));
                    _qrMagnification = Math.Clamp(
                        command.Int(2, DefaultQrMagnification(dpmm)), 1, 10);
                    return;

                case "B7":
                    StartPdf417(command);
                    return;

                case "FC":
                {
                    string primary = command.Arg(0);
                    _clockIndicator = primary.Length > 0 ? primary[0] : null;
                    string secondary = command.Arg(1);
                    _clockSecondaryIndicator = secondary.Length > 0 ? secondary[0] : null;
                    string tertiary = command.Arg(2);
                    _clockTertiaryIndicator = tertiary.Length > 0 ? tertiary[0] : null;
                    return;
                }

                case "FD":
                    NoteFieldEncoding(command.Parameters);
                    Field(ExtractClockPlaceholders(Unescape(command.Parameters)));
                    return;

                case "SN":
                    Serialize(command);
                    return;

                case "GB":
                    Graphic(command);
                    return;

                case "GE":
                    Ellipse(command.Int(0), command.Int(1), command);
                    return;

                case "GC":
                    // A circle is an ellipse with equal sides, measured pixel-identical
                    // against the renderer, so it needs no type of its own. Its arguments
                    // are shifted by one: diameter, thickness, colour.
                    Ellipse(command.Int(0, 3), command.Int(0, 3), command, argumentOffset: 1);
                    return;

                case "GD":
                    Diagonal(command);
                    return;

                case "GF":
                    InlineImage(command);
                    return;

                case "XG":
                    RecalledImage(command);
                    return;

                case "MN":
                    // Continuous stock belongs to the label; any other tracking mode is
                    // the printer's and is left where it was found.
                    if (ContinuousTracking.Contains(command.Arg(0)))
                    {
                        block.IsContinuous = true;
                    }
                    else
                    {
                        block.IgnoredConfiguration.Add($"{command.Prefix}{command.Code}");
                    }

                    return;

                case "PQ":
                    block.Print.Copies = Math.Max(command.Int(0, 1), 1);
                    ReadPrintQuantity(block, command);
                    return;

                case "MD":
                    block.Print.DarknessDelta = command.Int(0);
                    return;

                case "PR":
                    block.Print.SpeedIps = command.Int(0);
                    return;
            }

            if (command.Code.Length > 1 && command.Code[0] == 'A')
            {
                // ^A carries its font designator in the command name rather than in an
                // argument, so ^AD is the same command as ^A0 asking for another font.
                char font = char.ToUpperInvariant(command.Code[1]);
                if (!ZplFont.IsSupported(font))
                {
                    // A font this printer was given rather than born with: it lives in
                    // the printer's memory, so there is nothing here to draw it with.
                    Warn($"Font {command.Prefix}{command.Code} is not one of the printer's "
                         + $"built-in fonts, so the scalable font {ZplFont.Scalable} was used "
                         + "instead. Text in it will be a different width than it prints.");
                    font = ZplFont.Scalable;
                }

                _haveFont = true;
                _font = font;
                _orientation = ToOrientation(command.Arg(0));

                // A bitmapped font with no size asked for is its own cell, which is what
                // the printer falls back to; the scalable font has no cell to fall back
                // on, so it keeps the model's own default. A height alone leaves the width
                // automatic: the printer follows the height, not the smallest cell.
                FontCell? cell = ZplFont.Cell(font, dpmm);
                _fontHeight = command.Int(1, cell?.HeightDots ?? 30);
                bool hasHeight = command.Arg(1).Trim().Length > 0;
                _fontWidth = command.Int(2, hasHeight ? 0 : cell?.WidthDots ?? 0);
                return;
            }

            if (PrinterConfiguration.Contains(command.Code))
            {
                block.IgnoredConfiguration.Add($"{command.Prefix}{command.Code}");
            }
            else if (!Handled.Contains(command.Code))
            {
                Warn($"{command.Prefix}{command.Code} is not modelled and was dropped.");
            }
        }
    }
}
