using BinaryKits.Zpl.Label.Elements;
using BinaryKits.Zpl.Label.ImageConverters;
using BinaryKits.Zpl.Viewer.Helpers;

using System;

namespace BinaryKits.Zpl.Viewer.CommandAnalyzers
{
    public class DownloadGraphicsZplCommandAnalyzer : ZplCommandAnalyzerBase
    {
        private readonly IPrinterStorage printerStorage;

        public DownloadGraphicsZplCommandAnalyzer(VirtualPrinter virtualPrinter, IPrinterStorage printerStorage)
            : base("~DG", virtualPrinter)
        {
            this.printerStorage = printerStorage;
        }

        ///<inheritdoc/>
        public override ZplElementBase Analyze(string zplCommand)
        {
            if (!TryParseHeader(
                    zplCommand,
                    out char storageDevice,
                    out string imageName,
                    out int totalNumberOfBytesInGraphic,
                    out int numberOfBytesPerRow,
                    out int dataStart))
            {
                return null;
            }

            ReadOnlySpan<char> dataSpan = zplCommand.AsSpan(dataStart);
            byte[] grfImageData = ImageHelper.GetImageBytes(dataSpan, numberOfBytesPerRow, totalNumberOfBytesInGraphic);

            if (this.printerStorage is PrinterStorage concreteStorage)
            {
                concreteStorage.AddGrf(storageDevice, imageName, grfImageData, numberOfBytesPerRow);
            }
            else
            {
                SkiaSharpImageConverter converter = new();
                byte[] imageData = converter.ConvertImage(grfImageData, numberOfBytesPerRow);
                this.printerStorage.AddFile(storageDevice, imageName, imageData);
            }

            return null;
        }

        private static bool TryParseHeader(
            string zplCommand,
            out char storageDevice,
            out string imageName,
            out int totalBytes,
            out int bytesPerRow,
            out int dataStart)
        {
            storageDevice = 'R';
            imageName = string.Empty;
            totalBytes = 0;
            bytesPerRow = 0;
            dataStart = 0;

            if (zplCommand.Length < 4 || !zplCommand.StartsWith("~DG", StringComparison.Ordinal))
            {
                return false;
            }

            int c1 = zplCommand.IndexOf(',', 3);
            if (c1 < 0)
            {
                return false;
            }

            int c2 = zplCommand.IndexOf(',', c1 + 1);
            if (c2 < 0)
            {
                return false;
            }

            int c3 = zplCommand.IndexOf(',', c2 + 1);
            if (c3 < 0 || c3 + 1 >= zplCommand.Length)
            {
                return false;
            }

            ReadOnlySpan<char> namePart = zplCommand.AsSpan(3, c1 - 3);
            if (namePart.Length >= 2 && namePart[1] == ':' && (char.IsLetterOrDigit(namePart[0]) || namePart[0] == '_'))
            {
                storageDevice = namePart[0];
                namePart = namePart.Slice(2);
            }

            int dot = namePart.IndexOf('.');
            if (dot < 0 || dot == namePart.Length - 1)
            {
                return false;
            }

            ReadOnlySpan<char> totalSpan = zplCommand.AsSpan(c1 + 1, c2 - c1 - 1);
            ReadOnlySpan<char> rowSpan = zplCommand.AsSpan(c2 + 1, c3 - c2 - 1);
            if (!IsAllAsciiDigits(totalSpan) || !IsAllAsciiDigits(rowSpan))
            {
                return false;
            }

            _ = int.TryParse(totalSpan, out totalBytes);
            _ = int.TryParse(rowSpan, out bytesPerRow);
            imageName = namePart.ToString();
            dataStart = c3 + 1;
            return true;
        }

        private static bool IsAllAsciiDigits(ReadOnlySpan<char> span)
        {
            if (span.IsEmpty)
            {
                return false;
            }

            for (int i = 0; i < span.Length; i++)
            {
                if (!char.IsAsciiDigit(span[i]))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
