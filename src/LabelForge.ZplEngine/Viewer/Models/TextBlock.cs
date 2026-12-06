using BinaryKits.Zpl.Label;

namespace BinaryKits.Zpl.Viewer.Models
{
    public class TextBlock
    {
        public FieldOrientation FieldOrientation { get; set; } = FieldOrientation.Normal;

        public int Width { get; set; }

        public int Height { get; set; }
    }
}
