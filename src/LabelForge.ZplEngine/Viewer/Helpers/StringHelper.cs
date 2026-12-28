using BinaryKits.Zpl.Label;

using System;
using System.Buffers;
using System.Text;

namespace BinaryKits.Zpl.Viewer.Helpers
{
    public static class StringHelper
    {
        private static readonly Encoding Utf8Encoding = Encoding.UTF8;
        private static readonly Encoding Utf16BeEncoding = Encoding.BigEndianUnicode;
        private static readonly Encoding Utf16LeEncoding = Encoding.Unicode;
        private static readonly Encoding Cp850Encoding;
        private static readonly Encoding Cp1250Encoding;
        private static readonly Encoding Cp1251Encoding;
        private static readonly Encoding Cp1252Encoding;
        private static readonly Encoding Cp1253Encoding;
        private static readonly Encoding Cp1254Encoding;
        private static readonly Encoding Cp1255Encoding;

        static StringHelper()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            Cp850Encoding = Encoding.GetEncoding(850);
            Cp1250Encoding = Encoding.GetEncoding(1250);
            Cp1251Encoding = Encoding.GetEncoding(1251);
            Cp1252Encoding = Encoding.GetEncoding(1252);
            Cp1253Encoding = Encoding.GetEncoding(1253);
            Cp1254Encoding = Encoding.GetEncoding(1254);
            Cp1255Encoding = Encoding.GetEncoding(1255);
        }

        /// <summary>
        /// Replaces hex escapes within a text.
        /// </summary>
        /// <param name="text">Topic variable</param>
        /// <param name="hexIndicator">Character which indicates a hex escape</param>
        /// <param name="internationalFont">Byte encoding for escaped hex</param>
        /// <returns>Text with hex escapes replaced with their char equivalents.</returns>
        public static string ReplaceHexEscapes(this string text, char hexIndicator, InternationalFont internationalFont)
        {
            if (string.IsNullOrEmpty(text))
            {
                return text;
            }

            int firstEscape = -1;
            for (int i = 0; i + 2 < text.Length; i++)
            {
                if (text[i] == hexIndicator && TryParseHexByte(text[i + 1], text[i + 2], out _))
                {
                    firstEscape = i;
                    break;
                }
            }

            // ASCII survives every supported code page; anything else must still be mapped through it.
            if (firstEscape < 0 && Ascii.IsValid(text))
            {
                return text;
            }

            Encoding charset = GetCharset(internationalFont);
            if (firstEscape < 0)
            {
                return charset.GetString(charset.GetBytes(text));
            }

            int maxBytes = charset.GetMaxByteCount(text.Length);
            byte[] rented = null;
            Span<byte> buffer = maxBytes <= 256
                ? stackalloc byte[256]
                : (rented = ArrayPool<byte>.Shared.Rent(maxBytes));

            try
            {
                int written = 0;
                if (firstEscape > 0)
                {
                    written += charset.GetBytes(text.AsSpan(0, firstEscape), buffer.Slice(written));
                }

                int runStart = -1;
                for (int i = firstEscape; i < text.Length; i++)
                {
                    char c = text[i];
                    if (c == hexIndicator && i + 2 < text.Length && TryParseHexByte(text[i + 1], text[i + 2], out byte value))
                    {
                        if (runStart >= 0)
                        {
                            written += charset.GetBytes(text.AsSpan(runStart, i - runStart), buffer.Slice(written));
                            runStart = -1;
                        }

                        buffer[written++] = value;
                        i += 2;
                        continue;
                    }

                    if (runStart < 0)
                    {
                        runStart = i;
                    }
                }

                if (runStart >= 0)
                {
                    written += charset.GetBytes(text.AsSpan(runStart), buffer.Slice(written));
                }

                return charset.GetString(buffer.Slice(0, written));
            }
            finally
            {
                if (rented != null)
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }
        }

        private static bool TryParseHexByte(char high, char low, out byte value)
        {
            int hi = HexValue(high);
            int lo = HexValue(low);
            if ((hi | lo) < 0)
            {
                value = 0;
                return false;
            }

            value = (byte)((hi << 4) | lo);
            return true;
        }

        private static int HexValue(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            return -1;
        }

        private static Encoding GetCharset(InternationalFont internationalFont)
        {
            return internationalFont switch
            {
                InternationalFont.UTF8 => Utf8Encoding,
                InternationalFont.UTF16_BE => Utf16BeEncoding,
                InternationalFont.UTF16_LE => Utf16LeEncoding,
                InternationalFont.ZCP1250 => Cp1250Encoding,
                InternationalFont.ZCP1251 => Cp1251Encoding,
                InternationalFont.ZCP1252 => Cp1252Encoding,
                InternationalFont.ZCP1253 => Cp1253Encoding,
                InternationalFont.ZCP1254 => Cp1254Encoding,
                InternationalFont.ZCP1255 => Cp1255Encoding,
                _ => Cp850Encoding,
            };
        }
    }
}
