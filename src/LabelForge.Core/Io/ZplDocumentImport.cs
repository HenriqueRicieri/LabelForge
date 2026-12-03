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
public static class ZplDocumentImport
{
    /// <summary>Commands this importer consumes. Either they produce an element, or they
    /// are structural, or the generator re-emits them from the document.</summary>
    private static readonly HashSet<string> Handled = new(StringComparer.Ordinal)
    {
        "XA", "XZ", "CI", "FS", "FH", "LH", "PW", "LL", "BY", "PQ", "MD", "PR", "MM", "LT",
        "PM", "LR",
        "DG", "FO", "FT", "FD", "FB", "FR", "SN", "GB", "GE", "GC", "GD", "GF", "XG",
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
        string zpl, int dpmm = 8, int labelIndex = -1, MarkerSyntax? markers = null)
    {
        ArgumentNullException.ThrowIfNull(zpl);
        MarkerSyntax syntax = markers ?? MarkerSyntax.Default;
        var state = new ParseState(dpmm, labelIndex, syntax);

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

        foreach (ZplCommand command in ZplCommandReader.Read(zpl))
        {
            state.Apply(command);
        }

        return state.Build();
    }

    /// <summary>Everything one pass needs to remember. ZPL is a stream of modal
    /// commands, so an element only exists once the field that owns it is closed.</summary>
    private sealed class ParseState(int dpmm, int labelIndex, MarkerSyntax markers)
    {
        /// <summary>What a counter recovered from ^SN is called, after ZPL's own name for
        /// the command. A second one that is not the same counter gets a number after it.</summary>
        private const string SerialVariableName = "SERIAL";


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

            /// <summary>Explicit ^CI encoding declared in this block, if any.</summary>
            public TextEncodingMode? DeclaredTextEncoding { get; set; }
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

        public void Apply(ZplCommand command)
        {
            if (command.Code == "XA")
            {
                // The size in force carries into the new block: a block that states its own
                // overwrites it below, one that does not inherits what the file last said.
                _current = new BlockDraft { WidthDots = _widthDots, HeightDots = _heightDots };
                _current.Print.MediaHandling = _mediaHandling;
                _current.Print.Prepeel = _prepeel;
                _current.Print.LabelTopDots = _labelTop;
                _current.Print.Mirror = _mirror;
                _current.Print.ReverseAll = _reverseAll;
                _blocks.Add(_current);
                ResetField();
                _homeX = 0;
                _homeY = 0;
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
                    if (_current is not null)
                    {
                        _current.DeclaredTextEncoding = _internationalSet is >= 0 and <= 13
                            ? TextEncodingMode.Legacy850
                            : TextEncodingMode.Utf8;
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

                case "BY":
                    _moduleWidth = command.Int(0, _moduleWidth);
                    if (double.TryParse(command.Arg(1), NumberStyles.Float,
                            CultureInfo.InvariantCulture, out double ratio) && ratio > 0)
                    {
                        _wideRatio = ratio;
                    }

                    return;

                case "BC":
                    StartBarcode(BarcodeSymbology.Code128, command, heightIndex: 1, printIndex: 2);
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

                case "FD":
                    Field(Unescape(command.Parameters));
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
                // on, so it keeps the model's own default.
                FontCell? cell = ZplFont.Cell(font, dpmm);
                _fontHeight = command.Int(1, cell?.HeightDots ?? 30);
                _fontWidth = command.Int(2, cell is null ? 0 : cell.Value.WidthDots);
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

        public ZplDocumentImportResult Build()
        {
            // An explicit index is honoured even when that block is empty: the caller
            // asked for that one. Otherwise take the first block that holds something,
            // because a bare configuration block ahead of the real label is routine.
            int index = labelIndex >= 0
                ? labelIndex
                : _blocks.FindIndex(b => b.Elements.Count > 0);

            if (index < 0 || index >= _blocks.Count)
            {
                index = 0;
            }

            int[] counts = _blocks.Select(b => b.Elements.Count).ToArray();

            var document = new LabelDocument { Dpmm = Math.Max(dpmm, 1), Markers = markers };
            if (_blocks.Count == 0 || index >= _blocks.Count)
            {
                return new ZplDocumentImportResult(document, _blocks.Count, 0, [], counts);
            }

            BlockDraft block = _blocks[index];
            document.TextEncoding = block.DeclaredTextEncoding ?? TextEncodingMode.Utf8;
            document.Print.Copies = block.Print.Copies;
            document.Print.DarknessDelta = block.Print.DarknessDelta;
            document.Print.SpeedIps = block.Print.SpeedIps;
            document.Print.MediaHandling = block.Print.MediaHandling;
            document.Print.Prepeel = block.Print.Prepeel;
            document.Print.CutAfterLabels = block.Print.CutAfterLabels;
            document.Print.LabelTopDots = block.Print.LabelTopDots;
            document.Print.Mirror = block.Print.Mirror;
            document.Print.ReverseAll = ReverseAllOf(block);

            for (int i = 0; i < block.Elements.Count; i++)
            {
                block.Elements[i].ZOrder = i;

                // Under a label-wide reverse a field keeps only the ^FR it wrote itself,
                // or the flag would be stated twice and a label of ours would come back
                // with an ^FR on every field it never had.
                if (document.Print.ReverseAll && i < block.OwnReverse.Count)
                {
                    block.Elements[i].IsReversed = block.OwnReverse[i];
                }

                document.Elements.Add(block.Elements[i]);
            }

            // Only this block's counters: a variable belongs to the markers that name it,
            // and the fields of the blocks not taken are not on the document either.
            foreach ((string name, VariableDefinition definition) in block.Variables)
            {
                document.Variables[name] = definition;
            }

            // Sizing comes after the elements, because a file that does not state a size
            // is measured from what it draws.
            string? measured = Size(document, block);

            if (block.IsContinuous)
            {
                // ZPL never states the trailing blank, so it is recovered from the one
                // place it is visible: the difference between the length the file asked
                // for and the content that fills it. That is exactly how it was produced,
                // so a label of ours comes back with the margin it left with, and a
                // foreign one keeps whatever slack its author gave it.
                document.IsContinuous = true;
                double declaredMm = block.HeightDots is { } length && length > 0
                    ? (double)length / document.Dpmm
                    : 0;
                document.ContinuousMarginMm = Math.Max(
                    declaredMm - ContinuousLength.ContentMm(document), 0);
            }

            var warnings = new List<string>(block.Warnings);
            if (block.IgnoredConfiguration.Count > 0)
            {
                warnings.Add(
                    "Printer setup in the file was left behind, which is deliberate: it "
                    + "belongs to whoever configured the printer, not to this label ("
                    + string.Join(", ", block.IgnoredConfiguration) + ").");
            }

            return new ZplDocumentImportResult(
                document, _blocks.Count, index, warnings, counts, measured);
        }

        /// <summary>
        /// Whether the label can carry ^LR as a flag of its own.
        ///
        /// It can when the reverse covered every field the block drew, which is what our
        /// own output looks like and what a label written this way looks like. A file that
        /// turns reverse on or off part way through is saying something one document-wide
        /// flag cannot: those fields keep the reverse folded into them one by one, which
        /// prints exactly the same label, because that is what the command means. What
        /// changes is the bytes it regenerates as, and the alternative would be worse -
        /// hoisting a partial ^LR would reverse fields the file left alone.
        /// </summary>
        private static bool ReverseAllOf(BlockDraft block) => block.Elements.Count == 0
            ? block.Print.ReverseAll
            : block.ReverseFromFirstField && !block.ReverseMixed;

        /// <summary>Reads a Y/N argument, or null when it says neither. Case-insensitive
        /// because a file writes what it writes; the generator only ever emits "Y".</summary>
        private static bool? Flag(string argument) =>
            argument.Trim().ToUpperInvariant() switch
            {
                "Y" => true,
                "N" => false,
                _ => null,
            };

        /// <summary>
        /// Sets the label's size, and says so when the file did not.
        ///
        /// `^PW` and `^LL` are optional, and real files leave them out: 28 of the 29 in
        /// the sample corpus state neither, because a label sent to a printer already set
        /// up for its stock has no reason to. A fixed default is a guess, and one that
        /// comes out too small is not a cosmetic problem: everything past the edge is off
        /// the label, so it stops printing and leaves the generated ZPL. Ten of those
        /// files draw past a 150 mm default and lost the difference.
        ///
        /// Measuring the content is the smallest claim that loses nothing, and it works
        /// in both directions: 603.zpl comes out 45 by 16 mm, which is what its own drawn
        /// border says it is, rather than being floated on a page six times its size.
        /// Each axis is decided on its own, since a file can state one and not the other.
        /// </summary>
        /// <returns>What to tell the user, or null when the file stated its own size.</returns>
        private static string? Size(LabelDocument document, BlockDraft block)
        {
            bool hasWidth = block.WidthDots is > 0;
            bool hasHeight = block.HeightDots is > 0;
            if (hasWidth)
            {
                document.WidthMm = (double)block.WidthDots!.Value / document.Dpmm;
            }

            if (hasHeight)
            {
                document.HeightMm = (double)block.HeightDots!.Value / document.Dpmm;
            }

            if (hasWidth && hasHeight)
            {
                return null;
            }

            // Nothing drawn is nothing to measure, so an empty block keeps the default
            // rather than collapsing to no label at all.
            if (LabelExtent.MeasureMm(
                    document.Elements, document.Dpmm, document.Markers) is not { } extent)
            {
                return null;
            }

            if (!hasWidth)
            {
                document.WidthMm = extent.WidthMm;
            }

            if (!hasHeight)
            {
                document.HeightMm = extent.HeightMm;
            }

            string missing = (hasWidth, hasHeight) switch
            {
                (true, false) => "no label length (^LL)",
                (false, true) => "no label width (^PW)",
                _ => "no label size (^PW, ^LL)",
            };

            return string.Format(
                CultureInfo.CurrentCulture,
                "The file states {0}, so it was measured from what the label draws: "
                + "{1:0.#} by {2:0.#} mm at {3:0} dpi. Set the real size if you know it.",
                missing,
                document.WidthMm,
                document.HeightMm,
                document.Dpmm * 25.4);
        }

        private void StartBarcode(
            BarcodeSymbology symbology, ZplCommand command, int heightIndex, int printIndex,
            int checkDigitIndex = -1)
        {
            _symbology = symbology;
            _orientation = ToOrientation(command.Arg(0));
            _barcodeHeight = command.Int(heightIndex, 100);
            _interpretation = !string.Equals(command.Arg(printIndex), "N", StringComparison.OrdinalIgnoreCase);
            _addCheckDigit = checkDigitIndex >= 0 &&
                             string.Equals(command.Arg(checkDigitIndex), "Y", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// ^B7 orientation, row height, security level, columns, rows, truncate.
        ///
        /// Every argument falls back to the ZPL default on its own rather than to this
        /// model's default, because an imported label has to keep printing what it
        /// printed: ZPL's security level really is 0, however poor a choice that is for
        /// a symbol created here.
        /// </summary>
        private void StartPdf417(ZplCommand command)
        {
            _orientation = ToOrientation(command.Arg(0));
            _pdf417 = new Pdf417Element
            {
                ModuleWidthDots = Math.Clamp(_moduleWidth, 1, 10),
                RowHeightDots = Math.Max(command.Int(1, 8), 1),
                SecurityLevel = Math.Clamp(command.Int(2, 0), 0, 8),
                DataColumns = Math.Clamp(
                    command.Int(3, 0), 0, Pdf417Metrics.MaxColumns),
                Truncate = string.Equals(command.Arg(5), "Y", StringComparison.OrdinalIgnoreCase),
            };

            // The model sizes a PDF417 by its column count, so a row count is a real
            // loss: it is the other way the file could have pinned the shape.
            if (command.Arg(4).Length > 0)
            {
                Warn($"^B7 asked for {command.Arg(4)} rows, which was dropped: this model "
                     + "sizes a PDF417 by its column count.");
            }
        }

        /// <summary>A ^FD closes whatever field type is pending. Which one it is decides
        /// the element, so the order here mirrors the generator's emission.</summary>
        private void Field(string data)
        {
            if (_symbology is { } symbology)
            {
                // A font stated inside a barcode field is not the barcode's: the manual
                // says the interpretation line "can be printed in any font by placing the
                // font command before the barcode command", and that is the one thing
                // about a barcode this model does not carry. Named rather than dropped in
                // silence, because the printed line changes size and nothing else in the
                // file says so. See B4: the offline engine ignores the font entirely, so a
                // control for it would edit something the canvas could never show.
                if (_haveFont && _interpretation)
                {
                    Warn($"^A{_font} set the interpretation line's font, which is not "
                        + "modelled: the line prints at the size the module width gives it. "
                        + "For a line of your own size, turn it off and add a text field.");
                }

                Add(new BarcodeElement
                {
                    Symbology = symbology,
                    Data = data,
                    HeightDots = _barcodeHeight,
                    ModuleWidthDots = _moduleWidth,
                    WideBarRatio = _wideRatio,
                    PrintInterpretationLine = _interpretation,
                    AddCheckDigit = _addCheckDigit,
                });
                return;
            }

            if (_dataMatrixModule is { } module)
            {
                bool isGs1 = false;
                string dmData = data;
                if (_dataMatrixEscape is { } explicitEscape &&
                    Gs1Payload.IsGs1DataMatrix(data, explicitEscape))
                {
                    isGs1 = true;
                    dmData = Gs1Payload.ConvertDataMatrixEscape(
                        data, explicitEscape, Gs1Payload.DataMatrixEscape, markers);
                }
                else if (_dataMatrixEscape is null)
                {
                    if (data.StartsWith("_1", StringComparison.Ordinal))
                    {
                        isGs1 = true;
                    }
                    else if (data.StartsWith("~1", StringComparison.Ordinal))
                    {
                        isGs1 = true;
                        dmData = Gs1Payload.ConvertDataMatrixEscape(
                            data, '~', Gs1Payload.DataMatrixEscape, markers);
                    }
                    else if (data.Length > 0 && data[0] == Gs1Payload.GroupSeparator)
                    {
                        isGs1 = true;
                        dmData = Gs1Payload.NormalizeDataMatrix(data, Gs1Payload.DataMatrixEscape, markers);
                    }
                }

                Add(new DataMatrixElement
                {
                    Data = dmData,
                    ModuleSizeDots = module,
                    IsGs1 = isGs1,
                    AspectRatio = _dataMatrixAspect,
                });
                return;
            }

            if (_qrMagnification is { } magnification)
            {
                Add(BuildQr(data, magnification));
                return;
            }

            if (_pdf417 is { } pdf)
            {
                pdf.Data = data;
                Add(pdf);
                return;
            }

            if (_haveFont)
            {
                Add(new TextElement
                {
                    Text = data,
                    Font = _font,
                    FontHeightDots = _fontHeight,
                    FontWidthDots = _fontWidth,
                    BlockWidthDots = _blockWidth,
                    BlockMaxLines = _blockMaxLines,
                    BlockLineSpacingDots = _blockSpacing,
                    BlockHangingIndentDots = _blockIndent,
                    Justification = _justification,
                });
                return;
            }

            Warn("Field data arrived with no font or barcode in force and was dropped.");
        }

        /// <summary>
        /// ^SN is field data the printer advances per copy, so it closes the field exactly
        /// the way ^FD does and the element is whichever type is pending: the manual puts
        /// both alphanumeric and barcode fields in scope, and the generator emits it in
        /// place of ^FD rather than beside it.
        ///
        /// Read without this the field produces nothing at all, since ^SN is where its data
        /// lives, so a serialized field did not merely lose its numbering, it vanished.
        ///
        /// The number becomes a counter variable and a marker takes its place in the text,
        /// which is the model C3 already built: what comes back out is ^SN again, at the
        /// same value, step and padding. A ^SN whose value carries trailing text cannot,
        /// because the printer advances the end of the field and our own eligibility rule
        /// says so; that one regenerates as a counter numbered here, and DynamicField
        /// states the reason on every render rather than this repeating it in other words.
        /// </summary>
        private void Serialize(ZplCommand command)
        {
            SerialNumberField serial = ZplSerialNumber.Read(command);
            if (serial.Counter is not { } counter)
            {
                Field(serial.Prefix);
                return;
            }

            Field(serial.Prefix + markers.Marker(NameFor(counter)) + serial.Suffix);
        }

        /// <summary>
        /// The marker name a recovered counter is given, reusing one when the numbers match.
        ///
        /// Two ^SN fields started at the same value with the same step advance in lockstep,
        /// which is one counter seen in two places rather than two counters. Reusing the
        /// variable is what the Variables panel should show, and both fields still
        /// regenerate the ^SN they came from.
        /// </summary>
        private string NameFor(VariableDefinition counter)
        {
            if (_current is not { } block)
            {
                return SerialVariableName;
            }

            foreach ((string existing, VariableDefinition definition) in block.Variables)
            {
                if (definition.CounterStart == counter.CounterStart &&
                    definition.CounterStep == counter.CounterStep &&
                    definition.CounterPadding == counter.CounterPadding)
                {
                    return existing;
                }
            }

            string name = SerialVariableName;
            for (int i = 2; block.Variables.ContainsKey(name) || ReservedNames.Contains(name); i++)
            {
                name = SerialVariableName + i.ToString(CultureInfo.InvariantCulture);
            }

            block.Variables[name] = counter;
            return name;
        }

        /// <summary>The ^BQ magnification a printer uses when the command states none. The
        /// manual ties it to the printer: 1 at 150 dpi, 2 at 200, 3 at 300, 6 at 600.</summary>
        private static int DefaultQrMagnification(int dpmm) => dpmm switch
        {
            <= 6 => 1,
            <= 8 => 2,
            <= 12 => 3,
            _ => 6,
        };

        /// <summary>^BQ carries the error correction level and input mode in front of the
        /// payload ("MA,text"). Anything else is taken as the payload itself.
        ///
        /// The model only writes automatic input (A), so a manual-input payload loses its
        /// character mode switch (N, A, or B and a four-digit count), which is not data.
        /// Kanji and mixed mode have no equivalent here and are reported.</summary>
        private QrCodeElement BuildQr(string data, int magnification)
        {
            QrErrorCorrection correction = QrErrorCorrection.Medium;
            string payload = data;

            // Mixed mode opens with D, the code number, the division count and the parity
            // byte, then a comma: "D03040C,".
            if (data.Length >= 8 && char.ToUpperInvariant(data[0]) == 'D' && data[7] == ',')
            {
                Warn("A QR code (^BQ) in mixed mode was imported as one ordinary symbol; "
                     + "the split across several symbols is not kept.");
                data = data[8..];
                payload = data;
            }

            int comma = data.IndexOf(',');
            if (comma >= 2)
            {
                correction = char.ToUpperInvariant(data[0]) switch
                {
                    'L' => QrErrorCorrection.Low,
                    'Q' => QrErrorCorrection.Quartile,
                    'H' => QrErrorCorrection.High,
                    _ => QrErrorCorrection.Medium,
                };
                payload = data[(comma + 1)..];

                if (char.ToUpperInvariant(data[1]) == 'M')
                {
                    payload = WithoutCharacterMode(payload);
                }
            }

            return new QrCodeElement
            {
                Data = payload,
                Magnification = magnification,
                ErrorCorrection = correction,
            };
        }

        private string WithoutCharacterMode(string payload)
        {
            if (payload.Length > 0 && char.ToUpperInvariant(payload[0]) is 'N' or 'A')
            {
                return payload[1..];
            }

            if (payload.Length >= 5 && char.ToUpperInvariant(payload[0]) == 'B' &&
                payload.AsSpan(1, 4).IndexOfAnyExceptInRange('0', '9') < 0)
            {
                return payload[5..];
            }

            Warn("A QR code (^BQ) in manual input uses a character mode the designer does not "
                 + "write (Kanji or unrecognized), so its data was kept as written and may "
                 + "encode differently.");
            return payload;
        }

        /// <summary>^GB is a box, and a box whose border fills it is how ZPL draws a
        /// line. Reading it back as a line loses nothing: both generate the same bytes.
        /// The colour parameter is carried through, because a white ^GB is how these
        /// labels clear an area and reading it as black paints over what it was meant
        /// to reveal.</summary>
        private void Graphic(ZplCommand command)
        {
            int width = command.Int(0);
            int height = command.Int(1);
            int thickness = Math.Max(command.Int(2, 1), 1);
            bool isWhite = string.Equals(command.Arg(3), "W", StringComparison.OrdinalIgnoreCase);

            if (height <= thickness && width > 0)
            {
                Add(new LineElement
                {
                    IsVertical = false,
                    LengthDots = width,
                    ThicknessDots = thickness,
                    IsWhite = isWhite,
                });
            }
            else if (width <= thickness && height > 0)
            {
                Add(new LineElement
                {
                    IsVertical = true,
                    LengthDots = height,
                    ThicknessDots = thickness,
                    IsWhite = isWhite,
                });
            }
            else
            {
                Add(new BoxElement
                {
                    WidthDots = width,
                    HeightDots = height,
                    ThicknessDots = thickness,
                    IsWhite = isWhite,

                    // A rounded ^GB stays a box; the index is part of what it draws.
                    // Read even for a line, since a thin ^GB carrying one is legal, and
                    // the line branch above drops it: rounding a bar one dot tall is
                    // nothing a printer can show.
                    CornerRoundness = Math.Clamp(command.Int(4), 0, 8),
                });
            }

            ResetField();
        }

        /// <summary>
        /// ^GE (width, height, thickness, colour) and ^GC (diameter, thickness, colour),
        /// which draw the same dots when the sides match, so both land on one element.
        /// </summary>
        /// <param name="argumentOffset">How far the thickness and colour sit into the
        /// argument list: 2 for ^GE, which states two sides, and 1 for ^GC's diameter.</param>
        private void Ellipse(int width, int height, ZplCommand command, int argumentOffset = 2)
        {
            Add(new EllipseElement
            {
                WidthDots = Math.Max(width, ElementResizer.MinShapeSideDots),
                HeightDots = Math.Max(height, ElementResizer.MinShapeSideDots),
                ThicknessDots = Math.Max(command.Int(argumentOffset, 1), 1),
                IsWhite = string.Equals(
                    command.Arg(argumentOffset + 1), "W", StringComparison.OrdinalIgnoreCase),
            });

            ResetField();
        }

        /// <summary>^GD width, height, thickness, colour, lean. The lean is "R" for a line
        /// running bottom-left to top-right and "L" for the other one, and ZPL's default
        /// is R.</summary>
        private void Diagonal(ZplCommand command)
        {
            var diagonal = new DiagonalLineElement
            {
                WidthDots = Math.Max(
                    command.Int(0, ElementResizer.MinShapeSideDots),
                    ElementResizer.MinShapeSideDots),
                HeightDots = Math.Max(
                    command.Int(1, ElementResizer.MinShapeSideDots),
                    ElementResizer.MinShapeSideDots),

                // Kept at what the file said rather than raised to what the preview can
                // draw: a printer prints a one-dot diagonal, so quietly thickening it
                // would change the label. The warning is what carries the difference.
                ThicknessDots = Math.Max(command.Int(2, 1), 1),
                IsWhite = string.Equals(command.Arg(3), "W", StringComparison.OrdinalIgnoreCase),
                LeansRight = command.Arg(4).Trim() is not ("L" or "l" or BackslashLean),
            };

            if (diagonal.ThicknessDots < 2)
            {
                Warn("A one-dot diagonal line (^GD) prints, but the offline preview draws "
                     + "nothing for it. It is on the label and will come out; the canvas "
                     + "cannot show it.");
            }

            Add(diagonal);
            ResetField();
        }

        private void InlineImage(ZplCommand command)
        {
            // ^GFa,binaryBytes,graphicBytes,bytesPerRow,data
            int total = command.Int(2, command.Int(1));
            int bytesPerRow = command.Int(3);
            string data = command.Arguments.Length > 4
                ? command.Parameters[(IndexOfNth(command.Parameters, ',', 4) + 1)..]
                : string.Empty;

            AddImage(GraphicField.Decode(data, bytesPerRow, total), "Image", 1, 1);
            ResetField();
        }

        private void RecalledImage(ZplCommand command)
        {
            string name = ZplGraphicScanner.NormalizeName(command.Arg(0));
            ZplGraphicDefinition? definition =
                _graphicRecalls.TryGetValue(name, out var recalls) && recalls.Count > 0
                    ? recalls.Dequeue()
                    : null;

            if (definition is null)
            {
                Warn($"Graphic {name} has no download before this recall, "
                     + "so its pixels may live in the printer's memory and could not be imported.");
                ResetField();
                return;
            }

            AddImage(
                GraphicField.Decode(definition.Data, definition.BytesPerRow, definition.TotalBytes),
                name,
                Math.Clamp(command.Int(1, 1), 1, 10),
                Math.Clamp(command.Int(2, 1), 1, 10));
            ResetField();
        }

        private void AddImage(GraphicBitmap? bitmap, string name, int magX, int magY)
        {
            if (bitmap is null)
            {
                Warn($"Graphic {name} could not be decoded and was dropped.");
                return;
            }

            if (!GraphicField.FitsALabel((long)bitmap.Width * magX, (long)bitmap.Height * magY))
            {
                Warn($"Graphic {name} is larger than any label once magnified and was dropped.");
                return;
            }

            (bool[] black, int width, int height) = Magnify(bitmap, magX, magY);
            Add(new ImageElement
            {
                Name = name,
                ImageData = MonochromePng.Encode(black, width, height),
                SourcePixelWidth = width,
                SourcePixelHeight = height,
                WidthDots = width,
                HeightDots = height,
                Dithering = DitherMode.Threshold,
            });
        }

        /// <summary>Dot replication, the way the printer magnifies a recalled graphic, so
        /// what comes back out is what the source label printed.</summary>
        private static (bool[] Black, int Width, int Height) Magnify(
            GraphicBitmap bitmap, int magX, int magY)
        {
            if (magX <= 1 && magY <= 1)
            {
                return (bitmap.Black, bitmap.Width, bitmap.Height);
            }

            int width = bitmap.Width * magX;
            int height = bitmap.Height * magY;
            var black = new bool[width * height];
            for (int y = 0; y < height; y++)
            {
                int source = y / magY * bitmap.Width;
                int target = y * width;
                for (int x = 0; x < width; x++)
                {
                    black[target + x] = bitmap.Black[source + x / magX];
                }
            }

            return (black, width, height);
        }

        private void Add(Element element)
        {
            element.Orientation = _orientation;

            // ^LR is "identical to placing an ^FR command in all current and subsequent
            // fields", so it is folded into the fields it reaches rather than trusted to
            // survive as a flag. Build lifts it back out when it covered the whole block,
            // which is why the field's own ^FR is remembered separately: the two do not
            // cancel on a printer, but a label carrying both has to regenerate with both.
            element.IsReversed = _reversed || _reverseAll;
            if (_current is { } reverseBlock)
            {
                if (reverseBlock.Elements.Count == 0)
                {
                    reverseBlock.ReverseFromFirstField = _reverseAll;
                }
                else if (_reverseAll != reverseBlock.ReverseFromFirstField)
                {
                    reverseBlock.ReverseMixed = true;
                }

                reverseBlock.OwnReverse.Add(_reversed);
            }

            // A ^FT origin is the field's bottom left, and it is kept as one rather than
            // converted to a top-left ^FO. Which matters twice over: where a ^FT field
            // prints depends on how wide its content turns out to be, so a fixed ^FO
            // would freeze it at the width of the marker the label carries at design
            // time; and a field typeset by its baseline can legitimately extend up and
            // left of its own origin, which no ^FO can express.
            element.Anchor = _typeset ? FieldAnchor.Baseline : FieldAnchor.TopLeft;

            // ZPL has no negative origins, so a label home that pushes a field off the
            // top-left is clamped rather than producing a coordinate we cannot re-emit.
            element.X = Math.Max((_originX ?? 0) + _homeX, 0);
            element.Y = Math.Max((_originY ?? 0) + _homeY, 0);
            _current?.Elements.Add(element);
        }

        /// <summary>
        /// Applies ^FH hex escapes, skipping template markers.
        ///
        /// An escape names a byte in the code page ^CI selected, not a Unicode code
        /// point, and the two part company above 0x7F: 312.zpl writes "Minist_82rio",
        /// where 0x82 is code page 850's accented e, and reading the number as a code
        /// point yields a C1 control character instead. Consecutive escapes are decoded
        /// as one run because under ^CI28 a letter costs several bytes; a single-byte
        /// code page reads the same either way. See <see cref="ZplCodePage"/>.
        ///
        /// The exception is not a nicety, it is what real files require. '_' is both
        /// ZPL's default escape character and the commonest word separator in a field
        /// name, so in a field written "^FH^FD MA,##CODIGO_BARRAS##" the "_BA" is a
        /// perfectly valid escape for 0xBA and decoding it turns the marker into
        /// ##CODIGOºRRAS##. That label is not broken: the system that fills the marker in
        /// substitutes it long before a printer sees the field, so the escape never
        /// applies to it. Three separate corpus labels are mangled without this, one of
        /// them in five different places.
        ///
        /// The generator skips markers when escaping for the same reason, so the two
        /// sides stay symmetric and the round trip holds.
        /// </summary>
        private string Unescape(string data)
        {
            if (!_hexEscapes || data.Length == 0)
            {
                return data;
            }

            var sb = new System.Text.StringBuilder(data.Length);
            var run = new List<byte>();

            void FlushRun()
            {
                if (run.Count == 0)
                {
                    return;
                }

                if (!ZplCodePage.IsModelled(_internationalSet))
                {
                    Warn($"^CI{_internationalSet} selects a character encoding this reader "
                         + $"does not model; hex-escaped text was read as code page "
                         + $"{ZplCodePage.Default} and may show the wrong characters.");
                }

                sb.Append(ZplCodePage.Decode(run.ToArray(), _internationalSet));
                run.Clear();
            }

            foreach (TemplateSegment segment in TemplateScanner.Scan(data, markers))
            {
                // A marker is not data for the printer, so it ends any run of bytes.
                FlushRun();
                if (segment.Kind != TemplateSegmentKind.Literal)
                {
                    sb.Append(segment.Text);
                    continue;
                }

                string text = segment.Text;
                for (int i = 0; i < text.Length; i++)
                {
                    // Exactly two hex digits: TryParse alone also takes " A" or "4 ".
                    if (text[i] == _hexMarker && i + 2 < text.Length &&
                        char.IsAsciiHexDigit(text[i + 1]) && char.IsAsciiHexDigit(text[i + 2]) &&
                        int.TryParse(text.AsSpan(i + 1, 2), NumberStyles.HexNumber,
                            CultureInfo.InvariantCulture, out int value))
                    {
                        run.Add((byte)value);
                        i += 2;
                    }
                    else
                    {
                        FlushRun();
                        sb.Append(text[i]);
                    }
                }
            }

            FlushRun();
            return sb.ToString();
        }

        private void ResetField()
        {
            _originX = null;
            _originY = null;
            _typeset = false;
            _orientation = Orientation.Normal;
            _haveFont = false;
            _font = ZplFont.Scalable;
            _fontHeight = 0;
            _fontWidth = 0;
            _symbology = null;
            _addCheckDigit = false;
            _dataMatrixModule = null;
            _dataMatrixEscape = null;
            _dataMatrixAspect = DataMatrixAspectRatio.Square;
            _qrMagnification = null;
            _pdf417 = null;
            _hexEscapes = false;
            _hexMarker = '_';
            _reversed = false;
            _blockWidth = 0;
            _blockMaxLines = 1;
            _blockSpacing = 0;
            _blockIndent = 0;
            _justification = TextJustification.Left;
        }

        /// <summary>
        /// ^PQ's three parameters after the quantity: the group count, the replicates of
        /// each serial number, and whether reaching a group cuts or pauses.
        ///
        /// Real files write all four, so reading only the first was leaving three on the
        /// floor: the corpus writes `^PQ1,0,0,Y` and the ZDesigner driver `^PQ1,0,1,Y`.
        /// Both of those say "no group, cut rather than pause", which is exactly nothing,
        /// and that is why nothing was ever noticed. A file that does state a group is
        /// saying something about the run, and it has to survive or be named.
        /// </summary>
        private void ReadPrintQuantity(BlockDraft block, ZplCommand command)
        {
            int group = command.Int(1);
            bool cuts = command.Arg(3).Equals("Y", StringComparison.OrdinalIgnoreCase);
            if (group > 0)
            {
                if (cuts)
                {
                    block.Print.CutAfterLabels = group;
                }
                else
                {
                    // The other half of the parameter is an operator workflow rather than
                    // a property of the label: the printer stops and waits for someone.
                    // Nothing here can carry that, so it is named rather than silently
                    // turned into a cut, which is a different machine doing a different
                    // thing to the media.
                    Warn($"{command.Prefix}{command.Code} pauses after every {group} labels, "
                        + "which is not modelled and was dropped.");
                }
            }

            // Replicates only mean anything beside a ^SN, and 0 and 1 are written
            // interchangeably for "one of each" by the files that state them at all, so
            // only a real multiplier is worth a line.
            if (command.Int(2) > 1)
            {
                Warn($"{command.Prefix}{command.Code} asks for {command.Int(2)} replicates of "
                    + "each serial number, which is not modelled and was dropped.");
            }
        }

        /// <summary>The manual spells a left-leaning ^GD as L or a backslash.</summary>
        private const string BackslashLean = "\\";

        /// <summary>^FO and ^FT take a third parameter on newer firmware: 1 right-justifies
        /// the field on its origin and 2 leaves it to the script. The model only places
        /// fields by their left edge, so a justified one would import in the wrong place
        /// without a word.</summary>
        private void WarnOnJustification(ZplCommand command)
        {
            if (command.Int(2, 0) is 1 or 2)
            {
                Warn("A field origin (^FO/^FT) asks for right or automatic justification, "
                     + "which the designer does not model; the field was placed by its left "
                     + "edge, so check where it prints.");
            }
        }

        private void Warn(string message)
        {
            if (_current is { } block && block.SeenWarnings.Add(message))
            {
                block.Warnings.Add(message);
            }
        }

        private static Orientation ToOrientation(string letter) =>
            letter.Length == 0 ? Orientation.Normal : char.ToUpperInvariant(letter[0]) switch
            {
                'R' => Orientation.Rotated90,
                'I' => Orientation.Rotated180,
                'B' => Orientation.Rotated270,
                _ => Orientation.Normal,
            };

        private static int IndexOfNth(string text, char value, int count)
        {
            int at = -1;
            for (int i = 0; i < count; i++)
            {
                at = text.IndexOf(value, at + 1);
                if (at < 0)
                {
                    return text.Length;
                }
            }

            return at;
        }
    }
}
