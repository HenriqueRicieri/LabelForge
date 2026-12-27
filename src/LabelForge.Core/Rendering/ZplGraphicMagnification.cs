using System.Globalization;
using System.Text.RegularExpressions;
using LabelForge.Core.Zpl;

namespace LabelForge.Core.Rendering;

/// <summary>Guards oversized ^XG magnifications before rendering.
/// The engine scales recalled graphics natively with nearest-neighbor sampling.</summary>
internal static partial class ZplGraphicMagnification
{
    private const long MaxExpandedPixels = 64_000_000;

    [GeneratedRegex(
        @"~DG(?<download>[^,\^~\r\n]{1,128}),\s*(?<total>\d+)\s*,\s*(?<row>\d+)\s*,"
        + @"|\^XG(?<name>[^,\^~\r\n]{1,128})(?:,(?<mx>\d+))?(?:,(?<my>\d+))?",
        RegexOptions.IgnoreCase)]
    private static partial Regex Commands();

    public static string Expand(string zpl, List<string> warnings)
    {
        if (!zpl.Contains("^XG", StringComparison.OrdinalIgnoreCase))
        {
            return zpl;
        }

        MatchCollection commands = Commands().Matches(zpl);
        bool hasMagnification = false;
        foreach (Match command in commands)
        {
            if (command.Groups["name"].Success &&
                (Factor(command.Groups["mx"].Value) > 1 ||
                 Factor(command.Groups["my"].Value) > 1))
            {
                hasMagnification = true;
                break;
            }
        }

        if (!hasMagnification)
        {
            return zpl;
        }

        var definitions = new Dictionary<string, (int Total, int Row, int Version)>(
            StringComparer.Ordinal);
        var warned = new HashSet<(int Version, int X, int Y)>();
        bool hasOversized = false;
        int version = 0;

        foreach (Match command in commands)
        {
            if (command.Groups["download"].Success)
            {
                string name = ZplGraphicScanner.NormalizeName(command.Groups["download"].Value);
                if (name.Length > 0 &&
                    int.TryParse(command.Groups["total"].Value, NumberStyles.None,
                        CultureInfo.InvariantCulture, out int total) &&
                    int.TryParse(command.Groups["row"].Value, NumberStyles.None,
                        CultureInfo.InvariantCulture, out int row) &&
                    row > 0 && total >= row)
                {
                    definitions[name] = (total, row, ++version);
                }

                continue;
            }

            int mx = Factor(command.Groups["mx"].Value);
            int my = Factor(command.Groups["my"].Value);
            if (mx == 1 && my == 1)
            {
                continue;
            }

            string recalledName = ZplGraphicScanner.NormalizeName(command.Groups["name"].Value);
            if (!definitions.TryGetValue(recalledName, out var current))
            {
                continue;
            }

            if (ExceedsLimit(current.Total, current.Row, mx, my))
            {
                hasOversized = true;
                if (warned.Add((current.Version, mx, my)))
                {
                    warnings.Add(
                        $"Graphic {recalledName} at {mx}x{my} is too large to preview at full size.");
                }
            }
        }

        if (!hasOversized)
        {
            return zpl;
        }

        definitions.Clear();
        version = 0;

        return Commands().Replace(zpl, command =>
        {
            if (command.Groups["download"].Success)
            {
                string name = ZplGraphicScanner.NormalizeName(command.Groups["download"].Value);
                if (name.Length > 0 &&
                    int.TryParse(command.Groups["total"].Value, NumberStyles.None,
                        CultureInfo.InvariantCulture, out int total) &&
                    int.TryParse(command.Groups["row"].Value, NumberStyles.None,
                        CultureInfo.InvariantCulture, out int row) &&
                    row > 0 && total >= row)
                {
                    definitions[name] = (total, row, ++version);
                }

                return command.Value;
            }

            int mx = Factor(command.Groups["mx"].Value);
            int my = Factor(command.Groups["my"].Value);
            if (mx == 1 && my == 1)
            {
                return command.Value;
            }

            string recalledName = ZplGraphicScanner.NormalizeName(command.Groups["name"].Value);
            if (!definitions.TryGetValue(recalledName, out var current) ||
                !ExceedsLimit(current.Total, current.Row, mx, my))
            {
                return command.Value;
            }

            return $"^XGR:{recalledName}.GRF,1,1";
        });
    }

    private static bool ExceedsLimit(int total, int row, int mx, int my)
    {
        long width = (long)row * 8 * mx;
        long height = (long)(total / row) * my;
        return width > MaxExpandedPixels || height > MaxExpandedPixels / width;
    }

    private static int Factor(string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed)
            ? Math.Clamp(parsed, 1, 10)
            : 1;
}
