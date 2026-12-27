using BinaryKits.Zpl.Label.Elements;
using BinaryKits.Zpl.Viewer.CommandAnalyzers;
using BinaryKits.Zpl.Viewer.Models;

using System;
using System.Collections.Generic;
using System.Text;

namespace BinaryKits.Zpl.Viewer
{
    public class ZplAnalyzer : IZplAnalyzer
    {
        private readonly VirtualPrinter virtualPrinter;
        private readonly IPrinterStorage printerStorage;
        private readonly IFormatMerger formatMerger;
        private readonly ScalableBitmappedFontZplCommandAnalyzer scalableFontAnalyzer;
        private readonly Dictionary<int, IZplCommandAnalyzer> analyzersByPrefix;
        private readonly string labelStartCommand = "^XA";
        private readonly string labelEndCommand = "^XZ";

        public ZplAnalyzer(IPrinterStorage printerStorage, IFormatMerger formatMerger = null)
        {
            this.printerStorage = printerStorage;
            this.formatMerger = formatMerger ?? new FormatMerger();
            this.virtualPrinter = new VirtualPrinter();

            FieldDataZplCommandAnalyzer fieldDataAnalyzer = new(this.virtualPrinter);
            this.scalableFontAnalyzer = new ScalableBitmappedFontZplCommandAnalyzer(this.virtualPrinter);

            ZplCommandAnalyzerBase[] analyzers = [
                fieldDataAnalyzer,
                new AztecBarcodeZplCommandAnalyzer(this.virtualPrinter),
                new BarCodeFieldDefaultZplCommandAnalyzer(this.virtualPrinter),
                new ChangeAlphanumericDefaultFontZplCommandAnalyzer(this.virtualPrinter),
                new ChangeInternationalFontCommandAnalyzer(this.virtualPrinter),
                new Code39BarcodeZplCommandAnalyzer(this.virtualPrinter),
                new Code93BarcodeZplCommandAnalyzer(this.virtualPrinter),
                new Code128BarcodeZplCommandAnalyzer(this.virtualPrinter),
                new CodeEAN13BarcodeZplCommandAnalyzer(this.virtualPrinter),
                new CommentZplCommandAnalyzer(this.virtualPrinter),
                new DataMatrixZplCommandAnalyzer(this.virtualPrinter),
                new DownloadFormatCommandAnalyzer(this.virtualPrinter),
                new DownloadGraphicsZplCommandAnalyzer(this.virtualPrinter, this.printerStorage),
                new DownloadObjectsZplCommandAnaylzer(this.virtualPrinter, this.printerStorage),
                new FieldBlockZplCommandAnalyzer(this.virtualPrinter),
                new TextBlockZplCommandAnalyzer(this.virtualPrinter),
                new FieldHexadecimalZplCommandAnalyzer(this.virtualPrinter),
                new FieldOrientationZplCommandAnalyzer(this.virtualPrinter),
                new FieldNumberCommandAnalyzer(this.virtualPrinter),
                new FieldVariableZplCommandAnalyzer(this.virtualPrinter),
                new FieldReversePrintZplCommandAnalyzer(this.virtualPrinter),
                new LabelReversePrintZplCommandAnalyzer(this.virtualPrinter),
                new FieldSeparatorZplCommandAnalyzer(this.virtualPrinter, fieldDataAnalyzer),
                new FieldTypesetZplCommandAnalyzer(this.virtualPrinter),
                new FieldOriginZplCommandAnalzer(this.virtualPrinter),
                new GraphicBoxZplCommandAnalyzer(this.virtualPrinter),
                new GraphicCircleZplCommandAnalyzer(this.virtualPrinter),
                new GraphicDiagonalLineZplCommandAnalyzer(this.virtualPrinter),
                new GraphicEllipseZplCommandAnalyzer(this.virtualPrinter),
                new GraphicFieldZplCommandAnalyzer(this.virtualPrinter),
                new GraphicSymbolZplCommandAnalyzer(this.virtualPrinter),
                new Interleaved2of5BarcodeZplCommandAnalyzer(this.virtualPrinter),
                new ImageMoveZplCommandAnalyzer(this.virtualPrinter),
                new ImageSaveZplCommandAnalyzer(this.virtualPrinter),
                new ImageLoadZplCommandAnalyzer(this.virtualPrinter),
                new ImageDeleteZplCommandAnalyzer(this.virtualPrinter),
                new LabelHomeZplCommandAnalyzer(this.virtualPrinter),
                new LabelShiftZplCommandAnalyzer(this.virtualPrinter),
                new PrintMirrorZplCommandAnalyzer(this.virtualPrinter),
                new PrintOrientationZplCommandAnalyzer(this.virtualPrinter),
                new MaxiCodeBarcodeZplCommandAnalyzer(this.virtualPrinter),
                new QrCodeBarcodeZplCommandAnalyzer(this.virtualPrinter),
                new UpcABarcodeZplCommandAnalyzer(this.virtualPrinter),
                new UpcEBarcodeZplCommandAnalyzer(this.virtualPrinter),
                new UpcExtensionBarcodeZplCommandAnalyzer(this.virtualPrinter),
                new PDF417ZplCommandAnalyzer(this.virtualPrinter),
                new RecallFormatCommandAnalyzer(this.virtualPrinter),
                new RecallGraphicZplCommandAnalyzer(this.virtualPrinter, this.printerStorage),
                new AnsiCodabarBarcodeZplCommandAnalyzer(this.virtualPrinter),
            ];

            this.analyzersByPrefix = new Dictionary<int, IZplCommandAnalyzer>(analyzers.Length);
            for (int i = 0; i < analyzers.Length; i++)
            {
                ZplCommandAnalyzerBase analyzer = analyzers[i];
                this.analyzersByPrefix[PackPrefix(analyzer.PrinterCommandPrefix)] = analyzer;
            }
        }

        private static int PackPrefix(string prefix) =>
            (prefix[0] << 16) | (prefix[1] << 8) | prefix[2];

        private IZplCommandAnalyzer FindAnalyzer(string command)
        {
            if (command.Length >= 2 && command[0] == '^' && command[1] == 'A')
            {
                return this.scalableFontAnalyzer;
            }

            if (command.Length >= 3)
            {
                int key = (command[0] << 16) | (command[1] << 8) | command[2];
                if (this.analyzersByPrefix.TryGetValue(key, out IZplCommandAnalyzer analyzer))
                {
                    return analyzer;
                }
            }

            return null;
        }

        public AnalyzeInfo Analyze(string zplData)
        {
            List<string> zplCommands = SplitZplCommands(zplData);
            List<string> unknownCommands = [];
            List<string> errors = [];
            List<LabelInfo> labelInfos = [];
            List<ZplElementBase> elements = [];

            for (int i = 0; i < zplCommands.Count; i++)
            {
                string currentCommand = zplCommands[i];

                if (IsBoundaryCommand(currentCommand, this.labelStartCommand))
                {
                    elements.Clear();
                    this.virtualPrinter.ClearNextDownloadFormatName();
                    this.virtualPrinter.ClearNextImageSaveName();
                    continue;
                }

                if (IsBoundaryCommand(currentCommand, this.labelEndCommand))
                {
                    if (this.virtualPrinter.PrintMirror || this.virtualPrinter.PrintInvert)
                    {
                        elements.Add(new ZplLabelTransform(this.virtualPrinter.PrintMirror, this.virtualPrinter.PrintInvert));
                    }

                    labelInfos.Add(new LabelInfo
                    {
                        DownloadFormatName = this.virtualPrinter.NextDownloadFormatName,
                        ImageSaveName = this.virtualPrinter.NextImageSaveName,
                        ZplElements = elements.ToArray()
                    });
                    continue;
                }

                IZplCommandAnalyzer analyzer = this.FindAnalyzer(currentCommand);
                if (analyzer == null)
                {
                    unknownCommands.Add(currentCommand);
                    continue;
                }

                try
                {
                    ZplElementBase analyzed = analyzer.Analyze(currentCommand);
                    if (analyzed != null)
                    {
                        elements.Add(analyzed);
                    }
                }
                catch (Exception exception)
                {
                    errors.Add($"Cannot analyze command {currentCommand} {exception}");
                }
            }

            labelInfos = this.formatMerger.MergeFormats(labelInfos);

            AnalyzeInfo analyzeInfo = new()
            {
                LabelInfos = labelInfos.ToArray(),
                UnknownCommands = unknownCommands.ToArray(),
                Errors = errors.ToArray()
            };

            return analyzeInfo;
        }

        // When adding new commands: 1 per line, always upper case, comment why if possible
        private static readonly HashSet<string> ignoredCommands = new(StringComparer.OrdinalIgnoreCase)
        {
        };

        private static bool IsBoundaryCommand(string command, string boundary)
        {
            ReadOnlySpan<char> trimmed = command.AsSpan().TrimStart();
            return trimmed.Length >= boundary.Length &&
                   trimmed.Slice(0, boundary.Length).Equals(boundary.AsSpan(), StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsVerticalWhitespace(char c) =>
            c is '\n' or '\r' or '\v' or '\f';

        private static bool IsControlCommandStart(string text, int index)
        {
            int next = index + 1;
            while (next < text.Length && IsVerticalWhitespace(text[next]))
            {
                next++;
            }

            if (next >= text.Length || !char.IsAsciiLetter(text[next]))
            {
                return false;
            }

            next++;
            while (next < text.Length && IsVerticalWhitespace(text[next]))
            {
                next++;
            }

            return next < text.Length && char.IsAsciiLetter(text[next]);
        }

        private static List<string> SplitZplCommands(string zplData)
        {
            if (string.IsNullOrWhiteSpace(zplData))
            {
                return [];
            }

            char caret = '^';
            char tilde = '~';
            List<string> results = new(200);
            StringBuilder slowBuffer = null;
            bool usingSlowBuffer = false;
            int tokenStart = -1;
            int tokenEnd = -1;
            int tokenLen = 0;
            char first0 = '\0';
            char first1 = '\0';
            char first2 = '\0';
            bool sawSkippedWhitespaceInToken = false;

            void ResetToken()
            {
                usingSlowBuffer = false;
                slowBuffer?.Clear();
                tokenStart = -1;
                tokenEnd = -1;
                tokenLen = 0;
                first0 = '\0';
                first1 = '\0';
                first2 = '\0';
                sawSkippedWhitespaceInToken = false;
            }

            string FinishToken()
            {
                if (tokenLen == 0)
                {
                    ResetToken();
                    return string.Empty;
                }

                string token = usingSlowBuffer
                    ? slowBuffer.ToString()
                    : zplData.Substring(tokenStart, tokenEnd - tokenStart);
                ResetToken();
                return token;
            }

            void AppendChar(int index, char c)
            {
                if (tokenLen == 0)
                {
                    first0 = c;
                    tokenStart = index;
                    tokenEnd = index + 1;
                    tokenLen = 1;
                    return;
                }

                if (tokenLen == 1) first1 = c;
                else if (tokenLen == 2) first2 = c;

                if (!usingSlowBuffer && sawSkippedWhitespaceInToken)
                {
                    slowBuffer ??= new StringBuilder(Math.Min(zplData.Length - tokenStart, 2000));
                    slowBuffer.Append(zplData, tokenStart, tokenEnd - tokenStart);
                    usingSlowBuffer = true;
                }

                if (usingSlowBuffer)
                {
                    slowBuffer.Append(c);
                }
                else
                {
                    tokenEnd = index + 1;
                }

                tokenLen++;
            }

            for (int i = 0; i < zplData.Length; i++)
            {
                char c = zplData[i];
                if (IsVerticalWhitespace(c))
                {
                    if (tokenLen > 0)
                    {
                        sawSkippedWhitespaceInToken = true;
                    }

                    continue;
                }

                bool inFieldData = tokenLen >= 3 &&
                                   first0 == caret &&
                                   (first1 == 'F' || first1 == 'f') &&
                                   (first2 == 'D' || first2 == 'd');
                bool startsCommand = c == caret ||
                                     (c == tilde && !inFieldData && IsControlCommandStart(zplData, i));
                if (startsCommand)
                {
                    if (tokenLen > 0)
                    {
                        string command = FinishToken();

                        // all commands have at least 3 chars, even ^A because of required font parameter
                        if (command.Length > 2 && (command[0] == caret || command[0] == tilde))
                        {
                            PatchCommand(ref command, caret, tilde);

                            char l1 = char.ToUpperInvariant(command[1]);
                            char l2 = char.ToUpperInvariant(command[2]);

                            if (l1 == 'C' && l2 == 'T')
                            {
                                tilde = command.Length > 3 ? command[3] : c;
                            }
                            else if (l1 == 'C' && l2 == 'C')
                            {
                                caret = command.Length > 3 ? command[3] : c;
                            }
                            else if (ignoredCommands.Count == 0 || !ignoredCommands.Contains(command.Substring(1, 2)))
                            {
                                results.Add(command);
                            }
                        }
                        // likely invalid command
                        else if (command.Trim().Length > 0 && (command[0] == caret || command[0] == tilde))
                        {
                            string trimmed = command.Trim();
                            if (trimmed.Length > 1)
                            {
                                results.Add(trimmed);
                            }
                        }
                    }
                    else
                    {
                        ResetToken();
                    }
                }

                AppendChar(i, c);
            }

            if (tokenLen > 0)
            {
                string lastCommand = FinishToken();
                if (lastCommand.Length > 0 && (lastCommand[0] == caret || lastCommand[0] == tilde))
                {
                    PatchCommand(ref lastCommand, caret, tilde);
                    results.Add(lastCommand);
                }
            }

            return results;
        }

        private static void PatchCommand(ref string command, char caret, char tilde)
        {
            if (caret != '^' && command[0] == caret)
            {
                command = '^' + command.Substring(1);
            }

            if (tilde != '~' && command[0] == tilde)
            {
                command = '~' + command.Substring(1);
            }
        }
    }
}
