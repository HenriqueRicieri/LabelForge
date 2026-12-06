using BinaryKits.Zpl.Label.Elements;

using System;

namespace BinaryKits.Zpl.Viewer.CommandAnalyzers
{
    public class PrintMirrorZplCommandAnalyzer : ZplCommandAnalyzerBase
    {
        public PrintMirrorZplCommandAnalyzer(VirtualPrinter virtualPrinter) : base("^PM", virtualPrinter) { }

        public override ZplElementBase Analyze(string zplCommand)
        {
            string[] zplDataParts = this.SplitCommand(zplCommand);
            bool mirror = zplDataParts.Length > 0 &&
                          string.Equals(zplDataParts[0].Trim(), "Y", StringComparison.OrdinalIgnoreCase);
            this.VirtualPrinter.SetPrintMirror(mirror);
            return null;
        }
    }
}
