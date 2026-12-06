using System;
using System.IO;
using SkiaSharp;

namespace BinaryKits.Zpl.Label.ImageConverters
{
    /// <summary>
    /// Converts between 1-bit ZPL GRF bitmap bytes and PNG using SkiaSharp
    /// (replacing ImageSharpImageConverter to eliminate SixLabors.ImageSharp).
    /// </summary>
    public class SkiaSharpImageConverter : IImageConverter
    {
        /// <summary>
        /// Convert raster image bytes to a 1-bit monochrome GRF payload.
        /// </summary>
        public ImageResult ConvertImage(byte[] imageData)
        {
            if (imageData == null || imageData.Length == 0)
            {
                return new ImageResult
                {
                    RawData = Array.Empty<byte>(),
                    BinaryByteCount = 0,
                    BytesPerRow = 0,
                };
            }

            using SKData data = SKData.CreateCopy(imageData);
            using SKCodec codec = SKCodec.Create(data);
            if (codec == null)
            {
                throw new InvalidOperationException("Unsupported or invalid image data.");
            }

            using SKBitmap bitmap = SKBitmap.Decode(codec);
            if (bitmap == null)
            {
                throw new InvalidOperationException("Could not decode image data.");
            }

            int width = bitmap.Width;
            int height = bitmap.Height;
            int bytesPerRow = (width + 7) / 8;
            int binaryByteCount = height * bytesPerRow;
            byte[] raw = new byte[binaryByteCount];

            for (int y = 0; y < height; y++)
            {
                int rowOffset = y * bytesPerRow;
                for (int x = 0; x < width; x++)
                {
                    SKColor pixel = bitmap.GetPixel(x, y);
                    bool isBlackPixel = ((pixel.Red + pixel.Green + pixel.Blue) / 3) < 128;
                    if (isBlackPixel)
                    {
                        raw[rowOffset + (x >> 3)] |= (byte)(1 << (7 - (x & 7)));
                    }
                }
            }

            return new ImageResult
            {
                RawData = raw,
                BinaryByteCount = binaryByteCount,
                BytesPerRow = bytesPerRow,
            };
        }

        /// <summary>
        /// Convert from a 1-bit monochrome GRF image (MSB-first per byte) to a transparent-background PNG
        /// with opaque black pixels where bits are set.
        /// </summary>
        public unsafe byte[] ConvertImage(byte[] imageData, int bytesPerRow)
        {
            if (imageData == null || imageData.Length == 0 || bytesPerRow <= 0)
            {
                return Array.Empty<byte>();
            }

            int imageHeight = imageData.Length / bytesPerRow;
            int imageWidth = bytesPerRow * 8;
            if (imageWidth <= 0 || imageHeight <= 0)
            {
                return Array.Empty<byte>();
            }

            var info = new SKImageInfo(imageWidth, imageHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var bitmap = new SKBitmap(info);
            // SKBitmap allocates uninitialized native memory unless erased; zero it so unset bits stay transparent.
            bitmap.Erase(SKColors.Transparent);

            byte* basePtr = (byte*)bitmap.GetPixels().ToPointer();
            int rowBytes = bitmap.RowBytes;
            const uint opaqueBlack = 0xFF000000u;

            for (int y = 0; y < imageHeight; y++)
            {
                int srcRow = y * bytesPerRow;
                uint* dstRow = (uint*)(basePtr + (long)y * rowBytes);

                for (int colByte = 0; colByte < bytesPerRow; colByte++)
                {
                    byte b = imageData[srcRow + colByte];
                    if (b == 0)
                    {
                        continue;
                    }

                    int xBase = colByte << 3;
                    if ((b & 0x80) != 0) dstRow[xBase + 0] = opaqueBlack;
                    if ((b & 0x40) != 0) dstRow[xBase + 1] = opaqueBlack;
                    if ((b & 0x20) != 0) dstRow[xBase + 2] = opaqueBlack;
                    if ((b & 0x10) != 0) dstRow[xBase + 3] = opaqueBlack;
                    if ((b & 0x08) != 0) dstRow[xBase + 4] = opaqueBlack;
                    if ((b & 0x04) != 0) dstRow[xBase + 5] = opaqueBlack;
                    if ((b & 0x02) != 0) dstRow[xBase + 6] = opaqueBlack;
                    if ((b & 0x01) != 0) dstRow[xBase + 7] = opaqueBlack;
                }
            }

            using SKImage image = SKImage.FromBitmap(bitmap);
            using SKData encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            return encoded.ToArray();
        }
    }
}
