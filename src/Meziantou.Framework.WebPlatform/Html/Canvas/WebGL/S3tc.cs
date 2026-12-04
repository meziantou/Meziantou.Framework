using System.Buffers.Binary;
using System.Numerics;
using static Meziantou.Framework.WebPlatform.Dom.WebGLConstants;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The decoder of the S3TC (DXT) compressed formats of <c>WEBGL_compressed_texture_s3tc</c>
/// (https://registry.khronos.org/OpenGL/extensions/EXT/EXT_texture_compression_s3tc.txt): blocks of 4x4 texels with two
/// RGB565 colors and 2-bit indices, and the alpha of DXT3 (4 bits per texel) and DXT5 (two alphas and 3-bit indices).
/// </summary>
internal static class S3tc
{
    /// <summary>Decodes the blocks of an image (the size of the data was validated) into its texels.</summary>
    public static void Decode(WebGLImage image, ReadOnlySpan<byte> data)
    {
        var format = image.Format.InternalFormat;
        var blockBytes = image.Format.BlockBytes;
        var blocksX = (image.Width + 3) / 4;
        var blocksY = (image.Height + 3) / 4;
        Span<Vector4> texels = stackalloc Vector4[16];
        var offset = 0;
        for (var z = 0; z < image.Depth; z++)
        {
            for (var by = 0; by < blocksY; by++)
            {
                for (var bx = 0; bx < blocksX; bx++)
                {
                    if (offset + blockBytes > data.Length)
                        return;

                    DecodeBlock(format, data.Slice(offset, blockBytes), texels);
                    offset += blockBytes;
                    for (var i = 0; i < 16; i++)
                    {
                        var x = (bx * 4) + (i % 4);
                        var y = (by * 4) + (i / 4);
                        if (x < image.Width && y < image.Height)
                        {
                            image.SetColor(x, y, z, texels[i]);
                        }
                    }
                }
            }
        }
    }

    /// <summary>Decodes one block into 16 texels (row by row).</summary>
    public static void DecodeBlock(uint format, ReadOnlySpan<byte> block, Span<Vector4> texels)
    {
        var colorBlock = format is COMPRESSED_RGBA_S3TC_DXT3_EXT or COMPRESSED_RGBA_S3TC_DXT5_EXT ? block[8..] : block;
        var c0 = BinaryPrimitives.ReadUInt16LittleEndian(colorBlock);
        var c1 = BinaryPrimitives.ReadUInt16LittleEndian(colorBlock[2..]);
        var indices = BinaryPrimitives.ReadUInt32LittleEndian(colorBlock[4..]);
        Span<Vector4> palette = stackalloc Vector4[4];
        palette[0] = FromRgb565(c0);
        palette[1] = FromRgb565(c1);

        // DXT1 has a 3-color mode (with transparent black) when the first color is not greater than the second one
        var threeColors = format is COMPRESSED_RGB_S3TC_DXT1_EXT or COMPRESSED_RGBA_S3TC_DXT1_EXT && c0 <= c1;
        if (threeColors)
        {
            palette[2] = (palette[0] + palette[1]) / 2;
            palette[3] = format == COMPRESSED_RGBA_S3TC_DXT1_EXT ? Vector4.Zero : new Vector4(0, 0, 0, 1);
        }
        else
        {
            palette[2] = ((2 * palette[0]) + palette[1]) / 3;
            palette[3] = (palette[0] + (2 * palette[1])) / 3;
        }

        for (var i = 0; i < 16; i++)
        {
            texels[i] = palette[(int)((indices >> (i * 2)) & 3)];
        }

        switch (format)
        {
            case COMPRESSED_RGBA_S3TC_DXT3_EXT:
            {
                var alphas = BinaryPrimitives.ReadUInt64LittleEndian(block);
                for (var i = 0; i < 16; i++)
                {
                    texels[i].W = ((alphas >> (i * 4)) & 15) / 15f;
                }

                break;
            }

            case COMPRESSED_RGBA_S3TC_DXT5_EXT:
            {
                var a0 = block[0];
                var a1 = block[1];
                var alphaIndices = BinaryPrimitives.ReadUInt64LittleEndian(block) >> 16;
                Span<float> alphaPalette = stackalloc float[8];
                alphaPalette[0] = a0 / 255f;
                alphaPalette[1] = a1 / 255f;
                if (a0 > a1)
                {
                    for (var i = 1; i < 7; i++)
                    {
                        alphaPalette[i + 1] = (((7 - i) * a0) + (i * a1)) / 7f / 255f;
                    }
                }
                else
                {
                    for (var i = 1; i < 5; i++)
                    {
                        alphaPalette[i + 1] = (((5 - i) * a0) + (i * a1)) / 5f / 255f;
                    }

                    alphaPalette[6] = 0;
                    alphaPalette[7] = 1;
                }

                for (var i = 0; i < 16; i++)
                {
                    texels[i].W = alphaPalette[(int)((alphaIndices >> (i * 3)) & 7)];
                }

                break;
            }
        }
    }

    private static Vector4 FromRgb565(ushort value) => new(((value >> 11) & 31) / 31f, ((value >> 5) & 63) / 63f, (value & 31) / 31f, 1);
}
