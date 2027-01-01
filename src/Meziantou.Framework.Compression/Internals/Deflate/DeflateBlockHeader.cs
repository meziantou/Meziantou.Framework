// Compiled into Meziantou.Framework.Compression and Meziantou.Framework.Imaging, internal to each, in the namespace of each library.
#if MEZIANTOU_FRAMEWORK_IMAGING
namespace Meziantou.Framework.Imaging.Internals.Deflate;
#else
namespace Meziantou.Framework.Compression.Internals.Deflate;
#endif

/// <summary>The description of the Huffman codes of a dynamic block: the lengths of the codes, with their runs, as Huffman codes.</summary>
internal sealed class DeflateBlockHeader
{
    private const int RepeatPrevious = 16;
    private const int RepeatZero = 17;
    private const int RepeatZeroLong = 18;
    private const int SymbolBits = 5;

    /// <summary>The symbols, with their extra bits from <see cref="SymbolBits"/>.</summary>
    private readonly ushort[] _symbols = new ushort[DeflateSymbolCounts.Length];
    private readonly byte[] _lengths = new byte[DeflateConstants.CodeLengthSymbolCount];
    private readonly int[] _counts = new int[DeflateConstants.CodeLengthSymbolCount];
    private int _symbolCount;
    private int _literalCodeCount;
    private int _distanceCodeCount;
    private int _lengthCount;

    /// <summary>Gets the number of bits of the description.</summary>
    public int BitCount { get; private set; }

    public void Create(ReadOnlySpan<byte> literalLengths, ReadOnlySpan<byte> distanceLengths)
    {
        _literalCodeCount = Math.Max(literalLengths.LastIndexOfAnyExcept((byte)0) + 1, DeflateConstants.FirstLengthSymbol);
        _distanceCodeCount = Math.Max(distanceLengths.LastIndexOfAnyExcept((byte)0) + 1, 1);

        // The runs can go from the lengths of the first code to the ones of the second code
        Span<byte> lengths = stackalloc byte[DeflateSymbolCounts.Length];
        literalLengths[.._literalCodeCount].CopyTo(lengths);
        distanceLengths[.._distanceCodeCount].CopyTo(lengths[_literalCodeCount..]);
        AddRuns(lengths[..(_literalCodeCount + _distanceCodeCount)]);

        DeflateHuffman.ComputeLengths(_counts, _lengths, DeflateConstants.MaxCodeLengthCodeLength);
        _lengthCount = DeflateConstants.CodeLengthSymbolCount;
        while (_lengthCount > 4 && _lengths[DeflateConstants.CodeLengthOrder[_lengthCount - 1]] == 0)
        {
            _lengthCount--;
        }

        BitCount = 14 + (3 * _lengthCount);
        for (var i = 0; i < _counts.Length; i++)
        {
            BitCount += _counts[i] * (_lengths[i] + GetExtraBits(i));
        }
    }

    public void Write(DeflateBitWriter writer)
    {
        writer.EnsureCapacity(BitCount / 8);
        writer.Write((uint)(_literalCodeCount - DeflateConstants.FirstLengthSymbol) | ((uint)(_distanceCodeCount - 1) << 5) | ((uint)(_lengthCount - 4) << 10), 14);
        foreach (var symbol in DeflateConstants.CodeLengthOrder[.._lengthCount])
        {
            writer.Write(_lengths[symbol], 3);
        }

        Span<ushort> codes = stackalloc ushort[DeflateConstants.CodeLengthSymbolCount];
        DeflateHuffman.ComputeCodes(_lengths, codes);
        foreach (var item in _symbols.AsSpan(0, _symbolCount))
        {
            var symbol = item & ((1 << SymbolBits) - 1);
            writer.Write(codes[symbol] | ((uint)(item >> SymbolBits) << _lengths[symbol]), _lengths[symbol] + GetExtraBits(symbol));
        }
    }

    private void AddRuns(ReadOnlySpan<byte> lengths)
    {
        Array.Clear(_counts);
        _symbolCount = 0;
        while (!lengths.IsEmpty)
        {
            var value = lengths[0];
            var run = lengths.IndexOfAnyExcept(value);
            if (run < 0)
            {
                run = lengths.Length;
            }

            lengths = lengths[run..];
            if (value == 0)
            {
                while (run >= 11)
                {
                    var repeat = Math.Min(run, 138);
                    Add(RepeatZeroLong, repeat - 11);
                    run -= repeat;
                }

                if (run >= 3)
                {
                    Add(RepeatZero, run - 3);
                    run = 0;
                }
            }
            else
            {
                Add(value, 0);
                run--;
                while (run >= 3)
                {
                    // Runs of 7 and 8 are 2 repeats: a repeat of 6 would leave 1 or 2 lengths alone
                    var repeat = run is 7 or 8 ? run - 3 : Math.Min(run, 6);
                    Add(RepeatPrevious, repeat - 3);
                    run -= repeat;
                }
            }

            for (; run > 0; run--)
            {
                Add(value, 0);
            }
        }
    }

    private void Add(int symbol, int extraBits)
    {
        _symbols[_symbolCount++] = (ushort)(symbol | (extraBits << SymbolBits));
        _counts[symbol]++;
    }

    private static int GetExtraBits(int symbol) => symbol switch
    {
        RepeatPrevious => 2,
        RepeatZero => 3,
        RepeatZeroLong => 7,
        _ => 0,
    };
}
