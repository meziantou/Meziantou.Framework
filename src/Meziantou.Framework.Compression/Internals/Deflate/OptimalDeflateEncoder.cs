using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Compression.Internals.Deflate;

/// <summary>
/// Encodes Deflate or Deflate64 data that is smaller than that of zlib, more slowly. The input is encoded by segments: the matches of every
/// position are found once, then the cheapest sequence of literals and matches is computed several times, with prices that get
/// closer to the Huffman codes. The segment is split where the statistics of its symbols change, and each block is stored, or
/// uses the fixed Huffman codes or its own ones, whichever is the smallest.
/// </summary>
internal sealed class OptimalDeflateEncoder : IDisposable
{
    /// <summary>The maximum length of a segment. The matches do not cross the end of a segment, nor of a block.</summary>
    private const int MaxSegmentLength = 1 << 18;

    /// <summary>The number of matches kept per segment: a segment with more of them is shorter.</summary>
    private const int MaxMatchCount = MaxSegmentLength * 8;

    private const int BlockTypeFixed = 1;
    private const int BlockTypeDynamic = 2;

    private static readonly byte[] FixedLiteralLengths = CreateFixedLiteralLengths();
    private static readonly byte[] FixedDistanceLengths = CreateFixedDistanceLengths();

    private readonly DeflateEncoderSettings _settings;
    private readonly DeflateMatchFinder _matchFinder;
    private readonly DeflateBitWriter _writer = new();
    private readonly DeflatePrices _prices = new();
    private readonly int[] _counts = new int[DeflateSymbolCounts.Length];
    private readonly DeflateBlockHeader _header = new();

    /// <summary>The index in <see cref="_matches"/> of the first match of each position of the segment.</summary>
    private readonly int[] _matchStarts = ArrayPool<int>.Shared.Rent(MaxSegmentLength + 1);
    private readonly DeflateMatch[] _matches = ArrayPool<DeflateMatch>.Shared.Rent(MaxMatchCount);

    /// <summary>The price from each position of the segment to the end of the block.</summary>
    private readonly uint[] _costs = ArrayPool<uint>.Shared.Rent(MaxSegmentLength + 1);

    /// <summary>The literal or the match to use at each position of the segment.</summary>
    private DeflateMatch[] _choices = ArrayPool<DeflateMatch>.Shared.Rent(MaxSegmentLength);
    private DeflateMatch[] _bestChoices = ArrayPool<DeflateMatch>.Shared.Rent(MaxSegmentLength);

    // The split of the segment: the counts and the end of the first units, and the best split that ends after each of them
    private readonly int[] _unitCounts;
    private readonly int[] _unitEnds;
    private readonly int[] _splitStarts;
    private readonly float[] _splitBits;

    private byte[] _buffer = [];
    private int _segmentStart;
    private bool _disposed;

    /// <param name="settings">The parameters.</param>
    /// <param name="deflate64">Whether to encode Deflate64 data: the window has 64 KiB.</param>
    public OptimalDeflateEncoder(DeflateEncoderSettings settings, bool deflate64)
    {
        _settings = settings;
        _matchFinder = DeflateMatchFinder.Create(deflate64, MaxSegmentLength, settings.NiceLength, settings.Depth);
        _prices.SetDefault();
        var maxUnitCount = MaxSegmentLength / settings.SplitUnitLength;
        _unitCounts = ArrayPool<int>.Shared.Rent((maxUnitCount + 1) * DeflateSymbolCounts.Length);
        _unitEnds = new int[maxUnitCount + 1];
        _splitStarts = new int[maxUnitCount + 1];
        _splitBits = new float[maxUnitCount + 1];
    }

    /// <summary>Adds input, and writes the segments that are complete.</summary>
    public void Write(ReadOnlySpan<byte> data, Stream output)
    {
        while (!data.IsEmpty)
        {
            data = data[_matchFinder.Append(data)..];
            while (_matchFinder.Available > MaxSegmentLength + DeflateMatchFinder.LookAhead)
            {
                EncodeSegment(finishing: false);
                _writer.WriteTo(output);
            }
        }
    }

    /// <summary>Writes the input that is left, and the end of the data.</summary>
    public void Finish(Stream output)
    {
        do
        {
            EncodeSegment(finishing: true);
        }
        while (_matchFinder.Available > 0);

        _writer.AlignToByte();
        _writer.WriteTo(output);
    }

    private void EncodeSegment(bool finishing)
    {
        _buffer = _matchFinder.Buffer;
        _segmentStart = _matchFinder.Position;
        var length = _matchFinder.FindMatches(Math.Min(_matchFinder.Available, MaxSegmentLength), _matchStarts, _matches);
        if (length == 0)
        {
            // No input at all: the end of an empty block
            _writer.EnsureCapacity(sizeof(ulong));
            WriteBlockType(BlockTypeFixed, final: true);
            _writer.Write(0, FixedLiteralLengths[DeflateConstants.EndOfBlock]);
            return;
        }

        // The first prices are those of the previous block
        for (var pass = 0; pass < _settings.SplitPasses; pass++)
        {
            ChooseMatches(0, length);
            CountSymbols(0, length);
            _prices.SetFromFrequencies(DeflateSymbolCounts.LiteralsAndLengths(_counts), DeflateSymbolCounts.Distances(_counts));
        }

        ChooseMatches(0, length);
        EncodeBlocks(length, finishing && _matchFinder.Available == 0);
    }

    /// <summary>Computes the cheapest sequence of literals and matches of a part of the segment, from its end.</summary>
    private void ChooseMatches(int start, int end)
    {
        // The tables have an item per position of the segment, per byte, per length or per distance symbol
        Debug.Assert(start >= 0 && end <= MaxSegmentLength && _segmentStart + end <= _buffer.Length);
        unsafe
        {
            ref var buffer = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _segmentStart);
            ref var costs = ref MemoryMarshal.GetArrayDataReference(_costs);
            ref var choices = ref MemoryMarshal.GetArrayDataReference(_choices);
            ref var matches = ref MemoryMarshal.GetArrayDataReference(_matches);
            ref var matchStarts = ref MemoryMarshal.GetArrayDataReference(_matchStarts);
            ref var literalPrices = ref MemoryMarshal.GetArrayDataReference(_prices.Literals);
            ref var lengthPrices = ref MemoryMarshal.GetArrayDataReference(_prices.Lengths);
            ref var distancePrices = ref MemoryMarshal.GetArrayDataReference(_prices.Distances);
            Unsafe.Add(ref costs, end) = 0;
            var matchEnd = Unsafe.Add(ref matchStarts, end);
            for (var i = end - 1; i >= start; i--)
            {
                ref var cost = ref Unsafe.Add(ref costs, i);
                var bestCost = Unsafe.Add(ref cost, 1) + Unsafe.Add(ref literalPrices, (int)Unsafe.Add(ref buffer, i));
                var choice = DeflateMatch.Literal;
                var matchStart = Unsafe.Add(ref matchStarts, i);
                if (matchStart != matchEnd)
                {
                    // The lengths and the distances of the matches increase: the shortest distance of each length is the best one
                    var length = DeflateConstants.MinMatchLength;
                    for (var matchIndex = matchStart; matchIndex < matchEnd; matchIndex++)
                    {
                        var match = Unsafe.Add(ref matches, matchIndex);
                        var maxLength = Math.Min(match.Length, end - i);
                        var distancePrice = Unsafe.Add(ref distancePrices, match.DistanceSlot);
                        for (; length <= maxLength; length++)
                        {
                            var matchCost = distancePrice + Unsafe.Add(ref lengthPrices, length) + Unsafe.Add(ref cost, length);
                            if (matchCost < bestCost)
                            {
                                bestCost = matchCost;
                                choice = match.WithLength(length);
                            }
                        }
                    }

                    matchEnd = matchStart;
                }

                cost = bestCost;
                Unsafe.Add(ref choices, i) = choice;
            }
        }
    }

    /// <summary>Counts the symbols of a block, with its end.</summary>
    private void CountSymbols(int start, int end)
    {
        Array.Clear(_counts);
        AddSymbols(start, end, _counts);
        _counts[DeflateConstants.EndOfBlock] = 1;
    }

    /// <summary>Counts the symbols from a position, and returns the first position from <paramref name="end"/> that is not inside a match.</summary>
    private int AddSymbols(int position, int end, Span<int> counts)
    {
        var choices = _choices;
        var literals = _buffer.AsSpan(_segmentStart);
        var lengthSlots = DeflateConstants.LengthSlots;
        var literalAndLengthCounts = DeflateSymbolCounts.LiteralsAndLengths(counts);
        var distanceCounts = DeflateSymbolCounts.Distances(counts);
        while (position < end)
        {
            var choice = choices[position];
            var length = choice.Length;
            if (length == 1)
            {
                literalAndLengthCounts[literals[position]]++;
            }
            else
            {
                literalAndLengthCounts[DeflateConstants.FirstLengthSymbol + lengthSlots[length]]++;
                distanceCounts[choice.DistanceSlot]++;
            }

            position += length;
        }

        return position;
    }

    /// <summary>Splits the segment into the blocks whose estimated sizes are the smallest, and encodes them.</summary>
    private void EncodeBlocks(int length, bool final)
    {
        var unitLength = _settings.SplitUnitLength;
        var unitCount = (length + unitLength - 1) / unitLength;

        // The counts from the start of the segment: those of a block are a difference
        GetUnitCounts(0).Clear();
        for (var i = 1; i <= unitCount; i++)
        {
            GetUnitCounts(i - 1).CopyTo(GetUnitCounts(i));
            _unitEnds[i] = AddSymbols(_unitEnds[i - 1], Math.Min(i * unitLength, length), GetUnitCounts(i));
        }

        _splitBits[0] = 0;
        for (var end = 1; end <= unitCount; end++)
        {
            var bestBits = float.MaxValue;
            var endCounts = GetUnitCounts(end);
            for (var start = 0; start < end; start++)
            {
                // The estimate is only needed when the blocks before do not already take more bits
                if (_splitBits[start] >= bestBits)
                    continue;

                var bits = _splitBits[start] + DeflateSymbolCounts.EstimateBlockBits(GetUnitCounts(start), endCounts);
                if (bits < bestBits)
                {
                    bestBits = bits;
                    _splitStarts[end] = start;
                }
            }

            _splitBits[end] = bestBits;
        }

        // The splits are known from the last one: reverse the links, in the same array
        var next = unitCount;
        for (var i = _splitStarts[unitCount]; next != 0;)
        {
            (_splitStarts[i], i, next) = (next, _splitStarts[i], i);
        }

        for (var i = 0; i < unitCount; i = _splitStarts[i])
        {
            var start = _unitEnds[i];
            var end = _unitEnds[_splitStarts[i]];
            if (start == end)
                continue;

            var startCounts = GetUnitCounts(i);
            var endCounts = GetUnitCounts(_splitStarts[i]);
            for (var symbol = 0; symbol < _counts.Length; symbol++)
            {
                _counts[symbol] = endCounts[symbol] - startCounts[symbol];
            }

            _counts[DeflateConstants.EndOfBlock] = 1;
            _prices.SetFromFrequencies(DeflateSymbolCounts.LiteralsAndLengths(_counts), DeflateSymbolCounts.Distances(_counts));
            EncodeBlock(start, end, final && end == length);
        }
    }

    private Span<int> GetUnitCounts(int index) => _unitCounts.AsSpan(index * DeflateSymbolCounts.Length, DeflateSymbolCounts.Length);

    private void EncodeBlock(int start, int end, bool final)
    {
        Span<byte> literalLengths = stackalloc byte[DeflateConstants.LiteralLengthSymbolCount];
        Span<byte> distanceLengths = stackalloc byte[DeflateConstants.DistanceSymbolCount];
        Span<byte> bestLiteralLengths = stackalloc byte[DeflateConstants.LiteralLengthSymbolCount];
        Span<byte> bestDistanceLengths = stackalloc byte[DeflateConstants.DistanceSymbolCount];
        var dynamicBits = long.MaxValue;
        for (var pass = 1; pass <= _settings.BlockPasses; pass++)
        {
            ChooseMatches(start, end);
            CountSymbols(start, end);
            DeflateHuffman.ComputeLengths(DeflateSymbolCounts.LiteralsAndLengths(_counts), literalLengths, DeflateConstants.MaxCodeLength);
            DeflateHuffman.ComputeLengths(DeflateSymbolCounts.Distances(_counts), distanceLengths, DeflateConstants.MaxCodeLength);
            _header.Create(literalLengths, distanceLengths);
            var bits = _header.BitCount + GetDataBitCount(literalLengths, distanceLengths);

            // The prices do not change anymore, or they alternate between close choices
            if (bits >= dynamicBits)
                break;

            dynamicBits = bits;
            literalLengths.CopyTo(bestLiteralLengths);
            distanceLengths.CopyTo(bestDistanceLengths);
            (_choices, _bestChoices) = (_bestChoices, _choices);
            if (pass < _settings.BlockPasses)
            {
                _prices.SetFromCodeLengths(literalLengths, distanceLengths);
            }
        }

        (_choices, _bestChoices) = (_bestChoices, _choices);
        CountSymbols(start, end);
        var fixedBits = GetDataBitCount(FixedLiteralLengths, FixedDistanceLengths);
        var length = end - start;
        var compressedBits = 3 + Math.Min(dynamicBits, fixedBits);
        if (GetStoredBitCount(length) <= compressedBits)
        {
            WriteStoredBlocks(_buffer.AsSpan(_segmentStart + start, length), final);
            return;
        }

        _writer.EnsureCapacity((int)(compressedBits / 8));
        if (fixedBits <= dynamicBits)
        {
            WriteBlockType(BlockTypeFixed, final);
            WriteSymbols(start, end, FixedLiteralLengths, FixedDistanceLengths);
        }
        else
        {
            WriteBlockType(BlockTypeDynamic, final);
            _header.Create(bestLiteralLengths, bestDistanceLengths);
            _header.Write(_writer);
            WriteSymbols(start, end, bestLiteralLengths, bestDistanceLengths);
        }
    }

    /// <summary>Gets the number of bits of the symbols of the block, with its end.</summary>
    private long GetDataBitCount(ReadOnlySpan<byte> literalLengths, ReadOnlySpan<byte> distanceLengths)
    {
        long bits = 0;
        var counts = DeflateSymbolCounts.LiteralsAndLengths(_counts);
        for (var i = 0; i < counts.Length; i++)
        {
            bits += (long)counts[i] * literalLengths[i];
        }

        for (var slot = 0; slot < DeflateConstants.LengthExtraBits.Length; slot++)
        {
            bits += (long)counts[DeflateConstants.FirstLengthSymbol + slot] * DeflateConstants.LengthExtraBits[slot];
        }

        counts = DeflateSymbolCounts.Distances(_counts);
        for (var slot = 0; slot < counts.Length; slot++)
        {
            bits += (long)counts[slot] * (distanceLengths[slot] + DeflateConstants.GetDistanceExtraBits(slot));
        }

        return bits;
    }

    /// <summary>Gets the number of bits of stored blocks, from the current position in the output.</summary>
    private long GetStoredBitCount(int length)
    {
        // The type is followed by zeros up to the end of the byte, then by the length and its complement: 5 bytes, or 6 for the
        // first block when the type does not fit in the current byte, minus the bits already written
        var blockCount = (length + DeflateConstants.MaxStoredLength - 1) / DeflateConstants.MaxStoredLength;
        return ((long)(length + (blockCount * 5) + (_writer.BitOffset > 5 ? 1 : 0)) * 8) - _writer.BitOffset;
    }

    private void WriteStoredBlocks(ReadOnlySpan<byte> data, bool final)
    {
        while (!data.IsEmpty)
        {
            var length = Math.Min(data.Length, DeflateConstants.MaxStoredLength);
            _writer.EnsureCapacity(length);
            WriteBlockType(0, final && length == data.Length);
            _writer.AlignToByte();
            _writer.Write((uint)length | ((uint)(ushort)~length << 16), 32);
            _writer.WriteBytes(data[..length]);
            data = data[length..];
        }
    }

    private void WriteBlockType(int type, bool final) => _writer.Write((final ? 1u : 0u) | ((uint)type << 1), 3);

    private void WriteSymbols(int start, int end, ReadOnlySpan<byte> literalLengths, ReadOnlySpan<byte> distanceLengths)
    {
        Span<ushort> literalCodes = stackalloc ushort[FixedLiteralLengths.Length];
        Span<ushort> distanceCodes = stackalloc ushort[DeflateConstants.DistanceSymbolCount];
        DeflateHuffman.ComputeCodes(literalLengths, literalCodes);
        DeflateHuffman.ComputeCodes(distanceLengths, distanceCodes);

        var writer = _writer;
        var choices = _choices;
        var literals = _buffer.AsSpan(_segmentStart);
        var lengthSlots = DeflateConstants.LengthSlots;
        for (var i = start; i < end;)
        {
            var choice = choices[i];
            var length = choice.Length;
            if (length == 1)
            {
                var literal = literals[i];
                writer.Write(literalCodes[literal], literalLengths[literal]);
                i++;
                continue;
            }

            // At most 15 + 5 + 15 + 14 bits
            var lengthSlot = lengthSlots[length];
            var symbol = DeflateConstants.FirstLengthSymbol + lengthSlot;
            ulong bits = literalCodes[symbol];
            var bitCount = (int)literalLengths[symbol];
            bits |= (ulong)(uint)(length - DeflateConstants.LengthBases[lengthSlot]) << bitCount;
            bitCount += DeflateConstants.LengthExtraBits[lengthSlot];
            var distanceSlot = choice.DistanceSlot;
            bits |= (ulong)distanceCodes[distanceSlot] << bitCount;
            bitCount += distanceLengths[distanceSlot];
            bits |= (ulong)(uint)(choice.Distance - DeflateConstants.GetDistanceBase(distanceSlot)) << bitCount;
            bitCount += DeflateConstants.GetDistanceExtraBits(distanceSlot);
            writer.Write(bits, bitCount);
            i += length;
        }

        writer.Write(literalCodes[DeflateConstants.EndOfBlock], literalLengths[DeflateConstants.EndOfBlock]);
    }

    private static byte[] CreateFixedLiteralLengths()
    {
        // 288 symbols: the last 2 are never used, but they are a part of the code
        var lengths = new byte[288];
        lengths.AsSpan(0, 144).Fill(8);
        lengths.AsSpan(144, 112).Fill(9);
        lengths.AsSpan(256, 24).Fill(7);
        lengths.AsSpan(280).Fill(8);
        return lengths;
    }

    private static byte[] CreateFixedDistanceLengths()
    {
        var lengths = new byte[DeflateConstants.DistanceSymbolCount];
        lengths.AsSpan().Fill(5);
        return lengths;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _matchFinder.Dispose();
        _writer.Dispose();
        ArrayPool<int>.Shared.Return(_matchStarts);
        ArrayPool<DeflateMatch>.Shared.Return(_matches);
        ArrayPool<uint>.Shared.Return(_costs);
        ArrayPool<DeflateMatch>.Shared.Return(_choices);
        ArrayPool<DeflateMatch>.Shared.Return(_bestChoices);
        ArrayPool<int>.Shared.Return(_unitCounts);
    }
}
