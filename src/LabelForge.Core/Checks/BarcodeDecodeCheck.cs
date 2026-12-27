using System.Text;
using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;
using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace LabelForge.Core.Checks;

/// <summary>Result of decoding one barcode or 2D element from a rendered label bitmap.</summary>
public sealed record BarcodeDecodeItem(
    Guid ElementId,
    string ElementName,
    string Symbology,
    string ExpectedPayload,
    string? DecodedPayload,
    string? DecodedFormat,
    bool Succeeded,
    bool PayloadMatches,
    string Message);

/// <summary>Summary of an offline bitmap decode check across every barcode/2D element on a label.</summary>
public sealed record BarcodeDecodeReport(
    IReadOnlyList<BarcodeDecodeItem> Items,
    IReadOnlyList<LabelFinding> Findings,
    string Summary)
{
    public bool AllPassed => Findings.Count == 0;
}

/// <summary>
/// Zero-copy 8-bit grayscale luminance source backed directly by a managed byte array.
/// Supports zero-copy cropping and counter-clockwise rotation for ZXing decoders.
/// </summary>
internal sealed class Gray8LuminanceSource : LuminanceSource
{
    private readonly byte[] _data;
    private readonly int _dataWidth;
    private readonly int _left;
    private readonly int _top;

    public Gray8LuminanceSource(byte[] luminances, int width, int height)
        : this(luminances, width, 0, 0, width, height)
    {
    }

    private Gray8LuminanceSource(byte[] luminances, int dataWidth, int left, int top, int width, int height)
        : base(width, height)
    {
        ArgumentNullException.ThrowIfNull(luminances);
        int dataHeight = dataWidth > 0 ? luminances.Length / dataWidth : 0;
        if (left < 0 || top < 0 || width < 0 || height < 0 ||
            left + width > dataWidth || top + height > dataHeight)
        {
            throw new ArgumentException("Crop rectangle exceeds luminance buffer bounds.");
        }

        _data = luminances;
        _dataWidth = dataWidth;
        _left = left;
        _top = top;
    }

    public override byte[] Matrix
    {
        get
        {
            int w = Width;
            int h = Height;
            int area = w * h;
            if (_left == 0 && _top == 0 && w == _dataWidth && area == _data.Length)
            {
                return _data;
            }

            byte[] matrix = new byte[area];
            int srcOffset = _top * _dataWidth + _left;
            if (w == _dataWidth)
            {
                Buffer.BlockCopy(_data, srcOffset, matrix, 0, area);
                return matrix;
            }

            for (int y = 0; y < h; y++)
            {
                Buffer.BlockCopy(_data, srcOffset + y * _dataWidth, matrix, y * w, w);
            }

            return matrix;
        }
    }

    public override byte[] getRow(int y, byte[] row)
    {
        if (y < 0 || y >= Height)
        {
            throw new ArgumentOutOfRangeException(nameof(y));
        }

        int w = Width;
        if (row is null || row.Length < w)
        {
            row = new byte[w];
        }

        Buffer.BlockCopy(_data, (_top + y) * _dataWidth + _left, row, 0, w);
        return row;
    }

    public override bool CropSupported => true;

    public override LuminanceSource crop(int left, int top, int width, int height) =>
        new Gray8LuminanceSource(_data, _dataWidth, _left + left, _top + top, width, height);

    public override bool RotateSupported => true;

    public override LuminanceSource rotateCounterClockwise()
    {
        int w = Width;
        int h = Height;
        byte[] rotated = new byte[w * h];
        for (int y = 0; y < h; y++)
        {
            int srcRow = (_top + y) * _dataWidth + _left;
            for (int x = 0; x < w; x++)
            {
                rotated[(w - 1 - x) * h + y] = _data[srcRow + x];
            }
        }

        return new Gray8LuminanceSource(rotated, h, w);
    }
}

/// <summary>
/// Offline bitmap barcode decoder powered by ZXing.Net and SkiaSharp.
///
/// Renders the label offline, crops each barcode or 2D symbol from the rendered bitmap
/// without adding artificial margins (so clipping and crowding stay visible to the decoder),
/// and verifies that the symbol decodes cleanly back to the expected payload.
///
/// Digital decode confirms bitmap readability and payload structure; it does not measure
/// thermal print contrast, media reflectance, or ISO/ANSI print grade.
/// </summary>
public static class BarcodeDecodeCheck
{
    /// <summary>Disclaimer explaining the scope of digital bitmap verification.</summary>
    public const string ScopeNote =
        "Digital decode confirms bitmap readability and payload structure, not thermal print contrast or ANSI grade.";

    private readonly record struct PixelSource(
        byte[]? RawBytes,
        SKBitmap? Bitmap,
        int Width,
        int Height,
        int Stride,
        SKColorType ColorType,
        SKAlphaType AlphaType)
    {
        public ReadOnlySpan<byte> Span => RawBytes is not null ? RawBytes : Bitmap!.GetPixelSpan();
    }

    private readonly record struct DecodeWorkItem(
        Element Element,
        string Name,
        string Symbology,
        string RawData,
        string Expected,
        SKRectI Crop,
        IList<BarcodeFormat> Formats,
        bool IsGs1Code128);

    public static BarcodeDecodeReport Run(
        LabelDocument document,
        IZplRenderer? renderer = null,
        IReadOnlyDictionary<string, string>? sampleValues = null)
    {
        ArgumentNullException.ThrowIfNull(document);

        Element[] targets = document.Elements
            .Where(e => e.IsVisible && !e.DoNotPrint && IsBarcodeElement(e))
            .ToArray();

        if (targets.Length == 0)
        {
            return new BarcodeDecodeReport([], [], "No barcodes on this label.");
        }

        string zpl = new ZplGenerator().GenerateExportImage(document);
        DateTime now = DateTime.Now;
        var substitutor = new TemplateSubstitutor(document.Markers);
        zpl = substitutor.Substitute(zpl, inner => ResolveMarker(document, inner, sampleValues, now));

        IZplRenderer engine = renderer ?? new BinaryKitsRenderer();
        RenderResult render = engine.Render(
            zpl, document.WidthMm, document.HeightMm, document.Dpmm, output: RenderOutput.Pixels);

        SKBitmap? fallbackBitmap = null;
        SKBitmap? convertedBitmap = null;
        try
        {
            PixelSource? source = TryBuildPixelSource(render, out fallbackBitmap, out convertedBitmap);
            if (source is not { } pixelSource)
            {
                var failedItems = new List<BarcodeDecodeItem>(targets.Length);
                var failedFindings = new List<LabelFinding>(targets.Length);
                foreach (Element target in targets)
                {
                    string name = LabelChecks.ElementDisplayName(target);
                    string sym = SymbologyName(target);
                    string msg = $"Barcode '{name}' ({sym}) could not be decoded because the label did not render.";
                    failedItems.Add(new BarcodeDecodeItem(target.Id, name, sym, string.Empty, null, null, false, false, msg));
                    failedFindings.Add(new LabelFinding(FindingCodes.BarcodeDecodeFailed, FindingSeverity.Warning, [target.Id], msg));
                }

                return new BarcodeDecodeReport(failedItems, failedFindings, $"0 / {targets.Length} barcodes decoded.");
            }

            // ElementBoundsCalculator holds mutable state, so compute every work item on this thread first.
            var boundsCalc = new ElementBoundsCalculator();
            var work = new DecodeWorkItem[targets.Length];
            for (int i = 0; i < targets.Length; i++)
            {
                Element target = targets[i];
                string name = LabelChecks.ElementDisplayName(target);
                string sym = SymbologyName(target);
                string rawData = ResolveData(target, document, substitutor, sampleValues, now);
                string expected = ExpectedDecodedPayload(target, rawData, document.Markers);
                DotRect bounds = boundsCalc.GetBounds(target);
                int pad = CropPaddingDots(target);
                SKRectI crop = ComputeCropRect(bounds, pad, pixelSource.Width, pixelSource.Height);
                work[i] = new DecodeWorkItem(
                    target, name, sym, rawData, expected, crop,
                    ExpectedFormats(target), IsGs1Code128(target, rawData));
            }

            var results = new BarcodeDecodeItem[targets.Length];
            if (targets.Length > 2)
            {
                Parallel.For(0, targets.Length, i => results[i] = VerifyWorkItem(work[i], pixelSource));
            }
            else
            {
                for (int i = 0; i < targets.Length; i++)
                {
                    results[i] = VerifyWorkItem(work[i], pixelSource);
                }
            }

            var items = new List<BarcodeDecodeItem>(targets.Length);
            var findings = new List<LabelFinding>();
            int passed = 0;

            for (int i = 0; i < results.Length; i++)
            {
                BarcodeDecodeItem item = results[i];
                items.Add(item);
                if (item.Succeeded && item.PayloadMatches)
                {
                    passed++;
                }
                else if (!item.Succeeded)
                {
                    findings.Add(new LabelFinding(
                        FindingCodes.BarcodeDecodeFailed,
                        FindingSeverity.Warning,
                        [item.ElementId],
                        item.Message));
                }
                else
                {
                    findings.Add(new LabelFinding(
                        FindingCodes.BarcodeDecodeMismatch,
                        FindingSeverity.Warning,
                        [item.ElementId],
                        item.Message));
                }
            }

            string summary = passed == targets.Length
                ? $"{passed} / {targets.Length} barcode(s) decoded cleanly."
                : $"{passed} / {targets.Length} barcode(s) decoded; {targets.Length - passed} need attention.";

            return new BarcodeDecodeReport(items, findings, summary);
        }
        finally
        {
            convertedBitmap?.Dispose();
            fallbackBitmap?.Dispose();
        }
    }

    /// <summary>Replaces ASCII Group Separator (0x1D) with &lt;GS&gt; so GS1 payloads stay
    /// readable in UI and diagnostics.</summary>
    public static string FormatDecodedPayload(string payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return payload.Replace("\u001D", "<GS>", StringComparison.Ordinal);
    }

    private static PixelSource? TryBuildPixelSource(
        RenderResult render, out SKBitmap? fallbackBitmap, out SKBitmap? convertedBitmap)
    {
        fallbackBitmap = null;
        convertedBitmap = null;

        if (render.Pixels is { Length: > 0 } pixels &&
            render.PixelWidth > 0 &&
            render.PixelHeight > 0 &&
            render.Stride >= render.PixelWidth * 4 &&
            (long)render.Stride * render.PixelHeight <= pixels.Length)
        {
            return new PixelSource(
                pixels, null, render.PixelWidth, render.PixelHeight, render.Stride,
                SKColorType.Bgra8888, SKAlphaType.Premul);
        }

        if (render.Png.Length > 0)
        {
            fallbackBitmap = DecodeBitmap(render.Png);
            if (fallbackBitmap is not null)
            {
                SKBitmap readable = fallbackBitmap;
                if (readable.ColorType is not (SKColorType.Bgra8888 or SKColorType.Rgba8888 or SKColorType.Gray8))
                {
                    var info = new SKImageInfo(
                        readable.Width, readable.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                    convertedBitmap = new SKBitmap(info);
                    using SKPixmap? srcPx = readable.PeekPixels();
                    using SKPixmap? dstPx = convertedBitmap.PeekPixels();
                    if (srcPx is null || dstPx is null || !srcPx.ReadPixels(dstPx))
                    {
                        using var canvas = new SKCanvas(convertedBitmap);
                        canvas.Clear(SKColors.White);
                        canvas.DrawBitmap(readable, 0, 0);
                        canvas.Flush();
                    }

                    readable = convertedBitmap;
                }

                readable.SetImmutable();
                return new PixelSource(
                    null, readable, readable.Width, readable.Height, readable.RowBytes,
                    readable.ColorType, readable.AlphaType);
            }
        }

        return null;
    }

    private static BarcodeDecodeItem VerifyWorkItem(DecodeWorkItem work, PixelSource source)
    {
        if (work.Crop.Width <= 0 || work.Crop.Height <= 0)
        {
            string msg = $"'{work.Name}' ({work.Symbology}) is outside the rendered label bitmap and could not be decoded.";
            return new BarcodeDecodeItem(work.Element.Id, work.Name, work.Symbology, work.Expected, null, null, false, false, msg);
        }

        // Crop directly from the rendered label without adding fake white margins so
        // label-edge clipping and crowding remain visible to the decoder.
        (byte[] uprightLuma, int uprightW, int uprightH) = ExtractCropLuminance(
            source, work.Crop, work.Element.Orientation);

        Result? decoded = DecodeRegion(uprightLuma, uprightW, uprightH, work.Formats, work.IsGs1Code128);
        if (decoded is null && work.Element.Orientation != Orientation.Normal)
        {
            // Fallback on unrotated crop in case the 2D decoder prefers the native bitmap.
            (byte[] rawLuma, int rawW, int rawH) = ExtractCropLuminance(source, work.Crop, Orientation.Normal);
            decoded = DecodeRegion(rawLuma, rawW, rawH, work.Formats, work.IsGs1Code128);
        }

        if (decoded is null)
        {
            string msg = $"'{work.Name}' ({work.Symbology}) failed offline bitmap decode (check clipping, overlap, quiet zone, or module size).";
            return new BarcodeDecodeItem(work.Element.Id, work.Name, work.Symbology, work.Expected, null, null, false, false, msg);
        }

        string actual = decoded.Text ?? string.Empty;
        bool matches = PayloadsMatch(work.Element, work.RawData, work.Expected, actual);
        string prettyActual = FormatDecodedPayload(actual);
        string prettyExpected = FormatDecodedPayload(work.Expected);

        if (!matches)
        {
            string msg = $"'{work.Name}' ({work.Symbology}) decoded as \"{prettyActual}\" instead of expected \"{prettyExpected}\".";
            return new BarcodeDecodeItem(
                work.Element.Id, work.Name, work.Symbology, work.Expected, actual,
                decoded.BarcodeFormat.ToString(), true, false, msg);
        }

        return new BarcodeDecodeItem(
            work.Element.Id,
            work.Name,
            work.Symbology,
            work.Expected,
            actual,
            decoded.BarcodeFormat.ToString(),
            true,
            true,
            $"'{work.Name}' ({work.Symbology}): {prettyActual}");
    }

    private static (byte[] Luminances, int Width, int Height) ExtractCropLuminance(
        PixelSource source, SKRectI crop, Orientation orientation)
    {
        int cw = crop.Width;
        int ch = crop.Height;
        bool swap = orientation is Orientation.Rotated90 or Orientation.Rotated270;
        int dw = swap ? ch : cw;
        int dh = swap ? cw : ch;

        byte[] dst = new byte[dw * dh];
        ReadOnlySpan<byte> src = source.Span;
        int stride = source.Stride;
        int left = crop.Left;
        int top = crop.Top;
        SKColorType colorType = source.ColorType;
        bool isOpaque = source.AlphaType == SKAlphaType.Opaque || colorType == SKColorType.Gray8;
        bool isUnpremul = source.AlphaType == SKAlphaType.Unpremul;

        if (colorType == SKColorType.Gray8)
        {
            if (orientation == Orientation.Normal)
            {
                for (int sy = 0; sy < ch; sy++)
                {
                    ReadOnlySpan<byte> row = src.Slice((top + sy) * stride + left, cw);
                    row.CopyTo(dst.AsSpan(sy * dw, cw));
                }
            }
            else
            {
                for (int sy = 0; sy < ch; sy++)
                {
                    ReadOnlySpan<byte> row = src.Slice((top + sy) * stride + left, cw);
                    for (int sx = 0; sx < cw; sx++)
                    {
                        dst[OrientedIndex(sx, sy, cw, ch, dw, orientation)] = row[sx];
                    }
                }
            }

            return (dst, dw, dh);
        }

        bool isBgra = colorType == SKColorType.Bgra8888;
        int byteLeft = left * 4;
        int byteWidth = cw * 4;

        for (int sy = 0; sy < ch; sy++)
        {
            ReadOnlySpan<byte> row = src.Slice((top + sy) * stride + byteLeft, byteWidth);
            int rowBase = sy * dw;
            for (int sx = 0; sx < cw; sx++)
            {
                int p = sx * 4;
                byte b = isBgra ? row[p] : row[p + 2];
                byte g = row[p + 1];
                byte r = isBgra ? row[p + 2] : row[p];

                if (!isOpaque)
                {
                    byte a = row[p + 3];
                    if (a < 255)
                    {
                        int invA = 255 - a;
                        if (isUnpremul)
                        {
                            r = (byte)((r * a + 255 * invA) / 255);
                            g = (byte)((g * a + 255 * invA) / 255);
                            b = (byte)((b * a + 255 * invA) / 255);
                        }
                        else
                        {
                            r = (byte)Math.Min(255, r + invA);
                            g = (byte)Math.Min(255, g + invA);
                            b = (byte)Math.Min(255, b + invA);
                        }
                    }
                }

                byte lum = (byte)((r * 19562 + g * 38550 + b * 7424) >> 16);
                int dstIdx = orientation == Orientation.Normal
                    ? rowBase + sx
                    : OrientedIndex(sx, sy, cw, ch, dw, orientation);
                dst[dstIdx] = lum;
            }
        }

        return (dst, dw, dh);
    }

    private static int OrientedIndex(int sx, int sy, int cw, int ch, int dw, Orientation orientation) =>
        orientation switch
        {
            // Rotate counter-clockwise by the element's clockwise ZPL rotation so 1D/PDF417 decoders read horizontally.
            Orientation.Rotated90 => (cw - 1 - sx) * dw + sy,
            Orientation.Rotated180 => (ch - 1 - sy) * dw + (cw - 1 - sx),
            Orientation.Rotated270 => sx * dw + (ch - 1 - sy),
            _ => sy * dw + sx,
        };

    private static bool PayloadsMatch(Element element, string rawData, string expected, string actual)
    {
        if (string.Equals(expected, actual, StringComparison.Ordinal))
        {
            return true;
        }

        // GS1-128: ZXing with ASSUME_GS1 emits the AIM symbology identifier "]C1" (or a
        // leading ASCII GS) before the element string.
        if (element is BarcodeElement { Symbology: BarcodeSymbology.Code128 } && Gs1Payload.IsGs1(rawData))
        {
            string trimmedActual = actual;
            if (trimmedActual.StartsWith("]C1", StringComparison.Ordinal))
            {
                trimmedActual = trimmedActual[3..];
            }

            trimmedActual = trimmedActual.TrimStart(Gs1Payload.GroupSeparator);
            string trimmedExpected = expected.TrimStart(Gs1Payload.GroupSeparator);
            return string.Equals(trimmedExpected, trimmedActual, StringComparison.Ordinal);
        }

        // GS1 DataMatrix: real Zebra firmware and LabelForge.ZplEngine encode leading FNC1
        // (AIM "]d2") and mid-payload _1 separators as ASCII GS (0x1D).
        if (element is DataMatrixElement { IsGs1: true })
        {
            string trimmedActual = actual;
            if (trimmedActual.StartsWith("]d2", StringComparison.Ordinal))
            {
                trimmedActual = trimmedActual[3..];
            }

            trimmedActual = trimmedActual.TrimStart(Gs1Payload.GroupSeparator);
            return string.Equals(expected, trimmedActual, StringComparison.Ordinal);
        }

        return false;
    }

    private static string ExpectedDecodedPayload(Element element, string rawData, MarkerSyntax markers) => element switch
    {
        BarcodeElement b when b.Symbology == BarcodeSymbology.Code128 && Gs1Payload.IsGs1(rawData) =>
            StripCode128Gs1Escapes(rawData),
        BarcodeElement b when b.Symbology == BarcodeSymbology.Ean13 &&
                              rawData.Length == 12 && rawData.All(char.IsAsciiDigit) =>
            rawData + BarcodeCheckDigit.ModuloTen(rawData),
        BarcodeElement b when b.Symbology == BarcodeSymbology.UpcA &&
                              rawData.Length == 11 && rawData.All(char.IsAsciiDigit) =>
            rawData + BarcodeCheckDigit.ModuloTen(rawData),
        BarcodeElement b when b.Symbology == BarcodeSymbology.Interleaved2of5 &&
                              rawData.Length > 0 && rawData.All(char.IsAsciiDigit) =>
            Interleaved2of5.Encoded(rawData, b.AddCheckDigit),
        DataMatrixElement { IsGs1: true } =>
            StripDataMatrixGs1Escapes(Gs1Payload.NormalizeDataMatrix(rawData, Gs1Payload.DataMatrixEscape, markers)),
        _ => rawData,
    };

    private static string StripCode128Gs1Escapes(string data)
    {
        var sb = new StringBuilder(data.Length);
        for (int i = 0; i < data.Length; i++)
        {
            if (data[i] == '>' && i + 1 < data.Length)
            {
                switch (data[i + 1])
                {
                    case '8':
                        if (sb.Length > 0)
                        {
                            sb.Append(Gs1Payload.GroupSeparator);
                        }

                        i++;
                        continue;
                    case ';':
                    case ':':
                    case '9':
                        i++;
                        continue;
                    case '0':
                        sb.Append('>');
                        i++;
                        continue;
                }
            }

            sb.Append(data[i]);
        }

        return sb.ToString();
    }

    private static string StripDataMatrixGs1Escapes(string data)
    {
        var sb = new StringBuilder(data.Length);
        for (int i = 0; i < data.Length; i++)
        {
            if (data[i] == Gs1Payload.DataMatrixEscape && i + 1 < data.Length)
            {
                char next = data[i + 1];
                if (next == '1')
                {
                    if (sb.Length > 0)
                    {
                        sb.Append(Gs1Payload.GroupSeparator);
                    }

                    i++;
                    continue;
                }

                if (next == Gs1Payload.DataMatrixEscape)
                {
                    sb.Append(Gs1Payload.DataMatrixEscape);
                    i++;
                    continue;
                }
            }

            sb.Append(data[i]);
        }

        return sb.ToString();
    }

    private static Result? DecodeRegion(
        byte[] luminances, int width, int height, IList<BarcodeFormat> formats, bool isGs1Code128)
    {
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        var source = new Gray8LuminanceSource(luminances, width, height);
        var hybridBitmap = new BinaryBitmap(new HybridBinarizer(source));
        var reader = new MultiFormatReader();

        var fastHints = new Dictionary<DecodeHintType, object>
        {
            [DecodeHintType.POSSIBLE_FORMATS] = formats,
            [DecodeHintType.CHARACTER_SET] = "UTF-8",
        };
        if (isGs1Code128)
        {
            fastHints[DecodeHintType.ASSUME_GS1] = true;
        }

        try
        {
            Result? res = reader.decode(hybridBitmap, fastHints);
            if (res is not null)
            {
                return res;
            }
        }
        catch (ReaderException)
        {
            // Fall through to TRY_HARDER on the same cached HybridBinarizer matrix.
        }

        var harderHints = new Dictionary<DecodeHintType, object>(fastHints)
        {
            [DecodeHintType.TRY_HARDER] = true,
        };

        try
        {
            reader.reset();
            Result? res = reader.decode(hybridBitmap, harderHints);
            if (res is not null)
            {
                return res;
            }
        }
        catch (ReaderException)
        {
            // Fall through to global histogram binarizer.
        }

        try
        {
            reader.reset();
            return reader.decode(new BinaryBitmap(new GlobalHistogramBinarizer(source)), harderHints);
        }
        catch (ReaderException)
        {
            return null;
        }
    }

    private static IList<BarcodeFormat> ExpectedFormats(Element element) => element switch
    {
        BarcodeElement { Symbology: BarcodeSymbology.Code128 } => [BarcodeFormat.CODE_128],
        BarcodeElement { Symbology: BarcodeSymbology.Code39 } => [BarcodeFormat.CODE_39],
        BarcodeElement { Symbology: BarcodeSymbology.Ean13 } => [BarcodeFormat.EAN_13],
        BarcodeElement { Symbology: BarcodeSymbology.UpcA } => [BarcodeFormat.UPC_A],
        BarcodeElement { Symbology: BarcodeSymbology.Interleaved2of5 } => [BarcodeFormat.ITF],
        QrCodeElement => [BarcodeFormat.QR_CODE],
        DataMatrixElement => [BarcodeFormat.DATA_MATRIX],
        Pdf417Element => [BarcodeFormat.PDF_417],
        _ => [BarcodeFormat.CODE_128],
    };

    private static bool IsGs1Code128(Element element, string rawData) =>
        element is BarcodeElement { Symbology: BarcodeSymbology.Code128 } && Gs1Payload.IsGs1(rawData);

    private static int CropPaddingDots(Element element) => element switch
    {
        BarcodeElement b => Math.Max(b.ModuleWidthDots * 12, 24),
        QrCodeElement q => Math.Max(q.Magnification * 6, 20),
        DataMatrixElement dm => Math.Max(dm.ModuleSizeDots * 6, 20),
        Pdf417Element p => Math.Max(p.ModuleWidthDots * 10, 24),
        _ => 20,
    };

    private static SKRectI ComputeCropRect(DotRect bounds, int pad, int bitmapWidth, int bitmapHeight)
    {
        int left = Math.Clamp(bounds.X - pad, 0, bitmapWidth);
        int top = Math.Clamp(bounds.Y - pad, 0, bitmapHeight);
        int right = Math.Clamp(bounds.X + bounds.Width + pad, 0, bitmapWidth);
        int bottom = Math.Clamp(bounds.Y + bounds.Height + pad, 0, bitmapHeight);
        return new SKRectI(left, top, right, bottom);
    }

    private static SKBitmap? DecodeBitmap(byte[] png)
    {
        using var stream = new MemoryStream(png, writable: false);
        using SKCodec? codec = SKCodec.Create(stream);
        return codec is null ? null : SKBitmap.Decode(codec);
    }

    private static bool IsBarcodeElement(Element element) =>
        element is BarcodeElement or QrCodeElement or DataMatrixElement or Pdf417Element;

    private static string SymbologyName(Element element) => element switch
    {
        BarcodeElement { Symbology: BarcodeSymbology.Code128 } b when Gs1Payload.IsGs1(b.Data) => "GS1-128",
        BarcodeElement { Symbology: BarcodeSymbology.Code128 } => "Code 128",
        BarcodeElement { Symbology: BarcodeSymbology.Code39 } => "Code 39",
        BarcodeElement { Symbology: BarcodeSymbology.Ean13 } => "EAN-13",
        BarcodeElement { Symbology: BarcodeSymbology.UpcA } => "UPC-A",
        BarcodeElement { Symbology: BarcodeSymbology.Interleaved2of5 } => "Interleaved 2 of 5",
        QrCodeElement q when Gs1DigitalLink.IsDigitalLink(q.Data) => "GS1 Digital Link QR",
        QrCodeElement => "QR Code",
        DataMatrixElement { IsGs1: true } => "GS1 DataMatrix",
        DataMatrixElement => "Data Matrix",
        Pdf417Element => "PDF417",
        _ => "Barcode",
    };

    private static string ResolveData(
        Element element,
        LabelDocument document,
        TemplateSubstitutor substitutor,
        IReadOnlyDictionary<string, string>? sampleValues,
        DateTime now)
    {
        string raw = element switch
        {
            BarcodeElement b => b.Data,
            QrCodeElement q => q.Data,
            DataMatrixElement dm => dm.Data,
            Pdf417Element p => p.Data,
            _ => string.Empty,
        };

        return substitutor.Substitute(raw, inner => ResolveMarker(document, inner, sampleValues, now));
    }

    private static string? ResolveMarker(
        LabelDocument document,
        string inner,
        IReadOnlyDictionary<string, string>? sampleValues,
        DateTime now)
    {
        if (sampleValues is not null)
        {
            string name = document.Markers.NameOf(inner);
            if (sampleValues.TryGetValue(name, out string? supplied) && supplied is not null)
            {
                return supplied;
            }
        }

        return VariableValues.ForPreview(document, inner, now);
    }
}
