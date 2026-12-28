using System.Globalization;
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
        using SKBitmap? bmpA = DecodeSafe(pngA);
        using SKBitmap? bmpB = DecodeSafe(pngB);

        int width = Math.Max(bmpA?.Width ?? 0, bmpB?.Width ?? 0);
        int height = Math.Max(bmpA?.Height ?? 0, bmpB?.Height ?? 0);
        if (width <= 0 || height <= 0)
        {
            return new LabelVisualDiff([], 0, 0, 0, 0, 0, 0);
        }

        using var overlay = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        var colorBoth = new SKColor(0x33, 0x33, 0x33);
        var colorOnlyA = new SKColor(0x25, 0x63, 0xEB);
        var colorOnlyB = new SKColor(0xDC, 0x26, 0x26);
        var colorBlank = SKColors.White;

        int inkA = 0;
        int inkB = 0;
        int shared = 0;
        int diff = 0;

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                bool a = IsInk(bmpA, x, y);
                bool b = IsInk(bmpB, x, y);
                if (a) inkA++;
                if (b) inkB++;

                if (a && b)
                {
                    shared++;
                    overlay.SetPixel(x, y, colorBoth);
                }
                else if (a)
                {
                    diff++;
                    overlay.SetPixel(x, y, colorOnlyA);
                }
                else if (b)
                {
                    diff++;
                    overlay.SetPixel(x, y, colorOnlyB);
                }
                else
                {
                    overlay.SetPixel(x, y, colorBlank);
                }
            }
        }

        using SKImage image = SKImage.FromBitmap(overlay);
        using SKData encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return new LabelVisualDiff(encoded.ToArray(), diff, inkA, inkB, shared, width, height);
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

        using var data = SKData.CreateCopy(png);
        using SKCodec? codec = SKCodec.Create(data);
        return codec is null ? null : SKBitmap.Decode(codec);
    }

    private static bool IsInk(SKBitmap? bmp, int x, int y)
    {
        if (bmp is null || x < 0 || y < 0 || x >= bmp.Width || y >= bmp.Height)
        {
            return false;
        }

        SKColor c = bmp.GetPixel(x, y);
        if (c.Alpha < 128)
        {
            return false;
        }

        int lum = (c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000;
        return lum < InkThreshold;
    }
}
