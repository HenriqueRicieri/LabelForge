using BinaryKits.Zpl.Label;
using BinaryKits.Zpl.Label.Elements;
using BinaryKits.Zpl.Label.ImageConverters;

using SkiaSharp;

using System;
using System.Collections.Generic;

namespace BinaryKits.Zpl.Viewer.ElementDrawers
{
    /// <summary>
    /// Drawer for Recall Graphic elements
    /// </summary>
    public class RecallGraphicElementDrawer : ElementDrawerBase
    {
        private const long MaxScaledPixels = 64_000_000L;
        private Dictionary<object, SKImage> graphicCache;

        internal void SetGraphicCache(Dictionary<object, SKImage> cache)
        {
            this.graphicCache = cache;
        }

        ///<inheritdoc/>
        public override bool CanDraw(ZplElementBase element)
        {
            return element is ZplRecallGraphic;
        }

        ///<inheritdoc/>
        public override SKPoint Draw(ZplElementBase element, DrawerOptions options, SKPoint currentPosition, InternationalFont internationalFont)
        {
            if (element is ZplRecallGraphic recallGraphic)
            {
                object cacheKey;
                StoredGrfGraphic grf = null;
                byte[] encodedBytes = null;

                if (recallGraphic.SnapshotGrf != null)
                {
                    grf = recallGraphic.SnapshotGrf;
                    cacheKey = grf;
                }
                else if (recallGraphic.SnapshotImageBytes != null)
                {
                    encodedBytes = recallGraphic.SnapshotImageBytes;
                    cacheKey = encodedBytes;
                }
                else if (recallGraphic.SnapshotCaptured &&
                         this.printerStorage is PrinterStorage capturedStorage &&
                         capturedStorage.WasDownloadedByZpl(recallGraphic.StorageDevice, recallGraphic.ImageName))
                {
                    return currentPosition;
                }
                else if (this.printerStorage is PrinterStorage liveStorage &&
                         liveStorage.TryGetGrf(recallGraphic.StorageDevice, recallGraphic.ImageName, out StoredGrfGraphic liveGrf))
                {
                    grf = liveGrf;
                    cacheKey = liveGrf;
                }
                else
                {
                    byte[] imageData = this.printerStorage.GetFile(recallGraphic.StorageDevice, recallGraphic.ImageName);
                    if (imageData.Length == 0)
                    {
                        return currentPosition;
                    }

                    encodedBytes = imageData;
                    cacheKey = imageData;
                }

                SKImage image = null;
                bool ownsImage = false;
                if (this.graphicCache != null && this.graphicCache.TryGetValue(cacheKey, out SKImage cached))
                {
                    image = cached;
                }
                else
                {
                    image = grf != null
                        ? SkiaSharpImageConverter.CreateImageFromGrf(grf.RawData, grf.BytesPerRow)
                        : SKImage.FromEncodedData(encodedBytes);
                    if (image == null)
                    {
                        return currentPosition;
                    }

                    if (this.graphicCache != null)
                    {
                        this.graphicCache[cacheKey] = image;
                    }
                    else
                    {
                        ownsImage = true;
                    }
                }

                try
                {
                    float x = recallGraphic.PositionX;
                    float y = recallGraphic.PositionY;

                    if (recallGraphic.UseDefaultPosition)
                    {
                        x = currentPosition.X;
                        y = currentPosition.Y;
                    }

                    int mx = Math.Clamp(recallGraphic.MagnificationFactorX, 1, 10);
                    int my = Math.Clamp(recallGraphic.MagnificationFactorY, 1, 10);
                    if ((long)image.Width * mx * image.Height * my > MaxScaledPixels)
                    {
                        mx = 1;
                        my = 1;
                    }

                    int width = image.Width * mx;
                    int height = image.Height * my;

                    if (recallGraphic.FieldTypeset != null)
                    {
                        y -= height;
                        if (y < 0)
                        {
                            y = 0;
                        }
                    }

                    if (mx == 1 && my == 1)
                    {
                        this.skCanvas.DrawImage(image, x, y);
                    }
                    else
                    {
                        this.skCanvas.DrawImage(
                            image,
                            SKRect.Create(x, y, width, height),
                            new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None));
                    }

                    return this.CalculateNextDefaultPosition(x, y, width, height, recallGraphic.FieldOrigin != null, FieldOrientation.Normal, currentPosition);
                }
                finally
                {
                    if (ownsImage)
                    {
                        image.Dispose();
                    }
                }
            }

            return currentPosition;
        }
    }
}
