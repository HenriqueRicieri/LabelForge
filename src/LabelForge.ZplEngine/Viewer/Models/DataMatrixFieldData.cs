using BinaryKits.Zpl.Label;

namespace BinaryKits.Zpl.Viewer.Models
{
    public class DataMatrixFieldData : FieldDataBase
    {
        public FieldOrientation FieldOrientation { get; set; }
        public int Height { get; set; }
        public QualityLevel QualityLevel { get; set; }
        public char EscapeCharacter { get; set; } = '_';
        public int AspectRatio { get; set; } = 1;
    }
}
