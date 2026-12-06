using System.Buffers.Binary;
using System.Text;

namespace Meziantou.Framework.Fonts;

/// <summary>
/// Reads the metrics of a standard font from <c>Afm/StandardFonts.bin</c>, which
/// <c>tools/Meziantou.Framework.Fonts.StandardFonts.Generator</c> writes from the AFM files of <c>Afm/StandardFonts</c>.
/// </summary>
/// <remarks>
/// <para>
/// The integers are LEB128 (7 bits per byte, the least significant first), the signed ones ZigZag-encoded; a string is
/// its length in bytes and its UTF-8 bytes, a nullable string its length plus one (0 for none). A number is a byte, 0 for
/// none, 1 for an integer that follows (signed), 2 for an IEEE 754 double that follows (8 bytes, little endian).
/// </para>
/// <para>
/// The file is a notice (string), the length of the block of names, the number of fonts and the length of the block of
/// each font, then the blocks. The block of names has the number of names and the names (strings), sorted ordinally: the
/// glyph names of every font are indexes in this list. The block of a font, in the order of
/// <see cref="AfmFontMetrics.StandardFontNames"/>, has: the font name and the format version (strings); the full name,
/// the family name, the weight, the version, the notice, the encoding scheme and the character set (nullable strings);
/// the number of comments and the comments; the bounding box (a byte, 1 when the four numbers follow); the cap height,
/// the x-height, the ascender, the descender, StdHW, StdVW, the underline position, the underline thickness and the
/// italic angle (numbers); CharWidth (a byte, 1 when the two numbers follow); IsFixedPitch (a byte). Then the number of
/// characters and a column per value of the characters: the code (the difference with the previous code, the first
/// with -1), the name, the width, the left, bottom, right and top of the bounding box (signed integers, names
/// unsigned), and the ligatures (the number, then the name of each successor and ligature). Then the number of kerning
/// pairs and the runs of pairs with the same first character: the first name (the difference with the first name of
/// the previous run), the number of pairs, the second names (each the difference with the previous one of the run, the
/// first with 0), and the horizontal amounts.
/// </para>
/// <para>
/// The data is the library's own resource, which a test compares with the AFM files: it is not validated beyond what
/// reading it needs.
/// </para>
/// </remarks>
internal static class AfmStandardFontsReader
{
    public static AfmFontMetrics Read(Stream stream, int index)
    {
        // The header is read from the stream, then the names and the block of the font only
        SkipBytes(stream, ReadUInt(stream)); // The notice
        var namesLength = ReadUInt(stream);
        var fontCount = ReadUInt(stream);
        if ((uint)index >= (uint)fontCount)
            throw new InvalidOperationException("The resource of the standard fonts has no font " + index.ToString(System.Globalization.CultureInfo.InvariantCulture));

        var fontOffset = namesLength;
        var fontLength = 0;
        for (var i = 0; i < fontCount; i++)
        {
            var length = ReadUInt(stream);
            if (i < index)
            {
                fontOffset += length;
            }
            else if (i == index)
            {
                fontLength = length;
            }
        }

        var names = ReadBytes(stream, namesLength);
        SkipBytes(stream, fontOffset - namesLength);
        var font = ReadBytes(stream, fontLength);
        return new FontReader(names, font).Read();
    }

    private static int ReadUInt(Stream stream)
    {
        var result = 0u;
        for (var shift = 0; ; shift += 7)
        {
            var value = stream.ReadByte();
            if (value < 0)
                throw new EndOfStreamException();

            result |= (uint)(value & 0x7F) << shift;
            if (value < 0x80)
                return checked((int)result);
        }
    }

    private static byte[] ReadBytes(Stream stream, int length)
    {
        var result = new byte[length];
        stream.ReadExactly(result);
        return result;
    }

    private static void SkipBytes(Stream stream, int length) => stream.Seek(length, SeekOrigin.Current);

    private readonly ref struct FontReader
    {
        private readonly ReadOnlySpan<byte> _names;
        private readonly int[] _nameOffsets;
        private readonly string?[] _nameCache;
        private readonly ReadOnlySpan<byte> _data;

        public FontReader(byte[] names, byte[] font)
        {
            // The offset of each name in the block of names; a name becomes a string the first time the font uses it,
            // and the characters, the ligatures and the kerning pairs of the font share that string.
            var reader = new SpanReader(names);
            var count = reader.ReadUInt();
            _nameOffsets = new int[count];
            for (var i = 0; i < count; i++)
            {
                _nameOffsets[i] = names.Length - reader.Remaining;
                reader.Skip(reader.ReadUInt());
            }

            _names = names;
            _nameCache = new string?[count];
            _data = font;
        }

        public AfmFontMetrics Read()
        {
            var reader = new SpanReader(_data);
            var fontName = reader.ReadString();
            var formatVersion = reader.ReadString();
            var fullName = reader.ReadNullableString();
            var familyName = reader.ReadNullableString();
            var weight = reader.ReadNullableString();
            var version = reader.ReadNullableString();
            var notice = reader.ReadNullableString();
            var encodingScheme = reader.ReadNullableString();
            var characterSet = reader.ReadNullableString();
            var comments = new string[reader.ReadUInt()];
            for (var i = 0; i < comments.Length; i++)
            {
                comments[i] = reader.ReadString();
            }

            AfmBox? fontBBox = reader.ReadByte() is 0 ? null : new AfmBox(reader.ReadNumber()!.Value, reader.ReadNumber()!.Value, reader.ReadNumber()!.Value, reader.ReadNumber()!.Value);
            var capHeight = reader.ReadNumber();
            var xHeight = reader.ReadNumber();
            var ascender = reader.ReadNumber();
            var descender = reader.ReadNumber();
            var stdHW = reader.ReadNumber();
            var stdVW = reader.ReadNumber();
            var underlinePosition = reader.ReadNumber();
            var underlineThickness = reader.ReadNumber();
            var italicAngle = reader.ReadNumber();
            AfmVector? charWidth = reader.ReadByte() is 0 ? null : new AfmVector(reader.ReadNumber()!.Value, reader.ReadNumber()!.Value);
            var isFixedPitch = reader.ReadByte() is not 0;

            var count = reader.ReadUInt();
            var codes = new int[count];
            var code = -1;
            for (var i = 0; i < count; i++)
            {
                code += reader.ReadInt();
                codes[i] = code;
            }

            var names = new string[count];
            for (var i = 0; i < count; i++)
            {
                names[i] = GetName(reader.ReadUInt());
            }

            var widths = new int[count];
            for (var i = 0; i < count; i++)
            {
                widths[i] = reader.ReadInt();
            }

            // The four sides of the bounding boxes, one after the other
            var bounds = new int[count * 4];
            for (var i = 0; i < bounds.Length; i++)
            {
                bounds[i] = reader.ReadInt();
            }

            var characters = new AfmCharacterMetrics[count];
            for (var i = 0; i < count; i++)
            {
                var ligatures = new AfmLigature[reader.ReadUInt()];
                for (var j = 0; j < ligatures.Length; j++)
                {
                    ligatures[j] = new AfmLigature(GetName(reader.ReadUInt()), GetName(reader.ReadUInt()));
                }

                var box = new AfmBox(bounds[i], bounds[count + i], bounds[(2 * count) + i], bounds[(3 * count) + i]);
                characters[i] = new AfmCharacterMetrics(codes[i], names[i], new AfmVector(widths[i], 0), verticalWidth: null, vVector: null, box, ligatures);
            }

            var pairs = new AfmKerningPair[reader.ReadUInt()];
            var first = 0;
            for (var start = 0; start < pairs.Length;)
            {
                first += reader.ReadInt();
                var firstName = GetName(first);
                var end = start + reader.ReadUInt();
                var second = 0;
                for (var i = start; i < end; i++)
                {
                    second += reader.ReadInt();
                    pairs[i] = new AfmKerningPair(firstName, GetName(second), FirstCode: null, SecondCode: null, X: 0, Y: 0);
                }

                for (var i = start; i < end; i++)
                {
                    pairs[i] = pairs[i] with { X = reader.ReadInt() };
                }

                start = end;
            }

            return new AfmFontMetrics(formatVersion, characters, pairs, verticalKerningPairs: [])
            {
                FontName = fontName,
                FullName = fullName,
                FamilyName = familyName,
                Weight = weight,
                Version = version,
                Notice = notice,
                EncodingScheme = encodingScheme,
                CharacterSet = characterSet,
                Comments = comments,
                FontBBox = fontBBox,
                CapHeight = capHeight,
                XHeight = xHeight,
                Ascender = ascender,
                Descender = descender,
                StdHW = stdHW,
                StdVW = stdVW,
                Horizontal = new AfmWritingDirection(underlinePosition, underlineThickness, italicAngle, charWidth, isFixedPitch),
            };
        }

        private string GetName(int id)
        {
            if (_nameCache[id] is { } name)
                return name;

            var reader = new SpanReader(_names[_nameOffsets[id]..]);
            return _nameCache[id] = reader.ReadString();
        }
    }

    private ref struct SpanReader(ReadOnlySpan<byte> data)
    {
        private ReadOnlySpan<byte> _data = data;

        public readonly int Remaining => _data.Length;

        public byte ReadByte()
        {
            var value = _data[0];
            _data = _data[1..];
            return value;
        }

        public void Skip(int length) => _data = _data[length..];

        public int ReadUInt() => checked((int)ReadVarUInt32());

        public int ReadInt()
        {
            var value = ReadVarUInt32();
            return (int)(value >> 1) ^ -(int)(value & 1);
        }

        public string ReadString()
        {
            var length = ReadUInt();
            var value = Encoding.UTF8.GetString(_data[..length]);
            _data = _data[length..];
            return value;
        }

        public string? ReadNullableString()
        {
            var length = ReadUInt();
            if (length is 0)
                return null;

            var value = Encoding.UTF8.GetString(_data[..(length - 1)]);
            _data = _data[(length - 1)..];
            return value;
        }

        public double? ReadNumber()
        {
            switch (ReadByte())
            {
                case 0:
                    return null;

                case 1:
                    return ReadInt();

                default:
                    var value = BinaryPrimitives.ReadDoubleLittleEndian(_data);
                    _data = _data[8..];
                    return value;
            }
        }

        private uint ReadVarUInt32()
        {
            var result = 0u;
            for (var shift = 0; ; shift += 7)
            {
                var value = ReadByte();
                result |= (uint)(value & 0x7F) << shift;
                if (value < 0x80)
                    return result;
            }
        }
    }
}
