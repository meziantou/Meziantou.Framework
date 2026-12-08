namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>The validation of the copies between buffers and textures (https://gpuweb.github.io/gpuweb/#copies).</summary>
internal static class GpuCopyValidation
{
    /// <summary>Resolves a <c>GPUTexelCopyTextureInfo</c> (the shape of the origin is checked on the content timeline).</summary>
    public static GpuTextureCopyRegion Resolve(GpuTexelCopyTextureInfo info) => new(info.Texture, info.MipLevel, GpuConversions.ToOrigin(info.Origin), info.Aspect);

    /// <summary>
    /// Validates a texture of a copy (https://gpuweb.github.io/gpuweb/#abstract-opdef-validating-gputexelcopytextureinfo)
    /// and the copy range (https://gpuweb.github.io/gpuweb/#abstract-opdef-validating-texture-copy-range).
    /// </summary>
    public static string? ValidateTextureCopy(GpuDevice device, GpuTextureCopyRegion copy, GpuExtent size)
    {
        var texture = copy.Texture;
        if (!texture.IsValidToUseWith(device))
            return $"{texture.Describe()} is invalid.";

        if (copy.MipLevel >= texture.MipLevelCount)
            return $"The mip level {copy.MipLevel} is out of the range of {texture.Describe()}.";

        var info = texture.FormatInfo;
        if (copy.Origin.X % (uint)info.BlockWidth != 0 || copy.Origin.Y % (uint)info.BlockHeight != 0)
            return "The origin of the copy is not aligned on the blocks of the format.";

        if (!GpuFormats.HasAspect(info, copy.Aspect))
            return $"The format '{texture.Format.ToIdlString()}' has no aspect '{copy.Aspect.ToIdlString()}'.";

        if ((info.IsDepthOrStencil || texture.SampleCount > 1) && (copy.Origin.X != 0 || copy.Origin.Y != 0 || size != WholeSubresource(texture, copy.MipLevel, size)))
            return "The copy of a depth-stencil or multisampled texture must copy whole subresources.";

        var subresource = texture.GetPhysicalSize(copy.MipLevel);
        // An empty copy of a 1D texture (a height or depthOrArrayLayers of 0) is valid
        if (texture.Dimension == GpuTextureDimension.OneD && (size.Height > 1 || size.DepthOrArrayLayers > 1))
            return "The height and the depthOrArrayLayers of a copy of a 1D texture must be 1 (or 0).";

        if ((ulong)copy.Origin.X + size.Width > subresource.Width || (ulong)copy.Origin.Y + size.Height > subresource.Height || (ulong)copy.Origin.Z + size.DepthOrArrayLayers > subresource.DepthOrArrayLayers)
            return $"The copy is out of the bounds of the mip level {copy.MipLevel} of {texture.Describe()}.";

        if (size.Width % (uint)info.BlockWidth != 0 || size.Height % (uint)info.BlockHeight != 0)
            return "The size of the copy is not a multiple of the block size of the format.";

        return null;
    }

    private static GpuExtent WholeSubresource(GpuTexture texture, uint mipLevel, GpuExtent size)
    {
        var physical = texture.GetPhysicalSize(mipLevel);
        return new(physical.Width, physical.Height, size.DepthOrArrayLayers);
    }

    /// <summary>
    /// Validates the layout of the texels in a buffer or in data (https://gpuweb.github.io/gpuweb/#abstract-opdef-validating-linear-texture-data),
    /// and returns the resolved layout.
    /// </summary>
    public static (GpuTexelLayout Layout, string? Error) ValidateLinearData(GpuTexelCopyBufferLayout layout, ulong byteSize, GpuFormatInfo info, int blockBytes, GpuExtent size)
    {
        var widthInBlocks = size.Width / (ulong)info.BlockWidth;
        var heightInBlocks = size.Height / (ulong)info.BlockHeight;
        var bytesInLastRow = widthInBlocks * (ulong)blockBytes;
        if (heightInBlocks > 1 && layout.BytesPerRow is null)
            return (default, "The bytesPerRow must be specified when the copy has several rows of blocks.");

        if (size.DepthOrArrayLayers > 1 && (layout.BytesPerRow is null || layout.RowsPerImage is null))
            return (default, "The bytesPerRow and the rowsPerImage must be specified when the copy has several images.");

        if (layout.BytesPerRow is { } bytesPerRow && bytesPerRow < bytesInLastRow)
            return (default, $"The bytesPerRow ({bytesPerRow}) is smaller than a row of the copy ({bytesInLastRow}).");

        if (layout.RowsPerImage is { } rowsPerImage && rowsPerImage < heightInBlocks)
            return (default, $"The rowsPerImage ({rowsPerImage}) is smaller than the number of rows of the copy ({heightInBlocks}).");

        var resolvedBytesPerRow = layout.BytesPerRow ?? bytesInLastRow;
        var resolvedRowsPerImage = layout.RowsPerImage ?? heightInBlocks;

        // The images before the last one count even when the copy has no row or no column: the unspecified values are multiplied by 0
        UInt128 required = 0;
        if (size.DepthOrArrayLayers > 0)
        {
            required = (UInt128)(layout.BytesPerRow ?? 0) * (layout.RowsPerImage ?? 0) * (size.DepthOrArrayLayers - 1);
            if (heightInBlocks > 0)
            {
                required += ((UInt128)(layout.BytesPerRow ?? 0) * (heightInBlocks - 1)) + bytesInLastRow;
            }
        }

        if (layout.Offset + required > byteSize)
            return (default, $"The copy ({required} bytes at the offset {layout.Offset}) is out of the bounds of the data ({byteSize} bytes).");

        return (new GpuTexelLayout(layout.Offset, resolvedBytesPerRow, resolvedRowsPerImage), null);
    }

    /// <summary>Validates a copy between a buffer and a texture (https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-copybuffertotexture).</summary>
    public static (GpuTexelLayout Layout, string? Error) ValidateBufferTextureCopy(GpuDevice device, GpuTexelCopyBufferInfo buffer, GpuTextureCopyRegion texture, GpuExtent size, bool toTexture)
    {
        var source = buffer.Buffer;
        if (!source.IsValidToUseWith(device))
            return (default, $"{source.Describe()} is invalid.");

        if ((source.Usage & (toTexture ? GpuBufferUsage.CopySrc : GpuBufferUsage.CopyDst)) == 0)
            return (default, $"{source.Describe()} does not have the {(toTexture ? "COPY_SRC" : "COPY_DST")} usage.");

        if (ValidateTextureCopy(device, texture, size) is { } error)
            return (default, error);

        var target = texture.Texture;
        if ((target.Usage & (toTexture ? GpuTextureUsage.CopyDst : GpuTextureUsage.CopySrc)) == 0)
            return (default, $"{target.Describe()} does not have the {(toTexture ? "COPY_DST" : "COPY_SRC")} usage.");

        if (target.SampleCount != 1)
            return (default, "A multisampled texture cannot be copied to or from a buffer.");

        var info = target.FormatInfo;
        var blockBytes = GpuFormats.GetCopyBlockBytes(info, texture.Aspect, toTexture);
        if (blockBytes == 0 || (info.Kind == GpuFormatKind.DepthStencil && texture.Aspect == GpuTextureAspect.All))
            return (default, $"The aspect '{texture.Aspect.ToIdlString()}' of the format '{target.Format.ToIdlString()}' cannot be copied {(toTexture ? "to" : "from")}.");

        if (buffer.BytesPerRow is { } bytesPerRow && bytesPerRow % 256 != 0)
            return (default, "The bytesPerRow of a copy with a buffer must be a multiple of 256.");

        if (buffer.Offset % (ulong)blockBytes != 0 || (info.IsDepthOrStencil && buffer.Offset % 4 != 0))
            return (default, "The offset of the copy in the buffer is not aligned.");

        return ValidateLinearData(buffer, source.Size, info, blockBytes, size);
    }
}
