using BinaryKits.Zpl.Label;
using BinaryKits.Zpl.Label.Elements;
using BinaryKits.Zpl.Viewer.Helpers;

using SkiaSharp;

using System;
using System.Text;

using ZXing;
using ZXing.Common;
using ZXing.Datamatrix;
using ZXing.Datamatrix.Encoder;

namespace BinaryKits.Zpl.Viewer.ElementDrawers
{
    /// <summary>
    /// Drawer for Data Matrix Barcode elements
    /// </summary>
    public class DataMatrixElementDrawer : BarcodeDrawerBase
    {
        ///<inheritdoc/>
        public override bool CanDraw(ZplElementBase element)
        {
            return element is ZplDataMatrix;
        }

        ///<inheritdoc/>
        public override SKPoint Draw(ZplElementBase element, DrawerOptions options, SKPoint currentPosition, InternationalFont internationalFont)
        {
            if (element is ZplDataMatrix dataMatrix)
            {
                if (dataMatrix.Height == 0)
                {
                    throw new System.Exception("Matrix Height is set to zero.");
                }

                if (string.IsNullOrWhiteSpace(dataMatrix.Content))
                {
                    throw new System.Exception("Matrix Content is empty.");
                }

                float x = dataMatrix.PositionX;
                float y = dataMatrix.PositionY;

                if (dataMatrix.UseDefaultPosition)
                {
                    x = currentPosition.X;
                    y = currentPosition.Y;
                }

                string content = dataMatrix.Content;
                if (dataMatrix.HexadecimalIndicator is char hexIndicator)
                {
                    content = content.ReplaceHexEscapes(hexIndicator, internationalFont);
                }

                char esc = dataMatrix.EscapeCharacter == '\0' ? '_' : dataMatrix.EscapeCharacter;
                BitMatrix result = Encode(content, esc, dataMatrix.AspectRatio == 2);

                int drawWidth = result.Width * dataMatrix.Height;
                int drawHeight = result.Height * dataMatrix.Height;
                using SKImage image = BitMatrixToSKImage(result);
                this.DrawBarcode(image, x, y, drawWidth, drawHeight, dataMatrix.FieldOrigin != null, dataMatrix.FieldOrientation);

                return this.CalculateNextDefaultPosition(x, y, drawWidth, drawHeight, dataMatrix.FieldOrigin != null, dataMatrix.FieldOrientation, currentPosition);
            }

            return currentPosition;
        }

        /// <summary>The symbol drawn for this field data. Throws an
        /// <see cref="ArgumentException"/> for data no Data Matrix holds.</summary>
        public static BitMatrix Encode(string content, char esc, bool rectangular)
        {
            // Honor ZPL ^BX escape character (default '_') for GS1 FNC1 (^BX...,,,,g):
            // leading <esc>1 enables GS1 mode, mid-payload <esc>1 becomes ASCII 29 (GS),
            // and doubled <esc><esc> unescapes to a literal escape character.
            bool gs1Mode = false;
            string fnc1Token = string.Concat(esc, "1");
            if (content.StartsWith(fnc1Token, StringComparison.Ordinal))
            {
                gs1Mode = true;
                content = DecodeDataMatrixEscapes(content.Substring(2), esc);
            }
            else if (esc == '_' && content.StartsWith("~1", StringComparison.Ordinal))
            {
                // Legacy Zebra firmware default (~1) when g was omitted.
                gs1Mode = true;
                content = DecodeDataMatrixEscapes(content.Substring(2), '~');
            }
            else if (content.Length > 0 && content[0] == '\u001D')
            {
                gs1Mode = true;
                content = content.Substring(1);
            }

            DataMatrixWriter writer = new();
            SymbolShapeHint preferredShape = rectangular
                ? SymbolShapeHint.FORCE_RECTANGLE
                : SymbolShapeHint.FORCE_SQUARE;

            try
            {
                DatamatrixEncodingOptions encodingOptions = new()
                {
                    SymbolShape = preferredShape,
                    CompactEncoding = gs1Mode,
                    GS1Format = gs1Mode
                };
                return writer.encode(content, BarcodeFormat.DATA_MATRIX, 0, 0, encodingOptions.Hints);
            }
            catch (ArgumentException) when (preferredShape == SymbolShapeHint.FORCE_RECTANGLE)
            {
                // Payload exceeds classic ISO/IEC 16022 rectangular capacity (16x48); fall back to square as printers do.
                DatamatrixEncodingOptions fallbackOptions = new()
                {
                    SymbolShape = SymbolShapeHint.FORCE_SQUARE,
                    CompactEncoding = gs1Mode,
                    GS1Format = gs1Mode
                };
                return writer.encode(content, BarcodeFormat.DATA_MATRIX, 0, 0, fallbackOptions.Hints);
            }
        }

        private static string DecodeDataMatrixEscapes(string raw, char esc)
        {
            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                if (raw[i] == esc && i + 1 < raw.Length)
                {
                    char next = raw[i + 1];
                    if (next == '1')
                    {
                        sb.Append('\u001D');
                        i++;
                        continue;
                    }

                    if (next == esc)
                    {
                        sb.Append(esc);
                        i++;
                        continue;
                    }
                }

                sb.Append(raw[i]);
            }

            return sb.ToString();
        }
    }
}
