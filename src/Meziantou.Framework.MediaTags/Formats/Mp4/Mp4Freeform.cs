using System.Buffers.Binary;

namespace Meziantou.Framework.MediaTags.Formats.Mp4;

/// <summary>Reads the content of a freeform (<c>----</c>) item.</summary>
internal static class Mp4Freeform
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly UnicodeEncoding StrictUtf16 = new(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Gets whether an item is kept as a native field: it is well-formed, but it is not a text with a name. The other well-formed
    /// items are custom fields or properties.
    /// </summary>
    public static bool IsNative(ReadOnlySpan<byte> content)
    {
        ReadOnlySpan<byte> mean = default, name = default, data = default;
        int meanCount = 0, nameCount = 0, dataCount = 0;
        while (!content.IsEmpty)
        {
            if (content.Length < 8)
                return false;

            var size = BinaryPrimitives.ReadUInt32BigEndian(content);
            if (size < 8 || size > (uint)content.Length)
                return false;

            var payload = content[8..(int)size];
            var type = content[4..8];
            if (type.SequenceEqual("mean"u8))
            {
                mean = payload;
                meanCount++;
            }
            else if (type.SequenceEqual("name"u8))
            {
                name = payload;
                nameCount++;
            }
            else if (type.SequenceEqual("data"u8))
            {
                if (dataCount++ == 0)
                    data = payload;
            }
            else
            {
                return false;
            }

            content = content[(int)size..];
        }

        return meanCount != 1 || nameCount != 1 || dataCount == 0 || !IsText(mean) || !IsNamed(name) || !IsTextData(data);
    }

    private static bool IsNamed(ReadOnlySpan<byte> payload) => IsText(payload) && payload[4..].ContainsAnyExcept((byte)0);

    private static bool IsText(ReadOnlySpan<byte> payload) => payload.Length >= 4 && TryDecode(StrictUtf8, payload[4..], out _);

    private static bool IsTextData(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 8)
            return false;

        var value = payload[8..];
        string? text;
        switch (BinaryPrimitives.ReadUInt32BigEndian(payload))
        {
            // Some taggers write text without its type. Binary data rarely is text without control characters.
            case 0:
                if (!TryDecode(StrictUtf8, value, out text) || text.AsSpan().TrimEnd('\0').Contains('\0'))
                    return false;

                break;

            case 1:
                if (!TryDecode(StrictUtf8, value, out text))
                    return false;

                break;

            case 2:
                if (!TryDecode(StrictUtf16, value, out text))
                    return false;

                break;

            default:
                return false;
        }

        // An empty text is not written, so it could not be a custom field.
        return text.AsSpan().TrimEnd('\0').Length > 0;
    }

    private static bool TryDecode(Encoding encoding, ReadOnlySpan<byte> bytes, [NotNullWhen(true)] out string? text)
    {
        try
        {
            text = encoding.GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            text = null;
            return false;
        }
    }
}
