using BinaryKits.Zpl.Label.Helpers;

using System;
using System.Text.RegularExpressions;

namespace BinaryKits.Zpl.Viewer.Helpers
{
    internal static class ImageHelper
    {
        private static readonly Regex z64DataRegex = new(":(Z64):(\\S+):([0-9a-fA-F]+)", RegexOptions.Compiled);
        private static readonly Regex b64DataRegex = new(":(B64):(\\S+):([0-9a-fA-F]+)", RegexOptions.Compiled);

        public static byte[] GetImageBytes(string dataHex, int bytesPerRow)
        {
            return GetImageBytes(dataHex.AsSpan(), bytesPerRow);
        }

        public static byte[] GetImageBytes(ReadOnlySpan<char> dataHex, int bytesPerRow, int expectedTotalBytes = 0)
        {
            if (dataHex.Contains(":Z64:".AsSpan(), StringComparison.Ordinal))
            {
                string raw = dataHex.ToString();
                if (z64DataRegex.IsMatch(raw))
                {
                    return ZebraZ64CompressionHelper.Uncompress(raw);
                }
            }

            if (dataHex.Contains(":B64:".AsSpan(), StringComparison.Ordinal))
            {
                string raw = dataHex.ToString();
                if (b64DataRegex.IsMatch(raw))
                {
                    return ZebraB64CompressionHelper.Uncompress(raw);
                }
            }

            if (IsPureHex(dataHex))
            {
                return Convert.FromHexString(dataHex);
            }

            return ZebraACSCompressionHelper.UncompressToBytes(dataHex, bytesPerRow, expectedTotalBytes);
        }

        private static bool IsPureHex(ReadOnlySpan<char> span)
        {
            if (span.IsEmpty)
            {
                return false;
            }

            for (int i = 0; i < span.Length; i++)
            {
                if (!char.IsAsciiHexDigit(span[i]))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
