namespace Meziantou.Framework.Fonts;

/// <summary>
/// The pair adjustments of the legacy <c>kern</c> table: OpenType specification, "kern - Kerning". They are applied
/// when a font has no <c>GPOS</c> kerning.
/// </summary>
/// <remarks>
/// <para>
/// Version 0 of the table (OpenType specification) and version 1.0 (Apple TrueType Reference Manual, "The 'kern'
/// table") are read: their horizontal subtables of format 0 (sorted pairs) that hold kerning values. Minimum values,
/// cross-stream adjustments, the variation subtables of version 1.0 and the other formats are skipped: the font is
/// then used without them.
/// </para>
/// <para>
/// The subtables are validated when the table is read, so a lookup never fails. A subtable of version 0 declares its
/// length in 16 bits, which cannot hold more than 10,920 pairs: the number of pairs is trusted over the length when the
/// length is the one of the pairs modulo 65,536 and, as other readers do, when the table has one subtable.
/// </para>
/// <para>
/// Every subtable is searched for each pair of glyphs of a text: a table with more subtables than
/// <see cref="MaxSubtables"/> is not used.
/// </para>
/// </remarks>
internal sealed class KernTable
{
    /// <summary>The subtables a table can have: far more than any font has.</summary>
    internal const int MaxSubtables = 4096;

    private const int HeaderLength = 4;
    private const int SubtableHeaderLength = 6;
    private const int Format0HeaderLength = 8;
    private const int PairLength = 6;

    private readonly Subtable[] _subtables;

    private KernTable(Subtable[] subtables)
    {
        _subtables = subtables;
    }

    /// <summary>Gets a value indicating whether the table has no pair that can be applied.</summary>
    public bool IsEmpty => _subtables.Length == 0;

    /// <summary>Gets the number of subtables that are searched for each pair of glyphs.</summary>
    public int SubtableCount => _subtables.Length;

    /// <summary>
    /// Gets a value indicating whether the table has a subtable of cross-stream kerning, whatever its format: the fonts
    /// made for Apple systems place the marks of Arabic with such subtables.
    /// </summary>
    public bool HasCrossStreamKerning { get; private set; }

    private static bool HasCrossStreamSubtable(ReadOnlySpan<byte> table)
    {
        var isApple = table.Length >= 8 && FontBinary.UInt32(table, 0) == 0x00010000;
        if (!isApple && (table.Length < HeaderLength || FontBinary.UInt16(table, 0) != 0))
            return false;

        long count = isApple ? FontBinary.UInt32(table, 4) : FontBinary.UInt16(table, 2);
        if (count > MaxSubtables)
            return false;

        long offset = isApple ? 8 : HeaderLength;
        for (var i = 0L; i < count && offset + 8 <= table.Length; i++)
        {
            // Apple: a 32-bit length, then the coverage (0x4000: cross-stream). OpenType: a version, a 16-bit length,
            // then the coverage (bit 2: cross-stream).
            var length = isApple ? FontBinary.UInt32(table, (int)offset) : GetSubtableLength(table, (int)offset);
            var coverage = FontBinary.UInt16(table, (int)offset + 4);
            if (isApple ? (coverage & 0x4000) != 0 : (coverage & 0x04) != 0)
                return true;

            if (length < (isApple ? 8 : SubtableHeaderLength))
                break;

            offset += length;
        }

        return false;
    }

    public static KernTable Read(ReadOnlySpan<byte> table)
    {
        var result = ReadPairs(table);
        result.HasCrossStreamKerning = HasCrossStreamSubtable(table);
        return result;
    }

    private static KernTable ReadPairs(ReadOnlySpan<byte> table)
    {
        if (table.Length >= 8 && FontBinary.UInt32(table, 0) == 0x00010000)
            return ReadAppleTable(table);

        if (table.Length < HeaderLength || FontBinary.UInt16(table, 0) != 0)
            return new KernTable([]);

        var count = FontBinary.UInt16(table, 2);
        if (count > MaxSubtables)
            return new KernTable([]);

        var subtables = new List<Subtable>();
        long offset = HeaderLength;
        for (var i = 0; i < count; i++)
        {
            if (offset + SubtableHeaderLength > table.Length)
                break;

            var header = table.Slice((int)offset, SubtableHeaderLength);
            var length = GetSubtableLength(table, (int)offset);
            var coverage = FontBinary.UInt16(header, 4);
            var format = coverage >> 8;

            // Bit 0: horizontal. Bit 1: minimum values. Bit 2: cross-stream. Bit 3: the values replace the previous ones.
            if (format == 0 && (coverage & 0x07) == 0x01 && offset + SubtableHeaderLength + Format0HeaderLength <= table.Length)
            {
                var pairCount = FontBinary.UInt16(table, (int)offset + SubtableHeaderLength);
                var pairs = offset + SubtableHeaderLength + Format0HeaderLength;
                var pairsLength = (long)pairCount * PairLength;
                if (count == 1)
                {
                    length = Math.Max(length, SubtableHeaderLength + Format0HeaderLength + pairsLength);
                }

                if (pairs + pairsLength <= Math.Min(table.Length, offset + length) && pairCount > 0)
                {
                    subtables.Add(new Subtable((int)pairs, pairCount, IsOverride: (coverage & 0x08) != 0));
                }
            }

            // A subtable shorter than its header would not advance.
            if (length < SubtableHeaderLength)
                break;

            offset += length;
        }

        return new KernTable([.. subtables]);
    }

    /// <summary>
    /// Gets the length of a subtable of version 0: the declared one, or the one of its pairs when they are too many for
    /// the 16 bits of the declared length, which then has the low bits of it.
    /// </summary>
    /// <param name="table">The table, which has the header of the subtable.</param>
    /// <param name="offset">The offset of the subtable.</param>
    private static long GetSubtableLength(ReadOnlySpan<byte> table, int offset)
    {
        var declared = FontBinary.UInt16(table, offset + 2);
        var format = FontBinary.UInt16(table, offset + 4) >> 8;
        if (format != 0 || offset + SubtableHeaderLength + Format0HeaderLength > table.Length)
            return declared;

        var length = SubtableHeaderLength + Format0HeaderLength + (FontBinary.UInt16(table, offset + SubtableHeaderLength) * PairLength);
        return length > ushort.MaxValue && (length & ushort.MaxValue) == declared && length <= table.Length - offset ? length : declared;
    }

    /// <summary>
    /// Reads version 1.0 of the table: a 32-bit version and count, then subtables whose header is a 32-bit length, a
    /// coverage (bit 15: vertical, bit 14: cross-stream, bit 13: variation; the low byte is the format) and a tuple
    /// index. The data of format 0 is the one of version 0.
    /// </summary>
    private static KernTable ReadAppleTable(ReadOnlySpan<byte> table)
    {
        const int AppleHeaderLength = 8;
        const int AppleSubtableHeaderLength = 8;
        var count = FontBinary.UInt32(table, 4);
        if (count > MaxSubtables)
            return new KernTable([]);

        var subtables = new List<Subtable>();
        long offset = AppleHeaderLength;
        for (var i = 0L; i < count; i++)
        {
            if (offset + AppleSubtableHeaderLength > table.Length)
                break;

            long length = FontBinary.UInt32(table, (int)offset);
            var coverage = FontBinary.UInt16(table, (int)offset + 4);
            if ((coverage & 0xFF) == 0 && (coverage & 0xE000) == 0 && offset + AppleSubtableHeaderLength + Format0HeaderLength <= table.Length)
            {
                var pairCount = FontBinary.UInt16(table, (int)offset + AppleSubtableHeaderLength);
                var pairs = offset + AppleSubtableHeaderLength + Format0HeaderLength;
                var pairsLength = (long)pairCount * PairLength;
                if (pairs + pairsLength <= Math.Min(table.Length, offset + length) && pairCount > 0)
                {
                    subtables.Add(new Subtable((int)pairs, pairCount, IsOverride: false));
                }
            }

            // A subtable shorter than its header would not advance.
            if (length < AppleSubtableHeaderLength)
                break;

            offset += length;
        }

        return new KernTable([.. subtables]);
    }

    /// <summary>Gets the adjustment of the advance of a glyph when another glyph follows it, in font units.</summary>
    public int GetAdjustment(ReadOnlySpan<byte> table, int left, int right)
    {
        var result = 0;
        var key = ((uint)left << 16) | (uint)right;
        foreach (var subtable in _subtables)
        {
            var low = 0;
            var high = subtable.PairCount - 1;
            while (low <= high)
            {
                var middle = (low + high) >>> 1;
                var position = subtable.Pairs + (middle * PairLength);
                var pair = FontBinary.UInt32(table, position);
                if (pair == key)
                {
                    var value = FontBinary.Int16(table, position + 4);
                    result = subtable.IsOverride ? value : result + value;
                    break;
                }

                if (pair < key)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle - 1;
                }
            }
        }

        return result;
    }

    private readonly record struct Subtable(int Pairs, int PairCount, bool IsOverride);
}
