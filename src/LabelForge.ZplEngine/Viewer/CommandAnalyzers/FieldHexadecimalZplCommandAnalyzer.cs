using System;
using BinaryKits.Zpl.Label.Elements;

namespace BinaryKits.Zpl.Viewer.CommandAnalyzers
{
    public class FieldHexadecimalZplCommandAnalyzer : ZplCommandAnalyzerBase
    {
        public FieldHexadecimalZplCommandAnalyzer(VirtualPrinter virtualPrinter) : base("^FH", virtualPrinter) { }

        ///<inheritdoc/>
        public override ZplElementBase Analyze(string zplCommand)
        {
            char indicator = '_';
            ReadOnlySpan<char> trimmed = zplCommand.AsSpan(this.PrinterCommandPrefix.Length).Trim();
            if (trimmed.Length > 0 && trimmed[0] != ',')
            {
                indicator = trimmed[0];
            }

            this.VirtualPrinter.SetNextElementFieldHexadecimalIndicator(indicator);

            return null;
        }
    }
}
