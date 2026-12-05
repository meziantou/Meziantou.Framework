using System.Buffers.Binary;

namespace Meziantou.Framework.Imaging.Internals;

// The decoding of the blocks of the KTX 2.0 formats (the rest of the decoder does not depend on KTX 2.0)
internal static partial class Etc2BlockDecoder
{
    /// <summary>Decodes an ETC2 color block (RGB, RGB with punchthrough alpha, or RGBA with its alpha block) to 8-bit RGBA texels.</summary>
    /// <param name="format">The format.</param>
    /// <param name="block">The block: 8 bytes, or 16 for RGBA (the alpha block first).</param>
    /// <param name="destination">The top-left texel of the block in a strip of RGBA texels.</param>
    /// <param name="stride">The length of a row of the strip, in bytes.</param>
    public static void Decode(Ktx2VkFormat format, ReadOnlySpan<byte> block, Span<byte> destination, int stride)
    {
        if (format.BytesPerBlock == 16)
        {
            DecodeColor(BinaryPrimitives.ReadUInt64BigEndian(block[8..]), punchthrough: false, destination, stride);
            DecodeAlpha(BinaryPrimitives.ReadUInt64BigEndian(block), destination[3..], stride);
            return;
        }

        DecodeColor(BinaryPrimitives.ReadUInt64BigEndian(block), punchthrough: (format.ChannelMask & 8) != 0, destination, stride);
    }

    /// <summary>Decodes an ETC1 block (an ETC1S block included) to 8-bit RGBA texels.</summary>
    public static void DecodeEtc1(ulong block, Span<byte> destination, int stride) => DecodeColor(block, punchthrough: false, destination, stride);

    /// <summary>Decodes an EAC R11 or RG11 block to 16-bit (unsigned) or floating-point (signed) RGBA texels: red, green, 0, 1.</summary>
    public static void DecodeEac(Ktx2VkFormat format, ReadOnlySpan<byte> block, Span<byte> destination, int stride)
    {
        var channels = format.BytesPerBlock / 8;
        Span<short> values = stackalloc short[16];
        for (var channel = 0; channel < channels; channel++)
        {
            DecodeEleven(BinaryPrimitives.ReadUInt64BigEndian(block[(channel * 8)..]), format.IsSigned, values);
            for (var i = 0; i < 16; i++)
            {
                // The pixel indices are in the order a..p: column by column
                var (x, y) = (i >> 2, i & 3);
                if (format.IsSigned)
                {
                    var texel = destination.Slice((y * stride) + (x * 16), 16);
                    BinaryPrimitives.WriteSingleLittleEndian(texel[(channel * 4)..], values[i] / 1023f);
                    if (channel == 0)
                    {
                        BinaryPrimitives.WriteSingleLittleEndian(texel[4..], 0);
                        BinaryPrimitives.WriteSingleLittleEndian(texel[8..], 0);
                        BinaryPrimitives.WriteSingleLittleEndian(texel[12..], 1);
                    }
                }
                else
                {
                    var texel = destination.Slice((y * stride) + (x * 8), 8);
                    var value = (ushort)values[i];
                    BitConverter.TryWriteBytes(texel[(channel * 2)..], (ushort)((value << 5) | (value >> 6)));
                    if (channel == 0)
                    {
                        BitConverter.TryWriteBytes(texel[2..], (ushort)0);
                        BitConverter.TryWriteBytes(texel[4..], (ushort)0);
                        BitConverter.TryWriteBytes(texel[6..], ushort.MaxValue);
                    }
                }
            }
        }
    }
}
