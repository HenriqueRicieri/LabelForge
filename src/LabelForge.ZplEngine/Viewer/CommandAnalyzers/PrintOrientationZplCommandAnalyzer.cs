using BinaryKits.Zpl.Label.Elements;

using System;

namespace BinaryKits.Zpl.Viewer.CommandAnalyzers
{
    public class PrintOrientationZplCommandAnalyzer : ZplCommandAnalyzerBase
    {
        public PrintOrientationZplCommandAnalyzer(VirtualPrinter virtualPrinter) : base("^PO", virtualPrinter) { }

        public override ZplElementBase Analyze(string zplCommand)
        {
            string[] zplDataParts = this.SplitCommand(zplCommand);
            bool invert = zplDataParts.Length > 0 &&
                          string.Equals(zplDataParts[0].Trim(), "I", StringComparison.OrdinalIgnoreCase);
            this.VirtualPrinter.SetPrintInvert(invert);
            return null;
        }
    }
}
