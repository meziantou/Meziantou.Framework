using System.Numerics;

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

    /// <summary>
    /// The bits 0 to 5 of an entry: the number of bits of the symbol, which are its code and the extra bits that follow it, to
    /// add to the value. A shift of a 64-bit integer uses these bits only, so that an entry can be the number of bits to shift.
    /// </summary>
    public const uint TotalLengthMask = 0x3F;

    /// <summary>The bits 8 to 11 of an entry: the length of the code.</summary>
    public const int CodeLengthShift = 8;
    public const uint CodeLengthMask = 0xF;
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
    public static uint CreateEntry(int value, int extraBits = 0, uint flags = 0) => ((uint)value << ValueShift) | (uint)extraBits | flags;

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

        // The index is the next bits of the input
        var mainBits = Math.Clamp(maxLength, 1, _maxMainBits);
        var secondBits = Math.Max(0, maxLength - mainBits);
        _mainBits = mainBits;
        _secondBits = secondBits;
        var entries = _entries.AsSpan();
        var main = entries[..(1 << mainBits)];
        var end = main.Length;

        // The next code, whose first bit is the lowest one. The codes of a length follow the ones of the previous length
        var code = 0;
        var index = 0;

        // The table for the codes of a length is the one of the previous length, twice. An entry that is not set is 0
        main[0] = 0;
        for (var length = 1; length <= mainBits; length++)
        {
            var half = 1 << (length - 1);
            main[..half].CopyTo(main[half..]);
            foreach (var symbol in _sorted.AsSpan(index, counts[length]))
            {
                main[code] = CreateCodeEntry(symbolEntries[symbol], length);
                code = GetNextCode(code, length);
            }

            index += counts[length];
        }

        for (var length = mainBits + 1; length <= maxLength; length++)
        {
            foreach (var symbol in _sorted.AsSpan(index, counts[length]))
            {
                ref var prefix = ref main[code & (main.Length - 1)];
                if (prefix is 0)
                {
                    prefix = CreateEntry(end, flags: SecondTableFlag);
                    entries.Slice(end, 1 << secondBits).Clear();
                    end += 1 << secondBits;
                }

                var table = entries.Slice((int)(prefix >> ValueShift), 1 << secondBits);
                var entry = CreateCodeEntry(symbolEntries[symbol], length);
                for (var i = code >> mainBits; i < table.Length; i += 1 << (length - mainBits))
                {
                    table[i] = entry;
                }

                code = GetNextCode(code, length);
            }

            index += counts[length];
        }

        return maxLength > 0;
    }

    /// <summary>Gets the tables, to look up codes with <see cref="Lookup"/>.</summary>
    public (uint[] Entries, int MainBits, uint MainMask, uint SecondMask) GetTables() => (_entries, _mainBits, (1u << _mainBits) - 1, (1u << _secondBits) - 1);

    /// <summary>Returns the entry of the code at the start of <paramref name="bits"/>, or 0 when there is none.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public static uint Lookup(uint[] entries, int mainBits, uint mainMask, uint secondMask, ulong bits)
    {
        var entry = entries[(int)((uint)bits & mainMask)];
        if ((entry & SecondTableFlag) is not 0)
        {
            entry = entries[(int)((entry >> ValueShift) + ((uint)(bits >> mainBits) & secondMask))];
        }

        return entry;
    }

    /// <summary>Adds the length of the code to the entry of a symbol.</summary>
    private static uint CreateCodeEntry(uint symbolEntry, int length) => symbolEntry + (uint)(length | (length << CodeLengthShift));

    /// <summary>Adds 1 to a code whose bits are reversed: the first bit of the code is its lowest bit.</summary>
    private static int GetNextCode(int code, int length)
    {
        var zeros = ~code & ((1 << length) - 1);

        // The last code of the length: no code follows it
        if (zeros is 0)
            return 0;

        var bit = 1 << BitOperations.Log2((uint)zeros);
        return (code & (bit - 1)) | bit;
    }
}
