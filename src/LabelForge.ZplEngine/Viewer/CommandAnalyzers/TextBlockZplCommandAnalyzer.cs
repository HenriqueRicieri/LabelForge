using BinaryKits.Zpl.Label;
using BinaryKits.Zpl.Label.Elements;
using BinaryKits.Zpl.Viewer.Models;

namespace BinaryKits.Zpl.Viewer.CommandAnalyzers
{
    public class TextBlockZplCommandAnalyzer : ZplCommandAnalyzerBase
    {
        public TextBlockZplCommandAnalyzer(VirtualPrinter virtualPrinter) : base("^TB", virtualPrinter) { }

        public override ZplElementBase Analyze(string zplCommand)
        {
            string[] zplDataParts = this.SplitCommand(zplCommand);

            FieldOrientation orientation = zplDataParts.Length > 0 && !string.IsNullOrWhiteSpace(zplDataParts[0])
                ? this.ConvertFieldOrientation(zplDataParts[0])
                : this.VirtualPrinter.FieldOrientation;

            int width = 1;
            int height = 1;

            if (zplDataParts.Length > 1 && int.TryParse(zplDataParts[1], out int parsedWidth) && parsedWidth > 0)
            {
                width = parsedWidth;
            }

            if (zplDataParts.Length > 2 && int.TryParse(zplDataParts[2], out int parsedHeight) && parsedHeight > 0)
            {
                height = parsedHeight;
            }

            this.VirtualPrinter.SetNextElementTextBlock(new TextBlock
            {
                FieldOrientation = orientation,
                Width = width,
                Height = height
            });

            return null;
        }
    }
}
