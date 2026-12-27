using BinaryKits.Zpl.Label.Elements;
using BinaryKits.Zpl.Viewer.Helpers;
using System;

namespace BinaryKits.Zpl.Viewer.CommandAnalyzers
{
    public class GraphicFieldZplCommandAnalyzer : ZplCommandAnalyzerBase
    {
        public GraphicFieldZplCommandAnalyzer(VirtualPrinter virtualPrinter) : base("^GF", virtualPrinter) { }

        ///<inheritdoc/>
        public override ZplElementBase Analyze(string zplCommand)
        {
            int binaryByteCount = 0;
            int graphicFieldCount = 0;
            int bytesPerRow = 0;

            int x = 0;
            int y = 0;
            bool bottomToTop = false;
            bool useDefaultPosition = false;

            if (this.VirtualPrinter.NextElementPosition != null)
            {
                x = this.VirtualPrinter.NextElementPosition.X;
                y = this.VirtualPrinter.NextElementPosition.Y;

                bottomToTop = this.VirtualPrinter.NextElementPosition.CalculateFromBottom;
                useDefaultPosition = this.VirtualPrinter.NextElementPosition.UseDefaultPosition;
            }

            // Locate the fourth comma before splitting so we never split large graphic payloads on ','.
            int indexOfFourthComma = this.IndexOfNthCharacter(zplCommand, 4, ',');
            if (indexOfFourthComma < 0)
            {
                throw new FormatException("Invalid graphic field command.");
            }

            ReadOnlySpan<char> header = zplCommand.AsSpan(
                this.PrinterCommandPrefix.Length,
                indexOfFourthComma - this.PrinterCommandPrefix.Length);

            int part0End = header.IndexOf(',');
            ReadOnlySpan<char> part0 = header.Slice(0, part0End).Trim();
            char compressionType = part0.Length > 0 ? part0[0] : 'A';

            ReadOnlySpan<char> rest = header.Slice(part0End + 1);
            int part1End = rest.IndexOf(',');
            if (int.TryParse(rest.Slice(0, part1End).Trim(), out int tmpint))
            {
                binaryByteCount = tmpint;
            }

            rest = rest.Slice(part1End + 1);
            int part2End = rest.IndexOf(',');
            if (int.TryParse(rest.Slice(0, part2End).Trim(), out tmpint))
            {
                graphicFieldCount = tmpint;
            }

            ReadOnlySpan<char> part3 = rest.Slice(part2End + 1).Trim();
            if (int.TryParse(part3, out tmpint))
            {
                bytesPerRow = tmpint;
            }

            ReadOnlySpan<char> dataSpan = zplCommand.AsSpan(indexOfFourthComma + 1).TrimStart();
            byte[] grfImageData = ImageHelper.GetImageBytes(dataSpan, bytesPerRow, binaryByteCount);

            return new ZplGraphicField(x, y, binaryByteCount, graphicFieldCount, bytesPerRow, grfImageData, bottomToTop, useDefaultPosition, compressionType);
        }
    }
}
