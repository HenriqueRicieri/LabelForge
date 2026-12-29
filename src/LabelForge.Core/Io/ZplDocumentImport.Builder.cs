using System.Globalization;
using LabelForge.Core.Model;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;

namespace LabelForge.Core.Io;

public static partial class ZplDocumentImport
{
    private sealed partial class ParseState
    {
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
            document.TextEncoding = block.TextEncoding;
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
                CultureInfo.InvariantCulture,
                "The file states {0}, so it was measured from what the label draws: "
                + "{1:0.#} by {2:0.#} mm at {3:0} dpi. Set the real size if you know it.",
                missing,
                document.WidthMm,
                document.HeightMm,
                document.Dpmm * 25.4);
        }

        private void Add(Element element)
        {
            element.Orientation = _orientation;
            element.FieldHexIndicator = _markerHexIndicator;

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
            if (sources != null && labelIndex == _blocks.Count - 1)
            {
                // Link to the field that actually produced the element. Counting ^FS
                // commands also counts comments and unsupported or empty fields.
                ZplCommandSpan start = _origin ?? _command;
                sources[element.Id] = new(start.Line, _command.Line, start.Offset, _command.Offset + _command.Length);
            }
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
    }
}
