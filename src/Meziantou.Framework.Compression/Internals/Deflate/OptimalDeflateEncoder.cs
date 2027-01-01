using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

// Compiled into Meziantou.Framework.Compression and Meziantou.Framework.Imaging, internal to each, in the namespace of each library.
#if MEZIANTOU_FRAMEWORK_IMAGING
namespace Meziantou.Framework.Imaging.Internals.Deflate;
#else
namespace Meziantou.Framework.Compression.Internals.Deflate;
#endif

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

    /// <summary>The number of lengths of a match from which the costs are compared with vectors.</summary>
    private const int MinVectorizedLengths = 4;

    /// <summary>The size of the segment, relative to the one of its literals, under which the matches save too much for literals to be better.</summary>
    private const double MaxLiteralsGain = 0.8;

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
    private int[] _matchStarts = [];
    private DeflateMatch[] _matches = [];

    /// <summary>The price from each position of the segment to the end of the block, modulo 2^32.</summary>
    private uint[] _costs = [];

    /// <summary>The literal or the match to use at each position of the segment.</summary>
    private DeflateMatch[] _choices = [];
    private DeflateMatch[] _bestChoices = [];

    // The split of the segment: the units the blocks are made of, and the position of the end of the first units
    private readonly DeflateBlockSplitter _splitter;
    private readonly int[] _unitEnds;

    /// <summary>The Huffman codes of the block whose end is not written yet, when <see cref="_isBlockOpen"/> is set.</summary>
    private readonly byte[] _openLiteralLengths = new byte[DeflateConstants.LiteralLengthSymbolCount];
    private readonly byte[] _openDistanceLengths = new byte[DeflateConstants.DistanceSymbolCount];
    private bool _isBlockOpen;

    private byte[] _buffer = [];
    private int _segmentStart;
    private int _segmentLength;

    /// <summary>The length of the longest segment that the buffers can contain.</summary>
    private int _segmentCapacity;
    private bool _disposed;

    /// <param name="settings">The parameters.</param>
    /// <param name="deflate64">Whether to encode Deflate64 data: the window has 64 KiB.</param>
    public OptimalDeflateEncoder(DeflateEncoderSettings settings, bool deflate64)
    {
        _settings = settings;
        _matchFinder = DeflateMatchFinder.Create(deflate64, MaxSegmentLength, settings.NiceLength, settings.Depth);
        _prices.SetDefault();
        var maxUnitCount = MaxSegmentLength / settings.SplitUnitLength;
        _splitter = new DeflateBlockSplitter(maxUnitCount);
        _unitEnds = new int[maxUnitCount + 1];
    }

    /// <summary>Gets an upper bound of the memory that an encoder uses for an input of this length, mostly pooled buffers.</summary>
    public static long GetMaxMemory(long inputLength)
    {
        // The tables of the match finder, the counts of the splitter, the output, and the objects
        const int FixedBytes = 2 << 20;

        // The buffers of a segment (EnsureSegmentCapacity), whose lengths the pool rounds up to a power of two, then the input
        var length = Math.Clamp(inputLength, 0, MaxSegmentLength);
        var matchCount = Math.Min((length * (DeflateConstants.MaxMatchLength + 1)) + DeflateConstants.MaxMatchLength, MaxMatchCount);
        var items = RoundUp(matchCount) + (2 * RoundUp(length + 1)) + (2 * RoundUp(length));
        return FixedBytes + (items * sizeof(int)) + RoundUp(4 * length);

        static long RoundUp(long value) => (long)BitOperations.RoundUpToPowerOf2((ulong)value);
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
        var length = Math.Min(_matchFinder.Available, MaxSegmentLength);
        if (length == 0)
        {
            // No input at all: a segment that leaves a block open is followed by another one that is not empty
            Debug.Assert(!_isBlockOpen);
            WriteEmptyFinalBlock();
            return;
        }

        EnsureSegmentCapacity(length);
        length = _matchFinder.FindMatches(length, _matchStarts, _matches);
        _segmentLength = length;

        // The first prices are those of the previous block
        RefineMatches(length, _settings.SplitPasses);
        SplitIntoBlocks(length);
        if (_settings.TryLiterals)
        {
            TryLiterals(length);
        }

        EncodeBlocks(length, finishing && _matchFinder.Available == 0);
    }

    /// <summary>Chooses the matches of the segment with the current prices, then again with the prices that each choice gives.</summary>
    private void RefineMatches(int length, int passes)
    {
        for (var pass = 0; pass < passes; pass++)
        {
            ChooseMatches(0, length);
            CountSymbols(0, length);
            _prices.SetFromFrequencies(DeflateSymbolCounts.LiteralsAndLengths(_counts), DeflateSymbolCounts.Distances(_counts));
        }

        ChooseMatches(0, length);
    }

    /// <summary>Chooses the matches again from the prices of the literals, and keeps the choice whose estimated size is the smallest.</summary>
    private void TryLiterals(int length)
    {
        var bits = GetEstimatedBitCount();
        Array.Clear(_counts);
        var literals = _counts.AsSpan(0, DeflateConstants.EndOfBlock);
        foreach (var value in _buffer.AsSpan(_segmentStart, length))
        {
            literals[value]++;
        }

        var literalBits = length * DeflateMath.Log2(length);
        foreach (var count in literals)
        {
            if (count != 0)
            {
                literalBits -= count * DeflateMath.Log2(count);
            }
        }

        // A code has a bit at least: under it, the entropy says nothing about the size of the literals
        if (literalBits < length || bits < literalBits * MaxLiteralsGain)
            return;

        (_choices, _bestChoices) = (_bestChoices, _choices);
        _prices.SetFromLiteralFrequencies(literals);
        RefineMatches(length, passes: 1);
        SplitIntoBlocks(length);
        if (GetEstimatedBitCount() >= bits)
        {
            (_choices, _bestChoices) = (_bestChoices, _choices);
            SplitIntoBlocks(length);
        }
    }

    /// <summary>Rents the buffers of a segment: those of a short input are small.</summary>
    private void EnsureSegmentCapacity(int length)
    {
        if (length <= _segmentCapacity)
            return;

        ReturnSegmentBuffers();

        // A position has at most a match per candidate of the tree, and the closest match of 3 bytes: a short segment always has
        // enough room for its matches, so the length of the buffer does not change the output
        var maxMatchesPerPosition = Math.Min(_settings.Depth, DeflateConstants.MaxMatchLength) + 1;
        var matchCount = Math.Min(((long)length * maxMatchesPerPosition) + DeflateConstants.MaxMatchLength, MaxMatchCount);
        _matches = ArrayPool<DeflateMatch>.Shared.Rent((int)matchCount);
        _matchStarts = ArrayPool<int>.Shared.Rent(length + 1);
        _costs = ArrayPool<uint>.Shared.Rent(length + 1);
        _choices = ArrayPool<DeflateMatch>.Shared.Rent(length);
        _bestChoices = ArrayPool<DeflateMatch>.Shared.Rent(length);
        _segmentCapacity = length;
    }

    private void ReturnSegmentBuffers()
    {
        _segmentCapacity = 0;
        Return(ref _matches);
        Return(ref _matchStarts);
        Return(ref _costs);
        Return(ref _choices);
        Return(ref _bestChoices);

        static void Return<T>(ref T[] buffer)
        {
            if (buffer.Length > 0)
            {
                ArrayPool<T>.Shared.Return(buffer);
                buffer = [];
            }
        }
    }

    /// <summary>Computes the cheapest sequence of literals and matches of a part of the segment, from its end.</summary>
    private void ChooseMatches(int start, int end)
    {
        // The tables have an item per position of the segment, per byte, per length or per distance symbol
        Debug.Assert(start >= 0 && end <= _choices.Length && end < _costs.Length && _segmentStart + end <= _buffer.Length);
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
            uint cost = 0;
            Unsafe.Add(ref costs, end) = cost;
            var matchEnd = Unsafe.Add(ref matchStarts, end);
            for (var i = end - 1; i >= start; i--)
            {
                cost += Unsafe.Add(ref literalPrices, (int)Unsafe.Add(ref buffer, i));
                var choice = DeflateMatch.Literal;
                var matchStart = Unsafe.Add(ref matchStarts, i);
                if (matchStart != matchEnd)
                {
                    // The smallest difference with the cost of a literal. The lowest bits of the prices are the length: with the
                    // same cost, a literal, then the shortest match, is the smallest. The costs can overflow, not their differences.
                    var best = 1;
                    ref var nextCosts = ref Unsafe.Add(ref costs, i);
                    var maxLength = end - i;

                    // The lengths and the distances of the matches increase: the shortest distance of each length is the best one
                    var length = DeflateConstants.MinMatchLength;
                    for (var matchIndex = matchStart; matchIndex < matchEnd; matchIndex++)
                    {
                        var match = Unsafe.Add(ref matches, matchIndex);
                        var endLength = Math.Min(match.Length, maxLength) + 1;
                        var price = Unsafe.Add(ref distancePrices, match.DistanceSlot) - cost;
                        var matchBest = GetSmallestDifference(ref nextCosts, ref lengthPrices, price, length, endLength, best);
                        if (matchBest < best)
                        {
                            best = matchBest;
                            choice = match;
                        }

                        length = Math.Max(length, endLength);
                    }

                    choice = choice.WithLength(best & DeflatePrices.LengthMask);
                    cost += (uint)(best & ~DeflatePrices.LengthMask);
                    matchEnd = matchStart;
                }

                Unsafe.Add(ref costs, i) = cost;
                Unsafe.Add(ref choices, i) = choice;
            }
        }
    }

    /// <summary>Gets the smallest sum, as a signed number, of a cost, of the price of a length, and of <paramref name="price"/>, for a range of lengths.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetSmallestDifference(ref uint costs, ref uint lengthPrices, uint price, int length, int endLength, int smallest)
    {
        unsafe
        {
            if (Vector128.IsHardwareAccelerated && endLength - length >= MinVectorizedLengths)
            {
                var prices = Vector128.Create(price);
                var result = Vector128.Create(smallest);
                var last = endLength - Vector128<uint>.Count;
                for (; length < last; length += Vector128<uint>.Count)
                {
                    result = Vector128.Min(result, GetDifferences(ref costs, ref lengthPrices, prices, length));
                }

                // The last lengths, some of them may be read twice
                result = Vector128.Min(result, GetDifferences(ref costs, ref lengthPrices, prices, last));
                result = Vector128.Min(result, Vector128.Shuffle(result, Vector128.Create(2, 3, 0, 1)));
                return Vector128.Min(result, Vector128.Shuffle(result, Vector128.Create(1, 0, 3, 2))).ToScalar();
            }

            for (; length < endLength; length++)
            {
                smallest = Math.Min(smallest, (int)(Unsafe.Add(ref costs, length) + Unsafe.Add(ref lengthPrices, length) + price));
            }

            return smallest;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<int> GetDifferences(ref uint costs, ref uint lengthPrices, Vector128<uint> prices, int length)
        {
            unsafe
            {
                return (Vector128.LoadUnsafe(ref costs, (nuint)length) + Vector128.LoadUnsafe(ref lengthPrices, (nuint)length) + prices).AsInt32();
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

    /// <summary>Splits the segment into the blocks whose estimated sizes are the smallest. <see cref="_counts"/> receives the counts of its symbols.</summary>
    private void SplitIntoBlocks(int length)
    {
        var unitLength = _settings.SplitUnitLength;
        _splitter.Clear();
        Array.Clear(_counts);
        for (var position = 0; position < length;)
        {
            // A unit is longer than a match, so each one has symbols
            var unit = _splitter.UnitCount + 1;
            position = AddSymbols(position, Math.Min(unit * unitLength, length), _counts);
            _unitEnds[unit] = position;
            _splitter.AddUnit(_counts);
        }
    }

    /// <summary>Gets the estimated size of the blocks of the segment, once it is split.</summary>
    private double GetEstimatedBitCount()
    {
        double bits = _splitter.EstimatedBits;
        var counts = DeflateSymbolCounts.LiteralsAndLengths(_counts);
        for (var slot = 0; slot < DeflateConstants.LengthExtraBits.Length; slot++)
        {
            bits += (double)counts[DeflateConstants.FirstLengthSymbol + slot] * DeflateConstants.LengthExtraBits[slot];
        }

        counts = DeflateSymbolCounts.Distances(_counts);
        for (var slot = 0; slot < counts.Length; slot++)
        {
            bits += (double)counts[slot] * DeflateConstants.GetDistanceExtraBits(slot);
        }

        return bits;
    }

    /// <summary>Encodes the blocks of the segment.</summary>
    private void EncodeBlocks(int length, bool final)
    {
        var blockEnds = _splitter.GetBlockEnds();
        for (var unit = 0; unit < _splitter.UnitCount;)
        {
            var endUnit = blockEnds[unit];
            var start = _unitEnds[unit];
            var end = _unitEnds[endUnit];
            _splitter.GetCounts(unit, endUnit, _counts);
            _counts[DeflateConstants.EndOfBlock] = 1;
            _prices.SetFromFrequencies(DeflateSymbolCounts.LiteralsAndLengths(_counts), DeflateSymbolCounts.Distances(_counts));
            EncodeBlock(start, end, final && end == length);
            unit = endUnit;
        }
    }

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
        if (_isBlockOpen)
        {
            if (TryContinueBlock(start, end, final, Math.Min(compressedBits, GetStoredBitCount(length))))
                return;

            CloseBlock();
        }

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
            if (_settings.ContinueBlocks && !final && end == _segmentLength)
            {
                WriteSymbols(start, end, bestLiteralLengths, bestDistanceLengths, writeEnd: false);
                bestLiteralLengths.CopyTo(_openLiteralLengths);
                bestDistanceLengths.CopyTo(_openDistanceLengths);
                _isBlockOpen = true;
                return;
            }

            WriteSymbols(start, end, bestLiteralLengths, bestDistanceLengths);
        }
    }

    /// <summary>Writes the data of a block in the open block, unless a new block of <paramref name="newBlockBits"/> is smaller.</summary>
    private bool TryContinueBlock(int start, int end, bool final, long newBlockBits)
    {
        for (var symbol = 0; symbol < _counts.Length; symbol++)
        {
            var codeLength = symbol < _openLiteralLengths.Length ? _openLiteralLengths[symbol] : _openDistanceLengths[symbol - _openLiteralLengths.Length];
            if (_counts[symbol] != 0 && codeLength == 0)
                return false;
        }

        // The end of the block is counted in both cases. The open block is not the final one: an empty block must follow it.
        var bits = GetDataBitCount(_openLiteralLengths, _openDistanceLengths);
        var emptyBlockBits = final ? 3 + FixedLiteralLengths[DeflateConstants.EndOfBlock] : 0;
        if (bits + emptyBlockBits > newBlockBits + _openLiteralLengths[DeflateConstants.EndOfBlock])
            return false;

        _writer.EnsureCapacity((int)(bits / 8));
        WriteSymbols(start, end, _openLiteralLengths, _openDistanceLengths, writeEnd: false);
        if (final || end != _segmentLength)
        {
            CloseBlock();
        }

        if (final)
        {
            WriteEmptyFinalBlock();
        }

        return true;
    }

    /// <summary>Writes the end of the open block.</summary>
    private void CloseBlock()
    {
        Span<ushort> codes = stackalloc ushort[DeflateConstants.LiteralLengthSymbolCount];
        DeflateHuffman.ComputeCodes(_openLiteralLengths, codes);
        _writer.EnsureCapacity(sizeof(ulong));
        _writer.Write(codes[DeflateConstants.EndOfBlock], _openLiteralLengths[DeflateConstants.EndOfBlock]);
        _isBlockOpen = false;
    }

    private void WriteEmptyFinalBlock()
    {
        _writer.EnsureCapacity(sizeof(ulong));
        WriteBlockType(BlockTypeFixed, final: true);
        _writer.Write(0, FixedLiteralLengths[DeflateConstants.EndOfBlock]);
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

    private void WriteSymbols(int start, int end, ReadOnlySpan<byte> literalLengths, ReadOnlySpan<byte> distanceLengths, bool writeEnd = true)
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

        if (writeEnd)
        {
            writer.Write(literalCodes[DeflateConstants.EndOfBlock], literalLengths[DeflateConstants.EndOfBlock]);
        }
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
        ReturnSegmentBuffers();
        _splitter.Dispose();
    }
}
