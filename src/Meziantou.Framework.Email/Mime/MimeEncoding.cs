using System.Buffers;
using System.Buffers.Text;
using System.Text;

namespace Meziantou.Framework.Email.Internals;

/// <summary>The encodings of MIME: base64 and quoted-printable ([RFC 2045] 6), encoded words ([RFC 2047]) and charsets.</summary>
internal static class MimeEncoding
{
    private const string HexDigits = "0123456789ABCDEF";

    private static readonly SearchValues<byte> Base64Whitespace = SearchValues.Create(" \t\r\n"u8);

    // The bytes quoted-printable writes as they are: printable ASCII except '=', the space and the tab
    private static readonly SearchValues<byte> QuotedPrintableLiterals = SearchValues.Create("\t !\"#$%&'()*+,-./0123456789:;<>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~"u8);

    /// <summary>Returns the encoding of a charset name, or <see langword="null"/> when .NET does not know it.</summary>
    public static Encoding? GetCharset(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        name = name.Trim().Trim('"');
        if (name.Equals("utf8", StringComparison.OrdinalIgnoreCase) || name.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }

        if (name.Equals("us-ascii", StringComparison.OrdinalIgnoreCase) || name.Equals("ascii", StringComparison.OrdinalIgnoreCase))
        {
            // Many messages declare us-ascii and contain Latin-1 characters
            return Encoding.Latin1;
        }

        try
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Decodes text: with the charset when it is known, as UTF-8 when the bytes are valid UTF-8, as Latin-1 otherwise.</summary>
    public static string DecodeText(ReadOnlySpan<byte> bytes, string? charset)
    {
        var encoding = GetCharset(charset);
        if (encoding is not null and not UTF8Encoding)
        {
            return encoding.GetString(bytes);
        }

        return DecodeUtf8OrLatin1(bytes);
    }

    public static string DecodeUtf8OrLatin1(ReadOnlySpan<byte> bytes)
    {
        if (System.Text.Unicode.Utf8.IsValid(bytes))
        {
            return Encoding.UTF8.GetString(bytes);
        }

        return Encoding.Latin1.GetString(bytes);
    }

    /// <summary>Decodes base64, ignoring the characters that are not part of the alphabet (line breaks, spaces, garbage).</summary>
    public static byte[] DecodeBase64(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return [];
        }

        var buffer = ArrayPool<byte>.Shared.Rent(GetMaxDecodedBase64Length(data.Length));
        try
        {
            if (!TryDecodeBase64Lines(data, buffer, out var length))
            {
                length = DecodeBase64Lenient(data, buffer);
            }

            return buffer.AsSpan(0, length).ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Decodes base64 one character at a time, as <see cref="DecodeBase64"/> does when its fast path rejects the input.</summary>
    public static byte[] DecodeBase64Lenient(ReadOnlySpan<byte> data)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(GetMaxDecodedBase64Length(data.Length));
        try
        {
            var length = DecodeBase64Lenient(data, buffer);
            return buffer.AsSpan(0, length).ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    // A group of 4 characters gives 3 bytes, and the last incomplete group at most 2
    private static int GetMaxDecodedBase64Length(int length) => (length / 4 * 3) + 3;

    /// <summary>
    /// Decodes the runs of characters between the whitespace (the lines) with the vectorized decoder of the BCL. Each run must be
    /// complete groups of 4 characters of the standard alphabet, with padding only at its end. The lenient decoder starts a new
    /// group after such a run, so decoding the runs separately gives the same bytes. Returns <see langword="false"/> for anything
    /// else (another character, an incomplete group, padding inside a run), which the lenient decoder handles.
    /// </summary>
    private static bool TryDecodeBase64Lines(ReadOnlySpan<byte> data, Span<byte> output, out int length)
    {
        length = 0;
        while (true)
        {
            var start = data.IndexOfAnyExcept(Base64Whitespace);
            if (start < 0)
            {
                return true;
            }

            data = data[start..];
            var end = data.IndexOfAny(Base64Whitespace);
            var run = end < 0 ? data : data[..end];
            if (run.Length % 4 != 0)
            {
                return false;
            }

            if (Base64.DecodeFromUtf8(run, output[length..], out var consumed, out var written, isFinalBlock: true) != OperationStatus.Done || consumed != run.Length)
            {
                return false;
            }

            length += written;
            if (end < 0)
            {
                return true;
            }

            data = data[end..];
        }
    }

    private static int DecodeBase64Lenient(ReadOnlySpan<byte> data, Span<byte> output)
    {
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

        return length;
    }

    /// <summary>Encodes base64 in lines of 76 characters, each followed by CRLF.</summary>
    public static byte[] EncodeBase64(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return [];
        }

        const int BytesPerLine = 57; // 76 characters
        var lineCount = (data.Length + BytesPerLine - 1) / BytesPerLine;
        var output = new byte[checked(Base64.GetMaxEncodedToUtf8Length(data.Length) + (lineCount * 2))];
        var destination = output.AsSpan();
        while (!data.IsEmpty)
        {
            var line = data[..Math.Min(BytesPerLine, data.Length)];
            Base64.EncodeToUtf8(line, destination, out _, out var written);
            destination[written] = (byte)'\r';
            destination[written + 1] = (byte)'\n';
            destination = destination[(written + 2)..];
            data = data[line.Length..];
        }

        return output;
    }

    /// <summary>Decodes quoted-printable: soft line breaks are removed, invalid escapes are kept as they are.</summary>
    public static byte[] DecodeQuotedPrintable(ReadOnlySpan<byte> data, bool encodedWord = false)
    {
        if (data.IsEmpty)
        {
            return [];
        }

        var buffer = ArrayPool<byte>.Shared.Rent(data.Length);
        try
        {
            var output = buffer.AsSpan(0, data.Length);
            var length = 0;
            var literals = 0;
            for (var i = 0; i < data.Length; i++)
            {
                var c = data[i];
                if (c == '=')
                {
                    literals = 0;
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
                    literals = 0;
                    output[length++] = (byte)' ';
                    continue;
                }

                output[length++] = c;

                // The escapes of an accented text are a few bytes apart, and a vectorized search only pays off on the long runs
                // of ASCII text: after a few literal bytes, copy the rest of the run at once
                if (++literals == 16)
                {
                    literals = 0;
                    var remaining = data[(i + 1)..];
                    var run = encodedWord ? remaining.IndexOfAny((byte)'=', (byte)'_') : remaining.IndexOf((byte)'=');
                    if (run < 0)
                    {
                        run = remaining.Length;
                    }

                    remaining[..run].CopyTo(output[length..]);
                    length += run;
                    i += run;
                }
            }

            return output[..length].ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Encodes quoted-printable with CRLF line breaks and lines of at most 76 characters.</summary>
    public static byte[] EncodeQuotedPrintable(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return [];
        }

        var buffer = ArrayPool<byte>.Shared.Rent(Math.Max(16, data.Length + (data.Length / 3)));
        try
        {
            var length = 0;
            var lineLength = 0;
            var i = 0;
            while (i < data.Length)
            {
                // Copy the bytes written as they are at once, except a space or a tab at the end of a line, which must be encoded
                var run = data[i..].IndexOfAnyExcept(QuotedPrintableLiterals);
                var end = run < 0 ? data.Length : i + run;
                if (end > i && data[end - 1] is (byte)' ' or (byte)'\t' && (end == data.Length || data[end] is (byte)'\r' or (byte)'\n'))
                {
                    end--;
                }

                while (i < end)
                {
                    if (lineLength >= 75)
                    {
                        Write(ref buffer, ref length, "=\r\n"u8);
                        lineLength = 0;
                    }

                    var count = Math.Min(end - i, 75 - lineLength);
                    Write(ref buffer, ref length, data.Slice(i, count));
                    lineLength += count;
                    i += count;
                }

                if (i == data.Length)
                {
                    break;
                }

                var c = data[i];
                if (c == '\r' && i + 1 < data.Length && data[i + 1] == '\n')
                {
                    Write(ref buffer, ref length, "\r\n"u8);
                    lineLength = 0;
                    i += 2;
                    continue;
                }

                if (c == '\n')
                {
                    Write(ref buffer, ref length, "\r\n"u8);
                    lineLength = 0;
                    i++;
                    continue;
                }

                // Any other byte is encoded
                if (lineLength + 3 > 75)
                {
                    Write(ref buffer, ref length, "=\r\n"u8);
                    lineLength = 0;
                }

                Write(ref buffer, ref length, [(byte)'=', (byte)HexDigits[c >> 4], (byte)HexDigits[c & 0xF]]);
                lineLength += 3;
                i++;
            }

            return buffer.AsSpan(0, length).ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        static void Write(ref byte[] buffer, ref int length, ReadOnlySpan<byte> bytes)
        {
            if (buffer.Length - length < bytes.Length)
            {
                var newBuffer = ArrayPool<byte>.Shared.Rent(Math.Max(checked(length + bytes.Length), (int)Math.Min(Array.MaxLength, buffer.Length * 2L)));
                buffer.AsSpan(0, length).CopyTo(newBuffer);
                ArrayPool<byte>.Shared.Return(buffer);
                buffer = newBuffer;
            }

            bytes.CopyTo(buffer.AsSpan(length));
            length += bytes.Length;
        }
    }

    /// <summary>Decodes the encoded words of a header value ([RFC 2047]). Whitespace between two encoded words is removed.</summary>
    public static string DecodeHeaderValue(string value)
    {
        if (!value.Contains("=?", StringComparison.Ordinal))
        {
            return value;
        }

        var result = new StringBuilder(value.Length);
        var position = 0;
        var previousWasEncoded = false;
        while (position < value.Length)
        {
            var start = value.IndexOf("=?", position, StringComparison.Ordinal);
            if (start < 0)
            {
                result.Append(value, position, value.Length - position);
                break;
            }

            if (!TryDecodeEncodedWord(value, start, out var decoded, out var end))
            {
                result.Append(value, position, start + 2 - position);
                position = start + 2;
                previousWasEncoded = false;
                continue;
            }

            var between = value.AsSpan(position, start - position);
            if (!(previousWasEncoded && between.IsWhiteSpace()))
            {
                result.Append(between);
            }

            result.Append(decoded);
            position = end;
            previousWasEncoded = true;
        }

        return result.ToString();
    }

    private static bool TryDecodeEncodedWord(string value, int start, out string decoded, out int end)
    {
        decoded = "";
        end = 0;

        // =?charset?encoding?text?=
        var charsetEnd = value.IndexOf("?", start + 2, StringComparison.Ordinal);
        if (charsetEnd < 0 || charsetEnd + 2 >= value.Length || value[charsetEnd + 2] != '?')
        {
            return false;
        }

        var encodingChar = char.ToUpperInvariant(value[charsetEnd + 1]);
        if (encodingChar is not ('B' or 'Q'))
        {
            return false;
        }

        var textStart = charsetEnd + 3;
        var textEnd = value.IndexOf("?=", textStart, StringComparison.Ordinal);
        if (textEnd < 0)
        {
            return false;
        }

        var charset = value[(start + 2)..charsetEnd];
        var language = charset.IndexOf('*', StringComparison.Ordinal);
        if (language >= 0)
        {
            charset = charset[..language];
        }

        var text = Encoding.Latin1.GetBytes(value[textStart..textEnd]);
        var bytes = encodingChar == 'B' ? DecodeBase64(text) : DecodeQuotedPrintable(text, encodedWord: true);
        decoded = DecodeText(bytes, charset);
        end = textEnd + 2;
        return true;
    }

    /// <summary>Encodes a text as encoded words when it is not printable ASCII ([RFC 2047]), in words of at most 75 characters.</summary>
    public static string EncodeHeaderText(string text)
    {
        if (IsPrintableAscii(text) && !text.Contains("=?", StringComparison.Ordinal))
        {
            return text;
        }

        var result = new StringBuilder();
        var chunkStart = 0;
        var position = 0;
        while (position < text.Length)
        {
            // Never split a surrogate pair: each word must be a complete UTF-8 sequence
            var length = char.IsHighSurrogate(text[position]) && position + 1 < text.Length ? 2 : 1;
            var candidate = Encoding.UTF8.GetByteCount(text.AsSpan(chunkStart, position + length - chunkStart));
            if (candidate > 45 && position > chunkStart)
            {
                AppendWord(result, text.AsSpan(chunkStart, position - chunkStart));
                chunkStart = position;
            }

            position += length;
        }

        AppendWord(result, text.AsSpan(chunkStart));
        return result.ToString();

        static void AppendWord(StringBuilder builder, ReadOnlySpan<char> chunk)
        {
            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append("=?utf-8?B?").Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(chunk.ToString()))).Append("?=");
        }
    }

    public static bool IsPrintableAscii(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
        {
            if (c is < ' ' or > '~' && c != '\t')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsHex(byte c) => c is (>= (byte)'0' and <= (byte)'9') or (>= (byte)'A' and <= (byte)'F') or (>= (byte)'a' and <= (byte)'f');

    private static int HexValue(byte c) => c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10;
}
