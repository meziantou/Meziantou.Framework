using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;

namespace Meziantou.Framework.Imaging.Internals;

// The vectorized decoder of the blocks of the LDR operation modes. It gives the texels of DecodeScalar, which follows the
// specification texel by texel, and leaves to it the void extents and the blocks to reject.
internal static partial class AstcBlockDecoder
{
    private const int MaxTexels = 12 * 12;

    /// <summary>Decodes a block of an LDR operation mode.</summary>
    /// <returns><see langword="false"/>, with nothing written, for a void extent or a block that may not be valid.</returns>
    private static bool TryDecodeLdr(ReadOnlySpan<byte> block, int blockWidth, int blockHeight, AstcProfile profile, Span<byte> destination, int stride)
    {
        var low = BinaryPrimitives.ReadUInt64LittleEndian(block);
        var high = BinaryPrimitives.ReadUInt64LittleEndian(block[8..]);
        var grid = LdrTables.BlockModes[(int)low & 0x7FF];
        if (grid.WeightCount == 0 || grid.Width > blockWidth || grid.Height > blockHeight)
            return false;

        var partitions = ((int)(low >> 11) & 3) + 1;
        if (grid.DualPlane && partitions == 4)
            return false;

        // The color endpoint modes, 4 bits per partition (sections 23.9.1, 23.9.2 and 23.11)
        uint modes;
        int colorStart;
        var configBits = 0;
        var extraModeBits = 0;
        if (partitions == 1)
        {
            modes = (uint)(low >> 13) & 0xF;
            colorStart = 17;
            configBits = 17;
        }
        else
        {
            colorStart = 29;
            configBits = 29;
            var selector = (int)(low >> 23) & 3;
            if (selector == 0)
            {
                modes = ((uint)(low >> 25) & 0xF) * 0x1111;
            }
            else
            {
                extraModeBits = (3 * partitions) - 4;
                configBits = 25 + (3 * partitions);
                var combined = (GetBits(low, high, 128 - grid.WeightBits - extraModeBits, extraModeBits) << 6) | ((uint)(low >> 23) & 0x3F);
                modes = 0;
                for (var i = 0; i < partitions; i++)
                {
                    var modeClass = (uint)(selector - 1) + ((combined >> (2 + i)) & 1);
                    modes |= ((modeClass << 2) | ((combined >> (2 + partitions + (2 * i))) & 3)) << (4 * i);
                }
            }
        }

        var selectedComponent = 0;
        if (grid.DualPlane)
        {
            configBits += 2;
            selectedComponent = (int)GetBits(low, high, 128 - grid.WeightBits - extraModeBits - 2, 2);
        }

        var colorCount = 0;
        for (var i = 0; i < partitions; i++)
        {
            var mode = (int)(modes >> (4 * i)) & 0xF;
            if (((HdrModes >> mode) & 1) != 0)
                return false;

            colorCount += ((mode >> 2) + 1) * 2;
        }

        var remainingBits = 128 - configBits - grid.WeightBits;
        if (colorCount > 18 || remainingBits < 0)
            return false;

        int colorRange = LdrTables.ColorRangeIndexes[((colorCount >> 1) * 128) + remainingBits];
        if (colorRange == LdrTables.NoRange)
            return false;

        // The color endpoint values, then the two endpoints of each partition as the RGBA bytes of a vector of integers
        Span<byte> colorValues = stackalloc byte[18 + SequenceSlack];
        var (trits, quints, bits) = ColorRanges[colorRange];
        DecodeSequence(low >> colorStart | (high << (64 - colorStart)), high >> colorStart, colorCount, trits, quints, bits, LdrTables.Colors.AsSpan(colorRange * 256, 256), colorValues);
        Span<uint> starts = stackalloc uint[4];
        Span<uint> ends = stackalloc uint[4];
        Span<int> values = stackalloc int[8];
        Span<int> endpoints = stackalloc int[8];
        starts.Clear();
        ends.Clear();
        var offset = 0;
        for (var i = 0; i < partitions; i++)
        {
            var mode = (int)(modes >> (4 * i)) & 0xF;
            var count = ((mode >> 2) + 1) * 2;
            for (var j = 0; j < values.Length; j++)
            {
                values[j] = colorValues[offset + j];
            }

            DecodeEndpoints(mode, values, endpoints, out _, out _);
            starts[i] = (uint)(endpoints[0] | (endpoints[1] << 8) | (endpoints[2] << 16) | (endpoints[3] << 24));
            ends[i] = (uint)(endpoints[4] | (endpoints[5] << 8) | (endpoints[6] << 16) | (endpoints[7] << 24));
            offset += count;
        }

        // The weights of the grid are read from the top of the block downward
        Span<byte> gridWeights = stackalloc byte[MaxWeights + SequenceSlack];
        (trits, quints, bits) = WeightRanges[grid.Range];
        DecodeSequence(ReverseBits(high), ReverseBits(low), grid.WeightCount, trits, quints, bits, LdrTables.Weights.AsSpan(grid.Range * 32, 32), gridWeights);

        // The weights of the texels, in row-major order
        var infill = LdrTables.GetInfill(blockWidth, blockHeight, grid.Width, grid.Height);
        var texels = blockWidth * blockHeight;
        Span<byte> weights = stackalloc byte[MaxTexels];
        Span<byte> selectedWeights = stackalloc byte[MaxTexels];
        if (grid.DualPlane)
        {
            // The weights of the two planes are interleaved
            Span<byte> plane0 = stackalloc byte[MaxWeights];
            Span<byte> plane1 = stackalloc byte[MaxWeights];
            for (var i = 0; i < MaxWeights / 2; i += 16)
            {
                var first = Vector128.Create(gridWeights.Slice(2 * i, 16)).AsUInt16();
                var second = Vector128.Create(gridWeights.Slice((2 * i) + 16, 16)).AsUInt16();
                var mask = Vector128.Create((ushort)0xFF);
                Vector128.Narrow(first & mask, second & mask).CopyTo(plane0[i..]);
                Vector128.Narrow(first >>> 8, second >>> 8).CopyTo(plane1[i..]);
            }

            ApplyInfill(infill, plane0, grid.WeightCount / 2, weights, texels);
            ApplyInfill(infill, plane1, grid.WeightCount / 2, selectedWeights, texels);
        }
        else
        {
            ApplyInfill(infill, gridWeights[..MaxWeights], grid.WeightCount, weights, texels);
        }

        Span<byte> texelPartitions = stackalloc byte[MaxTexels + 16];
        if (partitions > 1)
        {
            SelectPartitions((int)(low >> 13) & 0x3FF, partitions, blockWidth, blockHeight, texelPartitions);
        }

        // Four texels at a time, whatever their rows
        var isByte = IsByte(profile);
        Span<byte> output = stackalloc byte[MaxTexels * 8];
        var start = Vector128.Create(starts).AsByte();
        var end = Vector128.Create(ends).AsByte();
        var texelStart = Vector128.Create(starts[0]).AsByte();
        var texelEnd = Vector128.Create(ends[0]).AsByte();
        var replicate = Vector128.Create((byte)0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3);
        var selectedChannel = Vector128.Create(0xFFu << (8 * selectedComponent)).AsByte();
        for (var t = 0; t < texels; t += 4)
        {
            var weight = Vector128.Shuffle(ReadFourBytes(weights, t), replicate);
            if (grid.DualPlane)
            {
                weight = Vector128.ConditionalSelect(selectedChannel, Vector128.Shuffle(ReadFourBytes(selectedWeights, t), replicate), weight);
            }

            if (partitions > 1)
            {
                // The partition p selects the bytes 4p to 4p + 3
                var order = (Vector128.Shuffle(ReadFourBytes(texelPartitions, t), replicate).AsUInt32() << 2).AsByte() + Vector128.Create(0x03020100u).AsByte();
                texelStart = Vector128.Shuffle(start, order);
                texelEnd = Vector128.Shuffle(end, order);
            }

            // s = start × (64 - weight) + end × weight: at most 255 × 64
            var inverse = Vector128.Create((byte)64) - weight;
            var sumLow = (Vector128.WidenLower(texelStart) * Vector128.WidenLower(inverse)) + (Vector128.WidenLower(texelEnd) * Vector128.WidenLower(weight));
            var sumHigh = (Vector128.WidenUpper(texelStart) * Vector128.WidenUpper(inverse)) + (Vector128.WidenUpper(texelEnd) * Vector128.WidenUpper(weight));
            var round = Vector128.Create((ushort)32);
            if (profile == AstcProfile.Srgb)
            {
                // The 8 high bits of (256 × s + 128 × 64 + 32) / 64
                Vector128.Narrow((sumLow + round) >>> 6, (sumHigh + round) >>> 6).CopyTo(output.Slice(t * 4, 16));
            }
            else
            {
                // The 16-bit value is (257 × s + 32) / 64
                var valueLow = (sumLow << 2) + ((sumLow + round) >>> 6);
                var valueHigh = (sumHigh << 2) + ((sumHigh + round) >>> 6);
                if (isByte)
                {
                    Vector128.Narrow(valueLow >>> 8, valueHigh >>> 8).CopyTo(output.Slice(t * 4, 16));
                }
                else
                {
                    unsafe { MemoryMarshal.Write(output[(t * 8)..], UnormToHalf(valueLow)); }
                    unsafe { MemoryMarshal.Write(output[((t * 8) + 16)..], UnormToHalf(valueHigh)); }
                }
            }
        }

        var rowLength = blockWidth * (isByte ? 4 : 8);
        for (var y = 0; y < blockHeight; y++)
        {
            output.Slice(y * rowLength, rowLength).CopyTo(destination[(y * stride)..]);
        }

        return true;
    }

    /// <summary>The color endpoint modes whose endpoints are HDR values, one bit each.</summary>
    private const int HdrModes = (1 << 2) | (1 << 3) | (1 << 7) | (1 << 11) | (1 << 14) | (1 << 15);

    /// <summary>The number of values that <see cref="DecodeSequence(ulong, ulong, int, int, int, int, ReadOnlySpan{byte}, Span{byte})"/> may write after the last one.</summary>
    private const int SequenceSlack = 7;

    // The weight ranges (Table 160): (trits, quints, bits)
    private static readonly (int Trits, int Quints, int Bits)[] WeightRanges =
    [
        (0, 0, 1), (1, 0, 0), (0, 0, 2), (0, 1, 0), (1, 0, 1), (0, 0, 3), (0, 1, 1), (1, 0, 2), (0, 0, 4), (0, 1, 2), (1, 0, 3), (0, 0, 5),
    ];

    /// <summary>Gets at most 32 bits of a block.</summary>
    private static uint GetBits(ulong low, ulong high, int start, int count)
    {
        var value = start >= 64 ? high >> (start - 64) : (low >> start) | (high << 1 << (63 - start));
        return (uint)value & ((1u << count) - 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> ReadFourBytes(ReadOnlySpan<byte> source, int index) => Vector128.CreateScalar(unsafe(MemoryMarshal.Read<uint>(source[index..]))).AsByte();

    /// <summary>Decodes an integer sequence (section 23.12) and unquantizes its values.</summary>
    /// <param name="low">The 64 low bits, from the start of the sequence.</param>
    /// <param name="high">The 64 high bits.</param>
    /// <param name="count">The number of values.</param>
    /// <param name="trits">1 when the values have a trit, 0 otherwise.</param>
    /// <param name="quints">1 when the values have a quint, 0 otherwise.</param>
    /// <param name="bits">The number of bits of the values, 8 at most.</param>
    /// <param name="table">The unquantized values, 32 of them at least.</param>
    /// <param name="values">Receives the values, and up to <see cref="SequenceSlack"/> others.</param>
    private static void DecodeSequence(ulong low, ulong high, int count, int trits, int quints, int bits, ReadOnlySpan<byte> table, Span<byte> values)
    {
        // The bits past the end of the sequence (a last block of trits or quints that is not full) are 0
        var length = GetSequenceBits(count, trits, quints, bits);
        if (length < 64)
        {
            low &= (1UL << length) - 1;
            high = 0;
        }
        else if (length < 128)
        {
            high &= (1UL << (length - 64)) - 1;
        }

        var mask = (1u << bits) - 1;
        if (trits != 0)
        {
            // Table 169: m0, T1..0, m1, T3..2, m2, T4, m3, T6..5, m4, T7: at most 38 bits
            var digits = LdrTables.Trits;
            var blockBits = 8 + (5 * bits);
            for (var i = 0; i < count; i += 5)
            {
                var packed = low;
                var m0 = (uint)packed & mask;
                packed >>= bits;
                var t = (uint)packed & 3;
                packed >>= 2;
                var m1 = (uint)packed & mask;
                packed >>= bits;
                t |= ((uint)packed & 3) << 2;
                packed >>= 2;
                var m2 = (uint)packed & mask;
                packed >>= bits;
                t |= ((uint)packed & 1) << 4;
                packed >>= 1;
                var m3 = (uint)packed & mask;
                packed >>= bits;
                t |= ((uint)packed & 3) << 5;
                packed >>= 2;
                var m4 = (uint)packed & mask;
                packed >>= bits;
                t |= ((uint)packed & 1) << 7;
                var digit = (uint)digits[(int)t] << bits;
                var group = values.Slice(i, 5);
                group[0] = table[(int)((digit & (3u << bits)) | m0)];
                group[1] = table[(int)(((digit >> 2) & (3u << bits)) | m1)];
                group[2] = table[(int)(((digit >> 4) & (3u << bits)) | m2)];
                group[3] = table[(int)(((digit >> 6) & (3u << bits)) | m3)];
                group[4] = table[(int)(((digit >> 8) & (3u << bits)) | m4)];
                low = (low >> blockBits) | (high << (64 - blockBits));
                high >>= blockBits;
            }
        }
        else if (quints != 0)
        {
            // Table 170: m0, Q2..0, m1, Q4..3, m2, Q6..5: at most 22 bits
            var digits = LdrTables.Quints;
            var blockBits = 7 + (3 * bits);
            for (var i = 0; i < count; i += 3)
            {
                var packed = (uint)low;
                var m0 = packed & mask;
                packed >>= bits;
                var q = packed & 7;
                packed >>= 3;
                var m1 = packed & mask;
                packed >>= bits;
                q |= (packed & 3) << 3;
                packed >>= 2;
                var m2 = packed & mask;
                packed >>= bits;
                q |= (packed & 3) << 5;
                var digit = (uint)digits[(int)q] << bits;
                var group = values.Slice(i, 3);
                group[0] = table[(int)((digit & (7u << bits)) | m0)];
                group[1] = table[(int)(((digit >> 3) & (7u << bits)) | m1)];
                group[2] = table[(int)(((digit >> 6) & (7u << bits)) | m2)];
                low = (low >> blockBits) | (high << (64 - blockBits));
                high >>= blockBits;
            }
        }
        else
        {
            for (var i = 0; i < count; i += 8)
            {
                var packed = low;
                var group = values.Slice(i, 8);
                for (var j = 0; j < group.Length; j++)
                {
                    group[j] = table[(int)((uint)packed & mask)];
                    packed >>= bits;
                }

                var blockBits = 8 * bits;
                if (blockBits == 64)
                {
                    (low, high) = (high, 0);
                }
                else
                {
                    low = (low >> blockBits) | (high << (64 - blockBits));
                    high >>= blockBits;
                }
            }
        }
    }

    /// <summary>Computes the weights of the texels from those of the grid (section 23.17).</summary>
    /// <param name="infill">The grid weights of each texel and their factors.</param>
    /// <param name="grid">The weights of the grid, <see cref="MaxWeights"/> bytes.</param>
    /// <param name="gridCount">The number of weights of the grid.</param>
    /// <param name="weights">Receives the weights of the texels, rounded up to 16.</param>
    /// <param name="texels">The number of texels.</param>
    private static void ApplyInfill(Infill infill, ReadOnlySpan<byte> grid, int gridCount, Span<byte> weights, int texels)
    {
        var grid0 = Vector128.Create(grid);
        var grid1 = Vector128.Create(grid[16..]);
        var grid2 = Vector128.Create(grid[32..]);
        var grid3 = Vector128.Create(grid[48..]);
        if (infill.IsIdentity)
        {
            grid0.CopyTo(weights);
            if (texels > 16)
            {
                grid1.CopyTo(weights[16..]);
                grid2.CopyTo(weights[32..]);
                grid3.CopyTo(weights[48..]);
            }

            return;
        }

        var round = Vector128.Create((ushort)8);
        ReadOnlySpan<byte> table = infill.Table;
        for (var t = 0; t < texels; t += 16)
        {
            var low = round;
            var high = round;
            for (var corner = 0; corner < 4; corner++)
            {
                var indexes = Vector128.Create(table);
                var factors = Vector128.Create(table[16..]);
                table = table[32..];
                Vector128<byte> values;
                if (gridCount <= 16)
                {
                    values = Vector128.Shuffle(grid0, indexes);
                }
                else if (AdvSimd.Arm64.IsSupported)
                {
                    values = AdvSimd.Arm64.VectorTableLookup((grid0, grid1, grid2, grid3), indexes);
                }
                else
                {
                    // An index of another vector gives 0
                    values = Vector128.Shuffle(grid0, indexes) | Vector128.Shuffle(grid1, indexes - Vector128.Create((byte)16));
                    if (gridCount > 32)
                    {
                        values |= Vector128.Shuffle(grid2, indexes - Vector128.Create((byte)32)) | Vector128.Shuffle(grid3, indexes - Vector128.Create((byte)48));
                    }
                }

                low += Vector128.WidenLower(values) * Vector128.WidenLower(factors);
                high += Vector128.WidenUpper(values) * Vector128.WidenUpper(factors);
            }

            Vector128.Narrow(low >>> 4, high >>> 4).CopyTo(weights[t..]);
        }
    }

    /// <summary>Computes the partitions of the texels of a block (section 23.20), as <see cref="SelectPartition"/> does for one.</summary>
    private static void SelectPartitions(int seed, int partitionCount, int blockWidth, int blockHeight, Span<byte> partitions)
    {
        // Each of the four sums is computed modulo 256, then masked to 6 bits. A small block doubles its coordinates.
        var scale = blockWidth * blockHeight < 31 ? 2u : 1u;
        Span<byte> xSeeds = stackalloc byte[4];
        Span<byte> ySeeds = stackalloc byte[4];
        var random = GetPartitionSeeds(seed, partitionCount, xSeeds, ySeeds);
        var x = Vector128.Create((byte)0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15) * (byte)scale;
        var mask = Vector128.Create((byte)0x3F);
        var a = (x * xSeeds[0]) + Vector128.Create((byte)(random >> 14));
        var b = (x * xSeeds[1]) + Vector128.Create((byte)(random >> 10));
        var c = (x * xSeeds[2]) + Vector128.Create((byte)(random >> 6));
        var d = (x * xSeeds[3]) + Vector128.Create((byte)(random >> 2));
        var stepA = Vector128.Create((byte)(ySeeds[0] * scale));
        var stepB = Vector128.Create((byte)(ySeeds[1] * scale));
        var stepC = Vector128.Create((byte)(ySeeds[2] * scale));
        var stepD = Vector128.Create((byte)(ySeeds[3] * scale));
        for (var y = 0; y < blockHeight; y++)
        {
            var valueA = a & mask;
            var valueB = b & mask;
            var valueC = partitionCount < 3 ? Vector128<byte>.Zero : c & mask;
            var valueD = partitionCount < 4 ? Vector128<byte>.Zero : d & mask;

            // The first of the largest values
            var result = Vector128.Create((byte)2) - Vector128.GreaterThan(valueD, valueC);
            var largestCD = Vector128.Max(valueC, valueD);
            result = Vector128.ConditionalSelect(Vector128.GreaterThanOrEqual(valueB, largestCD), Vector128<byte>.One, result);
            result = Vector128.ConditionalSelect(Vector128.GreaterThanOrEqual(valueA, Vector128.Max(valueB, largestCD)), Vector128<byte>.Zero, result);
            result.CopyTo(partitions[(y * blockWidth)..]);
            a += stepA;
            b += stepB;
            c += stepC;
            d += stepD;
        }
    }

    /// <summary>The decode_float16 results of UNORM16 values, as <see cref="UnormToHalf(int)"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ushort> UnormToHalf(Vector128<ushort> values)
    {
        return Vector128.Narrow(Convert(Vector128.WidenLower(values)), Convert(Vector128.WidenUpper(values)));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<uint> Convert(Vector128<uint> value)
        {
            // A value is exact in single precision: its exponent loses 128 (the biases of 127 and 15, and the scale 2^-16) and
            // its mantissa the 13 low bits. The values under 4 are subnormal halves.
            var half = (Vector128.ConvertToSingle(value.AsInt32()).AsUInt32() >>> 13) - Vector128.Create(128u << 10);
            half = Vector128.ConditionalSelect(Vector128.LessThan(value.AsInt32(), Vector128.Create(4)).AsUInt32(), value << 8, half);

            // 65535 is 1.0, the half after the truncated one
            return half - Vector128.Equals(value, Vector128.Create(65535u));
        }
    }

    /// <summary>The grid of weights of a block mode; no weight for a reserved mode, a void extent or a grid that is not valid.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct LdrBlockMode(byte Width, byte Height, bool DualPlane, byte Range, byte WeightCount, byte WeightBits);

    /// <summary>For each texel of a footprint, the weights of a grid to interpolate (section 23.17).</summary>
    private sealed class Infill
    {
        public Infill(int blockWidth, int blockHeight, int gridWidth, int gridHeight)
        {
            // For 16 texels: the indices of the top-left weights, their factors, then those of the three other corners
            var ds = GetInfillScale(blockWidth);
            var dt = GetInfillScale(blockHeight);
            var texels = blockWidth * blockHeight;
            Table = new byte[(texels + 15) / 16 * 128];
            IsIdentity = gridWidth == blockWidth && gridHeight == blockHeight;
            for (var t = 0; t < texels; t++)
            {
                var (v0, w00, w01, w10, w11) = AstcBlockDecoder.GetInfill(t % blockWidth, t / blockWidth, ds, dt, gridWidth, gridHeight);
                Set(t, 0, v0, w00);
                Set(t, 1, v0 + 1, w01);
                Set(t, 2, v0 + gridWidth, w10);
                Set(t, 3, v0 + gridWidth + 1, w11);
                IsIdentity &= v0 == t && w00 == 16;
            }

            void Set(int texel, int corner, int index, int factor)
            {
                // A grid position outside the grid only happens with a factor of 0
                var position = (texel / 16 * 128) + (corner * 32) + (texel % 16);
                Table[position] = factor == 0 ? (byte)0 : (byte)index;
                Table[position + 16] = (byte)factor;
            }
        }

        public byte[] Table { get; }

        /// <summary>Gets whether the weight of each texel is the grid weight of the same position.</summary>
        public bool IsIdentity { get; }
    }

    private static class LdrTables
    {
        public const byte NoRange = byte.MaxValue;

        /// <summary>The 2048 block modes.</summary>
        public static readonly LdrBlockMode[] BlockModes = CreateBlockModes();

        /// <summary>The largest range of the color values (an index of <see cref="ColorRanges"/>), by half their number and the bits that remain for them (7 bits).</summary>
        public static readonly byte[] ColorRangeIndexes = CreateColorRangeIndexes();

        /// <summary>The unquantized color values: 256 for each entry of <see cref="ColorRanges"/>.</summary>
        public static readonly byte[] Colors = CreateUnquantizedValues(ColorRanges, 256, UnquantizeColor);

        /// <summary>The unquantized weights: 32 for each entry of <see cref="WeightRanges"/>.</summary>
        public static readonly byte[] Weights = CreateUnquantizedValues(WeightRanges, 32, UnquantizeWeight);

        /// <summary>The five trits of a packed byte, 2 bits each.</summary>
        public static readonly ushort[] Trits = CreateDigits(256, 5, 2, DecodeTrits);

        /// <summary>The three quints of 7 packed bits, 3 bits each.</summary>
        public static readonly ushort[] Quints = CreateDigits(128, 3, 3, DecodeQuints);

        private static readonly Infill?[]?[] Infills = new Infill?[]?[9 * 9];

        private delegate void DigitDecoder(int packed, Span<int> digits);

        /// <summary>Gets the infill of a grid, created the first time.</summary>
        public static Infill GetInfill(int blockWidth, int blockHeight, int gridWidth, int gridHeight)
        {
            ref var footprint = ref Infills[((blockWidth - 4) * 9) + blockHeight - 4];
            var grids = Volatile.Read(ref footprint) ?? Interlocked.CompareExchange(ref footprint, new Infill?[11 * 11], null) ?? footprint;
            ref var infill = ref grids[((gridWidth - 2) * 11) + gridHeight - 2];
            var result = Volatile.Read(ref infill);
            if (result is null)
            {
                result = new Infill(blockWidth, blockHeight, gridWidth, gridHeight);
                Volatile.Write(ref infill, result);
            }

            return result;
        }

        private static LdrBlockMode[] CreateBlockModes()
        {
            var modes = new LdrBlockMode[2048];
            for (var mode = 0; mode < modes.Length; mode++)
            {
                if ((mode & 0x1FF) == 0x1FC || !TryDecodeBlockMode(mode, out var width, out var height, out var dualPlane, out var range))
                    continue;

                var count = width * height * (dualPlane ? 2 : 1);
                var bits = GetSequenceBits(count, range.Trits, range.Quints, range.Bits);
                if (count <= MaxWeights && bits is >= 24 and <= 96)
                {
                    modes[mode] = new LdrBlockMode((byte)width, (byte)height, dualPlane, (byte)Array.IndexOf(WeightRanges, range), (byte)count, (byte)bits);
                }
            }

            return modes;
        }

        private static byte[] CreateColorRangeIndexes()
        {
            var indexes = new byte[10 * 128];
            Array.Fill(indexes, NoRange);
            for (var count = 2; count <= 18; count += 2)
            {
                for (var bits = ((13 * count) + 4) / 5; bits < 128; bits++)
                {
                    indexes[((count >> 1) * 128) + bits] = (byte)Array.FindIndex(ColorRanges, range => GetSequenceBits(count, range.Trits, range.Quints, range.Bits) <= bits);
                }
            }

            return indexes;
        }

        private static byte[] CreateUnquantizedValues((int Trits, int Quints, int Bits)[] ranges, int length, Func<int, int, int, int, int> unquantize)
        {
            var values = new byte[ranges.Length * length];
            for (var i = 0; i < ranges.Length; i++)
            {
                var (trits, quints, bits) = ranges[i];
                var levels = (trits != 0 ? 3 : quints != 0 ? 5 : 1) << bits;
                for (var value = 0; value < levels; value++)
                {
                    values[(i * length) + value] = (byte)unquantize(value, trits, quints, bits);
                }
            }

            return values;
        }

        private static ushort[] CreateDigits(int length, int count, int bits, DigitDecoder decode)
        {
            var result = new ushort[length];
            Span<int> digits = stackalloc int[5];
            for (var packed = 0; packed < length; packed++)
            {
                decode(packed, digits);
                for (var i = 0; i < count; i++)
                {
                    result[packed] |= (ushort)(digits[i] << (bits * i));
                }
            }

            return result;
        }
    }
}
