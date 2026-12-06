using System.Collections.Generic;

namespace BinaryKits.Zpl.Label.Elements
{
    public class ZplLabelTransform : ZplElementBase
    {
        public bool PrintMirror { get; }

        public bool InvertOrientation { get; }

        public ZplLabelTransform(bool printMirror, bool invertOrientation)
        {
            this.PrintMirror = printMirror;
            this.InvertOrientation = invertOrientation;
        }

        public override IEnumerable<string> Render(ZplRenderOptions context)
        {
            List<string> result = [];
            if (this.PrintMirror)
            {
                result.Add("^PMY");
            }

            if (this.InvertOrientation)
            {
                result.Add("^POI");
            }

            return result;
        }
    }
}
