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
            Span<double> texels = stackalloc double[64];
            DecodeBlock(format, block, texels);
            var index = (int)(((y % 4) * 4) + (x % 4)) * 4;
            texels.Slice(index, 4).CopyTo(value);
            return;
        }

        var position = texture.GetOffset(plane, mipLevel, slice, x, y) + ((int)sample * info.BlockBytes);
        GpuTexelCodec.Decode(format, data.Slice(position, info.BlockBytes), value);
    }

    /// <summary>Writes a texel of an uncompressed color format (a storage texture).</summary>
    public static void Write(SoftwareGpuTexture texture, GpuTextureFormat format, uint mipLevel, uint slice, uint x, uint y, ReadOnlySpan<double> value)
    {
        var data = texture.GetData(SoftwareTexturePlane.Color, mipLevel);
        var position = texture.GetOffset(SoftwareTexturePlane.Color, mipLevel, slice, x, y);
        GpuTexelCodec.Encode(format, value, data.Slice(position, texture.Info.BlockBytes));
    }

    /// <summary>Decodes a block of a compressed format to its 16 texels (row by row, 4 components each).</summary>
    public static void DecodeBlock(GpuTextureFormat format, ReadOnlySpan<byte> block, Span<double> texels)
    {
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
            var component = bytes[i] / 255.0;
            texels[i] = srgb && i % 4 != 3 ? GpuTexelCodec.SrgbToLinear(component) : component;
        }
    }
}
