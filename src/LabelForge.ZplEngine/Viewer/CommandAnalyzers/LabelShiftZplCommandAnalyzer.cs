using BinaryKits.Zpl.Label.Elements;

namespace BinaryKits.Zpl.Viewer.CommandAnalyzers
{
    public class LabelShiftZplCommandAnalyzer : ZplCommandAnalyzerBase
    {
        public LabelShiftZplCommandAnalyzer(VirtualPrinter virtualPrinter) : base("^LS", virtualPrinter) { }

        public override ZplElementBase Analyze(string zplCommand)
        {
            string[] zplDataParts = this.SplitCommand(zplCommand);
            int shift = 0;
            if (zplDataParts.Length > 0 && int.TryParse(zplDataParts[0], out int parsed))
            {
                shift = parsed;
            }

            this.VirtualPrinter.SetLabelShift(shift);
            return null;
        }
    }
}
