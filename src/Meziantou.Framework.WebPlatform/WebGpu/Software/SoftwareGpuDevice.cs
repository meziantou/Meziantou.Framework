using System.Buffers.Binary;
using System.Diagnostics;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>A device of the software backend: the resources are arrays, and the commands run on the CPU.</summary>
internal sealed partial class SoftwareGpuDevice(SoftwareWebGpuBackend backend) : GpuBackendDevice
{
    private const long TimestampResolution = 100_000;

    private readonly Lock _lock = new();
    private readonly long _timestampOrigin = Stopwatch.GetTimestamp();
    private long _allocated;
    private bool _destroyed;

    public SoftwareWebGpuBackend Options { get; } = backend;

    public override GpuBackendBuffer? CreateBuffer(ulong size)
    {
        if (size > int.MaxValue || !ReserveMemory((long)size))
            return null;

        return new SoftwareGpuBuffer(this, size);
    }

    public override GpuBackendTexture? CreateTexture(GpuTextureFormat format, GpuTextureDimension dimension, uint width, uint height, uint depthOrArrayLayers, uint mipLevelCount, uint sampleCount)
    {
        var texture = new SoftwareGpuTexture(this, format, dimension, width, height, depthOrArrayLayers, mipLevelCount, sampleCount);
        for (var mip = 0u; mip < mipLevelCount; mip++)
        {
            foreach (var plane in texture.GetPlanes())
            {
                if (texture.GetPlaneByteSize(plane, mip) > (ulong)Array.MaxLength)
                    return null;
            }
        }

        return ReserveMemory(texture.ByteSize) ? texture : null;
    }

    public override GpuBackendQuerySet? CreateQuerySet(GpuQueryType type, uint count) => ReserveMemory(count * sizeof(ulong)) ? new SoftwareGpuQuerySet(this, count) : null;

    public override void Destroy()
    {
        lock (_lock)
        {
            _destroyed = true;
        }
    }

    private bool ReserveMemory(long size)
    {
        lock (_lock)
        {
            if (_destroyed || !Options.ReserveMemory(size))
                return false;

            _allocated += size;
            return true;
        }
    }

    public void ReleaseMemory(long size)
    {
        lock (_lock)
        {
            _allocated -= size;
        }

        Options.ReleaseMemory(size);
    }

    // The device is collected once the page references neither the device nor its resources: their bytes return to the
    // budget of the backend
#pragma warning disable MA0055 // The finalizer returns the bytes of a collected device to the budget of the backend
    ~SoftwareGpuDevice() => Options.ReleaseMemory(Interlocked.Exchange(ref _allocated, 0));
#pragma warning restore MA0055

    private static SoftwareGpuBuffer GetStorage(GpuBuffer buffer) => (SoftwareGpuBuffer)buffer.Storage!;

    private static SoftwareGpuTexture GetStorage(GpuTexture texture) => (SoftwareGpuTexture)texture.Storage!;

    private static SoftwareGpuQuerySet GetStorage(GpuQuerySet querySet) => (SoftwareGpuQuerySet)querySet.Storage!;

    public override void Execute(IReadOnlyList<GpuCommand> commands, Action checkInterrupt)
    {
        // All the commands of the command buffer share one budget
        var budget = new ShaderBudget(Options.ShaderStepBudget, checkInterrupt);
        foreach (var command in commands)
        {
            budget.Charge(1);
            switch (command)
            {
                case GpuCopyBufferToBufferCommand copy:
                {
                    budget.ChargeBytes((long)copy.Size);
                    var source = GetStorage(copy.Source).Data.Slice((int)copy.SourceOffset, (int)copy.Size);
                    source.CopyTo(GetStorage(copy.Destination).Data[(int)copy.DestinationOffset..]);
                    break;
                }

                case GpuClearBufferCommand clear:
                    if (clear.Size > 0)
                    {
                        budget.ChargeBytes((long)clear.Size);
                        GetStorage(clear.Buffer).Data.Slice((int)clear.Offset, (int)clear.Size).Clear();
                    }

                    break;

                case GpuCopyBufferToTextureCommand copy:
                    ChargeCopy(copy.Destination, copy.Size, budget);
                    WriteTexture(copy.Destination, GetStorage(copy.Buffer).Data, copy.Layout, copy.Size);
                    break;

                case GpuCopyTextureToBufferCommand copy:
                    ChargeCopy(copy.Source, copy.Size, budget);
                    ReadTexture(copy.Source, GetStorage(copy.Buffer).Data, copy.Layout, copy.Size);
                    break;

                case GpuCopyTextureToTextureCommand copy:
                    ChargeCopy(copy.Source, copy.Size, budget);
                    CopyTextureToTexture(copy.Source, copy.Destination, copy.Size);
                    break;

                case GpuResolveQuerySetCommand resolve:
                {
                    budget.ChargeBytes(resolve.QueryCount * 8L);
                    var values = GetStorage(resolve.QuerySet).Values;
                    var destination = GetStorage(resolve.Destination).Data;
                    for (var i = 0u; i < resolve.QueryCount; i++)
                    {
                        BinaryPrimitives.WriteUInt64LittleEndian(destination[(int)(resolve.DestinationOffset + (i * 8))..], values[resolve.FirstQuery + i]);
                    }

                    break;
                }

                case GpuWriteTimestampCommand timestamp:
                    WriteTimestamp(timestamp.QuerySet, timestamp.QueryIndex);
                    break;

                case GpuComputePassCommand pass:
                    ExecuteComputePass(pass, budget);
                    break;

                case GpuRenderPassCommand pass:
                    ExecuteRenderPass(pass, budget);
                    break;

                default:
                    throw new UnreachableException($"Unknown command {command.GetType().Name}.");
            }
        }
    }

    /// <summary>Counts a copy of the texels of a texture: its bytes and its rows.</summary>
    private static void ChargeCopy(GpuTextureCopyRegion region, GpuExtent size, ShaderBudget budget)
    {
        var info = region.Texture.FormatInfo;
        var rows = (long)(size.Height / (uint)info.BlockHeight) * size.DepthOrArrayLayers;
        var bytes = (long)(size.Width / (uint)info.BlockWidth) * Math.Max(4, info.BlockBytes) * region.Texture.SampleCount * rows;
        budget.ChargeBytes(bytes);
        budget.Charge(rows);
    }

    /// <summary>
    /// Writes the nanoseconds elapsed since the creation of the device, quantized to 100 microseconds as the high resolution
    /// times of the pages that are not cross-origin isolated (https://gpuweb.github.io/gpuweb/#timestamp): the timestamps are
    /// not a more precise timer, and they do not reveal the uptime of the machine.
    /// </summary>
    private void WriteTimestamp(GpuQuerySet? querySet, uint? index)
    {
        if (querySet is not null && index is { } queryIndex)
        {
            var nanoseconds = Stopwatch.GetElapsedTime(_timestampOrigin).Ticks * 100;
            GetStorage(querySet).Values[queryIndex] = (ulong)(nanoseconds - (nanoseconds % TimestampResolution));
        }
    }

    private void ExecuteComputePass(GpuComputePassCommand pass, ShaderBudget budget)
    {
        WriteTimestamp(pass.TimestampQuerySet, pass.BeginningOfPassWriteIndex);
        foreach (var dispatch in pass.Dispatches)
        {
            ExecuteDispatch(dispatch, budget);
        }

        WriteTimestamp(pass.TimestampQuerySet, pass.EndOfPassWriteIndex);
    }

    private void ExecuteRenderPass(GpuRenderPassCommand pass, ShaderBudget budget)
    {
        WriteTimestamp(pass.TimestampQuerySet, pass.BeginningOfPassWriteIndex);
        LoadAttachments(pass, budget);
        ExecuteRenderCommands(pass, budget);
        StoreAttachments(pass, budget);
        WriteTimestamp(pass.TimestampQuerySet, pass.EndOfPassWriteIndex);
    }

    private static uint GetAttachmentSlice(GpuTextureView view, uint depthSlice) => view.Texture.Dimension == GpuTextureDimension.ThreeD ? depthSlice : view.BaseArrayLayer;

    private static void LoadAttachments(GpuRenderPassCommand pass, ShaderBudget budget)
    {
        Span<byte> texel = stackalloc byte[16];
        foreach (var attachment in pass.ColorAttachments)
        {
            if (attachment is null || attachment.LoadOp != GpuLoadOp.Clear)
                continue;

            var view = attachment.View;
            var blockBytes = GpuFormats.Get(view.Format).BlockBytes;
            GpuTexelCodec.Encode(view.Format, attachment.ClearValue, texel[..blockBytes]);
            Fill(GetStorage(view.Texture), SoftwareTexturePlane.Color, view.BaseMipLevel, GetAttachmentSlice(view, attachment.DepthSlice), texel[..blockBytes], budget);
        }

        if (pass.DepthStencilAttachment is { } depthStencil)
        {
            var view = depthStencil.View;
            var texture = GetStorage(view.Texture);
            if (depthStencil.DepthLoadOp == GpuLoadOp.Clear)
            {
                var size = texture.GetElementBytes(SoftwareTexturePlane.Depth);
                EncodeDepth(texture.Format, depthStencil.DepthClearValue, texel[..size]);
                Fill(texture, SoftwareTexturePlane.Depth, view.BaseMipLevel, view.BaseArrayLayer, texel[..size], budget);
            }

            if (depthStencil.StencilLoadOp == GpuLoadOp.Clear)
            {
                texel[0] = (byte)depthStencil.StencilClearValue;
                Fill(texture, SoftwareTexturePlane.Stencil, view.BaseMipLevel, view.BaseArrayLayer, texel[..1], budget);
            }
        }
    }

    private static void StoreAttachments(GpuRenderPassCommand pass, ShaderBudget budget)
    {
        foreach (var attachment in pass.ColorAttachments)
        {
            if (attachment is null)
                continue;

            var view = attachment.View;
            var slice = GetAttachmentSlice(view, attachment.DepthSlice);
            if (attachment.ResolveTarget is { } resolveTarget)
            {
                Resolve(view, slice, resolveTarget, budget);
            }

            if (attachment.StoreOp == GpuStoreOp.Discard)
            {
                Fill(GetStorage(view.Texture), SoftwareTexturePlane.Color, view.BaseMipLevel, slice, [], budget);
            }
        }

        if (pass.DepthStencilAttachment is { } depthStencil)
        {
            var view = depthStencil.View;
            var texture = GetStorage(view.Texture);
            if (depthStencil.DepthStoreOp == GpuStoreOp.Discard)
            {
                Fill(texture, SoftwareTexturePlane.Depth, view.BaseMipLevel, view.BaseArrayLayer, [], budget);
            }

            if (depthStencil.StencilStoreOp == GpuStoreOp.Discard)
            {
                Fill(texture, SoftwareTexturePlane.Stencil, view.BaseMipLevel, view.BaseArrayLayer, [], budget);
            }
        }
    }

    // Averages the samples of a multisampled attachment in the resolve target (https://gpuweb.github.io/gpuweb/#dom-gpurenderpasscolorattachment-resolvetarget)
    private static void Resolve(GpuTextureView view, uint slice, GpuTextureView resolveTarget, ShaderBudget budget)
    {
        var source = GetStorage(view.Texture);
        var destination = GetStorage(resolveTarget.Texture);
        var blockBytes = source.Info.BlockBytes;
        var samples = (int)source.SampleCount;
        var mip = view.BaseMipLevel;
        var sourceData = source.GetData(SoftwareTexturePlane.Color, mip);
        var destinationData = destination.GetData(SoftwareTexturePlane.Color, resolveTarget.BaseMipLevel);
        Span<double> sum = stackalloc double[4];
        Span<double> value = stackalloc double[4];
        for (var y = 0u; y < source.GetBlockRows(mip); y++)
        {
            // Each sample is decoded
            budget.Charge((long)source.GetBlocksPerRow(mip) * samples);
            for (var x = 0u; x < source.GetBlocksPerRow(mip); x++)
            {
                sum.Clear();
                var offset = source.GetOffset(SoftwareTexturePlane.Color, mip, slice, x, y);
                for (var s = 0; s < samples; s++)
                {
                    GpuTexelCodec.Decode(view.Format, sourceData.Slice(offset + (s * blockBytes), blockBytes), value);
                    for (var c = 0; c < 4; c++)
                    {
                        sum[c] += value[c];
                    }
                }

                for (var c = 0; c < 4; c++)
                {
                    sum[c] /= samples;
                }

                var destinationOffset = destination.GetOffset(SoftwareTexturePlane.Color, resolveTarget.BaseMipLevel, resolveTarget.BaseArrayLayer, x, y);
                GpuTexelCodec.Encode(resolveTarget.Format, sum, destinationData.Slice(destinationOffset, blockBytes));
            }
        }
    }

    private const int MaxFillCopyBytes = 64 * 1024;

    /// <summary>Fills a slice of a mip level with an element (all the samples), or with zeros when the element is empty.</summary>
    private static void Fill(SoftwareGpuTexture texture, SoftwareTexturePlane plane, uint mipLevel, uint slice, ReadOnlySpan<byte> element, ShaderBudget budget)
    {
        var size = texture.GetSliceByteSize(plane, mipLevel);
        var data = texture.GetData(plane, mipLevel).Slice(texture.GetOffset(plane, mipLevel, slice, 0, 0), size);
        budget.ChargeBytes(size);
        if (element.IsEmpty || !element.ContainsAnyExcept((byte)0))
        {
            data.Clear();
            return;
        }

        // The filled part is copied after itself: the size of the copies doubles, up to the size of a cache
        element.CopyTo(data);
        var filled = Math.Min(element.Length, size);
        while (filled < size)
        {
            var count = Math.Min(Math.Min(filled, MaxFillCopyBytes), size - filled);
            data[..count].CopyTo(data[filled..]);
            filled += count;
        }
    }

    /// <summary>Writes a depth value in the representation of the depth plane of a format.</summary>
    public static void EncodeDepth(GpuTextureFormat format, float depth, Span<byte> destination)
    {
        if (format == GpuTextureFormat.Depth16unorm)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(destination, (ushort)Math.Floor((Math.Clamp(depth, 0, 1) * 65535) + 0.5));
        }
        else if (format is GpuTextureFormat.Depth24plus or GpuTextureFormat.Depth24plusStencil8)
        {
            // The 24-bit formats keep the precision of a 24-bit unorm
            BinaryPrimitives.WriteSingleLittleEndian(destination, (float)(Math.Floor((Math.Clamp(depth, 0, 1) * 16777215) + 0.5) / 16777215));
        }
        else
        {
            BinaryPrimitives.WriteSingleLittleEndian(destination, depth);
        }
    }

    public override void WriteTexture(GpuTextureCopyRegion destination, ReadOnlySpan<byte> data, GpuTexelLayout layout, GpuExtent size)
    {
        var (texture, plane, rows, rowBytes) = GetRows(destination, size, layout);
        var textureData = texture.GetData(plane, destination.MipLevel);
        foreach (var (textureOffset, linearOffset) in rows)
        {
            data.Slice(linearOffset, rowBytes).CopyTo(textureData[textureOffset..]);
        }
    }

    public override void ReadTexture(GpuTextureCopyRegion source, Span<byte> data, GpuTexelLayout layout, GpuExtent size)
    {
        var (texture, plane, rows, rowBytes) = GetRows(source, size, layout);
        var textureData = texture.GetData(plane, source.MipLevel);
        foreach (var (textureOffset, linearOffset) in rows)
        {
            textureData.Slice(textureOffset, rowBytes).CopyTo(data[linearOffset..]);
        }
    }

    /// <summary>The rows of blocks of a copy between a texture and linear data: their offsets in the texture and in the data.</summary>
    private static (SoftwareGpuTexture Texture, SoftwareTexturePlane Plane, List<(int TextureOffset, int LinearOffset)> Rows, int RowBytes) GetRows(GpuTextureCopyRegion region, GpuExtent size, GpuTexelLayout layout)
    {
        var texture = GetStorage(region.Texture);
        var plane = texture.GetPlane(region.Aspect);
        var blockWidth = (uint)texture.Info.BlockWidth;
        var blockHeight = (uint)texture.Info.BlockHeight;
        var blocksX = size.Width / blockWidth;
        var blocksY = size.Height / blockHeight;
        var rowBytes = (int)(blocksX * (uint)texture.GetElementBytes(plane));
        var rows = new List<(int, int)>();
        if (rowBytes == 0)
            return (texture, plane, rows, 0);

        for (var z = 0u; z < size.DepthOrArrayLayers; z++)
        {
            for (var y = 0u; y < blocksY; y++)
            {
                var textureOffset = texture.GetOffset(plane, region.MipLevel, region.Origin.Z + z, region.Origin.X / blockWidth, (region.Origin.Y / blockHeight) + y);
                var linearOffset = layout.Offset + (z * layout.BytesPerRow * layout.RowsPerImage) + (y * layout.BytesPerRow);
                rows.Add((textureOffset, (int)linearOffset));
            }
        }

        return (texture, plane, rows, rowBytes);
    }

    private static void CopyTextureToTexture(GpuTextureCopyRegion source, GpuTextureCopyRegion destination, GpuExtent size)
    {
        var sourceTexture = GetStorage(source.Texture);
        var destinationTexture = GetStorage(destination.Texture);
        var planes = sourceTexture.Info.IsDepthOrStencil && source.Aspect == GpuTextureAspect.All ? sourceTexture.GetPlanes().ToArray() : [sourceTexture.GetPlane(source.Aspect)];
        var blocksX = size.Width / (uint)sourceTexture.Info.BlockWidth;
        var blocksY = size.Height / (uint)sourceTexture.Info.BlockHeight;
        foreach (var plane in planes)
        {
            var rowBytes = (int)(blocksX * sourceTexture.SampleCount * (uint)sourceTexture.GetElementBytes(plane));
            if (rowBytes == 0)
                continue;

            // The source and the destination can be the same texture (other subresources)
            var sourceData = sourceTexture.GetData(plane, source.MipLevel);
            var destinationData = destinationTexture.GetData(plane, destination.MipLevel);
            for (var z = 0u; z < size.DepthOrArrayLayers; z++)
            {
                for (var y = 0u; y < blocksY; y++)
                {
                    var sourceOffset = sourceTexture.GetOffset(plane, source.MipLevel, source.Origin.Z + z, source.Origin.X / (uint)sourceTexture.Info.BlockWidth, (source.Origin.Y / (uint)sourceTexture.Info.BlockHeight) + y);
                    var destinationOffset = destinationTexture.GetOffset(plane, destination.MipLevel, destination.Origin.Z + z, destination.Origin.X / (uint)destinationTexture.Info.BlockWidth, (destination.Origin.Y / (uint)destinationTexture.Info.BlockHeight) + y);
                    sourceData.Slice(sourceOffset, rowBytes).CopyTo(destinationData[destinationOffset..]);
                }
            }
        }
    }
}
