using System;
using SkiaSharp;

namespace BinaryKits.Zpl.Label.ImageConverters
{
    /// <summary>
    /// Converts between 1-bit ZPL GRF bitmap bytes and PNG using SkiaSharp
    /// (replacing ImageSharpImageConverter to eliminate SixLabors.ImageSharp).
    /// </summary>
    public class SkiaSharpImageConverter : IImageConverter
    {
        private static readonly ulong[] ByteToBgraPairs = BuildByteToBgraPairs();

        private static ulong[] BuildByteToBgraPairs()
        {
            const uint opaqueBlack = 0xFF000000u;
            var table = new ulong[256 * 4];
            for (int b = 0; b < 256; b++)
            {
                int offset = b << 2;
                ulong p0 = (b & 0x80) != 0 ? opaqueBlack : 0u;
                ulong p1 = (b & 0x40) != 0 ? opaqueBlack : 0u;
                ulong p2 = (b & 0x20) != 0 ? opaqueBlack : 0u;
                ulong p3 = (b & 0x10) != 0 ? opaqueBlack : 0u;
                ulong p4 = (b & 0x08) != 0 ? opaqueBlack : 0u;
                ulong p5 = (b & 0x04) != 0 ? opaqueBlack : 0u;
                ulong p6 = (b & 0x02) != 0 ? opaqueBlack : 0u;
                ulong p7 = (b & 0x01) != 0 ? opaqueBlack : 0u;
                table[offset + 0] = p0 | (p1 << 32);
                table[offset + 1] = p2 | (p3 << 32);
                table[offset + 2] = p4 | (p5 << 32);
                table[offset + 3] = p6 | (p7 << 32);
            }

            return table;
        }

        /// <summary>
        /// Convert raster image bytes to a 1-bit monochrome GRF payload.
        /// </summary>
        public unsafe ImageResult ConvertImage(byte[] imageData)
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

            SKAlphaType alphaType = codec.Info.AlphaType == SKAlphaType.Opaque
                ? SKAlphaType.Opaque
                : SKAlphaType.Unpremul;
            var decodeInfo = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, alphaType);
            using SKBitmap bitmap = SKBitmap.Decode(codec, decodeInfo) ?? SKBitmap.Decode(codec);
            if (bitmap == null)
            {
                throw new InvalidOperationException("Could not decode image data.");
            }

            int width = bitmap.Width;
            int height = bitmap.Height;
            int bytesPerRow = (width + 7) / 8;
            int binaryByteCount = height * bytesPerRow;
            byte[] raw = new byte[binaryByteCount];

            IntPtr pixelsPtr = bitmap.GetPixels();
            if (bitmap.ColorType == SKColorType.Bgra8888 && pixelsPtr != IntPtr.Zero)
            {
                byte* basePtr = (byte*)pixelsPtr.ToPointer();
                int rowBytes = bitmap.RowBytes;

                for (int y = 0; y < height; y++)
                {
                    byte* srcRow = basePtr + (long)y * rowBytes;
                    int dstRow = y * bytesPerRow;

                    for (int colByte = 0; colByte < bytesPerRow; colByte++)
                    {
                        int xStart = colByte << 3;
                        int count = Math.Min(8, width - xStart);
                        byte acc = 0;
                        byte* p = srcRow + (xStart << 2);

                        for (int bit = 0; bit < count; bit++)
                        {
                            if (p[0] + p[1] + p[2] < 384)
                            {
                                acc |= (byte)(0x80 >> bit);
                            }

                            p += 4;
                        }

                        if (acc != 0)
                        {
                            raw[dstRow + colByte] = acc;
                        }
                    }
                }
            }
            else
            {
                for (int y = 0; y < height; y++)
                {
                    int rowOffset = y * bytesPerRow;
                    for (int x = 0; x < width; x++)
                    {
                        SKColor pixel = bitmap.GetPixel(x, y);
                        if (pixel.Red + pixel.Green + pixel.Blue < 384)
                        {
                            raw[rowOffset + (x >> 3)] |= (byte)(1 << (7 - (x & 7)));
                        }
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

        internal static unsafe SKBitmap CreateBitmapFromGrf(byte[] imageData, int bytesPerRow)
        {
            if (imageData == null || imageData.Length == 0 || bytesPerRow <= 0)
            {
                return null;
            }

            int imageHeight = imageData.Length / bytesPerRow;
            int imageWidth = bytesPerRow * 8;
            if (imageWidth <= 0 || imageHeight <= 0)
            {
                return null;
            }

            var info = new SKImageInfo(imageWidth, imageHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
            var bitmap = new SKBitmap(info);
            byte* basePtr = (byte*)bitmap.GetPixels().ToPointer();
            int rowBytes = bitmap.RowBytes;
            new Span<byte>(basePtr, checked(imageHeight * rowBytes)).Clear();

            if (BitConverter.IsLittleEndian)
            {
                ulong[] lut = ByteToBgraPairs;
                for (int y = 0; y < imageHeight; y++)
                {
                    int srcRow = y * bytesPerRow;
                    ulong* dstRow = (ulong*)(basePtr + (long)y * rowBytes);

                    for (int colByte = 0; colByte < bytesPerRow; colByte++)
                    {
                        byte b = imageData[srcRow + colByte];
                        if (b == 0)
                        {
                            continue;
                        }

                        int lutOffset = b << 2;
                        int dstOffset = colByte << 2;
                        dstRow[dstOffset + 0] = lut[lutOffset + 0];
                        dstRow[dstOffset + 1] = lut[lutOffset + 1];
                        dstRow[dstOffset + 2] = lut[lutOffset + 2];
                        dstRow[dstOffset + 3] = lut[lutOffset + 3];
                    }
                }
            }
            else
            {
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
            }

            return bitmap;
        }

        internal static SKImage CreateImageFromGrf(byte[] imageData, int bytesPerRow)
        {
            using SKBitmap bitmap = CreateBitmapFromGrf(imageData, bytesPerRow);
            if (bitmap == null)
            {
                return null;
            }

            bitmap.SetImmutable();
            return SKImage.FromBitmap(bitmap);
        }

        /// <summary>
        /// Convert from a 1-bit monochrome GRF image (MSB-first per byte) to a transparent-background PNG
        /// with opaque black pixels where bits are set.
        /// </summary>
        public byte[] ConvertImage(byte[] imageData, int bytesPerRow)
        {
            using SKBitmap bitmap = CreateBitmapFromGrf(imageData, bytesPerRow);
            if (bitmap == null)
            {
                return Array.Empty<byte>();
            }

            using SKImage image = SKImage.FromBitmap(bitmap);
            using SKData encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            return encoded.ToArray();
        }
    }
}
