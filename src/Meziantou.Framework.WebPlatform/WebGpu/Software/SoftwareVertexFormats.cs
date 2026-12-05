using System.Buffers.Binary;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>The vertex formats (https://gpuweb.github.io/gpuweb/#vertex-formats): their size and their decoding to 4 components.</summary>
internal static class SoftwareVertexFormats
{
    public static int GetByteSize(GpuVertexFormat format) => format switch
    {
        GpuVertexFormat.Uint8 or GpuVertexFormat.Sint8 or GpuVertexFormat.Unorm8 or GpuVertexFormat.Snorm8 => 1,
        GpuVertexFormat.Uint8x2 or GpuVertexFormat.Sint8x2 or GpuVertexFormat.Unorm8x2 or GpuVertexFormat.Snorm8x2 => 2,
        GpuVertexFormat.Uint16 or GpuVertexFormat.Sint16 or GpuVertexFormat.Unorm16 or GpuVertexFormat.Snorm16 or GpuVertexFormat.Float16 => 2,
        GpuVertexFormat.Uint8x4 or GpuVertexFormat.Sint8x4 or GpuVertexFormat.Unorm8x4 or GpuVertexFormat.Snorm8x4 or GpuVertexFormat.Unorm8x4Bgra => 4,
        GpuVertexFormat.Uint16x2 or GpuVertexFormat.Sint16x2 or GpuVertexFormat.Unorm16x2 or GpuVertexFormat.Snorm16x2 or GpuVertexFormat.Float16x2 => 4,
        GpuVertexFormat.Float32 or GpuVertexFormat.Uint32 or GpuVertexFormat.Sint32 or GpuVertexFormat.Unorm1010102 or GpuVertexFormat.Snorm1010102 => 4,
        GpuVertexFormat.Uint16x4 or GpuVertexFormat.Sint16x4 or GpuVertexFormat.Unorm16x4 or GpuVertexFormat.Snorm16x4 or GpuVertexFormat.Float16x4 => 8,
        GpuVertexFormat.Float32x2 or GpuVertexFormat.Uint32x2 or GpuVertexFormat.Sint32x2 => 8,
        GpuVertexFormat.Float32x3 or GpuVertexFormat.Uint32x3 or GpuVertexFormat.Sint32x3 => 12,
        _ => 16,
    };

    /// <summary>
    /// Decodes a vertex attribute to the bits of 4 register components of the kind of the shader input (f32 or f16 bits,
    /// i32 or u32): the missing components are (0, 0, 0, 1).
    /// </summary>
    public static void Decode(GpuVertexFormat format, ReadOnlySpan<byte> data, ShaderComponentKind kind, Span<uint> components)
    {
        Span<double> values = [0, 0, 0, 1];
        var isInteger = false;
        switch (format)
        {
            case GpuVertexFormat.Uint8 or GpuVertexFormat.Uint8x2 or GpuVertexFormat.Uint8x4:
                isInteger = true;
                for (var i = 0; i < data.Length; i++)
                {
                    values[i] = data[i];
                }

                break;
            case GpuVertexFormat.Sint8 or GpuVertexFormat.Sint8x2 or GpuVertexFormat.Sint8x4:
                isInteger = true;
                for (var i = 0; i < data.Length; i++)
                {
                    values[i] = (sbyte)data[i];
                }

                break;
            case GpuVertexFormat.Unorm8 or GpuVertexFormat.Unorm8x2 or GpuVertexFormat.Unorm8x4:
                for (var i = 0; i < data.Length; i++)
                {
                    values[i] = data[i] / 255.0;
                }

                break;
            case GpuVertexFormat.Unorm8x4Bgra:
                values[0] = data[2] / 255.0;
                values[1] = data[1] / 255.0;
                values[2] = data[0] / 255.0;
                values[3] = data[3] / 255.0;
                break;
            case GpuVertexFormat.Snorm8 or GpuVertexFormat.Snorm8x2 or GpuVertexFormat.Snorm8x4:
                for (var i = 0; i < data.Length; i++)
                {
                    values[i] = Math.Max((sbyte)data[i] / 127.0, -1);
                }

                break;
            case GpuVertexFormat.Uint16 or GpuVertexFormat.Uint16x2 or GpuVertexFormat.Uint16x4:
                isInteger = true;
                for (var i = 0; i < data.Length / 2; i++)
                {
                    values[i] = BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]);
                }

                break;
            case GpuVertexFormat.Sint16 or GpuVertexFormat.Sint16x2 or GpuVertexFormat.Sint16x4:
                isInteger = true;
                for (var i = 0; i < data.Length / 2; i++)
                {
                    values[i] = BinaryPrimitives.ReadInt16LittleEndian(data[(i * 2)..]);
                }

                break;
            case GpuVertexFormat.Unorm16 or GpuVertexFormat.Unorm16x2 or GpuVertexFormat.Unorm16x4:
                for (var i = 0; i < data.Length / 2; i++)
                {
                    values[i] = BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]) / 65535.0;
                }

                break;
            case GpuVertexFormat.Snorm16 or GpuVertexFormat.Snorm16x2 or GpuVertexFormat.Snorm16x4:
                for (var i = 0; i < data.Length / 2; i++)
                {
                    values[i] = Math.Max(BinaryPrimitives.ReadInt16LittleEndian(data[(i * 2)..]) / 32767.0, -1);
                }

                break;
            case GpuVertexFormat.Float16 or GpuVertexFormat.Float16x2 or GpuVertexFormat.Float16x4:
                for (var i = 0; i < data.Length / 2; i++)
                {
                    values[i] = (double)BinaryPrimitives.ReadHalfLittleEndian(data[(i * 2)..]);
                }

                break;
            case GpuVertexFormat.Float32 or GpuVertexFormat.Float32x2 or GpuVertexFormat.Float32x3 or GpuVertexFormat.Float32x4:
                for (var i = 0; i < data.Length / 4; i++)
                {
                    components[i] = BinaryPrimitives.ReadUInt32LittleEndian(data[(i * 4)..]);
                }

                for (var i = data.Length / 4; i < 4; i++)
                {
                    components[i] = ShaderOperations.FromSingle((float)values[i]);
                }

                if (kind == ShaderComponentKind.F16)
                {
                    for (var i = 0; i < 4; i++)
                    {
                        components[i] = ShaderOperations.FromDouble(ShaderOperations.ToSingle(components[i]), isHalf: true);
                    }
                }

                return;
            case GpuVertexFormat.Uint32 or GpuVertexFormat.Uint32x2 or GpuVertexFormat.Uint32x3 or GpuVertexFormat.Uint32x4 or GpuVertexFormat.Sint32 or GpuVertexFormat.Sint32x2 or GpuVertexFormat.Sint32x3 or GpuVertexFormat.Sint32x4:
                // The bits are kept (the input has the signedness of the format)
                for (var i = 0; i < data.Length / 4; i++)
                {
                    components[i] = BinaryPrimitives.ReadUInt32LittleEndian(data[(i * 4)..]);
                }

                for (var i = data.Length / 4; i < 4; i++)
                {
                    components[i] = i == 3 ? 1u : 0u;
                }

                return;
            case GpuVertexFormat.Unorm1010102:
            {
                var packed = BinaryPrimitives.ReadUInt32LittleEndian(data);
                values[0] = (packed & 0x3FF) / 1023.0;
                values[1] = ((packed >> 10) & 0x3FF) / 1023.0;
                values[2] = ((packed >> 20) & 0x3FF) / 1023.0;
                values[3] = (packed >> 30) / 3.0;
                break;
            }

            case GpuVertexFormat.Snorm1010102:
            {
                var packed = BinaryPrimitives.ReadInt32LittleEndian(data);
                values[0] = Math.Max(((packed << 22) >> 22) / 511.0, -1);
                values[1] = Math.Max(((packed << 12) >> 22) / 511.0, -1);
                values[2] = Math.Max(((packed << 2) >> 22) / 511.0, -1);
                values[3] = Math.Max((packed >> 30) / 1.0, -1);
                break;
            }
        }

        for (var i = 0; i < 4; i++)
        {
            components[i] = kind switch
            {
                ShaderComponentKind.I32 => unchecked((uint)(int)values[i]),
                ShaderComponentKind.U32 => (uint)values[i],
                ShaderComponentKind.F16 => ShaderOperations.FromDouble(values[i], isHalf: true),
                _ when isInteger => (uint)values[i],
                _ => ShaderOperations.FromSingle((float)values[i]),
            };
        }
    }
}
