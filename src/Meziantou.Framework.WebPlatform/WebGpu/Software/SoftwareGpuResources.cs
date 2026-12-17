#pragma warning disable MA0048 // File name must match type name: the resources of the software backend
namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>The memory of a buffer, allocated when it is first written (it reads as zeros before).</summary>
internal sealed class SoftwareGpuBuffer(SoftwareGpuDevice device, ulong size) : GpuBackendBuffer
{
    private byte[]? _data;
    private bool _released;

    public ulong Size { get; } = size;

    /// <summary>The bytes of the buffer, allocated if needed.</summary>
    public Span<byte> Data => Bytes;

    public byte[] Bytes
    {
        get
        {
            if (_data is { } data)
                return data;

            // The workgroups of a dispatch run in parallel: the first allocation wins, so that no write is lost
            var allocated = new byte[Size];
            return Interlocked.CompareExchange(ref _data, allocated, comparand: null) ?? allocated;
        }
    }

    public override void Read(ulong offset, Span<byte> destination)
    {
        if (_data is null)
        {
            destination.Clear();
            return;
        }

        _data.AsSpan((int)offset, destination.Length).CopyTo(destination);
    }

    public override void Write(ulong offset, ReadOnlySpan<byte> source)
    {
        if (source.IsEmpty)
            return;

        source.CopyTo(Data[(int)offset..]);
    }

    public override void Release()
    {
        if (_released)
            return;

        _released = true;
        _data = null;
        device.ReleaseMemory((long)Size);
    }
}

/// <summary>The planes of a texture in which the texels are stored.</summary>
internal enum SoftwareTexturePlane
{
    /// <summary>The blocks of a color format (also compressed), in their WebGPU layout.</summary>
    Color,

    /// <summary>The depth values: 2 bytes for <c>depth16unorm</c>, else a 32-bit float.</summary>
    Depth,

    /// <summary>The stencil values: 1 byte.</summary>
    Stencil,
}

/// <summary>
/// The memory of a texture: per mip level and per plane, the slices (array layers or depth slices), the rows of blocks and the
/// blocks, with the samples of a texel side by side. A plane is allocated when it is first used (it reads as zeros before).
/// </summary>
internal sealed class SoftwareGpuTexture : GpuBackendTexture
{
    private readonly SoftwareGpuDevice _device;
    private readonly byte[]?[] _color;
    private readonly byte[]?[] _depth;
    private readonly byte[]?[] _stencil;
    private bool _released;

    public SoftwareGpuTexture(SoftwareGpuDevice device, GpuTextureFormat format, GpuTextureDimension dimension, uint width, uint height, uint depthOrArrayLayers, uint mipLevelCount, uint sampleCount)
    {
        _device = device;
        Format = format;
        Info = GpuFormats.Get(format);
        Dimension = dimension;
        Width = width;
        Height = height;
        DepthOrArrayLayers = depthOrArrayLayers;
        MipLevelCount = mipLevelCount;
        SampleCount = sampleCount;
        _color = new byte[]?[mipLevelCount];
        _depth = new byte[]?[mipLevelCount];
        _stencil = new byte[]?[mipLevelCount];
        ByteSize = ComputeByteSize();
    }

    public GpuTextureFormat Format { get; }

    public GpuFormatInfo Info { get; }

    public GpuTextureDimension Dimension { get; }

    public uint Width { get; }

    public uint Height { get; }

    public uint DepthOrArrayLayers { get; }

    public uint MipLevelCount { get; }

    public uint SampleCount { get; }

    public long ByteSize { get; }

    /// <summary>The number of blocks of a row of a mip level.</summary>
    public uint GetBlocksPerRow(uint mipLevel) => (Math.Max(1, Width >> (int)mipLevel) + (uint)Info.BlockWidth - 1) / (uint)Info.BlockWidth;

    /// <summary>The number of rows of blocks of a mip level.</summary>
    public uint GetBlockRows(uint mipLevel) => Dimension == GpuTextureDimension.OneD ? 1 : (Math.Max(1, Height >> (int)mipLevel) + (uint)Info.BlockHeight - 1) / (uint)Info.BlockHeight;

    /// <summary>The number of slices of a mip level: the array layers, or the depth of a 3D texture.</summary>
    public uint GetSliceCount(uint mipLevel) => Dimension switch
    {
        GpuTextureDimension.ThreeD => Math.Max(1, DepthOrArrayLayers >> (int)mipLevel),
        GpuTextureDimension.TwoD => DepthOrArrayLayers,
        _ => 1,
    };

    /// <summary>The size of an element of a plane: a block, a depth value or a stencil value.</summary>
    public int GetElementBytes(SoftwareTexturePlane plane) => plane switch
    {
        SoftwareTexturePlane.Color => Info.BlockBytes,
        SoftwareTexturePlane.Depth => Format == GpuTextureFormat.Depth16unorm ? 2 : 4,
        _ => 1,
    };

    /// <summary>The planes of the format.</summary>
    public IEnumerable<SoftwareTexturePlane> GetPlanes()
    {
        if (!Info.IsDepthOrStencil)
        {
            yield return SoftwareTexturePlane.Color;
            yield break;
        }

        if (Info.HasDepth)
            yield return SoftwareTexturePlane.Depth;

        if (Info.HasStencil)
            yield return SoftwareTexturePlane.Stencil;
    }

    /// <summary>The plane of an aspect (for a copy, the aspect selects one plane).</summary>
    public SoftwareTexturePlane GetPlane(GpuTextureAspect aspect)
    {
        if (!Info.IsDepthOrStencil)
            return SoftwareTexturePlane.Color;

        return aspect switch
        {
            GpuTextureAspect.DepthOnly => SoftwareTexturePlane.Depth,
            GpuTextureAspect.StencilOnly => SoftwareTexturePlane.Stencil,
            _ => Info.HasDepth ? SoftwareTexturePlane.Depth : SoftwareTexturePlane.Stencil,
        };
    }

    /// <summary>The bytes of a plane of a mip level, allocated if needed.</summary>
    public Span<byte> GetData(SoftwareTexturePlane plane, uint mipLevel)
    {
        var planes = plane switch
        {
            SoftwareTexturePlane.Color => _color,
            SoftwareTexturePlane.Depth => _depth,
            _ => _stencil,
        };

        if (planes[mipLevel] is { } data)
            return data;

        // The workgroups of a dispatch run in parallel: the first allocation wins, so that no write is lost
        var allocated = new byte[GetPlaneByteSize(plane, mipLevel)];
        return Interlocked.CompareExchange(ref planes[mipLevel], allocated, comparand: null) ?? allocated;
    }

    /// <summary>The offset of an element (a block, with all its samples) in the data of a mip level.</summary>
    public int GetOffset(SoftwareTexturePlane plane, uint mipLevel, uint slice, uint blockX, uint blockY) =>
        (int)((((((ulong)slice * GetBlockRows(mipLevel)) + blockY) * GetBlocksPerRow(mipLevel)) + blockX) * SampleCount * (ulong)GetElementBytes(plane));

    /// <summary>The size of the bytes of a subresource (one slice of a mip level) of a plane of a created texture, whose planes fit in arrays.</summary>
    public int GetSliceByteSize(SoftwareTexturePlane plane, uint mipLevel) => (int)GetSliceByteSize64(plane, mipLevel);

    /// <summary>The size of the bytes of a mip level of a plane (all its slices), computed in 64 bits so that a texture too large for an array is rejected rather than truncated.</summary>
    public ulong GetPlaneByteSize(SoftwareTexturePlane plane, uint mipLevel) => GetSliceByteSize64(plane, mipLevel) * GetSliceCount(mipLevel);

    // The limits of the device bound the dimensions, so the products fit in 64 bits
    private ulong GetSliceByteSize64(SoftwareTexturePlane plane, uint mipLevel) => (ulong)GetBlockRows(mipLevel) * GetBlocksPerRow(mipLevel) * SampleCount * (ulong)GetElementBytes(plane);

    private long ComputeByteSize()
    {
        ulong size = 0;
        for (var mip = 0u; mip < MipLevelCount; mip++)
        {
            foreach (var plane in GetPlanes())
            {
                size += GetPlaneByteSize(plane, mip);
            }
        }

        return size > long.MaxValue ? long.MaxValue : (long)size;
    }

    public override void Release()
    {
        if (_released)
            return;

        _released = true;
        Array.Clear(_color);
        Array.Clear(_depth);
        Array.Clear(_stencil);
        _device.ReleaseMemory(ByteSize);
    }
}

/// <summary>The results of the queries of a query set (the number of samples, or nanoseconds).</summary>
internal sealed class SoftwareGpuQuerySet(SoftwareGpuDevice device, uint count) : GpuBackendQuerySet
{
    private bool _released;

    public ulong[] Values { get; } = new ulong[count];

    public override void Release()
    {
        if (_released)
            return;

        _released = true;
        device.ReleaseMemory(Values.Length * sizeof(ulong));
    }
}
