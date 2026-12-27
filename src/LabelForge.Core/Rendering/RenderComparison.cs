using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using LabelForge.Core.Model;
using SkiaSharp;

namespace LabelForge.Core.Rendering;

/// <summary>How two renderings of the same ZPL differ.</summary>
/// <param name="Comparable">False when one side produced no image, or the two came out
/// different sizes. The ink counts and the boxes still stand; only
/// <paramref name="DisagreeingPixels"/> needs the two to line up.</param>
/// <param name="LeftInk">Ink pixels in the first image.</param>
/// <param name="RightInk">Ink pixels in the second.</param>
/// <param name="LeftBounds">The box the first image's ink occupies.</param>
/// <param name="RightBounds">The box the second image's ink occupies.</param>
/// <param name="DisagreeingPixels">Pixels one drew and the other did not, in either
/// direction. Zero only when the two are identical.</param>
/// <param name="Summary">The one line a person reads.</param>
public readonly record struct RenderDifference(
    bool Comparable,
    int LeftInk,
    int RightInk,
    DotRect LeftBounds,
    DotRect RightBounds,
    int DisagreeingPixels,
    string Summary)
{
    /// <summary>
    /// The largest disagreement between the two ink boxes, in dots, on any edge.
    ///
    /// This is the number that matters and the ink count is not, which was learned by
    /// using this against the service rather than reasoned out. Measured on text, the two
    /// engines agree on the box to within 2 dots and disagree about the ink inside it by
    /// 60 per cent: same size, same place, lighter strokes. A label is right or wrong
    /// about where things are and how big they are; how heavy the preview draws them is
    /// cosmetic.
    /// </summary>
    public int EdgeDifferenceDots =>
        Math.Max(
            Math.Max(
                Math.Abs(LeftBounds.X - RightBounds.X),
                Math.Abs(LeftBounds.Y - RightBounds.Y)),
            Math.Max(
                Math.Abs((LeftBounds.X + LeftBounds.Width) - (RightBounds.X + RightBounds.Width)),
                Math.Abs((LeftBounds.Y + LeftBounds.Height) - (RightBounds.Y + RightBounds.Height))));

    /// <summary>How far apart the two are, as a fraction of the larger ink count. Zero
    /// when neither drew anything, which is agreement rather than a division by zero.</summary>
    public double InkDifference =>
        Math.Max(LeftInk, RightInk) is var most and > 0
            ? Math.Abs(LeftInk - RightInk) / (double)most
            : 0;
}

/// <summary>
/// Compares two rendered labels (backlog E2).
///
/// Deliberately no network and no renderer of its own: it takes two PNGs (or decoded
/// bitmaps) and answers how they differ, so it is testable without touching Labelary and
/// the comparison means the same thing wherever the second image came from.
///
/// Ink is counted rather than colour compared, because a label is one bit deep and the
/// question is always "did the same dots go down". Two numbers that agree are not proof
/// the pictures match, which is why the per-pixel disagreement is reported too whenever
/// the sizes allow it.
/// </summary>
public static class RenderComparison
{
    /// <summary>A pixel counts as ink below this. Both engines draw black on white and
    /// antialias the edges, so a mid grey has to fall one side or the other; half way is
    /// the only choice that treats the two engines alike.</summary>
    private const byte InkThreshold = 128;

    public static RenderDifference Compare(byte[]? left, byte[]? right)
    {
        using SKBitmap? a = Decode(left);
        using SKBitmap? b = Decode(right);
        return Compare(a, b);
    }

    public static RenderDifference Compare(SKBitmap? left, SKBitmap? right)
    {
        if (left is null || right is null)
        {
            string which = (left is null, right is null) switch
            {
                (true, true) => "Neither renderer produced an image",
                (true, false) => "The offline renderer produced no image",
                _ => "Labelary produced no image",
            };

            (int leftInkMissing, DotRect leftBoxMissing) = Measure(left);
            (int rightInkMissing, DotRect rightBoxMissing) = Measure(right);

            return new RenderDifference(
                false, leftInkMissing, rightInkMissing, leftBoxMissing, rightBoxMissing, 0,
                which + ", so there is nothing to compare.");
        }

        SKBitmap? convertedLeft = null;
        SKBitmap? convertedRight = null;
        try
        {
            SKBitmap a = EnsureSupportedFormat(left, out convertedLeft);
            SKBitmap b = EnsureSupportedFormat(right, out convertedRight);

            if (a.Width != b.Width || a.Height != b.Height)
            {
                (int lInk, DotRect lBox) = MeasureSupported(a);
                (int rInk, DotRect rBox) = MeasureSupported(b);

                // Not a failure. The two round a label's dot size independently, so a label
                // whose millimetres do not land on whole dots comes back a pixel adrift, and
                // everything except the per-pixel count is still worth having.
                var adrift = new RenderDifference(
                    false, lInk, rInk, lBox, rBox, 0, string.Empty);

                return adrift with
                {
                    Summary = string.Format(
                        CultureInfo.CurrentCulture,
                        "Canvas sizes differ ({0}x{1} against {2}x{3}), so the pixels cannot be "
                        + "lined up. Ink boxes are within {4} dot(s); ink {5:P1} apart.",
                        a.Width, a.Height, b.Width, b.Height,
                        adrift.EdgeDifferenceDots,
                        Difference(lInk, rInk)),
                };
            }

            if (a.Width == 0 || a.Height == 0)
            {
                var empty = new RenderDifference(true, 0, 0, default, default, 0, string.Empty);
                return empty with { Summary = Describe(empty, 0) };
            }

            int leftInk, rightInk, disagreeing;
            DotRect leftBox, rightBox;
            if (BitConverter.IsLittleEndian && Is32BitRgb(a.ColorType) && Is32BitRgb(b.ColorType))
            {
                (leftInk, rightInk, leftBox, rightBox, disagreeing) = Compare32Bit(a, b);
            }
            else
            {
                (leftInk, rightInk, leftBox, rightBox, disagreeing) = CompareGeneral(a, b);
            }

            var difference = new RenderDifference(
                true, leftInk, rightInk, leftBox, rightBox, disagreeing, string.Empty);

            return difference with { Summary = Describe(difference, a.Width * a.Height) };
        }
        finally
        {
            convertedLeft?.Dispose();
            convertedRight?.Dispose();
        }
    }

    internal static RenderDifference CompareWithMask(
        SKBitmap left,
        ReadOnlySpan<bool> rightInkMask,
        int rightWidth,
        int rightHeight)
    {
        ArgumentNullException.ThrowIfNull(left);
        if (rightWidth < 0 || rightHeight < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(rightWidth), "Mask dimensions must be non-negative.");
        }

        if ((long)rightWidth * rightHeight > rightInkMask.Length)
        {
            throw new ArgumentException("Ink mask buffer is smaller than width * height.", nameof(rightInkMask));
        }

        SKBitmap? convertedLeft = null;
        try
        {
            SKBitmap a = EnsureSupportedFormat(left, out convertedLeft);

            if (a.Width != rightWidth || a.Height != rightHeight)
            {
                (int lInk, DotRect lBox) = MeasureSupported(a);
                (int rInk, DotRect rBox) = MeasureMask(rightInkMask, rightWidth, rightHeight);

                var adrift = new RenderDifference(
                    false, lInk, rInk, lBox, rBox, 0, string.Empty);

                return adrift with
                {
                    Summary = string.Format(
                        CultureInfo.CurrentCulture,
                        "Canvas sizes differ ({0}x{1} against {2}x{3}), so the pixels cannot be "
                        + "lined up. Ink boxes are within {4} dot(s); ink {5:P1} apart.",
                        a.Width, a.Height, rightWidth, rightHeight,
                        adrift.EdgeDifferenceDots,
                        Difference(lInk, rInk)),
                };
            }

            int width = a.Width;
            int height = a.Height;
            if (width == 0 || height == 0)
            {
                var empty = new RenderDifference(true, 0, 0, default, default, 0, string.Empty);
                return empty with { Summary = Describe(empty, 0) };
            }

            ReadOnlySpan<byte> spanA = a.GetPixelSpan();
            int rowBytesA = a.RowBytes;
            SKColorType typeA = a.ColorType;
            SKAlphaType alphaA = a.AlphaType;
            bool isOpaqueA = alphaA == SKAlphaType.Opaque || typeA == SKColorType.Gray8;
            bool isPremulA = alphaA == SKAlphaType.Premul;
            int bppA = BytesPerPixel(typeA);
            int redOffsetA = RedOffset(typeA);

            int leftInk = 0;
            int rightInk = 0;
            int disagreeing = 0;
            int lMinX = int.MaxValue, lMinY = int.MaxValue, lMaxX = -1, lMaxY = -1;
            int rMinX = int.MaxValue, rMinY = int.MaxValue, rMaxX = -1, rMaxY = -1;

            for (int y = 0; y < height; y++)
            {
                ReadOnlySpan<byte> rowA = spanA.Slice(y * rowBytesA, width * bppA);
                ReadOnlySpan<bool> maskRow = rightInkMask.Slice(y * width, width);
                int lRowFirst = int.MaxValue, lRowLast = -1;
                int rRowFirst = int.MaxValue, rRowLast = -1;

                for (int x = 0; x < width; x++)
                {
                    bool aInk = IsInkByte(rowA, x * bppA, typeA, redOffsetA, isOpaqueA, isPremulA);
                    bool bInk = maskRow[x];

                    if (aInk)
                    {
                        leftInk++;
                        if (x < lRowFirst) lRowFirst = x;
                        lRowLast = x;
                    }

                    if (bInk)
                    {
                        rightInk++;
                        if (x < rRowFirst) rRowFirst = x;
                        rRowLast = x;
                    }

                    if (aInk != bInk)
                    {
                        disagreeing++;
                    }
                }

                if (lRowLast >= 0)
                {
                    if (lRowFirst < lMinX) lMinX = lRowFirst;
                    if (lRowLast > lMaxX) lMaxX = lRowLast;
                    if (y < lMinY) lMinY = y;
                    lMaxY = y;
                }

                if (rRowLast >= 0)
                {
                    if (rRowFirst < rMinX) rMinX = rRowFirst;
                    if (rRowLast > rMaxX) rMaxX = rRowLast;
                    if (y < rMinY) rMinY = y;
                    rMaxY = y;
                }
            }

            DotRect leftBox = lMaxX < 0 ? default : new DotRect(lMinX, lMinY, lMaxX - lMinX + 1, lMaxY - lMinY + 1);
            DotRect rightBox = rMaxX < 0 ? default : new DotRect(rMinX, rMinY, rMaxX - rMinX + 1, rMaxY - rMinY + 1);
            var difference = new RenderDifference(
                true, leftInk, rightInk, leftBox, rightBox, disagreeing, string.Empty);

            return difference with { Summary = Describe(difference, width * height) };
        }
        finally
        {
            convertedLeft?.Dispose();
        }
    }

    /// <summary>
    /// The one line someone reads, and it leads with geometry on purpose.
    ///
    /// The ink count alone is misleading, which was learned by running this against the
    /// service rather than worked out beforehand. On text the two engines agree on the box
    /// to within a dot or two and disagree about the ink inside it by 60 per cent: the
    /// preview draws the same letters in the same place with lighter strokes, because it
    /// substitutes a typeface for a font that lives in the printer. A label is right or
    /// wrong about where things are and how big they are, so that goes first and the
    /// weight is named for what it is.
    /// </summary>
    private static string Describe(RenderDifference difference, int pixels)
    {
        if (difference.DisagreeingPixels == 0)
        {
            return $"Identical: {difference.LeftInk:N0} dots, pixel for pixel.";
        }

        string geometry = difference.EdgeDifferenceDots == 0
            ? "Same size and position"
            : string.Format(
                CultureInfo.CurrentCulture,
                "Ink box differs by {0} dot(s)",
                difference.EdgeDifferenceDots);

        return string.Format(
            CultureInfo.CurrentCulture,
            "{0}. Ink {1:P1} apart ({2:N0} dots against {3:N0}), {4:N0} pixels different "
            + "({5:P2} of the label).",
            geometry,
            difference.InkDifference,
            difference.LeftInk,
            difference.RightInk,
            difference.DisagreeingPixels,
            difference.DisagreeingPixels / (double)pixels);
    }

    private static (int LeftInk, int RightInk, DotRect LeftBox, DotRect RightBox, int Disagreeing)
        Compare32Bit(SKBitmap a, SKBitmap b)
    {
        int width = a.Width;
        int height = a.Height;
        ReadOnlySpan<byte> spanA = a.GetPixelSpan();
        ReadOnlySpan<byte> spanB = b.GetPixelSpan();
        int rowBytesA = a.RowBytes;
        int rowBytesB = b.RowBytes;
        int byteWidth = width * 4;

        int redShiftA = a.ColorType == SKColorType.Bgra8888 ? 16 : 0;
        int redShiftB = b.ColorType == SKColorType.Bgra8888 ? 16 : 0;
        bool isOpaqueA = a.AlphaType == SKAlphaType.Opaque;
        bool isOpaqueB = b.AlphaType == SKAlphaType.Opaque;
        bool isPremulA = a.AlphaType == SKAlphaType.Premul;
        bool isPremulB = b.AlphaType == SKAlphaType.Premul;

        int leftInk = 0;
        int rightInk = 0;
        int disagreeing = 0;
        int lMinX = int.MaxValue, lMinY = int.MaxValue, lMaxX = -1, lMaxY = -1;
        int rMinX = int.MaxValue, rMinY = int.MaxValue, rMaxX = -1, rMaxY = -1;

        int vecLen = Vector<uint>.Count;
        var allWhite = new Vector<uint>(0xFFFFFFFFu);

        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<uint> rowA = MemoryMarshal.Cast<byte, uint>(spanA.Slice(y * rowBytesA, byteWidth));
            ReadOnlySpan<uint> rowB = MemoryMarshal.Cast<byte, uint>(spanB.Slice(y * rowBytesB, byteWidth));
            int lRowFirst = int.MaxValue, lRowLast = -1;
            int rRowFirst = int.MaxValue, rRowLast = -1;

            int x = 0;
            while (x <= width - vecLen)
            {
                var va = new Vector<uint>(rowA.Slice(x));
                var vb = new Vector<uint>(rowB.Slice(x));
                if (Vector.EqualsAll(va & vb, allWhite))
                {
                    x += vecLen;
                    continue;
                }

                int end = x + vecLen;
                for (; x < end; x++)
                {
                    uint pa = rowA[x];
                    uint pb = rowB[x];
                    bool aInk = pa != 0xFFFFFFFFu && IsInk32(pa, redShiftA, isOpaqueA, isPremulA);
                    bool bInk = pb != 0xFFFFFFFFu && IsInk32(pb, redShiftB, isOpaqueB, isPremulB);

                    if (aInk)
                    {
                        leftInk++;
                        if (x < lRowFirst) lRowFirst = x;
                        lRowLast = x;
                    }

                    if (bInk)
                    {
                        rightInk++;
                        if (x < rRowFirst) rRowFirst = x;
                        rRowLast = x;
                    }

                    if (aInk != bInk)
                    {
                        disagreeing++;
                    }
                }
            }

            for (; x < width; x++)
            {
                uint pa = rowA[x];
                uint pb = rowB[x];
                bool aInk = pa != 0xFFFFFFFFu && IsInk32(pa, redShiftA, isOpaqueA, isPremulA);
                bool bInk = pb != 0xFFFFFFFFu && IsInk32(pb, redShiftB, isOpaqueB, isPremulB);

                if (aInk)
                {
                    leftInk++;
                    if (x < lRowFirst) lRowFirst = x;
                    lRowLast = x;
                }

                if (bInk)
                {
                    rightInk++;
                    if (x < rRowFirst) rRowFirst = x;
                    rRowLast = x;
                }

                if (aInk != bInk)
                {
                    disagreeing++;
                }
            }

            if (lRowLast >= 0)
            {
                if (lRowFirst < lMinX) lMinX = lRowFirst;
                if (lRowLast > lMaxX) lMaxX = lRowLast;
                if (y < lMinY) lMinY = y;
                lMaxY = y;
            }

            if (rRowLast >= 0)
            {
                if (rRowFirst < rMinX) rMinX = rRowFirst;
                if (rRowLast > rMaxX) rMaxX = rRowLast;
                if (y < rMinY) rMinY = y;
                rMaxY = y;
            }
        }

        DotRect leftBox = lMaxX < 0 ? default : new DotRect(lMinX, lMinY, lMaxX - lMinX + 1, lMaxY - lMinY + 1);
        DotRect rightBox = rMaxX < 0 ? default : new DotRect(rMinX, rMinY, rMaxX - rMinX + 1, rMaxY - rMinY + 1);
        return (leftInk, rightInk, leftBox, rightBox, disagreeing);
    }

    private static (int LeftInk, int RightInk, DotRect LeftBox, DotRect RightBox, int Disagreeing)
        CompareGeneral(SKBitmap a, SKBitmap b)
    {
        int width = a.Width;
        int height = a.Height;
        ReadOnlySpan<byte> spanA = a.GetPixelSpan();
        ReadOnlySpan<byte> spanB = b.GetPixelSpan();
        int rowBytesA = a.RowBytes;
        int rowBytesB = b.RowBytes;
        SKColorType typeA = a.ColorType;
        SKColorType typeB = b.ColorType;
        bool isOpaqueA = a.AlphaType == SKAlphaType.Opaque || typeA == SKColorType.Gray8;
        bool isOpaqueB = b.AlphaType == SKAlphaType.Opaque || typeB == SKColorType.Gray8;
        bool isPremulA = a.AlphaType == SKAlphaType.Premul;
        bool isPremulB = b.AlphaType == SKAlphaType.Premul;
        int bppA = BytesPerPixel(typeA);
        int bppB = BytesPerPixel(typeB);
        int redOffsetA = RedOffset(typeA);
        int redOffsetB = RedOffset(typeB);

        int leftInk = 0;
        int rightInk = 0;
        int disagreeing = 0;
        int lMinX = int.MaxValue, lMinY = int.MaxValue, lMaxX = -1, lMaxY = -1;
        int rMinX = int.MaxValue, rMinY = int.MaxValue, rMaxX = -1, rMaxY = -1;

        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> rowA = spanA.Slice(y * rowBytesA, width * bppA);
            ReadOnlySpan<byte> rowB = spanB.Slice(y * rowBytesB, width * bppB);
            int lRowFirst = int.MaxValue, lRowLast = -1;
            int rRowFirst = int.MaxValue, rRowLast = -1;

            for (int x = 0; x < width; x++)
            {
                bool aInk = IsInkByte(rowA, x * bppA, typeA, redOffsetA, isOpaqueA, isPremulA);
                bool bInk = IsInkByte(rowB, x * bppB, typeB, redOffsetB, isOpaqueB, isPremulB);

                if (aInk)
                {
                    leftInk++;
                    if (x < lRowFirst) lRowFirst = x;
                    lRowLast = x;
                }

                if (bInk)
                {
                    rightInk++;
                    if (x < rRowFirst) rRowFirst = x;
                    rRowLast = x;
                }

                if (aInk != bInk)
                {
                    disagreeing++;
                }
            }

            if (lRowLast >= 0)
            {
                if (lRowFirst < lMinX) lMinX = lRowFirst;
                if (lRowLast > lMaxX) lMaxX = lRowLast;
                if (y < lMinY) lMinY = y;
                lMaxY = y;
            }

            if (rRowLast >= 0)
            {
                if (rRowFirst < rMinX) rMinX = rRowFirst;
                if (rRowLast > rMaxX) rMaxX = rRowLast;
                if (y < rMinY) rMinY = y;
                rMaxY = y;
            }
        }

        DotRect leftBox = lMaxX < 0 ? default : new DotRect(lMinX, lMinY, lMaxX - lMinX + 1, lMaxY - lMinY + 1);
        DotRect rightBox = rMaxX < 0 ? default : new DotRect(rMinX, rMinY, rMaxX - rMinX + 1, rMaxY - rMinY + 1);
        return (leftInk, rightInk, leftBox, rightBox, disagreeing);
    }

    private static (int Ink, DotRect Bounds) Measure(SKBitmap? bitmap)
    {
        if (bitmap is null)
        {
            return (0, default);
        }

        SKBitmap? converted = null;
        try
        {
            return MeasureSupported(EnsureSupportedFormat(bitmap, out converted));
        }
        finally
        {
            converted?.Dispose();
        }
    }

    private static (int Ink, DotRect Bounds) MeasureSupported(SKBitmap bitmap)
    {
        int width = bitmap.Width;
        int height = bitmap.Height;
        if (width <= 0 || height <= 0)
        {
            return (0, default);
        }

        ReadOnlySpan<byte> span = bitmap.GetPixelSpan();
        int rowBytes = bitmap.RowBytes;
        SKColorType type = bitmap.ColorType;
        bool isOpaque = bitmap.AlphaType == SKAlphaType.Opaque || type == SKColorType.Gray8;
        bool isPremul = bitmap.AlphaType == SKAlphaType.Premul;

        int ink = 0;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;

        if (BitConverter.IsLittleEndian && Is32BitRgb(type))
        {
            int redShift = type == SKColorType.Bgra8888 ? 16 : 0;
            int byteWidth = width * 4;
            int vecLen = Vector<uint>.Count;
            var allWhite = new Vector<uint>(0xFFFFFFFFu);

            for (int y = 0; y < height; y++)
            {
                ReadOnlySpan<uint> row = MemoryMarshal.Cast<byte, uint>(span.Slice(y * rowBytes, byteWidth));
                int rowFirst = int.MaxValue, rowLast = -1;

                int x = 0;
                while (x <= width - vecLen)
                {
                    var v = new Vector<uint>(row.Slice(x));
                    if (Vector.EqualsAll(v, allWhite))
                    {
                        x += vecLen;
                        continue;
                    }

                    int end = x + vecLen;
                    for (; x < end; x++)
                    {
                        uint p = row[x];
                        if (p != 0xFFFFFFFFu && IsInk32(p, redShift, isOpaque, isPremul))
                        {
                            ink++;
                            if (x < rowFirst) rowFirst = x;
                            rowLast = x;
                        }
                    }
                }

                for (; x < width; x++)
                {
                    uint p = row[x];
                    if (p != 0xFFFFFFFFu && IsInk32(p, redShift, isOpaque, isPremul))
                    {
                        ink++;
                        if (x < rowFirst) rowFirst = x;
                        rowLast = x;
                    }
                }

                if (rowLast >= 0)
                {
                    if (rowFirst < minX) minX = rowFirst;
                    if (rowLast > maxX) maxX = rowLast;
                    if (y < minY) minY = y;
                    maxY = y;
                }
            }
        }
        else
        {
            int bpp = BytesPerPixel(type);
            int redOffset = RedOffset(type);
            for (int y = 0; y < height; y++)
            {
                ReadOnlySpan<byte> row = span.Slice(y * rowBytes, width * bpp);
                int rowFirst = int.MaxValue, rowLast = -1;

                for (int x = 0; x < width; x++)
                {
                    if (IsInkByte(row, x * bpp, type, redOffset, isOpaque, isPremul))
                    {
                        ink++;
                        if (x < rowFirst) rowFirst = x;
                        rowLast = x;
                    }
                }

                if (rowLast >= 0)
                {
                    if (rowFirst < minX) minX = rowFirst;
                    if (rowLast > maxX) maxX = rowLast;
                    if (y < minY) minY = y;
                    maxY = y;
                }
            }
        }

        DotRect bounds = maxX < 0 ? default : new DotRect(minX, minY, maxX - minX + 1, maxY - minY + 1);
        return (ink, bounds);
    }

    private static (int Ink, DotRect Bounds) MeasureMask(ReadOnlySpan<bool> mask, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return (0, default);
        }

        int ink = 0;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;

        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<bool> row = mask.Slice(y * width, width);
            int rowFirst = int.MaxValue, rowLast = -1;
            for (int x = 0; x < width; x++)
            {
                if (row[x])
                {
                    ink++;
                    if (x < rowFirst) rowFirst = x;
                    rowLast = x;
                }
            }

            if (rowLast >= 0)
            {
                if (rowFirst < minX) minX = rowFirst;
                if (rowLast > maxX) maxX = rowLast;
                if (y < minY) minY = y;
                maxY = y;
            }
        }

        DotRect bounds = maxX < 0 ? default : new DotRect(minX, minY, maxX - minX + 1, maxY - minY + 1);
        return (ink, bounds);
    }

    private static bool IsInk32(uint pixel, int redShift, bool isOpaque, bool isPremul)
    {
        byte r = (byte)(pixel >> redShift);
        if (isOpaque)
        {
            return r < InkThreshold;
        }

        uint a = pixel >> 24;
        if (a < InkThreshold)
        {
            return false;
        }

        if (isPremul && a < 255)
        {
            r = Unpremultiply(r, a);
        }

        return r < InkThreshold;
    }

    private static bool IsInkByte(
        ReadOnlySpan<byte> row, int offset, SKColorType type, int redOffset, bool isOpaque, bool isPremul)
    {
        if (type == SKColorType.Gray8)
        {
            return row[offset] < InkThreshold;
        }

        byte r = row[offset + redOffset];
        if (isOpaque)
        {
            return r < InkThreshold;
        }

        uint a = row[offset + 3];
        if (a < InkThreshold)
        {
            return false;
        }

        if (isPremul && a < 255)
        {
            r = Unpremultiply(r, a);
        }

        return r < InkThreshold;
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

    private static bool Is32BitRgb(SKColorType colorType) =>
        colorType is SKColorType.Bgra8888 or SKColorType.Rgba8888;

    private static bool IsSupportedColorType(SKColorType colorType) =>
        colorType is SKColorType.Bgra8888 or SKColorType.Rgba8888 or SKColorType.Gray8;

    private static int BytesPerPixel(SKColorType colorType) =>
        colorType == SKColorType.Gray8 ? 1 : 4;

    private static int RedOffset(SKColorType colorType) =>
        colorType == SKColorType.Bgra8888 ? 2 : 0;

    private static SKBitmap EnsureSupportedFormat(SKBitmap source, out SKBitmap? converted)
    {
        if (IsSupportedColorType(source.ColorType))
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

    private static double Difference(int left, int right) =>
        Math.Max(left, right) is var most and > 0 ? Math.Abs(left - right) / (double)most : 0;

    private static SKBitmap? Decode(byte[]? png) =>
        png is null || png.Length == 0 ? null : SKBitmap.Decode(png);
}
