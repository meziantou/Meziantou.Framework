namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>The type of the components of a vertex format, as seen by the shaders.</summary>
internal enum GpuVertexComponentKind
{
    Float,
    Uint,
    Sint,
}

/// <summary>The vertex formats (https://gpuweb.github.io/gpuweb/#vertex-formats).</summary>
internal static class GpuVertexFormats
{
    public static (int ByteSize, int Components, GpuVertexComponentKind Kind) Get(GpuVertexFormat format) => format switch
    {
        GpuVertexFormat.Uint8 => (1, 1, GpuVertexComponentKind.Uint),
        GpuVertexFormat.Uint8x2 => (2, 2, GpuVertexComponentKind.Uint),
        GpuVertexFormat.Uint8x4 => (4, 4, GpuVertexComponentKind.Uint),
        GpuVertexFormat.Sint8 => (1, 1, GpuVertexComponentKind.Sint),
        GpuVertexFormat.Sint8x2 => (2, 2, GpuVertexComponentKind.Sint),
        GpuVertexFormat.Sint8x4 => (4, 4, GpuVertexComponentKind.Sint),
        GpuVertexFormat.Unorm8 or GpuVertexFormat.Snorm8 => (1, 1, GpuVertexComponentKind.Float),
        GpuVertexFormat.Unorm8x2 or GpuVertexFormat.Snorm8x2 => (2, 2, GpuVertexComponentKind.Float),
        GpuVertexFormat.Unorm8x4 or GpuVertexFormat.Snorm8x4 or GpuVertexFormat.Unorm8x4Bgra => (4, 4, GpuVertexComponentKind.Float),
        GpuVertexFormat.Uint16 => (2, 1, GpuVertexComponentKind.Uint),
        GpuVertexFormat.Uint16x2 => (4, 2, GpuVertexComponentKind.Uint),
        GpuVertexFormat.Uint16x4 => (8, 4, GpuVertexComponentKind.Uint),
        GpuVertexFormat.Sint16 => (2, 1, GpuVertexComponentKind.Sint),
        GpuVertexFormat.Sint16x2 => (4, 2, GpuVertexComponentKind.Sint),
        GpuVertexFormat.Sint16x4 => (8, 4, GpuVertexComponentKind.Sint),
        GpuVertexFormat.Unorm16 or GpuVertexFormat.Snorm16 or GpuVertexFormat.Float16 => (2, 1, GpuVertexComponentKind.Float),
        GpuVertexFormat.Unorm16x2 or GpuVertexFormat.Snorm16x2 or GpuVertexFormat.Float16x2 => (4, 2, GpuVertexComponentKind.Float),
        GpuVertexFormat.Unorm16x4 or GpuVertexFormat.Snorm16x4 or GpuVertexFormat.Float16x4 => (8, 4, GpuVertexComponentKind.Float),
        GpuVertexFormat.Float32 => (4, 1, GpuVertexComponentKind.Float),
        GpuVertexFormat.Float32x2 => (8, 2, GpuVertexComponentKind.Float),
        GpuVertexFormat.Float32x3 => (12, 3, GpuVertexComponentKind.Float),
        GpuVertexFormat.Float32x4 => (16, 4, GpuVertexComponentKind.Float),
        GpuVertexFormat.Uint32 => (4, 1, GpuVertexComponentKind.Uint),
        GpuVertexFormat.Uint32x2 => (8, 2, GpuVertexComponentKind.Uint),
        GpuVertexFormat.Uint32x3 => (12, 3, GpuVertexComponentKind.Uint),
        GpuVertexFormat.Uint32x4 => (16, 4, GpuVertexComponentKind.Uint),
        GpuVertexFormat.Sint32 => (4, 1, GpuVertexComponentKind.Sint),
        GpuVertexFormat.Sint32x2 => (8, 2, GpuVertexComponentKind.Sint),
        GpuVertexFormat.Sint32x3 => (12, 3, GpuVertexComponentKind.Sint),
        GpuVertexFormat.Sint32x4 => (16, 4, GpuVertexComponentKind.Sint),
        _ => (4, 4, GpuVertexComponentKind.Float),
    };
}
