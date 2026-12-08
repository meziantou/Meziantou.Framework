#pragma warning disable MA0048 // File name must match type name: the dictionaries of WebGPU
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>The base of the descriptors of the WebGPU objects (<c>GPUObjectDescriptorBase</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpuobjectdescriptorbase"/>
[IdlInterface("GPUObjectDescriptorBase", "https://gpuweb.github.io/gpuweb/#dictdef-gpuobjectdescriptorbase")]
public class GpuObjectDescriptorBase
{
    /// <summary>Gets the label.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuobjectdescriptorbase-label"/>
    [IdlMember("label", "https://gpuweb.github.io/gpuweb/#dom-gpuobjectdescriptorbase-label")]
    public string Label { get; init; } = "";
}

/// <summary>The options of <c>GPU.requestAdapter()</c> (<c>GPURequestAdapterOptions</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpurequestadapteroptions"/>
[IdlInterface("GPURequestAdapterOptions", "https://gpuweb.github.io/gpuweb/#dictdef-gpurequestadapteroptions")]
public sealed class GpuRequestAdapterOptions
{
    /// <summary>Gets the feature level.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurequestadapteroptions-featurelevel"/>
    [IdlMember("featureLevel", "https://gpuweb.github.io/gpuweb/#dom-gpurequestadapteroptions-featurelevel")]
    public string FeatureLevel { get; init; } = "core";

    /// <summary>Gets the power preference, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurequestadapteroptions-powerpreference"/>
    [IdlMember("powerPreference", "https://gpuweb.github.io/gpuweb/#dom-gpurequestadapteroptions-powerpreference")]
    public GpuPowerPreference? PowerPreference { get; init; }

    /// <summary>Gets the force fallback adapter.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurequestadapteroptions-forcefallbackadapter"/>
    [IdlMember("forceFallbackAdapter", "https://gpuweb.github.io/gpuweb/#dom-gpurequestadapteroptions-forcefallbackadapter")]
    public bool ForceFallbackAdapter { get; init; } = false;

    /// <summary>Gets the xr compatible.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurequestadapteroptions-xrcompatible"/>
    [IdlMember("xrCompatible", "https://gpuweb.github.io/gpuweb/#dom-gpurequestadapteroptions-xrcompatible")]
    public bool XrCompatible { get; init; } = false;
}

/// <summary>The descriptor of a device (<c>GPUDeviceDescriptor</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpudevicedescriptor"/>
[IdlInterface("GPUDeviceDescriptor", "https://gpuweb.github.io/gpuweb/#gpudevicedescriptor")]
public sealed class GpuDeviceDescriptor : GpuObjectDescriptorBase
{
    /// <summary>Gets the required features.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevicedescriptor-requiredfeatures"/>
    [IdlMember("requiredFeatures", "https://gpuweb.github.io/gpuweb/#dom-gpudevicedescriptor-requiredfeatures")]
    public IReadOnlyList<GpuFeatureName> RequiredFeatures { get; init; } = [];

    /// <summary>Gets the required limits.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevicedescriptor-requiredlimits"/>
    [IdlMember("requiredLimits", "https://gpuweb.github.io/gpuweb/#dom-gpudevicedescriptor-requiredlimits")]
    public IReadOnlyList<KeyValuePair<string, ulong?>> RequiredLimits { get; init; } = [];

    /// <summary>Gets the default queue.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevicedescriptor-defaultqueue"/>
    [IdlMember("defaultQueue", "https://gpuweb.github.io/gpuweb/#dom-gpudevicedescriptor-defaultqueue")]
    public GpuQueueDescriptor DefaultQueue { get; init; } = new();
}

/// <summary>The descriptor of a buffer (<c>GPUBufferDescriptor</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpubufferdescriptor"/>
[IdlInterface("GPUBufferDescriptor", "https://gpuweb.github.io/gpuweb/#gpubufferdescriptor")]
public sealed class GpuBufferDescriptor : GpuObjectDescriptorBase
{
    /// <summary>Gets the size.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferdescriptor-size"/>
    [IdlMember("size", "https://gpuweb.github.io/gpuweb/#dom-gpubufferdescriptor-size")]
    public required ulong Size { get; init; }

    /// <summary>Gets the usage.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferdescriptor-usage"/>
    [IdlMember("usage", "https://gpuweb.github.io/gpuweb/#dom-gpubufferdescriptor-usage")]
    public required uint Usage { get; init; }

    /// <summary>Gets the mapped at creation.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferdescriptor-mappedatcreation"/>
    [IdlMember("mappedAtCreation", "https://gpuweb.github.io/gpuweb/#dom-gpubufferdescriptor-mappedatcreation")]
    public bool MappedAtCreation { get; init; } = false;
}

/// <summary>The descriptor of a texture (<c>GPUTextureDescriptor</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gputexturedescriptor"/>
[IdlInterface("GPUTextureDescriptor", "https://gpuweb.github.io/gpuweb/#gputexturedescriptor")]
public sealed class GpuTextureDescriptor : GpuObjectDescriptorBase
{
    /// <summary>Gets the size.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexturedescriptor-size"/>
    [IdlMember("size", "https://gpuweb.github.io/gpuweb/#dom-gputexturedescriptor-size")]
    public required GpuExtent3D Size { get; init; }

    /// <summary>Gets the mip level count.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexturedescriptor-miplevelcount"/>
    [IdlMember("mipLevelCount", "https://gpuweb.github.io/gpuweb/#dom-gputexturedescriptor-miplevelcount")]
    public uint MipLevelCount { get; init; } = 1;

    /// <summary>Gets the sample count.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexturedescriptor-samplecount"/>
    [IdlMember("sampleCount", "https://gpuweb.github.io/gpuweb/#dom-gputexturedescriptor-samplecount")]
    public uint SampleCount { get; init; } = 1;

    /// <summary>Gets the dimension.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexturedescriptor-dimension"/>
    [IdlMember("dimension", "https://gpuweb.github.io/gpuweb/#dom-gputexturedescriptor-dimension")]
    public GpuTextureDimension Dimension { get; init; } = GpuTextureDimension.TwoD;

    /// <summary>Gets the format.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexturedescriptor-format"/>
    [IdlMember("format", "https://gpuweb.github.io/gpuweb/#dom-gputexturedescriptor-format")]
    public required GpuTextureFormat Format { get; init; }

    /// <summary>Gets the usage.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexturedescriptor-usage"/>
    [IdlMember("usage", "https://gpuweb.github.io/gpuweb/#dom-gputexturedescriptor-usage")]
    public required uint Usage { get; init; }

    /// <summary>Gets the view formats.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexturedescriptor-viewformats"/>
    [IdlMember("viewFormats", "https://gpuweb.github.io/gpuweb/#dom-gputexturedescriptor-viewformats")]
    public IReadOnlyList<GpuTextureFormat> ViewFormats { get; init; } = [];

    /// <summary>Gets the texture binding view dimension, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexturedescriptor-texturebindingviewdimension"/>
    [IdlMember("textureBindingViewDimension", "https://gpuweb.github.io/gpuweb/#dom-gputexturedescriptor-texturebindingviewdimension")]
    public GpuTextureViewDimension? TextureBindingViewDimension { get; init; }
}

/// <summary>The descriptor of a texture view (<c>GPUTextureViewDescriptor</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gputextureviewdescriptor"/>
[IdlInterface("GPUTextureViewDescriptor", "https://gpuweb.github.io/gpuweb/#dictdef-gputextureviewdescriptor")]
public sealed class GpuTextureViewDescriptor : GpuObjectDescriptorBase
{
    /// <summary>Gets the format, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureviewdescriptor-format"/>
    [IdlMember("format", "https://gpuweb.github.io/gpuweb/#dom-gputextureviewdescriptor-format")]
    public GpuTextureFormat? Format { get; init; }

    /// <summary>Gets the dimension, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureviewdescriptor-dimension"/>
    [IdlMember("dimension", "https://gpuweb.github.io/gpuweb/#dom-gputextureviewdescriptor-dimension")]
    public GpuTextureViewDimension? Dimension { get; init; }

    /// <summary>Gets the usage.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureviewdescriptor-usage"/>
    [IdlMember("usage", "https://gpuweb.github.io/gpuweb/#dom-gputextureviewdescriptor-usage")]
    public uint Usage { get; init; } = 0;

    /// <summary>Gets the aspect.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureviewdescriptor-aspect"/>
    [IdlMember("aspect", "https://gpuweb.github.io/gpuweb/#dom-gputextureviewdescriptor-aspect")]
    public GpuTextureAspect Aspect { get; init; } = GpuTextureAspect.All;

    /// <summary>Gets the base mip level.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureviewdescriptor-basemiplevel"/>
    [IdlMember("baseMipLevel", "https://gpuweb.github.io/gpuweb/#dom-gputextureviewdescriptor-basemiplevel")]
    public uint BaseMipLevel { get; init; } = 0;

    /// <summary>Gets the mip level count, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureviewdescriptor-miplevelcount"/>
    [IdlMember("mipLevelCount", "https://gpuweb.github.io/gpuweb/#dom-gputextureviewdescriptor-miplevelcount")]
    public uint? MipLevelCount { get; init; }

    /// <summary>Gets the base array layer.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureviewdescriptor-basearraylayer"/>
    [IdlMember("baseArrayLayer", "https://gpuweb.github.io/gpuweb/#dom-gputextureviewdescriptor-basearraylayer")]
    public uint BaseArrayLayer { get; init; } = 0;

    /// <summary>Gets the array layer count, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureviewdescriptor-arraylayercount"/>
    [IdlMember("arrayLayerCount", "https://gpuweb.github.io/gpuweb/#dom-gputextureviewdescriptor-arraylayercount")]
    public uint? ArrayLayerCount { get; init; }

    /// <summary>Gets the swizzle.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureviewdescriptor-swizzle"/>
    [IdlMember("swizzle", "https://gpuweb.github.io/gpuweb/#dom-gputextureviewdescriptor-swizzle")]
    public string Swizzle { get; init; } = "rgba";
}

/// <summary>The descriptor of an external texture (<c>GPUExternalTextureDescriptor</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpuexternaltexturedescriptor"/>
[IdlInterface("GPUExternalTextureDescriptor", "https://gpuweb.github.io/gpuweb/#dictdef-gpuexternaltexturedescriptor")]
public sealed class GpuExternalTextureDescriptor : GpuObjectDescriptorBase
{
    /// <summary>Gets the source.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuexternaltexturedescriptor-source"/>
    [IdlMember("source", "https://gpuweb.github.io/gpuweb/#dom-gpuexternaltexturedescriptor-source")]
    public required HtmlVideoElementOrVideoFrame Source { get; init; }

    /// <summary>Gets the color space.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuexternaltexturedescriptor-colorspace"/>
    [IdlMember("colorSpace", "https://gpuweb.github.io/gpuweb/#dom-gpuexternaltexturedescriptor-colorspace")]
    public PredefinedColorSpace ColorSpace { get; init; } = PredefinedColorSpace.Srgb;
}

/// <summary>The descriptor of a sampler (<c>GPUSamplerDescriptor</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpusamplerdescriptor"/>
[IdlInterface("GPUSamplerDescriptor", "https://gpuweb.github.io/gpuweb/#dictdef-gpusamplerdescriptor")]
public sealed class GpuSamplerDescriptor : GpuObjectDescriptorBase
{
    /// <summary>Gets the address mode u.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpusamplerdescriptor-addressmodeu"/>
    [IdlMember("addressModeU", "https://gpuweb.github.io/gpuweb/#dom-gpusamplerdescriptor-addressmodeu")]
    public GpuAddressMode AddressModeU { get; init; } = GpuAddressMode.ClampToEdge;

    /// <summary>Gets the address mode v.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpusamplerdescriptor-addressmodev"/>
    [IdlMember("addressModeV", "https://gpuweb.github.io/gpuweb/#dom-gpusamplerdescriptor-addressmodev")]
    public GpuAddressMode AddressModeV { get; init; } = GpuAddressMode.ClampToEdge;

    /// <summary>Gets the address mode w.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpusamplerdescriptor-addressmodew"/>
    [IdlMember("addressModeW", "https://gpuweb.github.io/gpuweb/#dom-gpusamplerdescriptor-addressmodew")]
    public GpuAddressMode AddressModeW { get; init; } = GpuAddressMode.ClampToEdge;

    /// <summary>Gets the mag filter.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpusamplerdescriptor-magfilter"/>
    [IdlMember("magFilter", "https://gpuweb.github.io/gpuweb/#dom-gpusamplerdescriptor-magfilter")]
    public GpuFilterMode MagFilter { get; init; } = GpuFilterMode.Nearest;

    /// <summary>Gets the min filter.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpusamplerdescriptor-minfilter"/>
    [IdlMember("minFilter", "https://gpuweb.github.io/gpuweb/#dom-gpusamplerdescriptor-minfilter")]
    public GpuFilterMode MinFilter { get; init; } = GpuFilterMode.Nearest;

    /// <summary>Gets the mipmap filter.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpusamplerdescriptor-mipmapfilter"/>
    [IdlMember("mipmapFilter", "https://gpuweb.github.io/gpuweb/#dom-gpusamplerdescriptor-mipmapfilter")]
    public GpuMipmapFilterMode MipmapFilter { get; init; } = GpuMipmapFilterMode.Nearest;

    /// <summary>Gets the lod min clamp.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpusamplerdescriptor-lodminclamp"/>
    [IdlMember("lodMinClamp", "https://gpuweb.github.io/gpuweb/#dom-gpusamplerdescriptor-lodminclamp")]
    public float LodMinClamp { get; init; } = 0;

    /// <summary>Gets the lod max clamp.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpusamplerdescriptor-lodmaxclamp"/>
    [IdlMember("lodMaxClamp", "https://gpuweb.github.io/gpuweb/#dom-gpusamplerdescriptor-lodmaxclamp")]
    public float LodMaxClamp { get; init; } = 32f;

    /// <summary>Gets the compare, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpusamplerdescriptor-compare"/>
    [IdlMember("compare", "https://gpuweb.github.io/gpuweb/#dom-gpusamplerdescriptor-compare")]
    public GpuCompareFunction? Compare { get; init; }

    /// <summary>Gets the max anisotropy.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpusamplerdescriptor-maxanisotropy"/>
    [IdlMember("maxAnisotropy", "https://gpuweb.github.io/gpuweb/#dom-gpusamplerdescriptor-maxanisotropy")]
    public ushort MaxAnisotropy { get; init; } = 1;
}

/// <summary>The descriptor of a bind group layout (<c>GPUBindGroupLayoutDescriptor</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpubindgrouplayoutdescriptor"/>
[IdlInterface("GPUBindGroupLayoutDescriptor", "https://gpuweb.github.io/gpuweb/#dictdef-gpubindgrouplayoutdescriptor")]
public sealed class GpuBindGroupLayoutDescriptor : GpuObjectDescriptorBase
{
    /// <summary>Gets the entries.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubindgrouplayoutdescriptor-entries"/>
    [IdlMember("entries", "https://gpuweb.github.io/gpuweb/#dom-gpubindgrouplayoutdescriptor-entries")]
    public required IReadOnlyList<GpuBindGroupLayoutEntry> Entries { get; init; }
}

/// <summary>A binding of a bind group layout (<c>GPUBindGroupLayoutEntry</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpubindgrouplayoutentry"/>
[IdlInterface("GPUBindGroupLayoutEntry", "https://gpuweb.github.io/gpuweb/#dictdef-gpubindgrouplayoutentry")]
public sealed class GpuBindGroupLayoutEntry
{
    /// <summary>Gets the binding.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubindgrouplayoutentry-binding"/>
    [IdlMember("binding", "https://gpuweb.github.io/gpuweb/#dom-gpubindgrouplayoutentry-binding")]
    public required uint Binding { get; init; }

    /// <summary>Gets the visibility.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubindgrouplayoutentry-visibility"/>
    [IdlMember("visibility", "https://gpuweb.github.io/gpuweb/#dom-gpubindgrouplayoutentry-visibility")]
    public required uint Visibility { get; init; }

    /// <summary>Gets the buffer, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubindgrouplayoutentry-buffer"/>
    [IdlMember("buffer", "https://gpuweb.github.io/gpuweb/#dom-gpubindgrouplayoutentry-buffer")]
    public GpuBufferBindingLayout? Buffer { get; init; }

    /// <summary>Gets the sampler, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubindgrouplayoutentry-sampler"/>
    [IdlMember("sampler", "https://gpuweb.github.io/gpuweb/#dom-gpubindgrouplayoutentry-sampler")]
    public GpuSamplerBindingLayout? Sampler { get; init; }

    /// <summary>Gets the texture, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubindgrouplayoutentry-texture"/>
    [IdlMember("texture", "https://gpuweb.github.io/gpuweb/#dom-gpubindgrouplayoutentry-texture")]
    public GpuTextureBindingLayout? Texture { get; init; }

    /// <summary>Gets the storage texture, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubindgrouplayoutentry-storagetexture"/>
    [IdlMember("storageTexture", "https://gpuweb.github.io/gpuweb/#dom-gpubindgrouplayoutentry-storagetexture")]
    public GpuStorageTextureBindingLayout? StorageTexture { get; init; }

    /// <summary>Gets the external texture, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubindgrouplayoutentry-externaltexture"/>
    [IdlMember("externalTexture", "https://gpuweb.github.io/gpuweb/#dom-gpubindgrouplayoutentry-externaltexture")]
    public GpuExternalTextureBindingLayout? ExternalTexture { get; init; }
}

/// <summary>The layout of a buffer binding (<c>GPUBufferBindingLayout</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpubufferbindinglayout"/>
[IdlInterface("GPUBufferBindingLayout", "https://gpuweb.github.io/gpuweb/#dictdef-gpubufferbindinglayout")]
public sealed class GpuBufferBindingLayout
{
    /// <summary>Gets the type.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferbindinglayout-type"/>
    [IdlMember("type", "https://gpuweb.github.io/gpuweb/#dom-gpubufferbindinglayout-type")]
    public GpuBufferBindingType Type { get; init; } = GpuBufferBindingType.Uniform;

    /// <summary>Gets the has dynamic offset.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferbindinglayout-hasdynamicoffset"/>
    [IdlMember("hasDynamicOffset", "https://gpuweb.github.io/gpuweb/#dom-gpubufferbindinglayout-hasdynamicoffset")]
    public bool HasDynamicOffset { get; init; } = false;

    /// <summary>Gets the min binding size.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferbindinglayout-minbindingsize"/>
    [IdlMember("minBindingSize", "https://gpuweb.github.io/gpuweb/#dom-gpubufferbindinglayout-minbindingsize")]
    public ulong MinBindingSize { get; init; } = 0;
}

/// <summary>The layout of a sampler binding (<c>GPUSamplerBindingLayout</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpusamplerbindinglayout"/>
[IdlInterface("GPUSamplerBindingLayout", "https://gpuweb.github.io/gpuweb/#dictdef-gpusamplerbindinglayout")]
public sealed class GpuSamplerBindingLayout
{
    /// <summary>Gets the type.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpusamplerbindinglayout-type"/>
    [IdlMember("type", "https://gpuweb.github.io/gpuweb/#dom-gpusamplerbindinglayout-type")]
    public GpuSamplerBindingType Type { get; init; } = GpuSamplerBindingType.Filtering;
}

/// <summary>The layout of a sampled texture binding (<c>GPUTextureBindingLayout</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gputexturebindinglayout"/>
[IdlInterface("GPUTextureBindingLayout", "https://gpuweb.github.io/gpuweb/#dictdef-gputexturebindinglayout")]
public sealed class GpuTextureBindingLayout
{
    /// <summary>Gets the sample type.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexturebindinglayout-sampletype"/>
    [IdlMember("sampleType", "https://gpuweb.github.io/gpuweb/#dom-gputexturebindinglayout-sampletype")]
    public GpuTextureSampleType SampleType { get; init; } = GpuTextureSampleType.Float;

    /// <summary>Gets the view dimension.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexturebindinglayout-viewdimension"/>
    [IdlMember("viewDimension", "https://gpuweb.github.io/gpuweb/#dom-gputexturebindinglayout-viewdimension")]
    public GpuTextureViewDimension ViewDimension { get; init; } = GpuTextureViewDimension.TwoD;

    /// <summary>Gets the multisampled.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexturebindinglayout-multisampled"/>
    [IdlMember("multisampled", "https://gpuweb.github.io/gpuweb/#dom-gputexturebindinglayout-multisampled")]
    public bool Multisampled { get; init; } = false;
}

/// <summary>The layout of a storage texture binding (<c>GPUStorageTextureBindingLayout</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpustoragetexturebindinglayout"/>
[IdlInterface("GPUStorageTextureBindingLayout", "https://gpuweb.github.io/gpuweb/#dictdef-gpustoragetexturebindinglayout")]
public sealed class GpuStorageTextureBindingLayout
{
    /// <summary>Gets the access.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpustoragetexturebindinglayout-access"/>
    [IdlMember("access", "https://gpuweb.github.io/gpuweb/#dom-gpustoragetexturebindinglayout-access")]
    public GpuStorageTextureAccess Access { get; init; } = GpuStorageTextureAccess.WriteOnly;

    /// <summary>Gets the format.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpustoragetexturebindinglayout-format"/>
    [IdlMember("format", "https://gpuweb.github.io/gpuweb/#dom-gpustoragetexturebindinglayout-format")]
    public required GpuTextureFormat Format { get; init; }

    /// <summary>Gets the view dimension.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpustoragetexturebindinglayout-viewdimension"/>
    [IdlMember("viewDimension", "https://gpuweb.github.io/gpuweb/#dom-gpustoragetexturebindinglayout-viewdimension")]
    public GpuTextureViewDimension ViewDimension { get; init; } = GpuTextureViewDimension.TwoD;
}

/// <summary>The layout of an external texture binding (<c>GPUExternalTextureBindingLayout</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpuexternaltexturebindinglayout"/>
[IdlInterface("GPUExternalTextureBindingLayout", "https://gpuweb.github.io/gpuweb/#dictdef-gpuexternaltexturebindinglayout")]
public sealed class GpuExternalTextureBindingLayout
{
}

/// <summary>The descriptor of a bind group (<c>GPUBindGroupDescriptor</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpubindgroupdescriptor"/>
[IdlInterface("GPUBindGroupDescriptor", "https://gpuweb.github.io/gpuweb/#dictdef-gpubindgroupdescriptor")]
public sealed class GpuBindGroupDescriptor : GpuObjectDescriptorBase
{
    /// <summary>Gets the layout.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubindgroupdescriptor-layout"/>
    [IdlMember("layout", "https://gpuweb.github.io/gpuweb/#dom-gpubindgroupdescriptor-layout")]
    public required GpuBindGroupLayout Layout { get; init; }

    /// <summary>Gets the entries.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubindgroupdescriptor-entries"/>
    [IdlMember("entries", "https://gpuweb.github.io/gpuweb/#dom-gpubindgroupdescriptor-entries")]
    public required IReadOnlyList<GpuBindGroupEntry> Entries { get; init; }
}

/// <summary>A resource of a bind group (<c>GPUBindGroupEntry</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpubindgroupentry"/>
[IdlInterface("GPUBindGroupEntry", "https://gpuweb.github.io/gpuweb/#dictdef-gpubindgroupentry")]
public sealed class GpuBindGroupEntry
{
    /// <summary>Gets the binding.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubindgroupentry-binding"/>
    [IdlMember("binding", "https://gpuweb.github.io/gpuweb/#dom-gpubindgroupentry-binding")]
    public required uint Binding { get; init; }

    /// <summary>Gets the resource.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubindgroupentry-resource"/>
    [IdlMember("resource", "https://gpuweb.github.io/gpuweb/#dom-gpubindgroupentry-resource")]
    public required GpuBindingResource Resource { get; init; }
}

/// <summary>A range of a buffer bound to a bind group (<c>GPUBufferBinding</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpubufferbinding"/>
[IdlInterface("GPUBufferBinding", "https://gpuweb.github.io/gpuweb/#dictdef-gpubufferbinding")]
public sealed class GpuBufferBinding
{
    /// <summary>Gets the buffer.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferbinding-buffer"/>
    [IdlMember("buffer", "https://gpuweb.github.io/gpuweb/#dom-gpubufferbinding-buffer")]
    public required GpuBuffer Buffer { get; init; }

    /// <summary>Gets the offset.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferbinding-offset"/>
    [IdlMember("offset", "https://gpuweb.github.io/gpuweb/#dom-gpubufferbinding-offset")]
    public ulong Offset { get; init; } = 0;

    /// <summary>Gets the size, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferbinding-size"/>
    [IdlMember("size", "https://gpuweb.github.io/gpuweb/#dom-gpubufferbinding-size")]
    public ulong? Size { get; init; }
}

/// <summary>The descriptor of a pipeline layout (<c>GPUPipelineLayoutDescriptor</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpupipelinelayoutdescriptor"/>
[IdlInterface("GPUPipelineLayoutDescriptor", "https://gpuweb.github.io/gpuweb/#dictdef-gpupipelinelayoutdescriptor")]
public sealed class GpuPipelineLayoutDescriptor : GpuObjectDescriptorBase
{
    /// <summary>Gets the bind group layouts.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpupipelinelayoutdescriptor-bindgrouplayouts"/>
    [IdlMember("bindGroupLayouts", "https://gpuweb.github.io/gpuweb/#dom-gpupipelinelayoutdescriptor-bindgrouplayouts")]
    public required IReadOnlyList<GpuBindGroupLayout?> BindGroupLayouts { get; init; }

    /// <summary>Gets the immediate size.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpupipelinelayoutdescriptor-immediatesize"/>
    [IdlMember("immediateSize", "https://gpuweb.github.io/gpuweb/#dom-gpupipelinelayoutdescriptor-immediatesize")]
    public uint ImmediateSize { get; init; } = 0;
}

/// <summary>The descriptor of a shader module (<c>GPUShaderModuleDescriptor</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpushadermoduledescriptor"/>
[IdlInterface("GPUShaderModuleDescriptor", "https://gpuweb.github.io/gpuweb/#dictdef-gpushadermoduledescriptor")]
public sealed class GpuShaderModuleDescriptor : GpuObjectDescriptorBase
{
    /// <summary>Gets the code.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpushadermoduledescriptor-code"/>
    [IdlMember("code", "https://gpuweb.github.io/gpuweb/#dom-gpushadermoduledescriptor-code")]
    public required string Code { get; init; }

    /// <summary>Gets the compilation hints.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpushadermoduledescriptor-compilationhints"/>
    [IdlMember("compilationHints", "https://gpuweb.github.io/gpuweb/#dom-gpushadermoduledescriptor-compilationhints")]
    public IReadOnlyList<GpuShaderModuleCompilationHint> CompilationHints { get; init; } = [];
}

/// <summary>A hint about the use of an entry point of a shader module (<c>GPUShaderModuleCompilationHint</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpushadermodulecompilationhint"/>
[IdlInterface("GPUShaderModuleCompilationHint", "https://gpuweb.github.io/gpuweb/#dictdef-gpushadermodulecompilationhint")]
public sealed class GpuShaderModuleCompilationHint
{
    /// <summary>Gets the entry point.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpushadermodulecompilationhint-entrypoint"/>
    [IdlMember("entryPoint", "https://gpuweb.github.io/gpuweb/#dom-gpushadermodulecompilationhint-entrypoint")]
    public required string EntryPoint { get; init; }

    /// <summary>Gets the layout, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpushadermodulecompilationhint-layout"/>
    [IdlMember("layout", "https://gpuweb.github.io/gpuweb/#dom-gpushadermodulecompilationhint-layout")]
    public GpuPipelineLayoutOrAutoLayoutMode? Layout { get; init; }
}

/// <summary>The base of the descriptors of the pipelines (<c>GPUPipelineDescriptorBase</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpupipelinedescriptorbase"/>
[IdlInterface("GPUPipelineDescriptorBase", "https://gpuweb.github.io/gpuweb/#dictdef-gpupipelinedescriptorbase")]
public class GpuPipelineDescriptorBase : GpuObjectDescriptorBase
{
    /// <summary>Gets the layout.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpupipelinedescriptorbase-layout"/>
    [IdlMember("layout", "https://gpuweb.github.io/gpuweb/#dom-gpupipelinedescriptorbase-layout")]
    public required GpuPipelineLayoutOrAutoLayoutMode Layout { get; init; }
}

/// <summary>A programmable stage of a pipeline: an entry point of a shader module (<c>GPUProgrammableStage</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpuprogrammablestage"/>
[IdlInterface("GPUProgrammableStage", "https://gpuweb.github.io/gpuweb/#gpuprogrammablestage")]
public class GpuProgrammableStage
{
    /// <summary>Gets the module.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuprogrammablestage-module"/>
    [IdlMember("module", "https://gpuweb.github.io/gpuweb/#dom-gpuprogrammablestage-module")]
    public required GpuShaderModule Module { get; init; }

    /// <summary>Gets the entry point, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuprogrammablestage-entrypoint"/>
    [IdlMember("entryPoint", "https://gpuweb.github.io/gpuweb/#dom-gpuprogrammablestage-entrypoint")]
    public string? EntryPoint { get; init; }

    /// <summary>Gets the constants.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuprogrammablestage-constants"/>
    [IdlMember("constants", "https://gpuweb.github.io/gpuweb/#dom-gpuprogrammablestage-constants")]
    public IReadOnlyList<KeyValuePair<string, double>> Constants { get; init; } = [];
}

/// <summary>The descriptor of a compute pipeline (<c>GPUComputePipelineDescriptor</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpucomputepipelinedescriptor"/>
[IdlInterface("GPUComputePipelineDescriptor", "https://gpuweb.github.io/gpuweb/#dictdef-gpucomputepipelinedescriptor")]
public sealed class GpuComputePipelineDescriptor : GpuPipelineDescriptorBase
{
    /// <summary>Gets the compute.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucomputepipelinedescriptor-compute"/>
    [IdlMember("compute", "https://gpuweb.github.io/gpuweb/#dom-gpucomputepipelinedescriptor-compute")]
    public required GpuProgrammableStage Compute { get; init; }
}

/// <summary>The descriptor of a render pipeline (<c>GPURenderPipelineDescriptor</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpurenderpipelinedescriptor"/>
[IdlInterface("GPURenderPipelineDescriptor", "https://gpuweb.github.io/gpuweb/#dictdef-gpurenderpipelinedescriptor")]
public sealed class GpuRenderPipelineDescriptor : GpuPipelineDescriptorBase
{
    /// <summary>Gets the vertex.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpipelinedescriptor-vertex"/>
    [IdlMember("vertex", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpipelinedescriptor-vertex")]
    public required GpuVertexState Vertex { get; init; }

    /// <summary>Gets the primitive.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpipelinedescriptor-primitive"/>
    [IdlMember("primitive", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpipelinedescriptor-primitive")]
    public GpuPrimitiveState Primitive { get; init; } = new();

    /// <summary>Gets the depth stencil, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpipelinedescriptor-depthstencil"/>
    [IdlMember("depthStencil", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpipelinedescriptor-depthstencil")]
    public GpuDepthStencilState? DepthStencil { get; init; }

    /// <summary>Gets the multisample.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpipelinedescriptor-multisample"/>
    [IdlMember("multisample", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpipelinedescriptor-multisample")]
    public GpuMultisampleState Multisample { get; init; } = new();

    /// <summary>Gets the fragment, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpipelinedescriptor-fragment"/>
    [IdlMember("fragment", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpipelinedescriptor-fragment")]
    public GpuFragmentState? Fragment { get; init; }
}

/// <summary>The primitive assembly and rasterization state of a render pipeline (<c>GPUPrimitiveState</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpuprimitivestate"/>
[IdlInterface("GPUPrimitiveState", "https://gpuweb.github.io/gpuweb/#dictdef-gpuprimitivestate")]
public sealed class GpuPrimitiveState
{
    /// <summary>Gets the topology.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuprimitivestate-topology"/>
    [IdlMember("topology", "https://gpuweb.github.io/gpuweb/#dom-gpuprimitivestate-topology")]
    public GpuPrimitiveTopology Topology { get; init; } = GpuPrimitiveTopology.TriangleList;

    /// <summary>Gets the strip index format, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuprimitivestate-stripindexformat"/>
    [IdlMember("stripIndexFormat", "https://gpuweb.github.io/gpuweb/#dom-gpuprimitivestate-stripindexformat")]
    public GpuIndexFormat? StripIndexFormat { get; init; }

    /// <summary>Gets the front face.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuprimitivestate-frontface"/>
    [IdlMember("frontFace", "https://gpuweb.github.io/gpuweb/#dom-gpuprimitivestate-frontface")]
    public GpuFrontFace FrontFace { get; init; } = GpuFrontFace.Ccw;

    /// <summary>Gets the cull mode.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuprimitivestate-cullmode"/>
    [IdlMember("cullMode", "https://gpuweb.github.io/gpuweb/#dom-gpuprimitivestate-cullmode")]
    public GpuCullMode CullMode { get; init; } = GpuCullMode.None;

    /// <summary>Gets the unclipped depth.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuprimitivestate-unclippeddepth"/>
    [IdlMember("unclippedDepth", "https://gpuweb.github.io/gpuweb/#dom-gpuprimitivestate-unclippeddepth")]
    public bool UnclippedDepth { get; init; } = false;
}

/// <summary>The multisampling state of a render pipeline (<c>GPUMultisampleState</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpumultisamplestate"/>
[IdlInterface("GPUMultisampleState", "https://gpuweb.github.io/gpuweb/#dictdef-gpumultisamplestate")]
public sealed class GpuMultisampleState
{
    /// <summary>Gets the count.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpumultisamplestate-count"/>
    [IdlMember("count", "https://gpuweb.github.io/gpuweb/#dom-gpumultisamplestate-count")]
    public uint Count { get; init; } = 1;

    /// <summary>Gets the mask.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpumultisamplestate-mask"/>
    [IdlMember("mask", "https://gpuweb.github.io/gpuweb/#dom-gpumultisamplestate-mask")]
    public uint Mask { get; init; } = 0xFFFFFFFF;

    /// <summary>Gets the alpha to coverage enabled.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpumultisamplestate-alphatocoverageenabled"/>
    [IdlMember("alphaToCoverageEnabled", "https://gpuweb.github.io/gpuweb/#dom-gpumultisamplestate-alphatocoverageenabled")]
    public bool AlphaToCoverageEnabled { get; init; } = false;
}

/// <summary>The fragment stage of a render pipeline (<c>GPUFragmentState</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpufragmentstate"/>
[IdlInterface("GPUFragmentState", "https://gpuweb.github.io/gpuweb/#dictdef-gpufragmentstate")]
public sealed class GpuFragmentState : GpuProgrammableStage
{
    /// <summary>Gets the targets.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpufragmentstate-targets"/>
    [IdlMember("targets", "https://gpuweb.github.io/gpuweb/#dom-gpufragmentstate-targets")]
    public required IReadOnlyList<GpuColorTargetState?> Targets { get; init; }
}

/// <summary>A color target of a render pipeline (<c>GPUColorTargetState</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpucolortargetstate"/>
[IdlInterface("GPUColorTargetState", "https://gpuweb.github.io/gpuweb/#dictdef-gpucolortargetstate")]
public sealed class GpuColorTargetState
{
    /// <summary>Gets the format.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucolortargetstate-format"/>
    [IdlMember("format", "https://gpuweb.github.io/gpuweb/#dom-gpucolortargetstate-format")]
    public required GpuTextureFormat Format { get; init; }

    /// <summary>Gets the blend, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucolortargetstate-blend"/>
    [IdlMember("blend", "https://gpuweb.github.io/gpuweb/#dom-gpucolortargetstate-blend")]
    public GpuBlendState? Blend { get; init; }

    /// <summary>Gets the write mask.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucolortargetstate-writemask"/>
    [IdlMember("writeMask", "https://gpuweb.github.io/gpuweb/#dom-gpucolortargetstate-writemask")]
    public uint WriteMask { get; init; } = 0xF;
}

/// <summary>The blending of a color target (<c>GPUBlendState</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpublendstate"/>
[IdlInterface("GPUBlendState", "https://gpuweb.github.io/gpuweb/#dictdef-gpublendstate")]
public sealed class GpuBlendState
{
    /// <summary>Gets the color.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendstate-color"/>
    [IdlMember("color", "https://gpuweb.github.io/gpuweb/#dom-gpublendstate-color")]
    public required GpuBlendComponent Color { get; init; }

    /// <summary>Gets the alpha.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendstate-alpha"/>
    [IdlMember("alpha", "https://gpuweb.github.io/gpuweb/#dom-gpublendstate-alpha")]
    public required GpuBlendComponent Alpha { get; init; }
}

/// <summary>The blend equation of the color or the alpha channel (<c>GPUBlendComponent</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpublendcomponent"/>
[IdlInterface("GPUBlendComponent", "https://gpuweb.github.io/gpuweb/#dictdef-gpublendcomponent")]
public sealed class GpuBlendComponent
{
    /// <summary>Gets the operation.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendcomponent-operation"/>
    [IdlMember("operation", "https://gpuweb.github.io/gpuweb/#dom-gpublendcomponent-operation")]
    public GpuBlendOperation Operation { get; init; } = GpuBlendOperation.Add;

    /// <summary>Gets the src factor.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendcomponent-srcfactor"/>
    [IdlMember("srcFactor", "https://gpuweb.github.io/gpuweb/#dom-gpublendcomponent-srcfactor")]
    public GpuBlendFactor SrcFactor { get; init; } = GpuBlendFactor.One;

    /// <summary>Gets the dst factor.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendcomponent-dstfactor"/>
    [IdlMember("dstFactor", "https://gpuweb.github.io/gpuweb/#dom-gpublendcomponent-dstfactor")]
    public GpuBlendFactor DstFactor { get; init; } = GpuBlendFactor.Zero;
}

/// <summary>The depth and stencil state of a render pipeline (<c>GPUDepthStencilState</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpudepthstencilstate"/>
[IdlInterface("GPUDepthStencilState", "https://gpuweb.github.io/gpuweb/#dictdef-gpudepthstencilstate")]
public sealed class GpuDepthStencilState
{
    /// <summary>Gets the format.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudepthstencilstate-format"/>
    [IdlMember("format", "https://gpuweb.github.io/gpuweb/#dom-gpudepthstencilstate-format")]
    public required GpuTextureFormat Format { get; init; }

    /// <summary>Gets the depth write enabled, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudepthstencilstate-depthwriteenabled"/>
    [IdlMember("depthWriteEnabled", "https://gpuweb.github.io/gpuweb/#dom-gpudepthstencilstate-depthwriteenabled")]
    public bool? DepthWriteEnabled { get; init; }

    /// <summary>Gets the depth compare, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudepthstencilstate-depthcompare"/>
    [IdlMember("depthCompare", "https://gpuweb.github.io/gpuweb/#dom-gpudepthstencilstate-depthcompare")]
    public GpuCompareFunction? DepthCompare { get; init; }

    /// <summary>Gets the stencil front.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudepthstencilstate-stencilfront"/>
    [IdlMember("stencilFront", "https://gpuweb.github.io/gpuweb/#dom-gpudepthstencilstate-stencilfront")]
    public GpuStencilFaceState StencilFront { get; init; } = new();

    /// <summary>Gets the stencil back.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudepthstencilstate-stencilback"/>
    [IdlMember("stencilBack", "https://gpuweb.github.io/gpuweb/#dom-gpudepthstencilstate-stencilback")]
    public GpuStencilFaceState StencilBack { get; init; } = new();

    /// <summary>Gets the stencil read mask.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudepthstencilstate-stencilreadmask"/>
    [IdlMember("stencilReadMask", "https://gpuweb.github.io/gpuweb/#dom-gpudepthstencilstate-stencilreadmask")]
    public uint StencilReadMask { get; init; } = 0xFFFFFFFF;

    /// <summary>Gets the stencil write mask.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudepthstencilstate-stencilwritemask"/>
    [IdlMember("stencilWriteMask", "https://gpuweb.github.io/gpuweb/#dom-gpudepthstencilstate-stencilwritemask")]
    public uint StencilWriteMask { get; init; } = 0xFFFFFFFF;

    /// <summary>Gets the depth bias.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudepthstencilstate-depthbias"/>
    [IdlMember("depthBias", "https://gpuweb.github.io/gpuweb/#dom-gpudepthstencilstate-depthbias")]
    public int DepthBias { get; init; } = 0;

    /// <summary>Gets the depth bias slope scale.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudepthstencilstate-depthbiasslopescale"/>
    [IdlMember("depthBiasSlopeScale", "https://gpuweb.github.io/gpuweb/#dom-gpudepthstencilstate-depthbiasslopescale")]
    public float DepthBiasSlopeScale { get; init; } = 0;

    /// <summary>Gets the depth bias clamp.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudepthstencilstate-depthbiasclamp"/>
    [IdlMember("depthBiasClamp", "https://gpuweb.github.io/gpuweb/#dom-gpudepthstencilstate-depthbiasclamp")]
    public float DepthBiasClamp { get; init; } = 0;
}

/// <summary>The stencil test of a face (<c>GPUStencilFaceState</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpustencilfacestate"/>
[IdlInterface("GPUStencilFaceState", "https://gpuweb.github.io/gpuweb/#dictdef-gpustencilfacestate")]
public sealed class GpuStencilFaceState
{
    /// <summary>Gets the compare.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpustencilfacestate-compare"/>
    [IdlMember("compare", "https://gpuweb.github.io/gpuweb/#dom-gpustencilfacestate-compare")]
    public GpuCompareFunction Compare { get; init; } = GpuCompareFunction.Always;

    /// <summary>Gets the fail op.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpustencilfacestate-failop"/>
    [IdlMember("failOp", "https://gpuweb.github.io/gpuweb/#dom-gpustencilfacestate-failop")]
    public GpuStencilOperation FailOp { get; init; } = GpuStencilOperation.Keep;

    /// <summary>Gets the depth fail op.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpustencilfacestate-depthfailop"/>
    [IdlMember("depthFailOp", "https://gpuweb.github.io/gpuweb/#dom-gpustencilfacestate-depthfailop")]
    public GpuStencilOperation DepthFailOp { get; init; } = GpuStencilOperation.Keep;

    /// <summary>Gets the pass op.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpustencilfacestate-passop"/>
    [IdlMember("passOp", "https://gpuweb.github.io/gpuweb/#dom-gpustencilfacestate-passop")]
    public GpuStencilOperation PassOp { get; init; } = GpuStencilOperation.Keep;
}

/// <summary>The vertex stage of a render pipeline (<c>GPUVertexState</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpuvertexstate"/>
[IdlInterface("GPUVertexState", "https://gpuweb.github.io/gpuweb/#dictdef-gpuvertexstate")]
public sealed class GpuVertexState : GpuProgrammableStage
{
    /// <summary>Gets the buffers.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexstate-buffers"/>
    [IdlMember("buffers", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexstate-buffers")]
    public IReadOnlyList<GpuVertexBufferLayout?> Buffers { get; init; } = [];
}

/// <summary>The layout of a vertex buffer (<c>GPUVertexBufferLayout</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpuvertexbufferlayout"/>
[IdlInterface("GPUVertexBufferLayout", "https://gpuweb.github.io/gpuweb/#dictdef-gpuvertexbufferlayout")]
public sealed class GpuVertexBufferLayout
{
    /// <summary>Gets the array stride.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexbufferlayout-arraystride"/>
    [IdlMember("arrayStride", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexbufferlayout-arraystride")]
    public required ulong ArrayStride { get; init; }

    /// <summary>Gets the step mode.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexbufferlayout-stepmode"/>
    [IdlMember("stepMode", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexbufferlayout-stepmode")]
    public GpuVertexStepMode StepMode { get; init; } = GpuVertexStepMode.Vertex;

    /// <summary>Gets the attributes.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexbufferlayout-attributes"/>
    [IdlMember("attributes", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexbufferlayout-attributes")]
    public required IReadOnlyList<GpuVertexAttribute> Attributes { get; init; }
}

/// <summary>An attribute of a vertex buffer (<c>GPUVertexAttribute</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpuvertexattribute"/>
[IdlInterface("GPUVertexAttribute", "https://gpuweb.github.io/gpuweb/#dictdef-gpuvertexattribute")]
public sealed class GpuVertexAttribute
{
    /// <summary>Gets the format.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexattribute-format"/>
    [IdlMember("format", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexattribute-format")]
    public required GpuVertexFormat Format { get; init; }

    /// <summary>Gets the offset.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexattribute-offset"/>
    [IdlMember("offset", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexattribute-offset")]
    public required ulong Offset { get; init; }

    /// <summary>Gets the shader location.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexattribute-shaderlocation"/>
    [IdlMember("shaderLocation", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexattribute-shaderlocation")]
    public required uint ShaderLocation { get; init; }
}

/// <summary>The layout of the texels in a buffer or in memory (<c>GPUTexelCopyBufferLayout</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gputexelcopybufferlayout"/>
[IdlInterface("GPUTexelCopyBufferLayout", "https://gpuweb.github.io/gpuweb/#gputexelcopybufferlayout")]
public class GpuTexelCopyBufferLayout
{
    /// <summary>Gets the offset.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexelcopybufferlayout-offset"/>
    [IdlMember("offset", "https://gpuweb.github.io/gpuweb/#dom-gputexelcopybufferlayout-offset")]
    public ulong Offset { get; init; } = 0;

    /// <summary>Gets the bytes per row, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexelcopybufferlayout-bytesperrow"/>
    [IdlMember("bytesPerRow", "https://gpuweb.github.io/gpuweb/#dom-gputexelcopybufferlayout-bytesperrow")]
    public uint? BytesPerRow { get; init; }

    /// <summary>Gets the rows per image, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexelcopybufferlayout-rowsperimage"/>
    [IdlMember("rowsPerImage", "https://gpuweb.github.io/gpuweb/#dom-gputexelcopybufferlayout-rowsperimage")]
    public uint? RowsPerImage { get; init; }
}

/// <summary>The buffer of a texel copy (<c>GPUTexelCopyBufferInfo</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gputexelcopybufferinfo"/>
[IdlInterface("GPUTexelCopyBufferInfo", "https://gpuweb.github.io/gpuweb/#gputexelcopybufferinfo")]
public sealed class GpuTexelCopyBufferInfo : GpuTexelCopyBufferLayout
{
    /// <summary>Gets the buffer.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexelcopybufferinfo-buffer"/>
    [IdlMember("buffer", "https://gpuweb.github.io/gpuweb/#dom-gputexelcopybufferinfo-buffer")]
    public required GpuBuffer Buffer { get; init; }
}

/// <summary>The texture of a texel copy (<c>GPUTexelCopyTextureInfo</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gputexelcopytextureinfo"/>
[IdlInterface("GPUTexelCopyTextureInfo", "https://gpuweb.github.io/gpuweb/#gputexelcopytextureinfo")]
public class GpuTexelCopyTextureInfo
{
    /// <summary>Gets the texture.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexelcopytextureinfo-texture"/>
    [IdlMember("texture", "https://gpuweb.github.io/gpuweb/#dom-gputexelcopytextureinfo-texture")]
    public required GpuTexture Texture { get; init; }

    /// <summary>Gets the mip level.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexelcopytextureinfo-miplevel"/>
    [IdlMember("mipLevel", "https://gpuweb.github.io/gpuweb/#dom-gputexelcopytextureinfo-miplevel")]
    public uint MipLevel { get; init; } = 0;

    /// <summary>Gets the origin, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexelcopytextureinfo-origin"/>
    [IdlMember("origin", "https://gpuweb.github.io/gpuweb/#dom-gputexelcopytextureinfo-origin")]
    public GpuOrigin3D? Origin { get; init; }

    /// <summary>Gets the aspect.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexelcopytextureinfo-aspect"/>
    [IdlMember("aspect", "https://gpuweb.github.io/gpuweb/#dom-gputexelcopytextureinfo-aspect")]
    public GpuTextureAspect Aspect { get; init; } = GpuTextureAspect.All;
}

/// <summary>The destination of <c>GPUQueue.copyExternalImageToTexture()</c> (<c>GPUCopyExternalImageDestInfo</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpucopyexternalimagedestinfo"/>
[IdlInterface("GPUCopyExternalImageDestInfo", "https://gpuweb.github.io/gpuweb/#gpucopyexternalimagedestinfo")]
public sealed class GpuCopyExternalImageDestInfo : GpuTexelCopyTextureInfo
{
    /// <summary>Gets the color space.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucopyexternalimagedestinfo-colorspace"/>
    [IdlMember("colorSpace", "https://gpuweb.github.io/gpuweb/#dom-gpucopyexternalimagedestinfo-colorspace")]
    public PredefinedColorSpace ColorSpace { get; init; } = PredefinedColorSpace.Srgb;

    /// <summary>Gets the premultiplied alpha.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucopyexternalimagedestinfo-premultipliedalpha"/>
    [IdlMember("premultipliedAlpha", "https://gpuweb.github.io/gpuweb/#dom-gpucopyexternalimagedestinfo-premultipliedalpha")]
    public bool PremultipliedAlpha { get; init; } = false;
}

/// <summary>The source of <c>GPUQueue.copyExternalImageToTexture()</c> (<c>GPUCopyExternalImageSourceInfo</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpucopyexternalimagesourceinfo"/>
[IdlInterface("GPUCopyExternalImageSourceInfo", "https://gpuweb.github.io/gpuweb/#gpucopyexternalimagesourceinfo")]
public sealed class GpuCopyExternalImageSourceInfo
{
    /// <summary>Gets the source.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucopyexternalimagesourceinfo-source"/>
    [IdlMember("source", "https://gpuweb.github.io/gpuweb/#dom-gpucopyexternalimagesourceinfo-source")]
    public required GpuCopyExternalImageSource Source { get; init; }

    /// <summary>Gets the origin, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucopyexternalimagesourceinfo-origin"/>
    [IdlMember("origin", "https://gpuweb.github.io/gpuweb/#dom-gpucopyexternalimagesourceinfo-origin")]
    public GpuOrigin2D? Origin { get; init; }

    /// <summary>Gets the flip y.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucopyexternalimagesourceinfo-flipy"/>
    [IdlMember("flipY", "https://gpuweb.github.io/gpuweb/#dom-gpucopyexternalimagesourceinfo-flipy")]
    public bool FlipY { get; init; } = false;
}

/// <summary>The descriptor of a command buffer (<c>GPUCommandBufferDescriptor</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpucommandbufferdescriptor"/>
[IdlInterface("GPUCommandBufferDescriptor", "https://gpuweb.github.io/gpuweb/#dictdef-gpucommandbufferdescriptor")]
public sealed class GpuCommandBufferDescriptor : GpuObjectDescriptorBase
{
}

/// <summary>The descriptor of a command encoder (<c>GPUCommandEncoderDescriptor</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpucommandencoderdescriptor"/>
[IdlInterface("GPUCommandEncoderDescriptor", "https://gpuweb.github.io/gpuweb/#dictdef-gpucommandencoderdescriptor")]
public sealed class GpuCommandEncoderDescriptor : GpuObjectDescriptorBase
{
}

/// <summary>The timestamps written by a compute pass (<c>GPUComputePassTimestampWrites</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpucomputepasstimestampwrites"/>
[IdlInterface("GPUComputePassTimestampWrites", "https://gpuweb.github.io/gpuweb/#dictdef-gpucomputepasstimestampwrites")]
public sealed class GpuComputePassTimestampWrites
{
    /// <summary>Gets the query set.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucomputepasstimestampwrites-queryset"/>
    [IdlMember("querySet", "https://gpuweb.github.io/gpuweb/#dom-gpucomputepasstimestampwrites-queryset")]
    public required GpuQuerySet QuerySet { get; init; }

    /// <summary>Gets the beginning of pass write index, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucomputepasstimestampwrites-beginningofpasswriteindex"/>
    [IdlMember("beginningOfPassWriteIndex", "https://gpuweb.github.io/gpuweb/#dom-gpucomputepasstimestampwrites-beginningofpasswriteindex")]
    public uint? BeginningOfPassWriteIndex { get; init; }

    /// <summary>Gets the end of pass write index, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucomputepasstimestampwrites-endofpasswriteindex"/>
    [IdlMember("endOfPassWriteIndex", "https://gpuweb.github.io/gpuweb/#dom-gpucomputepasstimestampwrites-endofpasswriteindex")]
    public uint? EndOfPassWriteIndex { get; init; }
}

/// <summary>The descriptor of a compute pass (<c>GPUComputePassDescriptor</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpucomputepassdescriptor"/>
[IdlInterface("GPUComputePassDescriptor", "https://gpuweb.github.io/gpuweb/#dictdef-gpucomputepassdescriptor")]
public sealed class GpuComputePassDescriptor : GpuObjectDescriptorBase
{
    /// <summary>Gets the timestamp writes, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucomputepassdescriptor-timestampwrites"/>
    [IdlMember("timestampWrites", "https://gpuweb.github.io/gpuweb/#dom-gpucomputepassdescriptor-timestampwrites")]
    public GpuComputePassTimestampWrites? TimestampWrites { get; init; }
}

/// <summary>The timestamps written by a render pass (<c>GPURenderPassTimestampWrites</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpurenderpasstimestampwrites"/>
[IdlInterface("GPURenderPassTimestampWrites", "https://gpuweb.github.io/gpuweb/#dictdef-gpurenderpasstimestampwrites")]
public sealed class GpuRenderPassTimestampWrites
{
    /// <summary>Gets the query set.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpasstimestampwrites-queryset"/>
    [IdlMember("querySet", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpasstimestampwrites-queryset")]
    public required GpuQuerySet QuerySet { get; init; }

    /// <summary>Gets the beginning of pass write index, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpasstimestampwrites-beginningofpasswriteindex"/>
    [IdlMember("beginningOfPassWriteIndex", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpasstimestampwrites-beginningofpasswriteindex")]
    public uint? BeginningOfPassWriteIndex { get; init; }

    /// <summary>Gets the end of pass write index, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpasstimestampwrites-endofpasswriteindex"/>
    [IdlMember("endOfPassWriteIndex", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpasstimestampwrites-endofpasswriteindex")]
    public uint? EndOfPassWriteIndex { get; init; }
}

/// <summary>The descriptor of a render pass (<c>GPURenderPassDescriptor</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpurenderpassdescriptor"/>
[IdlInterface("GPURenderPassDescriptor", "https://gpuweb.github.io/gpuweb/#dictdef-gpurenderpassdescriptor")]
public sealed class GpuRenderPassDescriptor : GpuObjectDescriptorBase
{
    /// <summary>Gets the color attachments.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdescriptor-colorattachments"/>
    [IdlMember("colorAttachments", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdescriptor-colorattachments")]
    public required IReadOnlyList<GpuRenderPassColorAttachment?> ColorAttachments { get; init; }

    /// <summary>Gets the depth stencil attachment, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdescriptor-depthstencilattachment"/>
    [IdlMember("depthStencilAttachment", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdescriptor-depthstencilattachment")]
    public GpuRenderPassDepthStencilAttachment? DepthStencilAttachment { get; init; }

    /// <summary>Gets the occlusion query set, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdescriptor-occlusionqueryset"/>
    [IdlMember("occlusionQuerySet", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdescriptor-occlusionqueryset")]
    public GpuQuerySet? OcclusionQuerySet { get; init; }

    /// <summary>Gets the timestamp writes, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdescriptor-timestampwrites"/>
    [IdlMember("timestampWrites", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdescriptor-timestampwrites")]
    public GpuRenderPassTimestampWrites? TimestampWrites { get; init; }

    /// <summary>Gets the max draw count.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdescriptor-maxdrawcount"/>
    [IdlMember("maxDrawCount", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdescriptor-maxdrawcount")]
    public ulong MaxDrawCount { get; init; } = 50000000;
}

/// <summary>A color attachment of a render pass (<c>GPURenderPassColorAttachment</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpurenderpasscolorattachment"/>
[IdlInterface("GPURenderPassColorAttachment", "https://gpuweb.github.io/gpuweb/#dictdef-gpurenderpasscolorattachment")]
public sealed class GpuRenderPassColorAttachment
{
    /// <summary>Gets the view.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpasscolorattachment-view"/>
    [IdlMember("view", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpasscolorattachment-view")]
    public required GpuTextureOrTextureView View { get; init; }

    /// <summary>Gets the depth slice, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpasscolorattachment-depthslice"/>
    [IdlMember("depthSlice", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpasscolorattachment-depthslice")]
    public uint? DepthSlice { get; init; }

    /// <summary>Gets the resolve target, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpasscolorattachment-resolvetarget"/>
    [IdlMember("resolveTarget", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpasscolorattachment-resolvetarget")]
    public GpuTextureOrTextureView? ResolveTarget { get; init; }

    /// <summary>Gets the clear value, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpasscolorattachment-clearvalue"/>
    [IdlMember("clearValue", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpasscolorattachment-clearvalue")]
    public GpuColor? ClearValue { get; init; }

    /// <summary>Gets the load op.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpasscolorattachment-loadop"/>
    [IdlMember("loadOp", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpasscolorattachment-loadop")]
    public required GpuLoadOp LoadOp { get; init; }

    /// <summary>Gets the store op.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpasscolorattachment-storeop"/>
    [IdlMember("storeOp", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpasscolorattachment-storeop")]
    public required GpuStoreOp StoreOp { get; init; }
}

/// <summary>The depth/stencil attachment of a render pass (<c>GPURenderPassDepthStencilAttachment</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpurenderpassdepthstencilattachment"/>
[IdlInterface("GPURenderPassDepthStencilAttachment", "https://gpuweb.github.io/gpuweb/#dictdef-gpurenderpassdepthstencilattachment")]
public sealed class GpuRenderPassDepthStencilAttachment
{
    /// <summary>Gets the view.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdepthstencilattachment-view"/>
    [IdlMember("view", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdepthstencilattachment-view")]
    public required GpuTextureOrTextureView View { get; init; }

    /// <summary>Gets the depth clear value, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdepthstencilattachment-depthclearvalue"/>
    [IdlMember("depthClearValue", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdepthstencilattachment-depthclearvalue")]
    public float? DepthClearValue { get; init; }

    /// <summary>Gets the depth load op, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdepthstencilattachment-depthloadop"/>
    [IdlMember("depthLoadOp", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdepthstencilattachment-depthloadop")]
    public GpuLoadOp? DepthLoadOp { get; init; }

    /// <summary>Gets the depth store op, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdepthstencilattachment-depthstoreop"/>
    [IdlMember("depthStoreOp", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdepthstencilattachment-depthstoreop")]
    public GpuStoreOp? DepthStoreOp { get; init; }

    /// <summary>Gets the depth read only.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdepthstencilattachment-depthreadonly"/>
    [IdlMember("depthReadOnly", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdepthstencilattachment-depthreadonly")]
    public bool DepthReadOnly { get; init; } = false;

    /// <summary>Gets the stencil clear value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdepthstencilattachment-stencilclearvalue"/>
    [IdlMember("stencilClearValue", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdepthstencilattachment-stencilclearvalue")]
    public uint StencilClearValue { get; init; } = 0;

    /// <summary>Gets the stencil load op, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdepthstencilattachment-stencilloadop"/>
    [IdlMember("stencilLoadOp", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdepthstencilattachment-stencilloadop")]
    public GpuLoadOp? StencilLoadOp { get; init; }

    /// <summary>Gets the stencil store op, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdepthstencilattachment-stencilstoreop"/>
    [IdlMember("stencilStoreOp", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdepthstencilattachment-stencilstoreop")]
    public GpuStoreOp? StencilStoreOp { get; init; }

    /// <summary>Gets the stencil read only.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdepthstencilattachment-stencilreadonly"/>
    [IdlMember("stencilReadOnly", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassdepthstencilattachment-stencilreadonly")]
    public bool StencilReadOnly { get; init; } = false;
}

/// <summary>The formats of the attachments of a render pass (<c>GPURenderPassLayout</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpurenderpasslayout"/>
[IdlInterface("GPURenderPassLayout", "https://gpuweb.github.io/gpuweb/#dictdef-gpurenderpasslayout")]
public class GpuRenderPassLayout : GpuObjectDescriptorBase
{
    /// <summary>Gets the color formats.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpasslayout-colorformats"/>
    [IdlMember("colorFormats", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpasslayout-colorformats")]
    public required IReadOnlyList<GpuTextureFormat?> ColorFormats { get; init; }

    /// <summary>Gets the depth stencil format, or null when it is not present.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpasslayout-depthstencilformat"/>
    [IdlMember("depthStencilFormat", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpasslayout-depthstencilformat")]
    public GpuTextureFormat? DepthStencilFormat { get; init; }

    /// <summary>Gets the sample count.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpasslayout-samplecount"/>
    [IdlMember("sampleCount", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpasslayout-samplecount")]
    public uint SampleCount { get; init; } = 1;
}

/// <summary>The descriptor of a render bundle (<c>GPURenderBundleDescriptor</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpurenderbundledescriptor"/>
[IdlInterface("GPURenderBundleDescriptor", "https://gpuweb.github.io/gpuweb/#dictdef-gpurenderbundledescriptor")]
public sealed class GpuRenderBundleDescriptor : GpuObjectDescriptorBase
{
}

/// <summary>The descriptor of a render bundle encoder (<c>GPURenderBundleEncoderDescriptor</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpurenderbundleencoderdescriptor"/>
[IdlInterface("GPURenderBundleEncoderDescriptor", "https://gpuweb.github.io/gpuweb/#dictdef-gpurenderbundleencoderdescriptor")]
public sealed class GpuRenderBundleEncoderDescriptor : GpuRenderPassLayout
{
    /// <summary>Gets the depth read only.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderbundleencoderdescriptor-depthreadonly"/>
    [IdlMember("depthReadOnly", "https://gpuweb.github.io/gpuweb/#dom-gpurenderbundleencoderdescriptor-depthreadonly")]
    public bool DepthReadOnly { get; init; } = false;

    /// <summary>Gets the stencil read only.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderbundleencoderdescriptor-stencilreadonly"/>
    [IdlMember("stencilReadOnly", "https://gpuweb.github.io/gpuweb/#dom-gpurenderbundleencoderdescriptor-stencilreadonly")]
    public bool StencilReadOnly { get; init; } = false;
}

/// <summary>The descriptor of a queue (<c>GPUQueueDescriptor</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpuqueuedescriptor"/>
[IdlInterface("GPUQueueDescriptor", "https://gpuweb.github.io/gpuweb/#gpuqueuedescriptor")]
public sealed class GpuQueueDescriptor : GpuObjectDescriptorBase
{
}

/// <summary>The descriptor of a query set (<c>GPUQuerySetDescriptor</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpuquerysetdescriptor"/>
[IdlInterface("GPUQuerySetDescriptor", "https://gpuweb.github.io/gpuweb/#dictdef-gpuquerysetdescriptor")]
public sealed class GpuQuerySetDescriptor : GpuObjectDescriptorBase
{
    /// <summary>Gets the type.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuquerysetdescriptor-type"/>
    [IdlMember("type", "https://gpuweb.github.io/gpuweb/#dom-gpuquerysetdescriptor-type")]
    public required GpuQueryType Type { get; init; }

    /// <summary>Gets the count.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuquerysetdescriptor-count"/>
    [IdlMember("count", "https://gpuweb.github.io/gpuweb/#dom-gpuquerysetdescriptor-count")]
    public required uint Count { get; init; }
}

/// <summary>The configuration of a WebGPU canvas context (<c>GPUCanvasConfiguration</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpucanvasconfiguration"/>
[IdlInterface("GPUCanvasConfiguration", "https://gpuweb.github.io/gpuweb/#dictdef-gpucanvasconfiguration")]
public sealed class GpuCanvasConfiguration
{
    /// <summary>Gets the device.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucanvasconfiguration-device"/>
    [IdlMember("device", "https://gpuweb.github.io/gpuweb/#dom-gpucanvasconfiguration-device")]
    public required GpuDevice Device { get; init; }

    /// <summary>Gets the format.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucanvasconfiguration-format"/>
    [IdlMember("format", "https://gpuweb.github.io/gpuweb/#dom-gpucanvasconfiguration-format")]
    public required GpuTextureFormat Format { get; init; }

    /// <summary>Gets the usage.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucanvasconfiguration-usage"/>
    [IdlMember("usage", "https://gpuweb.github.io/gpuweb/#dom-gpucanvasconfiguration-usage")]
    public uint Usage { get; init; } = 0x10;

    /// <summary>Gets the view formats.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucanvasconfiguration-viewformats"/>
    [IdlMember("viewFormats", "https://gpuweb.github.io/gpuweb/#dom-gpucanvasconfiguration-viewformats")]
    public IReadOnlyList<GpuTextureFormat> ViewFormats { get; init; } = [];

    /// <summary>Gets the color space.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucanvasconfiguration-colorspace"/>
    [IdlMember("colorSpace", "https://gpuweb.github.io/gpuweb/#dom-gpucanvasconfiguration-colorspace")]
    public PredefinedColorSpace ColorSpace { get; init; } = PredefinedColorSpace.Srgb;

    /// <summary>Gets the tone mapping.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucanvasconfiguration-tonemapping"/>
    [IdlMember("toneMapping", "https://gpuweb.github.io/gpuweb/#dom-gpucanvasconfiguration-tonemapping")]
    public CanvasToneMapping ToneMapping { get; init; } = new();

    /// <summary>Gets the alpha mode.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucanvasconfiguration-alphamode"/>
    [IdlMember("alphaMode", "https://gpuweb.github.io/gpuweb/#dom-gpucanvasconfiguration-alphamode")]
    public GpuCanvasAlphaMode AlphaMode { get; init; } = GpuCanvasAlphaMode.Opaque;
}

/// <summary>A color (red, green, blue, alpha) (<c>GPUColorDict</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpucolordict"/>
[IdlInterface("GPUColorDict", "https://gpuweb.github.io/gpuweb/#dictdef-gpucolordict")]
public sealed class GpuColorDict
{
    /// <summary>Gets the r.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucolordict-r"/>
    [IdlMember("r", "https://gpuweb.github.io/gpuweb/#dom-gpucolordict-r")]
    public required double R { get; init; }

    /// <summary>Gets the g.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucolordict-g"/>
    [IdlMember("g", "https://gpuweb.github.io/gpuweb/#dom-gpucolordict-g")]
    public required double G { get; init; }

    /// <summary>Gets the b.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucolordict-b"/>
    [IdlMember("b", "https://gpuweb.github.io/gpuweb/#dom-gpucolordict-b")]
    public required double B { get; init; }

    /// <summary>Gets the a.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucolordict-a"/>
    [IdlMember("a", "https://gpuweb.github.io/gpuweb/#dom-gpucolordict-a")]
    public required double A { get; init; }
}

/// <summary>A 2D origin (<c>GPUOrigin2DDict</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpuorigin2ddict"/>
[IdlInterface("GPUOrigin2DDict", "https://gpuweb.github.io/gpuweb/#dictdef-gpuorigin2ddict")]
public sealed class GpuOrigin2DDict
{
    /// <summary>Gets the x.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuorigin2ddict-x"/>
    [IdlMember("x", "https://gpuweb.github.io/gpuweb/#dom-gpuorigin2ddict-x")]
    public uint X { get; init; } = 0;

    /// <summary>Gets the y.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuorigin2ddict-y"/>
    [IdlMember("y", "https://gpuweb.github.io/gpuweb/#dom-gpuorigin2ddict-y")]
    public uint Y { get; init; } = 0;
}

/// <summary>A 3D origin (<c>GPUOrigin3DDict</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpuorigin3ddict"/>
[IdlInterface("GPUOrigin3DDict", "https://gpuweb.github.io/gpuweb/#dictdef-gpuorigin3ddict")]
public sealed class GpuOrigin3DDict
{
    /// <summary>Gets the x.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuorigin3ddict-x"/>
    [IdlMember("x", "https://gpuweb.github.io/gpuweb/#dom-gpuorigin3ddict-x")]
    public uint X { get; init; } = 0;

    /// <summary>Gets the y.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuorigin3ddict-y"/>
    [IdlMember("y", "https://gpuweb.github.io/gpuweb/#dom-gpuorigin3ddict-y")]
    public uint Y { get; init; } = 0;

    /// <summary>Gets the z.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuorigin3ddict-z"/>
    [IdlMember("z", "https://gpuweb.github.io/gpuweb/#dom-gpuorigin3ddict-z")]
    public uint Z { get; init; } = 0;
}

/// <summary>A 3D extent (<c>GPUExtent3DDict</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpuextent3ddict"/>
[IdlInterface("GPUExtent3DDict", "https://gpuweb.github.io/gpuweb/#dictdef-gpuextent3ddict")]
public sealed class GpuExtent3DDict
{
    /// <summary>Gets the width.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuextent3ddict-width"/>
    [IdlMember("width", "https://gpuweb.github.io/gpuweb/#dom-gpuextent3ddict-width")]
    public required uint Width { get; init; }

    /// <summary>Gets the height.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuextent3ddict-height"/>
    [IdlMember("height", "https://gpuweb.github.io/gpuweb/#dom-gpuextent3ddict-height")]
    public uint Height { get; init; } = 1;

    /// <summary>Gets the depth or array layers.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuextent3ddict-depthorarraylayers"/>
    [IdlMember("depthOrArrayLayers", "https://gpuweb.github.io/gpuweb/#dom-gpuextent3ddict-depthorarraylayers")]
    public uint DepthOrArrayLayers { get; init; } = 1;
}
