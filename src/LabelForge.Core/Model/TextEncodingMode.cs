namespace LabelForge.Core.Model;

/// <summary>
/// Text encoding declared by the generated ZPL header and applied to literal field data.
/// </summary>
public enum TextEncodingMode
{
    /// <summary>UTF-8 via <c>^CI28</c>. Requires Zebra firmware x.14 or later (ZPL II
    /// Programming Guide, p. 157).</summary>
    Utf8 = 0,

    /// <summary>Legacy Zebra Code Page 850 via explicit <c>^CI0</c> with non-ASCII literal
    /// characters written as <c>^FH_</c> hex escapes. Supported by every Zebra firmware,
    /// including pre-x.14 printers.</summary>
    Legacy850 = 1,
}
