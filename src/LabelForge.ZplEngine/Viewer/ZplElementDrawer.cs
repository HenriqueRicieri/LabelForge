using BinaryKits.Zpl.Label;
using BinaryKits.Zpl.Label.Elements;
using BinaryKits.Zpl.Viewer.ElementDrawers;
using BinaryKits.Zpl.Viewer.Helpers;

using SkiaSharp;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace BinaryKits.Zpl.Viewer
{
    public class ZplElementDrawer
    {
        private static readonly int pdfDpi = 72;
        private static readonly float zplDpi = 203.2f;
        private static readonly float pdfScaleFactor = pdfDpi / zplDpi;

        private static readonly Dictionary<Type, Func<IElementDrawer>> drawerFactories = new()
        {
            [typeof(ZplAztecBarcode)] = static () => new AztecBarcodeElementDrawer(),
            [typeof(ZplBarcode128)] = static () => new Barcode128ElementDrawer(),
            [typeof(ZplBarcode39)] = static () => new Barcode39ElementDrawer(),
            [typeof(ZplBarcode93)] = static () => new Barcode93ElementDrawer(),
            [typeof(ZplBarcodeEan13)] = static () => new BarcodeEAN13ElementDrawer(),
            [typeof(ZplBarcodeUpcA)] = static () => new BarcodeUpcAElementDrawer(),
            [typeof(ZplBarcodeUpcE)] = static () => new BarcodeUpcEElementDrawer(),
            [typeof(ZplBarcodeUpcExtension)] = static () => new BarcodeUpcExtensionElementDrawer(),
            [typeof(ZplDataMatrix)] = static () => new DataMatrixElementDrawer(),
            [typeof(ZplFieldBlock)] = static () => new FieldBlockElementDrawer(),
            [typeof(ZplSingleLineFieldBlock)] = static () => new FieldBlockElementDrawer(),
            [typeof(ZplTextBlock)] = static () => new TextBlockElementDrawer(),
            [typeof(ZplGraphicBox)] = static () => new GraphicBoxElementDrawer(),
            [typeof(ZplGraphicCircle)] = static () => new GraphicCircleElementDrawer(),
            [typeof(ZplGraphicDiagonalLine)] = static () => new GraphicDiagonalLineElementDrawer(),
            [typeof(ZplGraphicEllipse)] = static () => new GraphicEllipseElementDrawer(),
            [typeof(ZplGraphicField)] = static () => new GraphicFieldElementDrawer(),
            [typeof(ZplGraphicSymbol)] = static () => new GraphicSymbolElementDrawer(),
            [typeof(ZplImageMove)] = static () => new ImageMoveElementDrawer(),
            [typeof(ZplBarcodeInterleaved2of5)] = static () => new Interleaved2of5BarcodeDrawer(),
            [typeof(ZplMaxiCode)] = static () => new MaxiCodeElementDrawer(),
            [typeof(ZplPDF417)] = static () => new Pdf417ElementDrawer(),
            [typeof(ZplQrCode)] = static () => new QrCodeElementDrawer(),
            [typeof(ZplRecallGraphic)] = static () => new RecallGraphicElementDrawer(),
            [typeof(ZplTextField)] = static () => new TextFieldElementDrawer(),
            [typeof(ZplBarcodeAnsiCodabar)] = static () => new BarcodeAnsiCodabarElementDrawer(),
        };

        private readonly DrawerOptions drawerOptions;
        private readonly IPrinterStorage printerStorage;
        private readonly Dictionary<Type, IElementDrawer> drawerCache = new();
        private IElementDrawer[] fallbackDrawers;

        public ZplElementDrawer(IPrinterStorage printerStorage, DrawerOptions drawerOptions = null)
        {
            this.drawerOptions = drawerOptions ?? new DrawerOptions();
            this.printerStorage = printerStorage;
        }

        private IElementDrawer GetDrawer(ZplElementBase element)
        {
            Type type = element.GetType();
            if (this.drawerCache.TryGetValue(type, out IElementDrawer cached))
            {
                return cached;
            }

            if (drawerFactories.TryGetValue(type, out Func<IElementDrawer> factory))
            {
                IElementDrawer created = factory();
                this.drawerCache[type] = created;
                return created;
            }

            this.fallbackDrawers ??= drawerFactories.Values.Select(static f => f()).ToArray();
            IElementDrawer matched = this.fallbackDrawers.SingleOrDefault(o => o.CanDraw(element));
            this.drawerCache[type] = matched;
            return matched;
        }

        private static bool SupportsDirectReverseDraw(ZplElementBase element, IElementDrawer drawer)
        {
            return (element is ZplFieldBlock
                    || element is ZplTextBlock
                    || element is ZplTextField
                    || element is ZplGraphicCircle
                    || element is ZplGraphicEllipse
                    || element is ZplGraphicBox)
                   && !drawer.IsWhiteDraw(element)
                   && !drawer.ForceBitmapDraw(element);
        }

        /// <summary>
        /// Draw the label
        /// </summary>
        /// <param name="elements">Zpl elements</param>
        /// <param name="labelWidth">Label width in millimeter</param>
        /// <param name="labelHeight">Label height in millimeter</param>
        /// <param name="printDensityDpmm">Dots per millimeter</param>
        /// <returns></returns>
        public byte[] Draw(
            IEnumerable<ZplElementBase> elements,
            double labelWidth = 101.6,
            double labelHeight = 152.4,
            int printDensityDpmm = 8)
        {
            return this.DrawMulti(elements, labelWidth, labelHeight, printDensityDpmm)[0];
        }

        /// <summary>
        /// Draw the label as PDF
        /// </summary>
        /// <param name="elements">Zpl elements</param>
        /// <param name="labelWidth">Label width in millimeter</param>
        /// <param name="labelHeight">Label height in millimeter</param>
        /// <param name="printDensityDpmm">Dots per millimeter</param>
        /// <returns></returns>
        public byte[] DrawPdf(
            IEnumerable<ZplElementBase> elements,
            double labelWidth = 101.6,
            double labelHeight = 152.4,
            int printDensityDpmm = 8)
        {
            return this.DrawMulti(elements, labelWidth, labelHeight, printDensityDpmm)[1];
        }

        /// <summary>
        /// Draw the label on multiple canvases
        /// </summary>
        /// <param name="elements">Zpl elements</param>
        /// <param name="labelWidth">Label width in millimeter</param>
        /// <param name="labelHeight">Label height in millimeter</param>
        /// <param name="printDensityDpmm">Dots per millimeter</param>
        /// <returns></returns>
        public List<byte[]> DrawMulti(
            IEnumerable<ZplElementBase> elements,
            double labelWidth = 101.6,
            double labelHeight = 152.4,
            int printDensityDpmm = 8)
        {
            List<byte[]> result = [];
            bool pdfOutput = this.drawerOptions.PdfOutput;
            List<SKImage> imageHistory = pdfOutput ? [] : null;
            int labelImageWidth = Convert.ToInt32(labelWidth * printDensityDpmm);
            int labelImageHeight = Convert.ToInt32(labelHeight * printDensityDpmm);

            SKImageInfo info = new(labelImageWidth, labelImageHeight);
            using SKSurface surface = SKSurface.Create(info);
            SKCanvas targetCanvas = surface.Canvas;
            SKNWayCanvas nWayCanvas = null;
            Stream pdfStream = null;
            SKDocument document = null;
            SKCanvas pdfCanvas = null;
            Dictionary<object, SKImage> recalledGraphicCache = null;
            RecallGraphicElementDrawer recallDrawer = null;

            try
            {
                if (pdfOutput)
                {
                    // Use SKNWayCanvas only when PDF output needs mirrored drawing commands.
                    nWayCanvas = new SKNWayCanvas(labelImageWidth, labelImageHeight);
                    nWayCanvas.AddCanvas(surface.Canvas);

                    pdfStream = new MemoryStream();
                    document = SKDocument.CreatePdf(pdfStream);
                    pdfCanvas = document.BeginPage(
                        (float)(UnitsHelper.ConvertMillimetersToInches(labelWidth) * pdfDpi),
                        (float)(UnitsHelper.ConvertMillimetersToInches(labelHeight) * pdfDpi));
                    pdfCanvas.Scale(pdfScaleFactor, pdfScaleFactor);
                    nWayCanvas.AddCanvas(pdfCanvas);
                    targetCanvas = nWayCanvas;
                }

                // Make sure to have a transparent canvas for SKBlendMode.Xor to work properly.
                targetCanvas.Clear(SKColors.Transparent);
                InternationalFont internationalFont = InternationalFont.ZCP850;
                SKPoint currentDefaultPosition = SKPoint.Empty;
                bool printMirror = false;
                bool invertOrientation = false;

                foreach (ZplElementBase element in elements)
                {
                    if (element is ZplChangeInternationalFont changeFont)
                    {
                        internationalFont = changeFont.InternationalFont;
                        continue;
                    }

                    if (element is ZplLabelTransform labelTransform)
                    {
                        printMirror = labelTransform.PrintMirror;
                        invertOrientation = labelTransform.InvertOrientation;
                        continue;
                    }

                    IElementDrawer drawer = this.GetDrawer(element);
                    if (drawer == null)
                    {
                        continue;
                    }

                    if (drawer is RecallGraphicElementDrawer activeRecallDrawer && recallDrawer == null)
                    {
                        recallDrawer = activeRecallDrawer;
                        recalledGraphicCache = new Dictionary<object, SKImage>(ReferenceEqualityComparer.Instance);
                        recallDrawer.SetGraphicCache(recalledGraphicCache);
                    }

                    try
                    {
                        if (drawer.IsReverseDraw(element) && SupportsDirectReverseDraw(element, drawer))
                        {
                            // Direct XOR is handled by the element drawer; only collect imageHistory for PDF.
                            if (pdfOutput)
                            {
                                imageHistory.Add(surface.Snapshot());
                            }
                        }
                        else if (drawer.IsReverseDraw(element))
                        {
                            using SKBitmap skBitmapInvert = new(labelImageWidth, labelImageHeight);
                            using SKCanvas skCanvasInvert = new(skBitmapInvert);
                            skCanvasInvert.Clear(SKColors.Transparent);

                            drawer.Prepare(this.printerStorage, skCanvasInvert);
                            currentDefaultPosition = drawer.Draw(element, this.drawerOptions, currentDefaultPosition, internationalFont, printDensityDpmm);

                            if (pdfOutput)
                            {
                                imageHistory.Add(surface.Snapshot());
                            }

                            if (drawer.IsWhiteDraw(element))
                            {
                                InvertDrawWhite(targetCanvas, skBitmapInvert);
                            }
                            else
                            {
                                InvertDraw(targetCanvas, skBitmapInvert);
                            }

                            continue;
                        }

                        drawer.Prepare(this.printerStorage, targetCanvas);
                        currentDefaultPosition = drawer.Draw(element, this.drawerOptions, currentDefaultPosition, internationalFont, printDensityDpmm);
                    }
                    catch (Exception ex)
                    {
                        if (element is ZplBarcode barcodeElement)
                        {
                            throw new Exception($"Error on zpl element \"{barcodeElement.Content}\": {ex.Message}", ex);
                        }
                        else if (element is ZplDataMatrix dataMatrixElement)
                        {
                            throw new Exception($"Error on zpl element \"{dataMatrixElement.Content}\": {ex.Message}", ex);
                        }
                        else
                        {
                            throw;
                        }
                    }
                }

                if (printMirror || invertOrientation)
                {
                    ApplyLabelTransform(surface, labelImageWidth, labelImageHeight, printMirror, invertOrientation);
                }

                if (!pdfOutput)
                {
                    if (this.drawerOptions.OpaqueBackground)
                    {
                        surface.Canvas.DrawColor(SKColors.White, SKBlendMode.DstOver);
                    }

                    using SKImage image = surface.Snapshot();
                    using SKData imageData = image.Encode(this.drawerOptions.RenderFormat, this.drawerOptions.RenderQuality);
                    result.Add(imageData.ToArray());
                    result.Add(null);
                    return result;
                }

                // Keep surface transparent for FixPdfInvertDraw when generating PDF output.
                using SKImage rawImage = surface.Snapshot();
                SKImage whiteBgImage = null;
                try
                {
                    SKImage image = rawImage;
                    if (this.drawerOptions.OpaqueBackground)
                    {
                        using SKSurface surfaceWhiteBg = SKSurface.Create(info);
                        SKCanvas skImageCanvasWhiteBg = surfaceWhiteBg.Canvas;
                        skImageCanvasWhiteBg.Clear(SKColors.White);

                        using SKPaint paint = new()
                        {
                            BlendMode = SKBlendMode.SrcOver
                        };
                        skImageCanvasWhiteBg.DrawImage(rawImage, 0f, 0f, paint);

                        whiteBgImage = surfaceWhiteBg.Snapshot();
                        image = whiteBgImage;
                    }

                    using SKData imageData = image.Encode(this.drawerOptions.RenderFormat, this.drawerOptions.RenderQuality);
                    result.Add(imageData.ToArray());
                }
                finally
                {
                    whiteBgImage?.Dispose();
                }

                FixPdfInvertDraw(info, imageHistory, surface, targetCanvas);

                document.EndPage();
                document.Close();

                if (pdfStream is MemoryStream memStream)
                {
                    result.Add(memStream.ToArray());
                }
                else
                {
                    result.Add(null);
                }

                return result;
            }
            finally
            {
                if (recallDrawer != null)
                {
                    recallDrawer.SetGraphicCache(null);
                }

                if (recalledGraphicCache != null)
                {
                    foreach (SKImage cachedImage in recalledGraphicCache.Values)
                    {
                        cachedImage.Dispose();
                    }
                }

                if (imageHistory != null)
                {
                    foreach (SKImage hist in imageHistory)
                    {
                        hist.Dispose();
                    }
                }

                pdfCanvas?.Dispose();
                document?.Dispose();
                pdfStream?.Dispose();
                nWayCanvas?.Dispose();
            }
        }

        /// <summary>
        /// Draw the label on the provided surface
        /// </summary>
        /// <param name="surface">Skia Surface</param>
        /// <param name="elements">Zpl elements</param>
        /// <param name="labelWidth">Label width in millimeter</param>
        /// <param name="labelHeight">Label height in millimeter</param>
        /// <param name="printDensityDpmm">Dots per millimeter</param>
        /// <returns></returns>
        public void DrawSurface(SKSurface surface,
            IEnumerable<ZplElementBase> elements,
            double labelWidth = 101.6,
            double labelHeight = 152.4,
            int printDensityDpmm = 8)
        {
            int labelImageWidth = Convert.ToInt32(labelWidth * printDensityDpmm);
            int labelImageHeight = Convert.ToInt32(labelHeight * printDensityDpmm);

            SKCanvas skCanvas = surface.Canvas;
            // This has an issue with AvaloniaUI making the window transparent.
            skCanvas.Clear(SKColors.Transparent);
            InternationalFont internationalFont = InternationalFont.ZCP850;
            SKPoint currentDefaultPosition = SKPoint.Empty;
            bool printMirror = false;
            bool invertOrientation = false;
            Dictionary<object, SKImage> recalledGraphicCache = null;
            RecallGraphicElementDrawer recallDrawer = null;

            try
            {
                foreach (ZplElementBase element in elements)
                {
                    if (element is ZplChangeInternationalFont changeFont)
                    {
                        internationalFont = changeFont.InternationalFont;
                        continue;
                    }

                    if (element is ZplLabelTransform labelTransform)
                    {
                        printMirror = labelTransform.PrintMirror;
                        invertOrientation = labelTransform.InvertOrientation;
                        continue;
                    }

                    IElementDrawer drawer = this.GetDrawer(element);
                    if (drawer == null)
                    {
                        continue;
                    }

                    if (drawer is RecallGraphicElementDrawer activeRecallDrawer && recallDrawer == null)
                    {
                        recallDrawer = activeRecallDrawer;
                        recalledGraphicCache = new Dictionary<object, SKImage>(ReferenceEqualityComparer.Instance);
                        recallDrawer.SetGraphicCache(recalledGraphicCache);
                    }

                    try
                    {
                        if (drawer.IsReverseDraw(element) && !SupportsDirectReverseDraw(element, drawer))
                        {
                            using SKBitmap skBitmapInvert = new(labelImageWidth, labelImageHeight);
                            using SKCanvas skCanvasInvert = new(skBitmapInvert);
                            skCanvasInvert.Clear(SKColors.Transparent);

                            drawer.Prepare(this.printerStorage, skCanvasInvert);
                            currentDefaultPosition = drawer.Draw(element, this.drawerOptions, currentDefaultPosition, internationalFont, printDensityDpmm);

                            if (drawer.IsWhiteDraw(element))
                            {
                                InvertDrawWhite(skCanvas, skBitmapInvert);
                            }
                            else
                            {
                                InvertDraw(skCanvas, skBitmapInvert);
                            }

                            continue;
                        }

                        drawer.Prepare(this.printerStorage, skCanvas);
                        currentDefaultPosition = drawer.Draw(element, this.drawerOptions, currentDefaultPosition, internationalFont, printDensityDpmm);
                    }
                    catch (Exception ex)
                    {
                        if (element is ZplBarcode barcodeElement)
                        {
                            throw new Exception($"Error on zpl element \"{barcodeElement.Content}\": {ex.Message}", ex);
                        }
                        else if (element is ZplDataMatrix dataMatrixElement)
                        {
                            throw new Exception($"Error on zpl element \"{dataMatrixElement.Content}\": {ex.Message}", ex);
                        }
                        else
                        {
                            throw;
                        }
                    }
                }

                if (printMirror || invertOrientation)
                {
                    ApplyLabelTransform(surface, labelImageWidth, labelImageHeight, printMirror, invertOrientation);
                }
            }
            finally
            {
                if (recallDrawer != null)
                {
                    recallDrawer.SetGraphicCache(null);
                }

                if (recalledGraphicCache != null)
                {
                    foreach (SKImage cachedImage in recalledGraphicCache.Values)
                    {
                        cachedImage.Dispose();
                    }
                }
            }
        }

        private static void ApplyLabelTransform(SKSurface surface, int width, int height, bool mirror, bool invert)
        {
            using SKImage snapshot = surface.Snapshot();
            SKCanvas canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);
            using (new SKAutoCanvasRestore(canvas))
            {
                if (invert)
                {
                    canvas.RotateDegrees(180f, width / 2f, height / 2f);
                }

                if (mirror)
                {
                    canvas.Translate(width, 0f);
                    canvas.Scale(-1f, 1f);
                }

                canvas.DrawImage(snapshot, 0f, 0f);
            }
        }

        /**
         * PDF transparency and SKBlendMode are not very good friends, SKBlendMode.Xor behaves as SKBlendMode.SrcOver.
         * 
         * This function extracts all the pixels that are removed in the draw process
         * Then that is used to make a white image as overlay in the PDF to get the same effect as SKBlendMode.Xor
         */
        private static void FixPdfInvertDraw(SKImageInfo info, List<SKImage> imageHistory, SKSurface surface, SKCanvas skCanvas)
        {
            //fix inverted colors
            using SKSurface surfacePdfInvertColorFix = SKSurface.Create(info);
            using SKCanvas skImageCanvasPdfInvertColorFix = surfacePdfInvertColorFix.Canvas;
            skImageCanvasPdfInvertColorFix.Clear(SKColors.Transparent);

            //make an image of everything that was once colored
            using (SKPaint pdfPaint = new() { BlendMode = SKBlendMode.SrcOver })
            {
                foreach (SKImage imageHistoryState in imageHistory)
                {
                    skImageCanvasPdfInvertColorFix.DrawImage(imageHistoryState, 0f, 0f, pdfPaint);
                }
            }

            //subtract the parts that are transparent in the final image
            using SKImage finalSurfaceImage = surface.Snapshot();
            using SKPaint pdfFinalPaint = new()
            {
                BlendMode = SKBlendMode.DstOut
            };
            skImageCanvasPdfInvertColorFix.DrawImage(finalSurfaceImage, 0f, 0f, pdfFinalPaint);

            //now invert the colors of the pixels that should be white place it on the canvas
            using SKImage pdfTransparentPartsImage = surfacePdfInvertColorFix.Snapshot();
            using SKBitmap pdfTransparentPartsBitmap = SKBitmap.FromImage(pdfTransparentPartsImage);
            using SKPaint pdfFinalPaintInverted = new();
            float[] inverter = [
                -1f,  0f,  0f, 0f, 1f,
                0f, -1f,  0f, 0f, 1f,
                0f,  0f, -1f, 0f, 1f,
                0f,  0f,  0f, 1f, 0f
            ];
            using SKColorFilter colorFilter = SKColorFilter.CreateColorMatrix(inverter);
            pdfFinalPaintInverted.ColorFilter = colorFilter;
            pdfFinalPaintInverted.BlendMode = SKBlendMode.SrcOver;
            skCanvas.DrawBitmap(pdfTransparentPartsBitmap, 0, 0, pdfFinalPaintInverted);
        }

        private static void InvertDraw(SKCanvas baseCanvas, SKBitmap bmToInvert)
        {
            using (SKPaint paint = new())
            {
                paint.BlendMode = SKBlendMode.Xor;
                baseCanvas.DrawBitmap(bmToInvert, 0, 0, paint);
            }
        }

        private static void InvertDrawWhite(SKCanvas baseCanvas, SKBitmap bmToInvert)
        {
            using (SKPaint paint = new())
            {
                float[] inverter = [
                    -1f,  0f,  0f, 0f, 1f,
                    0f, -1f,  0f, 0f, 1f,
                    0f,  0f, -1f, 0f, 1f,
                    0f,  0f,  0f, 1f, 0f
                ];
                using SKColorFilter colorFilter = SKColorFilter.CreateColorMatrix(inverter);
                paint.ColorFilter = colorFilter;
                paint.BlendMode = SKBlendMode.Xor;
                baseCanvas.DrawBitmap(bmToInvert, 0, 0, paint);
            }
        }
    }
}
