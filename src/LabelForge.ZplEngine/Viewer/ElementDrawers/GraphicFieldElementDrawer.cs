using BinaryKits.Zpl.Label;
using BinaryKits.Zpl.Label.Elements;
using BinaryKits.Zpl.Label.Helpers;
using BinaryKits.Zpl.Label.ImageConverters;

using SkiaSharp;

namespace BinaryKits.Zpl.Viewer.ElementDrawers
{
    /// <summary>
    /// Drawer for Graphic Field elements
    /// </summary>
    public class GraphicFieldElementDrawer : ElementDrawerBase
    {
        ///<inheritdoc/>
        public override bool CanDraw(ZplElementBase element)
        {
            return element is ZplGraphicField;
        }

        ///<inheritdoc/>
        public override SKPoint Draw(ZplElementBase element, DrawerOptions options, SKPoint currentPosition, InternationalFont internationalFont)
        {
            if (element is ZplGraphicField graphicField)
            {
                using SKBitmap image = graphicField.RawGrfData != null
                    ? SkiaSharpImageConverter.CreateBitmapFromGrf(graphicField.RawGrfData, graphicField.BytesPerRow)
                    : SKBitmap.Decode(ByteHelper.HexToBytes(graphicField.Data));
                if (image == null)
                {
                    return currentPosition;
                }

                float x = graphicField.PositionX;
                float y = graphicField.PositionY;

                if (graphicField.UseDefaultPosition)
                {
                    x = currentPosition.X;
                    y = currentPosition.Y;
                }

                bool useFieldTypeset = graphicField.FieldTypeset != null;
                if (useFieldTypeset)
                {
                    y -= image.Height;
                    if (y < 0)
                    {
                        y = 0;
                    }
                }

                this.skCanvas.DrawBitmap(image, x, y);
                return this.CalculateNextDefaultPosition(x, y, image.Width, image.Height, graphicField.FieldOrigin != null, Label.FieldOrientation.Normal, currentPosition);
            }

            return currentPosition;
        }
    }
}
