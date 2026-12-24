using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The decoders of the blocks of 4×4 texels of the S3TC (BC1, BC2, BC3), RGTC (BC4, BC5) and BPTC (BC6H, BC7) formats,
/// written from the Khronos Data Format Specification 1.3.1, sections 18 to 20, and the Direct3D 11.3 functional
/// specification. They are independent of any container: DDS and KTX 2.0 use them.
/// </summary>
/// <remarks>
/// <para>
/// A block is decoded to its 16 texels in row-major order (texel <c>x + 4y</c>). The specification defines BC1 to BC5 as
/// real numbers (endpoints of 5, 6 or 8 bits as fractions of their maximum, interpolated by thirds, halves, sevenths or
/// fifths); the 8-bit results here are those numbers rounded once to the nearest 8-bit value, halves up. BC7 is defined in
/// integers (Equation 2) and BC6H in half-float bit patterns: both are exact. The signed RGTC formats are decoded to the
/// single-precision float nearest to their value rounded to the nearest multiple of 1/127.
/// </para>
/// <para>
/// A reserved block is not an error: the specification gives its value. A BC7 block whose low byte is 0 decodes to 0 in
/// every channel, a BC6H block of a reserved mode to (0, 0, 0, 1).
/// </para>
/// </remarks>
internal static class BlockDecoder
{
    /// <summary>The number of bytes of a BC1 or BC4 block.</summary>
    public const int SmallBlockLength = 8;

    /// <summary>The number of bytes of a BC2, BC3, BC5, BC6H or BC7 block.</summary>
    public const int LargeBlockLength = 16;

    /// <summary>The half-float bit pattern of 1.</summary>
    private const ushort HalfOne = 0x3C00;

    /// <summary>
    /// Decodes a BC1 block (section 18.2, "BC1 with alpha": DXGI_FORMAT_BC1_UNORM has the 1-bit alpha of the three-color
    /// mode) to 16 RGBA texels of 8 bits.
    /// </summary>
    /// <param name="block">The 8 bytes of the block.</param>
    /// <param name="rgba">The four rows of four texels.</param>
    /// <param name="stride">The distance between two rows, in bytes.</param>
    public static void DecodeBc1(ReadOnlySpan<byte> block, Span<byte> rgba, int stride = 16)
    {
        var bits = BinaryPrimitives.ReadUInt64LittleEndian(block);
        var palette = GetColorPalette((uint)bits, threeColorMode: true);
        bits >>= 32;
        for (var y = 0; y < 4; y++)
        {
            GetColorRow(palette, (uint)bits >> (8 * y)).CopyTo(rgba.Slice(y * stride, 16));
        }
    }

    /// <summary>Decodes a BC2 block (section 18.3): 4-bit alpha, then the colors of BC1 in the four-color mode.</summary>
    /// <param name="block">The 16 bytes of the block.</param>
    /// <param name="rgba">The four rows of four texels.</param>
    /// <param name="stride">The distance between two rows, in bytes.</param>
    public static void DecodeBc2(ReadOnlySpan<byte> block, Span<byte> rgba, int stride = 16)
    {
        var alpha = BinaryPrimitives.ReadUInt64LittleEndian(block);
        var bits = BinaryPrimitives.ReadUInt64LittleEndian(block[8..]);
        var palette = GetColorPalette((uint)bits, threeColorMode: false);
        bits >>= 32;
        for (var y = 0; y < 4; y++)
        {
            // alpha(x, y) / 15, which is exactly a multiple of 17 on the 8-bit scale; each lane moves its 4 bits to the bits 12 to 15
            var alphas = (((Vector128.Create((uint)(alpha >> (16 * y)) & 0xFFFF) * Vector128.Create(1u << 12, 1 << 8, 1 << 4, 1)) >> 12) & Vector128.Create(0xFu)) * Vector128.Create(17u << 24);
            ((GetColorRow(palette, (uint)bits >> (8 * y)).AsUInt32() & Vector128.Create(0x00FFFFFFu)) | alphas).AsByte().CopyTo(rgba.Slice(y * stride, 16));
        }
    }

    /// <summary>Decodes a BC3 block (section 18.4): the alpha of BC4, then the colors of BC1 in the four-color mode.</summary>
    /// <param name="block">The 16 bytes of the block.</param>
    /// <param name="rgba">The four rows of four texels.</param>
    /// <param name="stride">The distance between two rows, in bytes.</param>
    public static void DecodeBc3(ReadOnlySpan<byte> block, Span<byte> rgba, int stride = 16)
    {
        var alpha = BinaryPrimitives.ReadUInt64LittleEndian(block);
        var bits = BinaryPrimitives.ReadUInt64LittleEndian(block[8..]);
        var palette = GetColorPalette((uint)bits, threeColorMode: false);
        var alphaPalette = GetChannelPalette((byte)alpha, (byte)(alpha >> 8));
        alpha >>= 16;
        bits >>= 32;
        for (var y = 0; y < 4; y++)
        {
            // Each lane moves its index of 3 bits to the bits 9 to 11, then to the highest byte; the three other bytes select
            // an entry after the palette, which is 0
            var alphaIndexes = ((Vector128.Create((uint)(alpha >> (12 * y)) & 0xFFF) * Vector128.Create(1u << 9, 1 << 6, 1 << 3, 1)) >> 9) & Vector128.Create(7u);
            var alphas = Vector128.Shuffle(alphaPalette, ((alphaIndexes << 24) | Vector128.Create(0x00080808u)).AsByte());
            ((GetColorRow(palette, (uint)bits >> (8 * y)) & Vector128.Create(0x00FFFFFFu).AsByte()) | alphas).CopyTo(rgba.Slice(y * stride, 16));
        }
    }

    /// <summary>
    /// Decodes an unsigned RGTC channel (the alpha of BC3, BC4 unsigned, a channel of BC5 unsigned; section 19.1) to 16
    /// samples of 8 bits.
    /// </summary>
    /// <param name="block">The 8 bytes of the channel.</param>
    /// <param name="samples">The samples: texel <c>i</c> is written at <c>i × stride</c>.</param>
    /// <param name="stride">The distance between two samples, in bytes.</param>
    public static void DecodeUnsignedChannel(ReadOnlySpan<byte> block, Span<byte> samples, int stride)
    {
        Span<byte> palette = stackalloc byte[16];
        GetChannelPalette(block[0], block[1]).CopyTo(palette);
        var bits = ReadIndices48(block);
        for (var i = 0; i < 16; i++)
        {
            samples[i * stride] = palette[(int)(bits >> (3 * i)) & 7];
        }
    }

    /// <summary>
    /// Decodes a signed RGTC channel (BC4 signed, a channel of BC5 signed; section 19.2) to 16 floats in [-1, 1]: each value
    /// is rounded to the nearest multiple of 1/127, the precision of the format, as the unsigned values are rounded to the
    /// nearest multiple of 1/255 (DirectXTex decodes both so).
    /// </summary>
    /// <param name="block">The 8 bytes of the channel.</param>
    /// <param name="samples">The samples: texel <c>i</c> is written at <c>i × stride</c>.</param>
    /// <param name="stride">The distance between two samples, in floats.</param>
    public static void DecodeSignedChannel(ReadOnlySpan<byte> block, Span<float> samples, int stride)
    {
        // The comparison is made on the stored values; -128 is then read as -127 (RED = -1.0)
        int red0 = (sbyte)block[0];
        int red1 = (sbyte)block[1];
        var value0 = Math.Max(red0, -127);
        var value1 = Math.Max(red1, -127);
        Span<int> palette = stackalloc int[8];
        palette[0] = value0;
        palette[1] = value1;
        if (red0 > red1)
        {
            for (var i = 1; i < 7; i++)
            {
                palette[i + 1] = RoundDivideSigned(((7 - i) * value0) + (i * value1), 7);
            }
        }
        else
        {
            for (var i = 1; i < 5; i++)
            {
                palette[i + 1] = RoundDivideSigned(((5 - i) * value0) + (i * value1), 5);
            }

            palette[6] = -127;
            palette[7] = 127;
        }

        var bits = ReadIndices48(block);
        for (var i = 0; i < 16; i++)
        {
            samples[i * stride] = (float)(palette[(int)(bits >> (3 * i)) & 7] / 127.0);
        }
    }

    /// <summary>Decodes a BC7 block (section 20.1) to 16 RGBA texels of 8 bits.</summary>
    /// <param name="block">The 16 bytes of the block.</param>
    /// <param name="rgba">The four rows of four texels.</param>
    /// <param name="stride">The distance between two rows, in bytes.</param>
    public static void DecodeBc7(ReadOnlySpan<byte> block, Span<byte> rgba, int stride = 16)
    {
        var mode = BitOperations.TrailingZeroCount(block[0] | 0x100);
        if (mode == 8)
        {
            // A low byte of 0 is reserved: every channel of every texel is 0
            for (var y = 0; y < 4; y++)
            {
                rgba.Slice(y * stride, 16).Clear();
            }

            return;
        }

        ref readonly var parameters = ref Bc7Modes[mode];
        var subsets = parameters.Subsets;
        var reader = new BitReader(block);
        reader.Read(mode + 1);
        var partition = (int)reader.Read(parameters.PartitionBits);
        var rotation = (int)reader.Read(parameters.RotationBits);
        var indexSelection = (int)reader.Read(parameters.IndexSelectionBits);

        // The endpoints: every red value (endpoint 0 and 1 of each subset), then green, blue and alpha (at most 30 bits each)
        var endpointCount = subsets * 2;
        var colorBits = parameters.ColorBits;
        var alphaBits = parameters.AlphaBits;
        var reds = (uint)reader.Read(endpointCount * colorBits);
        var greens = (uint)reader.Read(endpointCount * colorBits);
        var blues = (uint)reader.Read(endpointCount * colorBits);
        var alphas = (uint)reader.Read(endpointCount * alphaBits);

        // P-bits: one per endpoint, or one per subset shared by its two endpoints
        var hasPBit = parameters.EndpointPBits || parameters.SharedPBits;
        var pBits = 0u;
        if (parameters.EndpointPBits)
        {
            pBits = (uint)reader.Read(endpointCount);
        }
        else if (parameters.SharedPBits)
        {
            // Only the mode 1, of two subsets
            pBits = (uint)reader.Read(subsets);
            pBits = ((pBits & 1) * 0b0011) | ((pBits >> 1) * 0b1100);
        }

        // Each value becomes the high bits of a byte, the P-bit below them, and its top bits are replicated below. The three
        // colors are computed together, in the bytes of an integer.
        Span<uint> endpoints = stackalloc uint[8];
        endpoints.Clear();
        var colorMask = (1u << colorBits) - 1;
        var alphaMask = (1u << alphaBits) - 1;
        var colorPrecision = hasPBit ? colorBits + 1 : colorBits;
        var alphaPrecision = hasPBit ? alphaBits + 1 : alphaBits;
        var replicatedMask = (0xFFu >> colorPrecision) * 0x010101;
        for (var e = 0; e < endpointCount; e++)
        {
            var color = (reds & colorMask) | ((greens & colorMask) << 8) | ((blues & colorMask) << 16);
            var alpha = alphas & alphaMask;
            reds >>= colorBits;
            greens >>= colorBits;
            blues >>= colorBits;
            alphas >>= alphaBits;
            if (hasPBit)
            {
                var bit = pBits & 1;
                pBits >>= 1;
                color = (color << 1) | (bit * 0x010101);
                alpha = (alpha << 1) | bit;
            }

            color <<= 8 - colorPrecision;
            color |= (color >> colorPrecision) & replicatedMask;
            if (alphaBits == 0)
            {
                alpha = 255;
            }
            else
            {
                alpha <<= 8 - alphaPrecision;
                alpha |= alpha >> alphaPrecision;
            }

            // The first endpoints of the subsets, then the second ones
            endpoints[((e & 1) * 4) + (e >> 1)] = color | (alpha << 24);
        }

        var starts = Vector128.Create(endpoints).AsByte();
        var ends = Vector128.Create(endpoints[4..]).AsByte();

        // Primary indices, then secondary ones; the anchor of a subset has one bit less
        var indexBits = parameters.IndexBits;
        var indexes = InsertZero(reader.Read((16 * indexBits) - subsets), indexBits - 1);
        var subsetCodes = 0u;
        if (subsets == 2)
        {
            subsetCodes = BptcTables.TwoSubsetPartitions[partition];
            indexes = InsertZero(indexes, ((BptcTables.TwoSubsetAnchors[partition] + 1) * indexBits) - 1);
        }
        else if (subsets == 3)
        {
            subsetCodes = BptcTables.ThreeSubsetPartitions[partition];
            int anchor0 = BptcTables.ThreeSubsetSecondAnchors[partition];
            int anchor1 = BptcTables.ThreeSubsetThirdAnchors[partition];
            indexes = InsertZero(indexes, ((Math.Min(anchor0, anchor1) + 1) * indexBits) - 1);
            indexes = InsertZero(indexes, ((Math.Max(anchor0, anchor1) + 1) * indexBits) - 1);
        }

        var secondaryIndexBits = parameters.SecondaryIndexBits;
        if (secondaryIndexBits == 0)
        {
            var weightReader = new Bc7WeightReader(indexes, indexBits);
            for (var y = 0; y < 4; y++)
            {
                InterpolateBc7Row(starts, ends, subsetCodes >> (8 * y), weightReader.ReadRow()).CopyTo(rgba.Slice(y * stride, 16));
            }
        }
        else
        {
            // One subset: the colors and alpha have their own indices
            var secondaryIndexes = InsertZero(reader.Read((16 * secondaryIndexBits) - 1), secondaryIndexBits - 1);
            var colorReader = indexSelection == 0 ? new Bc7WeightReader(indexes, indexBits) : new Bc7WeightReader(secondaryIndexes, secondaryIndexBits);
            var alphaReader = indexSelection == 0 ? new Bc7WeightReader(secondaryIndexes, secondaryIndexBits) : new Bc7WeightReader(indexes, indexBits);

            // Table 120: 1 swaps alpha and red, 2 alpha and green, 3 alpha and blue
            var rotationCodes = Vector128.Create(rotation switch
            {
                1 => 0x00020103u,
                2 => 0x01020300u,
                3 => 0x02030100u,
                _ => 0x03020100u,
            }) + Vector128.Create(0u, 0x04040404, 0x08080808, 0x0C0C0C0C);
            for (var y = 0; y < 4; y++)
            {
                var weights = Vector128.ConditionalSelect(Vector128.Create(0x00FFFFFFu).AsByte(), colorReader.ReadRow(), alphaReader.ReadRow());
                Vector128.Shuffle(InterpolateBc7Row(starts, ends, 0, weights), rotationCodes.AsByte()).CopyTo(rgba.Slice(y * stride, 16));
            }
        }
    }

    /// <summary>Interpolates a row of four BC7 texels: equation 2 of section 20.1.</summary>
    /// <param name="starts">The first endpoint of each subset, RGBA.</param>
    /// <param name="ends">The second endpoint of each subset, RGBA.</param>
    /// <param name="subsetCodes">The subsets of the texels, 2 bits each.</param>
    /// <param name="weights">The weight, from 0 to 64, of each channel.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> InterpolateBc7Row(Vector128<byte> starts, Vector128<byte> ends, uint subsetCodes, Vector128<byte> weights)
    {
        var start = GetColorRow(starts, subsetCodes);
        var end = GetColorRow(ends, subsetCodes);
        var inverse = Vector128.Create((byte)64) - weights;
        var round = Vector128.Create((ushort)32);
        var low = ((Vector128.WidenLower(start) * Vector128.WidenLower(inverse)) + (Vector128.WidenLower(end) * Vector128.WidenLower(weights)) + round) >>> 6;
        var high = ((Vector128.WidenUpper(start) * Vector128.WidenUpper(inverse)) + (Vector128.WidenUpper(end) * Vector128.WidenUpper(weights)) + round) >>> 6;
        return Vector128.Narrow(low, high);
    }

    /// <summary>Inserts a bit of value 0 at a position of an integer.</summary>
    private static ulong InsertZero(ulong value, int position)
    {
        var low = (1UL << position) - 1;
        return (value & low) | ((value & ~low) << 1);
    }

    /// <summary>Decodes a BC6H block (section 20.2) to 16 texels of four half-float bit patterns (red, green, blue, alpha 1).</summary>
    /// <param name="block">The 16 bytes of the block.</param>
    /// <param name="rgba">The 64 half-float patterns of the texels.</param>
    /// <param name="isSigned">Whether the format is BC6H_SF16 (signed) rather than BC6H_UF16.</param>
    public static void DecodeBc6H(ReadOnlySpan<byte> block, Span<ushort> rgba, bool isSigned)
    {
        rgba = rgba[..64];
        var low = BinaryPrimitives.ReadUInt64LittleEndian(block);
        var high = BinaryPrimitives.ReadUInt64LittleEndian(block[8..]);
        var alpha = Vector128.Create(0, 0, 0, HalfOne, 0, 0, 0, HalfOne);
        ref readonly var mode = ref Bc6HModes[(int)low & 0x1F];
        if (mode.Runs is null)
        {
            // A reserved mode (0x13, 0x17, 0x1B, 0x1F) decodes to (0, 0, 0, 1)
            for (var i = 0; i < 64; i += 8)
            {
                alpha.CopyTo(rgba[i..]);
            }

            return;
        }

        // The endpoints E0 to E3, one row of red, green, blue and 0 each, then the partition
        Span<int> fields = stackalloc int[20];
        fields.Clear();
        var middle = (low >> Bc6HRun.MiddleStart) | (high << (64 - Bc6HRun.MiddleStart));
        foreach (ref readonly var run in mode.Runs.AsSpan())
        {
            fields[run.Field] |= ((int)((run.InMiddle ? middle : low) >> run.Shift) & run.Mask) << run.FieldShift;
        }

        // The interpolation of a subset is base + weight × slope: (64 - weight) × E0 + weight × E1 + 32
        var e0 = Vector128.Create<int>(fields);
        var origin = isSigned ? SignExtend(e0, mode.EndpointSign) : e0;
        var start = UnquantizeBc6H(origin, mode.EndpointBits, isSigned);
        var end = UnquantizeBc6H(GetBc6HEndpoint(mode, origin, Vector128.Create<int>(fields[4..]), isSigned), mode.EndpointBits, isSigned);
        var round = Vector128.Create(32);
        var base0 = (start << 6) + round;
        var slope0 = end - start;
        if (!mode.HasTwoSubsets)
        {
            // 4 bits per texel from bit 65; the anchor, texel 0, has one bit less
            var indexes = InsertZero(high >> 1, 3);
            var weights = BptcTables.Weights4;
            for (var i = 0; i < 64; i += 8)
            {
                var first = InterpolateBc6H(base0, slope0, weights[(int)indexes & 0xF], isSigned);
                var second = InterpolateBc6H(base0, slope0, weights[(int)(indexes >> 4) & 0xF], isSigned);
                (Vector128.Narrow(first, second) | alpha).CopyTo(rgba[i..]);
                indexes >>= 8;
            }
        }
        else
        {
            start = UnquantizeBc6H(GetBc6HEndpoint(mode, origin, Vector128.Create<int>(fields[8..]), isSigned), mode.EndpointBits, isSigned);
            end = UnquantizeBc6H(GetBc6HEndpoint(mode, origin, Vector128.Create<int>(fields[12..]), isSigned), mode.EndpointBits, isSigned);
            var base1 = (start << 6) + round;
            var slope1 = end - start;

            // 3 bits per texel from bit 82; the anchors of the two subsets have one bit less
            var partition = fields[16];
            var subsets = BptcTables.TwoSubsetPartitions[partition];
            var indexes = InsertZero(high >> 18, 2);
            indexes = InsertZero(indexes, ((BptcTables.TwoSubsetAnchors[partition] + 1) * 3) - 1);
            var weights = BptcTables.Weights3;
            for (var i = 0; i < 64; i += 8)
            {
                var first = InterpolateBc6H((subsets & 1) == 0 ? base0 : base1, (subsets & 1) == 0 ? slope0 : slope1, weights[(int)indexes & 7], isSigned);
                var second = InterpolateBc6H((subsets & 4) == 0 ? base0 : base1, (subsets & 4) == 0 ? slope0 : slope1, weights[(int)(indexes >> 3) & 7], isSigned);
                (Vector128.Narrow(first, second) | alpha).CopyTo(rgba[i..]);
                indexes >>= 6;
                subsets >>= 4;
            }
        }
    }

    /// <summary>Gets E1, E2 or E3 of a BC6H block: a delta from E0, wrapped at the number of bits of an endpoint, or a value.</summary>
    /// <param name="mode">The mode of the block.</param>
    /// <param name="origin">E0, sign-extended for the signed format.</param>
    /// <param name="value">The bits of the endpoint.</param>
    /// <param name="isSigned">Whether the format is signed.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> GetBc6HEndpoint(in Bc6HMode mode, Vector128<int> origin, Vector128<int> value, bool isSigned)
    {
        if (mode.Transformed)
        {
            value = (origin + SignExtend(value, mode.DeltaSigns)) & Vector128.Create((1 << mode.EndpointBits) - 1);
        }

        return isSigned ? SignExtend(value, mode.EndpointSign) : value;
    }

    /// <summary>Extends the sign of values whose sign bit is given.</summary>
    private static Vector128<int> SignExtend(Vector128<int> value, Vector128<int> sign) => (value ^ sign) - sign;

    /// <summary>The unquantization of endpoints of BC6H: <see cref="UnquantizeUnsigned"/> or <see cref="UnquantizeSigned"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> UnquantizeBc6H(Vector128<int> value, int bits, bool isSigned)
    {
        // The endpoints have 6 to 12 bits, or 16
        if (bits == 16)
            return value;

        var magnitude = isSigned ? Vector128.Abs(value) : value;
        var maximum = Vector128.Create((1 << (isSigned ? bits - 1 : bits)) - 1);
        var result = ((magnitude << 15) + Vector128.Create(0x4000)) >> (bits - 1);
        result = Vector128.ConditionalSelect(Vector128.GreaterThanOrEqual(magnitude, maximum), Vector128.Create(isSigned ? 0x7FFF : 0xFFFF), result);
        result = Vector128.AndNot(result, Vector128.Equals(value, Vector128<int>.Zero));
        if (!isSigned)
            return result;

        var negative = value >> 31;
        return (result ^ negative) - negative;
    }

    /// <summary>Interpolates a BC6H texel, then scales it by 31/64, or its magnitude by 31/32 with the sign bit for the signed format.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> InterpolateBc6H(Vector128<int> offset, Vector128<int> slope, int weight, bool isSigned)
    {
        var value = (offset + (slope * weight)) >> 6;
        if (!isSigned)
            return (((value << 5) - value) >> 6).AsUInt32();

        var magnitude = Vector128.Abs(value);
        return (((magnitude << 5) - magnitude) >> 5).AsUInt32() | (value.AsUInt32() >>> 31 << 15);
    }

    /// <summary>Gets the four RGBA colors of a block of BC1, BC2 or BC3 (section 18.1), without the alpha of BC2 and BC3.</summary>
    /// <param name="colors">The two endpoints, RGB565.</param>
    /// <param name="threeColorMode">Whether the order of the endpoints selects the mode of three colors and a transparent black (BC1).</param>
    /// <remarks>
    /// A color is the nearest integer of <c>255 × s / d</c>, halves up, where <c>s</c> is a sum of endpoint values and
    /// <c>d</c> 3 or 2 times their maximum. It is computed as <c>(s × m + a) &gt;&gt; 12</c>: the constants give the same
    /// result for every <c>s</c> from 0 to <c>d</c> (the tests check them all).
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> GetColorPalette(uint colors, bool threeColorMode)
    {
        // Each lane moves its channel to the bits 11 to 16
        var mask = Vector128.Create(0xF800u, 0x07E0, 0x001F, 0);
        var position = Vector128.Create(1u, 1 << 6, 1 << 11, 0);
        var color0 = ((Vector128.Create(colors & 0xFFFF) & mask) * position) >>> 11;
        var color1 = ((Vector128.Create(colors >> 16) & mask) * position) >>> 11;
        var opaque = Vector128.Create(0u, 0, 0, 255);
        if (!threeColorMode || (colors & 0xFFFF) > (colors >> 16))
        {
            // RGB0, RGB1, (2 × RGB0 + RGB1) / 3 and (RGB0 + 2 × RGB1) / 3
            var sum = color0 + color1;
            var scale = Vector128.Create(11230u, 5526, 11230, 0);
            var offset = Vector128.Create(2080u);
            var thirds = Vector128.Narrow(((sum + color0) * scale) + offset >>> 12 | opaque, ((sum + color1) * scale) + offset >>> 12 | opaque);
            var endpoints = Vector128.Narrow((color0 * Vector128.Create(3u) * scale) + offset >>> 12 | opaque, (color1 * Vector128.Create(3u) * scale) + offset >>> 12 | opaque);
            return Vector128.Narrow(endpoints, thirds);
        }
        else
        {
            // RGB0, RGB1, (RGB0 + RGB1) / 2, then transparent black
            var scale = Vector128.Create(16844u, 8289, 16844, 0);
            var offset = Vector128.Create(2130u);
            var endpoints = Vector128.Narrow(((color0 + color0) * scale) + offset >>> 12 | opaque, ((color1 + color1) * scale) + offset >>> 12 | opaque);
            return Vector128.Narrow(endpoints, Vector128.Narrow(((color0 + color1) * scale) + offset >>> 12 | opaque, Vector128<uint>.Zero));
        }
    }

    /// <summary>Gets the four colors a row of a block selects.</summary>
    /// <param name="palette">The four colors of the block.</param>
    /// <param name="codes">The four codes of 2 bits, from the least significant bits; the other bits are ignored.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> GetColorRow(Vector128<byte> palette, uint codes)
    {
        // Each lane moves its code to the bits 6 and 7; the code c selects the bytes 4c to 4c + 3
        var code = ((Vector128.Create(codes & 0xFF) * Vector128.Create(1u << 6, 1 << 4, 1 << 2, 1)) >>> 6) & Vector128.Create(3u);
        return Vector128.Shuffle(palette, ((code * Vector128.Create(0x04040404u)) + Vector128.Create(0x03020100u)).AsByte());
    }

    /// <summary>Gets the eight values of an unsigned RGTC channel (section 19.1), followed by 0s.</summary>
    /// <param name="value0">The first endpoint.</param>
    /// <param name="value1">The second endpoint.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> GetChannelPalette(uint value0, uint value1)
    {
        // The nearest integer of s / 7 and s / 5 (never a half) is (s + 3) / 7 and (s + 2) / 5; the multiplications by 9363
        // and 13108 are exact divisions for the sums of weighted bytes (the tests check them all)
        Vector128<uint> low;
        Vector128<uint> high;
        var first = Vector128.Create(value0);
        var second = Vector128.Create(value1);
        if (value0 > value1)
        {
            var offset = Vector128.Create(3u);
            var scale = Vector128.Create(9363u);
            low = (((first * Vector128.Create(7u, 0, 6, 5)) + (second * Vector128.Create(0u, 7, 1, 2)) + offset) * scale) >>> 16;
            high = (((first * Vector128.Create(4u, 3, 2, 1)) + (second * Vector128.Create(3u, 4, 5, 6)) + offset) * scale) >>> 16;
        }
        else
        {
            // The two last values are 0 and 255
            var offset = Vector128.Create(2u);
            var scale = Vector128.Create(13108u);
            low = (((first * Vector128.Create(5u, 0, 4, 3)) + (second * Vector128.Create(0u, 5, 1, 2)) + offset) * scale) >>> 16;
            high = ((((first * Vector128.Create(2u, 1, 0, 0)) + (second * Vector128.Create(3u, 4, 0, 0)) + offset) * scale) >>> 16) | Vector128.Create(0u, 0, 0, 255);
        }

        return Vector128.Narrow(Vector128.Narrow(low, high), Vector128<ushort>.Zero);
    }

    /// <summary>Rounds a non-negative fraction to the nearest integer, halves up.</summary>
    private static int RoundDivide(int numerator, int denominator) => ((2 * numerator) + denominator) / (2 * denominator);

    /// <summary>Rounds a fraction of an odd denominator (never a half) to the nearest integer.</summary>
    private static int RoundDivideSigned(int numerator, int denominator) => numerator >= 0 ? RoundDivide(numerator, denominator) : -RoundDivide(-numerator, denominator);

    /// <summary>Reads the 48 bits of the indices of an RGTC channel, after its two endpoints.</summary>
    private static ulong ReadIndices48(ReadOnlySpan<byte> block) => BinaryPrimitives.ReadUInt64LittleEndian(block) >> 16;

    /// <summary>The unquantization of an endpoint of the unsigned format (section 20.2).</summary>
    public static int UnquantizeUnsigned(int value, int bits)
    {
        if (bits >= 15)
            return value;

        if (value == 0)
            return 0;

        if (value == (1 << bits) - 1)
            return 0xFFFF;

        return ((value << 15) + 0x4000) >> (bits - 1);
    }

    /// <summary>The unquantization of an endpoint of the signed format (section 20.2).</summary>
    public static int UnquantizeSigned(int value, int bits)
    {
        if (bits >= 16)
            return value;

        var negative = value < 0;
        if (negative)
        {
            value = -value;
        }

        int result;
        if (value == 0)
        {
            result = 0;
        }
        else if (value >= (1 << (bits - 1)) - 1)
        {
            result = 0x7FFF;
        }
        else
        {
            result = ((value << 15) + 0x4000) >> (bits - 1);
        }

        return negative ? -result : result;
    }

    /// <summary>The BC6H modes by the low 5 bits of a block; the reserved ones have no runs.</summary>
    private static readonly Bc6HMode[] Bc6HModes = CreateBc6HModes();

    private static Bc6HMode[] CreateBc6HModes()
    {
        var result = new Bc6HMode[32];
        foreach (var mode in BptcTables.Bc6HModes)
        {
            var decoded = new Bc6HMode(
                CreateBc6HRuns(BptcTables.Bc6HLayouts.Slice(mode.LayoutOffset, mode.LayoutLength)),
                Vector128.Create(1 << (mode.RedBits - 1), 1 << (mode.GreenBits - 1), 1 << (mode.BlueBits - 1), 0),
                Vector128.Create(1 << (mode.EndpointBits - 1), 1 << (mode.EndpointBits - 1), 1 << (mode.EndpointBits - 1), 0),
                mode.EndpointBits,
                mode.Transformed,
                mode.HasTwoSubsets);

            // The modes 0 and 1 have 2 bits, the others 5
            for (int code = mode.Number; code < 32; code += mode.Number < 2 ? 4 : 32)
            {
                result[code] = decoded;
            }
        }

        return result;
    }

    /// <summary>Gathers the consecutive bits of a layout that set consecutive bits of the same field.</summary>
    private static Bc6HRun[] CreateBc6HRuns(ReadOnlySpan<byte> layout)
    {
        var runs = new List<Bc6HRun>();
        for (var start = 0; start < layout.Length;)
        {
            var end = start + 1;
            while (end < layout.Length && layout[end] == layout[end - 1] + 1 && layout[end] >> 4 == layout[start] >> 4)
            {
                end++;
            }

            // The field 0 is the mode, 1 the partition, the others the red, green and blue of E0 to E3
            var field = layout[start] >> 4;
            if (field != 0)
            {
                var inMiddle = end > 64;
                runs.Add(new Bc6HRun(
                    inMiddle,
                    (byte)(inMiddle ? start - Bc6HRun.MiddleStart : start),
                    (byte)(field == 1 ? 16 : ((field - 2) / 3 * 4) + ((field - 2) % 3)),
                    (byte)(layout[start] & 0xF),
                    (ushort)((1 << (end - start)) - 1)));
            }

            start = end;
        }

        return [.. runs];
    }

    /// <summary>The bits of a BC6H block that give consecutive bits of an endpoint or of the partition.</summary>
    /// <param name="InMiddle">Whether the bits are in the 64 bits of the block from <see cref="MiddleStart"/> rather than the first ones.</param>
    /// <param name="Shift">The position of the first bit in these 64 bits.</param>
    /// <param name="Field">The index of the value.</param>
    /// <param name="FieldShift">The position of the first bit in the value.</param>
    /// <param name="Mask">The mask of the number of bits.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Bc6HRun(bool InMiddle, byte Shift, byte Field, byte FieldShift, ushort Mask)
    {
        /// <summary>The fields end at the bit 82 at most, so that each run is in one of the two parts.</summary>
        public const int MiddleStart = 40;
    }

    /// <summary>What the decoder needs of a BC6H mode.</summary>
    /// <param name="Runs">The bits of the endpoints and of the partition; <see langword="null"/> for a reserved mode.</param>
    /// <param name="DeltaSigns">The sign bits of the red, green and blue of a transformed endpoint.</param>
    /// <param name="EndpointSign">The sign bit of the red, green and blue of an endpoint.</param>
    /// <param name="EndpointBits">The number of bits of an endpoint.</param>
    /// <param name="Transformed">Whether E1 to E3 are deltas from E0.</param>
    /// <param name="HasTwoSubsets">Whether the mode has two subsets.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Bc6HMode(Bc6HRun[]? Runs, Vector128<int> DeltaSigns, Vector128<int> EndpointSign, int EndpointBits, bool Transformed, bool HasTwoSubsets);

    /// <summary>The parameters of a BC7 mode (Table 109).</summary>
    internal readonly record struct Bc7Mode(int Subsets, int PartitionBits, int RotationBits, int IndexSelectionBits, int ColorBits, int AlphaBits, bool EndpointPBits, bool SharedPBits, int IndexBits, int SecondaryIndexBits);

    internal static readonly Bc7Mode[] Bc7Modes =
    [
        new(3, 4, 0, 0, 4, 0, EndpointPBits: true, SharedPBits: false, 3, 0),
        new(2, 6, 0, 0, 6, 0, EndpointPBits: false, SharedPBits: true, 3, 0),
        new(3, 6, 0, 0, 5, 0, EndpointPBits: false, SharedPBits: false, 2, 0),
        new(2, 6, 0, 0, 7, 0, EndpointPBits: true, SharedPBits: false, 2, 0),
        new(1, 0, 2, 1, 5, 6, EndpointPBits: false, SharedPBits: false, 2, 3),
        new(1, 0, 2, 0, 7, 8, EndpointPBits: false, SharedPBits: false, 2, 2),
        new(1, 0, 0, 0, 7, 7, EndpointPBits: true, SharedPBits: false, 4, 0),
        new(2, 6, 0, 0, 5, 5, EndpointPBits: true, SharedPBits: false, 2, 0),
    ];

    /// <summary>Reads the weights of the rows of a BC7 block from its indices.</summary>
    [StructLayout(LayoutKind.Auto)]
    private ref struct Bc7WeightReader
    {
        private readonly Vector128<byte> _weights;
        private readonly Vector128<uint> _positions;
        private readonly int _bits;
        private ulong _indexes;

        /// <param name="indexes">The 16 indices, all of <paramref name="bits"/> bits.</param>
        /// <param name="bits">The number of bits of an index: 2, 3 or 4.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Bc7WeightReader(ulong indexes, int bits)
        {
            _indexes = indexes;
            _bits = bits;
            _positions = Vector128.Create(1u << (3 * bits), 1u << (2 * bits), 1u << bits, 1u);
            _weights = bits switch
            {
                2 => Vector128.Create(BptcTables.Weights2[0], BptcTables.Weights2[1], BptcTables.Weights2[2], BptcTables.Weights2[3], 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
                3 => Vector128.Create(Vector64.Create(BptcTables.Weights3), Vector64<byte>.Zero),
                _ => Vector128.Create(BptcTables.Weights4),
            };
        }

        /// <summary>Reads the weights of the next four texels, each one repeated for the four channels.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector128<byte> ReadRow()
        {
            // Each lane moves its index to the top of the bits of the row
            var row = (uint)_indexes & ((1u << (4 * _bits)) - 1);
            _indexes >>= 4 * _bits;
            var index = ((Vector128.Create(row) * _positions) >>> (3 * _bits)) & Vector128.Create((1u << _bits) - 1);
            return Vector128.Shuffle(_weights, (index * Vector128.Create(0x01010101u)).AsByte());
        }
    }

    /// <summary>Reads the bits of a 128-bit block from the least significant one.</summary>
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

        public readonly ulong Peek(int count) => _low & ((1UL << count) - 1);

        public ulong Read(int count)
        {
            if (count == 0)
                return 0;

            var value = _low & ((1UL << count) - 1);
            _low = (_low >> count) | (_high << (64 - count));
            _high >>= count;
            return value;
        }
    }
}
