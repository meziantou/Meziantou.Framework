using System.Runtime.InteropServices;

namespace Meziantou.Framework.Fonts;

/// <summary>
/// A font program in the Compact Font Format (Adobe Technical Note #5176) on its own, not in an OpenType font: a
/// <c>.cff</c> file, or a program embedded in a PDF document (<c>/FontFile3</c>, <c>Type1C</c> and <c>CIDFontType0C</c>).
/// It gives the names (or the CIDs) of the glyphs, the built-in encoding, the font matrix and the outlines.
/// </summary>
/// <remarks>
/// <para>
/// Only the first font of the program is read. The glyphs of a CID-keyed font are found by their CIDs, the glyphs of the
/// other fonts by their names or their codes. The <c>seac</c> operator (a base character and an accent, Adobe Technical
/// Note #5177, appendix C) is drawn from the glyphs the standard encoding gives to its codes.
/// </para>
/// <para>The object is immutable and can be used from several threads.</para>
/// </remarks>
public sealed class CffFont
{
    private const int CharsetOperator = 15;
    private const int EncodingOperator = 16;
    private const int RosOperator = CffDictReader.Escape + 30;
    private const int FontMatrixOperator = CffDictReader.Escape + 7;
    private const int FdArrayOperator = CffDictReader.Escape + 36;

    private readonly byte[] _table;
    private readonly CffTable _cff;
    private readonly string?[] _glyphNames;
    private readonly int[] _cids;
    private readonly Dictionary<string, int> _glyphsByName = new(StringComparer.Ordinal);
    private readonly Dictionary<int, int> _glyphsByCid = new(RandomizedEqualityComparer<int>.Instance);
    private readonly double[]? _topMatrix;
    private readonly CffIndex _fontDicts;
    private readonly int[] _builtinEncoding = new int[256];

    private CffFont(byte[] table)
    {
        _table = table;
        if (table.Length < 4)
            throw FontErrors.Truncated();

        _cff = CffTable.Read(table);

        var headerSize = FontBinary.UInt8(table, 2);
        var names = CffIndex.Read(table, headerSize);
        var topDicts = CffIndex.Read(table, names.End);
        var strings = CffIndex.Read(table, topDicts.End);
        if (topDicts.Count == 0)
            throw FontErrors.InvalidTable(FontTags.Cff, "has no Top DICT.");

        long charsetOffset = 0;
        long encodingOffset = 0;
        long fdArrayOffset = 0;
        Span<double> operands = stackalloc double[CffDictReader.MaxOperands];
        var reader = new CffDictReader(topDicts.Get(table, 0));
        while (reader.TryRead(operands, out var count, out var @operator))
        {
            switch (@operator)
            {
                case CharsetOperator when count >= 1:
                    charsetOffset = (long)operands[0];
                    break;
                case EncodingOperator when count >= 1:
                    encodingOffset = (long)operands[0];
                    break;
                case RosOperator:
                    IsCidKeyed = true;
                    break;
                case FontMatrixOperator when count >= 6:
                    _topMatrix = operands[..6].ToArray();
                    break;
                case FdArrayOperator when count >= 1:
                    fdArrayOffset = (long)operands[0];
                    break;
            }
        }

        _fontDicts = IsCidKeyed && fdArrayOffset > 0 ? CffIndex.Read(table, fdArrayOffset) : default;
        FontMatrix = Array.AsReadOnly(GetMatrix(_fontDicts.Count > 0 ? _fontDicts.Get(table, 0) : default));

        GlyphCount = _cff.GlyphCount;

        // The charset: the name (or the CID) of each glyph after .notdef (section 13)
        _cids = ReadCharset(table, charsetOffset, GlyphCount, IsCidKeyed);
        _glyphNames = new string?[GlyphCount];

        // The charset can give the same identifier to many glyphs: each string is decoded once, so that a long string is
        // not copied for each of its glyphs. The strings of a valid INDEX do not overlap: together, they are not longer than
        // the table.
        var decodedStrings = new Dictionary<int, string>(RandomizedEqualityComparer<int>.Instance);
        long stringBudget = table.Length;
        for (var glyph = 0; glyph < _cids.Length; glyph++)
        {
            if (IsCidKeyed)
            {
                _glyphsByCid.TryAdd(_cids[glyph], glyph);
            }
            else if (GetString(table, strings, decodedStrings, _cids[glyph], ref stringBudget) is { } name)
            {
                _glyphNames[glyph] = name;
                _glyphsByName.TryAdd(name, glyph);
            }
        }

        if (!IsCidKeyed)
        {
            ReadEncoding(table, encodingOffset, strings, decodedStrings, ref stringBudget);
        }
    }

    /// <summary>Gets the number of glyphs of the font.</summary>
    public int GlyphCount { get; }

    /// <summary>Gets a value indicating whether the font is CID-keyed: its glyphs are found by their CIDs, not by their names.</summary>
    public bool IsCidKeyed { get; }

    /// <summary>
    /// Gets the matrix from the units of the outlines to text space, as the six values <c>a b c d e f</c>: the one of the
    /// first font dictionary of a CID-keyed font multiplied by the one of the Top DICT, or <c>0.001 0 0 0.001 0 0</c> by
    /// default. The outlines of the glyphs of a font dictionary that has another matrix are transformed to the same units.
    /// </summary>
    public IReadOnlyList<double> FontMatrix { get; }

    /// <summary>Reads a CFF font program.</summary>
    /// <param name="data">The bytes of the program, starting with the CFF header. They are copied.</param>
    /// <returns>The font.</returns>
    /// <exception cref="InvalidFontException">The program is not a valid CFF program.</exception>
    public static CffFont Load(ReadOnlySpan<byte> data) => new(data.ToArray());

    /// <summary>Gets the name of a glyph in the charset of a font that is not CID-keyed.</summary>
    /// <param name="glyphId">The glyph.</param>
    /// <returns>The name, or <see langword="null"/> for a CID-keyed font or a glyph without a name.</returns>
    public string? GetGlyphName(int glyphId) => (uint)glyphId < (uint)_glyphNames.Length ? _glyphNames[glyphId] : null;

    /// <summary>Gets the glyph of a name in the charset of a font that is not CID-keyed.</summary>
    /// <param name="name">The name of the glyph, such as <c>A</c>.</param>
    /// <returns>The glyph, or 0 (<c>.notdef</c>) when the font has no glyph of that name.</returns>
    public int GetGlyphByName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _glyphsByName.GetValueOrDefault(name);
    }

    /// <summary>Gets the glyph of a CID: through the charset of a CID-keyed font, the CID itself otherwise.</summary>
    /// <param name="cid">The CID.</param>
    /// <returns>The glyph, or 0 (<c>.notdef</c>) when a CID-keyed font has no glyph for the CID.</returns>
    public int GetGlyphByCid(int cid) => IsCidKeyed ? _glyphsByCid.GetValueOrDefault(cid) : cid;

    /// <summary>Gets the glyph of a code in the built-in encoding of a font that is not CID-keyed (the standard encoding when the program has none).</summary>
    /// <param name="code">The code, from 0 to 255.</param>
    /// <returns>The glyph, or 0 (<c>.notdef</c>) when the code has none.</returns>
    public int GetGlyphByCode(int code) => code is >= 0 and < 256 ? _builtinEncoding[code] : 0;

    /// <summary>Decodes the outline of a glyph, in the units of the outlines (see <see cref="FontMatrix"/>). A glyph identifier that is not a glyph of the font draws nothing.</summary>
    /// <param name="glyphId">The glyph.</param>
    /// <param name="sink">The receiver of the contours.</param>
    /// <param name="budget">The limits of the work of the decoding (the operators of the charstrings, the subroutine calls).</param>
    /// <exception cref="InvalidFontException">The charstring of the glyph is malformed, or it exceeds the budget.</exception>
    public void DecodeOutline(int glyphId, OutlineSink sink, ref GlyphBudget budget)
    {
        ArgumentNullException.ThrowIfNull(sink);
        if ((uint)glyphId >= (uint)GlyphCount)
            return;

        if (GetOutlineTransform(glyphId, ref budget) is { } transform)
        {
            sink = new TransformSink(sink, transform);
        }

        if (_cff.DecodeWithAccentedGlyphs(_table, glyphId, sink, ref budget) is not { } accented || IsCidKeyed)
            return;

        // A glyph made of a base character and an accent, by their names in the standard encoding; the components cannot
        // be accented glyphs themselves
        var encoding = CffPredefinedTables.StandardEncoding.Value;
        if (encoding[accented.BaseCode & 0xFF] is { } baseName && _glyphsByName.TryGetValue(baseName, out var baseGlyph))
        {
            _cff.Decode(_table, baseGlyph, sink, ref budget);
        }

        if (encoding[accented.AccentCode & 0xFF] is { } accentName && _glyphsByName.TryGetValue(accentName, out var accentGlyph))
        {
            _cff.Decode(_table, accentGlyph, new TransformSink(sink, [1, 0, 0, 1, accented.AccentX, accented.AccentY]), ref budget);
        }
    }

    /// <summary>Gets the components of a glyph the deprecated form of <c>endchar</c> makes of two others.</summary>
    /// <param name="glyphId">The glyph.</param>
    /// <param name="budget">The limits of the work of the decoding.</param>
    /// <returns>The components, or <see langword="null"/> when the glyph is not made of two others.</returns>
    internal CffAccentedGlyph? GetAccentedGlyph(int glyphId, ref GlyphBudget budget)
        => (uint)glyphId < (uint)GlyphCount ? _cff.DecodeWithAccentedGlyphs(_table, glyphId, new GlyphBoundsSink(), ref budget) : null;

    /// <summary>Returns the product of two matrices <c>a b c d e f</c>: the transform of the first one, then the second one.</summary>
    private static double[] Multiply(double[] left, double[] right)
    {
        return
        [
            (left[0] * right[0]) + (left[1] * right[2]),
            (left[0] * right[1]) + (left[1] * right[3]),
            (left[2] * right[0]) + (left[3] * right[2]),
            (left[2] * right[1]) + (left[3] * right[3]),
            (left[4] * right[0]) + (left[5] * right[2]) + right[4],
            (left[4] * right[1]) + (left[5] * right[3]) + right[5],
        ];
    }

    /// <summary>
    /// Gets the matrix of the glyphs of a font dictionary: its matrix, then the one of the Top DICT (section 18). The fonts
    /// put the scale in one of them.
    /// </summary>
    private double[] GetMatrix(ReadOnlySpan<byte> fontDict)
    {
        double[]? fontDictMatrix = null;
        Span<double> operands = stackalloc double[CffDictReader.MaxOperands];
        var reader = new CffDictReader(fontDict);
        while (reader.TryRead(operands, out var count, out var @operator))
        {
            if (@operator == FontMatrixOperator && count >= 6)
            {
                fontDictMatrix = operands[..6].ToArray();
            }
        }

        var matrix = (fontDictMatrix, _topMatrix) switch
        {
            ({ } fd, { } top) => Multiply(fd, top),
            ({ } fd, null) => fd,
            (null, { } top) => top,
            _ => [0.001, 0, 0, 0.001, 0, 0],
        };
        foreach (var value in matrix)
        {
            // A matrix gives the size of the em, not much larger than 1. Written so that a value that is not a number
            // fails the test: the product of two matrices of the font can be one.
            if (!(Math.Abs(value) <= FontErrors.MaxCoordinate))
                throw FontErrors.InvalidTable(FontTags.Cff, "has a font matrix with a value that is too large.");
        }

        return matrix;
    }

    /// <summary>
    /// Gets the transform of the outline of a glyph to the units of <see cref="FontMatrix"/>: the matrix of its font
    /// dictionary, then the inverse of <see cref="FontMatrix"/>. It is <see langword="null"/> when the matrices are the same.
    /// </summary>
    private double[]? GetOutlineTransform(int glyphId, ref GlyphBudget budget)
    {
        if (_fontDicts.Count <= 1)
            return null;

        var index = _cff.GetFontDictIndex(_table, glyphId);
        if (index <= 0 || index >= _fontDicts.Count)
            return null;

        // The font dictionary is read again for each glyph: each of its bytes costs one operation
        var fontDict = _fontDicts.Get(_table, index);
        budget.Charge(fontDict.Length);
        var matrix = GetMatrix(fontDict);
        var units = FontMatrix;
        var determinant = (units[0] * units[3]) - (units[1] * units[2]);
        if (matrix.SequenceEqual(units) || determinant == 0)
            return null;

        var x = matrix[4] - units[4];
        var y = matrix[5] - units[5];
        return
        [
            ((matrix[0] * units[3]) - (matrix[1] * units[2])) / determinant,
            ((matrix[1] * units[0]) - (matrix[0] * units[1])) / determinant,
            ((matrix[2] * units[3]) - (matrix[3] * units[2])) / determinant,
            ((matrix[3] * units[0]) - (matrix[2] * units[1])) / determinant,
            ((x * units[3]) - (y * units[2])) / determinant,
            ((y * units[0]) - (x * units[1])) / determinant,
        ];
    }

    private static string? GetString(byte[] table, CffIndex strings, Dictionary<int, string> decodedStrings, int sid, ref long stringBudget)
    {
        if (sid < 0)
            return null;

        if (sid < CffStandardStrings.Names.Length)
            return CffStandardStrings.Names[sid];

        var index = sid - CffStandardStrings.Names.Length;
        if (index >= strings.Count)
            return null;

        ref var value = ref CollectionsMarshal.GetValueRefOrAddDefault(decodedStrings, index, out var exists);
        if (!exists)
        {
            var text = strings.Get(table, index);
            stringBudget -= text.Length;
            if (stringBudget < 0)
                throw FontErrors.InvalidTable(FontTags.Cff, "has strings that overlap.");

            value = System.Text.Encoding.Latin1.GetString(text);
        }

        return value;
    }

    /// <summary>Reads the charset (section 13): the identifier of each glyph, 0 for .notdef, -1 for a glyph without identifier.</summary>
    private static int[] ReadCharset(byte[] table, long offset, int glyphCount, bool isCidKeyed)
    {
        var result = new int[glyphCount];
        if (offset is 0 or 1 or 2)
        {
            // The predefined charsets (Appendix C), for the fonts whose glyphs have names: ISOAdobe has the identifiers of
            // the glyphs in order. The glyphs after the ones of an expert charset have no name.
            var charset = (isCidKeyed, offset) switch
            {
                (false, 1) => CffPredefinedTables.ExpertCharset.Value,
                (false, 2) => CffPredefinedTables.ExpertSubsetCharset.Value,
                _ => null,
            };
            for (var glyph = 0; glyph < glyphCount; glyph++)
            {
                result[glyph] = charset is null ? glyph : glyph < charset.Length ? charset[glyph] : -1;
            }

            return result;
        }

        var position = (int)offset;
        var format = FontBinary.UInt8(table, position++);
        var index = 1;
        switch (format)
        {
            case 0:
                while (index < glyphCount)
                {
                    result[index++] = FontBinary.UInt16(table, position);
                    position += 2;
                }

                break;
            case 1 or 2:
                while (index < glyphCount)
                {
                    var first = FontBinary.UInt16(table, position);
                    var left = format == 1 ? FontBinary.UInt8(table, position + 2) : FontBinary.UInt16(table, position + 2);
                    position += format == 1 ? 3 : 4;
                    for (var i = 0; i <= left && index < glyphCount; i++)
                    {
                        result[index++] = first + i;
                    }
                }

                break;
            default:
                throw FontErrors.InvalidTable(FontTags.Cff, $"has a charset of the unknown format {format}.");
        }

        return result;
    }

    /// <summary>Reads the encoding (section 12): the code of each glyph, and the supplements.</summary>
    private void ReadEncoding(byte[] table, long offset, CffIndex strings, Dictionary<int, string> decodedStrings, ref long stringBudget)
    {
        if (offset is 0 or 1)
        {
            // The predefined encodings (Appendix B), standard and expert: the glyphs of the names of the codes
            var encoding = (offset == 0 ? CffPredefinedTables.StandardEncoding : CffPredefinedTables.ExpertEncoding).Value;
            for (var code = 0; code < 256; code++)
            {
                if (encoding[code] is { } name)
                {
                    _builtinEncoding[code] = _glyphsByName.GetValueOrDefault(name);
                }
            }

            return;
        }

        var position = (int)offset;
        var format = FontBinary.UInt8(table, position++);
        var glyph = 1;
        switch (format & 0x7F)
        {
            case 0:
            {
                var count = FontBinary.UInt8(table, position++);
                for (var i = 0; i < count && glyph < GlyphCount; i++)
                {
                    _builtinEncoding[FontBinary.UInt8(table, position++)] = glyph++;
                }

                break;
            }

            case 1:
            {
                var ranges = FontBinary.UInt8(table, position++);
                for (var i = 0; i < ranges; i++)
                {
                    var first = FontBinary.UInt8(table, position);
                    var left = FontBinary.UInt8(table, position + 1);
                    position += 2;
                    for (var j = 0; j <= left && glyph < GlyphCount && first + j < 256; j++)
                    {
                        _builtinEncoding[first + j] = glyph++;
                    }
                }

                break;
            }
        }

        if ((format & 0x80) != 0)
        {
            // The supplements: more codes for glyphs given by name
            var count = FontBinary.UInt8(table, position++);
            for (var i = 0; i < count; i++)
            {
                var code = FontBinary.UInt8(table, position);
                var sid = FontBinary.UInt16(table, position + 1);
                position += 3;
                if (GetString(table, strings, decodedStrings, sid, ref stringBudget) is { } name)
                {
                    _builtinEncoding[code] = _glyphsByName.GetValueOrDefault(name);
                }
            }
        }
    }

    /// <summary>
    /// Transforms the contours of a glyph by a matrix <c>a b c d e f</c> (the accent of a <c>seac</c> glyph, the glyphs of a
    /// font dictionary with its own matrix). The font gives the matrix: the points are checked again.
    /// </summary>
    private sealed class TransformSink(OutlineSink sink, double[] matrix) : OutlineSink
    {
        public override void MoveTo(double x, double y)
        {
            Transform(ref x, ref y);
            sink.MoveTo(x, y);
        }

        public override void LineTo(double x, double y)
        {
            Transform(ref x, ref y);
            sink.LineTo(x, y);
        }

        public override void QuadraticTo(double controlX, double controlY, double x, double y)
        {
            Transform(ref controlX, ref controlY);
            Transform(ref x, ref y);
            sink.QuadraticTo(controlX, controlY, x, y);
        }

        public override void CubicTo(double control1X, double control1Y, double control2X, double control2Y, double x, double y)
        {
            Transform(ref control1X, ref control1Y);
            Transform(ref control2X, ref control2Y);
            Transform(ref x, ref y);
            sink.CubicTo(control1X, control1Y, control2X, control2Y, x, y);
        }

        public override void Close() => sink.Close();

        private void Transform(ref double x, ref double y)
        {
            (x, y) = ((matrix[0] * x) + (matrix[2] * y) + matrix[4], (matrix[1] * x) + (matrix[3] * y) + matrix[5]);
            FontErrors.EnsureCoordinates(x, y);
        }
    }
}
