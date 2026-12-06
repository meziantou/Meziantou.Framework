using System.Buffers;

namespace Meziantou.Framework.JavaScriptEngine.Intl.Data;

/// <summary>The encoding of the strings of a data chunk (<see cref="CldrTreeChunk"/>).</summary>
internal enum CldrStringEncoding
{
    /// <summary>UTF-8.</summary>
    Utf8,

    /// <summary>
    /// The code points as differences, for long texts of non-ASCII characters close to each other, such as the collation
    /// rules of Chinese (lists of ideographs in pinyin or stroke order), which Deflate compresses about 3 times better
    /// than UTF-8. See <see cref="CldrCodePointDeltas"/>.
    /// </summary>
    CodePointDeltas,
}

/// <summary>
/// Encodes the code points of a string as differences: an ASCII code point is a byte (0-0x7F); any other one is the
/// difference to the previous non-ASCII code point of the string (0 at the start), zigzag-encoded:
/// <code>
/// 1 more:1 low6:6  [LEB128 of the next bits, when more = 1]
/// </code>
/// </summary>
internal static class CldrCodePointDeltas
{
    public static string Decode(ReadOnlySpan<byte> data)
    {
        // The first pass validates the data and counts the UTF-16 code units, so that the decoding does not need a buffer
        var length = Decode(data, destination: []);
        return string.Create(length, data, static (destination, data) => Decode(data, destination));
    }

    // Decodes the data into the destination, or only counts the UTF-16 code units when the destination is empty
    private static int Decode(ReadOnlySpan<byte> data, Span<char> destination)
    {
        var write = !destination.IsEmpty;
        var length = 0;
        long previous = 0;
        var index = 0;
        while (index < data.Length)
        {
            int value = data[index++];
            if (value < 0x80)
            {
                if (write)
                {
                    destination[length] = (char)value;
                }

                length++;
                continue;
            }

            var zigzag = (ulong)(value & 0x3F);
            if ((value & 0x40) != 0)
            {
                var shift = 6;
                while (true)
                {
                    if (index >= data.Length || shift > 27)
                        throw new InvalidDataException("A string of the CLDR data file is invalid");

                    var next = data[index++];
                    zigzag |= (ulong)(next & 0x7F) << shift;
                    if ((next & 0x80) == 0)
                        break;

                    shift += 7;
                }
            }

            var codePoint = previous + ((long)(zigzag >> 1) ^ -(long)(zigzag & 1));
            if (codePoint is < 0x80 or > 0x10FFFF or (>= 0xD800 and <= 0xDFFF))
                throw new InvalidDataException("A string of the CLDR data file is invalid");

            previous = codePoint;
            if (write)
            {
                length += new Rune((int)codePoint).EncodeToUtf16(destination[length..]);
            }
            else
            {
                length += codePoint > 0xFFFF ? 2 : 1;
            }
        }

        return length;
    }

    /// <summary>Encodes a string, which must not contain a lone surrogate.</summary>
    public static byte[] Encode(string value)
    {
        var output = new ArrayBufferWriter<byte>(Math.Max(value.Length, 1));
        var previous = 0;
        var index = 0;
        while (index < value.Length)
        {
            if (Rune.DecodeFromUtf16(value.AsSpan(index), out var rune, out var consumed) != OperationStatus.Done)
                throw new ArgumentException("The string contains a lone surrogate", nameof(value));

            index += consumed;
            if (rune.Value < 0x80)
            {
                output.Write([(byte)rune.Value]);
                continue;
            }

            var delta = (long)rune.Value - previous;
            var zigzag = (ulong)((delta << 1) ^ (delta >> 63));
            previous = rune.Value;
            if (zigzag < 0x40)
            {
                output.Write([(byte)(0x80 | zigzag)]);
                continue;
            }

            output.Write([(byte)(0xC0 | (zigzag & 0x3F))]);
            zigzag >>= 6;
            while (zigzag >= 0x80)
            {
                output.Write([(byte)(zigzag | 0x80)]);
                zigzag >>= 7;
            }

            output.Write([(byte)zigzag]);
        }

        return output.WrittenSpan.ToArray();
    }
}
