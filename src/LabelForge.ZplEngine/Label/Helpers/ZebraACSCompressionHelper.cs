using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace BinaryKits.Zpl.Label.Helpers
{
    /// <summary>
    /// Alternative Data Compression Scheme (ACS) for ~DG and ~DB Commands
    /// There is an alternative data compression scheme recognized by the Zebra printer. This scheme further
    /// reduces the actual number of data bytes and the amount of time required to download graphic images and
    /// bitmapped fonts with the ~DG and ~DB commands
    /// </summary>
    public static class ZebraACSCompressionHelper
    {
        /// <summary>
        /// MinCompressionBlockCount (CompressionCountMapping -> g)
        /// </summary>
        const int MinCompressionBlockCount = 20;

        /// <summary>
        /// CompressionCountMapping (CompressionCountMapping -> z)
        /// </summary>
        const int MaxCompressionRepeatCount = 400;

        /// <summary>
        /// The mapping table used for compression.
        /// Each character count (the key) is represented by a certain char (the value).
        /// </summary>
        private static readonly Dictionary<int, char> CompressionCountMapping = new Dictionary<int, char>()
        {
            {1, 'G'}, {2, 'H'}, {3, 'I'}, {4, 'J'}, {5, 'K'}, {6, 'L'}, {7, 'M'}, {8, 'N'}, {9, 'O' }, {10, 'P'},
            {11, 'Q'}, {12, 'R'}, {13, 'S'}, {14, 'T'}, {15, 'U'}, {16, 'V'}, {17, 'W'}, {18, 'X'}, {19, 'Y'},
            {20, 'g'}, {40, 'h'}, {60, 'i'}, {80, 'j' }, {100, 'k'}, {120, 'l'}, {140, 'm'}, {160, 'n'}, {180, 'o'}, {200, 'p'},
            {220, 'q'}, {240, 'r'}, {260, 's'}, {280, 't'}, {300, 'u'}, {320, 'v'}, {340, 'w'}, {360, 'x'}, {380, 'y'}, {400, 'z' }
        };

        private static IEnumerable<string> Split(string str, int chunkSize)
        {
            return Enumerable.Range(0, str.Length / chunkSize).Select(i => str.Substring(i * chunkSize, chunkSize));
        }

        /// <summary>
        /// Compress hex
        /// </summary>
        /// <param name="hexData">Clean hex data 000000\nFFFFFF</param>
        /// <param name="bytesPerRow"></param>
        /// <returns></returns>
        public static string Compress(string hexData, int bytesPerRow)
        {
            var chunkSize = bytesPerRow * 2;
            var cleanedHexData = hexData.Replace("\n", string.Empty).Replace("\r", string.Empty);

            var compressedLines = new StringBuilder(hexData.Length);
            var compressedCurrentLine = new StringBuilder(chunkSize);
            var compressedPreviousLine = string.Empty;

            var dataLines = Split(cleanedHexData, chunkSize);
            foreach (var dataLine in dataLines)
            {
                var lastChar = dataLine[0];
                var charRepeatCount = 1;

                for (var i = 1; i < dataLine.Length; i++)
                {
                    if (dataLine[i] == lastChar)
                    {
                        charRepeatCount++;
                        continue;
                    }

                    //char changed within the line
                    compressedCurrentLine.Append(GetZebraCharCount(charRepeatCount));
                    compressedCurrentLine.Append(lastChar);

                    lastChar = dataLine[i];
                    charRepeatCount = 1;
                }

                //process last char in dataLine
                if (lastChar.Equals('0'))
                {
                    //fills the line, to the right, with zeros
                    compressedCurrentLine.Append(',');
                }
                else if (lastChar.Equals('1'))
                {
                    //fills the line, to the right, with ones
                    compressedCurrentLine.Append('!');
                }
                else
                {
                    compressedCurrentLine.Append(GetZebraCharCount(charRepeatCount));
                    compressedCurrentLine.Append(lastChar);
                }
                //StringBuilder to string comparision will return false on .NET Framework.
                if (compressedCurrentLine.ToString().Equals(compressedPreviousLine))
                {
                    //previous line is repeated
                    compressedLines.Append(':');
                }
                else
                {
                    compressedLines.Append(compressedCurrentLine);
                }

                compressedPreviousLine = compressedCurrentLine.ToString();
                compressedCurrentLine.Clear();
            }

            return compressedLines.ToString();
        }

        /// <summary>
        /// Uncompress data
        /// </summary>
        /// <param name="compressedHexData"></param>
        /// <param name="bytesPerRow"></param>
        /// <returns></returns>
        public static string Uncompress(string compressedHexData, int bytesPerRow)
        {
            var hexData = new StringBuilder(compressedHexData.Length);
            var chunkSize = bytesPerRow * 2;
            var lineIndex = 0;
            var totalCount = 0;
            char[] repeatBuffer = null;

            foreach (var c in compressedHexData)
            {
                if (c == ':')
                {
                    int repeatLen = chunkSize + 1;
                    int repeatStart = hexData.Length - repeatLen;
                    if (repeatLen < 0 || repeatStart < 0)
                    {
                        throw new ArgumentOutOfRangeException(nameof(compressedHexData));
                    }

                    repeatBuffer ??= new char[repeatLen];
                    hexData.CopyTo(repeatStart, repeatBuffer, 0, repeatLen);
                    hexData.Append(repeatBuffer, 0, repeatLen);
                    continue;
                }

                if (c == ',')
                {
                    hexData.Append('0', chunkSize - lineIndex);
                    hexData.Append('\n');
                    lineIndex = 0;
                    continue;
                }

                if (c == '!')
                {
                    hexData.Append('1', chunkSize - lineIndex);
                    hexData.Append('\n');
                    lineIndex = 0;
                    continue;
                }

                if (TryGetRepeatCount(c, out var count))
                {
                    totalCount += count;
                    continue;
                }

                var repeat = totalCount == 0 ? 1 : totalCount;
                hexData.Append(c, repeat);
                lineIndex += repeat;
                totalCount = 0;

                if (lineIndex == chunkSize)
                {
                    hexData.Append('\n');
                    lineIndex = 0;
                }
            }

            return hexData.ToString();
        }

        internal static byte[] UncompressToBytes(ReadOnlySpan<char> compressedHexData, int bytesPerRow, int expectedTotalBytes = 0)
        {
            if (compressedHexData.IsEmpty)
            {
                return Array.Empty<byte>();
            }

            if (bytesPerRow <= 0)
            {
                return Uncompress(compressedHexData.ToString(), bytesPerRow).ToBytesFromHex();
            }

            int chunkSize = bytesPerRow * 2;
            const int maxInitialCapacity = 4 * 1024 * 1024;
            int initialCapacity = expectedTotalBytes > 0
                ? Math.Min(expectedTotalBytes, maxInitialCapacity)
                : Math.Max(bytesPerRow * 4, 256);

            byte[] buffer = new byte[initialCapacity];
            int byteLen = 0;
            bool hasHighNibble = false;
            int highNibble = 0;
            int lineIndex = 0;
            int totalCount = 0;
            bool lastRowHasNewline = false;

            for (int i = 0; i < compressedHexData.Length; i++)
            {
                char c = compressedHexData[i];

                if (c == ':')
                {
                    if (lineIndex != 0 || !lastRowHasNewline || hasHighNibble || byteLen < bytesPerRow)
                    {
                        return Uncompress(compressedHexData.ToString(), bytesPerRow).ToBytesFromHex();
                    }

                    EnsureCapacity(ref buffer, byteLen + bytesPerRow);
                    Buffer.BlockCopy(buffer, byteLen - bytesPerRow, buffer, byteLen, bytesPerRow);
                    byteLen += bytesPerRow;
                    continue;
                }

                if (c == ',' || c == '!')
                {
                    int remaining = chunkSize - lineIndex;
                    if (remaining < 0)
                    {
                        throw new ArgumentOutOfRangeException(nameof(compressedHexData));
                    }

                    int fillDigit = c == '!' ? 1 : 0;
                    if (remaining > 0)
                    {
                        WriteNibbles(ref buffer, ref byteLen, ref hasHighNibble, ref highNibble, fillDigit, remaining);
                    }

                    lineIndex = 0;
                    lastRowHasNewline = true;
                    continue;
                }

                if (TryGetRepeatCount(c, out int count))
                {
                    totalCount += count;
                    continue;
                }

                if (!TryGetHexValue(c, out int digit))
                {
                    return Uncompress(compressedHexData.ToString(), bytesPerRow).ToBytesFromHex();
                }

                int repeat = totalCount == 0 ? 1 : totalCount;
                totalCount = 0;

                WriteNibbles(ref buffer, ref byteLen, ref hasHighNibble, ref highNibble, digit, repeat);
                lineIndex += repeat;

                if (lineIndex == chunkSize)
                {
                    lineIndex = 0;
                    lastRowHasNewline = true;
                }
                else
                {
                    lastRowHasNewline = false;
                }
            }

            if (hasHighNibble)
            {
                throw new FormatException("The input is not a valid hex string as its length is not a multiple of 2.");
            }

            if (byteLen == 0)
            {
                return Array.Empty<byte>();
            }

            if (byteLen == buffer.Length)
            {
                return buffer;
            }

            byte[] result = new byte[byteLen];
            Buffer.BlockCopy(buffer, 0, result, 0, byteLen);
            return result;
        }

        private static bool TryGetRepeatCount(char c, out int count)
        {
            if (c >= 'G' && c <= 'Y')
            {
                count = c - 'G' + 1;
                return true;
            }

            if (c >= 'g' && c <= 'z')
            {
                count = (c - 'g' + 1) * MinCompressionBlockCount;
                return true;
            }

            count = 0;
            return false;
        }

        private static bool TryGetHexValue(char c, out int value)
        {
            if (c >= '0' && c <= '9')
            {
                value = c - '0';
                return true;
            }

            if (c >= 'A' && c <= 'F')
            {
                value = c - 'A' + 10;
                return true;
            }

            if (c >= 'a' && c <= 'f')
            {
                value = c - 'a' + 10;
                return true;
            }

            value = 0;
            return false;
        }

        private static void WriteNibbles(
            ref byte[] buffer,
            ref int byteLen,
            ref bool hasHighNibble,
            ref int highNibble,
            int digit,
            int count)
        {
            int additionalBytes = (count + (hasHighNibble ? 1 : 0)) >> 1;
            if (additionalBytes > 0)
            {
                EnsureCapacity(ref buffer, byteLen + additionalBytes);
            }

            if (hasHighNibble)
            {
                buffer[byteLen++] = (byte)((highNibble << 4) | digit);
                hasHighNibble = false;
                count--;
            }

            int fullBytes = count >> 1;
            if (fullBytes > 0)
            {
                byte pair = (byte)((digit << 4) | digit);
                buffer.AsSpan(byteLen, fullBytes).Fill(pair);
                byteLen += fullBytes;
            }

            if ((count & 1) != 0)
            {
                highNibble = digit;
                hasHighNibble = true;
            }
        }

        private static void EnsureCapacity(ref byte[] buffer, int required)
        {
            if (required <= buffer.Length)
            {
                return;
            }

            int doubled = buffer.Length <= Array.MaxLength / 2 ? buffer.Length * 2 : Array.MaxLength;
            int newSize = Math.Max(required, doubled);
            Array.Resize(ref buffer, newSize);
        }

        public static string GetZebraCharCount(int charRepeatCount)
        {
            //only append if the repeated character is than 1 otherwise the compression scheme uses 2 characters to represent 1
            if (charRepeatCount == 1)
            {
                return string.Empty;
            }
            if (CompressionCountMapping.TryGetValue(charRepeatCount, out var compressionKey))
            {
                return $"{compressionKey}";
            }

            var compressionKeys = new StringBuilder(5);

            var multi20 = charRepeatCount / MinCompressionBlockCount * MinCompressionBlockCount;
            var remainder = charRepeatCount % multi20;

            while (remainder > 0 || multi20 > 0)
            {
                if (multi20 > MaxCompressionRepeatCount)
                {
                    remainder += multi20 - MaxCompressionRepeatCount;
                    multi20 = MaxCompressionRepeatCount;
                }

                if (!CompressionCountMapping.TryGetValue(multi20, out compressionKey))
                {
                    throw new Exception("Compression failure");
                }

                compressionKeys.Append(compressionKey);

                if (remainder == 0)
                {
                    break;
                }

                if (remainder <= 20)
                {
                    CompressionCountMapping.TryGetValue(remainder, out compressionKey);
                    compressionKeys.Append(compressionKey);
                    break;
                }

                multi20 = remainder / MinCompressionBlockCount * MinCompressionBlockCount;
                remainder %= multi20;
            }

            return compressionKeys.ToString();
        }
    }
}
