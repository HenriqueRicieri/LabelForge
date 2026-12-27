using BinaryKits.Zpl.Label.Elements;

using System;
using System.Text.RegularExpressions;

namespace BinaryKits.Zpl.Viewer.CommandAnalyzers
{
    public class RecallGraphicZplCommandAnalyzer : ZplCommandAnalyzerBase
    {
        private static readonly Regex commandRegex = new(@"^\^XG(\w:)?(.*?\..+?)(?:,(\d*))?(?:,(\d*))?$", RegexOptions.Compiled);
        private readonly IPrinterStorage printerStorage;

        public RecallGraphicZplCommandAnalyzer(VirtualPrinter virtualPrinter) : base("^XG", virtualPrinter) { }

        public RecallGraphicZplCommandAnalyzer(VirtualPrinter virtualPrinter, IPrinterStorage printerStorage)
            : base("^XG", virtualPrinter)
        {
            this.printerStorage = printerStorage;
        }

        ///<inheritdoc/>
        public override ZplElementBase Analyze(string zplCommand)
        {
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

            Match commandMatch = commandRegex.Match(zplCommand);

            if (commandMatch.Success)
            {
                char storageDevice = commandMatch.Groups[1].Success ? commandMatch.Groups[1].Value[0] : 'R';
                string imageName = commandMatch.Groups[2].Value;
                int magnificationFactorX = commandMatch.Groups[3].Success && int.TryParse(commandMatch.Groups[3].Value, out int parsedMx)
                    ? Math.Clamp(parsedMx, 1, 10)
                    : 1;
                int magnificationFactorY = commandMatch.Groups[4].Success && int.TryParse(commandMatch.Groups[4].Value, out int parsedMy)
                    ? Math.Clamp(parsedMy, 1, 10)
                    : 1;

                if (this.printerStorage != null && string.IsNullOrEmpty(this.VirtualPrinter.NextDownloadFormatName))
                {
                    if (this.printerStorage is PrinterStorage concreteStorage &&
                        concreteStorage.TryGetGrf(storageDevice, imageName, out StoredGrfGraphic grf))
                    {
                        return new ZplRecallGraphic(x, y, storageDevice, imageName, magnificationFactorX, magnificationFactorY, bottomToTop, useDefaultPosition, grf, null, true);
                    }

                    byte[] bytes = this.printerStorage.GetFile(storageDevice, imageName);
                    return new ZplRecallGraphic(x, y, storageDevice, imageName, magnificationFactorX, magnificationFactorY, bottomToTop, useDefaultPosition, null, bytes.Length > 0 ? bytes : null, true);
                }

                return new ZplRecallGraphic(x, y, storageDevice, imageName, magnificationFactorX, magnificationFactorY, bottomToTop, useDefaultPosition);
            }

            return null;
        }
    }
}
