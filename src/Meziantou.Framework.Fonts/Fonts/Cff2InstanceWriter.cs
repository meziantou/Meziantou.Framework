using System.Buffers.Binary;
using System.Text;

namespace Meziantou.Framework.Fonts;

/// <summary>
/// Writes the glyphs of a font with <c>CFF2</c> outlines, or of an instance of it, as a CID-keyed <c>CFF</c> table whose
/// CIDs are the glyph identifiers (Adobe Technical Notes #5176 and #5177).
/// </summary>
/// <remarks>
/// The charstrings are written from the decoded outlines, blended for the instance, with the precision of the format
/// (16.16): they have no subroutine and no hint. A charstring of <c>CFF2</c> has no width: the one of the glyph is
/// written. A glyph that is malformed is empty, as it is not drawn when its outline is decoded. The operations of each
/// glyph are charged to its own <see cref="GlyphBudget"/> and to the budget of the whole font
/// (<see cref="GlyfInstanceWriter.CreateFontBudget"/>), which throws when it is exceeded.
/// </remarks>
internal static class Cff2InstanceWriter
{
    private const int Escape = CffDictReader.Escape;
    private const int FontBoxOperator = 5;
    private const int CharsetOperator = 15;
    private const int CharStringsOperator = 17;
    private const int PrivateOperator = 18;
    private const int NominalWidthOperator = 21;
    private const int FontMatrixOperator = Escape + 7;
    private const int RosOperator = Escape + 30;
    private const int CidCountOperator = Escape + 34;
    private const int FdArrayOperator = Escape + 36;
    private const int FdSelectOperator = Escape + 37;

    // The first identifier of the strings of a font: the 391 standard strings come before (Appendix A)
    private const int FirstCustomString = 391;

    private const byte EndChar = 14;

    /// <exception cref="FontResourceLimitException">The glyphs exceed <see cref="FontResourceLimits.MaxFontBytes"/>, the allocation limit or the complexity limit of the font.</exception>
    public static byte[] Write(FontFace face, SortedSet<int> glyphs, string fontName)
    {
        var glyphCount = face.GlyphCount;
        using var charStrings = new CharStringIndex(glyphCount);
        var box = WriteCharStrings(face, glyphs, charStrings, out var nominalWidth);

        // charset: glyph i has the CID i (format 2, one range from CID 1)
        byte[] charset = [0];
        if (glyphCount > 1)
        {
            charset = [2, 0, 1, 0, 0];
            BinaryPrimitives.WriteUInt16BigEndian(charset.AsSpan(3), (ushort)(glyphCount - 2));
        }

        // Format 3 with one range: every glyph uses the font DICT 0
        byte[] fdSelect = [3, 0, 1, 0, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt16BigEndian(fdSelect.AsSpan(6), (ushort)glyphCount);

        var nameIndex = CffSubsetWriter.WriteIndex([Encoding.ASCII.GetBytes(fontName)]);
        var stringIndex = CffSubsetWriter.WriteIndex([Encoding.ASCII.GetBytes("Adobe"), Encoding.ASCII.GetBytes("Identity")]);
        var globalSubroutines = CffSubsetWriter.WriteIndex([]);

        var privateDict = new List<byte>();
        CffSubsetWriter.WriteEntries(privateDict, [(NominalWidthOperator, [nominalWidth])]);

        var topEntries = new List<(int Operator, double[] Operands)> { (RosOperator, [FirstCustomString, FirstCustomString + 1, 0]) };
        if (face.UnitsPerEm != 1000)
        {
            topEntries.Add((FontMatrixOperator, [1d / face.UnitsPerEm, 0, 0, 1d / face.UnitsPerEm, 0, 0]));
        }

        topEntries.Add((FontBoxOperator, box));
        topEntries.Add((CidCountOperator, [glyphCount]));

        // Every position is written on five bytes: the lengths do not change when the positions are known
        byte[] BuildTopDict(int charsetOffset, int fdSelectOffset, int charStringsOffset, int fdArrayOffset)
        {
            var dict = new List<byte>();
            CffSubsetWriter.WriteEntries(dict, topEntries);
            WriteOffset(dict, charsetOffset, CharsetOperator);
            WriteOffset(dict, fdSelectOffset, FdSelectOperator);
            WriteOffset(dict, charStringsOffset, CharStringsOperator);
            WriteOffset(dict, fdArrayOffset, FdArrayOperator);
            return CffSubsetWriter.WriteIndex([[.. dict]]);
        }

        byte[] BuildFdArray(int privateOffset)
        {
            var dict = new List<byte>();
            CffSubsetWriter.WriteFixedInteger(dict, privateDict.Count);
            WriteOffset(dict, privateOffset, PrivateOperator);
            return CffSubsetWriter.WriteIndex([[.. dict]]);
        }

        const int HeaderLength = 4;
        var charsetOffset = HeaderLength + nameIndex.Length + BuildTopDict(0, 0, 0, 0).Length + stringIndex.Length + globalSubroutines.Length;
        var fdSelectOffset = charsetOffset + charset.Length;
        var charStringsOffset = fdSelectOffset + fdSelect.Length;
        var fdArrayOffset = charStringsOffset + charStrings.IndexLength;
        var fdArray = BuildFdArray(fdArrayOffset + BuildFdArray(0).Length);
        var topDict = BuildTopDict(charsetOffset, fdSelectOffset, charStringsOffset, fdArrayOffset);

        var output = new byte[fdArrayOffset + fdArray.Length + privateDict.Count];
        ReadOnlySpan<byte> header = [1, 0, HeaderLength, 4];
        header.CopyTo(output);
        nameIndex.CopyTo(output, HeaderLength);
        topDict.CopyTo(output, HeaderLength + nameIndex.Length);
        stringIndex.CopyTo(output, HeaderLength + nameIndex.Length + topDict.Length);
        globalSubroutines.CopyTo(output, charsetOffset - globalSubroutines.Length);
        charset.CopyTo(output, charsetOffset);
        fdSelect.CopyTo(output, fdSelectOffset);
        charStrings.WriteIndex(output.AsSpan(charStringsOffset, charStrings.IndexLength));
        fdArray.CopyTo(output, fdArrayOffset);
        privateDict.CopyTo(output, fdArrayOffset + fdArray.Length);
        return output;
    }

    /// <summary>Writes the charstrings of the glyphs, and returns the box of their points.</summary>
    /// <param name="face">The font.</param>
    /// <param name="glyphs">The glyphs.</param>
    /// <param name="charStrings">The charstrings written.</param>
    /// <param name="nominalWidth">The width that the widths of the charstrings are relative to.</param>
    private static double[] WriteCharStrings(FontFace face, SortedSet<int> glyphs, CharStringIndex charStrings, out int nominalWidth)
    {
        var limits = face.Data.Limits;
        var allocator = face.Data.Environment.CreateAllocator("FontSubsetter");
        using var scratch = new GlyphScratch(allocator);
        using var output = new FontByteWriter(allocator);
        var writer = new Type2CharstringWriter(output);
        var sink = new CharstringSink(writer);
        double xMin = 0, yMin = 0, xMax = 0, yMax = 0;
        var isEmpty = true;
        long total = 0;
        var fontBudget = GlyfInstanceWriter.CreateFontBudget(face);

        // An advance is an unsigned number of 16 bits, but a number of a charstring is signed: the widths are relative to the
        // middle of the range when one of them is too large
        var widths = new int[glyphs.Count];
        nominalWidth = 0;
        var index = 0;
        foreach (var glyph in glyphs)
        {
            widths[index] = GlyfInstanceWriter.GetAdvance(face, glyph, ref fontBudget);
            if (widths[index] > short.MaxValue)
            {
                nominalWidth = -short.MinValue;
            }

            index++;
        }

        index = 0;
        foreach (var glyph in glyphs)
        {
            output.Truncate(0);
            var width = widths[index++] - nominalWidth;
            Begin(width, nominalWidth);
            var budget = new GlyphBudget(limits);
            try
            {
                face.DecodeOutline(glyph, sink, scratch, ref budget);
                if (writer.HasPoints)
                {
                    xMin = isEmpty ? writer.XMin : Math.Min(xMin, writer.XMin);
                    yMin = isEmpty ? writer.YMin : Math.Min(yMin, writer.YMin);
                    xMax = isEmpty ? writer.XMax : Math.Max(xMax, writer.XMax);
                    yMax = isEmpty ? writer.YMax : Math.Max(yMax, writer.YMax);
                    isEmpty = false;
                }
            }
            catch (FontException)
            {
                output.Truncate(0);
                Begin(width, nominalWidth);
            }

            // The work of every glyph is charged to the font too: past its budget, the font is rejected.
            fontBudget.Charge(budget.Used);
            writer.Finish();
            total += output.Length;
            if (total > limits.MaxFontBytes)
                throw new FontResourceLimitException(FontResourceLimitKind.FontBytes, limits.MaxFontBytes, total);

            charStrings.Add(glyph, output.Written);
        }

        charStrings.Complete();
        return [Math.Floor(xMin), Math.Floor(yMin), Math.Ceiling(xMax), Math.Ceiling(yMax)];

        void Begin(double width, int nominalWidth)
        {
            writer.Begin();
            writer.Width = width;

            // Without a width, the glyph has the default one, which is 0
            writer.WritesZeroWidth = nominalWidth != 0;
        }
    }

    private static void WriteOffset(List<byte> dict, int offset, int @operator)
    {
        CffSubsetWriter.WriteFixedInteger(dict, offset);
        CffSubsetWriter.WriteOperator(dict, @operator);
    }

    /// <summary>
    /// The charstrings of a font, one after the other in a pooled buffer, and the <c>CharStrings</c> INDEX made of them.
    /// A glyph without charstring is empty: its charstring is <c>endchar</c>.
    /// </summary>
    /// <remarks>
    /// The charstrings are limited by <see cref="FontResourceLimits.MaxFontBytes"/>, and not by the allocation limit.
    /// </remarks>
    internal sealed class CharStringIndex(int glyphCount) : IDisposable
    {
        private const int HeaderLength = 3;

        // The position of the charstring of each glyph, then the end of the last one
        private readonly int[] _offsets = new int[glyphCount + 1];
        private readonly PooledByteBuffer _data = new();
        private int _count;

        /// <summary>Gets the total length of the charstrings.</summary>
        public int Length => _data.Length;

        /// <summary>Gets the length of the INDEX, once the charstrings are complete.</summary>
        public int IndexLength => checked(HeaderLength + ((glyphCount + 1) * OffsetSize) + _data.Length);

        private int OffsetSize => _data.Length switch
        {
            < 0xFF => 1,
            < 0xFFFF => 2,
            < 0xFFFFFF => 3,
            _ => 4,
        };

        /// <summary>Adds the charstring of a glyph; the glyphs are added in increasing order.</summary>
        public void Add(int glyph, ReadOnlySpan<byte> charString)
        {
            AddEmptyGlyphs(glyph);
            Append(charString);
        }

        /// <summary>Adds the empty glyphs after the last one.</summary>
        public void Complete() => AddEmptyGlyphs(glyphCount);

        /// <summary>Writes the INDEX, whose length is <see cref="IndexLength"/>.</summary>
        public void WriteIndex(Span<byte> destination)
        {
            BinaryPrimitives.WriteUInt16BigEndian(destination, (ushort)glyphCount);
            var offsetSize = OffsetSize;
            destination[2] = (byte)offsetSize;
            var position = HeaderLength;
            foreach (var offset in _offsets)
            {
                // The offsets of an INDEX start at 1
                var value = offset + 1;
                for (var shift = (offsetSize - 1) * 8; shift >= 0; shift -= 8)
                {
                    destination[position++] = (byte)(value >> shift);
                }
            }

            _data.Written.CopyTo(destination[position..]);
        }

        public void Dispose() => _data.Dispose();

        private void AddEmptyGlyphs(int end)
        {
            while (_count < end)
            {
                Append([EndChar]);
            }
        }

        private void Append(ReadOnlySpan<byte> charString)
        {
            _data.Append(charString);
            _offsets[++_count] = _data.Length;
        }
    }

    /// <summary>Writes the outline of a glyph as a Type 2 charstring; the quadratic curves become cubic ones.</summary>
    internal sealed class CharstringSink(Type2CharstringWriter writer) : OutlineSink
    {
        private (double X, double Y) _current;

        public override void MoveTo(double x, double y)
        {
            writer.MoveTo(x, y);
            _current = (x, y);
        }

        public override void LineTo(double x, double y)
        {
            writer.LineTo(x, y);
            _current = (x, y);
        }

        public override void QuadraticTo(double controlX, double controlY, double x, double y)
        {
            var (x0, y0) = _current;
            CubicTo(x0 + (2d / 3 * (controlX - x0)), y0 + (2d / 3 * (controlY - y0)), x + (2d / 3 * (controlX - x)), y + (2d / 3 * (controlY - y)), x, y);
        }

        public override void CubicTo(double control1X, double control1Y, double control2X, double control2Y, double x, double y)
        {
            writer.CurveTo(control1X, control1Y, control2X, control2Y, x, y);
            _current = (x, y);
        }

        public override void Close() => writer.ClosePath();
    }
}
