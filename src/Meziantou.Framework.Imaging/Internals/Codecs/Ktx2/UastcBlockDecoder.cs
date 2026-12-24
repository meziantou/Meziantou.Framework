using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Decodes one UASTC block of 4×4 texels (Khronos Data Format Specification 1.4, section 25) into 8-bit RGBA texels.
/// </summary>
/// <remarks>
/// <para>
/// The block is read from its least significant bit: the Huffman-coded mode index (section 25.3), the configuration of
/// the mode (Table 201, the transcoding hints included, which decoding skips), the packed trits or quints of the endpoints
/// (Table 203), the endpoint bits (Table 204), then the weights in raster order, the anchor texel of each subset one bit
/// shorter (Table 209). The endpoints are unquantized as ASTC unquantizes them (section 25.7.2.4) and the weights by bit
/// replication; the texels are interpolated as ASTC does in decode_unorm8 (section 25.7.2.8), with the sRGB expansion of
/// the endpoints when the texture has the sRGB transfer function.
/// </para>
/// <para>The reserved mode 19, a mode code that matches no mode and a partition pattern out of range are rejected.</para>
/// </remarks>
internal static class UastcBlockDecoder
{
    // The modes (section 25.5): endpoint bits, weight bits, subsets, dual plane, components (3 RGB, 4 RGBA, 2 LA),
    // packed trits (1) or quints (2), and the transcoding hints the configuration has
    internal static readonly Mode[] Modes =
    [
        new(6, 4, 1, false, 3, 1, Bc1H1: true, EtcBi: true, Etc2: false),
        new(8, 2, 1, false, 3, 0, Bc1H1: true, EtcBi: true, Etc2: false),
        new(4, 3, 2, false, 3, 0, Bc1H1: true, EtcBi: true, Etc2: false),
        new(2, 2, 3, false, 3, 1, Bc1H1: true, EtcBi: true, Etc2: false),
        new(3, 2, 2, false, 3, 2, Bc1H1: true, EtcBi: true, Etc2: false),
        new(8, 3, 1, false, 3, 0, Bc1H1: true, EtcBi: true, Etc2: false),
        new(5, 2, 1, true, 3, 2, Bc1H1: true, EtcBi: true, Etc2: false),
        new(3, 2, 2, false, 3, 2, Bc1H1: true, EtcBi: true, Etc2: false),
        default,
        new(4, 2, 2, false, 4, 0, Bc1H1: true, EtcBi: true, Etc2: true),
        new(4, 4, 1, false, 4, 1, Bc1H1: false, EtcBi: false, Etc2: true),
        new(4, 2, 1, true, 4, 1, Bc1H1: false, EtcBi: false, Etc2: true),
        new(6, 3, 1, false, 4, 1, Bc1H1: false, EtcBi: false, Etc2: true),
        new(8, 1, 1, true, 4, 0, Bc1H1: true, EtcBi: true, Etc2: true),
        new(8, 2, 1, false, 4, 0, Bc1H1: true, EtcBi: true, Etc2: true),
        new(8, 4, 1, false, 2, 0, Bc1H1: true, EtcBi: true, Etc2: true),
        new(8, 2, 2, false, 2, 0, Bc1H1: true, EtcBi: true, Etc2: true),
        new(8, 2, 1, true, 2, 0, Bc1H1: true, EtcBi: true, Etc2: true),
        new(5, 5, 1, false, 3, 0, Bc1H1: true, EtcBi: true, Etc2: false),
    ];

    /// <summary>Decodes a block.</summary>
    /// <param name="block">The 16 bytes of the block.</param>
    /// <param name="srgb">Whether the texture has the sRGB transfer function, which expands the endpoints with 0x80.</param>
    /// <param name="destination">The top-left texel of the block in a strip of 8-bit RGBA texels.</param>
    /// <param name="stride">The length of a row of the strip, in bytes.</param>
    /// <exception cref="InvalidImageContentException">The mode is reserved or not defined, or the partition pattern is out of range.</exception>
    public static void Decode(ReadOnlySpan<byte> block, bool srgb, Span<byte> destination, int stride)
    {
        var reader = new BitReader(block);
        var (modeIndex, modeLength) = DecodeModeIndex((int)reader.Read(7));
        if (modeIndex == 8)
        {
            // Section 25.4: a solid color, from the bit 5
            var color = Vector128.Create((uint)(BinaryPrimitives.ReadUInt64LittleEndian(block) >> 5)).AsByte();
            for (var y = 0; y < 4; y++)
            {
                color.CopyTo(destination.Slice(y * stride, 16));
            }

            return;
        }

        ref readonly var mode = ref Modes[modeIndex];

        // Table 201: the hints, then the partition pattern or the component selector
        reader = new BitReader(block);
        reader.Skip(modeLength + mode.HintLength);
        var partition = default(Partition);
        if (mode.Subsets > 1)
        {
            var (patternBits, patternCount, firstPattern) = modeIndex switch { 3 => (4, 11, 49), 7 => (5, 19, 30), _ => (5, 30, 0) };
            var pattern = (int)reader.Read(patternBits);
            if (pattern >= patternCount)
                throw Ktx2Format.Invalid(string.Create(CultureInfo.InvariantCulture, $"a UASTC block of the mode {modeIndex} has the partition pattern {pattern}; the mode has {patternCount}."));

            partition = Partitions[firstPattern + pattern];
        }

        // The channel that uses the second plane of weights
        var selector = modeIndex switch
        {
            6 or 11 or 13 => (int)reader.Read(2),
            17 => 3,
            _ => 0,
        };

        // Tables 203 and 204: the packed trits or quints, then the bits of the endpoints in the order RL0, RH0, GL0, ...
        var valueCount = mode.Components * 2 * mode.Subsets;
        Span<byte> digits = stackalloc byte[20];
        digits.Clear();
        if (mode.Packing == 1)
        {
            for (var i = 0; i < valueCount; i += 5)
            {
                // Five trits in 8 bits; the last three are in 5 bits, the last one in 2
                var packed = (uint)reader.Read((valueCount - i) switch { >= 5 => 8, 3 => 5, _ => 2 });
                for (var j = 0; j < 5; j++)
                {
                    (packed, var digit) = Math.DivRem(packed, 3);
                    digits[i + j] = (byte)digit;
                }
            }
        }
        else if (mode.Packing == 2)
        {
            for (var i = 0; i < valueCount; i += 3)
            {
                var packed = (uint)reader.Read(7);
                for (var j = 0; j < 3; j++)
                {
                    (packed, var digit) = Math.DivRem(packed, 5);
                    digits[i + j] = (byte)digit;
                }
            }
        }

        // The unquantized endpoints: the low RGBA of each subset, then the high ones
        Span<uint> endpoints = stackalloc uint[2 * 4 * 4];
        ReadOnlySpan<byte> unquantized = UnquantizedValues[modeIndex];
        var value = 0;
        for (var subset = 0; subset < mode.Subsets; subset++)
        {
            var low = endpoints.Slice(subset * 4, 4);
            var high = endpoints.Slice(16 + (subset * 4), 4);
            for (var c = 0; c < mode.Components; c++)
            {
                low[c] = unquantized[(digits[value] << mode.EndpointBits) | (int)reader.Read(mode.EndpointBits)];
                high[c] = unquantized[(digits[value + 1] << mode.EndpointBits) | (int)reader.Read(mode.EndpointBits)];
                value += 2;
            }

            if (mode.Components == 2)
            {
                // Section 25.7.2.5: luminance gives the three colors
                (low[1], low[2], low[3]) = (low[0], low[0], low[1]);
                (high[1], high[2], high[3]) = (high[0], high[0], high[1]);
            }
            else if (mode.Components == 3)
            {
                low[3] = 255;
                high[3] = 255;
            }
        }

        // Section 25.7.2.8: the endpoints are expanded to 16 bits, interpolated, and the top 8 bits kept. A channel is
        // (offset + weight × slope) >> 14, with offset = 64 × low + 32 and slope = high - low
        Span<int> interpolation = stackalloc int[2 * 4 * 4];
        for (var subset = 0; subset < mode.Subsets; subset++)
        {
            var low = Expand(Vector128.Create<uint>(endpoints[(subset * 4)..]), srgb);
            var high = Expand(Vector128.Create<uint>(endpoints[(16 + (subset * 4))..]), srgb);
            ((low << 6) + Vector128.Create(32)).CopyTo(interpolation[(subset * 4)..]);
            (high - low).CopyTo(interpolation[(16 + (subset * 4))..]);
        }

        // Table 209: the weights in raster order, plane 0 then plane 1 for each texel; an anchor texel lacks its top bit. The
        // weights are read by halves of a block, at most 40 bits, with a 0 inserted for each top bit that lacks
        var weightBits = mode.WeightBits;
        var weightMask = (1 << weightBits) - 1;
        var weights = GetWeights(weightBits);
        var subsets = partition.Subsets;
        if (!mode.DualPlane)
        {
            // The first texel of a subset is its anchor: the texel 0 always is
            var halfLength = 8 * weightBits;
            var anchorsInFirstHalf = 1 + (mode.Subsets > 1 && partition.Anchor1 < 8 ? 1 : 0) + (mode.Subsets > 2 && partition.Anchor2 < 8 ? 1 : 0);
            var first = InsertZero(reader.Read(halfLength - anchorsInFirstHalf), weightBits - 1);
            var second = reader.Read(halfLength - (mode.Subsets - anchorsInFirstHalf));
            if (mode.Subsets > 1)
            {
                InsertAnchor(ref first, ref second, partition.Anchor1, weightBits);
            }

            if (mode.Subsets > 2)
            {
                InsertAnchor(ref first, ref second, partition.Anchor2, weightBits);
            }

            for (var y = 0; y < 4; y++)
            {
                var texels = y < 2 ? first : second;
                var shift = (y & 1) * 4 * weightBits;
                var row = (uint)(texels >> shift);
                Vector128.Narrow(
                    Vector128.Narrow(Interpolate(interpolation, subsets, Vector128.Create((int)weights[(int)row & weightMask])), Interpolate(interpolation, subsets >> 2, Vector128.Create((int)weights[(int)(row >> weightBits) & weightMask]))),
                    Vector128.Narrow(Interpolate(interpolation, subsets >> 4, Vector128.Create((int)weights[(int)(row >> (2 * weightBits)) & weightMask])), Interpolate(interpolation, subsets >> 6, Vector128.Create((int)weights[(int)(row >> (3 * weightBits)) & weightMask]))))
                    .CopyTo(destination.Slice(y * stride, 16));
                subsets >>= 8;
            }
        }
        else
        {
            // One subset, whose anchor lacks a bit in the two planes
            var indexes = InsertZero(InsertZero(reader.Read((32 * weightBits) - 2), weightBits - 1), (2 * weightBits) - 1);
            var secondPlane = Vector128.Equals(Vector128.Create(selector), Vector128.Create(0, 1, 2, 3));
            var texelLength = 2 * weightBits;
            for (var y = 0; y < 4; y++)
            {
                Vector128.Narrow(
                    Vector128.Narrow(Interpolate(interpolation, 0, GetPlaneWeights(weights, indexes, weightBits, secondPlane)), Interpolate(interpolation, 0, GetPlaneWeights(weights, indexes >> texelLength, weightBits, secondPlane))),
                    Vector128.Narrow(Interpolate(interpolation, 0, GetPlaneWeights(weights, indexes >> (2 * texelLength), weightBits, secondPlane)), Interpolate(interpolation, 0, GetPlaneWeights(weights, indexes >> (3 * texelLength), weightBits, secondPlane))))
                    .CopyTo(destination.Slice(y * stride, 16));
                indexes >>= 4 * texelLength;
            }
        }
    }

    /// <summary>Gets the weights of the channels of a texel of two planes: the index of the first plane is in the low bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> GetPlaneWeights(ReadOnlySpan<byte> weights, ulong indexes, int weightBits, Vector128<int> secondPlane)
    {
        var mask = (1 << weightBits) - 1;
        return Vector128.ConditionalSelect(secondPlane, Vector128.Create((int)weights[(int)(indexes >> weightBits) & mask]), Vector128.Create((int)weights[(int)indexes & mask]));
    }

    /// <summary>Expands endpoints of 8 bits to 16 bits, the low byte being the same, or 0x80 for the sRGB transfer function.</summary>
    private static Vector128<int> Expand(Vector128<uint> value, bool srgb) => ((value << 8) | (srgb ? Vector128.Create(0x80u) : value)).AsInt32();

    /// <summary>Interpolates the four channels of a texel.</summary>
    /// <param name="interpolation">The offsets of the four subsets, then their slopes.</param>
    /// <param name="subset">The subset of the texel, in the low 2 bits.</param>
    /// <param name="weights">The weight of each channel, from 0 to 64.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> Interpolate(ReadOnlySpan<int> interpolation, uint subset, Vector128<int> weights)
    {
        var index = (int)(subset & 3) * 4;
        return ((Vector128.Create(interpolation.Slice(index, 4)) + (Vector128.Create(interpolation.Slice(16 + index, 4)) * weights)) >> 14).AsUInt32();
    }

    /// <summary>Inserts the 0 of the top bit of the weight of an anchor texel; the anchors are inserted in their order.</summary>
    private static void InsertAnchor(ref ulong first, ref ulong second, int texel, int weightBits)
    {
        ref var half = ref texel < 8 ? ref first : ref second;
        half = InsertZero(half, (((texel & 7) + 1) * weightBits) - 1);
    }

    /// <summary>Inserts a bit of value 0 at a position of an integer.</summary>
    private static ulong InsertZero(ulong value, int position)
    {
        var low = (1UL << position) - 1;
        return (value & low) | ((value & ~low) << 1);
    }

    /// <summary>Gets the weights, from 0 to 64, of the values of a number of bits: the bits are replicated to 6 bits, and the values above 32 are incremented.</summary>
    private static ReadOnlySpan<byte> GetWeights(int bitCount) => bitCount switch
    {
        1 => [0, 64],
        2 => [0, 21, 43, 64],
        3 => [0, 9, 18, 27, 37, 46, 55, 64],
        4 => [0, 4, 8, 12, 17, 21, 25, 29, 35, 39, 43, 47, 52, 56, 60, 64],
        _ => [0, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 22, 24, 26, 28, 30, 34, 36, 38, 40, 42, 44, 46, 48, 50, 52, 54, 56, 58, 60, 62, 64],
    };

    /// <summary>Decodes the mode index of Table 199 from the low 7 bits of a block.</summary>
    private static (int Mode, int Length) DecodeModeIndex(int bits)
    {
        if ((bits & 3) == 0)
            return (11, 2);

        switch (bits & 7)
        {
            case 0x2:
                return (10, 3);
            case 0x6:
                return (12, 3);
        }

        switch (bits & 0xF)
        {
            case 0x1:
                return (0, 4);
            case 0x9:
                return (18, 4);
        }

        var five = bits & 0x1F;
        var mode = five switch
        {
            0x03 => 3,
            0x07 => 7,
            0x0B => 5,
            0x0D => 14,
            0x0F => 9,
            0x13 => 4,
            0x17 => 8,
            0x1B => 6,
            0x1D => 2,
            0x1F => 13,
            _ => -1,
        };
        if (mode >= 0)
            return (mode, 5);

        switch (bits & 0x3F)
        {
            case 0x15:
                return (16, 6);
            case 0x25:
                return (17, 6);
            case 0x35:
                return (1, 6);
        }

        if (bits == 0x05)
            return (15, 7);

        throw Ktx2Format.Invalid(bits == 0x45
            ? "a UASTC block uses the reserved mode 19."
            : "a UASTC block has a mode code that matches no mode.");
    }

    /// <summary>Gets the unquantized endpoints of a mode by their stored values, the trit or the quint above the bits.</summary>
    private static byte[] CreateUnquantizedValues(Mode mode)
    {
        // The mode 8 has no endpoints
        if (mode.EndpointBits == 0)
            return [];

        var (levels, trits, quints) = mode.Packing switch { 1 => (3, 1, 0), 2 => (5, 0, 1), _ => (1, 0, 0) };
        var result = new byte[levels << mode.EndpointBits];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = (byte)AstcBlockDecoder.UnquantizeColor(i, trits, quints, mode.EndpointBits);
        }

        return result;
    }

    /// <summary>Gets the subset of each texel, in raster order, of a partition pattern of a mode.</summary>
    internal static ReadOnlySpan<byte> GetPattern(int modeIndex, int pattern) => modeIndex switch
    {
        3 => Patterns3.Slice(pattern * 16, 16),
        7 => Patterns2Mode7.Slice(pattern * 16, 16),
        _ => Patterns2.Slice(pattern * 16, 16),
    };

    private static Partition[] CreatePartitions()
    {
        // The 30 patterns of two subsets, the 19 ones of the mode 7, then the 11 patterns of three subsets
        var result = new Partition[60];
        for (var i = 0; i < result.Length; i++)
        {
            var pattern = i < 30 ? GetPattern(2, i) : i < 49 ? GetPattern(7, i - 30) : GetPattern(3, i - 49);
            var subsets = 0u;
            for (var texel = 0; texel < 16; texel++)
            {
                subsets |= (uint)pattern[texel] << (2 * texel);
            }

            // The first texels of the subsets that the texel 0 is not in
            var anchor1 = pattern.IndexOfAnyExcept(pattern[0]);
            var anchor2 = pattern.IndexOfAnyExcept(pattern[0], pattern[anchor1]);
            result[i] = new Partition(subsets, (byte)anchor1, (byte)Math.Max(anchor2, 0));
        }

        return result;
    }

    private static readonly byte[][] UnquantizedValues = [.. Modes.Select(CreateUnquantizedValues)];

    private static readonly Partition[] Partitions = CreatePartitions();

    /// <summary>A partition pattern.</summary>
    /// <param name="Subsets">The subset of each texel, 2 bits per texel.</param>
    /// <param name="Anchor1">The first texel that is not in the subset of the texel 0.</param>
    /// <param name="Anchor2">The first texel of the third subset; 0 for a pattern of two subsets.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Partition(uint Subsets, byte Anchor1, byte Anchor2);

    /// <summary>Reads the bits of a block from the least significant one.</summary>
    [StructLayout(LayoutKind.Auto)]
    private ref struct BitReader
    {
        private ulong _low;
        private ulong _high;

        public BitReader(ReadOnlySpan<byte> block)
        {
            _low = BinaryPrimitives.ReadUInt64LittleEndian(block);
            _high = BinaryPrimitives.ReadUInt64LittleEndian(block[8..]);
        }

        /// <summary>Reads 1 to 63 bits.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ulong Read(int count)
        {
            var value = _low & ((1UL << count) - 1);
            Skip(count);
            return value;
        }

        /// <summary>Skips 1 to 63 bits.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Skip(int count)
        {
            _low = (_low >> count) | (_high << (64 - count));
            _high >>= count;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Mode(int EndpointBits, int WeightBits, int Subsets, bool DualPlane, int Components, int Packing, bool Bc1H1, bool EtcBi, bool Etc2)
    {
        /// <summary>Gets the number of bits of the transcoding hints (Table 201).</summary>
        public int HintLength { get; } = 1 + (Bc1H1 ? 1 : 0) + 1 + 1 + 3 + 3 + (EtcBi ? 5 : 0) + (Etc2 ? 8 : 0);
    }

    // Tables 224, 225 and 226: the subset of each texel, in raster order, for each pattern
    private static ReadOnlySpan<byte> Patterns2Mode7 =>
    [
        0, 0, 0, 0, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0,
        1, 1, 0, 0, 1, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 1,
        1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 1, 1, 1, 1,
        0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0,
        0, 0, 0, 1, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        0, 1, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1,
        1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 0, 0,
        0, 1, 1, 1, 0, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 0, 1, 1, 1, 0,
        1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 0, 0,
        0, 1, 1, 1, 0, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 1, 1, 0,
        1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 0, 0, 0,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 1, 0, 0, 0,
        0, 0, 1, 1, 0, 1, 1, 0, 1, 1, 0, 0, 1, 0, 0, 0,
        1, 1, 1, 1, 0, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0,
    ];

    private static ReadOnlySpan<byte> Patterns2 =>
    [
        0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1,
        0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1,
        1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0,
        0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 1, 1, 1,
        1, 1, 1, 1, 1, 1, 1, 0, 1, 1, 1, 0, 1, 1, 0, 0,
        0, 0, 1, 1, 0, 1, 1, 1, 0, 1, 1, 1, 1, 1, 1, 1,
        1, 1, 1, 0, 1, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0,
        1, 1, 1, 1, 1, 1, 1, 0, 1, 1, 0, 0, 1, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 1, 1,
        1, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 1, 1, 1, 1, 1, 1,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 1, 0, 0, 0,
        1, 1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0,
        1, 0, 0, 0, 1, 1, 1, 0, 1, 1, 1, 1, 1, 1, 1, 1,
        1, 1, 1, 1, 1, 1, 1, 1, 0, 1, 1, 1, 0, 0, 0, 1,
        0, 1, 1, 1, 0, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0,
        0, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 1, 0, 0, 0, 1, 1, 0, 0, 1, 1, 1, 0,
        1, 1, 1, 1, 1, 1, 1, 1, 0, 1, 1, 1, 0, 0, 1, 1,
        1, 0, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 1, 0,
        0, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0,
        1, 1, 1, 1, 0, 1, 1, 1, 0, 1, 1, 1, 0, 0, 1, 1,
        0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0,
        1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1,
        1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0,
        1, 1, 1, 1, 0, 0, 0, 0, 1, 1, 1, 1, 0, 0, 0, 0,
        1, 0, 0, 1, 0, 0, 1, 1, 0, 1, 1, 0, 1, 1, 0, 0,
    ];

    private static ReadOnlySpan<byte> Patterns3 =>
    [
        0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 2, 2, 1, 1, 2, 2,
        1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 2, 2, 2, 2,
        1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 2, 2, 2, 2,
        1, 1, 1, 1, 2, 2, 2, 2, 0, 0, 0, 0, 0, 0, 0, 0,
        1, 1, 2, 0, 1, 1, 2, 0, 1, 1, 2, 0, 1, 1, 2, 0,
        0, 1, 1, 2, 0, 1, 1, 2, 0, 1, 1, 2, 0, 1, 1, 2,
        0, 2, 1, 1, 0, 2, 1, 1, 0, 2, 1, 1, 0, 2, 1, 1,
        2, 0, 0, 0, 2, 0, 0, 0, 2, 1, 1, 1, 2, 1, 1, 1,
        2, 0, 1, 2, 2, 0, 1, 2, 2, 0, 1, 2, 2, 0, 1, 2,
        1, 1, 1, 1, 0, 0, 0, 0, 2, 2, 2, 2, 1, 1, 1, 1,
        0, 0, 2, 2, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 2, 2,
    ];
}
