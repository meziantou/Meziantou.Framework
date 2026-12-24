using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// The block decoders on blocks spelled out bit by bit, whose texels are computed by hand from the Khronos Data Format
/// Specification 1.3.1 (sections 18 to 20). The corpus compares whole surfaces with DirectXTex and OpenImageIO.
/// </summary>
public sealed class BlockDecoderTests
{
    [Fact]
    public void Bc1FourColorModeInterpolatesThirds()
    {
        // color0 = pure red (0xF800) > color1 = pure blue (0x001F); codes 0, 1, 2, 3 on the first row
        byte[] block = [0x00, 0xF8, 0x1F, 0x00, 0b11_10_01_00, 0, 0, 0];
        var texels = new byte[64];
        BlockDecoder.DecodeBc1(block, texels);
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, texels[0..4]);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, texels[4..8]);

        // (2 × 31/31 + 0) / 3 = 2/3 → 170; (0 + 2 × 31/31) / 3 → 170 of blue
        Assert.Equal(new byte[] { 170, 0, 85, 255 }, texels[8..12]);
        Assert.Equal(new byte[] { 85, 0, 170, 255 }, texels[12..16]);

        // The other rows are code 0
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, texels[16..20]);
    }

    [Fact]
    public void Bc1ThreeColorModeHasTransparentBlack()
    {
        // color0 = 0x001F (blue) <= color1 = 0xF800 (red): code 2 is the half, code 3 transparent black
        byte[] block = [0x1F, 0x00, 0x00, 0xF8, 0b11_10_01_00, 0, 0, 0];
        var texels = new byte[64];
        BlockDecoder.DecodeBc1(block, texels);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, texels[0..4]);
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, texels[4..8]);

        // (31/31 + 0) / 2 × 255 = 127.5: the exact half rounds up
        Assert.Equal(new byte[] { 128, 0, 128, 255 }, texels[8..12]);
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, texels[12..16]);
    }

    [Fact]
    public void Bc1ExpandsFiveAndSixBitEndpointsToTheNearestByte()
    {
        // 28/31 × 255 = 230.3 (bit replication would give 231); 21/63 × 255 = 85
        var color = (ushort)((28 << 11) | (21 << 5) | 1);
        byte[] block = [(byte)color, (byte)(color >> 8), 0, 0, 0, 0, 0, 0];
        var texels = new byte[64];
        BlockDecoder.DecodeBc1(block, texels);
        Assert.Equal(new byte[] { 230, 85, 8, 255 }, texels[0..4]);
    }

    [Fact]
    public void ColorPalettesAreTheNearestBytesOfEveryPairOfEndpoints()
    {
        // The three channels are independent: every pair of 6-bit values, with the red and the blue of their 5 low bits. The
        // pairs of BC1 in descending order are the four-color mode, the others the three-color mode.
        const int Stride = 21;
        var block = new byte[16];
        var texels = new byte[(3 * Stride) + 16];
        block.AsSpan(4, 4).Fill(0b11_10_01_00);
        block.AsSpan(12, 4).Fill(0b11_10_01_00);
        for (var value0 = 0; value0 < 64; value0++)
        {
            for (var value1 = 0; value1 < 64; value1++)
            {
                int[] first = [value0 & 31, value0, value0 & 31];
                int[] second = [value1 & 31, value1, value1 & 31];
                var color0 = (ushort)((first[0] << 11) | (first[1] << 5) | first[2]);
                var color1 = (ushort)((second[0] << 11) | (second[1] << 5) | second[2]);
                BinaryPrimitives.WriteUInt16LittleEndian(block, color0);
                BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(2), color1);
                block.AsSpan(0, 8).CopyTo(block.AsSpan(8));
                foreach (var isBc1 in new[] { true, false })
                {
                    var expected = new byte[16];
                    for (var channel = 0; channel < 3; channel++)
                    {
                        var maximum = channel == 1 ? 63 : 31;
                        expected[channel] = Round(first[channel], maximum);
                        expected[4 + channel] = Round(second[channel], maximum);
                        if (!isBc1 || color0 > color1)
                        {
                            expected[8 + channel] = Round((2 * first[channel]) + second[channel], 3 * maximum);
                            expected[12 + channel] = Round(first[channel] + (2 * second[channel]), 3 * maximum);
                        }
                        else
                        {
                            expected[8 + channel] = Round(first[channel] + second[channel], 2 * maximum);
                        }
                    }

                    expected[3] = expected[7] = expected[11] = 255;
                    expected[15] = isBc1 && color0 <= color1 ? (byte)0 : (byte)255;
                    if (isBc1)
                    {
                        BlockDecoder.DecodeBc1(block.AsSpan(0, 8), texels, Stride);
                    }
                    else
                    {
                        // The alpha of BC3: the endpoints are the bytes of the color, so it is checked by the next test
                        BlockDecoder.DecodeBc3(block, texels, Stride);
                        expected[3] = texels[3];
                        expected[7] = texels[7];
                        expected[11] = texels[11];
                        expected[15] = texels[15];
                    }

                    for (var y = 0; y < (isBc1 ? 4 : 1); y++)
                    {
                        Assert.Equal(expected, texels.AsSpan(y * Stride, 16).ToArray());
                    }
                }
            }
        }

        static byte Round(int numerator, int denominator) => (byte)(((2 * 255 * numerator) + denominator) / (2 * denominator));
    }

    [Fact]
    public void ChannelPalettesAreTheNearestBytesOfEveryPairOfEndpoints()
    {
        // The 16 indices: 0 to 7, then 7 to 0
        var indexes = 0UL;
        for (var i = 0; i < 16; i++)
        {
            indexes |= (ulong)(i < 8 ? i : 15 - i) << (16 + (3 * i));
        }

        var block = new byte[16];
        var samples = new byte[16];
        var texels = new byte[64];
        for (var value0 = 0; value0 < 256; value0++)
        {
            for (var value1 = 0; value1 < 256; value1++)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(block, indexes | ((ulong)value1 << 8) | (uint)value0);
                BlockDecoder.DecodeUnsignedChannel(block, samples, stride: 1);
                BlockDecoder.DecodeBc3(block, texels);
                for (var i = 0; i < 16; i++)
                {
                    var index = i < 8 ? i : 15 - i;
                    var steps = value0 > value1 ? 7 : 5;
                    var expected = index switch
                    {
                        0 => value0,
                        1 => value1,
                        _ when index - 1 < steps => ((2 * (((steps + 1 - index) * value0) + ((index - 1) * value1))) + steps) / (2 * steps),
                        6 => 0,
                        _ => 255,
                    };
                    if (samples[i] != expected || texels[(i * 4) + 3] != expected)
                    {
                        Assert.Fail($"Endpoints {value0} and {value1}, index {index}: {samples[i]} and {texels[(i * 4) + 3]} instead of {expected}.");
                    }
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Bc7MatchesTheScalarReferenceInEveryMode()
    {
        var random = new Random(7);
        const int Stride = 19;
        var block = new byte[16];
        var expected = new byte[64];
        var actual = new byte[(3 * Stride) + 16];
        for (var round = 0; round < 90_000; round++)
        {
            random.NextBytes(block);
            var mode = round % 9;
            block[0] = mode == 8 ? (byte)0 : (byte)((block[0] & (0xFE << mode)) | (1 << mode));
            DecodeBc7Reference(block, expected);
            BlockDecoder.DecodeBc7(block, actual, Stride);
            for (var y = 0; y < 4; y++)
            {
                Assert.True(expected.AsSpan(y * 16, 16).SequenceEqual(actual.AsSpan(y * Stride, 16)), $"Mode {mode}, row {y} of {Convert.ToHexString(block)}");
            }
        }
    }

    [Fact]
    public void Bc2AlphaIsFourBitsTimes17AndColorsUseFourColors()
    {
        // Alpha nibbles 0, 1, 15 for the first three texels; the colors of BC1 with color0 <= color1 still use four colors
        byte[] block = [0x10, 0x0F, 0, 0, 0, 0, 0, 0, 0x1F, 0x00, 0x00, 0xF8, 0b00_00_11_10, 0, 0, 0];
        var texels = new byte[64];
        BlockDecoder.DecodeBc2(block, texels);
        Assert.Equal(0, texels[3]);
        Assert.Equal(17, texels[7]);
        Assert.Equal(255, texels[11]);

        // Code 2 is (2 × blue + red) / 3, code 3 is (blue + 2 × red) / 3: never transparent
        Assert.Equal(new byte[] { 85, 0, 170 }, texels[0..3]);
        Assert.Equal(new byte[] { 170, 0, 85 }, texels[4..7]);
    }

    [Fact]
    public void RgtcChannelHasEightAndSixValueModes()
    {
        // red0 = 200 > red1 = 10: (6 × 200 + 10) / 7 = 172.86 → 173, ..., (200 + 6 × 10) / 7 = 37.14 → 37
        var samples = new byte[16];
        BlockDecoder.DecodeUnsignedChannel(Channel(200, 10, [0, 1, 2, 3, 4, 5, 6, 7]), samples, stride: 1);
        Assert.Equal(new byte[] { 200, 10, 173, 146, 119, 91, 64, 37 }, samples[..8]);

        // red0 = 10 <= red1 = 200: fifths, then 0 and 255
        BlockDecoder.DecodeUnsignedChannel(Channel(10, 200, [0, 1, 2, 3, 4, 5, 6, 7]), samples, stride: 1);
        Assert.Equal(new byte[] { 10, 200, 48, 86, 124, 162, 0, 255 }, samples[..8]);
    }

    [Fact]
    public void SignedRgtcChannelReadsMinus128AsMinus127AndRoundsToMultiplesOf1Over127()
    {
        var samples = new float[16];

        // red0 = -9 > red1 = -57: (2 × -9 + 5 × -57) / 7 = -43.29 → -43 (code 6)
        BlockDecoder.DecodeSignedChannel(Channel(unchecked((byte)-9), unchecked((byte)-57), [0, 1, 6]), samples, stride: 1);
        Assert.Equal((float)(-9 / 127.0), samples[0]);
        Assert.Equal((float)(-57 / 127.0), samples[1]);
        Assert.Equal((float)(-43 / 127.0), samples[2]);

        // red0 = -128 is compared as -128 (so it is <= red1 = -127, the six-value mode) and read as -1
        BlockDecoder.DecodeSignedChannel(Channel(0x80, 0x81, [0, 1, 6, 7]), samples, stride: 1);
        Assert.Equal(-1f, samples[0]);
        Assert.Equal(-1f, samples[1]);
        Assert.Equal(-1f, samples[2]);
        Assert.Equal(1f, samples[3]);
    }

    [Fact]
    public void Bc7ReservedLowByteDecodesToZero()
    {
        var block = new byte[16];
        block[1] = 0xFF;
        var texels = Enumerable.Repeat((byte)0xAA, 64).ToArray();
        BlockDecoder.DecodeBc7(block, texels);
        Assert.All(texels, value => value == 0);
    }

    [Fact]
    public void Bc7Mode6InterpolatesSevenBitEndpointsWithPBits()
    {
        // Mode 6 (bit 6 set): R0 = 0, R1 = 127, G and B and A as R; P-bits 0 and 1; every 4-bit index 15 (the anchor has 3 bits, 7)
        var bits = new System.Collections.BitArray(128);
        bits[6] = true;
        var position = 7;
        foreach (var value in new[] { 0, 127, 0, 127, 0, 127, 0, 127 })
        {
            for (var i = 0; i < 7; i++)
                bits[position++] = ((value >> i) & 1) != 0;
        }

        bits[position++] = false;
        bits[position++] = true;
        Assert.Equal(65, position);
        while (position < 128)
            bits[position++] = true;

        var block = new byte[16];
        bits.CopyTo(block, 0);
        var texels = new byte[64];
        BlockDecoder.DecodeBc7(block, texels);

        // E0 = (0 << 1 | 0) → 0; E1 = (127 << 1 | 1) = 255. Texel 0 has index 7 (weight 30): (34 × 0 + 30 × 255 + 32) >> 6 = 120
        Assert.Equal(new byte[] { 120, 120, 120, 120 }, texels[0..4]);

        // The other texels have index 15 (weight 64): 255
        Assert.Equal(new byte[] { 255, 255, 255, 255 }, texels[4..8]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Bc6HMatchesTheScalarReferenceInEveryMode(bool isSigned)
    {
        // The 32 values of the low 5 bits are all the modes, the reserved ones included
        var random = new Random(6);
        var block = new byte[16];
        var expected = new ushort[64];
        var actual = new ushort[64];
        for (var round = 0; round < 160_000; round++)
        {
            random.NextBytes(block);
            block[0] = (byte)((block[0] & 0xE0) | (round & 0x1F));
            if ((round >> 5) % 5 == 0)
            {
                // Runs of 0 or 1: the extreme endpoints and deltas
                var fill = (round & 32) == 0 ? (byte)0 : (byte)0xFF;
                block.AsSpan(1 + random.Next(6), random.Next(4, 10)).Fill(fill);
            }

            DecodeBc6HReference(block, expected, isSigned);
            BlockDecoder.DecodeBc6H(block, actual, isSigned);
            if (!expected.AsSpan().SequenceEqual(actual))
            {
                Assert.Fail($"The block {Convert.ToHexString(block)} gives {string.Join(',', actual)} instead of {string.Join(',', expected)}.");
            }
        }
    }

    [Fact]
    public void Bc6HReservedModeDecodesToOpaqueBlack()
    {
        var block = new byte[16];
        block[0] = 0x13;
        var texels = new ushort[64];
        BlockDecoder.DecodeBc6H(block, texels, isSigned: false);
        Assert.Equal(new ushort[] { 0, 0, 0, 0x3C00 }, texels[0..4]);
    }

    [Fact]
    public void Bc6HMode3UnquantizesTenBitEndpoints()
    {
        // Mode 0x03: endpoints of 10 bits, not transformed; E0 = 0, E1 = 1023; every index bit set
        var bits = new System.Collections.BitArray(128);
        bits[0] = true;
        bits[1] = true;
        for (var i = 35; i < 65; i++)
            bits[i] = true;

        for (var i = 65; i < 128; i++)
            bits[i] = true;

        var block = new byte[16];
        bits.CopyTo(block, 0);
        var texels = new ushort[64];
        BlockDecoder.DecodeBc6H(block, texels, isSigned: false);

        // 1023 is the maximum: 0xFFFF. Texel 0 (3-bit index 7, weight 30): (30 × 65535 + 32) >> 6 = 30720, × 31 >> 6 = 14880
        Assert.Equal(new ushort[] { 14880, 14880, 14880, 0x3C00 }, texels[0..4]);

        // Index 15 (weight 64): 65535 × 31 >> 6 = 31743, the half 65504
        Assert.Equal(new ushort[] { 31743, 31743, 31743, 0x3C00 }, texels[4..8]);
        Assert.Equal(65504f, (float)BitConverter.UInt16BitsToHalf(texels[4]));

        // The signed format: 1023 is the 10-bit value -1, whose magnitude 1 unquantizes to (1 << 15 + 0x4000) >> 9 = 96
        BlockDecoder.DecodeBc6H(block, texels, isSigned: true);
        Assert.Equal((ushort)(((96 * 31) >> 5) | 0x8000), texels[4]);
    }

    /// <summary>An RGTC channel: two endpoints and 3-bit codes for the first texels.</summary>
    private static byte[] Channel(byte red0, byte red1, int[] codes)
    {
        ulong bits = 0;
        for (var i = 0; i < codes.Length; i++)
            bits |= (ulong)codes[i] << (3 * i);

        var block = new byte[8];
        block[0] = red0;
        block[1] = red1;
        for (var i = 0; i < 6; i++)
            block[2 + i] = (byte)(bits >> (8 * i));

        return block;
    }

    /// <summary>The decoder of BC6H blocks written bit by bit and sample by sample, as the specification describes it.</summary>
    private static void DecodeBc6HReference(ReadOnlySpan<byte> block, Span<ushort> rgba, bool isSigned)
    {
        var reader = new ReferenceBitReader(block);
        var modeNumber = block[0] & 3;
        if (modeNumber >= 2)
        {
            modeNumber = block[0] & 0x1F;
        }

        var modeIndex = -1;
        var modes = BptcTables.Bc6HModes;
        for (var i = 0; i < modes.Length; i++)
        {
            if (modes[i].Number == modeNumber)
            {
                modeIndex = i;
                break;
            }
        }

        if (modeIndex < 0)
        {
            // A reserved mode (0x13, 0x17, 0x1B, 0x1F) decodes to (0, 0, 0, 1)
            for (var i = 0; i < 16; i++)
            {
                rgba.Slice(i * 4, 3).Clear();
                rgba[(i * 4) + 3] = (ushort)0x3C00;
            }

            return;
        }

        var mode = modes[modeIndex];

        // The fields of the mode: 0 the mode, 1 the partition, then R0, G0, B0, R1, ... B3
        Span<int> fields = stackalloc int[14];
        fields.Clear();
        var layout = BptcTables.Bc6HLayouts.Slice(mode.LayoutOffset, mode.LayoutLength);
        foreach (var destination in layout)
        {
            fields[destination >> 4] |= (int)reader.Read(1) << (destination & 0xF);
        }

        var partition = fields[1];
        var subsets = mode.HasTwoSubsets ? 2 : 1;
        var endpointCount = subsets * 2;
        var endpointBits = mode.EndpointBits;
        Span<int> deltaBits = [mode.RedBits, mode.GreenBits, mode.BlueBits];
        Span<int> endpoints = stackalloc int[12];
        for (var e = 0; e < endpointCount; e++)
        {
            for (var channel = 0; channel < 3; channel++)
            {
                endpoints[(e * 3) + channel] = fields[2 + (e * 3) + channel];
            }
        }

        // E0 is sign-extended for the signed format; E1 to E3 for the signed format or transformed endpoints (deltas)
        for (var channel = 0; channel < 3; channel++)
        {
            if (isSigned)
            {
                endpoints[channel] = SignExtend(endpoints[channel], endpointBits);
            }

            for (var e = 1; e < endpointCount; e++)
            {
                ref var value = ref endpoints[(e * 3) + channel];
                if (mode.Transformed)
                {
                    // The deltas from E0, wrapped at the number of bits of an endpoint
                    var delta = SignExtend(value, deltaBits[channel]);
                    value = (endpoints[channel] + delta) & ((1 << endpointBits) - 1);
                    if (isSigned)
                    {
                        value = SignExtend(value, endpointBits);
                    }
                }
                else if (isSigned)
                {
                    value = SignExtend(value, endpointBits);
                }
            }
        }

        for (var i = 0; i < endpointCount * 3; i++)
        {
            endpoints[i] = isSigned ? BlockDecoder.UnquantizeSigned(endpoints[i], endpointBits) : BlockDecoder.UnquantizeUnsigned(endpoints[i], endpointBits);
        }

        // The indices follow the layout: 4 bits per texel with one subset, 3 bits with two; an anchor has one bit less
        var indexBits = subsets == 1 ? 4 : 3;
        var weights = BptcTables.GetWeights(indexBits);
        for (var i = 0; i < 16; i++)
        {
            var bits = BptcTables.IsAnchor(subsets, partition, i) ? indexBits - 1 : indexBits;
            int weight = weights[(int)reader.Read(bits)];
            var subset = BptcTables.GetSubset(subsets, partition, i);
            for (var channel = 0; channel < 3; channel++)
            {
                var e0 = endpoints[(subset * 6) + channel];
                var e1 = endpoints[(subset * 6) + 3 + channel];
                var value = (((64 - weight) * e0) + (weight * e1) + 32) >> 6;
                rgba[(i * 4) + channel] = isSigned ? (value < 0 ? (ushort)(((-value * 31) >> 5) | 0x8000) : (ushort)((value * 31) >> 5)) : (ushort)((value * 31) >> 6);
            }

            rgba[(i * 4) + 3] = (ushort)0x3C00;
        }

        static int SignExtend(int value, int bits) => (value << (32 - bits)) >> (32 - bits);
    }

    /// <summary>The decoder of BC7 blocks written texel by texel, as the specification describes it.</summary>
    private static void DecodeBc7Reference(ReadOnlySpan<byte> block, Span<byte> rgba)
    {
        var reader = new ReferenceBitReader(block);
        var mode = 0;
        while (mode < 8 && reader.Read(1) == 0)
        {
            mode++;
        }

        if (mode == 8)
        {
            // A low byte of 0 is reserved: every channel of every texel is 0
            rgba[..64].Clear();
            return;
        }

        var parameters = BlockDecoder.Bc7Modes[mode];
        var subsets = parameters.Subsets;
        var partition = (int)reader.Read(parameters.PartitionBits);
        var rotation = (int)reader.Read(parameters.RotationBits);
        var indexSelection = (int)reader.Read(parameters.IndexSelectionBits);

        // The endpoints: every red value (endpoint 0 and 1 of each subset), then green, blue and alpha
        var endpointCount = subsets * 2;
        Span<byte> endpoints = stackalloc byte[6 * 4];
        for (var channel = 0; channel < 3; channel++)
        {
            for (var e = 0; e < endpointCount; e++)
            {
                endpoints[(e * 4) + channel] = (byte)reader.Read(parameters.ColorBits);
            }
        }

        for (var e = 0; e < endpointCount; e++)
        {
            endpoints[(e * 4) + 3] = parameters.AlphaBits == 0 ? (byte)255 : (byte)reader.Read(parameters.AlphaBits);
        }

        // P-bits: one per endpoint, or one per subset shared by its two endpoints
        Span<int> pBits = stackalloc int[6];
        var hasPBit = parameters.EndpointPBits || parameters.SharedPBits;
        if (parameters.EndpointPBits)
        {
            for (var e = 0; e < endpointCount; e++)
            {
                pBits[e] = (int)reader.Read(1);
            }
        }
        else if (parameters.SharedPBits)
        {
            for (var s = 0; s < subsets; s++)
            {
                var bit = (int)reader.Read(1);
                pBits[s * 2] = bit;
                pBits[(s * 2) + 1] = bit;
            }
        }

        // Each value becomes the high bits of a byte, the P-bit below them, and its top bits are replicated below
        for (var e = 0; e < endpointCount; e++)
        {
            for (var channel = 0; channel < 4; channel++)
            {
                var bits = channel == 3 ? parameters.AlphaBits : parameters.ColorBits;
                if (bits == 0)
                    continue;

                int value = endpoints[(e * 4) + channel];
                if (hasPBit)
                {
                    value = (value << 1) | pBits[e];
                    bits++;
                }

                value <<= 8 - bits;
                value |= value >> bits;
                endpoints[(e * 4) + channel] = (byte)value;
            }
        }

        // Primary indices, then secondary ones; the anchor of a subset has one bit less
        Span<byte> primary = stackalloc byte[16];
        Span<byte> secondary = stackalloc byte[16];
        for (var i = 0; i < 16; i++)
        {
            var bits = BptcTables.IsAnchor(subsets, partition, i) ? parameters.IndexBits - 1 : parameters.IndexBits;
            primary[i] = (byte)reader.Read(bits);
        }

        if (parameters.SecondaryIndexBits > 0)
        {
            for (var i = 0; i < 16; i++)
            {
                var bits = i == 0 ? parameters.SecondaryIndexBits - 1 : parameters.SecondaryIndexBits;
                secondary[i] = (byte)reader.Read(bits);
            }
        }

        var hasSecondary = parameters.SecondaryIndexBits > 0;
        var colorFromSecondary = hasSecondary && indexSelection == 1;
        var alphaFromSecondary = hasSecondary && indexSelection == 0;
        var colorWeights = BptcTables.GetWeights(colorFromSecondary ? parameters.SecondaryIndexBits : parameters.IndexBits);
        var alphaWeights = BptcTables.GetWeights(alphaFromSecondary ? parameters.SecondaryIndexBits : parameters.IndexBits);
        for (var i = 0; i < 16; i++)
        {
            var subset = BptcTables.GetSubset(subsets, partition, i);
            var e0 = endpoints.Slice(subset * 8, 4);
            var e1 = endpoints.Slice((subset * 8) + 4, 4);
            int colorWeight = colorWeights[colorFromSecondary ? secondary[i] : primary[i]];
            int alphaWeight = alphaWeights[alphaFromSecondary ? secondary[i] : primary[i]];
            var texel = rgba.Slice(i * 4, 4);
            for (var channel = 0; channel < 3; channel++)
            {
                texel[channel] = (byte)((((64 - colorWeight) * e0[channel]) + (colorWeight * e1[channel]) + 32) >> 6);
            }

            texel[3] = (byte)((((64 - alphaWeight) * e0[3]) + (alphaWeight * e1[3]) + 32) >> 6);
            if (rotation != 0)
            {
                // Table 120: 1 swaps alpha and red, 2 alpha and green, 3 alpha and blue
                (texel[3], texel[rotation - 1]) = (texel[rotation - 1], texel[3]);
            }
        }
    }

    /// <summary>Reads the bits of a 128-bit block from the least significant one.</summary>
    [StructLayout(LayoutKind.Auto)]
    private ref struct ReferenceBitReader
    {
        private ulong _low;
        private ulong _high;

        public ReferenceBitReader(ReadOnlySpan<byte> block)
        {
            _low = BinaryPrimitives.ReadUInt64LittleEndian(block);
            _high = BinaryPrimitives.ReadUInt64LittleEndian(block[8..]);
        }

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
