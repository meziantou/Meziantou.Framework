using System.Buffers;
using System.Text;

namespace Meziantou.Framework.Email.Internals;

/// <summary>
/// The scalar implementations of base64 and quoted-printable that <see cref="MimeEncoding"/> used before its fast paths, and a
/// decoder of the headers that searches the end of each encoded word, in a quadratic time. The
/// fuzz targets and the unit tests compare <see cref="MimeEncoding"/> with them, and the benchmarks use them as the baseline.
/// </summary>
internal static class MimeEncodingReference
{
    private const string HexDigits = "0123456789ABCDEF";

    public static byte[] DecodeBase64(ReadOnlySpan<byte> data)
    {
        var output = new byte[(data.Length * 3 / 4) + 3];
        var length = 0;
        var buffer = 0;
        var bits = 0;
        foreach (var c in data)
        {
            int value;
            if (c is >= (byte)'A' and <= (byte)'Z')
            {
                value = c - 'A';
            }
            else if (c is >= (byte)'a' and <= (byte)'z')
            {
                value = c - 'a' + 26;
            }
            else if (c is >= (byte)'0' and <= (byte)'9')
            {
                value = c - '0' + 52;
            }
            else if (c is (byte)'+' or (byte)'-')
            {
                value = 62;
            }
            else if (c is (byte)'/' or (byte)'_')
            {
                value = 63;
            }
            else if (c == '=')
            {
                // Padding ends the current group
                bits = 0;
                buffer = 0;
                continue;
            }
            else
            {
                continue;
            }

            buffer = (buffer << 6) | value;
            bits += 6;
            if (bits >= 8)
            {
                bits -= 8;
                output[length++] = (byte)(buffer >> bits);
                buffer &= (1 << bits) - 1;
            }
        }

        return output.AsSpan(0, length).ToArray();
    }

    public static byte[] EncodeBase64(ReadOnlySpan<byte> data)
    {
        var text = Convert.ToBase64String(data, Base64FormattingOptions.InsertLineBreaks);
        return Encoding.ASCII.GetBytes(text.Length == 0 ? "" : text + "\r\n");
    }

    public static byte[] DecodeQuotedPrintable(ReadOnlySpan<byte> data, bool encodedWord = false)
    {
        var output = new byte[data.Length];
        var length = 0;
        for (var i = 0; i < data.Length; i++)
        {
            var c = data[i];
            if (c == '=')
            {
                if (i + 2 < data.Length && IsHex(data[i + 1]) && IsHex(data[i + 2]))
                {
                    output[length++] = (byte)((HexValue(data[i + 1]) << 4) | HexValue(data[i + 2]));
                    i += 2;
                    continue;
                }

                // Soft line break: '=' followed by optional spaces and a line break
                var j = i + 1;
                while (j < data.Length && data[j] is (byte)' ' or (byte)'\t')
                {
                    j++;
                }

                if (j < data.Length && data[j] is (byte)'\r' or (byte)'\n')
                {
                    if (data[j] == '\r' && j + 1 < data.Length && data[j + 1] == '\n')
                    {
                        j++;
                    }

                    i = j;
                    continue;
                }

                if (j == data.Length)
                {
                    break;
                }
            }
            else if (encodedWord && c == '_')
            {
                output[length++] = (byte)' ';
                continue;
            }

            output[length++] = c;
        }

        return output.AsSpan(0, length).ToArray();
    }

    public static byte[] EncodeQuotedPrintable(ReadOnlySpan<byte> data)
    {
        var output = new ArrayBufferWriter<byte>(Math.Max(16, data.Length + (data.Length / 3)));
        var lineLength = 0;
        for (var i = 0; i < data.Length; i++)
        {
            var c = data[i];
            if (c == '\r' && i + 1 < data.Length && data[i + 1] == '\n')
            {
                output.Write("\r\n"u8);
                lineLength = 0;
                i++;
                continue;
            }

            if (c == '\n')
            {
                output.Write("\r\n"u8);
                lineLength = 0;
                continue;
            }

            // A space or a tab at the end of a line must be encoded
            var isLineEnd = i + 1 == data.Length || data[i + 1] is (byte)'\r' or (byte)'\n';
            var literal = (c is >= 33 and <= 126 && c != '=') || (c is (byte)' ' or (byte)'\t' && !isLineEnd);
            var size = literal ? 1 : 3;
            if (lineLength + size > 75)
            {
                output.Write("=\r\n"u8);
                lineLength = 0;
            }

            if (literal)
            {
                output.Write([c]);
            }
            else
            {
                output.Write([(byte)'=', (byte)HexDigits[c >> 4], (byte)HexDigits[c & 0xF]]);
            }

            lineLength += size;
        }

        return output.WrittenSpan.ToArray();
    }

    /// <summary>Decodes the encoded words of a header: the ones next to each other are decoded together, once all of them are read.</summary>
    public static string DecodeHeaderValue(string value)
    {
        var result = new StringBuilder();
        var words = new List<(string Charset, byte[] Bytes)>();
        var position = 0;
        var search = 0;
        while (value.IndexOf("=?", search, StringComparison.Ordinal) is var start and >= 0)
        {
            var parts = value[(start + 2)..].Split('?', 3);
            var end = parts.Length == 3 ? parts[2].IndexOf("?=", StringComparison.Ordinal) : -1;
            if (end < 0 || parts[1] is not ("b" or "B" or "q" or "Q"))
            {
                search = start + 2;
                continue;
            }

            var between = value[position..start];
            if (words.Count == 0 || !string.IsNullOrWhiteSpace(between))
            {
                AppendWords(result, words);
                result.Append(between);
            }

            var text = Encoding.Latin1.GetBytes(parts[2][..end]);
            words.Add((parts[0].Split('*')[0], parts[1] is "b" or "B" ? DecodeBase64(text) : DecodeQuotedPrintable(text, encodedWord: true)));
            position = search = start + 2 + parts[0].Length + 1 + parts[1].Length + 1 + end + 2;
        }

        AppendWords(result, words);
        return result.Append(value, position, value.Length - position).ToString();
    }

    /// <summary>Decodes adjacent words: the bytes of the ones of the same charset are joined; in UTF-8, only when a word completes the last character of the previous ones.</summary>
    private static void AppendWords(StringBuilder result, List<(string Charset, byte[] Bytes)> words)
    {
        for (var i = 0; i < words.Count;)
        {
            var (charset, bytes) = words[i++];
            var isUtf8 = MimeEncoding.GetCharset(charset) is null or UTF8Encoding;
            while (i < words.Count && words[i].Charset.Equals(charset, StringComparison.OrdinalIgnoreCase))
            {
                byte[] joined = [.. bytes, .. words[i].Bytes];
                if (isUtf8 && !(bytes.Length > 0 && !IsUtf8(bytes) && IsUtf8Start(bytes) && IsUtf8Start(joined)))
                {
                    break;
                }

                bytes = joined;
                i++;
            }

            result.Append(MimeEncoding.DecodeText(bytes, charset));
        }

        words.Clear();
    }

    private static bool IsUtf8(ReadOnlySpan<byte> bytes) => System.Text.Unicode.Utf8.IsValid(bytes);

    /// <summary>Returns whether bytes are UTF-8 except their last character, which can be incomplete.</summary>
    private static bool IsUtf8Start(ReadOnlySpan<byte> bytes)
    {
        for (var length = 0; length <= Math.Min(3, bytes.Length); length++)
        {
            if (IsUtf8(bytes[..^length]) && (length == 0 || Rune.DecodeFromUtf8(bytes[^length..], out _, out var consumed) == OperationStatus.NeedMoreData && consumed == length))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsHex(byte c) => c is (>= (byte)'0' and <= (byte)'9') or (>= (byte)'A' and <= (byte)'F') or (>= (byte)'a' and <= (byte)'f');

    private static int HexValue(byte c) => c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10;
}
