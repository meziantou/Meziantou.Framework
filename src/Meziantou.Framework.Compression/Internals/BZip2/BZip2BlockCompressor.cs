using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.Compression.Internals.BZip2;

/// <summary>
/// Compresses a block of bzip2: the Burrows-Wheeler transform (the rotations are sorted with a suffix array, built with
/// SA-IS, of the smallest rotation of the block), the move-to-front transform and the encoding of the runs of zeros, and up to 6 Huffman tables chosen
/// for each group of 50 symbols, refined 4 times as bzip2 does.
/// </summary>
internal sealed class BZip2BlockCompressor
{
    private const int Iterations = 4;
    private const int MaxEncodedCodeLength = 17;
    private const byte LesserCost = 0;
    private const byte GreaterCost = 15;
    private const int CostBits = 10;
    private const ulong CostMask = (1 << CostBits) - 1;

    private int[] _suffixArray = [];
    private ushort[] _text = [];
    private byte[] _transformed = [];
    private ushort[] _symbols = [];
    private readonly bool[] _used = new bool[256];
    private byte[] _selectors = new byte[BZip2Constants.MaxSelectors];
    private byte[][] _lengths = CreateTables<byte>();
    private byte[]? _bestSelectors;
    private byte[][]? _bestLengths;
    private readonly int[][] _frequencies = CreateTables<int>();
    private readonly uint[][] _codes = CreateTables<uint>();
    private int _origin;
    private int _symbolCount;
    private int _alphabetSize;
    private int _groupCount;

    /// <summary>Transforms the block and chooses its Huffman tables. The block is then written by <see cref="Write"/>.</summary>
    /// <param name="block">The bytes of the block.</param>
    /// <param name="optimizeTableCount">Whether every number of tables is tried, instead of choosing it from the number of symbols.</param>
    /// <returns>The size of the compressed block, in bits.</returns>
    public long Analyze(ReadOnlySpan<byte> block, bool optimizeTableCount)
    {
        _origin = Transform(block);
        var used = _used;
        Array.Clear(used);
        foreach (var value in _transformed.AsSpan(0, block.Length))
        {
            used[value] = true;
        }

        _symbolCount = EncodeMoveToFront(block.Length, used, out var usedCount);
        _alphabetSize = usedCount + 2;

        // The magic number, the CRC, the randomized bit, the row of the block and the bytes used in the block
        var headerSize = 48 + 32 + 1 + 24 + 16;
        for (var i = 0; i < 16; i++)
        {
            if (used.AsSpan(i * 16, 16).Contains(true))
            {
                headerSize += 16;
            }
        }

        return headerSize + ChooseTables(optimizeTableCount);
    }

    /// <summary>Writes the block of the last call to <see cref="Analyze"/>, from its magic number to its last symbol.</summary>
    public void Write(uint crc, bool randomized, BZip2BitWriter writer)
    {
        var used = _used;
        writer.Write(24, (uint)(BZip2Constants.BlockMagic >> 24));
        writer.Write(24, (uint)(BZip2Constants.BlockMagic & 0xFFFFFF));
        writer.Write(32, crc);
        writer.Write(1, randomized ? 1u : 0u);
        writer.Write(24, (uint)_origin);

        // The bytes used in the block, in groups of 16
        uint groups = 0;
        for (var i = 0; i < 16; i++)
        {
            if (used.AsSpan(i * 16, 16).Contains(true))
            {
                groups |= 0x8000u >> i;
            }
        }

        writer.Write(16, groups);
        for (var i = 0; i < 16; i++)
        {
            if ((groups & (0x8000u >> i)) is 0)
                continue;

            uint bits = 0;
            for (var j = 0; j < 16; j++)
            {
                if (used[(i * 16) + j])
                {
                    bits |= 0x8000u >> j;
                }
            }

            writer.Write(16, bits);
        }

        WriteHuffmanData(writer);
    }

    /// <summary>Sorts the rotations of the block and writes the last column to <see cref="_transformed"/>.</summary>
    /// <returns>The row of the block itself.</returns>
    /// <remarks>
    /// The block is rotated to start at its smallest rotation: when the block is not periodic, this rotation is a Lyndon
    /// word, whose rotations are in the order of its suffixes (a suffix that is a prefix of another one is the smaller),
    /// so that a suffix array of the rotated block and a sentinel sorts the rotations. A periodic block, whose rotations
    /// are not all different, is sorted with the suffixes of the block written twice.
    /// </remarks>
    private int Transform(ReadOnlySpan<byte> block)
    {
        var length = block.Length;
        if (_transformed.Length < length)
        {
            _transformed = new byte[length];
        }

        var start = FindSmallestRotation(block, out var periodic);
        var copies = periodic ? 2 : 1;
        var textLength = (copies * length) + 1;
        if (_suffixArray.Length < textLength)
        {
            _suffixArray = new int[textLength];
        }

        if (_text.Length < textLength)
        {
            _text = new ushort[textLength];
        }

        // The symbols are the bytes plus one, and the sentinel is 0
        var text = _text;
        for (var i = 0; i < copies * length; i++)
        {
            var position = start + i;
            while (position >= length)
            {
                position -= length;
            }

            text[i] = (ushort)(block[position] + 1);
        }

        text[copies * length] = 0;
        SuffixArray.Sort(new SuffixArray.UInt16Text(text), _suffixArray, textLength, 257);

        var origin = 0;
        var row = 0;
        var suffixes = _suffixArray;
        var transformed = _transformed;
        for (var i = 1; i < textLength; i++)
        {
            var suffix = suffixes[i];
            if (suffix >= length)
                continue;

            // The rotation of the block that starts at this suffix of the rotated block
            var rotation = suffix + start;
            if (rotation >= length)
            {
                rotation -= length;
            }

            if (rotation is 0)
            {
                origin = row;
                transformed[row++] = block[length - 1];
            }
            else
            {
                transformed[row++] = block[rotation - 1];
            }
        }

        return origin;
    }

    /// <summary>Finds the start of the smallest rotation of the block (the two-pointer algorithm of the minimal string rotation).</summary>
    /// <param name="block">The block.</param>
    /// <param name="periodic">Whether two rotations are equal: the block is a repetition of a shorter string.</param>
    private static int FindSmallestRotation(ReadOnlySpan<byte> block, out bool periodic)
    {
        var length = block.Length;
        periodic = false;
        int i = 0, j = 1, k = 0;
        while (i < length && j < length && k < length)
        {
            var a = i + k;
            if (a >= length)
            {
                a -= length;
            }

            var b = j + k;
            if (b >= length)
            {
                b -= length;
            }

            var difference = block[a] - block[b];
            if (difference is 0)
            {
                k++;
                continue;
            }

            if (difference > 0)
            {
                i += k + 1;
            }
            else
            {
                j += k + 1;
            }

            if (i == j)
            {
                j++;
            }

            k = 0;
        }

        // A block of one byte is not periodic; k reaches the length when the rotations i and j are equal
        periodic = k >= length && length > 1;
        return Math.Min(i, j);
    }

    /// <summary>Encodes the last column with move-to-front, the runs of zeros in bijective base 2 (RUNA, RUNB), and the end of the block.</summary>
    /// <returns>The number of symbols.</returns>
    private int EncodeMoveToFront(int length, bool[] used, out int usedCount)
    {
        Span<byte> map = stackalloc byte[256];
        usedCount = 0;
        for (var i = 0; i < 256; i++)
        {
            if (used[i])
            {
                map[i] = (byte)usedCount++;
            }
        }

        if (_symbols.Length < length + 1)
        {
            _symbols = new ushort[length + 1];
        }

        Span<byte> list = stackalloc byte[256];
        for (var i = 0; i < list.Length; i++)
        {
            list[i] = (byte)i;
        }

        var symbols = _symbols;
        var count = 0;
        var zeros = 0;
        var first = (byte)0;
        foreach (var value in _transformed.AsSpan(0, length))
        {
            var mapped = map[value];
            if (first == mapped)
            {
                zeros++;
                continue;
            }

            if (zeros > 0)
            {
                count = WriteRun(symbols, count, zeros);
                zeros = 0;
            }

            first = mapped;
            symbols[count++] = (ushort)(FindAndMoveToFront(list, mapped) + 1);
        }

        if (zeros > 0)
        {
            count = WriteRun(symbols, count, zeros);
        }

        symbols[count++] = (ushort)(usedCount + 1);
        return count;

        static int WriteRun(ushort[] symbols, int count, int run)
        {
            run--;
            while (true)
            {
                symbols[count++] = (run & 1) is 0 ? (ushort)BZip2Constants.RunA : (ushort)BZip2Constants.RunB;
                if (run < 2)
                    break;

                run = (run - 2) / 2;
            }

            return count;
        }
    }

    /// <summary>Returns the position of <paramref name="value"/> in the list of the 256 bytes, and moves it to the front.</summary>
    /// <remarks>The list is searched and shifted in the same loop, 16 bytes at a time.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int FindAndMoveToFront(Span<byte> list, byte value)
    {
        ref var start = ref list[..256][0];
        var target = Vector128.Create(value);
        var previous = target;
        for (nuint i = 0; i < 256; i += (nuint)Vector128<byte>.Count)
        {
            var current = unsafe(Vector128.LoadUnsafe(ref start, i));
            var shifted = ShiftIn(previous, current);
            var equals = Vector128.Equals(current, target);
            if (equals == Vector128<byte>.Zero)
            {
                unsafe
                {
                    shifted.StoreUnsafe(ref start, i);
                }

                previous = current;
                continue;
            }

            // The bytes after the value do not move
            var index = BitOperations.TrailingZeroCount(equals.ExtractMostSignificantBits());
            var moved = Vector128.LessThanOrEqual(Vector128<byte>.Indices, Vector128.Create((byte)index));
            unsafe
            {
                Vector128.ConditionalSelect(moved, shifted, current).StoreUnsafe(ref start, i);
            }

            return (int)i + index;
        }

        throw new UnreachableException();
    }

    /// <summary>Returns the last byte of <paramref name="previous"/> followed by the first 15 bytes of <paramref name="current"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> ShiftIn(Vector128<byte> previous, Vector128<byte> current)
    {
        if (AdvSimd.IsSupported)
            return AdvSimd.ExtractVector128(previous, current, 15);

        if (Ssse3.IsSupported)
            return Ssse3.AlignRight(current, previous, 15);

        return Vector128.Shuffle(current, Vector128.Create((byte)0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14)).WithElement(0, previous.GetElement(15));
    }

    /// <summary>Chooses the Huffman tables and the one of each group of symbols.</summary>
    /// <returns>The size of the tables, the selectors and the symbols, in bits.</returns>
    private long ChooseTables(bool optimizeTableCount)
    {
        if (!optimizeTableCount)
        {
            _groupCount = _symbolCount switch
            {
                < 200 => 2,
                < 600 => 3,
                < 1200 => 4,
                < 2400 => 5,
                _ => 6,
            };

            return RefineTables(_groupCount);
        }

        // Keep the smallest result, as 7-Zip does when it makes several passes
        var bestSize = long.MaxValue;
        var bestSelectors = _bestSelectors ??= new byte[BZip2Constants.MaxSelectors];
        var bestLengths = _bestLengths ??= CreateTables<byte>();
        for (var groupCount = BZip2Constants.MinGroups; groupCount <= BZip2Constants.MaxGroups; groupCount++)
        {
            var size = RefineTables(groupCount);
            if (size < bestSize)
            {
                bestSize = size;
                _groupCount = groupCount;
                (_selectors, bestSelectors) = (bestSelectors, _selectors);
                (_lengths, bestLengths) = (bestLengths, _lengths);
            }
        }

        (_selectors, _bestSelectors) = (bestSelectors, _selectors);
        (_lengths, _bestLengths) = (bestLengths, _lengths);
        return bestSize;
    }

    private long RefineTables(int groupCount)
    {
        var symbolCount = _symbolCount;
        var alphabetSize = _alphabetSize;
        var symbols = _symbols.AsSpan(0, symbolCount);

        Span<int> frequencies = stackalloc int[BZip2Constants.MaxAlphabetSize];
        frequencies.Clear();
        foreach (var symbol in symbols)
        {
            frequencies[symbol]++;
        }

        // The initial tables: each one is cheap for a range of symbols of about the same total frequency
        var remaining = symbolCount;
        var start = 0;
        for (var part = groupCount; part > 0; part--)
        {
            var target = remaining / part;
            var end = start - 1;
            var sum = 0;
            while (sum < target && end < alphabetSize - 1)
            {
                end++;
                sum += frequencies[end];
            }

            if (end > start && part != groupCount && part != 1 && ((groupCount - part) % 2) is 1)
            {
                sum -= frequencies[end];
                end--;
            }

            var lengths = _lengths[part - 1];
            for (var symbol = 0; symbol < alphabetSize; symbol++)
            {
                lengths[symbol] = symbol >= start && symbol <= end ? LesserCost : GreaterCost;
            }

            start = end + 1;
            remaining -= sum;
        }

        // Choose the cheapest table of each group, and compute the tables of the groups that chose them
        var selectorCount = 0;
        Span<ulong> packedLengths = stackalloc ulong[BZip2Constants.MaxAlphabetSize];
        for (var iteration = 0; iteration < Iterations; iteration++)
        {
            for (var t = 0; t < groupCount; t++)
            {
                Array.Clear(_frequencies[t]);
            }

            // The lengths of each symbol in every table, CostBits bits per table, so that one addition per symbol computes the
            // cost of a group in every table: a group costs at most 50 × 17 bits, which fits in CostBits bits
            for (var symbol = 0; symbol < alphabetSize; symbol++)
            {
                ulong packed = 0;
                for (var t = 0; t < groupCount; t++)
                {
                    packed |= (ulong)_lengths[t][symbol] << (t * CostBits);
                }

                packedLengths[symbol] = packed;
            }

            selectorCount = 0;
            for (var groupStart = 0; groupStart < symbolCount; groupStart += BZip2Constants.GroupSize)
            {
                var group = symbols.Slice(groupStart, Math.Min(BZip2Constants.GroupSize, symbolCount - groupStart));
                ulong costs = 0;
                foreach (var symbol in group)
                {
                    costs += packedLengths[symbol];
                }

                // The minimum of the costs followed by the index of their table, without branches: the choice is unpredictable
                var bestCost = (costs & CostMask) << 3;
                for (var t = 1; t < groupCount; t++)
                {
                    costs >>= CostBits;
                    bestCost = Math.Min(bestCost, ((costs & CostMask) << 3) | (uint)t);
                }

                var best = (int)(bestCost & 7);
                _selectors[selectorCount++] = (byte)best;
                var bestFrequencies = _frequencies[best];
                foreach (var symbol in group)
                {
                    bestFrequencies[symbol]++;
                }
            }

            for (var t = 0; t < groupCount; t++)
            {
                BZip2HuffmanLengths.Compute(_frequencies[t].AsSpan(0, alphabetSize), _lengths[t].AsSpan(0, alphabetSize), MaxEncodedCodeLength);
            }
        }

        return GetEncodedSize(groupCount, selectorCount);
    }

    /// <summary>Returns the number of bits <see cref="WriteHuffmanData"/> writes for the tables and the selectors in progress.</summary>
    private long GetEncodedSize(int groupCount, int selectorCount)
    {
        // The number of tables, the number of selectors, and the selectors in unary
        long size = 3 + 15 + selectorCount;
        Span<byte> list = stackalloc byte[BZip2Constants.MaxGroups];
        InitializeMoveToFront(list);
        foreach (var selector in _selectors.AsSpan(0, selectorCount))
        {
            size += MoveSelectorToFront(list, selector);
        }

        for (var t = 0; t < groupCount; t++)
        {
            var lengths = _lengths[t].AsSpan(0, _alphabetSize);
            var frequencies = _frequencies[t].AsSpan(0, _alphabetSize);
            int current = lengths[0];
            size += 5 + lengths.Length;
            for (var symbol = 0; symbol < lengths.Length; symbol++)
            {
                int length = lengths[symbol];
                size += (2 * Math.Abs(length - current)) + ((long)frequencies[symbol] * length);
                current = length;
            }
        }

        return size;
    }

    private static void InitializeMoveToFront(Span<byte> list)
    {
        for (var i = 0; i < list.Length; i++)
        {
            list[i] = (byte)i;
        }
    }

    private static int MoveSelectorToFront(Span<byte> list, byte selector)
    {
        var position = 0;
        var moved = list[0];
        while (moved != selector)
        {
            position++;
            (moved, list[position]) = (list[position], moved);
        }

        list[0] = selector;
        return position;
    }

    private void WriteHuffmanData(BZip2BitWriter writer)
    {
        var symbolCount = _symbolCount;
        var alphabetSize = _alphabetSize;
        var groupCount = _groupCount;
        var symbols = _symbols.AsSpan(0, symbolCount);
        var selectorCount = (symbolCount + BZip2Constants.GroupSize - 1) / BZip2Constants.GroupSize;

        // The canonical codes
        for (var t = 0; t < groupCount; t++)
        {
            var lengths = _lengths[t];
            var codes = _codes[t];
            uint code = 0;
            for (var length = 1; length <= MaxEncodedCodeLength; length++)
            {
                for (var symbol = 0; symbol < alphabetSize; symbol++)
                {
                    if (lengths[symbol] == length)
                    {
                        codes[symbol] = code++;
                    }
                }

                code <<= 1;
            }
        }

        writer.Write(3, (uint)groupCount);
        writer.Write(15, (uint)selectorCount);

        // The selectors, move-to-front encoded, in unary
        Span<byte> list = stackalloc byte[BZip2Constants.MaxGroups];
        InitializeMoveToFront(list);
        foreach (var selector in _selectors.AsSpan(0, selectorCount))
        {
            var position = MoveSelectorToFront(list, selector);
            for (var i = 0; i < position; i++)
            {
                writer.Write(1, 1);
            }

            writer.Write(1, 0);
        }

        // The lengths of the codes, as deltas
        for (var t = 0; t < groupCount; t++)
        {
            var lengths = _lengths[t];
            int current = lengths[0];
            writer.Write(5, (uint)current);
            for (var symbol = 0; symbol < alphabetSize; symbol++)
            {
                while (current < lengths[symbol])
                {
                    writer.Write(2, 2);
                    current++;
                }

                while (current > lengths[symbol])
                {
                    writer.Write(2, 3);
                    current--;
                }

                writer.Write(1, 0);
            }
        }

        // The symbols
        var selectorIndex = 0;
        for (var groupStart = 0; groupStart < symbolCount; groupStart += BZip2Constants.GroupSize)
        {
            var group = symbols.Slice(groupStart, Math.Min(BZip2Constants.GroupSize, symbolCount - groupStart));
            var table = _selectors[selectorIndex++];
            var lengths = _lengths[table];
            var codes = _codes[table];
            foreach (var symbol in group)
            {
                writer.Write(lengths[symbol], codes[symbol]);
            }
        }
    }

    private static T[][] CreateTables<T>()
    {
        var tables = new T[BZip2Constants.MaxGroups][];
        for (var i = 0; i < tables.Length; i++)
        {
            tables[i] = new T[BZip2Constants.MaxAlphabetSize];
        }

        return tables;
    }
}
