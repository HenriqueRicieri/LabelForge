using System.Globalization;
using LabelForge.Core.Model;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;

namespace LabelForge.Core.Io;

public static partial class ZplDocumentImport
{
    private sealed partial class ParseState
    {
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
                if (definition.Kind == VariableKind.Counter &&
                    definition.CounterStart == counter.CounterStart &&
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

        private string ExtractClockPlaceholders(string data)
        {
            if (_clockSecondaryIndicator is { } secondary &&
                data.Contains(secondary, StringComparison.Ordinal))
            {
                Warn($"^FC secondary clock indicator '{secondary}' is not modelled and was kept as literal text.");
            }

            if (_clockTertiaryIndicator is { } tertiary &&
                data.Contains(tertiary, StringComparison.Ordinal))
            {
                Warn($"^FC tertiary clock indicator '{tertiary}' is not modelled and was kept as literal text.");
            }

            if (_clockIndicator is not { } indicator)
            {
                return data;
            }

            string result = ZplClockFormat.ExtractFromFieldData(
                data,
                indicator,
                netFormat => markers.Marker(ClockNameFor(netFormat)),
                out IReadOnlyList<string> clockWarnings);

            foreach (string warning in clockWarnings)
            {
                Warn(warning);
            }

            return result;
        }

        private string ClockNameFor(string netFormat)
        {
            if (_current is not { } block)
            {
                return ClockVariableName;
            }

            foreach ((string existing, VariableDefinition definition) in block.Variables)
            {
                if (definition.Kind == VariableKind.Clock &&
                    definition.UsePrinterClock &&
                    string.Equals(definition.ClockFormat, netFormat, StringComparison.Ordinal))
                {
                    return existing;
                }
            }

            string name = ClockVariableName;
            for (int i = 2; block.Variables.ContainsKey(name) || ReservedNames.Contains(name); i++)
            {
                name = ClockVariableName + i.ToString(CultureInfo.InvariantCulture);
            }

            block.Variables[name] = new VariableDefinition
            {
                Kind = VariableKind.Clock,
                ClockFormat = netFormat,
                UsePrinterClock = true,
            };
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
    }
}
