using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using LabelForge.Core.Model;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;
using SkiaSharp;

namespace LabelForge.Core.Rendering;

public enum ZplDiffKind
{
    Same,
    Removed,
    Added,
}

public sealed record ZplDiffEntry(ZplDiffKind Kind, string Command);

public sealed record MarkerValueMatch(string Marker, string FilledValue);

public sealed record LabelVisualDiff(
    byte[] OverlayPng,
    int DifferingPixels,
    int InkPixelsA,
    int InkPixelsB,
    int SharedInkPixels,
    int Width,
    int Height);

public sealed record LabelDiffResult(
    LabelVisualDiff Visual,
    byte[] ImageAPng,
    byte[] ImageBPng,
    IReadOnlyList<ZplDiffEntry> CommandDiff,
    int ChangedCommandCount,
    IReadOnlyList<MarkerValueMatch> MarkerValues,
    string Summary)
{
    public bool PreviewComplete { get; init; }
    public JobDifference? FirstDifference { get; init; }
}

/// <summary>
/// Offline comparison between two ZPL labels (for example template vs virtual-printer
/// capture, or revision A vs revision B): 3-color visual overlay, whitespace-insensitive
/// ZPL command diff, and best-effort template-marker value extraction.
/// </summary>
public static class LabelDiff
{
    private const byte InkThreshold = 128;

    private const uint ColorBothBgra = 0xFF333333u;
    private const uint ColorOnlyABgra = 0xFF2563EBu;
    private const uint ColorOnlyBBgra = 0xFFDC2626u;
    private const uint ColorBlankBgra = 0xFFFFFFFFu;

    public static LabelDiffResult Compare(
        string zplA,
        string zplB,
        int dpmm = 8,
        double? widthMm = null,
        double? heightMm = null,
        IZplRenderer? renderer = null,
        MarkerSyntax? markers = null)
    {
        ArgumentNullException.ThrowIfNull(zplA);
        ArgumentNullException.ThrowIfNull(zplB);
        var substitutor = new TemplateSubstitutor(markers ?? MarkerSyntax.Default);
        return CompareCore(zplA, zplB, substitutor.Substitute(zplA), substitutor.Substitute(zplB),
            dpmm, widthMm, heightMm, renderer, markers, 0, zplA);
    }

    /// <summary>Compare exactly what is shown or received. Never substitute values a second time.</summary>
    public static LabelDiffResult CompareJobs(string source, string expected, string received, bool isTemplate,
        int dpmm = 8, double? widthMm = null, double? heightMm = null, IZplRenderer? renderer = null, int labelIndex = 0)
    {
        var diff = CompareCore(expected, received, expected, received, dpmm, widthMm, heightMm, renderer,
            null, labelIndex, isTemplate ? source : null);
        JobDifference? change = JobDifference.First(source, expected, received, isTemplate);
        return diff with
        {
            FirstDifference = change,
            // Positional extraction cannot pair markers after an inserted or omitted field.
            MarkerValues = change?.Kind == JobChange.Structure ? [] : diff.MarkerValues,
        };
    }

    private static LabelDiffResult CompareCore(
        string zplA, string zplB, string renderedA, string renderedB, int dpmm, double? widthMm,
        double? heightMm, IZplRenderer? renderer, MarkerSyntax? markers, int labelIndex, string? template)
    {
        ArgumentNullException.ThrowIfNull(zplA);
        ArgumentNullException.ThrowIfNull(zplB);
        if (dpmm <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dpmm));
        }

        IZplRenderer activeRenderer = renderer ?? new BinaryKitsRenderer();
        MarkerSyntax syntax = markers ?? MarkerSyntax.Default;
        (double wA, double hA) = ResolveSizeMm(renderedA, dpmm, widthMm, heightMm, labelIndex);
        (double wB, double hB) = ResolveSizeMm(renderedB, dpmm, widthMm, heightMm, labelIndex);
        double renderW = widthMm ?? Math.Max(wA, wB);
        double renderH = heightMm ?? Math.Max(hA, hB);

        RenderResult resA = activeRenderer.Render(renderedA, renderW, renderH, dpmm, labelIndex);
        RenderResult resB = activeRenderer.Render(renderedB, renderW, renderH, dpmm, labelIndex);

        LabelVisualDiff visual = BuildOverlay(resA.Png, resB.Png);
        IReadOnlyList<ZplDiffEntry> diff = DiffZplCommands(zplA, zplB);
        int changed = diff.Count(d => d.Kind != ZplDiffKind.Same);
        IReadOnlyList<MarkerValueMatch> markerValues = template is null ? [] : MatchTemplateValues(template, zplB, syntax);

        bool complete = Complete(resA, renderedA) && Complete(resB, renderedB);
        string summary = !complete ? "Preview incomplete. A match cannot be confirmed."
            : visual.DifferingPixels == 0 && changed == 0
            ? "Labels match: 0 differing pixels, 0 command changes."
            : FormattableString.Invariant(
                $"{visual.DifferingPixels} differing pixels, {changed} command change(s)")
              + (markerValues.Count > 0 ? FormattableString.Invariant($", {markerValues.Count} marker value(s) matched (best effort).") : ".");

        return new LabelDiffResult(visual, resA.Png, resB.Png, diff, changed, markerValues, summary)
        {
            PreviewComplete = complete,
        };

        bool Complete(RenderResult result, string zpl) => result.HasImage && labelIndex < result.LabelCount &&
            !ZplCommandReader.Read(zpl).Any(c => c.Code == "CI" && !ZplCodePage.IsModelled(c.Int(0, -1))) &&
            result.Errors.Count == 0 && ZplCommandDiagnostics.Classify(result.UnknownCommands)
                is { HasUnsupported: false, HasPreviewGaps: false };
    }

    /// <summary>Builds a 3-color difference overlay PNG: gray = ink in both, blue = only A,
    /// red = only B, white = blank in both.</summary>
    public static LabelVisualDiff BuildOverlay(byte[]? pngA, byte[]? pngB)
    {
        using SKBitmap? rawA = DecodeSafe(pngA);
        using SKBitmap? rawB = DecodeSafe(pngB);

        int width = Math.Max(rawA?.Width ?? 0, rawB?.Width ?? 0);
        int height = Math.Max(rawA?.Height ?? 0, rawB?.Height ?? 0);
        if (width <= 0 || height <= 0)
        {
            return new LabelVisualDiff([], 0, 0, 0, 0, 0, 0);
        }

        SKBitmap? convertedA = null;
        SKBitmap? convertedB = null;
        try
        {
            SKBitmap? bmpA = rawA is null ? null : EnsureSupportedFormat(rawA, out convertedA);
            SKBitmap? bmpB = rawB is null ? null : EnsureSupportedFormat(rawB, out convertedB);

            using var overlay = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            int inkA, inkB, shared, diff;

            if (BitConverter.IsLittleEndian &&
                bmpA is not null &&
                bmpB is not null &&
                bmpA.Width == width &&
                bmpB.Width == width &&
                bmpA.Height == height &&
                bmpB.Height == height &&
                Is32BitRgb(bmpA.ColorType) &&
                Is32BitRgb(bmpB.ColorType))
            {
                (inkA, inkB, shared, diff) = BuildOverlay32BitFast(bmpA, bmpB, overlay, width, height);
            }
            else
            {
                (inkA, inkB, shared, diff) = BuildOverlayGeneral(bmpA, bmpB, overlay, width, height);
            }

            overlay.SetImmutable();
            using SKImage image = SKImage.FromBitmap(overlay);
            using SKData encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            return new LabelVisualDiff(encoded.ToArray(), diff, inkA, inkB, shared, width, height);
        }
        finally
        {
            convertedA?.Dispose();
            convertedB?.Dispose();
        }
    }

    private static (int InkA, int InkB, int Shared, int Diff) BuildOverlay32BitFast(
        SKBitmap bmpA, SKBitmap bmpB, SKBitmap overlay, int width, int height)
    {
        ReadOnlySpan<byte> spanA = bmpA.GetPixelSpan();
        ReadOnlySpan<byte> spanB = bmpB.GetPixelSpan();
        Span<byte> dstSpan = overlay.GetPixelSpan();
        int rowBytesA = bmpA.RowBytes;
        int rowBytesB = bmpB.RowBytes;
        int dstRowBytes = overlay.RowBytes;
        int byteWidth = width * 4;

        bool isBgraA = bmpA.ColorType == SKColorType.Bgra8888;
        bool isBgraB = bmpB.ColorType == SKColorType.Bgra8888;
        bool isOpaqueA = bmpA.AlphaType == SKAlphaType.Opaque;
        bool isOpaqueB = bmpB.AlphaType == SKAlphaType.Opaque;
        bool isPremulA = bmpA.AlphaType == SKAlphaType.Premul;
        bool isPremulB = bmpB.AlphaType == SKAlphaType.Premul;

        int inkA = 0;
        int inkB = 0;
        int shared = 0;
        int diff = 0;

        int vecLen = Vector<uint>.Count;
        var allWhite = new Vector<uint>(ColorBlankBgra);

        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<uint> rowA = MemoryMarshal.Cast<byte, uint>(spanA.Slice(y * rowBytesA, byteWidth));
            ReadOnlySpan<uint> rowB = MemoryMarshal.Cast<byte, uint>(spanB.Slice(y * rowBytesB, byteWidth));
            Span<uint> dstRow = MemoryMarshal.Cast<byte, uint>(dstSpan.Slice(y * dstRowBytes, byteWidth));

            int x = 0;
            while (x <= width - vecLen)
            {
                var va = new Vector<uint>(rowA.Slice(x));
                var vb = new Vector<uint>(rowB.Slice(x));
                if (Vector.EqualsAll(va & vb, allWhite))
                {
                    allWhite.CopyTo(dstRow.Slice(x));
                    x += vecLen;
                    continue;
                }

                int end = x + vecLen;
                for (; x < end; x++)
                {
                    bool a = IsInk32(rowA[x], isBgraA, isOpaqueA, isPremulA);
                    bool b = IsInk32(rowB[x], isBgraB, isOpaqueB, isPremulB);
                    if (a) inkA++;
                    if (b) inkB++;

                    if (a && b)
                    {
                        shared++;
                        dstRow[x] = ColorBothBgra;
                    }
                    else if (a)
                    {
                        diff++;
                        dstRow[x] = ColorOnlyABgra;
                    }
                    else if (b)
                    {
                        diff++;
                        dstRow[x] = ColorOnlyBBgra;
                    }
                    else
                    {
                        dstRow[x] = ColorBlankBgra;
                    }
                }
            }

            for (; x < width; x++)
            {
                bool a = IsInk32(rowA[x], isBgraA, isOpaqueA, isPremulA);
                bool b = IsInk32(rowB[x], isBgraB, isOpaqueB, isPremulB);
                if (a) inkA++;
                if (b) inkB++;

                if (a && b)
                {
                    shared++;
                    dstRow[x] = ColorBothBgra;
                }
                else if (a)
                {
                    diff++;
                    dstRow[x] = ColorOnlyABgra;
                }
                else if (b)
                {
                    diff++;
                    dstRow[x] = ColorOnlyBBgra;
                }
                else
                {
                    dstRow[x] = ColorBlankBgra;
                }
            }
        }

        return (inkA, inkB, shared, diff);
    }

    private static (int InkA, int InkB, int Shared, int Diff) BuildOverlayGeneral(
        SKBitmap? bmpA, SKBitmap? bmpB, SKBitmap overlay, int width, int height)
    {
        int wA = bmpA?.Width ?? 0;
        int hA = bmpA?.Height ?? 0;
        int wB = bmpB?.Width ?? 0;
        int hB = bmpB?.Height ?? 0;

        ReadOnlySpan<byte> spanA = bmpA is null ? default : bmpA.GetPixelSpan();
        ReadOnlySpan<byte> spanB = bmpB is null ? default : bmpB.GetPixelSpan();
        Span<byte> dstSpan = overlay.GetPixelSpan();

        int rowBytesA = bmpA?.RowBytes ?? 0;
        int rowBytesB = bmpB?.RowBytes ?? 0;
        int dstRowBytes = overlay.RowBytes;

        SKColorType typeA = bmpA?.ColorType ?? SKColorType.Bgra8888;
        SKColorType typeB = bmpB?.ColorType ?? SKColorType.Bgra8888;
        bool isOpaqueA = bmpA is not null && (bmpA.AlphaType == SKAlphaType.Opaque || typeA == SKColorType.Gray8);
        bool isOpaqueB = bmpB is not null && (bmpB.AlphaType == SKAlphaType.Opaque || typeB == SKColorType.Gray8);
        bool isPremulA = bmpA is not null && bmpA.AlphaType == SKAlphaType.Premul;
        bool isPremulB = bmpB is not null && bmpB.AlphaType == SKAlphaType.Premul;
        int bppA = BytesPerPixel(typeA);
        int bppB = BytesPerPixel(typeB);

        int inkA = 0;
        int inkB = 0;
        int shared = 0;
        int diff = 0;

        for (int y = 0; y < height; y++)
        {
            bool inRowA = y < hA;
            bool inRowB = y < hB;
            ReadOnlySpan<byte> rowA = inRowA ? spanA.Slice(y * rowBytesA, wA * bppA) : default;
            ReadOnlySpan<byte> rowB = inRowB ? spanB.Slice(y * rowBytesB, wB * bppB) : default;
            Span<byte> dstRow = dstSpan.Slice(y * dstRowBytes, width * 4);

            for (int x = 0; x < width; x++)
            {
                bool a = inRowA && x < wA && IsInkByte(rowA, x * bppA, typeA, isOpaqueA, isPremulA);
                bool b = inRowB && x < wB && IsInkByte(rowB, x * bppB, typeB, isOpaqueB, isPremulB);
                if (a) inkA++;
                if (b) inkB++;

                int d = x * 4;
                if (a && b)
                {
                    shared++;
                    WriteBgra(dstRow, d, 0x33, 0x33, 0x33);
                }
                else if (a)
                {
                    diff++;
                    WriteBgra(dstRow, d, 0xEB, 0x63, 0x25);
                }
                else if (b)
                {
                    diff++;
                    WriteBgra(dstRow, d, 0x26, 0x26, 0xDC);
                }
                else
                {
                    WriteBgra(dstRow, d, 0xFF, 0xFF, 0xFF);
                }
            }
        }

        return (inkA, inkB, shared, diff);
    }

    private static void WriteBgra(Span<byte> row, int offset, byte b, byte g, byte r)
    {
        row[offset] = b;
        row[offset + 1] = g;
        row[offset + 2] = r;
        row[offset + 3] = 0xFF;
    }

    /// <summary>Computes a command-level diff that ignores whitespace and line breaks between
    /// ZPL commands so reformatting alone reports zero differences.</summary>
    public static IReadOnlyList<ZplDiffEntry> DiffZplCommands(string zplA, string zplB)
    {
        ArgumentNullException.ThrowIfNull(zplA);
        ArgumentNullException.ThrowIfNull(zplB);

        string[] a = NormalizeCommands(zplA);
        string[] b = NormalizeCommands(zplB);

        if (a.SequenceEqual(b, StringComparer.Ordinal))
        {
            return a.Select(c => new ZplDiffEntry(ZplDiffKind.Same, c)).ToArray();
        }

        int n = a.Length;
        int m = b.Length;

        // Guard memory on huge ~DG-heavy files: fall back to linear prefix/suffix diff above 600 commands.
        if ((long)n * m > 360_000)
        {
            return SimpleDiff(a, b);
        }

        int[,] dp = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
        {
            for (int j = m - 1; j >= 0; j--)
            {
                dp[i, j] = string.Equals(a[i], b[j], StringComparison.Ordinal)
                    ? dp[i + 1, j + 1] + 1
                    : Math.Max(dp[i + 1, j], dp[i, j + 1]);
            }
        }

        var result = new List<ZplDiffEntry>(n + m);
        int x = 0;
        int y = 0;
        while (x < n && y < m)
        {
            if (string.Equals(a[x], b[y], StringComparison.Ordinal))
            {
                result.Add(new ZplDiffEntry(ZplDiffKind.Same, a[x]));
                x++;
                y++;
            }
            else if (dp[x + 1, y] >= dp[x, y + 1])
            {
                result.Add(new ZplDiffEntry(ZplDiffKind.Removed, a[x]));
                x++;
            }
            else
            {
                result.Add(new ZplDiffEntry(ZplDiffKind.Added, b[y]));
                y++;
            }
        }

        while (x < n) result.Add(new ZplDiffEntry(ZplDiffKind.Removed, a[x++]));
        while (y < m) result.Add(new ZplDiffEntry(ZplDiffKind.Added, b[y++]));
        return result;
    }

    /// <summary>Best-effort extraction of marker values when one ZPL contains template
    /// markers and the other contains the filled print output.</summary>
    public static IReadOnlyList<MarkerValueMatch> MatchTemplateValues(
        string zplA, string zplB, MarkerSyntax? markers = null)
    {
        ArgumentNullException.ThrowIfNull(zplA);
        ArgumentNullException.ThrowIfNull(zplB);
        MarkerSyntax syntax = markers ?? MarkerSyntax.Default;

        bool aHasMarkers = HasVariableMarker(zplA, syntax);
        bool bHasMarkers = HasVariableMarker(zplB, syntax);
        if (aHasMarkers == bHasMarkers)
        {
            return [];
        }

        string template = aHasMarkers ? zplA : zplB;
        string filled = aHasMarkers ? zplB : zplA;

        string[] templateFields = ExtractFieldPayloads(template);
        string[] filledFields = ExtractFieldPayloads(filled);
        if (templateFields.Length == 0 || filledFields.Length == 0)
        {
            return [];
        }

        var matches = new List<MarkerValueMatch>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = Math.Min(templateFields.Length, filledFields.Length);

        for (int i = 0; i < count; i++)
        {
            TemplateSegment[] segments = TemplateScanner.Scan(templateFields[i], syntax).ToArray();
            if (!segments.Any(s => s.Kind == TemplateSegmentKind.Variable))
            {
                continue;
            }

            ExtractFromField(segments, filledFields[i], matches, seen);
        }

        return matches;
    }

    private static void ExtractFromField(
        TemplateSegment[] segments,
        string filledPayload,
        List<MarkerValueMatch> matches,
        HashSet<string> seen)
    {
        var pattern = new StringBuilder("^");
        var markerNames = new List<string>();
        foreach (TemplateSegment seg in segments)
        {
            if (seg.Kind == TemplateSegmentKind.Variable)
            {
                markerNames.Add(seg.Inner);
                pattern.Append("(.*?)");
            }
            else if (seg.Kind == TemplateSegmentKind.Literal)
            {
                pattern.Append(Regex.Escape(seg.Text));
            }
        }

        pattern.Append('$');
        try
        {
            Match m = Regex.Match(filledPayload, pattern.ToString(), RegexOptions.Singleline, TimeSpan.FromMilliseconds(100));
            if (!m.Success)
            {
                return;
            }

            for (int idx = 0; idx < markerNames.Count; idx++)
            {
                string name = markerNames[idx];
                string val = m.Groups[idx + 1].Value;
                if (seen.Add($"{name}={val}"))
                {
                    matches.Add(new MarkerValueMatch(name, val));
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }
    }

    private static bool HasVariableMarker(string zpl, MarkerSyntax syntax) =>
        TemplateScanner.Scan(zpl, syntax).Any(s => s.Kind == TemplateSegmentKind.Variable);

    private static string[] ExtractFieldPayloads(string zpl) =>
        ZplCommandReader.Read(zpl)
            .Where(c => c.Prefix == '^' && c.Code is "FD" or "SN")
            .Select(c => c.Parameters.TrimEnd('\r', '\n'))
            .ToArray();

    private static string[] NormalizeCommands(string zpl)
    {
        var list = new List<string>();
        foreach (ZplCommand cmd in ZplCommandReader.Read(zpl))
        {
            string parameters = cmd.Code is "FD" or "FV" or "SN"
                ? cmd.Parameters.TrimEnd('\r', '\n')
                : cmd.Parameters.Trim();
            list.Add($"{cmd.Prefix}{cmd.Code}{parameters}");
        }

        return list.ToArray();
    }

    private static IReadOnlyList<ZplDiffEntry> SimpleDiff(string[] a, string[] b)
    {
        int prefix = 0;
        while (prefix < a.Length && prefix < b.Length && string.Equals(a[prefix], b[prefix], StringComparison.Ordinal))
        {
            prefix++;
        }

        int suffix = 0;
        while (suffix < a.Length - prefix && suffix < b.Length - prefix &&
               string.Equals(a[a.Length - 1 - suffix], b[b.Length - 1 - suffix], StringComparison.Ordinal))
        {
            suffix++;
        }

        var entries = new List<ZplDiffEntry>(a.Length + b.Length);
        for (int i = 0; i < prefix; i++) entries.Add(new ZplDiffEntry(ZplDiffKind.Same, a[i]));
        for (int i = prefix; i < a.Length - suffix; i++) entries.Add(new ZplDiffEntry(ZplDiffKind.Removed, a[i]));
        for (int i = prefix; i < b.Length - suffix; i++) entries.Add(new ZplDiffEntry(ZplDiffKind.Added, b[i]));
        for (int i = a.Length - suffix; i < a.Length; i++) entries.Add(new ZplDiffEntry(ZplDiffKind.Same, a[i]));
        return entries;
    }

    private static (double WidthMm, double HeightMm) ResolveSizeMm(
        string zpl, int dpmm, double? explicitWidthMm, double? explicitHeightMm, int labelIndex)
    {
        if (explicitWidthMm is { } w && explicitHeightMm is { } h)
        {
            return (w, h);
        }

        ZplLabelSize size = ZplSizeScanner.ForLabel(zpl, labelIndex);
        double resolvedW = explicitWidthMm ?? (size.PrintWidthDots is int pw && pw > 0 ? pw / (double)dpmm : 100);
        double resolvedH = explicitHeightMm ?? (size.LabelLengthDots is int ll && ll > 0 ? ll / (double)dpmm : 60);
        return (resolvedW, resolvedH);
    }

    private static SKBitmap? DecodeSafe(byte[]? png)
    {
        if (png is null || png.Length == 0)
        {
            return null;
        }

        using var stream = new MemoryStream(png, writable: false);
        using SKCodec? codec = SKCodec.Create(stream);
        return codec is null ? null : SKBitmap.Decode(codec);
    }

    private static bool IsInk32(uint pixel, bool isBgra, bool isOpaque, bool isPremul)
    {
        if (pixel == 0xFFFFFFFFu)
        {
            return false;
        }

        if (pixel == 0xFF000000u)
        {
            return true;
        }

        if (!isOpaque)
        {
            uint a = pixel >> 24;
            if (a < 128)
            {
                return false;
            }

            byte r;
            byte g;
            byte b;
            if (isBgra)
            {
                b = (byte)pixel;
                g = (byte)(pixel >> 8);
                r = (byte)(pixel >> 16);
            }
            else
            {
                r = (byte)pixel;
                g = (byte)(pixel >> 8);
                b = (byte)(pixel >> 16);
            }

            if (isPremul && a < 255)
            {
                r = Unpremultiply(r, a);
                g = Unpremultiply(g, a);
                b = Unpremultiply(b, a);
            }

            return (r * 299 + g * 587 + b * 114) / 1000 < InkThreshold;
        }

        byte ob;
        byte og;
        byte or;
        if (isBgra)
        {
            ob = (byte)pixel;
            og = (byte)(pixel >> 8);
            or = (byte)(pixel >> 16);
        }
        else
        {
            or = (byte)pixel;
            og = (byte)(pixel >> 8);
            ob = (byte)(pixel >> 16);
        }

        return (or * 299 + og * 587 + ob * 114) / 1000 < InkThreshold;
    }

    private static bool IsInkByte(
        ReadOnlySpan<byte> row, int offset, SKColorType type, bool isOpaque, bool isPremul)
    {
        if (type == SKColorType.Gray8)
        {
            return row[offset] < InkThreshold;
        }

        byte r;
        byte g;
        byte b;
        if (type == SKColorType.Bgra8888)
        {
            b = row[offset];
            g = row[offset + 1];
            r = row[offset + 2];
        }
        else
        {
            r = row[offset];
            g = row[offset + 1];
            b = row[offset + 2];
        }

        if (!isOpaque)
        {
            uint a = row[offset + 3];
            if (a < 128)
            {
                return false;
            }

            if (isPremul && a < 255)
            {
                r = Unpremultiply(r, a);
                g = Unpremultiply(g, a);
                b = Unpremultiply(b, a);
            }
        }

        return (r * 299 + g * 587 + b * 114) / 1000 < InkThreshold;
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
}
