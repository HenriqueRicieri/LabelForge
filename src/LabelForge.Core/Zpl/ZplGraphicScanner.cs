using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LabelForge.Core.Zpl;

/// <summary>A graphic downloaded to printer memory by ~DG and drawn later by name.</summary>
/// <param name="Name">The storage name, normalized (no device prefix, no .GRF suffix).</param>
/// <param name="TotalBytes">Byte count of the stored bitmap.</param>
/// <param name="BytesPerRow">Row stride in bytes; width is eight times this.</param>
/// <param name="Data">The raw payload, still compressed.</param>
public sealed record ZplGraphicDefinition(string Name, int TotalBytes, int BytesPerRow, string Data);

/// <summary>Somewhere a graphic is drawn on a label: either a ^XG recall of a
/// downloaded graphic, or a ^GF field carrying its own bitmap.</summary>
/// <param name="Name">The recalled name, or null for an inline ^GF field.</param>
/// <param name="X">Field origin in dots, including any ^LH shift in force.</param>
/// <param name="Y">Field origin in dots, including any ^LH shift in force.</param>
/// <param name="MagnificationX">^XG horizontal magnification, 1 for an inline field.</param>
/// <param name="MagnificationY">^XG vertical magnification, 1 for an inline field.</param>
/// <param name="Inline">The bitmap carried by a ^GF field, or null for a recall.</param>
/// <param name="LabelIndex">Which ^XA block the placement sits in, counting from zero.</param>
/// <param name="Recalled">The download active at this ^XG, or null if none preceded it.</param>
public sealed record ZplGraphicPlacement(
    string? Name,
    int X,
    int Y,
    int MagnificationX,
    int MagnificationY,
    ZplGraphicDefinition? Inline,
    int LabelIndex,
    ZplGraphicDefinition? Recalled = null);

/// <summary>What a ZPL stream says about graphics.</summary>
/// <param name="Definitions">Every distinct ~DG name and payload, in the order first seen.</param>
/// <param name="Placements">Every ^XG recall and ^GF field, in document order.</param>
/// <param name="UnresolvedNames">Names recalled before a matching ~DG download.
/// Their bitmap may live in printer memory from an earlier job; a reader cannot
/// borrow a later definition and pretend the label is complete.</param>
public sealed record ZplGraphicScan(
    IReadOnlyList<ZplGraphicDefinition> Definitions,
    IReadOnlyList<ZplGraphicPlacement> Placements,
    IReadOnlyList<string> UnresolvedNames);

/// <summary>
/// Finds the graphics in a ZPL stream: ~DG downloads, ^XG recalls, and inline ^GF
/// fields, each with the field origin in force where it is drawn.
///
/// This reads foreign ZPL rather than our own, so it is deliberately forgiving. It
/// tracks ^FO/^FT origins and the ^LH label home, resets the origin at ^FS the way a
/// printer does, and counts ^XA blocks so a multi-label file can be attributed. It
/// never throws: a header it cannot parse is skipped, and a recall with no matching
/// download is reported instead of dropped.
/// </summary>
public static partial class ZplGraphicScanner
{
    /// <summary>Download headers and commands that place graphics, in source order.</summary>
    [GeneratedRegex(
        @"~DG(?<download>[^,\^~\r\n]{1,128}),\s*(?<total>\d+)\s*,\s*(?<row>\d+)\s*,"
        + @"|\^F(?<origin>[OT])(?<ox>-?\d+),(?<oy>-?\d+)"
        + @"|\^LH(?<lx>-?\d+),(?<ly>-?\d+)"
        + @"|\^XG(?<recall>[^,\^~\r\n]{0,128})(?:,(?<mx>\d+))?(?:,(?<my>\d+))?"
        + @"|\^GF(?<fmt>[ABC]?),(?<gtotal>\d+),(?<gbin>\d+),(?<grow>\d+),"
        + @"|(?<fs>\^FS)"
        + @"|(?<xa>\^XA)",
        RegexOptions.IgnoreCase)]
    private static partial Regex GraphicCommands();

    public static ZplGraphicScan Scan(string zpl) =>
        string.IsNullOrEmpty(zpl) ? new ZplGraphicScan([], [], []) : ReadGraphics(zpl);

    /// <summary>
    /// Rewrites every ~DG and ^XG name to the fully qualified R:NAME.GRF form.
    ///
    /// A printer needs no such help: it defaults an unqualified name to DRAM and .GRF,
    /// so "~DGLOGO" and "^XGLOGO" refer to the same graphic. BinaryKits 1.3.1 does not
    /// apply that default consistently, and a label written the short way (which is how
    /// the Atak corpus and plenty of other real ZPL is written) renders with every logo
    /// missing and no error to say so. Qualifying both sides makes them agree.
    ///
    /// This is a renderer workaround, not a transform of anyone's label: it is applied
    /// on the way into the preview only. Nothing we save, export, or print goes through
    /// it, so a file the user opens comes back out byte for byte.
    /// </summary>
    public static string QualifyGraphicNames(string zpl)
    {
        if (string.IsNullOrEmpty(zpl) ||
            (!zpl.Contains("~DG", StringComparison.OrdinalIgnoreCase) &&
             !zpl.Contains("^XG", StringComparison.OrdinalIgnoreCase)))
        {
            return zpl;
        }

        return GraphicNameReference().Replace(zpl, static match =>
        {
            string name = NormalizeName(match.Groups["gname"].Value);
            return name.Length == 0
                ? match.Value
                : $"{match.Groups["cmd"].Value}R:{name}.GRF{match.Groups["end"].Value}";
        });
    }

    /// <summary>The name argument of either graphic command, up to its first comma or, for
    /// a recall written without its optional magnification ("^XGLOGO^FS"), up to the next
    /// command. The terminator is kept as it was.</summary>
    [GeneratedRegex(@"(?<cmd>~DG|\^XG)(?<gname>[^,\^~\r\n]{1,128})(?<end>,|(?=[\^~\r\n])|$)", RegexOptions.IgnoreCase)]
    private static partial Regex GraphicNameReference();

    /// <summary>
    /// Reduces every graphic's payload to the data itself, dropping the framing the file
    /// wrote around it: the whitespace it wraps and indents with, and the "//" comment
    /// lines that follow it.
    ///
    /// Graphic data runs from the end of the command's header to the next ^ or ~, so
    /// anything a file writes in that gap lands inside the payload. A printer does not
    /// care, since it consumes the byte count the header declared and ignores the rest,
    /// and this reader does not either, since it skips whitespace and drops characters
    /// that are not part of the format. BinaryKits does: one tab or one comment makes it
    /// throw on the whole ~DG, so the graphic is never stored and every ^XG that recalls
    /// it draws nothing at all, with a single diagnostic to say so.
    ///
    /// That is not a rare shape. The corpus writes comments after a download routinely
    /// ("//CHAMADA", "// SISBI IMAGEM"), which cost 160.zpl its only stamp and
    /// NOVASUINO.zpl all six of its logos; 440.zpl ends a payload with two tab
    /// characters, which cost it one. Line breaks are the one piece of framing the engine
    /// already copes with, and they are removed here too because it makes no difference
    /// to it and one rule is easier to keep true than two.
    ///
    /// The comment half is skipped for a :B64: or :Z64: payload, because "//" is a legal
    /// pair of base64 characters and cutting there would corrupt the image. Whitespace
    /// still goes, which is what decoding the base64 needs anyway.
    /// </summary>
    private static readonly SearchValues<char> CleanPayloadChars =
        SearchValues.Create("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz,:!+=");

    public static string CompactGraphicData(string zpl)
    {
        if (string.IsNullOrEmpty(zpl) ||
            (!zpl.Contains("~DG", StringComparison.OrdinalIgnoreCase) &&
             !zpl.Contains("^GF", StringComparison.OrdinalIgnoreCase)))
        {
            return zpl;
        }

        StringBuilder? sb = null;
        int copied = 0;
        foreach (ValueMatch match in GraphicDataHeader().EnumerateMatches(zpl))
        {
            int start = match.Index + match.Length;
            if (start < copied)
            {
                // A header inside a payload already dealt with is not a real one.
                continue;
            }

            int end = start + PayloadLength(zpl, start);
            ReadOnlySpan<char> payload = zpl.AsSpan(start, end - start);
            if (!NeedsCompaction(payload))
            {
                continue;
            }

            sb ??= new StringBuilder(zpl.Length);
            sb.Append(zpl, copied, start - copied);
            AppendCompacted(sb, payload);
            copied = end;
        }

        return sb is null ? zpl : sb.Append(zpl, copied, zpl.Length - copied).ToString();
    }

    /// <summary>The header of either command that carries graphic data: ~DG's download
    /// and ^GF's inline field.</summary>
    [GeneratedRegex(
        @"~DG[^,\^~\r\n]{1,128},\s*\d+\s*,\s*\d+\s*,"
        + @"|\^GF[ABC]?,\d+,\d+,\d+,",
        RegexOptions.IgnoreCase)]
    private static partial Regex GraphicDataHeader();

    private static bool NeedsCompaction(ReadOnlySpan<char> payload)
    {
        int firstOther = payload.IndexOfAnyExcept(CleanPayloadChars);
        if (firstOther < 0)
        {
            return false;
        }

        bool base64 = payload.Contains(":B64:", StringComparison.OrdinalIgnoreCase)
                      || payload.Contains(":Z64:", StringComparison.OrdinalIgnoreCase);

        for (int i = firstOther; i < payload.Length; i++)
        {
            char c = payload[i];
            if (char.IsWhiteSpace(c))
            {
                return true;
            }

            if (!base64 && c == '/' && i + 1 < payload.Length && payload[i + 1] == '/')
            {
                return true;
            }
        }

        return false;
    }

    private static string Compact(string payload)
    {
        var sb = new StringBuilder(payload.Length);
        AppendCompacted(sb, payload.AsSpan());
        return sb.ToString();
    }

    private static void AppendCompacted(StringBuilder sb, ReadOnlySpan<char> payload)
    {
        bool base64 = payload.Contains(":B64:", StringComparison.OrdinalIgnoreCase)
                      || payload.Contains(":Z64:", StringComparison.OrdinalIgnoreCase);

        for (int i = 0; i < payload.Length; i++)
        {
            char c = payload[i];
            if (char.IsWhiteSpace(c))
            {
                continue;
            }

            if (!base64 && c == '/' && i + 1 < payload.Length && payload[i + 1] == '/')
            {
                while (i < payload.Length && payload[i] is not ('\r' or '\n'))
                {
                    i++;
                }

                continue;
            }

            sb.Append(c);
        }
    }

    /// <summary>Strips the device prefix and .GRF suffix so "R:LOGO.GRF", "E:LOGO.GRF"
    /// and "LOGO" are one graphic. Zebra defaults an unqualified name to R: and .GRF,
    /// which is why the corpus writes the bare form and drivers write the long one.</summary>
    public static string NormalizeName(string name)
    {
        string trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length > 1 && trimmed[1] == ':')
        {
            trimmed = trimmed[2..];
        }

        if (trimmed.EndsWith(".GRF", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4];
        }

        return trimmed.ToUpperInvariant();
    }

    private static ZplGraphicScan ReadGraphics(string zpl)
    {
        var definitions = new List<ZplGraphicDefinition>();
        var seenDefinitions = new HashSet<ZplGraphicDefinition>();
        var active = new Dictionary<string, ZplGraphicDefinition>(StringComparer.Ordinal);
        var placements = new List<ZplGraphicPlacement>();
        var unresolved = new List<string>();
        var seenUnresolved = new HashSet<string>(StringComparer.Ordinal);
        int x = 0;
        int y = 0;
        int homeX = 0;
        int homeY = 0;
        int labelIndex = -1;
        int inlineCount = 0;

        foreach (Match match in GraphicCommands().Matches(zpl))
        {
            if (match.Groups["download"].Success)
            {
                if (TryInt(match.Groups["total"].Value, out int total) &&
                    TryInt(match.Groups["row"].Value, out int bytesPerRow) &&
                    total > 0 && bytesPerRow > 0)
                {
                    string name = NormalizeName(match.Groups["download"].Value);
                    if (name.Length > 0)
                    {
                        var definition = new ZplGraphicDefinition(
                            name, total, bytesPerRow,
                            ReadPayload(zpl, match.Index + match.Length));
                        if (seenDefinitions.TryGetValue(definition, out var existing))
                        {
                            definition = existing;
                        }
                        else
                        {
                            seenDefinitions.Add(definition);
                            definitions.Add(definition);
                        }

                        active[name] = definition;
                    }
                }

                continue;
            }

            if (match.Groups["xa"].Success)
            {
                labelIndex++;
                homeX = 0;
                homeY = 0;
                x = 0;
                y = 0;
                continue;
            }

            if (match.Groups["fs"].Success)
            {
                x = 0;
                y = 0;
                continue;
            }

            if (match.Groups["origin"].Success)
            {
                TryInt(match.Groups["ox"].Value, out x);
                TryInt(match.Groups["oy"].Value, out y);
                continue;
            }

            if (match.Groups["lx"].Success)
            {
                TryInt(match.Groups["lx"].Value, out homeX);
                TryInt(match.Groups["ly"].Value, out homeY);
                continue;
            }

            int block = Math.Max(labelIndex, 0);
            if (match.Groups["recall"].Success)
            {
                string name = NormalizeName(match.Groups["recall"].Value);
                if (name.Length == 0)
                {
                    continue;
                }

                active.TryGetValue(name, out ZplGraphicDefinition? definition);
                if (definition is null && seenUnresolved.Add(name))
                {
                    unresolved.Add(name);
                }

                placements.Add(new ZplGraphicPlacement(
                    name, homeX + x, homeY + y,
                    Magnification(match.Groups["mx"].Value),
                    Magnification(match.Groups["my"].Value),
                    Inline: null, block, definition));
                continue;
            }

            if (match.Groups["gtotal"].Success &&
                TryInt(match.Groups["gtotal"].Value, out int graphicTotal) &&
                TryInt(match.Groups["grow"].Value, out int graphicRow) &&
                graphicTotal > 0 && graphicRow > 0)
            {
                var inline = new ZplGraphicDefinition(
                    $"GF{++inlineCount}", graphicTotal, graphicRow,
                    ReadPayload(zpl, match.Index + match.Length));
                placements.Add(new ZplGraphicPlacement(
                    Name: null, homeX + x, homeY + y, 1, 1, inline, block));
            }
        }

        return new ZplGraphicScan(definitions, placements, unresolved);
    }

    /// <summary>Graphic data runs to the next command. Hex, the compression scheme and
    /// the base64 envelopes all avoid ^ and ~, so those two characters end the payload.
    /// The framing a file writes around the data comes out here rather than being left
    /// for the decoder to drop: "//CHAMADA" is four hex digits and two repeat counts to
    /// anything reading it as graphic data, and only the row count saves it today.</summary>
    private static string ReadPayload(string zpl, int start) =>
        Compact(zpl.Substring(start, PayloadLength(zpl, start)));

    private static int PayloadLength(string zpl, int start)
    {
        int end = zpl.AsSpan(start).IndexOfAny('^', '~');
        return end < 0 ? zpl.Length - start : end;
    }

    /// <summary>^XG magnification is 1 to 10; an absent or unreadable value means 1.</summary>
    private static int Magnification(string value) =>
        TryInt(value, out int parsed) ? Math.Clamp(parsed, 1, 10) : 1;

    private static bool TryInt(string value, out int result) =>
        int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out result);
}
