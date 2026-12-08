using System.Buffers.Binary;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>Reads and writes the texels of the textures of the software backend, as 4 components.</summary>
internal static class SoftwareTexels
{
    /// <summary>Reads a texel (or a sample) of a slice of a mip level: missing components are (0, 0, 0, 1).</summary>
    public static void Read(SoftwareGpuTexture texture, GpuTextureFormat format, SoftwareTexturePlane plane, uint mipLevel, uint slice, uint x, uint y, uint sample, Span<double> value)
    {
        var data = texture.GetData(plane, mipLevel);
        value[1] = 0;
        value[2] = 0;
        value[3] = 1;
        switch (plane)
        {
            case SoftwareTexturePlane.Depth:
            {
                var offset = texture.GetOffset(plane, mipLevel, slice, x, y) + ((int)sample * texture.GetElementBytes(plane));
                value[0] = texture.Format == GpuTextureFormat.Depth16unorm
                    ? BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]) / 65535.0
                    : BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);
                return;
            }

            case SoftwareTexturePlane.Stencil:
                value[0] = data[texture.GetOffset(plane, mipLevel, slice, x, y) + (int)sample];
                return;
        }

        var info = texture.Info;
        if (info.IsCompressed)
        {
            var block = data.Slice(texture.GetOffset(plane, mipLevel, slice, x / (uint)info.BlockWidth, y / (uint)info.BlockHeight), info.BlockBytes);
            var texels = GetDecodedBlock(format, block);
            var index = (int)((((y % (uint)info.BlockHeight) * (uint)info.BlockWidth) + (x % (uint)info.BlockWidth)) * 4);
            texels.AsSpan(index, 4).CopyTo(value);
            return;
        }

        var position = texture.GetOffset(plane, mipLevel, slice, x, y) + ((int)sample * info.BlockBytes);
        GpuTexelCodec.Decode(format, data.Slice(position, info.BlockBytes), value);
    }

    /// <summary>
    /// Decodes a block, or returns the texels of a block that the thread decoded recently when the format and the bytes are the
    /// same: the filtering and the gathers read several texels of the neighbor blocks, and an ASTC block of up to 144 texels is
    /// long to decode.
    /// </summary>
    private static double[] GetDecodedBlock(GpuTextureFormat format, ReadOnlySpan<byte> block)
    {
        var cache = s_decodedBlocks ??= new DecodedBlock[DecodedBlockCount];
        foreach (var entry in cache)
        {
            if (entry is { Texels: { } cached } && entry.Format == format && block.SequenceEqual(entry.Bytes.AsSpan(0, block.Length)))
                return cached;
        }

        // Replaces the entries in turn
        var index = s_nextDecodedBlock;
        s_nextDecodedBlock = (index + 1) % DecodedBlockCount;
        var replaced = cache[index] ??= new DecodedBlock();
        var info = GpuFormats.Get(format);
        var length = info.BlockWidth * info.BlockHeight * 4;
        var texels = replaced.Texels is { } existing && existing.Length == length ? existing : new double[length];
        replaced.Texels = null;
        DecodeBlock(format, block, texels);
        block.CopyTo(replaced.Bytes);
        replaced.Format = format;
        replaced.Texels = texels;
        return texels;
    }

    /// <summary>The number of decoded blocks that a thread keeps: the 4 blocks of a bilinear footprint, and of a gather, on 2 mip levels.</summary>
    private const int DecodedBlockCount = 8;

    [ThreadStatic]
    private static DecodedBlock?[]? s_decodedBlocks;

    [ThreadStatic]
    private static int s_nextDecodedBlock;

    /// <summary>A block that a thread decoded.</summary>
    private sealed class DecodedBlock
    {
        public byte[] Bytes { get; } = new byte[16];

        public GpuTextureFormat Format { get; set; }

        public double[]? Texels { get; set; }
    }

    /// <summary>Writes a texel of an uncompressed color format (a storage texture).</summary>
    public static void Write(SoftwareGpuTexture texture, GpuTextureFormat format, uint mipLevel, uint slice, uint x, uint y, ReadOnlySpan<double> value)
    {
        var data = texture.GetData(SoftwareTexturePlane.Color, mipLevel);
        var position = texture.GetOffset(SoftwareTexturePlane.Color, mipLevel, slice, x, y);
        GpuTexelCodec.Encode(format, value, data.Slice(position, texture.Info.BlockBytes));
    }

    /// <summary>Decodes a block of a compressed format to its texels (row by row, 4 components each): 16 texels, or the footprint of an ASTC format.</summary>
    public static void DecodeBlock(GpuTextureFormat format, ReadOnlySpan<byte> block, Span<double> texels)
    {
        if (format is >= GpuTextureFormat.Astc4x4Unorm and <= GpuTextureFormat.Astc12x12UnormSrgb)
        {
            DecodeAstc(format, block, texels);
            return;
        }

        Span<byte> bytes = stackalloc byte[64];
        var srgb = false;
        switch (format)
        {
            case GpuTextureFormat.Bc1RgbaUnorm or GpuTextureFormat.Bc1RgbaUnormSrgb:
                BlockDecoder.DecodeBc1(block, bytes);
                srgb = format == GpuTextureFormat.Bc1RgbaUnormSrgb;
                break;
            case GpuTextureFormat.Bc2RgbaUnorm or GpuTextureFormat.Bc2RgbaUnormSrgb:
                BlockDecoder.DecodeBc2(block, bytes);
                srgb = format == GpuTextureFormat.Bc2RgbaUnormSrgb;
                break;
            case GpuTextureFormat.Bc3RgbaUnorm or GpuTextureFormat.Bc3RgbaUnormSrgb:
                BlockDecoder.DecodeBc3(block, bytes);
                srgb = format == GpuTextureFormat.Bc3RgbaUnormSrgb;
                break;
            case GpuTextureFormat.Bc7RgbaUnorm or GpuTextureFormat.Bc7RgbaUnormSrgb:
                BlockDecoder.DecodeBc7(block, bytes);
                srgb = format == GpuTextureFormat.Bc7RgbaUnormSrgb;
                break;
            case GpuTextureFormat.Bc4RUnorm or GpuTextureFormat.Bc5RgUnorm:
            {
                var channels = format == GpuTextureFormat.Bc4RUnorm ? 1 : 2;
                bytes.Clear();
                for (var channel = 0; channel < channels; channel++)
                {
                    BlockDecoder.DecodeUnsignedChannel(block.Slice(channel * 8, 8), bytes[channel..], 4);
                }

                for (var i = 0; i < 16; i++)
                {
                    bytes[(i * 4) + 3] = 255;
                }

                break;
            }

            case GpuTextureFormat.Bc4RSnorm or GpuTextureFormat.Bc5RgSnorm:
            {
                var channels = format == GpuTextureFormat.Bc4RSnorm ? 1 : 2;
                Span<float> samples = stackalloc float[64];
                samples.Clear();
                for (var channel = 0; channel < channels; channel++)
                {
                    BlockDecoder.DecodeSignedChannel(block.Slice(channel * 8, 8), samples[channel..], 4);
                }

                for (var i = 0; i < 16; i++)
                {
                    samples[(i * 4) + 3] = 1;
                }

                for (var i = 0; i < 64; i++)
                {
                    texels[i] = samples[i];
                }

                return;
            }

            case GpuTextureFormat.Bc6hRgbUfloat or GpuTextureFormat.Bc6hRgbFloat:
            {
                Span<ushort> halves = stackalloc ushort[64];
                BlockDecoder.DecodeBc6H(block, halves, format == GpuTextureFormat.Bc6hRgbFloat);
                for (var i = 0; i < 64; i++)
                {
                    texels[i] = (double)BitConverter.UInt16BitsToHalf(halves[i]);
                }

                return;
            }

            case GpuTextureFormat.Etc2Rgb8unorm or GpuTextureFormat.Etc2Rgb8unormSrgb or GpuTextureFormat.Etc2Rgb8a1unorm or GpuTextureFormat.Etc2Rgb8a1unormSrgb:
                Etc2BlockDecoder.DecodeColor(BinaryPrimitives.ReadUInt64BigEndian(block), punchthrough: format is GpuTextureFormat.Etc2Rgb8a1unorm or GpuTextureFormat.Etc2Rgb8a1unormSrgb, bytes, 16);
                srgb = format is GpuTextureFormat.Etc2Rgb8unormSrgb or GpuTextureFormat.Etc2Rgb8a1unormSrgb;
                break;
            case GpuTextureFormat.Etc2Rgba8unorm or GpuTextureFormat.Etc2Rgba8unormSrgb:
                Etc2BlockDecoder.DecodeColor(BinaryPrimitives.ReadUInt64BigEndian(block[8..]), punchthrough: false, bytes, 16);
                Etc2BlockDecoder.DecodeAlpha(BinaryPrimitives.ReadUInt64BigEndian(block), bytes[3..], 16);
                srgb = format == GpuTextureFormat.Etc2Rgba8unormSrgb;
                break;
            case GpuTextureFormat.EacR11unorm or GpuTextureFormat.EacR11snorm or GpuTextureFormat.EacRg11unorm or GpuTextureFormat.EacRg11snorm:
            {
                var signed = format is GpuTextureFormat.EacR11snorm or GpuTextureFormat.EacRg11snorm;
                var channels = format is GpuTextureFormat.EacR11unorm or GpuTextureFormat.EacR11snorm ? 1 : 2;
                Span<short> values = stackalloc short[16];
                for (var i = 0; i < 16; i++)
                {
                    texels[(i * 4) + 1] = 0;
                    texels[(i * 4) + 2] = 0;
                    texels[(i * 4) + 3] = 1;
                }

                for (var channel = 0; channel < channels; channel++)
                {
                    Etc2BlockDecoder.DecodeEleven(BinaryPrimitives.ReadUInt64BigEndian(block[(channel * 8)..]), signed, values);
                    for (var i = 0; i < 16; i++)
                    {
                        // The values are in the order a..p: column by column
                        var (x, y) = (i >> 2, i & 3);
                        texels[(((y * 4) + x) * 4) + channel] = signed ? values[i] / 1023.0 : values[i] / 2047.0;
                    }
                }

                return;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "The format is not a compressed format.");
        }

        for (var i = 0; i < 64; i++)
        {
            texels[i] = srgb && i % 4 != 3 ? GpuTexelCodec.SrgbToLinear(bytes[i]) : bytes[i] / 255.0;
        }
    }

    /// <summary>
    /// Decodes an ASTC block with the LDR profile: the halves of decode_float16 for a UNORM format, 8 bits for an sRGB format.
    /// An illegal block, or HDR data, decodes to the error color, opaque magenta (section 23.23 of the Khronos Data Format Specification).
    /// </summary>
    private static void DecodeAstc(GpuTextureFormat format, ReadOnlySpan<byte> block, Span<double> texels)
    {
        var info = GpuFormats.Get(format);
        var count = info.BlockWidth * info.BlockHeight * 4;
        try
        {
            if (info.IsSrgb)
            {
                Span<byte> bytes = stackalloc byte[count];
                AstcBlockDecoder.Decode(block, info.BlockWidth, info.BlockHeight, AstcProfile.Srgb, bytes, info.BlockWidth * 4);
                for (var i = 0; i < count; i++)
                {
                    texels[i] = i % 4 != 3 ? GpuTexelCodec.SrgbToLinear(bytes[i]) : bytes[i] / 255.0;
                }
            }
            else
            {
                Span<byte> halves = stackalloc byte[count * 2];
                AstcBlockDecoder.Decode(block, info.BlockWidth, info.BlockHeight, AstcProfile.Linear, halves, info.BlockWidth * 8);
                for (var i = 0; i < count; i++)
                {
                    texels[i] = (double)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(halves[(i * 2)..]));
                }
            }
        }
        catch (InvalidDataException)
        {
            for (var i = 0; i < count; i++)
            {
                texels[i] = i % 4 == 1 ? 0 : 1;
            }
        }
    }
}
