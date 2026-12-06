using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace Meziantou.Framework.Fonts.StandardFonts.Generator;

/// <summary>Writes the metrics of the standard fonts in the layout that <c>AfmStandardFontsReader</c> reads (see its remarks).</summary>
/// <remarks>
/// The layout only has what the 14 standard fonts use: a font that has something else (vertical metrics, composite
/// characters, tracks, characters without a name, a width or a bounding box, values that are not integers) is an error,
/// so that the encoded metrics are always the metrics of the AFM files.
/// </remarks>
internal static class StandardFontsEncoder
{
    // The license of the AFM files requires their modifications to be noted in the modified files (see MustRead.html)
    private const string Notice =
        "The metrics of the 14 AFM files of Core14_AFMs.zip (Adobe Systems), modified: converted from text into this binary " +
        "form by tools/Meziantou.Framework.Fonts.StandardFonts.Generator of Meziantou.Framework, with their values, comments " +
        "and copyright notices unchanged. The AFM files and MustRead.html, which states the terms of their use, are in " +
        "src/Meziantou.Framework.Fonts/Afm/StandardFonts; MustRead.html is also embedded in Meziantou.Framework.Fonts.dll.";

    public static byte[] Encode(IReadOnlyList<AfmFontMetrics> fonts)
    {
        var names = fonts.SelectMany(GetGlyphNames).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            ids.Add(name, ids.Count);
        }

        var nameBlock = new Writer();
        nameBlock.WriteUInt(names.Length);
        foreach (var name in names)
        {
            nameBlock.WriteString(name);
        }

        var fontBlocks = fonts.Select(font => EncodeFont(font, ids)).ToList();

        var output = new Writer();
        output.WriteString(Notice);
        output.WriteUInt(nameBlock.Length);
        output.WriteUInt(fontBlocks.Count);
        foreach (var block in fontBlocks)
        {
            output.WriteUInt(block.Length);
        }

        output.Write(nameBlock);
        foreach (var block in fontBlocks)
        {
            output.Write(block);
        }

        return output.ToArray();
    }

    private static IEnumerable<string> GetGlyphNames(AfmFontMetrics font)
    {
        foreach (var character in font.CharacterMetrics)
        {
            yield return character.Name ?? throw Unsupported(font, "a character has no name");
            foreach (var ligature in character.Ligatures)
            {
                yield return ligature.Successor;
                yield return ligature.Ligature;
            }
        }

        foreach (var pair in font.KerningPairs)
        {
            yield return pair.First ?? throw Unsupported(font, "a kerning pair has no name");
            yield return pair.Second ?? throw Unsupported(font, "a kerning pair has no name");
        }
    }

    private static Writer EncodeFont(AfmFontMetrics font, Dictionary<string, int> ids)
    {
        // The members the layout does not have must have the values the reader gives them
        if (font.MappingScheme is not null || font.EscChar is not null || font.CharacterCount is not null || !font.IsBaseFont || font.IsCIDFont)
            throw Unsupported(font, "it is a composite font or a CID-keyed font");

        if (font.VVector is not null || font.IsFixedV || font.MetricsSets is not 0 || font.Vertical is not null || font.VerticalKerningPairs.Count > 0)
            throw Unsupported(font, "it has metrics of writing direction 1");

        if (font.TrackKerning.Count > 0 || font.Composites.Count > 0)
            throw Unsupported(font, "it has tracks or composite characters");

        var horizontal = font.Horizontal ?? throw Unsupported(font, "it has no metrics of writing direction 0");

        var writer = new Writer();
        writer.WriteString(font.FontName ?? throw Unsupported(font, "it has no name"));
        writer.WriteString(font.FormatVersion);
        writer.WriteNullableString(font.FullName);
        writer.WriteNullableString(font.FamilyName);
        writer.WriteNullableString(font.Weight);
        writer.WriteNullableString(font.Version);
        writer.WriteNullableString(font.Notice);
        writer.WriteNullableString(font.EncodingScheme);
        writer.WriteNullableString(font.CharacterSet);
        writer.WriteUInt(font.Comments.Count);
        foreach (var comment in font.Comments)
        {
            writer.WriteString(comment);
        }

        if (font.FontBBox is { } box)
        {
            writer.WriteByte(1);
            writer.WriteNumber(box.Left);
            writer.WriteNumber(box.Bottom);
            writer.WriteNumber(box.Right);
            writer.WriteNumber(box.Top);
        }
        else
        {
            writer.WriteByte(0);
        }

        writer.WriteNumber(font.CapHeight);
        writer.WriteNumber(font.XHeight);
        writer.WriteNumber(font.Ascender);
        writer.WriteNumber(font.Descender);
        writer.WriteNumber(font.StdHW);
        writer.WriteNumber(font.StdVW);
        writer.WriteNumber(horizontal.UnderlinePosition);
        writer.WriteNumber(horizontal.UnderlineThickness);
        writer.WriteNumber(horizontal.ItalicAngle);
        if (horizontal.CharWidth is { } charWidth)
        {
            writer.WriteByte(1);
            writer.WriteNumber(charWidth.X);
            writer.WriteNumber(charWidth.Y);
        }
        else
        {
            writer.WriteByte(0);
        }

        writer.WriteByte(horizontal.IsFixedPitch ? (byte)1 : (byte)0);

        // The characters, a column per value: the values of a column are alike, which Deflate compresses better
        var characters = font.CharacterMetrics;
        writer.WriteUInt(characters.Count);
        var previousCode = -1;
        foreach (var character in characters)
        {
            writer.WriteInt(character.Code - previousCode);
            previousCode = character.Code;
        }

        foreach (var character in characters)
        {
            writer.WriteUInt(ids[character.Name!]);
        }

        foreach (var character in characters)
        {
            if (character.VerticalWidth is not null || character.VVector is not null)
                throw Unsupported(font, $"the character '{character.Name}' has metrics of writing direction 1");

            if (character.Width is not { Y: 0 } width)
                throw Unsupported(font, $"the character '{character.Name}' has no width or a width with a vertical component");

            writer.WriteInt(ToInteger(width.X));
        }

        for (var side = 0; side < 4; side++)
        {
            foreach (var character in characters)
            {
                var bounds = character.BoundingBox ?? throw Unsupported(font, $"the character '{character.Name}' has no bounding box");
                writer.WriteInt(ToInteger(side switch
                {
                    0 => bounds.Left,
                    1 => bounds.Bottom,
                    2 => bounds.Right,
                    _ => bounds.Top,
                }));
            }
        }

        foreach (var character in characters)
        {
            writer.WriteUInt(character.Ligatures.Count);
            foreach (var ligature in character.Ligatures)
            {
                writer.WriteUInt(ids[ligature.Successor]);
                writer.WriteUInt(ids[ligature.Ligature]);
            }
        }

        // The kerning pairs, in the order of the file, grouped by runs of the same first character: the second
        // characters of a run are sorted, so their identifiers are written as differences.
        var pairs = font.KerningPairs;
        writer.WriteUInt(pairs.Count);
        var previousFirst = 0;
        for (var start = 0; start < pairs.Count;)
        {
            var end = start + 1;
            while (end < pairs.Count && pairs[end].First == pairs[start].First)
            {
                end++;
            }

            var first = ids[pairs[start].First!];
            writer.WriteInt(first - previousFirst);
            previousFirst = first;
            writer.WriteUInt(end - start);
            var previousSecond = 0;
            for (var i = start; i < end; i++)
            {
                var second = ids[pairs[i].Second!];
                writer.WriteInt(second - previousSecond);
                previousSecond = second;
            }

            for (var i = start; i < end; i++)
            {
                if (pairs[i].Y is not 0)
                    throw Unsupported(font, "a kerning pair has a vertical component");

                writer.WriteInt(ToInteger(pairs[i].X));
            }

            start = end;
        }

        return writer;

        int ToInteger(double value)
        {
            if (value is < int.MinValue or > int.MaxValue || BitConverter.DoubleToInt64Bits(value) != BitConverter.DoubleToInt64Bits((int)value))
                throw Unsupported(font, $"the value {value} is not an integer");

            return (int)value;
        }
    }

    private static InvalidOperationException Unsupported(AfmFontMetrics font, string reason) => new($"The layout of the standard fonts cannot encode '{font.FontName}': {reason}");

    private sealed class Writer
    {
        private readonly ArrayBufferWriter<byte> _buffer = new();

        public int Length => _buffer.WrittenCount;

        public void WriteByte(byte value) => _buffer.Write([value]);

        public void Write(Writer other) => _buffer.Write(other._buffer.WrittenSpan);

        // LEB128: 7 bits per byte, the least significant first, the high bit set on every byte but the last
        public void WriteUInt(int value)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            WriteVarUInt32((uint)value);
        }

        // ZigZag: 0, -1, 1, -2, ... are 0, 1, 2, 3, ...
        public void WriteInt(int value) => WriteVarUInt32(((uint)value << 1) ^ (uint)(value >> 31));

        private void WriteVarUInt32(uint value)
        {
            while (value >= 0x80)
            {
                WriteByte((byte)(value | 0x80));
                value >>= 7;
            }

            WriteByte((byte)value);
        }

        public void WriteString(string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            WriteUInt(bytes.Length);
            _buffer.Write(bytes);
        }

        public void WriteNullableString(string? value)
        {
            if (value is null)
            {
                WriteUInt(0);
                return;
            }

            var bytes = Encoding.UTF8.GetBytes(value);
            WriteUInt(bytes.Length + 1);
            _buffer.Write(bytes);
        }

        // 0: no value; 1: an integer (ZigZag); 2: any other value (IEEE 754 double, little endian)
        public void WriteNumber(double? value)
        {
            if (value is not { } number)
            {
                WriteByte(0);
            }
            else if (number is >= -1_000_000_000 and <= 1_000_000_000 && BitConverter.DoubleToInt64Bits(number) == BitConverter.DoubleToInt64Bits((int)number))
            {
                WriteByte(1);
                WriteInt((int)number);
            }
            else
            {
                WriteByte(2);
                Span<byte> bytes = stackalloc byte[8];
                BinaryPrimitives.WriteDoubleLittleEndian(bytes, number);
                _buffer.Write(bytes);
            }
        }

        public byte[] ToArray() => _buffer.WrittenSpan.ToArray();
    }
}
