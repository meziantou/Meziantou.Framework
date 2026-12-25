using System.Buffers;
using Meziantou.Framework.WebPlatform.Encodings;

namespace Meziantou.Framework.Html.Tool;

/// <summary>
/// The encoding of an HTML file. The bytes are decoded and encoded as the HTML parser does, not with
/// <see cref="Encoding"/>, which does not have all the encodings of the web.
/// </summary>
internal sealed class HtmlFileEncoding
{
    private readonly WebEncodingId _id;
    private readonly bool _hasByteOrderMark;
    private readonly Dictionary<Rune, bool> _encodableCharacters = [];

    public HtmlFileEncoding(WebEncodingId id, bool hasByteOrderMark)
    {
        if (id is WebEncodingId.Replacement)
            throw new HtmlToolException("The encoding of the file is not supported");

        _id = id;

        // The byte order mark is the only declaration of UTF-16 that is still valid once the file is written
        _hasByteOrderMark = hasByteOrderMark || IsUtf16;
    }

    public string Name => WebEncodingRegistry.GetName(_id);

    private bool IsUtf16 => _id is WebEncodingId.Utf16LE or WebEncodingId.Utf16BE;

    private bool IsUnicode => _id is WebEncodingId.Utf8 || IsUtf16;

    /// <summary>
    /// Returns whether the encoding can represent the character. The encoders replace some characters with a similar one (U+2212
    /// with U+FF0D, or U+00A5 with a backslash in Shift_JIS): the encoding does not represent these characters.
    /// </summary>
    public bool CanEncode(Rune rune)
    {
        if (IsUnicode || rune.Value is '\t' or '\n' or '\r' or (>= ' ' and <= '~'))
            return true;

        if (!_encodableCharacters.TryGetValue(rune, out var result))
        {
            var encoder = WebEncodingRegistry.CreateEncoder(_id);
            Span<byte> buffer = stackalloc byte[2 * WebEncoder.MaxBytesPerCodePoint];
            if (encoder.Encode(rune.Value, buffer, out var written, out _))
            {
                written += encoder.Flush(buffer[written..]);
                result = WebEncodingRegistry.CreateDecoder(_id).DecodeToString(buffer[..written]) == rune.ToString();
            }

            _encodableCharacters.Add(rune, result);
        }

        return result;
    }

    /// <summary>Returns whether the encoding can represent all the characters of the text.</summary>
    public bool CanEncode(string text)
    {
        if (IsUnicode)
            return true;

        foreach (var rune in text.EnumerateRunes())
        {
            if (!CanEncode(rune))
                return false;
        }

        return true;
    }

    /// <summary>Decodes a text. The byte order mark, if any, has priority over this encoding, as in the browsers.</summary>
    public string Decode(ReadOnlySpan<byte> bytes)
    {
        var length = WebEncodingRegistry.SniffBom(bytes, out var id);
        return WebEncodingRegistry.CreateDecoder(length > 0 ? id : _id).DecodeToString(bytes[length..]);
    }

    /// <summary>Encodes the content of the file.</summary>
    /// <exception cref="HtmlToolException">The encoding cannot represent a character.</exception>
    public byte[] Encode(string text)
    {
        if (IsUnicode)
        {
            Encoding encoding = _id is WebEncodingId.Utf8 ? new UTF8Encoding(_hasByteOrderMark) : new UnicodeEncoding(bigEndian: _id is WebEncodingId.Utf16BE, byteOrderMark: true);
            return [.. encoding.Preamble, .. encoding.GetBytes(text)];
        }

        var encoder = WebEncodingRegistry.CreateEncoder(_id);
        var output = new ArrayBufferWriter<byte>(text.Length + WebEncoder.MaxBytesPerCodePoint);
        foreach (var rune in text.EnumerateRunes())
        {
            if (!CanEncode(rune) || !encoder.Encode(rune.Value, output.GetSpan(WebEncoder.MaxBytesPerCodePoint), out var written, out _))
                throw new HtmlToolException(string.Create(CultureInfo.InvariantCulture, $"The character U+{rune.Value:X4} of a script, a style sheet or a comment cannot be represented in the encoding of the file ({Name})"));

            output.Advance(written);
        }

        output.Advance(encoder.Flush(output.GetSpan(WebEncoder.MaxBytesPerCodePoint)));
        return output.WrittenSpan.ToArray();
    }
}
