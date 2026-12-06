using System.Collections.Generic;

namespace BinaryKits.Zpl.Label.Elements
{
    // ^TB - Text Block
    public class ZplTextBlock : ZplTextField
    {
        public int Width { get; }

        public int Height { get; }

        public ZplTextBlock(
            string text,
            int positionX,
            int positionY,
            int width,
            int height,
            ZplFont font,
            NewLineConversionMethod newLineConversion = NewLineConversionMethod.ToZplNewLine,
            char? hexadecimalIndicator = null,
            bool reversePrint = false,
            bool bottomToTop = false,
            bool useDefaultPosition = false)
            : base(text, positionX, positionY, font, newLineConversion, hexadecimalIndicator, reversePrint, bottomToTop, useDefaultPosition: useDefaultPosition)
        {
            this.Width = width;
            this.Height = height;
        }

        public override IEnumerable<string> Render(ZplRenderOptions context)
        {
            List<string> result = [];
            result.AddRange(this.Font.Render(context));
            result.AddRange(this.RenderPosition(context));
            result.Add($"^TB{this.RenderFieldOrientation(this.Font.FieldOrientation)},{context.Scale(this.Width)},{context.Scale(this.Height)}");
            result.Add(this.RenderFieldDataSection());
            return result;
        }
    }
}
