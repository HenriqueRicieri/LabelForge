using System.Text;

namespace LabelForge.Core.Zpl;

/// <summary>
/// What a byte means, which in ZPL is ^CI's question and nobody else's.
///
/// A ^FH escape names a BYTE, not a character: "_82" is the byte 0x82, and which letter
/// that is depends on the encoding the printer is set to. Treating the two as the same
/// number turns "Minist_82rio" into a C1 control character instead of "Ministerio" with
/// its accent, and the corpus is full of exactly that shape.
///
/// Only three encodings are modelled, and the reason is what a printer actually does with
/// the rest. ^CI0 to ^CI13 are one 850-based upper range with a handful of national
/// substitutions below 0x80, positions an escape has no reason to name, so they all read
/// the same above 0x7F and 850 is the honest answer for every one of them; it is also the
/// printer's own default, which matters because most real labels declare no ^CI at all.
/// ^CI27 is Zebra's code page 1252 and ^CI28 is UTF-8, where an escape run is a multi-byte
/// sequence and has to be decoded as one. ^CI29 upwards are the other Unicode transforms,
/// which no corpus label uses; a file that names one is read as 850 and the importer says
/// so rather than pretending.
///
/// Measured against the offline renderer rather than taken from the manual: it reads an
/// escape under no ^CI, ^CI0 and ^CI13 identically to a literal code page 850 character,
/// under ^CI27 as 1252, and under ^CI28 as UTF-8. The canvas is that renderer, so agreeing
/// with it is what stops the designer showing a different letter than it imported.
/// </summary>
public static class ZplCodePage
{
    /// <summary>Zebra's code page 850, the printer's default and this reader's.</summary>
    public const int Default = 850;

    /// <summary>The provider is asked directly instead of being registered globally: a
    /// library that mutates process-wide encoding state is a surprise for whoever hosts
    /// it, and nothing here needs the code pages to be reachable by name elsewhere. The
    /// fallback is the nearest single-byte reading rather than a throw, because this runs
    /// in a static initializer and a missing code page must not take the app down.</summary>
    private static readonly Encoding Cp850 =
        CodePagesEncodingProvider.Instance.GetEncoding(850) ?? Encoding.Latin1;

    private static readonly Encoding Cp1252 =
        CodePagesEncodingProvider.Instance.GetEncoding(1252) ?? Encoding.Latin1;

    /// <summary>Exact reverse map of code page 850 bytes 0x80-0xFF built directly from
    /// <see cref="Cp850"/> so encoding and decoding are guaranteed symmetric and characters
    /// absent from CP850 (such as the euro sign or curly quotes) never silently turn into '?'.</summary>
    private static readonly Dictionary<char, byte> Cp850HighBytes = BuildHighByteMap(Cp850);

    private static Dictionary<char, byte> BuildHighByteMap(Encoding encoding)
    {
        var map = new Dictionary<char, byte>(128);
        byte[] single = new byte[1];
        for (int b = 0x80; b <= 0xFF; b++)
        {
            single[0] = (byte)b;
            string decoded = encoding.GetString(single);
            if (decoded.Length == 1)
            {
                map.TryAdd(decoded[0], (byte)b);
            }
        }

        return map;
    }

    /// <summary>Tries to map <paramref name="ch"/> to its exact single byte in Zebra code
    /// page 850. Returns false for characters that have no CP850 representation.</summary>
    public static bool TryEncodeCp850(char ch, out byte value)
    {
        if (ch <= 0x7F)
        {
            value = (byte)ch;
            return true;
        }

        return Cp850HighBytes.TryGetValue(ch, out value);
    }

    /// <summary>Returns distinct literal characters in <paramref name="text"/> (outside
    /// template markers) that cannot be represented in code page 850, in encounter order.</summary>
    public static IReadOnlyList<char> FindUnencodableCp850(string text, Model.MarkerSyntax? markers = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
        {
            return [];
        }

        Model.MarkerSyntax syntax = markers ?? Model.MarkerSyntax.Default;
        var invalid = new List<char>();
        var seen = new HashSet<char>();
        foreach (Templating.TemplateSegment segment in Templating.TemplateScanner.Scan(text, syntax))
        {
            if (segment.Kind != Templating.TemplateSegmentKind.Literal)
            {
                continue;
            }

            foreach (char c in segment.Text)
            {
                if (!TryEncodeCp850(c, out _) && seen.Add(c))
                {
                    invalid.Add(c);
                }
            }
        }

        return invalid;
    }

    /// <summary>The encoding a ^CI parameter selects, falling back to the printer's
    /// default for the sets that share it and for the ones not modelled.</summary>
    public static Encoding For(int internationalSet) => internationalSet switch
    {
        27 => Cp1252,
        28 => Encoding.UTF8,
        _ => Cp850,
    };

    /// <summary>Whether <see cref="For"/> genuinely knows this set, so a caller can
    /// report the ones it is guessing at instead of silently mis-reading them.</summary>
    public static bool IsModelled(int internationalSet) =>
        internationalSet is (>= 0 and <= 13) or 27 or 28;

    /// <summary>Decodes a run of escaped bytes. A run rather than a byte at a time
    /// because UTF-8 spends several bytes on one letter; single-byte code pages give the
    /// same answer either way.</summary>
    public static string Decode(ReadOnlySpan<byte> bytes, int internationalSet) =>
        bytes.Length == 0 ? string.Empty : For(internationalSet).GetString(bytes);
}
