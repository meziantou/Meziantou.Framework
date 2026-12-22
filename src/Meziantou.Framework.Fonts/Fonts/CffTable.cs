using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Fonts;

/// <summary>
/// The structure of a <c>CFF </c> table: where the charstrings of the glyphs and their subroutines are. Adobe Technical
/// Note #5176, "The Compact Font Format Specification".
/// </summary>
/// <remarks>
/// <para>
/// The header, the INDEX structures and the DICTs are validated when the table is read; a charstring is validated when
/// its glyph is decoded (<see cref="CffCharstringInterpreter"/>). The table of an OpenType font holds one font.
/// </para>
/// <para>
/// What is not needed to draw a glyph is not read: the names of the glyphs (charset, strings), the encoding and the
/// font matrix. OpenType gives the units of the outlines in the <c>head</c> table and the advances in the <c>hmtx</c>
/// table. The hinting values of the private DICTs are read when a hinter asks for them (<see cref="GetHintValues"/>).
/// </para>
/// </remarks>
internal sealed class CffTable
{
    // Operators of the Top DICT and of the Private DICT: tables 9, 10 and 23 of the specification.
    private const int BlueValuesOperator = 6;
    private const int OtherBluesOperator = 7;
    private const int FamilyBluesOperator = 8;
    private const int FamilyOtherBluesOperator = 9;
    private const int StdHWOperator = 10;
    private const int StdVWOperator = 11;
    private const int BlueScaleOperator = CffDictReader.Escape + 9;
    private const int BlueShiftOperator = CffDictReader.Escape + 10;
    private const int BlueFuzzOperator = CffDictReader.Escape + 11;
    private const int StemSnapHOperator = CffDictReader.Escape + 12;
    private const int StemSnapVOperator = CffDictReader.Escape + 13;
    private const int CharStringsOperator = 17;
    private const int PrivateOperator = 18;
    private const int SubrsOperator = 19;
    private const int VariationStoreIndexOperator = 22;
    private const int VariationStoreOperator = 24;
    private const int CharstringTypeOperator = CffDictReader.Escape + 6;
    private const int RosOperator = CffDictReader.Escape + 30;
    private const int FdArrayOperator = CffDictReader.Escape + 36;
    private const int FdSelectOperator = CffDictReader.Escape + 37;

    /// <summary>
    /// The number of font DICTs whose private DICT is read with the table, and kept: all those a font DICT selector of
    /// one byte per glyph or per range can select. The others are read for each glyph that uses them, so that what a
    /// table keeps does not grow with the number of font DICTs it declares, which can be one per byte.
    /// </summary>
    private const int MaxKeptFontDicts = 256;

    private readonly CffIndex _charStrings;
    private readonly CffIndex _globalSubroutines;

    // The font DICTs that are kept: one for a font whose glyphs have names, the first ones for a font whose glyphs are
    // identified by CID, and the array they come from.
    private readonly FontDict[] _keptFontDicts;
    private readonly CffIndex _fontDicts;
    private readonly int _fdSelect;
    private readonly int _fdSelectFormat;

    private CffTable(CffIndex charStrings, CffIndex globalSubroutines, FontDict[] keptFontDicts, CffIndex fontDicts, int fdSelect, int fdSelectFormat, bool isCff2 = false, int variationStore = 0)
    {
        _charStrings = charStrings;
        _globalSubroutines = globalSubroutines;
        _keptFontDicts = keptFontDicts;
        _fontDicts = fontDicts;
        _fdSelect = fdSelect;
        _fdSelectFormat = fdSelectFormat;
        IsCff2 = isCff2;
        VariationStore = variationStore;
    }

    /// <summary>Gets a value indicating whether the table is a CFF2 table, whose charstrings have another set of operators.</summary>
    public bool IsCff2 { get; }

    /// <summary>Gets the position of the item variation store of a CFF2 table; 0 when the table has none.</summary>
    public int VariationStore { get; }

    /// <summary>Gets the number of charstrings.</summary>
    public int GlyphCount => _charStrings.Count;

    /// <summary>Reads a <c>CFF</c> table, or a <c>CFF2</c> table: the tag of the table says which one it is.</summary>
    public static CffTable Read(ReadOnlySpan<byte> table, bool isCff2 = false)
    {
        // Header: major version, minor version, header size, offset size.
        var major = FontBinary.UInt8(table, 0);
        if (isCff2)
        {
            if (major != 2)
                throw FontErrors.InvalidTable(FontTags.Cff2, $"has the unknown version {major}.");

            return ReadCff2(table);
        }

        if (major != 1)
            throw FontErrors.InvalidTable(FontTags.Cff, $"has the unknown version {major}.");

        var headerSize = FontBinary.UInt8(table, 2);
        if (headerSize < 4)
            throw FontErrors.InvalidTable(FontTags.Cff, "has a header shorter than its four fields.");

        // The four INDEX structures that follow the header: names, Top DICTs, strings, global subroutines.
        var names = CffIndex.Read(table, headerSize);
        var topDicts = CffIndex.Read(table, names.End);
        var strings = CffIndex.Read(table, topDicts.End);
        var globalSubroutines = CffIndex.Read(table, strings.End);
        if (topDicts.Count != 1)
            throw FontErrors.InvalidTable(FontTags.Cff, $"holds {topDicts.Count} fonts; the table of an OpenType font holds one.");

        long charStringsOffset = -1;
        long fdArrayOffset = -1;
        long fdSelectOffset = -1;
        long privateOffset = -1;
        long privateLength = 0;
        var isCidKeyed = false;
        Span<double> operands = stackalloc double[CffDictReader.MaxOperands];
        var reader = new CffDictReader(topDicts.Get(table, 0));
        while (reader.TryRead(operands, out var count, out var @operator))
        {
            switch (@operator)
            {
                case CharStringsOperator when count >= 1:
                    charStringsOffset = ToOffset(operands[0]);
                    break;

                case PrivateOperator when count >= 2:
                    privateLength = ToOffset(operands[0]);
                    privateOffset = ToOffset(operands[1]);
                    break;

                case CharstringTypeOperator when count >= 1 && operands[0] != 2:
                    throw FontErrors.Unsupported("The font has Type 1 charstrings in its CFF table, which are not supported.", "Type 1 charstrings");

                case RosOperator:
                    isCidKeyed = true;
                    break;

                case FdArrayOperator when count >= 1:
                    fdArrayOffset = ToOffset(operands[0]);
                    break;

                case FdSelectOperator when count >= 1:
                    fdSelectOffset = ToOffset(operands[0]);
                    break;
            }
        }

        if (charStringsOffset < 0)
            throw FontErrors.InvalidTable(FontTags.Cff, "does not say where its charstrings are.");

        var charStrings = CffIndex.Read(table, charStringsOffset);
        if (charStrings.Count == 0)
            throw FontErrors.InvalidTable(FontTags.Cff, "has no charstring.");

        if (!isCidKeyed)
        {
            var privateBudget = (long)table.Length;
            return new CffTable(charStrings, globalSubroutines, [ReadPrivateDict(table, (privateOffset, privateLength), isCff2: false, ref privateBudget)], fontDicts: default, fdSelect: -1, fdSelectFormat: 0);
        }

        // A CID-keyed font: an array of font DICTs, each with its private DICT, and the font DICT of each glyph.
        if (fdArrayOffset < 0 || fdSelectOffset < 0)
            throw FontErrors.InvalidTable(FontTags.Cff, "is CID-keyed and does not have its font DICT array or its font DICT selector.");

        var fontDicts = CffIndex.Read(table, fdArrayOffset);
        if (fontDicts.Count == 0)
            throw FontErrors.InvalidTable(FontTags.Cff, "has an empty font DICT array.");

        var keptFontDicts = ReadFontDicts(table, fontDicts, MaxKeptFontDicts, isCff2: false);
        return new CffTable(charStrings, globalSubroutines, keptFontDicts, fontDicts, (int)fdSelectOffset, ReadFontDictSelectorFormat(table, fdSelectOffset, charStrings.Count));
    }

    /// <summary>
    /// Reads a CFF2 table: OpenType specification, "CFF2 - Compact Font Format (CFF) Version 2". The header is followed
    /// by one Top DICT and the global subroutines; there are no names nor strings, every font has an array of font
    /// DICTs, and the counts of the INDEX structures are 32 bits.
    /// </summary>
    private static CffTable ReadCff2(ReadOnlySpan<byte> table)
    {
        var headerSize = FontBinary.UInt8(table, 2);
        var topDictLength = FontBinary.UInt16(table, 3);
        if (headerSize < 5)
            throw FontErrors.InvalidTable(FontTags.Cff2, "has a header shorter than its fields.");

        var globalSubroutines = CffIndex.Read(table, (long)headerSize + topDictLength, isCff2: true);
        long charStringsOffset = -1;
        long fdArrayOffset = -1;
        long fdSelectOffset = -1;
        long variationStoreOffset = -1;
        Span<double> operands = stackalloc double[CffDictReader.MaxOperands];
        var reader = new CffDictReader(FontBinary.Slice(table, headerSize, topDictLength), isCff2: true);
        while (reader.TryRead(operands, out var count, out var @operator))
        {
            switch (@operator)
            {
                case CharStringsOperator when count >= 1:
                    charStringsOffset = ToOffset(operands[0]);
                    break;

                case VariationStoreOperator when count >= 1:
                    variationStoreOffset = ToOffset(operands[0]);
                    break;

                case FdArrayOperator when count >= 1:
                    fdArrayOffset = ToOffset(operands[0]);
                    break;

                case FdSelectOperator when count >= 1:
                    fdSelectOffset = ToOffset(operands[0]);
                    break;
            }
        }

        if (charStringsOffset < 0 || fdArrayOffset < 0)
            throw FontErrors.InvalidTable(FontTags.Cff2, "does not say where its charstrings or its font DICTs are.");

        var charStrings = CffIndex.Read(table, charStringsOffset, isCff2: true);
        if (charStrings.Count == 0)
            throw FontErrors.InvalidTable(FontTags.Cff2, "has no charstring.");

        var fontDicts = CffIndex.Read(table, fdArrayOffset, isCff2: true);
        if (fontDicts.Count == 0)
            throw FontErrors.InvalidTable(FontTags.Cff2, "has an empty font DICT array.");

        // The selector is optional: without it, every glyph uses the first font DICT.
        var hasSelector = fdSelectOffset >= 0;
        var keptFontDicts = ReadFontDicts(table, fontDicts, hasSelector ? MaxKeptFontDicts : 1, isCff2: true);
        var fdSelectFormat = hasSelector ? ReadFontDictSelectorFormat(table, fdSelectOffset, charStrings.Count) : 0;

        // The store follows its length, on 16 bits. A store of a format that is not known is left out: the glyphs then
        // do not vary.
        var variationStore = 0;
        if (variationStoreOffset >= 0 && variationStoreOffset <= table.Length - 10 && FontBinary.UInt16(table, (int)variationStoreOffset + 2) == 1)
        {
            variationStore = (int)variationStoreOffset + 2;
        }

        return new CffTable(charStrings, globalSubroutines, keptFontDicts, fontDicts, (int)fdSelectOffset, fdSelectFormat, isCff2: true, variationStore);
    }

    /// <summary>
    /// Reads the first font DICTs of an array. Font DICTs may share a private DICT, which is read once. Private DICTs
    /// that overlap are read each: what they read is not much longer than the table, as for the subsets
    /// (<see cref="CffSubsetWriter"/>).
    /// </summary>
    private static FontDict[] ReadFontDicts(ReadOnlySpan<byte> table, CffIndex fontDicts, int maxCount, bool isCff2)
    {
        var result = new FontDict[Math.Min(fontDicts.Count, maxCount)];
        var budget = table.Length + (64L * result.Length);
        var readDicts = new Dictionary<(long Offset, long Length), int>();
        for (var i = 0; i < result.Length; i++)
        {
            var range = ReadPrivateDictRange(fontDicts.Get(table, i), isCff2);
            if (readDicts.TryGetValue(range, out var same))
            {
                result[i] = result[same];
                continue;
            }

            result[i] = ReadPrivateDict(table, range, isCff2, ref budget);
            readDicts.Add(range, i);
        }

        return result;
    }

    /// <summary>Reads where the private DICT of a font DICT is; its position is -1 when there is none.</summary>
    private static (long Offset, long Length) ReadPrivateDictRange(ReadOnlySpan<byte> fontDict, bool isCff2)
    {
        (long Offset, long Length) result = (-1, 0);
        Span<double> operands = stackalloc double[CffDictReader.MaxOperands];
        var reader = new CffDictReader(fontDict, isCff2);
        while (reader.TryRead(operands, out var count, out var @operator))
        {
            if (@operator == PrivateOperator && count >= 2)
            {
                result = (ToOffset(operands[1]), ToOffset(operands[0]));
            }
        }

        return result;
    }

    /// <summary>
    /// Validates the font DICT selector: section 19 of the CFF specification. Format 0 has one byte per glyph; formats
    /// 3 and 4 have ranges of glyphs, closed by a sentinel, with 16-bit and 32-bit glyph numbers.
    /// </summary>
    private static int ReadFontDictSelectorFormat(ReadOnlySpan<byte> table, long fdSelectOffset, int glyphCount)
    {
        var format = FontBinary.UInt8(table, (int)Math.Min(fdSelectOffset, int.MaxValue));
        switch (format)
        {
            case 0:
                FontBinary.EnsureRange(table, fdSelectOffset + 1, glyphCount);
                break;

            case 3:
                var rangeCount = FontBinary.UInt16(table, (int)fdSelectOffset + 1);
                FontBinary.EnsureRange(table, fdSelectOffset + 3, ((long)rangeCount * 3) + 2);
                break;

            case 4:
                var longRangeCount = FontBinary.UInt32(table, (int)fdSelectOffset + 1);
                FontBinary.EnsureRange(table, fdSelectOffset + 5, ((long)longRangeCount * 6) + 4);
                break;

            default:
                throw FontErrors.InvalidTable(FontTags.Cff, $"has a font DICT selector of the unknown format {format}.");
        }

        return format;
    }

    /// <summary>Decodes the outline of a glyph into a sink.</summary>
    /// <exception cref="InvalidFontException">The charstring of the glyph is malformed.</exception>
    /// <exception cref="UnsupportedFontFeatureException">The charstring uses a feature that is not supported.</exception>
    /// <exception cref="FontResourceLimitException">The glyph exceeds the complexity limit.</exception>
    /// <param name="table">The table.</param>
    /// <param name="glyphId">The glyph.</param>
    /// <param name="sink">The sink.</param>
    /// <param name="budget">The complexity budget of the glyph.</param>
    /// <param name="scalars">
    /// The scalars of the regions of the variation store of a CFF2 table for an instance of a variable font; empty for
    /// the default instance.
    /// </param>
    [SkipLocalsInit]
    public void Decode(ReadOnlySpan<byte> table, int glyphId, OutlineSink sink, ref GlyphBudget budget, ReadOnlySpan<double> scalars = default)
    {
        if ((uint)glyphId >= (uint)_charStrings.Count)
            return;

        var fontDict = GetFontDict(table, glyphId, ref budget);

        // The storage is not set to zero for each glyph (SkipLocalsInit): it is larger than most glyphs. The interpreters do
        // not read what they did not write.
        Span<double> storage = unsafe(stackalloc double[CffCharstringInterpreter.StorageSize]);
        if (!IsCff2)
        {
            var interpreter = new CffCharstringInterpreter(table, _globalSubroutines, fontDict.LocalSubroutines, sink, ref budget, storage);
            interpreter.Run(_charStrings.Get(table, glyphId));
        }
        else
        {
            Span<double> blend = unsafe(stackalloc double[CffCharstringInterpreter.StackSize]);
            var interpreter = new CffCharstringInterpreter(table, _globalSubroutines, fontDict.LocalSubroutines, sink, ref budget, storage, VariationStore, fontDict.VariationStoreIndex, scalars, blend);
            interpreter.Run(_charStrings.Get(table, glyphId));
        }
    }

    /// <summary>
    /// Decodes the outline of a glyph of a CFF table that is not CFF2 into a sink, accepting the deprecated form of
    /// <c>endchar</c> that makes a glyph of two others, which the fonts embedded in PDF files use.
    /// </summary>
    /// <param name="table">The table.</param>
    /// <param name="glyphId">The glyph.</param>
    /// <param name="sink">The sink.</param>
    /// <param name="budget">The complexity budget of the glyph.</param>
    /// <returns>The components of the glyph when it is made of two others, which the caller draws; <see langword="null"/> otherwise.</returns>
    /// <exception cref="InvalidFontException">The charstring of the glyph is malformed.</exception>
    /// <exception cref="UnsupportedFontFeatureException">The charstring uses a feature that is not supported.</exception>
    /// <exception cref="FontResourceLimitException">The glyph exceeds the complexity limit.</exception>
    [SkipLocalsInit]
    public CffAccentedGlyph? DecodeWithAccentedGlyphs(ReadOnlySpan<byte> table, int glyphId, OutlineSink sink, ref GlyphBudget budget)
    {
        if (IsCff2)
        {
            Decode(table, glyphId, sink, ref budget);
            return null;
        }

        if ((uint)glyphId >= (uint)_charStrings.Count)
            return null;

        var fontDict = GetFontDict(table, glyphId, ref budget);

        Span<double> storage = unsafe(stackalloc double[CffCharstringInterpreter.StorageSize]);
        var interpreter = new CffCharstringInterpreter(table, _globalSubroutines, fontDict.LocalSubroutines, sink, ref budget, storage) { AllowsAccentedGlyphs = true };
        interpreter.Run(_charStrings.Get(table, glyphId));
        return interpreter.AccentedGlyph;
    }

    /// <summary>
    /// Reads the hinting values of the private DICT of the font DICT of a glyph. The values of a CFF2 table are blended
    /// for an instance.
    /// </summary>
    /// <param name="table">The table.</param>
    /// <param name="glyphId">The glyph.</param>
    /// <param name="budget">
    /// The complexity budget of the glyph: the private DICT is read again for each glyph, and each of its bytes costs one
    /// operation.
    /// </param>
    /// <param name="scalars">The scalars of the regions of the variation store of a CFF2 table for an instance; empty for the default instance.</param>
    /// <exception cref="InvalidFontException">The private DICT is malformed.</exception>
    /// <exception cref="FontResourceLimitException">The private DICT exceeds the complexity limit of the glyph.</exception>
    public CffHintValues GetHintValues(ReadOnlySpan<byte> table, int glyphId, ref GlyphBudget budget, ReadOnlySpan<double> scalars = default)
    {
        if ((uint)glyphId >= (uint)_charStrings.Count)
            return CffHintValues.Empty;

        var fontDict = GetFontDict(table, glyphId, ref budget);
        if (fontDict.PrivateLength == 0)
            return CffHintValues.Empty;

        var data = FontBinary.Slice(table, fontDict.PrivateOffset, fontDict.PrivateLength);
        budget.Charge(data.Length);
        if (!IsCff2)
            return ReadHintValues(data, isCff2: false, blendScalars: default);

        // The blends of the DICT have deltas for the regions of the subtable of the store its vsindex selects.
        Span<double> blendScalars = stackalloc double[CffDictReader.MaxCff2Operands];
        var regionCount = 0;
        var index = fontDict.VariationStoreIndex;
        if (VariationStore != 0 && (uint)index <= ushort.MaxValue)
        {
            if (scalars.IsEmpty)
            {
                regionCount = Math.Min(ItemVariationStore.GetRegionCount(table, VariationStore, index), blendScalars.Length);
                blendScalars[..regionCount].Clear();
            }
            else
            {
                regionCount = ItemVariationStore.GetRegionScalars(table, VariationStore, index, scalars, blendScalars);
            }
        }

        return ReadHintValues(data, isCff2: true, blendScalars[..regionCount]);
    }

    private static CffHintValues ReadHintValues(ReadOnlySpan<byte> data, bool isCff2, ReadOnlySpan<double> blendScalars)
    {
        double[] blueValues = [], otherBlues = [], familyBlues = [], familyOtherBlues = [], stemSnapH = [], stemSnapV = [];
        double blueScale = CffHintValues.DefaultBlueScale, blueShift = 7, blueFuzz = 1, stdHW = 0, stdVW = 0;
        Span<double> operands = stackalloc double[isCff2 ? CffDictReader.MaxCff2Operands : CffDictReader.MaxOperands];
        var reader = isCff2 ? new CffDictReader(data, blendScalars) : new CffDictReader(data);
        while (reader.TryRead(operands, out var count, out var @operator))
        {
            var values = operands[..count];
            switch (@operator)
            {
                case BlueValuesOperator:
                    blueValues = ReadDeltas(values, pairs: true);
                    break;
                case OtherBluesOperator:
                    otherBlues = ReadDeltas(values, pairs: true);
                    break;
                case FamilyBluesOperator:
                    familyBlues = ReadDeltas(values, pairs: true);
                    break;
                case FamilyOtherBluesOperator:
                    familyOtherBlues = ReadDeltas(values, pairs: true);
                    break;
                case StemSnapHOperator:
                    stemSnapH = ReadDeltas(values, pairs: false);
                    break;
                case StemSnapVOperator:
                    stemSnapV = ReadDeltas(values, pairs: false);
                    break;
                case BlueScaleOperator when count >= 1:
                    blueScale = values[0];
                    break;
                case BlueShiftOperator when count >= 1:
                    blueShift = values[0];
                    break;
                case BlueFuzzOperator when count >= 1:
                    blueFuzz = values[0];
                    break;
                case StdHWOperator when count >= 1:
                    stdHW = values[0];
                    break;
                case StdVWOperator when count >= 1:
                    stdVW = values[0];
                    break;
            }
        }

        foreach (var value in (ReadOnlySpan<double>)[blueScale, blueShift, blueFuzz, stdHW, stdVW])
        {
            FontErrors.EnsureCoordinates(value, 0);
        }

        return new CffHintValues
        {
            BlueValues = blueValues,
            OtherBlues = otherBlues,
            FamilyBlues = familyBlues,
            FamilyOtherBlues = familyOtherBlues,
            BlueScale = blueScale,
            BlueShift = blueShift,
            BlueFuzz = blueFuzz,
            StdHW = stdHW,
            StdVW = stdVW,
            StemSnapH = stemSnapH,
            StemSnapV = stemSnapV,
        };

        // A delta array: each value is the difference with the one before it. The zones are pairs: an odd value
        // left out.
        static double[] ReadDeltas(ReadOnlySpan<double> values, bool pairs)
        {
            var result = new double[pairs ? values.Length & ~1 : values.Length];
            var value = 0.0;
            for (var i = 0; i < result.Length; i++)
            {
                value += values[i];
                FontErrors.EnsureCoordinates(value, 0);
                result[i] = value;
            }

            return result;
        }
    }

    /// <summary>Gets the font DICT of a glyph.</summary>
    private FontDict GetFontDict(ReadOnlySpan<byte> table, int glyphId, ref GlyphBudget budget)
    {
        var index = GetFontDictIndex(table, glyphId);
        if ((uint)index < (uint)_keptFontDicts.Length)
            return _keptFontDicts[index];

        if ((uint)index >= (uint)_fontDicts.Count)
            throw FontErrors.InvalidTable(FontTags.Cff, "selects a font DICT that does not exist for a glyph.");

        // The DICTs are read again for each glyph: each of their bytes costs one operation.
        var fontDict = _fontDicts.Get(table, index);
        budget.Charge(fontDict.Length);
        var range = ReadPrivateDictRange(fontDict, IsCff2);
        budget.Charge(range.Length);
        var privateBudget = range.Length;
        return ReadPrivateDict(table, range, IsCff2, ref privateBudget);
    }

    /// <summary>
    /// Gets the index of the font DICT of a glyph: 0 for a font whose glyphs have names, and an index that is not one of a
    /// font DICT when the selector does not give one.
    /// </summary>
    public int GetFontDictIndex(ReadOnlySpan<byte> table, int glyphId)
    {
        if (_fdSelect < 0)
            return 0;

        if (_fdSelectFormat == 0)
            return table[_fdSelect + 1 + glyphId];

        if (_fdSelectFormat == 4)
            return GetFontDictOfLongRanges(table, glyphId);

        // Format 3: the ranges are sorted by first glyph; the range of a glyph is the last one that starts at or before it.
        var ranges = table[(_fdSelect + 3)..];
        var low = 0;
        var high = FontBinary.UInt16(table, _fdSelect + 1) - 1;
        var result = -1;
        while (low <= high)
        {
            var middle = (low + high) >>> 1;
            if (FontBinary.UInt16(ranges, middle * 3) <= glyphId)
            {
                result = ranges[(middle * 3) + 2];
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return result;
    }

    /// <summary>Format 4 of the selector: the ranges of format 3 with 32-bit glyph numbers and 16-bit font DICT numbers.</summary>
    private int GetFontDictOfLongRanges(ReadOnlySpan<byte> table, int glyphId)
    {
        var ranges = table[(_fdSelect + 5)..];
        long low = 0;
        var high = (long)FontBinary.UInt32(table, _fdSelect + 1) - 1;
        var result = -1;
        while (low <= high)
        {
            var middle = (int)((low + high) >>> 1);
            if (FontBinary.UInt32(ranges, middle * 6) <= (uint)glyphId)
            {
                result = FontBinary.UInt16(ranges, (middle * 6) + 4);
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return result;
    }

    /// <summary>
    /// Reads a private DICT, which gives its local subroutines, relative to itself, and the subtable of the variation
    /// store of a CFF2 table.
    /// </summary>
    /// <param name="table">The table.</param>
    /// <param name="range">The position of the private DICT, -1 when there is none, and its length.</param>
    /// <param name="isCff2">Whether the table is a CFF2 table.</param>
    /// <param name="budget">
    /// The number of bytes of private DICTs that may still be read, which the private DICT is charged to. Font DICTs
    /// whose private DICTs are parts of one large private DICT would otherwise read it again and again.
    /// </param>
    private static FontDict ReadPrivateDict(ReadOnlySpan<byte> table, (long Offset, long Length) range, bool isCff2, ref long budget)
    {
        if (range.Offset < 0 || range.Length == 0)
            return default;

        long subroutinesOffset = -1;
        var variationStoreIndex = 0;
        Span<double> operands = stackalloc double[CffDictReader.MaxOperands];
        var privateDict = FontBinary.Slice(table, range.Offset, range.Length);
        budget -= privateDict.Length;
        if (budget < 0)
            throw FontErrors.InvalidTable(FontTags.Cff, "has font DICTs that share their private DICTs too many times.");

        var reader = new CffDictReader(privateDict, isCff2);
        while (reader.TryRead(operands, out var count, out var @operator))
        {
            switch (@operator)
            {
                case SubrsOperator when count >= 1:
                    subroutinesOffset = ToOffset(operands[0]);
                    break;

                case VariationStoreIndexOperator when isCff2 && count >= 1:
                    variationStoreIndex = (int)ToOffset(operands[0]);
                    break;
            }
        }

        var localSubroutines = subroutinesOffset < 0 ? default : CffIndex.Read(table, range.Offset + subroutinesOffset, isCff2);
        return new FontDict(localSubroutines, (int)range.Offset, (int)range.Length, variationStoreIndex);
    }

    private static long ToOffset(double value)
    {
        if (!(value >= 0 && value <= int.MaxValue) || value != Math.Floor(value))
            throw FontErrors.InvalidTable(FontTags.Cff, "has a DICT with an offset that is not a position of the table.");

        return (long)value;
    }

    /// <summary>What the glyphs of a font DICT need: the default value is the one of a font DICT without private DICT.</summary>
    /// <param name="LocalSubroutines">The local subroutines.</param>
    /// <param name="PrivateOffset">The position of the private DICT.</param>
    /// <param name="PrivateLength">The length of the private DICT; 0 when there is none.</param>
    /// <param name="VariationStoreIndex">CFF2: the subtable of the variation store that the charstrings blend with, unless they say otherwise.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct FontDict(CffIndex LocalSubroutines, int PrivateOffset, int PrivateLength, int VariationStoreIndex);
}
