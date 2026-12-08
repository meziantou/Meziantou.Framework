namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>The internal usages of the resources (https://gpuweb.github.io/gpuweb/#internal-usage).</summary>
[Flags]
internal enum GpuInternalUsage
{
    None = 0,
    Input = 1,
    Constant = 2,
    StorageRead = 4,
    Storage = 8,
    AttachmentRead = 16,
    Attachment = 32,

    /// <summary>A write-only storage texture: it conflicts with a read-write storage texture of the same subresource.</summary>
    StorageWrite = 64,
}

/// <summary>
/// The resources used by a dispatch or a render pass, and their usages (https://gpuweb.github.io/gpuweb/#usage-scope): a
/// writable usage of a subresource excludes its other usages.
/// </summary>
internal sealed class GpuUsageScope
{
    private readonly Dictionary<GpuBuffer, GpuInternalUsage> _buffers = [];
    private readonly Dictionary<(GpuTexture Texture, uint MipLevel, uint Layer, GpuTextureAspect Aspect), GpuInternalUsage> _textures = [];

    public IEnumerable<GpuBuffer> Buffers => _buffers.Keys;

    public IEnumerable<GpuTexture> Textures => _textures.Keys.Select(static key => key.Texture).Distinct();

    public void Add(GpuBuffer buffer, GpuInternalUsage usage) => _buffers[buffer] = _buffers.GetValueOrDefault(buffer) | usage;

    public void Add(GpuTextureView view, GpuInternalUsage usage) => Add(view, view.Aspect, usage);

    /// <summary>Adds a usage of one aspect of the subresources of a view (the aspects of a depth-stencil attachment have their own read-only flag).</summary>
    public void Add(GpuTextureView view, GpuTextureAspect aspect, GpuInternalUsage usage)
    {
        var texture = view.Texture;
        // The aspects are distinct subresources only in the formats with a depth and a stencil aspect: the depth-only view of
        // a depth format covers the same texels as its "all" view
        GpuTextureAspect[] aspects = texture.FormatInfo.Kind != GpuFormatKind.DepthStencil ? [GpuTextureAspect.All] : aspect switch
        {
            GpuTextureAspect.DepthOnly => [GpuTextureAspect.DepthOnly],
            GpuTextureAspect.StencilOnly => [GpuTextureAspect.StencilOnly],
            _ => [GpuTextureAspect.DepthOnly, GpuTextureAspect.StencilOnly],
        };

        var firstLayer = view.BaseArrayLayer;
        var layerCount = view.ArrayLayerCount;
        if (texture.Dimension == GpuTextureDimension.ThreeD)
        {
            // The depth slices of a 3D texture are one subresource
            firstLayer = 0;
            layerCount = 1;
        }

        for (var mip = view.BaseMipLevel; mip < view.BaseMipLevel + view.MipLevelCount; mip++)
        {
            for (var layer = firstLayer; layer < firstLayer + layerCount; layer++)
            {
                foreach (var subresourceAspect in aspects)
                {
                    var key = (texture, mip, layer, subresourceAspect);
                    _textures[key] = _textures.GetValueOrDefault(key) | usage;
                }
            }
        }
    }

    public void Merge(GpuUsageScope other)
    {
        foreach (var (buffer, usage) in other._buffers)
        {
            Add(buffer, usage);
        }

        foreach (var (key, usage) in other._textures)
        {
            _textures[key] = _textures.GetValueOrDefault(key) | usage;
        }
    }

    /// <summary>Returns the message of the first conflict, or null (https://gpuweb.github.io/gpuweb/#abstract-opdef-usage-scope-validation).</summary>
    public string? Validate()
    {
        foreach (var (buffer, usage) in _buffers)
        {
            if (!IsCompatible(usage))
                return $"{buffer.Describe()} is used with conflicting usages in the same scope.";
        }

        foreach (var (key, usage) in _textures)
        {
            if (!IsCompatible(usage))
                return $"{key.Texture.Describe()} is used with conflicting usages in the same scope.";
        }

        return null;
    }

    private static bool IsCompatible(GpuInternalUsage usage)
    {
        const GpuInternalUsage ReadOnly = GpuInternalUsage.Input | GpuInternalUsage.Constant | GpuInternalUsage.StorageRead | GpuInternalUsage.AttachmentRead;
        return (usage & ~ReadOnly) == GpuInternalUsage.None || usage is GpuInternalUsage.Storage or GpuInternalUsage.StorageWrite or GpuInternalUsage.Attachment;
    }
}
