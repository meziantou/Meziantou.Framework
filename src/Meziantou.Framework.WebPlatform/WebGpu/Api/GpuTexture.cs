#pragma warning disable MA0048 // File name must match type name: the textures, their views, the samplers and the query sets
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>A texture: an image with mip levels and array layers (or depth slices), sampled, stored or rendered to.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gputexture"/>
[IdlInterface("GPUTexture", "https://gpuweb.github.io/gpuweb/#gputexture")]
public sealed class GpuTexture : GpuObjectBase
{
    private GpuTextureView? _defaultView;

    private GpuTexture(GpuDevice device, string? label, GpuExtent size, uint mipLevelCount, uint sampleCount, GpuTextureDimension dimension, GpuTextureFormat format, uint usage, IReadOnlyList<GpuTextureFormat> viewFormats, GpuTextureViewDimension? textureBindingViewDimension)
        : base(device, label)
    {
        Width = size.Width;
        Height = size.Height;
        DepthOrArrayLayers = size.DepthOrArrayLayers;
        MipLevelCount = mipLevelCount;
        SampleCount = sampleCount;
        Dimension = dimension;
        Format = format;
        Usage = usage;
        ViewFormats = viewFormats;
        TextureBindingViewDimension = textureBindingViewDimension;
        FormatInfo = GpuFormats.Get(format);
    }

    /// <summary>Gets the width of the texture.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexture-width"/>
    [IdlMember("width", "https://gpuweb.github.io/gpuweb/#dom-gputexture-width")]
    public uint Width { get; }

    /// <summary>Gets the height of the texture.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexture-height"/>
    [IdlMember("height", "https://gpuweb.github.io/gpuweb/#dom-gputexture-height")]
    public uint Height { get; }

    /// <summary>Gets the depth of a 3D texture, or the number of array layers.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexture-depthorarraylayers"/>
    [IdlMember("depthOrArrayLayers", "https://gpuweb.github.io/gpuweb/#dom-gputexture-depthorarraylayers")]
    public uint DepthOrArrayLayers { get; }

    /// <summary>Gets the number of mip levels.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexture-miplevelcount"/>
    [IdlMember("mipLevelCount", "https://gpuweb.github.io/gpuweb/#dom-gputexture-miplevelcount")]
    public uint MipLevelCount { get; }

    /// <summary>Gets the number of samples per texel (1 or 4).</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexture-samplecount"/>
    [IdlMember("sampleCount", "https://gpuweb.github.io/gpuweb/#dom-gputexture-samplecount")]
    public uint SampleCount { get; }

    /// <summary>Gets the dimension of the texture.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexture-dimension"/>
    [IdlMember("dimension", "https://gpuweb.github.io/gpuweb/#dom-gputexture-dimension")]
    public GpuTextureDimension Dimension { get; }

    /// <summary>Gets the format of the texels.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexture-format"/>
    [IdlMember("format", "https://gpuweb.github.io/gpuweb/#dom-gputexture-format")]
    public GpuTextureFormat Format { get; }

    /// <summary>Gets the usages of the texture (<see cref="GpuTextureUsage"/>).</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexture-usage"/>
    [IdlMember("usage", "https://gpuweb.github.io/gpuweb/#dom-gputexture-usage")]
    public uint Usage { get; }

    /// <summary>Gets the dimension of the views of the texture bound in a bind group, in compatibility mode (null in core mode).</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexture-texturebindingviewdimension"/>
    [IdlMember("textureBindingViewDimension", "https://gpuweb.github.io/gpuweb/#dom-gputexture-texturebindingviewdimension")]
    public GpuTextureViewDimension? TextureBindingViewDimension { get; }

    internal GpuFormatInfo FormatInfo { get; }

    internal IReadOnlyList<GpuTextureFormat> ViewFormats { get; }

    internal GpuBackendTexture? Storage { get; private set; }

    internal bool IsDestroyed { get; private set; }

    /// <summary>The canvas context whose current texture this texture is, if any.</summary>
    internal GpuCanvasContext? CanvasContext { get; init; }

    /// <summary>The number of array layers (1 for the 1D and the 3D textures).</summary>
    internal uint ArrayLayerCount => Dimension == GpuTextureDimension.TwoD ? DepthOrArrayLayers : 1;

    /// <summary>The logical size of a mip level (https://gpuweb.github.io/gpuweb/#logical-miplevel-specific-texture-extent).</summary>
    internal GpuExtent GetLogicalSize(uint mipLevel) => Dimension switch
    {
        GpuTextureDimension.OneD => new(Math.Max(1, Width >> (int)mipLevel), 1, 1),
        GpuTextureDimension.TwoD => new(Math.Max(1, Width >> (int)mipLevel), Math.Max(1, Height >> (int)mipLevel), DepthOrArrayLayers),
        _ => new(Math.Max(1, Width >> (int)mipLevel), Math.Max(1, Height >> (int)mipLevel), Math.Max(1, DepthOrArrayLayers >> (int)mipLevel)),
    };

    /// <summary>The physical size of a mip level: the logical size rounded up to whole blocks (https://gpuweb.github.io/gpuweb/#physical-miplevel-specific-texture-extent).</summary>
    internal GpuExtent GetPhysicalSize(uint mipLevel)
    {
        var logical = GetLogicalSize(mipLevel);
        var blockWidth = (uint)FormatInfo.BlockWidth;
        var blockHeight = (uint)FormatInfo.BlockHeight;
        return new((logical.Width + blockWidth - 1) / blockWidth * blockWidth, (logical.Height + blockHeight - 1) / blockHeight * blockHeight, logical.DepthOrArrayLayers);
    }

    /// <summary>Creates a view of the texture.</summary>
    /// <param name="descriptor">The format, the dimension and the subresources of the view (the whole texture by default).</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexture-createview"/>
    [IdlMember("createView", "https://gpuweb.github.io/gpuweb/#dom-gputexture-createview")]
    public GpuTextureView CreateView(GpuTextureViewDescriptor? descriptor = null) => GpuTextureView.Create(this, descriptor ?? new GpuTextureViewDescriptor());

    /// <summary>The default view of the texture, used when a texture is given instead of a view (e.g. in a bind group).</summary>
    internal GpuTextureView GetDefaultView() => _defaultView ??= GpuTextureView.Create(this, new GpuTextureViewDescriptor());

    /// <summary>Destroys the texture: its use by a submitted command buffer is an error.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexture-destroy"/>
    [IdlMember("destroy", "https://gpuweb.github.io/gpuweb/#dom-gputexture-destroy")]
    public void Destroy()
    {
        // The content of the current texture of a canvas is kept in its drawing buffer
        if (!IsDestroyed)
        {
            CanvasContext?.OnTextureDestroyed(this);
        }

        DestroyCore();
    }

    internal void DestroyCore()
    {
        if (IsDestroyed)
            return;

        IsDestroyed = true;
        Storage?.Release();
    }

    /// <summary>The maximum number of mip levels of a texture (https://gpuweb.github.io/gpuweb/#abstract-opdef-maximum-miplevel-count).</summary>
    internal static uint GetMaxMipLevelCount(GpuTextureDimension dimension, GpuExtent size)
    {
        var maxSize = dimension switch
        {
            GpuTextureDimension.OneD => 1u,
            GpuTextureDimension.TwoD => Math.Max(size.Width, size.Height),
            _ => Math.Max(Math.Max(size.Width, size.Height), size.DepthOrArrayLayers),
        };

        return maxSize == 0 ? 1 : (uint)(32 - uint.LeadingZeroCount(maxSize));
    }

    // https://gpuweb.github.io/gpuweb/#dom-gpudevice-createtexture
    internal static GpuTexture Create(GpuDevice device, GpuTextureDescriptor descriptor, GpuCanvasContext? canvasContext = null)
    {
        var size = GpuConversions.ToExtent(descriptor.Size);
        RequireFormatFeature(device, descriptor.Format);
        foreach (var viewFormat in descriptor.ViewFormats)
        {
            RequireFormatFeature(device, viewFormat);
        }

        // The devices have the core-features-and-limits feature: the textures have no binding view dimension in core mode
        var texture = new GpuTexture(device, descriptor.Label, size, descriptor.MipLevelCount, descriptor.SampleCount, descriptor.Dimension, descriptor.Format, descriptor.Usage, [.. descriptor.ViewFormats], textureBindingViewDimension: null)
        {
            CanvasContext = canvasContext,
        };

        if (Validate(device, descriptor, size) is { } error)
        {
            device.ValidationError(error);
            texture.Invalidate();
            return texture;
        }

        if (device.IsLost)
        {
            texture.Invalidate();
            return texture;
        }

        texture.Storage = device.Backend.CreateTexture(descriptor.Format, descriptor.Dimension, size.Width, size.Height, size.DepthOrArrayLayers, descriptor.MipLevelCount, descriptor.SampleCount);
        if (texture.Storage is null)
        {
            device.OutOfMemoryError("The memory of the texture cannot be allocated.");
            texture.Invalidate();
        }

        return texture;
    }

    /// <summary>The feature required by a format must be enabled (https://gpuweb.github.io/gpuweb/#abstract-opdef-validate-texture-format-required-features).</summary>
    internal static void RequireFormatFeature(GpuDevice device, GpuTextureFormat format)
    {
        if (GpuFormats.Get(format).RequiredFeature is { } feature && !device.HasFeature(feature))
            throw new TypeErrorException($"The format '{format.ToIdlString()}' requires the feature '{feature.ToIdlString()}'.");
    }

    internal static string? Validate(GpuDevice device, GpuTextureDescriptor descriptor, GpuExtent size)
    {
        var info = GpuFormats.Get(descriptor.Format);
        var features = device.EnabledFeatures;
        var usage = descriptor.Usage;
        if (size.Width == 0 || size.Height == 0 || size.DepthOrArrayLayers == 0)
            return "The size of a texture must not be 0.";

        if (descriptor.MipLevelCount == 0)
            return "The mipLevelCount of a texture must not be 0.";

        if (descriptor.SampleCount is not (1 or 4))
            return $"The sampleCount of a texture ({descriptor.SampleCount}) must be 1 or 4.";

        switch (descriptor.Dimension)
        {
            case GpuTextureDimension.OneD:
                if (size.Width > device.Limit(GpuLimit.MaxTextureDimension1D))
                    return "The width of the texture exceeds the maxTextureDimension1D limit.";

                if (size.Height != 1 || size.DepthOrArrayLayers != 1)
                    return "The height and the depthOrArrayLayers of a 1D texture must be 1.";

                if (descriptor.SampleCount != 1)
                    return "A 1D texture cannot be multisampled.";

                if (info.IsCompressed || info.IsDepthOrStencil)
                    return "A 1D texture cannot have a compressed or depth-stencil format.";

                break;

            case GpuTextureDimension.TwoD:
                if (size.Width > device.Limit(GpuLimit.MaxTextureDimension2D) || size.Height > device.Limit(GpuLimit.MaxTextureDimension2D))
                    return "The size of the texture exceeds the maxTextureDimension2D limit.";

                if (size.DepthOrArrayLayers > device.Limit(GpuLimit.MaxTextureArrayLayers))
                    return "The depthOrArrayLayers of the texture exceeds the maxTextureArrayLayers limit.";

                break;

            default:
                if (size.Width > device.Limit(GpuLimit.MaxTextureDimension3D) || size.Height > device.Limit(GpuLimit.MaxTextureDimension3D) || size.DepthOrArrayLayers > device.Limit(GpuLimit.MaxTextureDimension3D))
                    return "The size of the texture exceeds the maxTextureDimension3D limit.";

                if (descriptor.SampleCount != 1)
                    return "A 3D texture cannot be multisampled.";

                if (info.IsDepthOrStencil)
                    return "A 3D texture cannot have a depth-stencil format.";

                if (info.IsCompressed)
                {
                    var sliced = info.RequiredFeature switch
                    {
                        GpuFeatureName.TextureCompressionBc => GpuFeatureName.TextureCompressionBcSliced3d,
                        GpuFeatureName.TextureCompressionAstc => GpuFeatureName.TextureCompressionAstcSliced3d,
                        _ => (GpuFeatureName?)null,
                    };

                    if (sliced is not { } slicedFeature || !features.Contains(slicedFeature))
                        return $"A 3D texture cannot have the format '{descriptor.Format.ToIdlString()}'.";
                }

                break;
        }

        // texture-compression-unaligned allows the partial blocks at the edges of the mip level 0
        if (!features.Contains(GpuFeatureName.TextureCompressionUnaligned) && (size.Width % info.BlockWidth != 0 || size.Height % info.BlockHeight != 0))
            return $"The size of a texture of the format '{descriptor.Format.ToIdlString()}' must be a multiple of its block size.";

        if (descriptor.MipLevelCount > GetMaxMipLevelCount(descriptor.Dimension, size))
            return $"The mipLevelCount ({descriptor.MipLevelCount}) exceeds the maximum of the size of the texture.";

        if (descriptor.SampleCount > 1)
        {
            if (descriptor.MipLevelCount != 1)
                return "A multisampled texture must have one mip level.";

            if (size.DepthOrArrayLayers != 1)
                return "A multisampled texture must have one array layer.";

            if ((usage & GpuTextureUsage.StorageBinding) != 0)
                return "A multisampled texture cannot have the STORAGE_BINDING usage.";

            if ((usage & GpuTextureUsage.RenderAttachment) == 0)
                return "A multisampled texture must have the RENDER_ATTACHMENT usage.";

            if (!info.IsMultisampleCapable(features))
                return $"The format '{descriptor.Format.ToIdlString()}' does not support multisampling.";
        }

        if (usage == 0)
            return "The usage of a texture must not be 0.";

        if ((usage & ~0x3Fu) != 0)
            return $"The usage of the texture (0x{usage:X}) contains unknown flags.";

        if ((usage & GpuTextureUsage.TransientAttachment) != 0)
        {
            if (usage != (GpuTextureUsage.TransientAttachment | GpuTextureUsage.RenderAttachment))
                return "A transient attachment can only have the RENDER_ATTACHMENT usage.";

            if (descriptor.Dimension != GpuTextureDimension.TwoD)
                return "A transient attachment must be a 2D texture.";

            if (size.DepthOrArrayLayers != 1 || descriptor.MipLevelCount != 1)
                return "A transient attachment must have one array layer and one mip level.";

            if (descriptor.ViewFormats.Count != 0)
                return "A transient attachment cannot have view formats.";
        }

        if ((usage & GpuTextureUsage.RenderAttachment) != 0)
        {
            if (!info.IsRenderable(features))
                return $"The format '{descriptor.Format.ToIdlString()}' is not renderable.";

            if (descriptor.Dimension == GpuTextureDimension.OneD)
                return "A 1D texture cannot have the RENDER_ATTACHMENT usage.";
        }

        if ((usage & GpuTextureUsage.StorageBinding) != 0 && !info.IsStorageCapable(features))
            return $"The format '{descriptor.Format.ToIdlString()}' cannot be used for storage textures.";

        foreach (var viewFormat in descriptor.ViewFormats)
        {
            if (!GpuFormats.AreViewCompatible(descriptor.Format, viewFormat))
                return $"The view format '{viewFormat.ToIdlString()}' is not compatible with the format '{descriptor.Format.ToIdlString()}'.";
        }

        return null;
    }
}

/// <summary>A view of a texture: a subset of its subresources, seen with a format and a dimension.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gputextureview"/>
[IdlInterface("GPUTextureView", "https://gpuweb.github.io/gpuweb/#gputextureview")]
public sealed class GpuTextureView : GpuObjectBase
{
    private GpuTextureView(GpuTexture texture, string? label)
        : base(texture.Device, label)
    {
        Texture = texture;
    }

    internal GpuTexture Texture { get; }

    internal GpuTextureFormat Format { get; private set; }

    internal GpuTextureViewDimension Dimension { get; private set; }

    internal GpuTextureAspect Aspect { get; private set; }

    internal uint BaseMipLevel { get; private set; }

    internal uint MipLevelCount { get; private set; }

    internal uint BaseArrayLayer { get; private set; }

    internal uint ArrayLayerCount { get; private set; }

    internal uint Usage { get; private set; }

    /// <summary>The swizzle of the components, e.g. "rgba" (https://gpuweb.github.io/gpuweb/#dom-gputextureviewdescriptor-swizzle).</summary>
    internal string Swizzle { get; private set; } = "rgba";

    internal GpuFormatInfo FormatInfo => GpuFormats.Get(Format);

    // https://gpuweb.github.io/gpuweb/#dom-gputexture-createview
    internal static GpuTextureView Create(GpuTexture texture, GpuTextureViewDescriptor descriptor)
    {
        // The swizzle is 4 of the characters "rgba01" (https://gpuweb.github.io/gpuweb/#dom-gputextureviewdescriptor-swizzle)
        if (descriptor.Swizzle.Length != 4 || descriptor.Swizzle.AsSpan().ContainsAnyExcept("rgba01"))
            throw new TypeErrorException($"The swizzle '{descriptor.Swizzle}' is invalid.");

        var device = texture.Device;
        if (descriptor.Format is { } requestedFormat)
        {
            GpuTexture.RequireFormatFeature(device, requestedFormat);
        }

        var view = new GpuTextureView(texture, descriptor.Label);
        var aspectFormat = GpuFormats.ResolveAspect(texture.Format, descriptor.Aspect);
        view.Aspect = descriptor.Aspect;
        view.Format = descriptor.Format ?? aspectFormat ?? texture.Format;
        view.BaseMipLevel = descriptor.BaseMipLevel;
        view.BaseArrayLayer = descriptor.BaseArrayLayer;
        view.Swizzle = descriptor.Swizzle;
        view.MipLevelCount = descriptor.MipLevelCount ?? (texture.MipLevelCount > descriptor.BaseMipLevel ? texture.MipLevelCount - descriptor.BaseMipLevel : 0);
        view.Dimension = descriptor.Dimension ?? texture.Dimension switch
        {
            GpuTextureDimension.OneD => GpuTextureViewDimension.OneD,
            GpuTextureDimension.TwoD => texture.DepthOrArrayLayers > 1 ? GpuTextureViewDimension.TwoDArray : GpuTextureViewDimension.TwoD,
            _ => GpuTextureViewDimension.ThreeD,
        };
        view.ArrayLayerCount = descriptor.ArrayLayerCount ?? view.Dimension switch
        {
            GpuTextureViewDimension.OneD or GpuTextureViewDimension.TwoD or GpuTextureViewDimension.ThreeD => 1,
            GpuTextureViewDimension.Cube => 6,
            _ => texture.ArrayLayerCount > descriptor.BaseArrayLayer ? texture.ArrayLayerCount - descriptor.BaseArrayLayer : 0,
        };

        var usage = descriptor.Usage;
        if (usage == 0)
        {
            usage = texture.Usage;
            if (!GpuFormats.Get(view.Format).IsStorageCapable(device.EnabledFeatures))
            {
                usage &= ~GpuTextureUsage.StorageBinding;
            }

            if (!GpuFormats.Get(view.Format).IsRenderable(device.EnabledFeatures))
            {
                usage &= ~GpuTextureUsage.RenderAttachment;
            }
        }

        view.Usage = usage;
        if (!texture.IsValid)
        {
            device.ValidationError($"{texture.Describe()} is invalid.");
            view.Invalidate();
        }
        else if (view.Validate(descriptor, aspectFormat) is { } error)
        {
            device.ValidationError(error);
            view.Invalidate();
        }
        else if (device.IsLost)
        {
            view.Invalidate();
        }

        return view;
    }

    private string? Validate(GpuTextureViewDescriptor descriptor, GpuTextureFormat? aspectFormat)
    {
        var texture = Texture;
        var features = Device.EnabledFeatures;
        if (aspectFormat is null)
            return $"The format '{texture.Format.ToIdlString()}' has no aspect '{descriptor.Aspect.ToIdlString()}'.";

        if (MipLevelCount == 0 || BaseMipLevel + (ulong)MipLevelCount > texture.MipLevelCount)
            return "The mip levels of the view are out of the range of the texture.";

        if (ArrayLayerCount == 0 || BaseArrayLayer + (ulong)ArrayLayerCount > texture.ArrayLayerCount)
            return "The array layers of the view are out of the range of the texture.";

        if (descriptor.Aspect == GpuTextureAspect.All)
        {
            if (Format != texture.Format && !texture.ViewFormats.Contains(Format))
                return $"The format of the view '{Format.ToIdlString()}' is not the format of the texture or one of its viewFormats.";
        }
        else if (Format != aspectFormat)
        {
            return $"The format of the view '{Format.ToIdlString()}' is not the format of the aspect '{descriptor.Aspect.ToIdlString()}'.";
        }

        if ((Usage & ~texture.Usage) != 0)
            return "The usage of the view is not a subset of the usage of the texture.";

        if ((texture.Usage & GpuTextureUsage.TransientAttachment) != 0 && Usage != texture.Usage)
            return "The usage of a view of a transient attachment must be the usage of the texture.";

        var info = GpuFormats.Get(Format);
        if ((Usage & GpuTextureUsage.RenderAttachment) != 0 && !info.IsRenderable(features))
            return $"The format of the view '{Format.ToIdlString()}' is not renderable.";

        if ((Usage & GpuTextureUsage.StorageBinding) != 0 && !info.IsStorageCapable(features))
            return $"The format of the view '{Format.ToIdlString()}' cannot be used for storage textures.";

        var compatible = texture.Dimension switch
        {
            GpuTextureDimension.OneD => Dimension == GpuTextureViewDimension.OneD,
            GpuTextureDimension.TwoD => Dimension is GpuTextureViewDimension.TwoD or GpuTextureViewDimension.TwoDArray or GpuTextureViewDimension.Cube or GpuTextureViewDimension.CubeArray,
            _ => Dimension == GpuTextureViewDimension.ThreeD,
        };
        if (!compatible)
            return $"The dimension of the view '{Dimension.ToIdlString()}' is not compatible with the dimension of the texture '{texture.Dimension.ToIdlString()}'.";

        switch (Dimension)
        {
            case GpuTextureViewDimension.OneD or GpuTextureViewDimension.TwoD or GpuTextureViewDimension.ThreeD when ArrayLayerCount != 1:
                return $"A view of the dimension '{Dimension.ToIdlString()}' must have one array layer.";

            case GpuTextureViewDimension.Cube when ArrayLayerCount != 6:
                return "A cube view must have 6 array layers.";

            case GpuTextureViewDimension.CubeArray when ArrayLayerCount % 6 != 0:
                return "The number of array layers of a cube-array view must be a multiple of 6.";
        }

        if (Dimension is GpuTextureViewDimension.Cube or GpuTextureViewDimension.CubeArray && texture.Width != texture.Height)
            return "The texture of a cube view must be square.";

        // A swizzle is checked when the view is used: a render attachment, a resolve target or a storage texture cannot have one
        if (Swizzle != "rgba" && !features.Contains(GpuFeatureName.TextureComponentSwizzle))
            return "The swizzle of a view requires the feature 'texture-component-swizzle'.";

        return null;
    }

    /// <summary>The size of the base mip level of the view.</summary>
    internal GpuExtent GetBaseSize() => Texture.GetLogicalSize(BaseMipLevel);
}

/// <summary>A sampler: how a texture is filtered and addressed by the shaders.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpusampler"/>
[IdlInterface("GPUSampler", "https://gpuweb.github.io/gpuweb/#gpusampler")]
public sealed class GpuSampler : GpuObjectBase
{
    private GpuSampler(GpuDevice device, GpuSamplerDescriptor descriptor)
        : base(device, descriptor.Label)
    {
        Descriptor = descriptor;
    }

    internal GpuSamplerDescriptor Descriptor { get; }

    /// <summary>Whether the sampler compares the depth (https://gpuweb.github.io/gpuweb/#dom-gpusampler-iscomparison-slot).</summary>
    internal bool IsComparison => Descriptor.Compare is not null;

    /// <summary>Whether the sampler filters (https://gpuweb.github.io/gpuweb/#dom-gpusampler-isfiltering-slot).</summary>
    internal bool IsFiltering => Descriptor.MinFilter == GpuFilterMode.Linear || Descriptor.MagFilter == GpuFilterMode.Linear || Descriptor.MipmapFilter == GpuMipmapFilterMode.Linear;

    // https://gpuweb.github.io/gpuweb/#dom-gpudevice-createsampler
    internal static GpuSampler Create(GpuDevice device, GpuSamplerDescriptor descriptor)
    {
        var sampler = new GpuSampler(device, descriptor);
        string? error = null;
        if (float.IsNaN(descriptor.LodMinClamp) || descriptor.LodMinClamp < 0)
        {
            error = "The lodMinClamp of a sampler must be at least 0.";
        }
        else if (float.IsNaN(descriptor.LodMaxClamp) || descriptor.LodMaxClamp < descriptor.LodMinClamp)
        {
            error = "The lodMaxClamp of a sampler must be at least its lodMinClamp.";
        }
        else if (descriptor.MaxAnisotropy < 1)
        {
            error = "The maxAnisotropy of a sampler must be at least 1.";
        }
        else if (descriptor.MaxAnisotropy > 1 && (descriptor.MagFilter != GpuFilterMode.Linear || descriptor.MinFilter != GpuFilterMode.Linear || descriptor.MipmapFilter != GpuMipmapFilterMode.Linear))
        {
            error = "A sampler with a maxAnisotropy greater than 1 must use linear filters.";
        }

        if (error is not null)
        {
            device.ValidationError(error);
            sampler.Invalidate();
        }
        else if (device.IsLost)
        {
            sampler.Invalidate();
        }

        return sampler;
    }
}

/// <summary>An external texture: a snapshot of a frame of a video, sampled by the shaders.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpuexternaltexture"/>
[IdlInterface("GPUExternalTexture", "https://gpuweb.github.io/gpuweb/#gpuexternaltexture")]
public sealed class GpuExternalTexture : GpuObjectBase
{
    private GpuExternalTexture(GpuDevice device, string? label, BitmapPixels? frame)
        : base(device, label)
    {
        Frame = frame;
    }

    /// <summary>The pixels of the frame (unpremultiplied RGBA), or null when the video has no frame.</summary>
    internal BitmapPixels? Frame { get; }

    /// <summary>The frame that the texture was imported from: the texture expires when the frame is closed.</summary>
    private VideoFrame? _sourceFrame;

    private bool _expired;

    /// <summary>Whether the external texture expired: the task that imported it from a video ended, or its frame was closed.</summary>
    internal bool IsExpired => _expired || _sourceFrame?.IsDetached == true;

    // https://gpuweb.github.io/gpuweb/#dom-gpudevice-importexternaltexture
    internal static GpuExternalTexture Create(GpuDevice device, GpuExternalTextureDescriptor descriptor)
    {
        BitmapPixels? frame;
        try
        {
            frame = ImageBitmapFactory.GetSourceBitmap(device.Global, descriptor.Source.Value, new ImageBitmapOptions());
        }
        catch (DomException exception) when (exception.Name == "InvalidStateError")
        {
            // A video without data, or a closed frame
            if (descriptor.Source.Value is VideoFrame)
                throw;

            frame = null;
        }

        if (frame is not null && !frame.IsOriginClean)
            throw new DomException("The video is not origin-clean.", "SecurityError");

        var texture = new GpuExternalTexture(device, descriptor.Label, frame);
        if (device.IsLost)
        {
            texture.Invalidate();
        }

        if (descriptor.Source.Value is VideoFrame sourceFrame)
        {
            // The texture of a frame expires when the frame is closed
            texture._sourceFrame = sourceFrame;
        }
        else
        {
            // The texture of a video expires once the current task completes
            device.Global.QueueGlobalTask(() => texture._expired = true);
        }

        return texture;
    }
}

/// <summary>A set of queries: occlusion counts or timestamps, resolved into a buffer.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpuqueryset"/>
[IdlInterface("GPUQuerySet", "https://gpuweb.github.io/gpuweb/#gpuqueryset")]
public sealed class GpuQuerySet : GpuObjectBase
{
    private GpuQuerySet(GpuDevice device, string? label, GpuQueryType type, uint count)
        : base(device, label)
    {
        Type = type;
        Count = count;
    }

    /// <summary>Gets the type of the queries.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuqueryset-type"/>
    [IdlMember("type", "https://gpuweb.github.io/gpuweb/#dom-gpuqueryset-type")]
    public GpuQueryType Type { get; }

    /// <summary>Gets the number of queries.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuqueryset-count"/>
    [IdlMember("count", "https://gpuweb.github.io/gpuweb/#dom-gpuqueryset-count")]
    public uint Count { get; }

    internal GpuBackendQuerySet? Storage { get; private set; }

    internal bool IsDestroyed { get; private set; }

    /// <summary>Destroys the query set.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuqueryset-destroy"/>
    [IdlMember("destroy", "https://gpuweb.github.io/gpuweb/#dom-gpuqueryset-destroy")]
    public void Destroy()
    {
        if (IsDestroyed)
            return;

        IsDestroyed = true;
        Storage?.Release();
    }

    // https://gpuweb.github.io/gpuweb/#dom-gpudevice-createqueryset
    internal static GpuQuerySet Create(GpuDevice device, GpuQuerySetDescriptor descriptor)
    {
        if (descriptor.Type == GpuQueryType.Timestamp && !device.HasFeature(GpuFeatureName.TimestampQuery))
            throw new TypeErrorException("A timestamp query set requires the feature 'timestamp-query'.");

        var querySet = new GpuQuerySet(device, descriptor.Label, descriptor.Type, descriptor.Count);
        if (descriptor.Count > 4096)
        {
            device.ValidationError($"The count of a query set ({descriptor.Count}) must not exceed 4096.");
            querySet.Invalidate();
            return querySet;
        }

        if (device.IsLost)
        {
            querySet.Invalidate();
            return querySet;
        }

        querySet.Storage = device.Backend.CreateQuerySet(descriptor.Type, descriptor.Count);
        if (querySet.Storage is null)
        {
            device.OutOfMemoryError("The memory of the query set cannot be allocated.");
            querySet.Invalidate();
        }

        return querySet;
    }
}
