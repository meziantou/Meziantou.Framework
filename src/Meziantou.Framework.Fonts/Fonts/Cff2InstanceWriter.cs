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
/// written. A glyph that is malformed is empty, as it is not drawn when its outline is decoded.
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

    /// <exception cref="FontResourceLimitException">The glyphs exceed <see cref="FontResourceLimits.MaxFontBytes"/> or the allocation limit.</exception>
    public static byte[] Write(FontFace face, SortedSet<int> glyphs, string fontName)
    {
        var glyphCount = face.GlyphCount;
        var charStrings = new byte[glyphCount][];
        Array.Fill(charStrings, [EndChar]);
        var box = WriteCharStrings(face, glyphs, charStrings);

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
        var charStringsIndex = CffSubsetWriter.WriteIndex(charStrings);

        var privateDict = new List<byte>();
        CffSubsetWriter.WriteEntries(privateDict, [(NominalWidthOperator, [0])]);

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
        var fdArrayOffset = charStringsOffset + charStringsIndex.Length;
        var fdArray = BuildFdArray(fdArrayOffset + BuildFdArray(0).Length);

        return
        [
            1, 0, HeaderLength, 4,
            .. nameIndex,
            .. BuildTopDict(charsetOffset, fdSelectOffset, charStringsOffset, fdArrayOffset),
            .. stringIndex,
            .. globalSubroutines,
            .. charset,
            .. fdSelect,
            .. charStringsIndex,
            .. fdArray,
            .. privateDict,
        ];
    }

    /// <summary>Writes the charstrings of the glyphs, and returns the box of their points.</summary>
    private static double[] WriteCharStrings(FontFace face, SortedSet<int> glyphs, byte[][] charStrings)
    {
        var limits = face.Data.Limits;
        var allocator = face.Data.Environment.CreateAllocator("FontSubsetter");
        using var scratch = new GlyphScratch(allocator);
        using var output = new FontByteWriter(allocator);
        var writer = new Type2CharstringWriter(output);
        var sink = new CharstringSink(writer);
        double[] box = [0, 0, 0, 0];
        var isEmpty = true;
        long total = 0;
        foreach (var glyph in glyphs)
        {
            output.Truncate(0);
            writer.Begin();
            writer.Width = GlyfInstanceWriter.GetAdvance(face, glyph);
            try
            {
                var budget = new GlyphBudget(limits);
                face.DecodeOutline(glyph, sink, scratch, ref budget);
                if (writer.HasPoints)
                {
                    box = isEmpty
                        ? [writer.XMin, writer.YMin, writer.XMax, writer.YMax]
                        : [Math.Min(box[0], writer.XMin), Math.Min(box[1], writer.YMin), Math.Max(box[2], writer.XMax), Math.Max(box[3], writer.YMax)];
                    isEmpty = false;
                }
            }
            catch (FontException)
            {
                output.Truncate(0);
                writer.Begin();
                writer.Width = GlyfInstanceWriter.GetAdvance(face, glyph);
            }

            writer.Finish();
            total += output.Length;
            if (total > limits.MaxFontBytes)
                throw new FontResourceLimitException(FontResourceLimitKind.FontBytes, limits.MaxFontBytes, total);

            charStrings[glyph] = output.Written.ToArray();
        }

        return [Math.Floor(box[0]), Math.Floor(box[1]), Math.Ceiling(box[2]), Math.Ceiling(box[3])];
    }

    private static void WriteOffset(List<byte> dict, int offset, int @operator)
    {
        CffSubsetWriter.WriteFixedInteger(dict, offset);
        CffSubsetWriter.WriteOperator(dict, @operator);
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
