#pragma warning disable MA0048 // File name must match type name: the enumerations of WebGPU
#pragma warning disable CA1720 // The names mirror the values of the specification (e.g. GPUIndexFormat "uint16")
namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>An optional capability of an adapter or a device (<c>GPUFeatureName</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpufeaturename"/>
[IdlInterface("GPUFeatureName", "https://gpuweb.github.io/gpuweb/#gpufeaturename")]
public enum GpuFeatureName
{
    /// <summary>The <c>"core-features-and-limits"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#core-features-and-limits"/>
    [IdlMember("core-features-and-limits", "https://gpuweb.github.io/gpuweb/#core-features-and-limits")]
    CoreFeaturesAndLimits,

    /// <summary>The <c>"depth-clip-control"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#depth-clip-control"/>
    [IdlMember("depth-clip-control", "https://gpuweb.github.io/gpuweb/#depth-clip-control")]
    DepthClipControl,

    /// <summary>The <c>"depth32float-stencil8"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#depth32float-stencil8"/>
    [IdlMember("depth32float-stencil8", "https://gpuweb.github.io/gpuweb/#depth32float-stencil8")]
    Depth32floatStencil8,

    /// <summary>The <c>"texture-compression-bc"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#texture-compression-bc"/>
    [IdlMember("texture-compression-bc", "https://gpuweb.github.io/gpuweb/#texture-compression-bc")]
    TextureCompressionBc,

    /// <summary>The <c>"texture-compression-bc-sliced-3d"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#texture-compression-bc-sliced-3d"/>
    [IdlMember("texture-compression-bc-sliced-3d", "https://gpuweb.github.io/gpuweb/#texture-compression-bc-sliced-3d")]
    TextureCompressionBcSliced3d,

    /// <summary>The <c>"texture-compression-etc2"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#texture-compression-etc2"/>
    [IdlMember("texture-compression-etc2", "https://gpuweb.github.io/gpuweb/#texture-compression-etc2")]
    TextureCompressionEtc2,

    /// <summary>The <c>"texture-compression-astc"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#texture-compression-astc"/>
    [IdlMember("texture-compression-astc", "https://gpuweb.github.io/gpuweb/#texture-compression-astc")]
    TextureCompressionAstc,

    /// <summary>The <c>"texture-compression-astc-sliced-3d"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#texture-compression-astc-sliced-3d"/>
    [IdlMember("texture-compression-astc-sliced-3d", "https://gpuweb.github.io/gpuweb/#texture-compression-astc-sliced-3d")]
    TextureCompressionAstcSliced3d,

    /// <summary>The <c>"timestamp-query"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#timestamp-query"/>
    [IdlMember("timestamp-query", "https://gpuweb.github.io/gpuweb/#timestamp-query")]
    TimestampQuery,

    /// <summary>The <c>"indirect-first-instance"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#indirect-first-instance"/>
    [IdlMember("indirect-first-instance", "https://gpuweb.github.io/gpuweb/#indirect-first-instance")]
    IndirectFirstInstance,

    /// <summary>The <c>"shader-f16"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#shader-f16"/>
    [IdlMember("shader-f16", "https://gpuweb.github.io/gpuweb/#shader-f16")]
    ShaderF16,

    /// <summary>The <c>"rg11b10ufloat-renderable"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#rg11b10ufloat-renderable"/>
    [IdlMember("rg11b10ufloat-renderable", "https://gpuweb.github.io/gpuweb/#rg11b10ufloat-renderable")]
    Rg11b10ufloatRenderable,

    /// <summary>The <c>"bgra8unorm-storage"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#bgra8unorm-storage"/>
    [IdlMember("bgra8unorm-storage", "https://gpuweb.github.io/gpuweb/#bgra8unorm-storage")]
    Bgra8unormStorage,

    /// <summary>The <c>"float32-filterable"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#float32-filterable"/>
    [IdlMember("float32-filterable", "https://gpuweb.github.io/gpuweb/#float32-filterable")]
    Float32Filterable,

    /// <summary>The <c>"float32-blendable"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#float32-blendable"/>
    [IdlMember("float32-blendable", "https://gpuweb.github.io/gpuweb/#float32-blendable")]
    Float32Blendable,

    /// <summary>The <c>"clip-distances"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpufeaturename-clip-distances"/>
    [IdlMember("clip-distances", "https://gpuweb.github.io/gpuweb/#dom-gpufeaturename-clip-distances")]
    ClipDistances,

    /// <summary>The <c>"dual-source-blending"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpufeaturename-dual-source-blending"/>
    [IdlMember("dual-source-blending", "https://gpuweb.github.io/gpuweb/#dom-gpufeaturename-dual-source-blending")]
    DualSourceBlending,

    /// <summary>The <c>"subgroups"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#subgroups"/>
    [IdlMember("subgroups", "https://gpuweb.github.io/gpuweb/#subgroups")]
    Subgroups,

    /// <summary>The <c>"texture-formats-tier1"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#texture-formats-tier1"/>
    [IdlMember("texture-formats-tier1", "https://gpuweb.github.io/gpuweb/#texture-formats-tier1")]
    TextureFormatsTier1,

    /// <summary>The <c>"texture-formats-tier2"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#texture-formats-tier2"/>
    [IdlMember("texture-formats-tier2", "https://gpuweb.github.io/gpuweb/#texture-formats-tier2")]
    TextureFormatsTier2,

    /// <summary>The <c>"primitive-index"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpufeaturename-primitive-index"/>
    [IdlMember("primitive-index", "https://gpuweb.github.io/gpuweb/#dom-gpufeaturename-primitive-index")]
    PrimitiveIndex,

    /// <summary>The <c>"texture-component-swizzle"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpufeaturename-texture-component-swizzle"/>
    [IdlMember("texture-component-swizzle", "https://gpuweb.github.io/gpuweb/#dom-gpufeaturename-texture-component-swizzle")]
    TextureComponentSwizzle,

    /// <summary>The <c>"subgroup-size-control"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpufeaturename-subgroup-size-control"/>
    [IdlMember("subgroup-size-control", "https://gpuweb.github.io/gpuweb/#dom-gpufeaturename-subgroup-size-control")]
    SubgroupSizeControl,

    /// <summary>The <c>"texture-compression-unaligned"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpufeaturename-texture-compression-unaligned"/>
    [IdlMember("texture-compression-unaligned", "https://gpuweb.github.io/gpuweb/#dom-gpufeaturename-texture-compression-unaligned")]
    TextureCompressionUnaligned,

    /// <summary>The <c>"atomic-vec2u-min-max"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpufeaturename-atomic-vec2u-min-max"/>
    [IdlMember("atomic-vec2u-min-max", "https://gpuweb.github.io/gpuweb/#dom-gpufeaturename-atomic-vec2u-min-max")]
    AtomicVec2uMinMax,
}

/// <summary>The power preference of an adapter request (<c>GPUPowerPreference</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpupowerpreference"/>
[IdlInterface("GPUPowerPreference", "https://gpuweb.github.io/gpuweb/#enumdef-gpupowerpreference")]
public enum GpuPowerPreference
{
    /// <summary>The <c>"low-power"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpupowerpreference-low-power"/>
    [IdlMember("low-power", "https://gpuweb.github.io/gpuweb/#dom-gpupowerpreference-low-power")]
    LowPower,

    /// <summary>The <c>"high-performance"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpupowerpreference-high-performance"/>
    [IdlMember("high-performance", "https://gpuweb.github.io/gpuweb/#dom-gpupowerpreference-high-performance")]
    HighPerformance,
}

/// <summary>The mapping state of a buffer (<c>GPUBufferMapState</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpubuffermapstate"/>
[IdlInterface("GPUBufferMapState", "https://gpuweb.github.io/gpuweb/#enumdef-gpubuffermapstate")]
public enum GpuBufferMapState
{
    /// <summary>The <c>"unmapped"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubuffermapstate-unmapped"/>
    [IdlMember("unmapped", "https://gpuweb.github.io/gpuweb/#dom-gpubuffermapstate-unmapped")]
    Unmapped,

    /// <summary>The <c>"pending"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubuffermapstate-pending"/>
    [IdlMember("pending", "https://gpuweb.github.io/gpuweb/#dom-gpubuffermapstate-pending")]
    Pending,

    /// <summary>The <c>"mapped"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubuffermapstate-mapped"/>
    [IdlMember("mapped", "https://gpuweb.github.io/gpuweb/#dom-gpubuffermapstate-mapped")]
    Mapped,
}

/// <summary>The dimension of a texture (<c>GPUTextureDimension</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gputexturedimension"/>
[IdlInterface("GPUTextureDimension", "https://gpuweb.github.io/gpuweb/#enumdef-gputexturedimension")]
public enum GpuTextureDimension
{
    /// <summary>The <c>"1d"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexturedimension-1d"/>
    [IdlMember("1d", "https://gpuweb.github.io/gpuweb/#dom-gputexturedimension-1d")]
    OneD,

    /// <summary>The <c>"2d"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexturedimension-2d"/>
    [IdlMember("2d", "https://gpuweb.github.io/gpuweb/#dom-gputexturedimension-2d")]
    TwoD,

    /// <summary>The <c>"3d"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexturedimension-3d"/>
    [IdlMember("3d", "https://gpuweb.github.io/gpuweb/#dom-gputexturedimension-3d")]
    ThreeD,
}

/// <summary>The dimension of a texture view (<c>GPUTextureViewDimension</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gputextureviewdimension"/>
[IdlInterface("GPUTextureViewDimension", "https://gpuweb.github.io/gpuweb/#enumdef-gputextureviewdimension")]
public enum GpuTextureViewDimension
{
    /// <summary>The <c>"1d"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureviewdimension-1d"/>
    [IdlMember("1d", "https://gpuweb.github.io/gpuweb/#dom-gputextureviewdimension-1d")]
    OneD,

    /// <summary>The <c>"2d"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureviewdimension-2d"/>
    [IdlMember("2d", "https://gpuweb.github.io/gpuweb/#dom-gputextureviewdimension-2d")]
    TwoD,

    /// <summary>The <c>"2d-array"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureviewdimension-2d-array"/>
    [IdlMember("2d-array", "https://gpuweb.github.io/gpuweb/#dom-gputextureviewdimension-2d-array")]
    TwoDArray,

    /// <summary>The <c>"cube"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureviewdimension-cube"/>
    [IdlMember("cube", "https://gpuweb.github.io/gpuweb/#dom-gputextureviewdimension-cube")]
    Cube,

    /// <summary>The <c>"cube-array"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureviewdimension-cube-array"/>
    [IdlMember("cube-array", "https://gpuweb.github.io/gpuweb/#dom-gputextureviewdimension-cube-array")]
    CubeArray,

    /// <summary>The <c>"3d"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureviewdimension-3d"/>
    [IdlMember("3d", "https://gpuweb.github.io/gpuweb/#dom-gputextureviewdimension-3d")]
    ThreeD,
}

/// <summary>The aspects of a texture that a view or a copy accesses (<c>GPUTextureAspect</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gputextureaspect"/>
[IdlInterface("GPUTextureAspect", "https://gpuweb.github.io/gpuweb/#enumdef-gputextureaspect")]
public enum GpuTextureAspect
{
    /// <summary>The <c>"all"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureaspect-all"/>
    [IdlMember("all", "https://gpuweb.github.io/gpuweb/#dom-gputextureaspect-all")]
    All,

    /// <summary>The <c>"stencil-only"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureaspect-stencil-only"/>
    [IdlMember("stencil-only", "https://gpuweb.github.io/gpuweb/#dom-gputextureaspect-stencil-only")]
    StencilOnly,

    /// <summary>The <c>"depth-only"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureaspect-depth-only"/>
    [IdlMember("depth-only", "https://gpuweb.github.io/gpuweb/#dom-gputextureaspect-depth-only")]
    DepthOnly,
}

/// <summary>The format of the texels of a texture (<c>GPUTextureFormat</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gputextureformat"/>
[IdlInterface("GPUTextureFormat", "https://gpuweb.github.io/gpuweb/#enumdef-gputextureformat")]
public enum GpuTextureFormat
{
    /// <summary>The <c>"r8unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r8unorm"/>
    [IdlMember("r8unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r8unorm")]
    R8unorm,

    /// <summary>The <c>"r8snorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r8snorm"/>
    [IdlMember("r8snorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r8snorm")]
    R8snorm,

    /// <summary>The <c>"r8uint"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r8uint"/>
    [IdlMember("r8uint", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r8uint")]
    R8uint,

    /// <summary>The <c>"r8sint"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r8sint"/>
    [IdlMember("r8sint", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r8sint")]
    R8sint,

    /// <summary>The <c>"r16unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r16unorm"/>
    [IdlMember("r16unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r16unorm")]
    R16unorm,

    /// <summary>The <c>"r16snorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r16snorm"/>
    [IdlMember("r16snorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r16snorm")]
    R16snorm,

    /// <summary>The <c>"r16uint"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r16uint"/>
    [IdlMember("r16uint", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r16uint")]
    R16uint,

    /// <summary>The <c>"r16sint"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r16sint"/>
    [IdlMember("r16sint", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r16sint")]
    R16sint,

    /// <summary>The <c>"r16float"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r16float"/>
    [IdlMember("r16float", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r16float")]
    R16float,

    /// <summary>The <c>"rg8unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg8unorm"/>
    [IdlMember("rg8unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg8unorm")]
    Rg8unorm,

    /// <summary>The <c>"rg8snorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg8snorm"/>
    [IdlMember("rg8snorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg8snorm")]
    Rg8snorm,

    /// <summary>The <c>"rg8uint"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg8uint"/>
    [IdlMember("rg8uint", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg8uint")]
    Rg8uint,

    /// <summary>The <c>"rg8sint"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg8sint"/>
    [IdlMember("rg8sint", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg8sint")]
    Rg8sint,

    /// <summary>The <c>"r32uint"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r32uint"/>
    [IdlMember("r32uint", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r32uint")]
    R32uint,

    /// <summary>The <c>"r32sint"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r32sint"/>
    [IdlMember("r32sint", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r32sint")]
    R32sint,

    /// <summary>The <c>"r32float"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r32float"/>
    [IdlMember("r32float", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-r32float")]
    R32float,

    /// <summary>The <c>"rg16unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg16unorm"/>
    [IdlMember("rg16unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg16unorm")]
    Rg16unorm,

    /// <summary>The <c>"rg16snorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg16snorm"/>
    [IdlMember("rg16snorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg16snorm")]
    Rg16snorm,

    /// <summary>The <c>"rg16uint"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg16uint"/>
    [IdlMember("rg16uint", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg16uint")]
    Rg16uint,

    /// <summary>The <c>"rg16sint"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg16sint"/>
    [IdlMember("rg16sint", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg16sint")]
    Rg16sint,

    /// <summary>The <c>"rg16float"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg16float"/>
    [IdlMember("rg16float", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg16float")]
    Rg16float,

    /// <summary>The <c>"rgba8unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba8unorm"/>
    [IdlMember("rgba8unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba8unorm")]
    Rgba8unorm,

    /// <summary>The <c>"rgba8unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba8unorm-srgb"/>
    [IdlMember("rgba8unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba8unorm-srgb")]
    Rgba8unormSrgb,

    /// <summary>The <c>"rgba8snorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba8snorm"/>
    [IdlMember("rgba8snorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba8snorm")]
    Rgba8snorm,

    /// <summary>The <c>"rgba8uint"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba8uint"/>
    [IdlMember("rgba8uint", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba8uint")]
    Rgba8uint,

    /// <summary>The <c>"rgba8sint"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba8sint"/>
    [IdlMember("rgba8sint", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba8sint")]
    Rgba8sint,

    /// <summary>The <c>"bgra8unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bgra8unorm"/>
    [IdlMember("bgra8unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bgra8unorm")]
    Bgra8unorm,

    /// <summary>The <c>"bgra8unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bgra8unorm-srgb"/>
    [IdlMember("bgra8unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bgra8unorm-srgb")]
    Bgra8unormSrgb,

    /// <summary>The <c>"rgb9e5ufloat"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgb9e5ufloat"/>
    [IdlMember("rgb9e5ufloat", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgb9e5ufloat")]
    Rgb9e5ufloat,

    /// <summary>The <c>"rgb10a2uint"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgb10a2uint"/>
    [IdlMember("rgb10a2uint", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgb10a2uint")]
    Rgb10a2uint,

    /// <summary>The <c>"rgb10a2unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgb10a2unorm"/>
    [IdlMember("rgb10a2unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgb10a2unorm")]
    Rgb10a2unorm,

    /// <summary>The <c>"rg11b10ufloat"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg11b10ufloat"/>
    [IdlMember("rg11b10ufloat", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg11b10ufloat")]
    Rg11b10ufloat,

    /// <summary>The <c>"rg32uint"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg32uint"/>
    [IdlMember("rg32uint", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg32uint")]
    Rg32uint,

    /// <summary>The <c>"rg32sint"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg32sint"/>
    [IdlMember("rg32sint", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg32sint")]
    Rg32sint,

    /// <summary>The <c>"rg32float"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg32float"/>
    [IdlMember("rg32float", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rg32float")]
    Rg32float,

    /// <summary>The <c>"rgba16unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba16unorm"/>
    [IdlMember("rgba16unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba16unorm")]
    Rgba16unorm,

    /// <summary>The <c>"rgba16snorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba16snorm"/>
    [IdlMember("rgba16snorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba16snorm")]
    Rgba16snorm,

    /// <summary>The <c>"rgba16uint"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba16uint"/>
    [IdlMember("rgba16uint", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba16uint")]
    Rgba16uint,

    /// <summary>The <c>"rgba16sint"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba16sint"/>
    [IdlMember("rgba16sint", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba16sint")]
    Rgba16sint,

    /// <summary>The <c>"rgba16float"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba16float"/>
    [IdlMember("rgba16float", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba16float")]
    Rgba16float,

    /// <summary>The <c>"rgba32uint"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba32uint"/>
    [IdlMember("rgba32uint", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba32uint")]
    Rgba32uint,

    /// <summary>The <c>"rgba32sint"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba32sint"/>
    [IdlMember("rgba32sint", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba32sint")]
    Rgba32sint,

    /// <summary>The <c>"rgba32float"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba32float"/>
    [IdlMember("rgba32float", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-rgba32float")]
    Rgba32float,

    /// <summary>The <c>"stencil8"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-stencil8"/>
    [IdlMember("stencil8", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-stencil8")]
    Stencil8,

    /// <summary>The <c>"depth16unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-depth16unorm"/>
    [IdlMember("depth16unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-depth16unorm")]
    Depth16unorm,

    /// <summary>The <c>"depth24plus"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-depth24plus"/>
    [IdlMember("depth24plus", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-depth24plus")]
    Depth24plus,

    /// <summary>The <c>"depth24plus-stencil8"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-depth24plus-stencil8"/>
    [IdlMember("depth24plus-stencil8", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-depth24plus-stencil8")]
    Depth24plusStencil8,

    /// <summary>The <c>"depth32float"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-depth32float"/>
    [IdlMember("depth32float", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-depth32float")]
    Depth32float,

    /// <summary>The <c>"depth32float-stencil8"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-depth32float-stencil8"/>
    [IdlMember("depth32float-stencil8", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-depth32float-stencil8")]
    Depth32floatStencil8,

    /// <summary>The <c>"bc1-rgba-unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc1-rgba-unorm"/>
    [IdlMember("bc1-rgba-unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc1-rgba-unorm")]
    Bc1RgbaUnorm,

    /// <summary>The <c>"bc1-rgba-unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc1-rgba-unorm-srgb"/>
    [IdlMember("bc1-rgba-unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc1-rgba-unorm-srgb")]
    Bc1RgbaUnormSrgb,

    /// <summary>The <c>"bc2-rgba-unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc2-rgba-unorm"/>
    [IdlMember("bc2-rgba-unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc2-rgba-unorm")]
    Bc2RgbaUnorm,

    /// <summary>The <c>"bc2-rgba-unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc2-rgba-unorm-srgb"/>
    [IdlMember("bc2-rgba-unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc2-rgba-unorm-srgb")]
    Bc2RgbaUnormSrgb,

    /// <summary>The <c>"bc3-rgba-unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc3-rgba-unorm"/>
    [IdlMember("bc3-rgba-unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc3-rgba-unorm")]
    Bc3RgbaUnorm,

    /// <summary>The <c>"bc3-rgba-unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc3-rgba-unorm-srgb"/>
    [IdlMember("bc3-rgba-unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc3-rgba-unorm-srgb")]
    Bc3RgbaUnormSrgb,

    /// <summary>The <c>"bc4-r-unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc4-r-unorm"/>
    [IdlMember("bc4-r-unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc4-r-unorm")]
    Bc4RUnorm,

    /// <summary>The <c>"bc4-r-snorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc4-r-snorm"/>
    [IdlMember("bc4-r-snorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc4-r-snorm")]
    Bc4RSnorm,

    /// <summary>The <c>"bc5-rg-unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc5-rg-unorm"/>
    [IdlMember("bc5-rg-unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc5-rg-unorm")]
    Bc5RgUnorm,

    /// <summary>The <c>"bc5-rg-snorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc5-rg-snorm"/>
    [IdlMember("bc5-rg-snorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc5-rg-snorm")]
    Bc5RgSnorm,

    /// <summary>The <c>"bc6h-rgb-ufloat"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc6h-rgb-ufloat"/>
    [IdlMember("bc6h-rgb-ufloat", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc6h-rgb-ufloat")]
    Bc6hRgbUfloat,

    /// <summary>The <c>"bc6h-rgb-float"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc6h-rgb-float"/>
    [IdlMember("bc6h-rgb-float", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc6h-rgb-float")]
    Bc6hRgbFloat,

    /// <summary>The <c>"bc7-rgba-unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc7-rgba-unorm"/>
    [IdlMember("bc7-rgba-unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc7-rgba-unorm")]
    Bc7RgbaUnorm,

    /// <summary>The <c>"bc7-rgba-unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc7-rgba-unorm-srgb"/>
    [IdlMember("bc7-rgba-unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-bc7-rgba-unorm-srgb")]
    Bc7RgbaUnormSrgb,

    /// <summary>The <c>"etc2-rgb8unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-etc2-rgb8unorm"/>
    [IdlMember("etc2-rgb8unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-etc2-rgb8unorm")]
    Etc2Rgb8unorm,

    /// <summary>The <c>"etc2-rgb8unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-etc2-rgb8unorm-srgb"/>
    [IdlMember("etc2-rgb8unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-etc2-rgb8unorm-srgb")]
    Etc2Rgb8unormSrgb,

    /// <summary>The <c>"etc2-rgb8a1unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-etc2-rgb8a1unorm"/>
    [IdlMember("etc2-rgb8a1unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-etc2-rgb8a1unorm")]
    Etc2Rgb8a1unorm,

    /// <summary>The <c>"etc2-rgb8a1unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-etc2-rgb8a1unorm-srgb"/>
    [IdlMember("etc2-rgb8a1unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-etc2-rgb8a1unorm-srgb")]
    Etc2Rgb8a1unormSrgb,

    /// <summary>The <c>"etc2-rgba8unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-etc2-rgba8unorm"/>
    [IdlMember("etc2-rgba8unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-etc2-rgba8unorm")]
    Etc2Rgba8unorm,

    /// <summary>The <c>"etc2-rgba8unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-etc2-rgba8unorm-srgb"/>
    [IdlMember("etc2-rgba8unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-etc2-rgba8unorm-srgb")]
    Etc2Rgba8unormSrgb,

    /// <summary>The <c>"eac-r11unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-eac-r11unorm"/>
    [IdlMember("eac-r11unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-eac-r11unorm")]
    EacR11unorm,

    /// <summary>The <c>"eac-r11snorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-eac-r11snorm"/>
    [IdlMember("eac-r11snorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-eac-r11snorm")]
    EacR11snorm,

    /// <summary>The <c>"eac-rg11unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-eac-rg11unorm"/>
    [IdlMember("eac-rg11unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-eac-rg11unorm")]
    EacRg11unorm,

    /// <summary>The <c>"eac-rg11snorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-eac-rg11snorm"/>
    [IdlMember("eac-rg11snorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-eac-rg11snorm")]
    EacRg11snorm,

    /// <summary>The <c>"astc-4x4-unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-4x4-unorm"/>
    [IdlMember("astc-4x4-unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-4x4-unorm")]
    Astc4x4Unorm,

    /// <summary>The <c>"astc-4x4-unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-4x4-unorm-srgb"/>
    [IdlMember("astc-4x4-unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-4x4-unorm-srgb")]
    Astc4x4UnormSrgb,

    /// <summary>The <c>"astc-5x4-unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-5x4-unorm"/>
    [IdlMember("astc-5x4-unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-5x4-unorm")]
    Astc5x4Unorm,

    /// <summary>The <c>"astc-5x4-unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-5x4-unorm-srgb"/>
    [IdlMember("astc-5x4-unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-5x4-unorm-srgb")]
    Astc5x4UnormSrgb,

    /// <summary>The <c>"astc-5x5-unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-5x5-unorm"/>
    [IdlMember("astc-5x5-unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-5x5-unorm")]
    Astc5x5Unorm,

    /// <summary>The <c>"astc-5x5-unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-5x5-unorm-srgb"/>
    [IdlMember("astc-5x5-unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-5x5-unorm-srgb")]
    Astc5x5UnormSrgb,

    /// <summary>The <c>"astc-6x5-unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-6x5-unorm"/>
    [IdlMember("astc-6x5-unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-6x5-unorm")]
    Astc6x5Unorm,

    /// <summary>The <c>"astc-6x5-unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-6x5-unorm-srgb"/>
    [IdlMember("astc-6x5-unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-6x5-unorm-srgb")]
    Astc6x5UnormSrgb,

    /// <summary>The <c>"astc-6x6-unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-6x6-unorm"/>
    [IdlMember("astc-6x6-unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-6x6-unorm")]
    Astc6x6Unorm,

    /// <summary>The <c>"astc-6x6-unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-6x6-unorm-srgb"/>
    [IdlMember("astc-6x6-unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-6x6-unorm-srgb")]
    Astc6x6UnormSrgb,

    /// <summary>The <c>"astc-8x5-unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-8x5-unorm"/>
    [IdlMember("astc-8x5-unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-8x5-unorm")]
    Astc8x5Unorm,

    /// <summary>The <c>"astc-8x5-unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-8x5-unorm-srgb"/>
    [IdlMember("astc-8x5-unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-8x5-unorm-srgb")]
    Astc8x5UnormSrgb,

    /// <summary>The <c>"astc-8x6-unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-8x6-unorm"/>
    [IdlMember("astc-8x6-unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-8x6-unorm")]
    Astc8x6Unorm,

    /// <summary>The <c>"astc-8x6-unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-8x6-unorm-srgb"/>
    [IdlMember("astc-8x6-unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-8x6-unorm-srgb")]
    Astc8x6UnormSrgb,

    /// <summary>The <c>"astc-8x8-unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-8x8-unorm"/>
    [IdlMember("astc-8x8-unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-8x8-unorm")]
    Astc8x8Unorm,

    /// <summary>The <c>"astc-8x8-unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-8x8-unorm-srgb"/>
    [IdlMember("astc-8x8-unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-8x8-unorm-srgb")]
    Astc8x8UnormSrgb,

    /// <summary>The <c>"astc-10x5-unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-10x5-unorm"/>
    [IdlMember("astc-10x5-unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-10x5-unorm")]
    Astc10x5Unorm,

    /// <summary>The <c>"astc-10x5-unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-10x5-unorm-srgb"/>
    [IdlMember("astc-10x5-unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-10x5-unorm-srgb")]
    Astc10x5UnormSrgb,

    /// <summary>The <c>"astc-10x6-unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-10x6-unorm"/>
    [IdlMember("astc-10x6-unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-10x6-unorm")]
    Astc10x6Unorm,

    /// <summary>The <c>"astc-10x6-unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-10x6-unorm-srgb"/>
    [IdlMember("astc-10x6-unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-10x6-unorm-srgb")]
    Astc10x6UnormSrgb,

    /// <summary>The <c>"astc-10x8-unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-10x8-unorm"/>
    [IdlMember("astc-10x8-unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-10x8-unorm")]
    Astc10x8Unorm,

    /// <summary>The <c>"astc-10x8-unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-10x8-unorm-srgb"/>
    [IdlMember("astc-10x8-unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-10x8-unorm-srgb")]
    Astc10x8UnormSrgb,

    /// <summary>The <c>"astc-10x10-unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-10x10-unorm"/>
    [IdlMember("astc-10x10-unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-10x10-unorm")]
    Astc10x10Unorm,

    /// <summary>The <c>"astc-10x10-unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-10x10-unorm-srgb"/>
    [IdlMember("astc-10x10-unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-10x10-unorm-srgb")]
    Astc10x10UnormSrgb,

    /// <summary>The <c>"astc-12x10-unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-12x10-unorm"/>
    [IdlMember("astc-12x10-unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-12x10-unorm")]
    Astc12x10Unorm,

    /// <summary>The <c>"astc-12x10-unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-12x10-unorm-srgb"/>
    [IdlMember("astc-12x10-unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-12x10-unorm-srgb")]
    Astc12x10UnormSrgb,

    /// <summary>The <c>"astc-12x12-unorm"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-12x12-unorm"/>
    [IdlMember("astc-12x12-unorm", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-12x12-unorm")]
    Astc12x12Unorm,

    /// <summary>The <c>"astc-12x12-unorm-srgb"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-12x12-unorm-srgb"/>
    [IdlMember("astc-12x12-unorm-srgb", "https://gpuweb.github.io/gpuweb/#dom-gputextureformat-astc-12x12-unorm-srgb")]
    Astc12x12UnormSrgb,
}

/// <summary>How a sampler handles the coordinates outside of the texture (<c>GPUAddressMode</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpuaddressmode"/>
[IdlInterface("GPUAddressMode", "https://gpuweb.github.io/gpuweb/#enumdef-gpuaddressmode")]
public enum GpuAddressMode
{
    /// <summary>The <c>"clamp-to-edge"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuaddressmode-clamp-to-edge"/>
    [IdlMember("clamp-to-edge", "https://gpuweb.github.io/gpuweb/#dom-gpuaddressmode-clamp-to-edge")]
    ClampToEdge,

    /// <summary>The <c>"repeat"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuaddressmode-repeat"/>
    [IdlMember("repeat", "https://gpuweb.github.io/gpuweb/#dom-gpuaddressmode-repeat")]
    Repeat,

    /// <summary>The <c>"mirror-repeat"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuaddressmode-mirror-repeat"/>
    [IdlMember("mirror-repeat", "https://gpuweb.github.io/gpuweb/#dom-gpuaddressmode-mirror-repeat")]
    MirrorRepeat,
}

/// <summary>The filtering of a sampler between texels (<c>GPUFilterMode</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpufiltermode"/>
[IdlInterface("GPUFilterMode", "https://gpuweb.github.io/gpuweb/#enumdef-gpufiltermode")]
public enum GpuFilterMode
{
    /// <summary>The <c>"nearest"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpufiltermode-nearest"/>
    [IdlMember("nearest", "https://gpuweb.github.io/gpuweb/#dom-gpufiltermode-nearest")]
    Nearest,

    /// <summary>The <c>"linear"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpufiltermode-linear"/>
    [IdlMember("linear", "https://gpuweb.github.io/gpuweb/#dom-gpufiltermode-linear")]
    Linear,
}

/// <summary>The filtering of a sampler between mipmap levels (<c>GPUMipmapFilterMode</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpumipmapfiltermode"/>
[IdlInterface("GPUMipmapFilterMode", "https://gpuweb.github.io/gpuweb/#enumdef-gpumipmapfiltermode")]
public enum GpuMipmapFilterMode
{
    /// <summary>The <c>"nearest"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpumipmapfiltermode-nearest"/>
    [IdlMember("nearest", "https://gpuweb.github.io/gpuweb/#dom-gpumipmapfiltermode-nearest")]
    Nearest,

    /// <summary>The <c>"linear"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpumipmapfiltermode-linear"/>
    [IdlMember("linear", "https://gpuweb.github.io/gpuweb/#dom-gpumipmapfiltermode-linear")]
    Linear,
}

/// <summary>A comparison function (depth and stencil tests, comparison samplers) (<c>GPUCompareFunction</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpucomparefunction"/>
[IdlInterface("GPUCompareFunction", "https://gpuweb.github.io/gpuweb/#enumdef-gpucomparefunction")]
public enum GpuCompareFunction
{
    /// <summary>The <c>"never"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucomparefunction-never"/>
    [IdlMember("never", "https://gpuweb.github.io/gpuweb/#dom-gpucomparefunction-never")]
    Never,

    /// <summary>The <c>"less"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucomparefunction-less"/>
    [IdlMember("less", "https://gpuweb.github.io/gpuweb/#dom-gpucomparefunction-less")]
    Less,

    /// <summary>The <c>"equal"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucomparefunction-equal"/>
    [IdlMember("equal", "https://gpuweb.github.io/gpuweb/#dom-gpucomparefunction-equal")]
    Equal,

    /// <summary>The <c>"less-equal"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucomparefunction-less-equal"/>
    [IdlMember("less-equal", "https://gpuweb.github.io/gpuweb/#dom-gpucomparefunction-less-equal")]
    LessEqual,

    /// <summary>The <c>"greater"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucomparefunction-greater"/>
    [IdlMember("greater", "https://gpuweb.github.io/gpuweb/#dom-gpucomparefunction-greater")]
    Greater,

    /// <summary>The <c>"not-equal"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucomparefunction-not-equal"/>
    [IdlMember("not-equal", "https://gpuweb.github.io/gpuweb/#dom-gpucomparefunction-not-equal")]
    NotEqual,

    /// <summary>The <c>"greater-equal"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucomparefunction-greater-equal"/>
    [IdlMember("greater-equal", "https://gpuweb.github.io/gpuweb/#dom-gpucomparefunction-greater-equal")]
    GreaterEqual,

    /// <summary>The <c>"always"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucomparefunction-always"/>
    [IdlMember("always", "https://gpuweb.github.io/gpuweb/#dom-gpucomparefunction-always")]
    Always,
}

/// <summary>The type of a buffer binding (<c>GPUBufferBindingType</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpubufferbindingtype"/>
[IdlInterface("GPUBufferBindingType", "https://gpuweb.github.io/gpuweb/#enumdef-gpubufferbindingtype")]
public enum GpuBufferBindingType
{
    /// <summary>The <c>"uniform"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferbindingtype-uniform"/>
    [IdlMember("uniform", "https://gpuweb.github.io/gpuweb/#dom-gpubufferbindingtype-uniform")]
    Uniform,

    /// <summary>The <c>"storage"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferbindingtype-storage"/>
    [IdlMember("storage", "https://gpuweb.github.io/gpuweb/#dom-gpubufferbindingtype-storage")]
    Storage,

    /// <summary>The <c>"read-only-storage"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferbindingtype-read-only-storage"/>
    [IdlMember("read-only-storage", "https://gpuweb.github.io/gpuweb/#dom-gpubufferbindingtype-read-only-storage")]
    ReadOnlyStorage,
}

/// <summary>The type of a sampler binding (<c>GPUSamplerBindingType</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpusamplerbindingtype"/>
[IdlInterface("GPUSamplerBindingType", "https://gpuweb.github.io/gpuweb/#enumdef-gpusamplerbindingtype")]
public enum GpuSamplerBindingType
{
    /// <summary>The <c>"filtering"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpusamplerbindingtype-filtering"/>
    [IdlMember("filtering", "https://gpuweb.github.io/gpuweb/#dom-gpusamplerbindingtype-filtering")]
    Filtering,

    /// <summary>The <c>"non-filtering"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpusamplerbindingtype-non-filtering"/>
    [IdlMember("non-filtering", "https://gpuweb.github.io/gpuweb/#dom-gpusamplerbindingtype-non-filtering")]
    NonFiltering,

    /// <summary>The <c>"comparison"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpusamplerbindingtype-comparison"/>
    [IdlMember("comparison", "https://gpuweb.github.io/gpuweb/#dom-gpusamplerbindingtype-comparison")]
    Comparison,
}

/// <summary>The type of the samples of a texture binding (<c>GPUTextureSampleType</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gputexturesampletype"/>
[IdlInterface("GPUTextureSampleType", "https://gpuweb.github.io/gpuweb/#enumdef-gputexturesampletype")]
public enum GpuTextureSampleType
{
    /// <summary>The <c>"float"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexturesampletype-float"/>
    [IdlMember("float", "https://gpuweb.github.io/gpuweb/#dom-gputexturesampletype-float")]
    Float,

    /// <summary>The <c>"unfilterable-float"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexturesampletype-unfilterable-float"/>
    [IdlMember("unfilterable-float", "https://gpuweb.github.io/gpuweb/#dom-gputexturesampletype-unfilterable-float")]
    UnfilterableFloat,

    /// <summary>The <c>"depth"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexturesampletype-depth"/>
    [IdlMember("depth", "https://gpuweb.github.io/gpuweb/#dom-gputexturesampletype-depth")]
    Depth,

    /// <summary>The <c>"sint"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexturesampletype-sint"/>
    [IdlMember("sint", "https://gpuweb.github.io/gpuweb/#dom-gputexturesampletype-sint")]
    Sint,

    /// <summary>The <c>"uint"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputexturesampletype-uint"/>
    [IdlMember("uint", "https://gpuweb.github.io/gpuweb/#dom-gputexturesampletype-uint")]
    Uint,
}

/// <summary>The access of a storage texture binding (<c>GPUStorageTextureAccess</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpustoragetextureaccess"/>
[IdlInterface("GPUStorageTextureAccess", "https://gpuweb.github.io/gpuweb/#enumdef-gpustoragetextureaccess")]
public enum GpuStorageTextureAccess
{
    /// <summary>The <c>"write-only"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpustoragetextureaccess-write-only"/>
    [IdlMember("write-only", "https://gpuweb.github.io/gpuweb/#dom-gpustoragetextureaccess-write-only")]
    WriteOnly,

    /// <summary>The <c>"read-only"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpustoragetextureaccess-read-only"/>
    [IdlMember("read-only", "https://gpuweb.github.io/gpuweb/#dom-gpustoragetextureaccess-read-only")]
    ReadOnly,

    /// <summary>The <c>"read-write"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpustoragetextureaccess-read-write"/>
    [IdlMember("read-write", "https://gpuweb.github.io/gpuweb/#dom-gpustoragetextureaccess-read-write")]
    ReadWrite,
}

/// <summary>The severity of a message of a shader compilation (<c>GPUCompilationMessageType</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpucompilationmessagetype"/>
[IdlInterface("GPUCompilationMessageType", "https://gpuweb.github.io/gpuweb/#enumdef-gpucompilationmessagetype")]
public enum GpuCompilationMessageType
{
    /// <summary>The <c>"error"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucompilationmessagetype-error"/>
    [IdlMember("error", "https://gpuweb.github.io/gpuweb/#dom-gpucompilationmessagetype-error")]
    Error,

    /// <summary>The <c>"warning"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucompilationmessagetype-warning"/>
    [IdlMember("warning", "https://gpuweb.github.io/gpuweb/#dom-gpucompilationmessagetype-warning")]
    Warning,

    /// <summary>The <c>"info"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucompilationmessagetype-info"/>
    [IdlMember("info", "https://gpuweb.github.io/gpuweb/#dom-gpucompilationmessagetype-info")]
    Info,
}

/// <summary>The reason of a pipeline creation error (<c>GPUPipelineErrorReason</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpupipelineerrorreason"/>
[IdlInterface("GPUPipelineErrorReason", "https://gpuweb.github.io/gpuweb/#enumdef-gpupipelineerrorreason")]
public enum GpuPipelineErrorReason
{
    /// <summary>The <c>"validation"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpupipelineerrorreason-validation"/>
    [IdlMember("validation", "https://gpuweb.github.io/gpuweb/#dom-gpupipelineerrorreason-validation")]
    Validation,

    /// <summary>The <c>"internal"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpupipelineerrorreason-internal"/>
    [IdlMember("internal", "https://gpuweb.github.io/gpuweb/#dom-gpupipelineerrorreason-internal")]
    Internal,
}

/// <summary>The automatic layout of a pipeline (<c>GPUAutoLayoutMode</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpuautolayoutmode"/>
[IdlInterface("GPUAutoLayoutMode", "https://gpuweb.github.io/gpuweb/#enumdef-gpuautolayoutmode")]
public enum GpuAutoLayoutMode
{
    /// <summary>The <c>"auto"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuautolayoutmode-auto"/>
    [IdlMember("auto", "https://gpuweb.github.io/gpuweb/#dom-gpuautolayoutmode-auto")]
    Auto,
}

/// <summary>The type of the primitives of a render pipeline (<c>GPUPrimitiveTopology</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpuprimitivetopology"/>
[IdlInterface("GPUPrimitiveTopology", "https://gpuweb.github.io/gpuweb/#enumdef-gpuprimitivetopology")]
public enum GpuPrimitiveTopology
{
    /// <summary>The <c>"point-list"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuprimitivetopology-point-list"/>
    [IdlMember("point-list", "https://gpuweb.github.io/gpuweb/#dom-gpuprimitivetopology-point-list")]
    PointList,

    /// <summary>The <c>"line-list"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuprimitivetopology-line-list"/>
    [IdlMember("line-list", "https://gpuweb.github.io/gpuweb/#dom-gpuprimitivetopology-line-list")]
    LineList,

    /// <summary>The <c>"line-strip"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuprimitivetopology-line-strip"/>
    [IdlMember("line-strip", "https://gpuweb.github.io/gpuweb/#dom-gpuprimitivetopology-line-strip")]
    LineStrip,

    /// <summary>The <c>"triangle-list"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuprimitivetopology-triangle-list"/>
    [IdlMember("triangle-list", "https://gpuweb.github.io/gpuweb/#dom-gpuprimitivetopology-triangle-list")]
    TriangleList,

    /// <summary>The <c>"triangle-strip"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuprimitivetopology-triangle-strip"/>
    [IdlMember("triangle-strip", "https://gpuweb.github.io/gpuweb/#dom-gpuprimitivetopology-triangle-strip")]
    TriangleStrip,
}

/// <summary>The winding order of the front-facing triangles (<c>GPUFrontFace</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpufrontface"/>
[IdlInterface("GPUFrontFace", "https://gpuweb.github.io/gpuweb/#enumdef-gpufrontface")]
public enum GpuFrontFace
{
    /// <summary>The <c>"ccw"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpufrontface-ccw"/>
    [IdlMember("ccw", "https://gpuweb.github.io/gpuweb/#dom-gpufrontface-ccw")]
    Ccw,

    /// <summary>The <c>"cw"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpufrontface-cw"/>
    [IdlMember("cw", "https://gpuweb.github.io/gpuweb/#dom-gpufrontface-cw")]
    Cw,
}

/// <summary>The triangles that a render pipeline discards (<c>GPUCullMode</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpucullmode"/>
[IdlInterface("GPUCullMode", "https://gpuweb.github.io/gpuweb/#enumdef-gpucullmode")]
public enum GpuCullMode
{
    /// <summary>The <c>"none"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucullmode-none"/>
    [IdlMember("none", "https://gpuweb.github.io/gpuweb/#dom-gpucullmode-none")]
    None,

    /// <summary>The <c>"front"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucullmode-front"/>
    [IdlMember("front", "https://gpuweb.github.io/gpuweb/#dom-gpucullmode-front")]
    Front,

    /// <summary>The <c>"back"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucullmode-back"/>
    [IdlMember("back", "https://gpuweb.github.io/gpuweb/#dom-gpucullmode-back")]
    Back,
}

/// <summary>A factor of a blend equation (<c>GPUBlendFactor</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpublendfactor"/>
[IdlInterface("GPUBlendFactor", "https://gpuweb.github.io/gpuweb/#enumdef-gpublendfactor")]
public enum GpuBlendFactor
{
    /// <summary>The <c>"zero"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-zero"/>
    [IdlMember("zero", "https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-zero")]
    Zero,

    /// <summary>The <c>"one"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-one"/>
    [IdlMember("one", "https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-one")]
    One,

    /// <summary>The <c>"src"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-src"/>
    [IdlMember("src", "https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-src")]
    Src,

    /// <summary>The <c>"one-minus-src"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-one-minus-src"/>
    [IdlMember("one-minus-src", "https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-one-minus-src")]
    OneMinusSrc,

    /// <summary>The <c>"src-alpha"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-src-alpha"/>
    [IdlMember("src-alpha", "https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-src-alpha")]
    SrcAlpha,

    /// <summary>The <c>"one-minus-src-alpha"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-one-minus-src-alpha"/>
    [IdlMember("one-minus-src-alpha", "https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-one-minus-src-alpha")]
    OneMinusSrcAlpha,

    /// <summary>The <c>"dst"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-dst"/>
    [IdlMember("dst", "https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-dst")]
    Dst,

    /// <summary>The <c>"one-minus-dst"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-one-minus-dst"/>
    [IdlMember("one-minus-dst", "https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-one-minus-dst")]
    OneMinusDst,

    /// <summary>The <c>"dst-alpha"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-dst-alpha"/>
    [IdlMember("dst-alpha", "https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-dst-alpha")]
    DstAlpha,

    /// <summary>The <c>"one-minus-dst-alpha"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-one-minus-dst-alpha"/>
    [IdlMember("one-minus-dst-alpha", "https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-one-minus-dst-alpha")]
    OneMinusDstAlpha,

    /// <summary>The <c>"src-alpha-saturated"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-src-alpha-saturated"/>
    [IdlMember("src-alpha-saturated", "https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-src-alpha-saturated")]
    SrcAlphaSaturated,

    /// <summary>The <c>"constant"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-constant"/>
    [IdlMember("constant", "https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-constant")]
    Constant,

    /// <summary>The <c>"one-minus-constant"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-one-minus-constant"/>
    [IdlMember("one-minus-constant", "https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-one-minus-constant")]
    OneMinusConstant,

    /// <summary>The <c>"src1"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-src1"/>
    [IdlMember("src1", "https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-src1")]
    Src1,

    /// <summary>The <c>"one-minus-src1"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-one-minus-src1"/>
    [IdlMember("one-minus-src1", "https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-one-minus-src1")]
    OneMinusSrc1,

    /// <summary>The <c>"src1-alpha"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-src1-alpha"/>
    [IdlMember("src1-alpha", "https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-src1-alpha")]
    Src1Alpha,

    /// <summary>The <c>"one-minus-src1-alpha"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-one-minus-src1-alpha"/>
    [IdlMember("one-minus-src1-alpha", "https://gpuweb.github.io/gpuweb/#dom-gpublendfactor-one-minus-src1-alpha")]
    OneMinusSrc1Alpha,
}

/// <summary>The operation of a blend equation (<c>GPUBlendOperation</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpublendoperation"/>
[IdlInterface("GPUBlendOperation", "https://gpuweb.github.io/gpuweb/#enumdef-gpublendoperation")]
public enum GpuBlendOperation
{
    /// <summary>The <c>"add"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendoperation-add"/>
    [IdlMember("add", "https://gpuweb.github.io/gpuweb/#dom-gpublendoperation-add")]
    Add,

    /// <summary>The <c>"subtract"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendoperation-subtract"/>
    [IdlMember("subtract", "https://gpuweb.github.io/gpuweb/#dom-gpublendoperation-subtract")]
    Subtract,

    /// <summary>The <c>"reverse-subtract"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendoperation-reverse-subtract"/>
    [IdlMember("reverse-subtract", "https://gpuweb.github.io/gpuweb/#dom-gpublendoperation-reverse-subtract")]
    ReverseSubtract,

    /// <summary>The <c>"min"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendoperation-min"/>
    [IdlMember("min", "https://gpuweb.github.io/gpuweb/#dom-gpublendoperation-min")]
    Min,

    /// <summary>The <c>"max"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpublendoperation-max"/>
    [IdlMember("max", "https://gpuweb.github.io/gpuweb/#dom-gpublendoperation-max")]
    Max,
}

/// <summary>An update of the stencil buffer (<c>GPUStencilOperation</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpustenciloperation"/>
[IdlInterface("GPUStencilOperation", "https://gpuweb.github.io/gpuweb/#enumdef-gpustenciloperation")]
public enum GpuStencilOperation
{
    /// <summary>The <c>"keep"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpustenciloperation-keep"/>
    [IdlMember("keep", "https://gpuweb.github.io/gpuweb/#dom-gpustenciloperation-keep")]
    Keep,

    /// <summary>The <c>"zero"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpustenciloperation-zero"/>
    [IdlMember("zero", "https://gpuweb.github.io/gpuweb/#dom-gpustenciloperation-zero")]
    Zero,

    /// <summary>The <c>"replace"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpustenciloperation-replace"/>
    [IdlMember("replace", "https://gpuweb.github.io/gpuweb/#dom-gpustenciloperation-replace")]
    Replace,

    /// <summary>The <c>"invert"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpustenciloperation-invert"/>
    [IdlMember("invert", "https://gpuweb.github.io/gpuweb/#dom-gpustenciloperation-invert")]
    Invert,

    /// <summary>The <c>"increment-clamp"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpustenciloperation-increment-clamp"/>
    [IdlMember("increment-clamp", "https://gpuweb.github.io/gpuweb/#dom-gpustenciloperation-increment-clamp")]
    IncrementClamp,

    /// <summary>The <c>"decrement-clamp"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpustenciloperation-decrement-clamp"/>
    [IdlMember("decrement-clamp", "https://gpuweb.github.io/gpuweb/#dom-gpustenciloperation-decrement-clamp")]
    DecrementClamp,

    /// <summary>The <c>"increment-wrap"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpustenciloperation-increment-wrap"/>
    [IdlMember("increment-wrap", "https://gpuweb.github.io/gpuweb/#dom-gpustenciloperation-increment-wrap")]
    IncrementWrap,

    /// <summary>The <c>"decrement-wrap"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpustenciloperation-decrement-wrap"/>
    [IdlMember("decrement-wrap", "https://gpuweb.github.io/gpuweb/#dom-gpustenciloperation-decrement-wrap")]
    DecrementWrap,
}

/// <summary>The format of the indices of an index buffer (<c>GPUIndexFormat</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpuindexformat"/>
[IdlInterface("GPUIndexFormat", "https://gpuweb.github.io/gpuweb/#enumdef-gpuindexformat")]
public enum GpuIndexFormat
{
    /// <summary>The <c>"uint16"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuindexformat-uint16"/>
    [IdlMember("uint16", "https://gpuweb.github.io/gpuweb/#dom-gpuindexformat-uint16")]
    Uint16,

    /// <summary>The <c>"uint32"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuindexformat-uint32"/>
    [IdlMember("uint32", "https://gpuweb.github.io/gpuweb/#dom-gpuindexformat-uint32")]
    Uint32,
}

/// <summary>The format of a vertex attribute (<c>GPUVertexFormat</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpuvertexformat"/>
[IdlInterface("GPUVertexFormat", "https://gpuweb.github.io/gpuweb/#enumdef-gpuvertexformat")]
public enum GpuVertexFormat
{
    /// <summary>The <c>"uint8"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-uint8"/>
    [IdlMember("uint8", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-uint8")]
    Uint8,

    /// <summary>The <c>"uint8x2"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-uint8x2"/>
    [IdlMember("uint8x2", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-uint8x2")]
    Uint8x2,

    /// <summary>The <c>"uint8x4"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-uint8x4"/>
    [IdlMember("uint8x4", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-uint8x4")]
    Uint8x4,

    /// <summary>The <c>"sint8"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-sint8"/>
    [IdlMember("sint8", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-sint8")]
    Sint8,

    /// <summary>The <c>"sint8x2"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-sint8x2"/>
    [IdlMember("sint8x2", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-sint8x2")]
    Sint8x2,

    /// <summary>The <c>"sint8x4"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-sint8x4"/>
    [IdlMember("sint8x4", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-sint8x4")]
    Sint8x4,

    /// <summary>The <c>"unorm8"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-unorm8"/>
    [IdlMember("unorm8", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-unorm8")]
    Unorm8,

    /// <summary>The <c>"unorm8x2"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-unorm8x2"/>
    [IdlMember("unorm8x2", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-unorm8x2")]
    Unorm8x2,

    /// <summary>The <c>"unorm8x4"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-unorm8x4"/>
    [IdlMember("unorm8x4", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-unorm8x4")]
    Unorm8x4,

    /// <summary>The <c>"snorm8"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-snorm8"/>
    [IdlMember("snorm8", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-snorm8")]
    Snorm8,

    /// <summary>The <c>"snorm8x2"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-snorm8x2"/>
    [IdlMember("snorm8x2", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-snorm8x2")]
    Snorm8x2,

    /// <summary>The <c>"snorm8x4"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-snorm8x4"/>
    [IdlMember("snorm8x4", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-snorm8x4")]
    Snorm8x4,

    /// <summary>The <c>"uint16"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-uint16"/>
    [IdlMember("uint16", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-uint16")]
    Uint16,

    /// <summary>The <c>"uint16x2"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-uint16x2"/>
    [IdlMember("uint16x2", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-uint16x2")]
    Uint16x2,

    /// <summary>The <c>"uint16x4"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-uint16x4"/>
    [IdlMember("uint16x4", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-uint16x4")]
    Uint16x4,

    /// <summary>The <c>"sint16"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-sint16"/>
    [IdlMember("sint16", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-sint16")]
    Sint16,

    /// <summary>The <c>"sint16x2"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-sint16x2"/>
    [IdlMember("sint16x2", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-sint16x2")]
    Sint16x2,

    /// <summary>The <c>"sint16x4"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-sint16x4"/>
    [IdlMember("sint16x4", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-sint16x4")]
    Sint16x4,

    /// <summary>The <c>"unorm16"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-unorm16"/>
    [IdlMember("unorm16", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-unorm16")]
    Unorm16,

    /// <summary>The <c>"unorm16x2"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-unorm16x2"/>
    [IdlMember("unorm16x2", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-unorm16x2")]
    Unorm16x2,

    /// <summary>The <c>"unorm16x4"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-unorm16x4"/>
    [IdlMember("unorm16x4", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-unorm16x4")]
    Unorm16x4,

    /// <summary>The <c>"snorm16"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-snorm16"/>
    [IdlMember("snorm16", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-snorm16")]
    Snorm16,

    /// <summary>The <c>"snorm16x2"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-snorm16x2"/>
    [IdlMember("snorm16x2", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-snorm16x2")]
    Snorm16x2,

    /// <summary>The <c>"snorm16x4"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-snorm16x4"/>
    [IdlMember("snorm16x4", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-snorm16x4")]
    Snorm16x4,

    /// <summary>The <c>"float16"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-float16"/>
    [IdlMember("float16", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-float16")]
    Float16,

    /// <summary>The <c>"float16x2"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-float16x2"/>
    [IdlMember("float16x2", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-float16x2")]
    Float16x2,

    /// <summary>The <c>"float16x4"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-float16x4"/>
    [IdlMember("float16x4", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-float16x4")]
    Float16x4,

    /// <summary>The <c>"float32"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-float32"/>
    [IdlMember("float32", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-float32")]
    Float32,

    /// <summary>The <c>"float32x2"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-float32x2"/>
    [IdlMember("float32x2", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-float32x2")]
    Float32x2,

    /// <summary>The <c>"float32x3"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-float32x3"/>
    [IdlMember("float32x3", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-float32x3")]
    Float32x3,

    /// <summary>The <c>"float32x4"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-float32x4"/>
    [IdlMember("float32x4", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-float32x4")]
    Float32x4,

    /// <summary>The <c>"uint32"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-uint32"/>
    [IdlMember("uint32", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-uint32")]
    Uint32,

    /// <summary>The <c>"uint32x2"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-uint32x2"/>
    [IdlMember("uint32x2", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-uint32x2")]
    Uint32x2,

    /// <summary>The <c>"uint32x3"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-uint32x3"/>
    [IdlMember("uint32x3", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-uint32x3")]
    Uint32x3,

    /// <summary>The <c>"uint32x4"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-uint32x4"/>
    [IdlMember("uint32x4", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-uint32x4")]
    Uint32x4,

    /// <summary>The <c>"sint32"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-sint32"/>
    [IdlMember("sint32", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-sint32")]
    Sint32,

    /// <summary>The <c>"sint32x2"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-sint32x2"/>
    [IdlMember("sint32x2", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-sint32x2")]
    Sint32x2,

    /// <summary>The <c>"sint32x3"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-sint32x3"/>
    [IdlMember("sint32x3", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-sint32x3")]
    Sint32x3,

    /// <summary>The <c>"sint32x4"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-sint32x4"/>
    [IdlMember("sint32x4", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-sint32x4")]
    Sint32x4,

    /// <summary>The <c>"unorm10-10-10-2"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-unorm10-10-10-2"/>
    [IdlMember("unorm10-10-10-2", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-unorm10-10-10-2")]
    Unorm1010102,

    /// <summary>The <c>"unorm8x4-bgra"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-unorm8x4-bgra"/>
    [IdlMember("unorm8x4-bgra", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-unorm8x4-bgra")]
    Unorm8x4Bgra,

    /// <summary>The <c>"snorm10-10-10-2"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-snorm10-10-10-2"/>
    [IdlMember("snorm10-10-10-2", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexformat-snorm10-10-10-2")]
    Snorm1010102,
}

/// <summary>How a vertex buffer advances (<c>GPUVertexStepMode</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpuvertexstepmode"/>
[IdlInterface("GPUVertexStepMode", "https://gpuweb.github.io/gpuweb/#enumdef-gpuvertexstepmode")]
public enum GpuVertexStepMode
{
    /// <summary>The <c>"vertex"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexstepmode-vertex"/>
    [IdlMember("vertex", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexstepmode-vertex")]
    Vertex,

    /// <summary>The <c>"instance"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvertexstepmode-instance"/>
    [IdlMember("instance", "https://gpuweb.github.io/gpuweb/#dom-gpuvertexstepmode-instance")]
    Instance,
}

/// <summary>The operation that initializes an attachment at the start of a render pass (<c>GPULoadOp</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpuloadop"/>
[IdlInterface("GPULoadOp", "https://gpuweb.github.io/gpuweb/#enumdef-gpuloadop")]
public enum GpuLoadOp
{
    /// <summary>The <c>"load"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuloadop-load"/>
    [IdlMember("load", "https://gpuweb.github.io/gpuweb/#dom-gpuloadop-load")]
    Load,

    /// <summary>The <c>"clear"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuloadop-clear"/>
    [IdlMember("clear", "https://gpuweb.github.io/gpuweb/#dom-gpuloadop-clear")]
    Clear,
}

/// <summary>The operation applied to an attachment at the end of a render pass (<c>GPUStoreOp</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpustoreop"/>
[IdlInterface("GPUStoreOp", "https://gpuweb.github.io/gpuweb/#enumdef-gpustoreop")]
public enum GpuStoreOp
{
    /// <summary>The <c>"store"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpustoreop-store"/>
    [IdlMember("store", "https://gpuweb.github.io/gpuweb/#dom-gpustoreop-store")]
    Store,

    /// <summary>The <c>"discard"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpustoreop-discard"/>
    [IdlMember("discard", "https://gpuweb.github.io/gpuweb/#dom-gpustoreop-discard")]
    Discard,
}

/// <summary>The type of a query set (<c>GPUQueryType</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpuquerytype"/>
[IdlInterface("GPUQueryType", "https://gpuweb.github.io/gpuweb/#enumdef-gpuquerytype")]
public enum GpuQueryType
{
    /// <summary>The <c>"occlusion"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuquerytype-occlusion"/>
    [IdlMember("occlusion", "https://gpuweb.github.io/gpuweb/#dom-gpuquerytype-occlusion")]
    Occlusion,

    /// <summary>The <c>"timestamp"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuquerytype-timestamp"/>
    [IdlMember("timestamp", "https://gpuweb.github.io/gpuweb/#dom-gpuquerytype-timestamp")]
    Timestamp,
}

/// <summary>How the alpha channel of a canvas texture is composited (<c>GPUCanvasAlphaMode</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpucanvasalphamode"/>
[IdlInterface("GPUCanvasAlphaMode", "https://gpuweb.github.io/gpuweb/#gpucanvasalphamode")]
public enum GpuCanvasAlphaMode
{
    /// <summary>The <c>"opaque"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucanvasalphamode-opaque"/>
    [IdlMember("opaque", "https://gpuweb.github.io/gpuweb/#dom-gpucanvasalphamode-opaque")]
    Opaque,

    /// <summary>The <c>"premultiplied"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucanvasalphamode-premultiplied"/>
    [IdlMember("premultiplied", "https://gpuweb.github.io/gpuweb/#dom-gpucanvasalphamode-premultiplied")]
    Premultiplied,
}

/// <summary>The reason why a device was lost (<c>GPUDeviceLostReason</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpudevicelostreason"/>
[IdlInterface("GPUDeviceLostReason", "https://gpuweb.github.io/gpuweb/#enumdef-gpudevicelostreason")]
public enum GpuDeviceLostReason
{
    /// <summary>The <c>"unknown"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevicelostreason-unknown"/>
    [IdlMember("unknown", "https://gpuweb.github.io/gpuweb/#dom-gpudevicelostreason-unknown")]
    Unknown,

    /// <summary>The <c>"destroyed"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevicelostreason-destroyed"/>
    [IdlMember("destroyed", "https://gpuweb.github.io/gpuweb/#dom-gpudevicelostreason-destroyed")]
    Destroyed,
}

/// <summary>The type of the errors that an error scope captures (<c>GPUErrorFilter</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#enumdef-gpuerrorfilter"/>
[IdlInterface("GPUErrorFilter", "https://gpuweb.github.io/gpuweb/#enumdef-gpuerrorfilter")]
public enum GpuErrorFilter
{
    /// <summary>The <c>"validation"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuerrorfilter-validation"/>
    [IdlMember("validation", "https://gpuweb.github.io/gpuweb/#dom-gpuerrorfilter-validation")]
    Validation,

    /// <summary>The <c>"out-of-memory"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuerrorfilter-out-of-memory"/>
    [IdlMember("out-of-memory", "https://gpuweb.github.io/gpuweb/#dom-gpuerrorfilter-out-of-memory")]
    OutOfMemory,

    /// <summary>The <c>"internal"</c> value.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuerrorfilter-internal"/>
    [IdlMember("internal", "https://gpuweb.github.io/gpuweb/#dom-gpuerrorfilter-internal")]
    Internal,
}
