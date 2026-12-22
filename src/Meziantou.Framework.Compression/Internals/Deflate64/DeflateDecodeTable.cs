namespace Meziantou.Framework.Compression.Internals.Deflate64;

/// <summary>
/// The lookup tables of a Huffman code of Deflate: a main table for the first bits of the code, and a second table for each
/// prefix of the longer codes. An entry contains what the symbol means, so that decoding it takes one or two lookups.
/// </summary>
internal sealed class DeflateDecodeTable
{
    /// <summary>The entry of a literal, whose value is in the bits from <see cref="ValueShift"/>.</summary>
    public const uint LiteralFlag = 0x2000;

    /// <summary>The entry of the end of the block.</summary>
    public const uint EndOfBlockFlag = 0x4000;

    /// <summary>The entry of a symbol that must not be in the data.</summary>
    public const uint InvalidSymbolFlag = 0x8000;

    /// <summary>The entry of a prefix of longer codes: its value is the start of the second table of this prefix.</summary>
    private const uint SecondTableFlag = 0x1000;

    /// <summary>The bits 0 to 3 of an entry: the length of the code.</summary>
    public const uint CodeLengthMask = 0xF;

    /// <summary>The bits 4 to 8 of an entry: the number of extra bits that follow the code, to add to the value.</summary>
    public const int ExtraBitsShift = 4;
    public const uint ExtraBitsMask = 0x1F;
    public const int ValueShift = 16;

    /// <summary>The maximum length of a code.</summary>
    public const int MaxCodeLength = 15;

    private readonly int _maxMainBits;
    private readonly uint[] _entries;
    private readonly ushort[] _sorted;
    private int _mainBits;
    private int _secondBits;

    /// <param name="maxSymbols">The maximum number of symbols.</param>
    /// <param name="mainBits">The maximum number of bits of the index of the main table.</param>
    public DeflateDecodeTable(int maxSymbols, int mainBits)
    {
        _maxMainBits = mainBits;
        _sorted = new ushort[maxSymbols];

        // At worst, each long code has its own prefix
        _entries = new uint[(1 << mainBits) + (maxSymbols << (MaxCodeLength - mainBits))];
    }

    /// <summary>Gets the entry of a symbol.</summary>
    public static uint CreateEntry(int value, int extraBits = 0, uint flags = 0) => ((uint)value << ValueShift) | ((uint)extraBits << ExtraBitsShift) | flags;

    /// <summary>Builds the tables from the lengths of the codes of the symbols (0 for an unused symbol, at most 15).</summary>
    /// <param name="lengths">The lengths of the codes of the symbols.</param>
    /// <param name="symbolEntries">The entry of each symbol, without the length of its code.</param>
    /// <returns><see langword="false"/> when no symbol has a code.</returns>
    /// <exception cref="InvalidDataException">The code is over-subscribed. It can be incomplete: the codes that are not used are errors in the data.</exception>
    public bool Build(ReadOnlySpan<byte> lengths, ReadOnlySpan<uint> symbolEntries)
    {
        Span<int> counts = stackalloc int[MaxCodeLength + 1];
        counts.Clear();
        foreach (var length in lengths)
        {
            counts[length]++;
        }

        counts[0] = 0;
        var maxLength = 0;
        var left = 1;
        Span<int> offsets = stackalloc int[MaxCodeLength + 2];
        offsets[1] = 0;
        for (var length = 1; length <= MaxCodeLength; length++)
        {
            left = (left << 1) - counts[length];
            if (left < 0)
                throw new InvalidDataException("The compressed data have an over-subscribed Huffman code.");

            if (counts[length] is not 0)
            {
                maxLength = length;
            }

            offsets[length + 1] = offsets[length] + counts[length];
        }

        for (var symbol = 0; symbol < lengths.Length; symbol++)
        {
            if (lengths[symbol] is not 0)
            {
                _sorted[offsets[lengths[symbol]]++] = (ushort)symbol;
            }
        }

        // The index is the next bits of the input: the first bit of a code is its lowest bit
        var mainBits = Math.Clamp(maxLength, 1, _maxMainBits);
        var secondBits = Math.Max(0, maxLength - mainBits);
        _mainBits = mainBits;
        _secondBits = secondBits;
        var entries = _entries.AsSpan();
        var main = entries[..(1 << mainBits)];
        main.Clear();
        var end = main.Length;
        var code = 0;
        var index = 0;
        for (var length = 1; length <= maxLength; length++)
        {
            for (var i = 0; i < counts[length]; i++)
            {
                var entry = symbolEntries[_sorted[index++]] | (uint)length;
                var reversed = Reverse(code++, length);
                var table = main;
                var step = length;
                if (length > mainBits)
                {
                    ref var prefix = ref main[reversed & (main.Length - 1)];
                    if (prefix is 0)
                    {
                        prefix = CreateEntry(end, flags: SecondTableFlag);
                        entries.Slice(end, 1 << secondBits).Clear();
                        end += 1 << secondBits;
                    }

                    table = entries.Slice((int)(prefix >> ValueShift), 1 << secondBits);
                    reversed >>= mainBits;
                    step -= mainBits;
                }

                for (var j = reversed; j < table.Length; j += 1 << step)
                {
                    table[j] = entry;
                }
            }

            code <<= 1;
        }

        return maxLength > 0;
    }

    /// <summary>Gets the tables, to look up codes with <see cref="Lookup"/>.</summary>
    public (uint[] Entries, int MainBits, int SecondBits) GetTables() => (_entries, _mainBits, _secondBits);

    /// <summary>Returns the entry of the code at the start of <paramref name="bits"/>, or 0 when there is none.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public static uint Lookup(uint[] entries, int mainBits, int secondBits, ulong bits)
    {
        var entry = entries[(int)((uint)bits & ((1u << mainBits) - 1))];
        if ((entry & SecondTableFlag) is not 0)
        {
            entry = entries[(int)((entry >> ValueShift) + ((uint)(bits >> mainBits) & ((1u << secondBits) - 1)))];
        }

        return entry;
    }

    private static int Reverse(int value, int length)
    {
        var result = 0;
        for (var i = 0; i < length; i++)
        {
            result = (result << 1) | (value & 1);
            value >>= 1;
        }

        return result;
    }
}
