using SkiaSharp;
using SkiaSharp.HarfBuzz;

using System;
using System.Collections.Generic;

using ZXing.Common;

namespace BinaryKits.Zpl.Viewer.ElementDrawers
{
    /// <summary>
    /// Base clase for Barcode element drawers
    /// </summary>
    public abstract class BarcodeDrawerBase : ElementDrawerBase
    {
        private const uint OpaqueBlackBgra = 0xFF000000u;
        private static readonly SKSamplingOptions NearestSampling = new(SKFilterMode.Nearest, SKMipmapMode.None);

        /// <summary>
        /// Minimum acceptable magin between a barcode and its interpretation line, in pixels
        /// </summary>
        protected const float MIN_LABEL_MARGIN = 5f;

        protected void DrawBarcode(byte[] barcodeImageData, float x, float y, int barcodeWidth, int barcodeHeight, bool useFieldOrigin, Label.FieldOrientation fieldOrientation)
        {
            using SKBitmap decoded = SKBitmap.Decode(barcodeImageData);
            if (decoded == null)
            {
                return;
            }

            this.DrawBarcode(decoded, x, y, barcodeWidth, barcodeHeight, useFieldOrigin, fieldOrientation);
        }

        protected void DrawBarcode(SKBitmap barcodeBitmap, float x, float y, int barcodeWidth, int barcodeHeight, bool useFieldOrigin, Label.FieldOrientation fieldOrientation)
        {
            using (new SKAutoCanvasRestore(this.skCanvas))
            {
                SKMatrix matrix = GetRotationMatrix(x, y, barcodeWidth, barcodeHeight, useFieldOrigin, fieldOrientation);
                if (!useFieldOrigin)
                {
                    y -= barcodeHeight;
                    if (y < 0)
                    {
                        y = 0;
                    }
                }

                if (matrix != SKMatrix.Empty)
                {
                    this.skCanvas.Concat(matrix);
                }

                this.skCanvas.DrawBitmap(barcodeBitmap, x, y);
            }
        }

        protected void DrawBarcode(SKImage barcodeImage, float x, float y, int barcodeWidth, int barcodeHeight, bool useFieldOrigin, Label.FieldOrientation fieldOrientation)
        {
            this.DrawBarcode(barcodeImage, x, y, barcodeWidth, barcodeHeight, barcodeWidth, barcodeHeight, useFieldOrigin, fieldOrientation);
        }

        protected void DrawBarcode(SKImage barcodeImage, float x, float y, int drawWidth, int drawHeight, int barcodeWidth, int barcodeHeight, bool useFieldOrigin, Label.FieldOrientation fieldOrientation)
        {
            using (new SKAutoCanvasRestore(this.skCanvas))
            {
                SKMatrix matrix = GetRotationMatrix(x, y, barcodeWidth, barcodeHeight, useFieldOrigin, fieldOrientation);
                if (!useFieldOrigin)
                {
                    y -= barcodeHeight;
                    if (y < 0)
                    {
                        y = 0;
                    }
                }

                if (matrix != SKMatrix.Empty)
                {
                    this.skCanvas.Concat(matrix);
                }

                this.skCanvas.DrawImage(barcodeImage, SKRect.Create(x, y, drawWidth, drawHeight), NearestSampling);
            }
        }

        protected static unsafe SKImage BoolArrayToSKImage(bool[] array)
        {
            var info = new SKImageInfo(array.Length, 1, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var bitmap = new SKBitmap(info);
            uint* rowPtr = (uint*)bitmap.GetPixels().ToPointer();
            for (int col = 0; col < array.Length; col++)
            {
                rowPtr[col] = array[col] ? OpaqueBlackBgra : 0u;
            }

            bitmap.SetImmutable();
            return SKImage.FromBitmap(bitmap);
        }

        protected static unsafe SKImage BoolArrayWithMaskToSKImage(bool[] array, bool[] mask)
        {
            var info = new SKImageInfo(array.Length, 1, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var bitmap = new SKBitmap(info);
            uint* rowPtr = (uint*)bitmap.GetPixels().ToPointer();
            for (int col = 0; col < array.Length; col++)
            {
                rowPtr[col] = array[col] && mask[col] ? OpaqueBlackBgra : 0u;
            }

            bitmap.SetImmutable();
            return SKImage.FromBitmap(bitmap);
        }

        protected static unsafe SKImage BitMatrixToSKImage(BitMatrix matrix)
        {
            int width = matrix.Width;
            int height = matrix.Height;
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var bitmap = new SKBitmap(info);
            byte* basePtr = (byte*)bitmap.GetPixels().ToPointer();
            int rowBytes = bitmap.RowBytes;
            BitArray rowBuffer = new(width);

            for (int row = 0; row < height; row++)
            {
                rowBuffer = matrix.getRow(row, rowBuffer);
                uint* dstRow = (uint*)(basePtr + (long)row * rowBytes);
                for (int col = 0; col < width; col++)
                {
                    dstRow[col] = rowBuffer[col] ? OpaqueBlackBgra : 0u;
                }
            }

            bitmap.SetImmutable();
            return SKImage.FromBitmap(bitmap);
        }

        protected void DrawInterpretationLine(string interpretation, SKFont skFont, float x, float y, int barcodeWidth, int barcodeHeight, bool useFieldOrigin, Label.FieldOrientation fieldOrientation, bool printInterpretationLineAboveCode, DrawerOptions options)
        {
            using (new SKAutoCanvasRestore(this.skCanvas))
            {
                using SKPaint skPaint = new()
                {
                    IsAntialias = options.Antialias
                };

                SKMatrix matrix = GetRotationMatrix(x, y, barcodeWidth, barcodeHeight, useFieldOrigin, fieldOrientation);
                if (matrix != SKMatrix.Empty)
                {
                    this.skCanvas.Concat(matrix);
                }

                skFont.MeasureText(interpretation, out SKRect textBounds);
                x += (barcodeWidth - textBounds.Width) / 2;
                if (!useFieldOrigin)
                {
                    y -= barcodeHeight;
                    if (y < 0)
                    {
                        y = 0;
                    }
                }

                float margin = Math.Max((skFont.Spacing - textBounds.Height) / 2, MIN_LABEL_MARGIN);
                if (printInterpretationLineAboveCode)
                {
                    this.skCanvas.DrawShapedText(interpretation, x, y - margin, skFont, skPaint);
                }
                else
                {
                    this.skCanvas
                        .DrawShapedText(interpretation, x, y + barcodeHeight + textBounds.Height + margin, skFont, skPaint);
                }
            }
        }

        protected static SKMatrix GetRotationMatrix(float x, float y, int width, int height, bool useFieldOrigin, Label.FieldOrientation fieldOrientation)
        {
            SKMatrix matrix = SKMatrix.Empty;
            if (useFieldOrigin)
            {
                switch (fieldOrientation)
                {
                    case Label.FieldOrientation.Rotated90:
                        matrix = SKMatrix.CreateRotationDegrees(90, x + height / 2, y + height / 2);
                        break;
                    case Label.FieldOrientation.Rotated180:
                        matrix = SKMatrix.CreateRotationDegrees(180, x + width / 2, y + height / 2);
                        break;
                    case Label.FieldOrientation.Rotated270:
                        matrix = SKMatrix.CreateRotationDegrees(270, x + width / 2, y + width / 2);
                        break;
                    case Label.FieldOrientation.Normal:
                        break;
                }
            }
            else
            {
                switch (fieldOrientation)
                {
                    case Label.FieldOrientation.Rotated90:
                        matrix = SKMatrix.CreateRotationDegrees(90, x, y);
                        break;
                    case Label.FieldOrientation.Rotated180:
                        matrix = SKMatrix.CreateRotationDegrees(180, x, y);
                        break;
                    case Label.FieldOrientation.Rotated270:
                        matrix = SKMatrix.CreateRotationDegrees(270, x, y);
                        break;
                    case Label.FieldOrientation.Normal:
                        break;
                }
            }

            return matrix;
        }

        protected static unsafe SKBitmap BoolArrayToSKBitmap(bool[] array, int height, int moduleWidth = 1)
        {
            var info = new SKImageInfo(array.Length, 1, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var image = new SKBitmap(info);
            uint* rowPtr = (uint*)image.GetPixels().ToPointer();
            for (int col = 0; col < array.Length; col++)
            {
                rowPtr[col] = array[col] ? OpaqueBlackBgra : 0u;
            }

            SKSamplingOptions sampling = new(SKFilterMode.Nearest);
            return image.Resize(new SKSizeI(image.Width * moduleWidth, height), sampling);
        }

        protected static unsafe SKBitmap BoolArrayWithMaskToSKBitmap(bool[] array, bool[] mask, int height, int moduleWidth = 1)
        {
            var info = new SKImageInfo(array.Length, 1, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var image = new SKBitmap(info);
            uint* rowPtr = (uint*)image.GetPixels().ToPointer();
            for (int col = 0; col < array.Length; col++)
            {
                rowPtr[col] = array[col] && mask[col] ? OpaqueBlackBgra : 0u;
            }

            SKSamplingOptions sampling = new(SKFilterMode.Nearest);
            return image.Resize(new SKSizeI(image.Width * moduleWidth, height), sampling);
        }

        protected static unsafe SKBitmap BitMatrixToSKBitmap(BitMatrix matrix, int pixelScale)
        {
            int width = matrix.Width;
            int height = matrix.Height;
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var image = new SKBitmap(info);
            byte* basePtr = (byte*)image.GetPixels().ToPointer();
            int rowBytes = image.RowBytes;
            BitArray rowBuffer = new(width);

            for (int row = 0; row < height; row++)
            {
                rowBuffer = matrix.getRow(row, rowBuffer);
                uint* dstRow = (uint*)(basePtr + (long)row * rowBytes);
                for (int col = 0; col < width; col++)
                {
                    dstRow[col] = rowBuffer[col] ? OpaqueBlackBgra : 0u;
                }
            }

            SKSamplingOptions sampling = new(SKFilterMode.Nearest);
            return image.Resize(new SKSizeI(image.Width * pixelScale, image.Height * pixelScale), sampling);
        }

        protected static bool[] AdjustWidths(bool[] array, int wide, int narrow)
        {
            List<bool> result = new(array.Length * Math.Max(narrow, 1));
            bool last = true;
            int count = 0;
            foreach (bool current in array)
            {
                if (current != last)
                {
                    int repeat = count == 1 ? narrow : wide;
                    for (int i = 0; i < repeat; i++)
                    {
                        result.Add(last);
                    }

                    last = current;
                    count = 0;
                }

                count += 1;
            }

            for (int i = 0; i < narrow; i++)
            {
                result.Add(last);
            }

            return result.ToArray();
        }
    }
}
