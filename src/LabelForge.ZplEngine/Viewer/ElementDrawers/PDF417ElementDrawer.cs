using BinaryKits.Zpl.Label;
using BinaryKits.Zpl.Label.Elements;
using BinaryKits.Zpl.Viewer.Helpers;

using SkiaSharp;

using System;
using System.Collections.Generic;

using ZXing;
using ZXing.Common;
using ZXing.PDF417;
using ZXing.PDF417.Internal;

namespace BinaryKits.Zpl.Viewer.ElementDrawers
{
    /// <summary>
    /// Drawer for PDF417 Barcode elements
    /// </summary>
    public class Pdf417ElementDrawer : BarcodeDrawerBase
    {
        ///<inheritdoc/>
        public override bool CanDraw(ZplElementBase element)
        {
            return element is ZplPDF417;
        }

        ///<inheritdoc/>
        public override SKPoint Draw(ZplElementBase element, DrawerOptions options, SKPoint currentPosition, InternationalFont internationalFont)
        {
            if (element is ZplPDF417 pdf417)
            {
                if (pdf417.Height == 0)
                {
                    throw new Exception("PDF417 Height is set to zero.");
                }

                string content = pdf417.Content;
                if (pdf417.HexadecimalIndicator is char hexIndicator)
                {
                    content = content.ReplaceHexEscapes(hexIndicator, internationalFont);
                }

                if (string.IsNullOrWhiteSpace(content))
                {
                    throw new Exception("PDF147 Content is empty.");
                }

                float x = pdf417.PositionX;
                float y = pdf417.PositionY;

                if (pdf417.UseDefaultPosition)
                {
                    x = currentPosition.X;
                    y = currentPosition.Y;
                }

                int mincols, maxcols, minrows, maxrows;
                if (pdf417.Rows != null)
                {
                    minrows = pdf417.Rows.Value;
                    maxrows = pdf417.Rows.Value;
                }
                else
                {
                    minrows = 3;
                    maxrows = 90;
                }

                if (pdf417.Columns != null)
                {
                    mincols = pdf417.Columns.Value;
                    maxcols = pdf417.Columns.Value;
                }
                else
                {
                    mincols = 1;
                    maxcols = 30;

                    if (pdf417.Rows != null)
                    {
                        //When column count isn't defined, and rows count is,
                        // the col/row ratio is calculated using the algorithm in: ZXing.PDF417.Internal.PDF417.determineDimensions
                        // to allow a range for that algorithm, we divide the given row amount by 2.
                        // as the algorithm goes from highest to lowest, this usually produces an acceptable result 
                        minrows /= 2;
                    }
                }

                PDF417Writer writer = new();
                Dictionary<EncodeHintType, object> hints = new() {
                    // { EncodeHintType.CHARACTER_SET, "ISO-8859-1" },
                    { EncodeHintType.PDF417_COMPACT, pdf417.Compact },
                    //{ EncodeHintType.PDF417_AUTO_ECI, true },
                    //{ EncodeHintType.DISABLE_ECI, true },
                    { EncodeHintType.PDF417_COMPACTION, Compaction.AUTO},
                    { EncodeHintType.PDF417_ASPECT_RATIO, PDF417AspectRatio.A3 }, // height of a single bar relative to width
                    { EncodeHintType.PDF417_IMAGE_ASPECT_RATIO, 1.0f }, // zpl default 2.0f, proportions of columns to rows //1.0f looks closer to printed Zebra label
                    { EncodeHintType.MARGIN, 0 }, // its an int
                    { EncodeHintType.ERROR_CORRECTION, ConvertErrorCorrection(pdf417.SecurityLevel) },
                    { EncodeHintType.PDF417_DIMENSIONS, new Dimensions(mincols, maxcols, minrows, maxrows) },
                };

                BitMatrix default_bitmatrix = Upright(writer.encode(content, BarcodeFormat.PDF_417, 0, 0, hints));

                // PDF417_ASPECT_RATIO set to 3, we need to multiply that with pdf417.ModuleWidth (defined by ^BY)
                int effScale = pdf417.ModuleWidth == 0 || pdf417.ModuleWidth == 1 ? 1 : pdf417.ModuleWidth;
                int oldBarHeight = pdf417.ModuleWidth * 3;
                int drawWidth = default_bitmatrix.Width * effScale;
                int drawHeight;

                SKImage image;
                if (pdf417.Height == oldBarHeight || pdf417.Height == 0)
                {
                    drawHeight = default_bitmatrix.Height * effScale;
                    image = BitMatrixToSKImage(default_bitmatrix);
                }
                else
                {
                    if (oldBarHeight <= 0)
                    {
                        return currentPosition;
                    }

                    int rows = (default_bitmatrix.Height * effScale) / oldBarHeight;
                    if (rows <= 0 || default_bitmatrix.Width <= 0)
                    {
                        return currentPosition;
                    }

                    drawHeight = rows * pdf417.Height;
                    image = BuildScaledPdf417Image(default_bitmatrix, rows, oldBarHeight, effScale);
                }

                using (image)
                {
                    this.DrawBarcode(image, x, y, drawWidth, drawHeight, drawWidth, drawHeight, pdf417.FieldOrigin != null, pdf417.FieldOrientation);
                }

                return this.CalculateNextDefaultPosition(x, y, drawWidth, drawHeight, pdf417.FieldOrigin != null, pdf417.FieldOrientation, currentPosition);
            }

            return currentPosition;
        }

        /// <summary>
        /// The writer turns a symbol that is taller than wide a quarter turn counterclockwise
        /// to fit the landscape area it assumes. An upright symbol starts with the eight black
        /// and one white module of the start pattern; a turned one starts with a solid edge.
        /// </summary>
        private static BitMatrix Upright(BitMatrix matrix)
        {
            bool upright = !matrix[8, 0];
            for (int x = 0; x < 8 && upright; x++)
            {
                upright = matrix[x, 0];
            }

            if (upright)
            {
                return matrix;
            }

            BitMatrix turned = new(matrix.Height, matrix.Width);
            for (int y = 0; y < turned.Height; y++)
            {
                for (int x = 0; x < turned.Width; x++)
                {
                    turned[x, y] = matrix[y, matrix.Height - 1 - x];
                }
            }

            return turned;
        }

        private static unsafe SKImage BuildScaledPdf417Image(BitMatrix matrix, int rows, int oldBarHeight, int effScale)
        {
            const uint opaqueBlack = 0xFF000000u;
            int width = matrix.Width;
            var info = new SKImageInfo(width, rows, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var bitmap = new SKBitmap(info);
            byte* basePtr = (byte*)bitmap.GetPixels().ToPointer();
            int rowBytes = bitmap.RowBytes;
            BitArray rowBuffer = new(width);

            for (int r = 0; r < rows; r++)
            {
                int srcRow = (r * oldBarHeight) / effScale;
                rowBuffer = matrix.getRow(srcRow, rowBuffer);
                uint* dstRow = (uint*)(basePtr + (long)r * rowBytes);
                for (int col = 0; col < width; col++)
                {
                    dstRow[col] = rowBuffer[col] ? opaqueBlack : 0u;
                }
            }

            bitmap.SetImmutable();
            return SKImage.FromBitmap(bitmap);
        }

        private static PDF417ErrorCorrectionLevel ConvertErrorCorrection(int correction)
        {
            return correction switch
            {
                0 => PDF417ErrorCorrectionLevel.L0,
                1 => PDF417ErrorCorrectionLevel.L1,
                2 => PDF417ErrorCorrectionLevel.L2,
                3 => PDF417ErrorCorrectionLevel.L3,
                4 => PDF417ErrorCorrectionLevel.L4,
                5 => PDF417ErrorCorrectionLevel.L5,
                6 => PDF417ErrorCorrectionLevel.L6,
                7 => PDF417ErrorCorrectionLevel.L7,
                8 => PDF417ErrorCorrectionLevel.L8,
                _ => PDF417ErrorCorrectionLevel.AUTO,
            };
        }
    }
}
