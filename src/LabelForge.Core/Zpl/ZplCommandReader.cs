using System.Globalization;

namespace LabelForge.Core.Zpl;

/// <summary>One ZPL command and the text between it and the next one.</summary>
/// <param name="Prefix">'^' for a format command, '~' for a control command.</param>
/// <param name="Code">The two-character code, upper-cased. Font commands keep their
/// designator here ("A0"), because in ZPL that character is part of the command.</param>
/// <param name="Parameters">Everything up to the next command, untrimmed.</param>
public readonly record struct ZplCommand(char Prefix, string Code, string Parameters)
{
    /// <summary>Comma-separated arguments. Empty parameters give an empty array, so a
    /// caller can index safely through <see cref="Arg"/> without checking length.</summary>
    public string[] Arguments =>
        Parameters.Length == 0 ? [] : Parameters.Split(',');

    /// <summary>The argument at <paramref name="index"/>, or an empty string.</summary>
    public string Arg(int index)
    {
        string[] args = Arguments;
        return index >= 0 && index < args.Length ? args[index].Trim() : string.Empty;
    }

    /// <summary>The argument at <paramref name="index"/> as an integer, or
    /// <paramref name="fallback"/> when it is absent or not a number.</summary>
    public int Int(int index, int fallback = 0) =>
        int.TryParse(Arg(index), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture,
            out int value)
            ? value
            : fallback;
}

/// <summary>A parsed ZPL command together with its exact source location (0-based
/// offset and length, 1-based line and column).</summary>
public readonly record struct ZplCommandSpan(
    ZplCommand Command,
    int Offset,
    int Length,
    int Line,
    int Column);

/// <summary>
/// Splits a ZPL stream into commands. This is the shared front end for reading ZPL we
/// did not write, so it is lenient by design: unknown codes come through as data for
/// the caller to report, and nothing here throws.
///
/// Two details of the format drive the implementation. A command's parameters run until
/// the next command, because ZPL has no terminator; and field data (^FD) ends only at a
/// '^', since a tilde inside human text is ordinary punctuation rather than a command.
/// A bare tilde can also be a command parameter, such as the ^BX escape character.
/// </summary>
public static class ZplCommandReader
{
    public static IEnumerable<ZplCommand> Read(string zpl)
    {
        foreach (ZplCommandSpan span in ReadWithSpans(zpl))
        {
            yield return span.Command;
        }
    }

    public static IEnumerable<ZplCommandSpan> ReadWithSpans(string zpl)
    {
        if (string.IsNullOrEmpty(zpl))
        {
            yield break;
        }

        int i = 0;
        int line = 1;
        int lineStart = 0;
        while (i < zpl.Length)
        {
            char prefix = zpl[i];
            if (prefix is not ('^' or '~') ||
                (prefix == '^' && i + 1 < zpl.Length && zpl[i + 1] == '^') ||
                (prefix == '~' && !IsControlCommand(zpl, i)))
            {
                if (prefix == '\n')
                {
                    line++;
                    lineStart = i + 1;
                }

                // Text outside any command: comment lines and driver preamble. Skipped
                // here; the viewer is what reports those.
                i++;
                continue;
            }

            int codeStart = i + 1;
            if (codeStart >= zpl.Length)
            {
                yield break;
            }

            int codeLength = Math.Min(2, zpl.Length - codeStart);
            string code = zpl.Substring(codeStart, codeLength).ToUpperInvariant();
            int paramStart = codeStart + codeLength;

            // ^FD holds arbitrary text, where '~' is punctuation and not a command.
            int end = NextCommand(zpl, paramStart, code == "FD");

            if (end < 0)
            {
                end = zpl.Length;
            }

            // Exclude trailing line breaks from the visual span length while keeping
            // Parameters byte-identical to Read().
            int visualEnd = end;
            while (visualEnd > i && zpl[visualEnd - 1] is '\r' or '\n')
            {
                visualEnd--;
            }

            int cmdLine = line;
            int cmdColumn = (i - lineStart) + 1;
            yield return new ZplCommandSpan(
                new ZplCommand(prefix, code, zpl[paramStart..end]),
                Offset: i,
                Length: Math.Max(1, visualEnd - i),
                Line: cmdLine,
                Column: cmdColumn);

            // Advance line counter across any newlines inside this command's span.
            for (int k = i; k < end; k++)
            {
                if (zpl[k] == '\n')
                {
                    line++;
                    lineStart = k + 1;
                }
            }

            i = end;
        }
    }

    /// <summary>The last ^XA when no ^XZ follows it, or null. Repeated ^XA and stray ^XZ
    /// commands are common in real files and still print, so they are not reported.</summary>
    public static ZplCommandSpan? FindUnclosedFormat(string zpl)
    {
        // Most files close their last format, so they never need a full parse here.
        if (string.IsNullOrEmpty(zpl) ||
            zpl.LastIndexOf("^XA", StringComparison.OrdinalIgnoreCase)
                <= zpl.LastIndexOf("^XZ", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        ZplCommandSpan? open = null;
        foreach (ZplCommandSpan span in ReadWithSpans(zpl))
        {
            open = span.Command switch
            {
                { Prefix: '^', Code: "XA" } => span,
                { Prefix: '^', Code: "XZ" } => null,
                _ => open,
            };
        }

        return open;
    }

    private static int NextCommand(string zpl, int start, bool fieldData)
    {
        ReadOnlySpan<char> span = zpl.AsSpan();
        while (start < span.Length)
        {
            int offset = fieldData
                ? span[start..].IndexOf('^')
                : span[start..].IndexOfAny('^', '~');
            if (offset < 0)
            {
                return -1;
            }

            int candidate = start + offset;
            if (span[candidate] == '^' || IsControlCommand(zpl, candidate))
            {
                return candidate;
            }

            start = candidate + 1;
        }

        return -1;
    }

    private static bool IsControlCommand(string zpl, int index) =>
        index + 2 < zpl.Length &&
        char.IsAsciiLetterOrDigit(zpl[index + 1]) &&
        char.IsAsciiLetterOrDigit(zpl[index + 2]);
}
