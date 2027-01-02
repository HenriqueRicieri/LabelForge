using System.Globalization;
using System.Text.RegularExpressions;

namespace LabelForge.Core.Zpl;

/// <summary>The printer dimensions in force for one label block, in dots.</summary>
public readonly record struct ZplLabelSize(int? PrintWidthDots, int? LabelLengthDots);

/// <summary>
/// Reads the dimensions in force at each ^XA block. BinaryKits ignores ^PW and ^LL,
/// so the viewer supplies the selected label's size to the renderer itself. Labels are
/// counted the way the renderer counts them: each ^XZ ends one, except a ^DF block, which
/// stores a format instead of printing.
/// </summary>
public static partial class ZplSizeScanner
{
    [GeneratedRegex(
        @"\^(?<start>XA)|\^(?<end>XZ)|\^(?<stored>DF)|\^PW(?<width>\d+)|\^LL(?<height>\d+)",
        RegexOptions.IgnoreCase)]
    private static partial Regex SizeCommands();

    public static ZplLabelSize ForLabel(string zpl, int labelIndex)
    {
        if (string.IsNullOrEmpty(zpl))
        {
            return default;
        }

        int? width = null;
        int? height = null;
        bool stored = false;
        var labels = new List<ZplLabelSize>();
        foreach (Match match in SizeCommands().Matches(zpl))
        {
            if (match.Groups["start"].Success)
            {
                stored = false;
                continue;
            }

            if (match.Groups["stored"].Success)
            {
                stored = true;
                continue;
            }

            if (match.Groups["end"].Success)
            {
                if (!stored)
                {
                    labels.Add(new ZplLabelSize(width, height));
                }

                continue;
            }

            if (match.Groups["width"].Success &&
                int.TryParse(match.Groups["width"].Value, NumberStyles.None,
                    CultureInfo.InvariantCulture, out int printWidth) && printWidth > 0)
            {
                width = printWidth;
            }
            else if (match.Groups["height"].Success &&
                     int.TryParse(match.Groups["height"].Value, NumberStyles.None,
                         CultureInfo.InvariantCulture, out int labelLength) && labelLength > 0)
            {
                height = labelLength;
            }
        }

        return labels.Count == 0
            ? new ZplLabelSize(width, height)
            : labels[Math.Clamp(labelIndex, 0, labels.Count - 1)];
    }

    /// <summary>Turns the importer's block number, which counts every ^XA, into the
    /// renderer's label number, which leaves out stored formats.</summary>
    public static int PrintedLabelsBefore(string zpl, int blockIndex)
    {
        int block = -1;
        int printed = 0;
        bool stored = false;
        foreach (Match match in SizeCommands().Matches(zpl))
        {
            if (match.Groups["start"].Success)
            {
                stored = false;
                if (++block >= blockIndex) break;
            }
            else if (match.Groups["stored"].Success)
            {
                stored = true;
            }
            else if (match.Groups["end"].Success && !stored)
            {
                printed++;
            }
        }

        return printed;
    }

    public static int? PrintWidthDots(string zpl) => ForLabel(zpl, 0).PrintWidthDots;

    public static int? LabelLengthDots(string zpl) => ForLabel(zpl, 0).LabelLengthDots;
}
