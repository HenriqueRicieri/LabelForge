using System.Buffers;
using System.Runtime.InteropServices;
using LabelForge.Core.Checks;
using LabelForge.Core.Imaging;
using LabelForge.Core.Model;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;
using SkiaSharp;
using ZXing;
using ZXing.Common;
using ZXing.Multi;

namespace LabelForge.Core.Rendering;

/// <summary>Normalized crop rectangle (0..1 fractions of the upright photo dimensions).</summary>
public readonly record struct NormalizedCropRect(double X, double Y, double Width, double Height)
{
    public bool IsValid =>
        double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Width) && double.IsFinite(Height) &&
        X >= 0 && Y >= 0 && Width > 0 && Height > 0 &&
        X + Width <= 1.0001 && Y + Height <= 1.0001;
}

/// <summary>Preprocessing and output options for photo-to-label comparison (AI30).</summary>
public sealed record PhotoCompareOptions(
    NormalizedCropRect? Crop = null,
    double? RotateDegrees = null,
    bool AutoDeskew = true,
    byte? FixedThreshold = null,
    bool DecodePhotoBarcodes = true);

/// <summary>A barcode or 2D symbol decoded offline from the reference photo.</summary>
public sealed record PhotoDecodedBarcode(string Format, string Payload);

/// <summary>Deterministic comparison and visual evidence between a candidate label render
/// and a reference photo or scan of a printed label.</summary>
public sealed record PhotoComparisonResult(
    RenderDifference RenderDifference,
    double EdgeDifferenceMm,
    double IntersectionOverUnion,
    int SharedInkPixels,
    int LabelWidthDots,
    int LabelHeightDots,
    int Dpmm,
    double AppliedRotationDegrees,
    string ThresholdMode,
    byte[] SideBySidePng,
    byte[] Overlay50Png,
    byte[] ThresholdedPhotoPng,
    IReadOnlyList<PhotoDecodedBarcode> PhotoBarcodes,
    string Summary);

/// <summary>
/// Compares a rendered label against a photograph or scan of a printed label (AI30).
///
/// Preprocesses the photo (EXIF uprighting, optional normalized crop, explicit rotation or
/// small-angle auto-deskew, scaling to label dot dimensions, and Sauvola adaptive
/// thresholding for uneven lighting), computes deterministic <see cref="RenderComparison"/>
/// ink-box edge metrics, decodes readable barcodes from the photo offline, and builds
/// side-by-side and 50% blend overlay PNGs so a user or AI model can iterate until they match.
/// </summary>
public static class PhotoLabelComparison
{
    /// <summary>Maximum accepted encoded photo size (20 MB per AI-PLAN).</summary>
    public const int MaxEncodedImageBytes = 20 * 1024 * 1024;

    /// <summary>Maximum accepted decoded pixel count (64 MP per AI-PLAN).</summary>
    public const long MaxDecodedPixels = 64_000_000L;

    private const byte InkThreshold = 128;
    private const int MaxBarcodeScanLongSide = 1600;

    private static readonly BarcodeFormat[] SupportedPhotoFormats =
    [
        BarcodeFormat.CODE_128,
        BarcodeFormat.CODE_39,
        BarcodeFormat.EAN_13,
        BarcodeFormat.UPC_A,
        BarcodeFormat.ITF,
        BarcodeFormat.QR_CODE,
        BarcodeFormat.DATA_MATRIX,
        BarcodeFormat.PDF_417,
    ];

    private static readonly BarcodeFormat[] Supported2DFormats =
    [
        BarcodeFormat.QR_CODE,
        BarcodeFormat.DATA_MATRIX,
        BarcodeFormat.PDF_417,
    ];

    public static PhotoComparisonResult Compare(
        LabelDocument document,
        byte[] photoBytes,
        PhotoCompareOptions? options = null,
        IZplRenderer? renderer = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(photoBytes);

        string previewZpl = new ZplGenerator().GenerateExportImage(document);
        DateTime now = DateTime.Now;
        previewZpl = new TemplateSubstitutor(document.Markers).Substitute(
            previewZpl, inner => VariableValues.ForPreview(document, inner, now));

        IZplRenderer engine = renderer ?? new BinaryKitsRenderer();
        RenderResult render = engine.Render(
            previewZpl, document.WidthMm, document.HeightMm, document.Dpmm, output: RenderOutput.Pixels);
        if (!render.HasImage)
        {
            throw new InvalidOperationException("Candidate label rendered empty; cannot compare with photo.");
        }

        if (render.Pixels is { Length: > 0 } pixels &&
            render.PixelWidth > 0 &&
            render.PixelHeight > 0 &&
            render.Stride >= render.PixelWidth * 4 &&
            (long)render.Stride * render.PixelHeight <= pixels.Length)
        {
            PhotoCompareOptions opts = ValidateOptions(document.Dpmm, photoBytes, options);
            var info = new SKImageInfo(
                render.PixelWidth, render.PixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
            GCHandle handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                using var renderBmp = new SKBitmap();
                if (!renderBmp.InstallPixels(info, handle.AddrOfPinnedObject(), render.Stride))
                {
                    throw new InvalidOperationException("Could not wrap rendered pixels for comparison.");
                }

                renderBmp.SetImmutable();
                return CompareCore(renderBmp, document.Dpmm, photoBytes, opts);
            }
            finally
            {
                handle.Free();
            }
        }

        return Compare(render.Png, document.Dpmm, photoBytes, options);
    }

    public static PhotoComparisonResult Compare(
        byte[] renderPng,
        int dpmm,
        byte[] photoBytes,
        PhotoCompareOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(renderPng);
        PhotoCompareOptions opts = ValidateOptions(dpmm, photoBytes, options);

        using SKBitmap renderBmp = ImageRasterizer.DecodeUpright(renderPng, MaxDecodedPixels)
            ?? throw new ArgumentException("Rendered label PNG could not be decoded.", nameof(renderPng));
        renderBmp.SetImmutable();

        return CompareCore(renderBmp, dpmm, photoBytes, opts);
    }

    private static PhotoCompareOptions ValidateOptions(int dpmm, byte[] photoBytes, PhotoCompareOptions? options)
    {
        ArgumentNullException.ThrowIfNull(photoBytes);
        if (dpmm <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dpmm), "dpmm must be positive.");
        }

        if (photoBytes.Length == 0)
        {
            throw new ArgumentException("Photo image data is empty.", nameof(photoBytes));
        }

        if (photoBytes.Length > MaxEncodedImageBytes)
        {
            throw new ArgumentException(
                FormattableString.Invariant(
                    $"Photo exceeds the {MaxEncodedImageBytes:N0}-byte limit ({photoBytes.Length:N0} bytes)."),
                nameof(photoBytes));
        }

        PhotoCompareOptions opts = options ?? new PhotoCompareOptions();
        if (opts.Crop is { } c && !c.IsValid)
        {
            throw new ArgumentException(
                "Crop rectangle must use normalized 0..1 coordinates with positive width and height inside [0, 1].",
                nameof(options));
        }

        if (opts.RotateDegrees is { } r && (!double.IsFinite(r) || Math.Abs(r) > 360))
        {
            throw new ArgumentException("rotateDegrees must be a finite angle in [-360, 360].", nameof(options));
        }

        return opts;
    }

    private static PhotoComparisonResult CompareCore(
        SKBitmap renderBmp,
        int dpmm,
        byte[] photoBytes,
        PhotoCompareOptions opts)
    {
        using SKBitmap uprightPhoto = ImageRasterizer.DecodeUpright(photoBytes, MaxDecodedPixels)
            ?? throw new ArgumentException(
                "Reference photo could not be decoded or exceeds the 64 MP pixel cap.", nameof(photoBytes));
        uprightPhoto.SetImmutable();

        using SKBitmap? ownedCropped = opts.Crop is { } crop
            ? CropNormalized(uprightPhoto, crop)
            : null;
        ownedCropped?.SetImmutable();
        SKBitmap croppedPhoto = ownedCropped ?? uprightPhoto;

        double appliedRotation = 0;
        if (opts.RotateDegrees is { } explicitDeg)
        {
            appliedRotation = explicitDeg;
        }
        else if (opts.AutoDeskew)
        {
            appliedRotation = EstimateDeskewDegrees(croppedPhoto);
        }

        using SKBitmap? ownedDeskewed = Math.Abs(appliedRotation) >= 0.05
            ? RotateAroundCenter(croppedPhoto, appliedRotation)
            : null;
        ownedDeskewed?.SetImmutable();
        SKBitmap deskewedPhoto = ownedDeskewed ?? croppedPhoto;

        using SKBitmap scaledPhoto = ScaleToTarget(deskewedPhoto, renderBmp.Width, renderBmp.Height);
        scaledPhoto.SetImmutable();

        byte[] scaledPhotoGray = ExtractLuma(scaledPhoto);
        bool[] photoInkMask = opts.FixedThreshold is { } fixedThreshold
            ? ThresholdFixed(scaledPhotoGray, fixedThreshold)
            : ThresholdAdaptiveSauvola(scaledPhotoGray, renderBmp.Width, renderBmp.Height);

        DespeckleIsolatedPixels(photoInkMask, renderBmp.Width, renderBmp.Height);

        byte[] thresholdedPng = EncodeMaskPng(photoInkMask, renderBmp.Width, renderBmp.Height);
        RenderDifference diff = RenderComparison.CompareWithMask(
            renderBmp, photoInkMask, renderBmp.Width, renderBmp.Height);
        double edgeDiffMm = diff.EdgeDifferenceDots / (double)dpmm;

        int sharedInk = (diff.LeftInk + diff.RightInk - diff.DisagreeingPixels) / 2;
        int unionInk = diff.LeftInk + diff.RightInk - sharedInk;
        double iou = unionInk > 0 ? sharedInk / (double)unionInk : 1.0;

        byte[] sideBySidePng = BuildSideBySidePng(scaledPhoto, renderBmp);
        byte[] overlay50Png = BuildOverlay50Png(scaledPhotoGray, renderBmp);

        IReadOnlyList<PhotoDecodedBarcode> barcodes = opts.DecodePhotoBarcodes
            ? DecodeBarcodesFromPhoto(deskewedPhoto, scaledPhotoGray, renderBmp.Width, renderBmp.Height, photoInkMask)
            : [];

        string thresholdMode = opts.FixedThreshold is { } t
            ? FormattableString.Invariant($"fixed({t})")
            : "adaptive";

        string summary = FormattableString.Invariant(
            $"Ink box edge diff: {diff.EdgeDifferenceDots} dot(s) ({edgeDiffMm:0.##} mm), IoU {iou:P1}, rotation {appliedRotation:0.##} deg ({thresholdMode}).");

        return new PhotoComparisonResult(
            diff,
            edgeDiffMm,
            iou,
            sharedInk,
            renderBmp.Width,
            renderBmp.Height,
            dpmm,
            Math.Round(appliedRotation, 2),
            thresholdMode,
            sideBySidePng,
            overlay50Png,
            thresholdedPng,
            barcodes,
            summary);
    }

    private static SKBitmap CropNormalized(SKBitmap source, NormalizedCropRect crop)
    {
        int x = Math.Clamp((int)Math.Floor(crop.X * source.Width), 0, Math.Max(0, source.Width - 1));
        int y = Math.Clamp((int)Math.Floor(crop.Y * source.Height), 0, Math.Max(0, source.Height - 1));
        int w = Math.Clamp((int)Math.Ceiling(crop.Width * source.Width), 1, source.Width - x);
        int h = Math.Clamp((int)Math.Ceiling(crop.Height * source.Height), 1, source.Height - y);

        var dest = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(dest);
        canvas.Clear(SKColors.White);
        canvas.DrawBitmap(source, new SKRectI(x, y, x + w, y + h), new SKRect(0, 0, w, h));
        canvas.Flush();
        return dest;
    }

    /// <summary>
    /// Estimates a small deskew angle in [-8, +8] degrees by maximizing horizontal and
    /// vertical ink-projection variance on a downscaled adaptive-threshold mask.
    /// Returns 0 when the image is already straight or has too little ink to measure reliably.
    /// </summary>
    internal static double EstimateDeskewDegrees(SKBitmap source)
    {
        int longSide = Math.Max(source.Width, source.Height);
        double scale = longSide > 260 ? 260.0 / longSide : 1.0;
        int w = Math.Max(16, (int)Math.Round(source.Width * scale));
        int h = Math.Max(16, (int)Math.Round(source.Height * scale));

        using SKBitmap small = ScaleToTarget(source, w, h);
        byte[] smallGray = ExtractLuma(small);
        bool[] mask = ThresholdAdaptiveSauvola(smallGray, w, h);
        DespeckleIsolatedPixels(mask, w, h);

        float cx = w * 0.5f;
        float cy = h * 0.5f;
        var points = new List<(float Dx, float Dy)>(w * h / 8);
        for (int y = 0; y < h; y++)
        {
            int rowOffset = y * w;
            for (int x = 0; x < w; x++)
            {
                if (mask[rowOffset + x])
                {
                    points.Add((x - cx, y - cy));
                }
            }
        }

        if (points.Count < 40)
        {
            return 0;
        }

        int diag = (int)Math.Ceiling(Math.Sqrt(w * w + h * h)) + 4;
        int halfDiag = diag / 2;
        int[] rowCounts = new int[diag];
        int[] colCounts = new int[diag];

        double ScoreAngle(double deg)
        {
            Array.Clear(rowCounts);
            Array.Clear(colCounts);
            double rad = deg * Math.PI / 180.0;
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);

            for (int i = 0; i < points.Count; i++)
            {
                (float dx, float dy) = points[i];
                int rx = (int)Math.Round(dx * cos - dy * sin) + halfDiag;
                int ry = (int)Math.Round(dx * sin + dy * cos) + halfDiag;
                if ((uint)rx < (uint)diag)
                {
                    colCounts[rx]++;
                }

                if ((uint)ry < (uint)diag)
                {
                    rowCounts[ry]++;
                }
            }

            double rowEnergy = 0;
            double colEnergy = 0;
            for (int i = 0; i < diag; i++)
            {
                long r = rowCounts[i];
                long c = colCounts[i];
                rowEnergy += r * r;
                colEnergy += c * c;
            }

            return rowEnergy + colEnergy;
        }

        double zeroScore = ScoreAngle(0);
        double bestAngle = 0;
        double bestScore = zeroScore;

        // Coarse pass: -8.0 to +8.0 deg in 0.5 deg increments.
        for (int step = -16; step <= 16; step++)
        {
            if (step == 0)
            {
                continue;
            }

            double deg = step * 0.5;
            double score = ScoreAngle(deg);
            if (score > bestScore)
            {
                bestScore = score;
                bestAngle = deg;
            }
        }

        // Fine pass: +/- 0.5 deg around the coarse peak in 0.1 deg increments.
        double coarseBest = bestAngle;
        for (int step = -5; step <= 5; step++)
        {
            double deg = coarseBest + step * 0.1;
            if (Math.Abs(deg) > 8.0)
            {
                continue;
            }

            double score = ScoreAngle(deg);
            if (score > bestScore)
            {
                bestScore = score;
                bestAngle = deg;
            }
        }

        // Only deskew when the tilt is meaningful and clearly improves alignment energy.
        if (Math.Abs(bestAngle) < 0.25 || zeroScore <= 0 || bestScore < zeroScore * 1.03)
        {
            return 0;
        }

        return bestAngle;
    }

    private static SKBitmap RotateAroundCenter(SKBitmap source, double degrees)
    {
        var dest = new SKBitmap(new SKImageInfo(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(dest);
        using SKImage img = SKImage.FromBitmap(source);

        // Clamp edge pixels into the exposed rotation corners so uneven lighting on paper
        // continues smoothly instead of creating a sharp paper-to-white step edge that
        // adaptive thresholding would misclassify as ink.
        float cx = source.Width * 0.5f;
        float cy = source.Height * 0.5f;
        SKMatrix matrix = SKMatrix.CreateRotationDegrees((float)degrees, cx, cy);
        using SKShader shader = SKShader.CreateImage(
            img,
            SKShaderTileMode.Clamp,
            SKShaderTileMode.Clamp,
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear),
            matrix);
        using var paint = new SKPaint { Shader = shader };

        canvas.DrawRect(0, 0, source.Width, source.Height, paint);
        canvas.Flush();
        return dest;
    }

    private static SKBitmap ScaleToTarget(SKBitmap source, int targetWidth, int targetHeight)
    {
        var dest = new SKBitmap(new SKImageInfo(targetWidth, targetHeight, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(dest);
        using SKImage img = SKImage.FromBitmap(source);
        canvas.Clear(SKColors.White);
        canvas.DrawImage(
            img,
            new SKRect(0, 0, targetWidth, targetHeight),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        canvas.Flush();
        return dest;
    }

    private static byte[] ExtractLuma(SKBitmap bitmap)
    {
        SKBitmap? converted = null;
        try
        {
            SKBitmap src = EnsureSupportedFormat(bitmap, out converted);
            int w = src.Width;
            int h = src.Height;
            int rowBytes = src.RowBytes;
            byte[] gray = new byte[w * h];
            ReadOnlySpan<byte> px = src.GetPixelSpan();

            if (src.ColorType == SKColorType.Gray8)
            {
                for (int y = 0; y < h; y++)
                {
                    px.Slice(y * rowBytes, w).CopyTo(gray.AsSpan(y * w, w));
                }

                return gray;
            }

            bool isBgra = src.ColorType == SKColorType.Bgra8888;
            bool isOpaque = src.AlphaType == SKAlphaType.Opaque;
            bool isUnpremul = src.AlphaType == SKAlphaType.Unpremul;
            int byteWidth = w * 4;

            for (int y = 0; y < h; y++)
            {
                ReadOnlySpan<byte> row = px.Slice(y * rowBytes, byteWidth);
                int dstRow = y * w;
                for (int x = 0; x < w; x++)
                {
                    int p = x * 4;
                    byte b = isBgra ? row[p] : row[p + 2];
                    byte g = row[p + 1];
                    byte r = isBgra ? row[p + 2] : row[p];

                    if (!isOpaque)
                    {
                        byte a = row[p + 3];
                        if (a < 255)
                        {
                            // Composite onto white stock.
                            int invA = 255 - a;
                            if (isUnpremul)
                            {
                                r = (byte)((r * a + 255 * invA) / 255);
                                g = (byte)((g * a + 255 * invA) / 255);
                                b = (byte)((b * a + 255 * invA) / 255);
                            }
                            else
                            {
                                r = (byte)Math.Clamp(r + invA, 0, 255);
                                g = (byte)Math.Clamp(g + invA, 0, 255);
                                b = (byte)Math.Clamp(b + invA, 0, 255);
                            }
                        }
                    }

                    gray[dstRow + x] = (byte)((r * 299 + g * 587 + b * 114) / 1000);
                }
            }

            return gray;
        }
        finally
        {
            converted?.Dispose();
        }
    }

    private static bool[] ThresholdFixed(byte[] gray, byte threshold)
    {
        bool[] mask = new bool[gray.Length];
        for (int i = 0; i < gray.Length; i++)
        {
            mask[i] = gray[i] < threshold;
        }

        return mask;
    }

    /// <summary>
    /// Integral-image Sauvola adaptive thresholding with a minimum local-contrast guard so
    /// uneven shadows across blank paper stay clean while dark text, lines, and barcodes
    /// remain crisp.
    /// </summary>
    private static bool[] ThresholdAdaptiveSauvola(byte[] gray, int w, int h)
    {
        int stride = w + 1;
        int totalCells = stride * (h + 1);
        long[] integral = ArrayPool<long>.Shared.Rent(totalCells);
        long[] integralSq = ArrayPool<long>.Shared.Rent(totalCells);
        try
        {
            Array.Clear(integral, 0, stride);
            Array.Clear(integralSq, 0, stride);

            long totalSum = 0;
            for (int y = 0; y < h; y++)
            {
                long rowSum = 0;
                long rowSumSq = 0;
                int rowBase = y * w;
                int prevIntRow = y * stride;
                int curIntRow = (y + 1) * stride;
                integral[curIntRow] = 0;
                integralSq[curIntRow] = 0;
                for (int x = 0; x < w; x++)
                {
                    long v = gray[rowBase + x];
                    rowSum += v;
                    rowSumSq += v * v;
                    integral[curIntRow + x + 1] = integral[prevIntRow + x + 1] + rowSum;
                    integralSq[curIntRow + x + 1] = integralSq[prevIntRow + x + 1] + rowSumSq;
                }

                totalSum += rowSum;
            }

            double globalMean = totalSum / (double)Math.Max(1, w * h);
            double darkFloor = Math.Min(globalMean * 0.35, 55.0);
            int radius = Math.Clamp(Math.Min(w, h) / 14, 12, 40);
            const double k = 0.20;
            const double minLocalContrast = 14.0;

            bool[] mask = new bool[w * h];
            for (int y = 0; y < h; y++)
            {
                int y0 = Math.Max(0, y - radius);
                int y1 = Math.Min(h - 1, y + radius);
                int r0 = y0 * stride;
                int r1 = (y1 + 1) * stride;
                int rowBase = y * w;

                for (int x = 0; x < w; x++)
                {
                    int x0 = Math.Max(0, x - radius);
                    int x1 = Math.Min(w - 1, x + radius);

                    int count = (x1 - x0 + 1) * (y1 - y0 + 1);
                    long sum = integral[r1 + x1 + 1] - integral[r0 + x1 + 1]
                             - integral[r1 + x0] + integral[r0 + x0];
                    long sumSq = integralSq[r1 + x1 + 1] - integralSq[r0 + x1 + 1]
                               - integralSq[r1 + x0] + integralSq[r0 + x0];

                    double mean = sum / (double)count;
                    double variance = Math.Max(0.0, (sumSq / (double)count) - (mean * mean));
                    double std = Math.Sqrt(variance);
                    double sauvola = mean * (1.0 + k * (std / 128.0 - 1.0));

                    byte val = gray[rowBase + x];
                    mask[rowBase + x] = (val < sauvola && (mean - val) >= minLocalContrast) || val < darkFloor;
                }
            }

            return mask;
        }
        finally
        {
            ArrayPool<long>.Shared.Return(integral);
            ArrayPool<long>.Shared.Return(integralSq);
        }
    }

    private static void DespeckleIsolatedPixels(bool[] mask, int w, int h)
    {
        if (w < 3 || h < 3)
        {
            return;
        }

        for (int y = 1; y < h - 1; y++)
        {
            int row = y * w;
            for (int x = 1; x < w - 1; x++)
            {
                if (!mask[row + x])
                {
                    continue;
                }

                if (!mask[row - w + x - 1] && !mask[row - w + x] && !mask[row - w + x + 1] &&
                    !mask[row + x - 1] && !mask[row + x + 1] &&
                    !mask[row + w + x - 1] && !mask[row + w + x] && !mask[row + w + x + 1])
                {
                    mask[row + x] = false;
                }
            }
        }
    }

    private static byte[] EncodeMaskPng(bool[] mask, int width, int height)
    {
        using var bmp = new SKBitmap(new SKImageInfo(width, height, SKColorType.Gray8, SKAlphaType.Opaque));
        Span<byte> px = bmp.GetPixelSpan();
        int rowBytes = bmp.RowBytes;
        for (int y = 0; y < height; y++)
        {
            Span<byte> dstRow = px.Slice(y * rowBytes, width);
            int srcBase = y * width;
            for (int x = 0; x < width; x++)
            {
                dstRow[x] = mask[srcBase + x] ? (byte)0 : (byte)255;
            }
        }

        bmp.SetImmutable();
        using SKImage? img = SKImage.FromBitmap(bmp);
        if (img is not null)
        {
            using SKData? data = img.Encode(SKEncodedImageFormat.Png, 100);
            if (data is not null)
            {
                return data.ToArray();
            }
        }

        using var fallback = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        Span<byte> fbPx = fallback.GetPixelSpan();
        int fbRowBytes = fallback.RowBytes;
        for (int y = 0; y < height; y++)
        {
            Span<uint> dstRow = MemoryMarshal.Cast<byte, uint>(fbPx.Slice(y * fbRowBytes, width * 4));
            int srcBase = y * width;
            for (int x = 0; x < width; x++)
            {
                dstRow[x] = mask[srcBase + x] ? 0xFF000000u : 0xFFFFFFFFu;
            }
        }

        fallback.SetImmutable();
        using SKImage fbImg = SKImage.FromBitmap(fallback);
        using SKData fbData = fbImg.Encode(SKEncodedImageFormat.Png, 100);
        return fbData.ToArray();
    }

    private static byte[] BuildSideBySidePng(SKBitmap scaledPhoto, SKBitmap renderBmp)
    {
        int w = renderBmp.Width;
        int h = renderBmp.Height;
        const int headerH = 22;
        const int dividerW = 4;
        int totalW = w * 2 + dividerW;
        int totalH = h + headerH;

        using var surface = SKSurface.Create(new SKImageInfo(totalW, totalH, SKColorType.Bgra8888, SKAlphaType.Opaque));
        SKCanvas canvas = surface.Canvas;
        canvas.Clear(SKColors.White);

        using var headerBg = new SKPaint { Color = new SKColor(0xF1, 0xF5, 0xF9), Style = SKPaintStyle.Fill };
        using var dividerPaint = new SKPaint { Color = new SKColor(0xCB, 0xD5, 0xE1), Style = SKPaintStyle.Fill };
        using var textPaint = new SKPaint { Color = new SKColor(0x0F, 0x17, 0x2A), IsAntialias = true };
        using var font = new SKFont(SKTypeface.Default, 13);

        canvas.DrawRect(0, 0, totalW, headerH, headerBg);
        canvas.DrawRect(w, 0, dividerW, totalH, dividerPaint);
        canvas.DrawRect(0, headerH - 1, totalW, 1, dividerPaint);

        canvas.DrawText("Photo (aligned)", 8, 15, SKTextAlign.Left, font, textPaint);
        canvas.DrawText("Candidate Render", w + dividerW + 8, 15, SKTextAlign.Left, font, textPaint);

        canvas.DrawBitmap(scaledPhoto, 0, headerH);
        canvas.DrawBitmap(renderBmp, w + dividerW, headerH);
        canvas.Flush();

        using SKImage snap = surface.Snapshot();
        using SKData encoded = snap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    /// <summary>
    /// 50% blend overlay: 50% aligned photo grayscale + 50% candidate render tinted royal blue
    /// so photo-only ink appears neutral dark gray, render-only ink appears blue, and aligned
    /// overlap appears deep navy.
    /// </summary>
    private static byte[] BuildOverlay50Png(byte[] photoGray, SKBitmap renderBmp)
    {
        SKBitmap? converted = null;
        try
        {
            SKBitmap src = EnsureSupportedFormat(renderBmp, out converted);
            int w = src.Width;
            int h = src.Height;
            ReadOnlySpan<byte> renderPx = src.GetPixelSpan();
            int renderRowBytes = src.RowBytes;
            bool isGray = src.ColorType == SKColorType.Gray8;
            bool isBgra = src.ColorType == SKColorType.Bgra8888;
            bool isOpaque = src.AlphaType == SKAlphaType.Opaque || isGray;
            bool isPremul = src.AlphaType == SKAlphaType.Premul;
            int srcBpp = isGray ? 1 : 4;
            int redOffset = isBgra ? 2 : 0;

            using var overlay = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
            Span<byte> dst = overlay.GetPixelSpan();
            int dstRowBytes = overlay.RowBytes;

            for (int y = 0; y < h; y++)
            {
                ReadOnlySpan<byte> srcRow = renderPx.Slice(y * renderRowBytes, w * srcBpp);
                Span<byte> dstRow = dst.Slice(y * dstRowBytes, w * 4);
                int grayRow = y * w;

                for (int x = 0; x < w; x++)
                {
                    byte pg = photoGray[grayRow + x];
                    bool renderInk;
                    if (isGray)
                    {
                        renderInk = srcRow[x] < InkThreshold;
                    }
                    else
                    {
                        int sp = x * 4;
                        byte r = srcRow[sp + redOffset];
                        if (isOpaque)
                        {
                            renderInk = r < InkThreshold;
                        }
                        else
                        {
                            uint a = srcRow[sp + 3];
                            if (a < InkThreshold)
                            {
                                renderInk = false;
                            }
                            else
                            {
                                if (isPremul && a < 255)
                                {
                                    r = Unpremultiply(r, a);
                                }

                                renderInk = r < InkThreshold;
                            }
                        }
                    }

                    // Render layer: vivid blue (#1D4ED8) for ink, white (#FFFFFF) for stock.
                    byte cr = renderInk ? (byte)0x1D : (byte)0xFF;
                    byte cg = renderInk ? (byte)0x4E : (byte)0xFF;
                    byte cb = renderInk ? (byte)0xD8 : (byte)0xFF;

                    // 50% blend (BGRA output).
                    int dp = x * 4;
                    dstRow[dp] = (byte)((pg + cb) / 2);
                    dstRow[dp + 1] = (byte)((pg + cg) / 2);
                    dstRow[dp + 2] = (byte)((pg + cr) / 2);
                    dstRow[dp + 3] = 255;
                }
            }

            overlay.SetImmutable();
            using SKImage img = SKImage.FromBitmap(overlay);
            using SKData encoded = img.Encode(SKEncodedImageFormat.Png, 100);
            return encoded.ToArray();
        }
        finally
        {
            converted?.Dispose();
        }
    }

    private static IReadOnlyList<PhotoDecodedBarcode> DecodeBarcodesFromPhoto(
        SKBitmap deskewedPhoto,
        byte[] scaledPhotoGray,
        int scaledWidth,
        int scaledHeight,
        bool[] thresholdedMask)
    {
        var found = new List<PhotoDecodedBarcode>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        bool sameSize = deskewedPhoto.Width == scaledWidth && deskewedPhoto.Height == scaledHeight;
        byte[] scanGray;
        int scanWidth;
        int scanHeight;

        if (sameSize)
        {
            scanGray = scaledPhotoGray;
            scanWidth = scaledWidth;
            scanHeight = scaledHeight;
        }
        else
        {
            int longSide = Math.Max(deskewedPhoto.Width, deskewedPhoto.Height);
            if (longSide > MaxBarcodeScanLongSide)
            {
                double scale = MaxBarcodeScanLongSide / (double)longSide;
                scanWidth = Math.Max(1, (int)Math.Round(deskewedPhoto.Width * scale));
                scanHeight = Math.Max(1, (int)Math.Round(deskewedPhoto.Height * scale));
                using SKBitmap downscaled = ScaleToTarget(deskewedPhoto, scanWidth, scanHeight);
                scanGray = ExtractLuma(downscaled);
            }
            else
            {
                scanWidth = deskewedPhoto.Width;
                scanHeight = deskewedPhoto.Height;
                scanGray = ExtractLuma(deskewedPhoto);
            }
        }

        TryDecodeAll(
            new Gray8LuminanceSource(scanGray, scanWidth, scanHeight),
            SupportedPhotoFormats,
            found,
            seen,
            isBinaryMask: false);

        // Always also scan the Sauvola-thresholded mask because uneven lighting and blur
        // often obscure 1D barcodes in the raw photo while 2D codes already decoded.
        byte[] maskGray = new byte[thresholdedMask.Length];
        for (int i = 0; i < thresholdedMask.Length; i++)
        {
            maskGray[i] = thresholdedMask[i] ? (byte)0 : (byte)255;
        }

        TryDecodeAll(
            new Gray8LuminanceSource(maskGray, scaledWidth, scaledHeight),
            SupportedPhotoFormats,
            found,
            seen,
            isBinaryMask: true);

        // Full-label multi-barcode scans can miss isolated 2D symbols (especially Data Matrix,
        // whose WhiteRectangleDetector seeds from the image center and gets pulled onto nearby
        // text or divider rules). Extract coarse ink connected components and scan each
        // isolated candidate region with a clean white margin.
        ScanInkComponentRegions(
            sameSize ? scaledPhotoGray : null,
            maskGray,
            scaledWidth,
            scaledHeight,
            thresholdedMask,
            found,
            seen);

        return found;
    }

    private static void ScanInkComponentRegions(
        byte[]? alignedPhotoGray,
        byte[] maskGray,
        int w,
        int h,
        bool[] thresholdedMask,
        List<PhotoDecodedBarcode> found,
        HashSet<string> seen)
    {
        if (w < 40 || h < 40)
        {
            return;
        }

        int cell = Math.Clamp(Math.Min(w, h) / 45, 6, 14);
        int gw = (w + cell - 1) / cell;
        int gh = (h + cell - 1) / cell;
        bool[] occ = new bool[gw * gh];

        for (int y = 0; y < h; y++)
        {
            int gy = y / cell;
            int row = y * w;
            int gRow = gy * gw;
            for (int x = 0; x < w; x++)
            {
                if (thresholdedMask[row + x])
                {
                    occ[gRow + (x / cell)] = true;
                }
            }
        }

        bool[] visited = new bool[gw * gh];
        var queue = new Queue<int>();
        var boxes = new List<SKRectI>();

        for (int sy = 0; sy < gh; sy++)
        {
            for (int sx = 0; sx < gw; sx++)
            {
                int start = sy * gw + sx;
                if (!occ[start] || visited[start])
                {
                    continue;
                }

                visited[start] = true;
                queue.Enqueue(start);
                int minX = sx, maxX = sx, minY = sy, maxY = sy;

                while (queue.Count > 0)
                {
                    int cur = queue.Dequeue();
                    int cx = cur % gw;
                    int cy = cur / gw;
                    if (cx < minX) minX = cx;
                    if (cx > maxX) maxX = cx;
                    if (cy < minY) minY = cy;
                    if (cy > maxY) maxY = cy;

                    if (cx > 0 && occ[cur - 1] && !visited[cur - 1]) { visited[cur - 1] = true; queue.Enqueue(cur - 1); }
                    if (cx + 1 < gw && occ[cur + 1] && !visited[cur + 1]) { visited[cur + 1] = true; queue.Enqueue(cur + 1); }
                    if (cy > 0 && occ[cur - gw] && !visited[cur - gw]) { visited[cur - gw] = true; queue.Enqueue(cur - gw); }
                    if (cy + 1 < gh && occ[cur + gw] && !visited[cur + gw]) { visited[cur + gw] = true; queue.Enqueue(cur + gw); }
                }

                int px0 = minX * cell;
                int py0 = minY * cell;
                int px1 = Math.Min(w, (maxX + 1) * cell);
                int py1 = Math.Min(h, (maxY + 1) * cell);
                int bw = px1 - px0;
                int bh = py1 - py0;

                // Keep barcode-sized isolated clusters and skip tiny text fragments or full-label borders.
                if (bw >= 36 && bh >= 36 && !(bw > w * 0.85 && bh > h * 0.85))
                {
                    boxes.Add(new SKRectI(px0, py0, px1, py1));
                }
            }
        }

        // Scan up to the 10 largest candidate ink regions.
        boxes.Sort((a, b) => (b.Width * b.Height).CompareTo(a.Width * a.Height));
        int limit = Math.Min(boxes.Count, 10);
        const int pad = 16;

        for (int i = 0; i < limit; i++)
        {
            SKRectI box = boxes[i];
            int roiW = box.Width + pad * 2;
            int roiH = box.Height + pad * 2;
            byte[] maskRoi = CropGrayWithWhiteBorder(maskGray, w, box, pad);
            TryDecodeAll(
                new Gray8LuminanceSource(maskRoi, roiW, roiH),
                SupportedPhotoFormats,
                found,
                seen,
                isBinaryMask: true);

            // Also scan the corresponding grayscale crop when sizes match (helps blurred 2D grids).
            if (alignedPhotoGray is not null)
            {
                byte[] photoRoi = CropGrayWithWhiteBorder(alignedPhotoGray, w, box, pad);
                TryDecodeAll(
                    new Gray8LuminanceSource(photoRoi, roiW, roiH),
                    Supported2DFormats,
                    found,
                    seen,
                    isBinaryMask: false);
            }
        }
    }

    private static byte[] CropGrayWithWhiteBorder(byte[] source, int srcWidth, SKRectI rect, int border)
    {
        int dstW = rect.Width + border * 2;
        int dstH = rect.Height + border * 2;
        byte[] dst = new byte[dstW * dstH];
        Array.Fill(dst, (byte)255);

        for (int y = 0; y < rect.Height; y++)
        {
            Buffer.BlockCopy(
                source,
                (rect.Top + y) * srcWidth + rect.Left,
                dst,
                (border + y) * dstW + border,
                rect.Width);
        }

        return dst;
    }

    private static void TryDecodeAll(
        LuminanceSource source,
        BarcodeFormat[] formats,
        List<PhotoDecodedBarcode> found,
        HashSet<string> seen,
        bool isBinaryMask)
    {
        if (source.Width <= 0 || source.Height <= 0)
        {
            return;
        }

        var hints = new Dictionary<DecodeHintType, object>
        {
            [DecodeHintType.TRY_HARDER] = true,
            [DecodeHintType.POSSIBLE_FORMATS] = formats,
            [DecodeHintType.CHARACTER_SET] = "UTF-8",
        };

        var multi = new GenericMultipleBarcodeReader(new MultiFormatReader());
        Binarizer[] binarizers = isBinaryMask
            ? [new GlobalHistogramBinarizer(source)]
            : [new HybridBinarizer(source), new GlobalHistogramBinarizer(source)];

        foreach (Binarizer binarizer in binarizers)
        {
            try
            {
                Result[]? results = multi.decodeMultiple(new BinaryBitmap(binarizer), hints);
                if (results is null)
                {
                    continue;
                }

                foreach (Result r in results)
                {
                    if (string.IsNullOrEmpty(r.Text))
                    {
                        continue;
                    }

                    string fmt = r.BarcodeFormat.ToString();
                    string formatted = BarcodeDecodeCheck.FormatDecodedPayload(r.Text);
                    if (seen.Add($"{fmt}:{formatted}"))
                    {
                        found.Add(new PhotoDecodedBarcode(fmt, formatted));
                    }
                }
            }
            catch (ReaderException)
            {
                // Try the next binarizer.
            }
        }
    }

    private static byte Unpremultiply(byte c, uint a)
    {
        if (a == 0)
        {
            return 0;
        }

        if (c >= a)
        {
            return 255;
        }

        // Matches Skia's 24-bit fixed-point unpremultiply scale used by SKBitmap.GetPixel.
        ulong scale = ((255UL << 24) + (a >> 1)) / a;
        return (byte)((c * scale + 0x800000UL) >> 24);
    }

    private static SKBitmap EnsureSupportedFormat(SKBitmap source, out SKBitmap? converted)
    {
        if (source.ColorType is SKColorType.Bgra8888 or SKColorType.Rgba8888 or SKColorType.Gray8)
        {
            converted = null;
            return source;
        }

        var targetInfo = new SKImageInfo(
            source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        var target = new SKBitmap(targetInfo);
        using SKPixmap? srcPixmap = source.PeekPixels();
        using SKPixmap? dstPixmap = target.PeekPixels();
        if (srcPixmap is null || dstPixmap is null || !srcPixmap.ReadPixels(dstPixmap))
        {
            using var canvas = new SKCanvas(target);
            canvas.Clear(SKColors.Transparent);
            canvas.DrawBitmap(source, 0, 0);
            canvas.Flush();
        }

        converted = target;
        return target;
    }
}
