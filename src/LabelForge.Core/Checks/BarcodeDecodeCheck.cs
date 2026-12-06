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
        RenderResult render = engine.Render(zpl, document.WidthMm, document.HeightMm, document.Dpmm);

        var items = new List<BarcodeDecodeItem>(targets.Length);
        var findings = new List<LabelFinding>();

        using SKBitmap? fullBitmap = render.Png.Length > 0 ? DecodeBitmap(render.Png) : null;
        if (fullBitmap is null)
        {
            foreach (Element target in targets)
            {
                string name = LabelChecks.ElementDisplayName(target);
                string sym = SymbologyName(target);
                string msg = $"Barcode '{name}' ({sym}) could not be decoded because the label did not render.";
                items.Add(new BarcodeDecodeItem(target.Id, name, sym, string.Empty, null, null, false, false, msg));
                findings.Add(new LabelFinding(FindingCodes.BarcodeDecodeFailed, FindingSeverity.Warning, [target.Id], msg));
            }

            return new BarcodeDecodeReport(items, findings, $"0 / {targets.Length} barcodes decoded.");
        }

        var boundsCalc = new ElementBoundsCalculator();
        int passed = 0;

        foreach (Element target in targets)
        {
            BarcodeDecodeItem item = VerifyElement(target, document, fullBitmap, boundsCalc, substitutor, sampleValues, now);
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
                    [target.Id],
                    item.Message));
            }
            else
            {
                findings.Add(new LabelFinding(
                    FindingCodes.BarcodeDecodeMismatch,
                    FindingSeverity.Warning,
                    [target.Id],
                    item.Message));
            }
        }

        string summary = passed == targets.Length
            ? $"{passed} / {targets.Length} barcode(s) decoded cleanly."
            : $"{passed} / {targets.Length} barcode(s) decoded; {targets.Length - passed} need attention.";

        return new BarcodeDecodeReport(items, findings, summary);
    }

    /// <summary>Replaces ASCII Group Separator (0x1D) with &lt;GS&gt; so GS1 payloads stay
    /// readable in UI and diagnostics.</summary>
    public static string FormatDecodedPayload(string payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return payload.Replace("\u001D", "<GS>", StringComparison.Ordinal);
    }

    private static BarcodeDecodeItem VerifyElement(
        Element element,
        LabelDocument document,
        SKBitmap fullBitmap,
        ElementBoundsCalculator boundsCalc,
        TemplateSubstitutor substitutor,
        IReadOnlyDictionary<string, string>? sampleValues,
        DateTime now)
    {
        string name = LabelChecks.ElementDisplayName(element);
        string sym = SymbologyName(element);
        string rawData = ResolveData(element, document, substitutor, sampleValues, now);
        string expected = ExpectedDecodedPayload(element, rawData, document.Markers);

        DotRect bounds = boundsCalc.GetBounds(element);
        int pad = CropPaddingDots(element);
        SKRectI crop = ComputeCropRect(bounds, pad, fullBitmap.Width, fullBitmap.Height);

        if (crop.Width <= 0 || crop.Height <= 0)
        {
            string msg = $"'{name}' ({sym}) is outside the rendered label bitmap and could not be decoded.";
            return new BarcodeDecodeItem(element.Id, name, sym, expected, null, null, false, false, msg);
        }

        // Crop directly from the rendered label without adding fake white margins so
        // label-edge clipping and crowding remain visible to the decoder.
        using SKBitmap cropped = CropBitmap(fullBitmap, crop);
        using SKBitmap upright = NormalizeOrientation(cropped, element.Orientation);

        Result? decoded = DecodeRegion(upright, ExpectedFormats(element), isGs1Code128: IsGs1Code128(element, rawData));
        if (decoded is null && element.Orientation != Orientation.Normal)
        {
            // Fallback on unrotated crop in case the 2D decoder prefers the native bitmap.
            decoded = DecodeRegion(cropped, ExpectedFormats(element), isGs1Code128: IsGs1Code128(element, rawData));
        }

        if (decoded is null)
        {
            string msg = $"'{name}' ({sym}) failed offline bitmap decode (check clipping, overlap, quiet zone, or module size).";
            return new BarcodeDecodeItem(element.Id, name, sym, expected, null, null, false, false, msg);
        }

        string actual = decoded.Text ?? string.Empty;
        bool matches = PayloadsMatch(element, rawData, expected, actual);
        string prettyActual = FormatDecodedPayload(actual);
        string prettyExpected = FormatDecodedPayload(expected);

        if (!matches)
        {
            string msg = $"'{name}' ({sym}) decoded as \"{prettyActual}\" instead of expected \"{prettyExpected}\".";
            return new BarcodeDecodeItem(
                element.Id, name, sym, expected, actual, decoded.BarcodeFormat.ToString(), true, false, msg);
        }

        return new BarcodeDecodeItem(
            element.Id,
            name,
            sym,
            expected,
            actual,
            decoded.BarcodeFormat.ToString(),
            true,
            true,
            $"'{name}' ({sym}): {prettyActual}");
    }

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

        // GS1 DataMatrix: real Zebra firmware turns every _1 into FNC1/GS (0x1D, AIM "]d2"),
        // whereas BinaryKits converts only the leading _1 into FNC1 and leaves mid-payload
        // _1 separators literal in the preview bitmap. Accept true firmware output as well
        // as BinaryKits' partial-FNC1 preview output.
        if (element is DataMatrixElement { IsGs1: true })
        {
            string trimmedActual = actual;
            if (trimmedActual.StartsWith("]d2", StringComparison.Ordinal))
            {
                trimmedActual = trimmedActual[3..];
            }

            trimmedActual = trimmedActual.TrimStart(Gs1Payload.GroupSeparator);
            if (string.Equals(expected, trimmedActual, StringComparison.Ordinal))
            {
                return true;
            }

            string zplEscaped = Gs1Payload.NormalizeDataMatrix(rawData);
            if (string.Equals(zplEscaped, actual, StringComparison.Ordinal))
            {
                return true;
            }

            string binaryKitsPartial = zplEscaped.StartsWith(Gs1Payload.DataMatrixFnc1, StringComparison.Ordinal)
                ? zplEscaped[Gs1Payload.DataMatrixFnc1.Length..]
                : zplEscaped;
            if (string.Equals(binaryKitsPartial, trimmedActual, StringComparison.Ordinal))
            {
                return true;
            }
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

    private static Result? DecodeRegion(SKBitmap bitmap, IList<BarcodeFormat> formats, bool isGs1Code128)
    {
        if (bitmap.Width <= 0 || bitmap.Height <= 0)
        {
            return null;
        }

        byte[] rgb = ExtractRgb(bitmap);
        var source = new RGBLuminanceSource(rgb, bitmap.Width, bitmap.Height);
        var reader = new MultiFormatReader();
        var hints = new Dictionary<DecodeHintType, object>
        {
            [DecodeHintType.TRY_HARDER] = true,
            [DecodeHintType.POSSIBLE_FORMATS] = formats,
            [DecodeHintType.CHARACTER_SET] = "UTF-8",
        };
        if (isGs1Code128)
        {
            hints[DecodeHintType.ASSUME_GS1] = true;
        }

        try
        {
            Result? res = reader.decode(new BinaryBitmap(new HybridBinarizer(source)), hints);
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
            return reader.decode(new BinaryBitmap(new GlobalHistogramBinarizer(source)), hints);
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

    private static SKBitmap CropBitmap(SKBitmap source, SKRectI rect)
    {
        var cropped = new SKBitmap(rect.Width, rect.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(cropped);
        canvas.DrawBitmap(source, rect, new SKRect(0, 0, rect.Width, rect.Height));
        canvas.Flush();
        return cropped;
    }

    private static SKBitmap NormalizeOrientation(SKBitmap source, Orientation orientation)
    {
        if (orientation == Orientation.Normal)
        {
            return source.Copy();
        }

        // Rotate back counter-clockwise by the element's clockwise ZPL rotation so 1D/PDF417 decoders read horizontally.
        int degrees = orientation switch
        {
            Orientation.Rotated90 => 270,
            Orientation.Rotated180 => 180,
            Orientation.Rotated270 => 90,
            _ => 0,
        };

        bool swap = degrees is 90 or 270;
        int w = swap ? source.Height : source.Width;
        int h = swap ? source.Width : source.Height;
        var rotated = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(rotated);
        canvas.Clear(SKColors.White);
        canvas.Translate(w / 2f, h / 2f);
        canvas.RotateDegrees(degrees);
        canvas.Translate(-source.Width / 2f, -source.Height / 2f);
        canvas.DrawBitmap(source, 0, 0);
        canvas.Flush();
        return rotated;
    }

    private static byte[] ExtractRgb(SKBitmap bitmap)
    {
        int w = bitmap.Width;
        int h = bitmap.Height;
        byte[] rgb = new byte[w * h * 3];
        int idx = 0;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                SKColor c = bitmap.GetPixel(x, y);
                rgb[idx++] = c.Red;
                rgb[idx++] = c.Green;
                rgb[idx++] = c.Blue;
            }
        }

        return rgb;
    }

    private static SKBitmap? DecodeBitmap(byte[] png)
    {
        using var data = SKData.CreateCopy(png);
        using SKCodec? codec = SKCodec.Create(data);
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
