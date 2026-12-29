using System.Buffers;
using System.Buffers.Text;
using System.Text;

namespace Meziantou.Framework.Email.Internals;

/// <summary>The encodings of MIME: base64 and quoted-printable ([RFC 2045] 6), encoded words ([RFC 2047]) and charsets.</summary>
internal static class MimeEncoding
{
    /// <summary>The length above which a text without a space is encoded or split: a line must not have more than 998 characters ([RFC 5322] 2.1.1), the name of the header included.</summary>
    public const int MaxUnbrokenLength = 900;

    private const string HexDigits = "0123456789ABCDEF";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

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
            return Utf8;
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

    /// <summary>
    /// Decodes text: with the charset when it is known, as UTF-8 when the bytes are valid UTF-8, as Latin-1 otherwise. A text
    /// declared as UTF-8 with a few invalid bytes, such as a text cut in the middle of a character, is decoded as UTF-8 with
    /// replacement characters.
    /// </summary>
    public static string DecodeText(ReadOnlySpan<byte> bytes, string? charset)
    {
        var encoding = GetCharset(charset);
        if (encoding is not null and not UTF8Encoding)
        {
            return encoding.GetString(bytes);
        }

        if (System.Text.Unicode.Utf8.IsValid(bytes) || (encoding is not null && IsMostlyUtf8(bytes)))
        {
            return Utf8.GetString(bytes);
        }

        return Encoding.Latin1.GetString(bytes);
    }

    /// <summary>Returns whether a text has at least as many valid as invalid UTF-8 sequences, not counting the ASCII characters: a text in Latin-1 has almost no valid sequence.</summary>
    private static bool IsMostlyUtf8(ReadOnlySpan<byte> bytes)
    {
        var valid = 0;
        var invalid = 0;
        while (true)
        {
            var start = bytes.IndexOfAnyExceptInRange((byte)0, (byte)0x7F);
            if (start < 0)
            {
                return valid > 0 && valid >= invalid;
            }

            bytes = bytes[start..];
            if (Rune.DecodeFromUtf8(bytes, out _, out var consumed) == OperationStatus.Done)
            {
                valid++;
            }
            else
            {
                invalid++;
            }

            bytes = bytes[consumed..];
        }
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
            return buffer.AsSpan(0, DecodeBase64To(data, buffer)).ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Decodes a text in base64: <see cref="DecodeText"/> of the bytes <see cref="DecodeBase64"/> returns.</summary>
    public static string DecodeBase64Text(ReadOnlySpan<byte> data, string? charset)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(GetMaxDecodedBase64Length(data.Length));
        try
        {
            return DecodeText(buffer.AsSpan(0, DecodeBase64To(data, buffer)), charset);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Decodes base64 to a buffer of at least <see cref="GetMaxDecodedBase64Length"/> bytes, and returns the number of bytes written.</summary>
    private static int DecodeBase64To(ReadOnlySpan<byte> data, Span<byte> output) => TryDecodeBase64Lines(data, output, out var length) ? length : DecodeBase64Lenient(data, output);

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
            return buffer.AsSpan(0, DecodeQuotedPrintableTo(data, buffer, encodedWord)).ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Decodes a text in quoted-printable: <see cref="DecodeText"/> of the bytes <see cref="DecodeQuotedPrintable"/> returns.</summary>
    public static string DecodeQuotedPrintableText(ReadOnlySpan<byte> data, string? charset)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(data.Length);
        try
        {
            return DecodeText(buffer.AsSpan(0, DecodeQuotedPrintableTo(data, buffer, encodedWord: false)), charset);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Decodes quoted-printable to a buffer that is at least as long as the data, and returns the number of bytes written.</summary>
    private static int DecodeQuotedPrintableTo(ReadOnlySpan<byte> data, Span<byte> destination, bool encodedWord)
    {
        var output = destination[..data.Length];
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

        return length;
    }

    /// <summary>Encodes quoted-printable with lines of at most 76 characters.</summary>
    /// <param name="data">The content.</param>
    /// <param name="keepLineFeeds"><see langword="true"/> to encode a lone LF, so that it is decoded as it is; <see langword="false"/> to write it as the line break of a text, CRLF.</param>
    public static byte[] EncodeQuotedPrintable(ReadOnlySpan<byte> data, bool keepLineFeeds = false)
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

                if (c == '\n' && !keepLineFeeds)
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

    /// <summary>
    /// Decodes the encoded words of a header value ([RFC 2047]). Whitespace between two encoded words is removed, and a character
    /// split between two adjacent words of the same charset is decoded.
    /// </summary>
    public static string DecodeHeaderValue(string value)
    {
        // An encoded word that starts after the last "?=" does not end: it is not searched, so that many of them take a linear time
        var lastEnd = value.LastIndexOf("?=", StringComparison.Ordinal);
        if (lastEnd < 0 || !value.Contains("=?", StringComparison.Ordinal))
        {
            return value;
        }

        // A word has fewer bytes than its text has characters: the bytes of all the words fit, then the text of the current one
        var buffer = ArrayPool<byte>.Shared.Rent(2 * (value.Length + 3));
        try
        {
            return DecodeEncodedWords(value, lastEnd, buffer);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static string DecodeEncodedWords(string value, int lastEnd, Span<byte> buffer)
    {
        var words = new EncodedWordDecoder(buffer[..(value.Length + 3)], buffer[(value.Length + 3)..]);
        var position = 0;
        var previousWasEncoded = false;
        while (position < value.Length)
        {
            var start = value.IndexOf("=?", position, StringComparison.Ordinal);
            if (start < 0)
            {
                break;
            }

            if (!TryReadEncodedWord(value, start, lastEnd, out var charset, out var text, out var isBase64, out var end))
            {
                words.AddText(value.AsSpan(position, start + 2 - position));
                position = start + 2;
                previousWasEncoded = false;
                continue;
            }

            var between = value.AsSpan(position, start - position);
            if (!(previousWasEncoded && between.IsWhiteSpace()))
            {
                words.AddText(between);
            }

            words.AddWord(charset, text, isBase64);
            position = end;
            previousWasEncoded = true;
        }

        words.AddText(value.AsSpan(position));
        return words.GetResult();
    }

    private static bool TryReadEncodedWord(string value, int start, int lastEnd, out ReadOnlySpan<char> charset, out ReadOnlySpan<char> text, out bool isBase64, out int end)
    {
        charset = default;
        text = default;
        isBase64 = false;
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
        if (textStart > lastEnd)
        {
            return false;
        }

        var textEnd = value.IndexOf("?=", textStart, StringComparison.Ordinal);
        charset = value.AsSpan((start + 2)..charsetEnd);
        var language = charset.IndexOf('*');
        if (language >= 0)
        {
            charset = charset[..language];
        }

        text = value.AsSpan(textStart..textEnd);
        isBase64 = encodingChar == 'B';
        end = textEnd + 2;
        return true;
    }

    /// <summary>Returns the number of bytes at the end of a text that are the start of a UTF-8 character without its end.</summary>
    private static int GetIncompleteUtf8Length(ReadOnlySpan<byte> bytes) =>
        Rune.DecodeLastFromUtf8(bytes, out _, out var consumed) == OperationStatus.NeedMoreData ? consumed : 0;

    /// <summary>
    /// Decodes adjacent encoded words. Some senders cut the bytes of a text rather than its characters ([RFC 2047] 5 does not
    /// allow it): the bytes of the words of the same charset are joined. In UTF-8, a word is joined to the previous one only when
    /// it completes its last character, so that an invalid word does not change how the others are decoded.
    /// </summary>
    private ref struct EncodedWordDecoder(Span<byte> bytes, Span<byte> encodedText)
    {
        // The bytes of all the words, one after the other: the ones from _start to _end are not in the result yet
        private readonly Span<byte> _bytes = bytes;
        private readonly Span<byte> _encodedText = encodedText;
        private int _start;
        private int _end;
        private string _charset = "";
        private bool _isUtf8 = true;
        private int _incompleteLength;

        // The result: a string until there is something to append to it
        private string _result = "";
        private StringBuilder? _builder;

        public void AddWord(ReadOnlySpan<char> charset, ReadOnlySpan<char> text, bool isBase64)
        {
            if (!charset.SequenceEqual(_charset))
            {
                if (!charset.Equals(_charset, StringComparison.OrdinalIgnoreCase))
                {
                    Flush();
                }

                _charset = MimeTokenizer.GetTokenString(charset);
                _isUtf8 = GetCharset(_charset) is null or UTF8Encoding;
            }

            var encoded = _encodedText[..Encoding.Latin1.GetBytes(text, _encodedText)];
            var wordStart = _end;
            var word = _bytes[wordStart..];
            word = word[..(isBase64 ? DecodeBase64To(encoded, word) : DecodeQuotedPrintableTo(encoded, word, encodedWord: true))];
            if (!_isUtf8)
            {
                _end += word.Length;
                return;
            }

            if (_start < _end)
            {
                var joined = _bytes[(_end - _incompleteLength)..(_end + word.Length)];
                var incompleteLength = GetIncompleteUtf8Length(joined);
                if (System.Text.Unicode.Utf8.IsValid(joined[..^incompleteLength]))
                {
                    _end += word.Length;
                    _incompleteLength = incompleteLength;
                    if (incompleteLength == 0)
                    {
                        Flush();
                    }

                    return;
                }

                Flush();
            }

            _incompleteLength = GetIncompleteUtf8Length(word);
            _end += word.Length;
            if (_incompleteLength == 0 || !System.Text.Unicode.Utf8.IsValid(word[..^_incompleteLength]))
            {
                Flush();
            }
        }

        /// <summary>Adds a text that is not encoded.</summary>
        public void AddText(ReadOnlySpan<char> text)
        {
            Flush();
            if (!text.IsEmpty)
            {
                (_builder ??= new StringBuilder(_result)).Append(text);
            }
        }

        public string GetResult()
        {
            Flush();
            return _builder?.ToString() ?? _result;
        }

        private void Flush()
        {
            if (_start < _end)
            {
                var text = DecodeText(_bytes[_start.._end], _charset);
                _start = _end;
                if (_builder is null && _result.Length == 0)
                {
                    _result = text;
                }
                else
                {
                    (_builder ??= new StringBuilder(_result)).Append(text);
                }
            }

            _incompleteLength = 0;
        }
    }

    /// <summary>Returns whether a text must be written as encoded words: it is not printable ASCII, it contains the start of an encoded word, or it has a word that does not fit on a line.</summary>
    public static bool NeedsEncodedWords(string text) => !IsPrintableAscii(text) || text.Contains("=?", StringComparison.Ordinal) || HasLongWord(text);

    /// <summary>Returns whether a text has more characters without a space, where a line can be folded, than a line can have.</summary>
    public static bool HasLongWord(ReadOnlySpan<char> text)
    {
        while (text.Length > MaxUnbrokenLength)
        {
            var space = text.IndexOf(' ');
            if (space < 0 || space > MaxUnbrokenLength)
            {
                return true;
            }

            text = text[(space + 1)..];
        }

        return false;
    }

    /// <summary>Encodes a text as encoded words when it needs it ([RFC 2047]), in words of at most 75 characters.</summary>
    public static string EncodeHeaderText(string text)
    {
        if (!NeedsEncodedWords(text))
        {
            return text;
        }

        var result = new StringBuilder();
        var chunkStart = 0;
        var position = 0;
        while (position < text.Length)
        {
            // Never split a surrogate pair: each word must be a complete UTF-8 sequence
            var length = position + 1 < text.Length && char.IsSurrogatePair(text[position], text[position + 1]) ? 2 : 1;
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
