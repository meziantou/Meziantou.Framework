namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>The IDL strings of the values of the WebGPU enumerations, for the messages and the setlikes.</summary>
internal static class GpuEnumStrings
{
    public static string ToIdlString(this GpuFeatureName value) => value switch
    {
        GpuFeatureName.CoreFeaturesAndLimits => "core-features-and-limits",
        GpuFeatureName.DepthClipControl => "depth-clip-control",
        GpuFeatureName.Depth32floatStencil8 => "depth32float-stencil8",
        GpuFeatureName.TextureCompressionBc => "texture-compression-bc",
        GpuFeatureName.TextureCompressionBcSliced3d => "texture-compression-bc-sliced-3d",
        GpuFeatureName.TextureCompressionEtc2 => "texture-compression-etc2",
        GpuFeatureName.TextureCompressionAstc => "texture-compression-astc",
        GpuFeatureName.TextureCompressionAstcSliced3d => "texture-compression-astc-sliced-3d",
        GpuFeatureName.TimestampQuery => "timestamp-query",
        GpuFeatureName.IndirectFirstInstance => "indirect-first-instance",
        GpuFeatureName.ShaderF16 => "shader-f16",
        GpuFeatureName.Rg11b10ufloatRenderable => "rg11b10ufloat-renderable",
        GpuFeatureName.Bgra8unormStorage => "bgra8unorm-storage",
        GpuFeatureName.Float32Filterable => "float32-filterable",
        GpuFeatureName.Float32Blendable => "float32-blendable",
        GpuFeatureName.ClipDistances => "clip-distances",
        GpuFeatureName.DualSourceBlending => "dual-source-blending",
        GpuFeatureName.Subgroups => "subgroups",
        GpuFeatureName.TextureFormatsTier1 => "texture-formats-tier1",
        GpuFeatureName.TextureFormatsTier2 => "texture-formats-tier2",
        GpuFeatureName.PrimitiveIndex => "primitive-index",
        GpuFeatureName.TextureComponentSwizzle => "texture-component-swizzle",
        GpuFeatureName.SubgroupSizeControl => "subgroup-size-control",
        GpuFeatureName.TextureCompressionUnaligned => "texture-compression-unaligned",
        GpuFeatureName.AtomicVec2uMinMax => "atomic-vec2u-min-max",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuPowerPreference value) => value switch
    {
        GpuPowerPreference.LowPower => "low-power",
        GpuPowerPreference.HighPerformance => "high-performance",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuBufferMapState value) => value switch
    {
        GpuBufferMapState.Unmapped => "unmapped",
        GpuBufferMapState.Pending => "pending",
        GpuBufferMapState.Mapped => "mapped",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuTextureDimension value) => value switch
    {
        GpuTextureDimension.OneD => "1d",
        GpuTextureDimension.TwoD => "2d",
        GpuTextureDimension.ThreeD => "3d",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuTextureViewDimension value) => value switch
    {
        GpuTextureViewDimension.OneD => "1d",
        GpuTextureViewDimension.TwoD => "2d",
        GpuTextureViewDimension.TwoDArray => "2d-array",
        GpuTextureViewDimension.Cube => "cube",
        GpuTextureViewDimension.CubeArray => "cube-array",
        GpuTextureViewDimension.ThreeD => "3d",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuTextureAspect value) => value switch
    {
        GpuTextureAspect.All => "all",
        GpuTextureAspect.StencilOnly => "stencil-only",
        GpuTextureAspect.DepthOnly => "depth-only",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuTextureFormat value) => value switch
    {
        GpuTextureFormat.R8unorm => "r8unorm",
        GpuTextureFormat.R8snorm => "r8snorm",
        GpuTextureFormat.R8uint => "r8uint",
        GpuTextureFormat.R8sint => "r8sint",
        GpuTextureFormat.R16unorm => "r16unorm",
        GpuTextureFormat.R16snorm => "r16snorm",
        GpuTextureFormat.R16uint => "r16uint",
        GpuTextureFormat.R16sint => "r16sint",
        GpuTextureFormat.R16float => "r16float",
        GpuTextureFormat.Rg8unorm => "rg8unorm",
        GpuTextureFormat.Rg8snorm => "rg8snorm",
        GpuTextureFormat.Rg8uint => "rg8uint",
        GpuTextureFormat.Rg8sint => "rg8sint",
        GpuTextureFormat.R32uint => "r32uint",
        GpuTextureFormat.R32sint => "r32sint",
        GpuTextureFormat.R32float => "r32float",
        GpuTextureFormat.Rg16unorm => "rg16unorm",
        GpuTextureFormat.Rg16snorm => "rg16snorm",
        GpuTextureFormat.Rg16uint => "rg16uint",
        GpuTextureFormat.Rg16sint => "rg16sint",
        GpuTextureFormat.Rg16float => "rg16float",
        GpuTextureFormat.Rgba8unorm => "rgba8unorm",
        GpuTextureFormat.Rgba8unormSrgb => "rgba8unorm-srgb",
        GpuTextureFormat.Rgba8snorm => "rgba8snorm",
        GpuTextureFormat.Rgba8uint => "rgba8uint",
        GpuTextureFormat.Rgba8sint => "rgba8sint",
        GpuTextureFormat.Bgra8unorm => "bgra8unorm",
        GpuTextureFormat.Bgra8unormSrgb => "bgra8unorm-srgb",
        GpuTextureFormat.Rgb9e5ufloat => "rgb9e5ufloat",
        GpuTextureFormat.Rgb10a2uint => "rgb10a2uint",
        GpuTextureFormat.Rgb10a2unorm => "rgb10a2unorm",
        GpuTextureFormat.Rg11b10ufloat => "rg11b10ufloat",
        GpuTextureFormat.Rg32uint => "rg32uint",
        GpuTextureFormat.Rg32sint => "rg32sint",
        GpuTextureFormat.Rg32float => "rg32float",
        GpuTextureFormat.Rgba16unorm => "rgba16unorm",
        GpuTextureFormat.Rgba16snorm => "rgba16snorm",
        GpuTextureFormat.Rgba16uint => "rgba16uint",
        GpuTextureFormat.Rgba16sint => "rgba16sint",
        GpuTextureFormat.Rgba16float => "rgba16float",
        GpuTextureFormat.Rgba32uint => "rgba32uint",
        GpuTextureFormat.Rgba32sint => "rgba32sint",
        GpuTextureFormat.Rgba32float => "rgba32float",
        GpuTextureFormat.Stencil8 => "stencil8",
        GpuTextureFormat.Depth16unorm => "depth16unorm",
        GpuTextureFormat.Depth24plus => "depth24plus",
        GpuTextureFormat.Depth24plusStencil8 => "depth24plus-stencil8",
        GpuTextureFormat.Depth32float => "depth32float",
        GpuTextureFormat.Depth32floatStencil8 => "depth32float-stencil8",
        GpuTextureFormat.Bc1RgbaUnorm => "bc1-rgba-unorm",
        GpuTextureFormat.Bc1RgbaUnormSrgb => "bc1-rgba-unorm-srgb",
        GpuTextureFormat.Bc2RgbaUnorm => "bc2-rgba-unorm",
        GpuTextureFormat.Bc2RgbaUnormSrgb => "bc2-rgba-unorm-srgb",
        GpuTextureFormat.Bc3RgbaUnorm => "bc3-rgba-unorm",
        GpuTextureFormat.Bc3RgbaUnormSrgb => "bc3-rgba-unorm-srgb",
        GpuTextureFormat.Bc4RUnorm => "bc4-r-unorm",
        GpuTextureFormat.Bc4RSnorm => "bc4-r-snorm",
        GpuTextureFormat.Bc5RgUnorm => "bc5-rg-unorm",
        GpuTextureFormat.Bc5RgSnorm => "bc5-rg-snorm",
        GpuTextureFormat.Bc6hRgbUfloat => "bc6h-rgb-ufloat",
        GpuTextureFormat.Bc6hRgbFloat => "bc6h-rgb-float",
        GpuTextureFormat.Bc7RgbaUnorm => "bc7-rgba-unorm",
        GpuTextureFormat.Bc7RgbaUnormSrgb => "bc7-rgba-unorm-srgb",
        GpuTextureFormat.Etc2Rgb8unorm => "etc2-rgb8unorm",
        GpuTextureFormat.Etc2Rgb8unormSrgb => "etc2-rgb8unorm-srgb",
        GpuTextureFormat.Etc2Rgb8a1unorm => "etc2-rgb8a1unorm",
        GpuTextureFormat.Etc2Rgb8a1unormSrgb => "etc2-rgb8a1unorm-srgb",
        GpuTextureFormat.Etc2Rgba8unorm => "etc2-rgba8unorm",
        GpuTextureFormat.Etc2Rgba8unormSrgb => "etc2-rgba8unorm-srgb",
        GpuTextureFormat.EacR11unorm => "eac-r11unorm",
        GpuTextureFormat.EacR11snorm => "eac-r11snorm",
        GpuTextureFormat.EacRg11unorm => "eac-rg11unorm",
        GpuTextureFormat.EacRg11snorm => "eac-rg11snorm",
        GpuTextureFormat.Astc4x4Unorm => "astc-4x4-unorm",
        GpuTextureFormat.Astc4x4UnormSrgb => "astc-4x4-unorm-srgb",
        GpuTextureFormat.Astc5x4Unorm => "astc-5x4-unorm",
        GpuTextureFormat.Astc5x4UnormSrgb => "astc-5x4-unorm-srgb",
        GpuTextureFormat.Astc5x5Unorm => "astc-5x5-unorm",
        GpuTextureFormat.Astc5x5UnormSrgb => "astc-5x5-unorm-srgb",
        GpuTextureFormat.Astc6x5Unorm => "astc-6x5-unorm",
        GpuTextureFormat.Astc6x5UnormSrgb => "astc-6x5-unorm-srgb",
        GpuTextureFormat.Astc6x6Unorm => "astc-6x6-unorm",
        GpuTextureFormat.Astc6x6UnormSrgb => "astc-6x6-unorm-srgb",
        GpuTextureFormat.Astc8x5Unorm => "astc-8x5-unorm",
        GpuTextureFormat.Astc8x5UnormSrgb => "astc-8x5-unorm-srgb",
        GpuTextureFormat.Astc8x6Unorm => "astc-8x6-unorm",
        GpuTextureFormat.Astc8x6UnormSrgb => "astc-8x6-unorm-srgb",
        GpuTextureFormat.Astc8x8Unorm => "astc-8x8-unorm",
        GpuTextureFormat.Astc8x8UnormSrgb => "astc-8x8-unorm-srgb",
        GpuTextureFormat.Astc10x5Unorm => "astc-10x5-unorm",
        GpuTextureFormat.Astc10x5UnormSrgb => "astc-10x5-unorm-srgb",
        GpuTextureFormat.Astc10x6Unorm => "astc-10x6-unorm",
        GpuTextureFormat.Astc10x6UnormSrgb => "astc-10x6-unorm-srgb",
        GpuTextureFormat.Astc10x8Unorm => "astc-10x8-unorm",
        GpuTextureFormat.Astc10x8UnormSrgb => "astc-10x8-unorm-srgb",
        GpuTextureFormat.Astc10x10Unorm => "astc-10x10-unorm",
        GpuTextureFormat.Astc10x10UnormSrgb => "astc-10x10-unorm-srgb",
        GpuTextureFormat.Astc12x10Unorm => "astc-12x10-unorm",
        GpuTextureFormat.Astc12x10UnormSrgb => "astc-12x10-unorm-srgb",
        GpuTextureFormat.Astc12x12Unorm => "astc-12x12-unorm",
        GpuTextureFormat.Astc12x12UnormSrgb => "astc-12x12-unorm-srgb",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuAddressMode value) => value switch
    {
        GpuAddressMode.ClampToEdge => "clamp-to-edge",
        GpuAddressMode.Repeat => "repeat",
        GpuAddressMode.MirrorRepeat => "mirror-repeat",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuFilterMode value) => value switch
    {
        GpuFilterMode.Nearest => "nearest",
        GpuFilterMode.Linear => "linear",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuMipmapFilterMode value) => value switch
    {
        GpuMipmapFilterMode.Nearest => "nearest",
        GpuMipmapFilterMode.Linear => "linear",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuCompareFunction value) => value switch
    {
        GpuCompareFunction.Never => "never",
        GpuCompareFunction.Less => "less",
        GpuCompareFunction.Equal => "equal",
        GpuCompareFunction.LessEqual => "less-equal",
        GpuCompareFunction.Greater => "greater",
        GpuCompareFunction.NotEqual => "not-equal",
        GpuCompareFunction.GreaterEqual => "greater-equal",
        GpuCompareFunction.Always => "always",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuBufferBindingType value) => value switch
    {
        GpuBufferBindingType.Uniform => "uniform",
        GpuBufferBindingType.Storage => "storage",
        GpuBufferBindingType.ReadOnlyStorage => "read-only-storage",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuSamplerBindingType value) => value switch
    {
        GpuSamplerBindingType.Filtering => "filtering",
        GpuSamplerBindingType.NonFiltering => "non-filtering",
        GpuSamplerBindingType.Comparison => "comparison",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuTextureSampleType value) => value switch
    {
        GpuTextureSampleType.Float => "float",
        GpuTextureSampleType.UnfilterableFloat => "unfilterable-float",
        GpuTextureSampleType.Depth => "depth",
        GpuTextureSampleType.Sint => "sint",
        GpuTextureSampleType.Uint => "uint",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuStorageTextureAccess value) => value switch
    {
        GpuStorageTextureAccess.WriteOnly => "write-only",
        GpuStorageTextureAccess.ReadOnly => "read-only",
        GpuStorageTextureAccess.ReadWrite => "read-write",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuCompilationMessageType value) => value switch
    {
        GpuCompilationMessageType.Error => "error",
        GpuCompilationMessageType.Warning => "warning",
        GpuCompilationMessageType.Info => "info",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuPipelineErrorReason value) => value switch
    {
        GpuPipelineErrorReason.Validation => "validation",
        GpuPipelineErrorReason.Internal => "internal",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuAutoLayoutMode value) => value switch
    {
        GpuAutoLayoutMode.Auto => "auto",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuPrimitiveTopology value) => value switch
    {
        GpuPrimitiveTopology.PointList => "point-list",
        GpuPrimitiveTopology.LineList => "line-list",
        GpuPrimitiveTopology.LineStrip => "line-strip",
        GpuPrimitiveTopology.TriangleList => "triangle-list",
        GpuPrimitiveTopology.TriangleStrip => "triangle-strip",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuFrontFace value) => value switch
    {
        GpuFrontFace.Ccw => "ccw",
        GpuFrontFace.Cw => "cw",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuCullMode value) => value switch
    {
        GpuCullMode.None => "none",
        GpuCullMode.Front => "front",
        GpuCullMode.Back => "back",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuBlendFactor value) => value switch
    {
        GpuBlendFactor.Zero => "zero",
        GpuBlendFactor.One => "one",
        GpuBlendFactor.Src => "src",
        GpuBlendFactor.OneMinusSrc => "one-minus-src",
        GpuBlendFactor.SrcAlpha => "src-alpha",
        GpuBlendFactor.OneMinusSrcAlpha => "one-minus-src-alpha",
        GpuBlendFactor.Dst => "dst",
        GpuBlendFactor.OneMinusDst => "one-minus-dst",
        GpuBlendFactor.DstAlpha => "dst-alpha",
        GpuBlendFactor.OneMinusDstAlpha => "one-minus-dst-alpha",
        GpuBlendFactor.SrcAlphaSaturated => "src-alpha-saturated",
        GpuBlendFactor.Constant => "constant",
        GpuBlendFactor.OneMinusConstant => "one-minus-constant",
        GpuBlendFactor.Src1 => "src1",
        GpuBlendFactor.OneMinusSrc1 => "one-minus-src1",
        GpuBlendFactor.Src1Alpha => "src1-alpha",
        GpuBlendFactor.OneMinusSrc1Alpha => "one-minus-src1-alpha",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuBlendOperation value) => value switch
    {
        GpuBlendOperation.Add => "add",
        GpuBlendOperation.Subtract => "subtract",
        GpuBlendOperation.ReverseSubtract => "reverse-subtract",
        GpuBlendOperation.Min => "min",
        GpuBlendOperation.Max => "max",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuStencilOperation value) => value switch
    {
        GpuStencilOperation.Keep => "keep",
        GpuStencilOperation.Zero => "zero",
        GpuStencilOperation.Replace => "replace",
        GpuStencilOperation.Invert => "invert",
        GpuStencilOperation.IncrementClamp => "increment-clamp",
        GpuStencilOperation.DecrementClamp => "decrement-clamp",
        GpuStencilOperation.IncrementWrap => "increment-wrap",
        GpuStencilOperation.DecrementWrap => "decrement-wrap",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuIndexFormat value) => value switch
    {
        GpuIndexFormat.Uint16 => "uint16",
        GpuIndexFormat.Uint32 => "uint32",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuVertexFormat value) => value switch
    {
        GpuVertexFormat.Uint8 => "uint8",
        GpuVertexFormat.Uint8x2 => "uint8x2",
        GpuVertexFormat.Uint8x4 => "uint8x4",
        GpuVertexFormat.Sint8 => "sint8",
        GpuVertexFormat.Sint8x2 => "sint8x2",
        GpuVertexFormat.Sint8x4 => "sint8x4",
        GpuVertexFormat.Unorm8 => "unorm8",
        GpuVertexFormat.Unorm8x2 => "unorm8x2",
        GpuVertexFormat.Unorm8x4 => "unorm8x4",
        GpuVertexFormat.Snorm8 => "snorm8",
        GpuVertexFormat.Snorm8x2 => "snorm8x2",
        GpuVertexFormat.Snorm8x4 => "snorm8x4",
        GpuVertexFormat.Uint16 => "uint16",
        GpuVertexFormat.Uint16x2 => "uint16x2",
        GpuVertexFormat.Uint16x4 => "uint16x4",
        GpuVertexFormat.Sint16 => "sint16",
        GpuVertexFormat.Sint16x2 => "sint16x2",
        GpuVertexFormat.Sint16x4 => "sint16x4",
        GpuVertexFormat.Unorm16 => "unorm16",
        GpuVertexFormat.Unorm16x2 => "unorm16x2",
        GpuVertexFormat.Unorm16x4 => "unorm16x4",
        GpuVertexFormat.Snorm16 => "snorm16",
        GpuVertexFormat.Snorm16x2 => "snorm16x2",
        GpuVertexFormat.Snorm16x4 => "snorm16x4",
        GpuVertexFormat.Float16 => "float16",
        GpuVertexFormat.Float16x2 => "float16x2",
        GpuVertexFormat.Float16x4 => "float16x4",
        GpuVertexFormat.Float32 => "float32",
        GpuVertexFormat.Float32x2 => "float32x2",
        GpuVertexFormat.Float32x3 => "float32x3",
        GpuVertexFormat.Float32x4 => "float32x4",
        GpuVertexFormat.Uint32 => "uint32",
        GpuVertexFormat.Uint32x2 => "uint32x2",
        GpuVertexFormat.Uint32x3 => "uint32x3",
        GpuVertexFormat.Uint32x4 => "uint32x4",
        GpuVertexFormat.Sint32 => "sint32",
        GpuVertexFormat.Sint32x2 => "sint32x2",
        GpuVertexFormat.Sint32x3 => "sint32x3",
        GpuVertexFormat.Sint32x4 => "sint32x4",
        GpuVertexFormat.Unorm1010102 => "unorm10-10-10-2",
        GpuVertexFormat.Unorm8x4Bgra => "unorm8x4-bgra",
        GpuVertexFormat.Snorm1010102 => "snorm10-10-10-2",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuVertexStepMode value) => value switch
    {
        GpuVertexStepMode.Vertex => "vertex",
        GpuVertexStepMode.Instance => "instance",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuLoadOp value) => value switch
    {
        GpuLoadOp.Load => "load",
        GpuLoadOp.Clear => "clear",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuStoreOp value) => value switch
    {
        GpuStoreOp.Store => "store",
        GpuStoreOp.Discard => "discard",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuQueryType value) => value switch
    {
        GpuQueryType.Occlusion => "occlusion",
        GpuQueryType.Timestamp => "timestamp",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuCanvasAlphaMode value) => value switch
    {
        GpuCanvasAlphaMode.Opaque => "opaque",
        GpuCanvasAlphaMode.Premultiplied => "premultiplied",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuDeviceLostReason value) => value switch
    {
        GpuDeviceLostReason.Unknown => "unknown",
        GpuDeviceLostReason.Destroyed => "destroyed",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static string ToIdlString(this GpuErrorFilter value) => value switch
    {
        GpuErrorFilter.Validation => "validation",
        GpuErrorFilter.OutOfMemory => "out-of-memory",
        GpuErrorFilter.Internal => "internal",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static GpuFeatureName? ParseFeatureName(string value) => value switch
    {
        "core-features-and-limits" => GpuFeatureName.CoreFeaturesAndLimits,
        "depth-clip-control" => GpuFeatureName.DepthClipControl,
        "depth32float-stencil8" => GpuFeatureName.Depth32floatStencil8,
        "texture-compression-bc" => GpuFeatureName.TextureCompressionBc,
        "texture-compression-bc-sliced-3d" => GpuFeatureName.TextureCompressionBcSliced3d,
        "texture-compression-etc2" => GpuFeatureName.TextureCompressionEtc2,
        "texture-compression-astc" => GpuFeatureName.TextureCompressionAstc,
        "texture-compression-astc-sliced-3d" => GpuFeatureName.TextureCompressionAstcSliced3d,
        "timestamp-query" => GpuFeatureName.TimestampQuery,
        "indirect-first-instance" => GpuFeatureName.IndirectFirstInstance,
        "shader-f16" => GpuFeatureName.ShaderF16,
        "rg11b10ufloat-renderable" => GpuFeatureName.Rg11b10ufloatRenderable,
        "bgra8unorm-storage" => GpuFeatureName.Bgra8unormStorage,
        "float32-filterable" => GpuFeatureName.Float32Filterable,
        "float32-blendable" => GpuFeatureName.Float32Blendable,
        "clip-distances" => GpuFeatureName.ClipDistances,
        "dual-source-blending" => GpuFeatureName.DualSourceBlending,
        "subgroups" => GpuFeatureName.Subgroups,
        "texture-formats-tier1" => GpuFeatureName.TextureFormatsTier1,
        "texture-formats-tier2" => GpuFeatureName.TextureFormatsTier2,
        "primitive-index" => GpuFeatureName.PrimitiveIndex,
        "texture-component-swizzle" => GpuFeatureName.TextureComponentSwizzle,
        "subgroup-size-control" => GpuFeatureName.SubgroupSizeControl,
        "texture-compression-unaligned" => GpuFeatureName.TextureCompressionUnaligned,
        "atomic-vec2u-min-max" => GpuFeatureName.AtomicVec2uMinMax,
        _ => null,
    };

    public static GpuTextureFormat? ParseTextureFormat(string value) => value switch
    {
        "r8unorm" => GpuTextureFormat.R8unorm,
        "r8snorm" => GpuTextureFormat.R8snorm,
        "r8uint" => GpuTextureFormat.R8uint,
        "r8sint" => GpuTextureFormat.R8sint,
        "r16unorm" => GpuTextureFormat.R16unorm,
        "r16snorm" => GpuTextureFormat.R16snorm,
        "r16uint" => GpuTextureFormat.R16uint,
        "r16sint" => GpuTextureFormat.R16sint,
        "r16float" => GpuTextureFormat.R16float,
        "rg8unorm" => GpuTextureFormat.Rg8unorm,
        "rg8snorm" => GpuTextureFormat.Rg8snorm,
        "rg8uint" => GpuTextureFormat.Rg8uint,
        "rg8sint" => GpuTextureFormat.Rg8sint,
        "r32uint" => GpuTextureFormat.R32uint,
        "r32sint" => GpuTextureFormat.R32sint,
        "r32float" => GpuTextureFormat.R32float,
        "rg16unorm" => GpuTextureFormat.Rg16unorm,
        "rg16snorm" => GpuTextureFormat.Rg16snorm,
        "rg16uint" => GpuTextureFormat.Rg16uint,
        "rg16sint" => GpuTextureFormat.Rg16sint,
        "rg16float" => GpuTextureFormat.Rg16float,
        "rgba8unorm" => GpuTextureFormat.Rgba8unorm,
        "rgba8unorm-srgb" => GpuTextureFormat.Rgba8unormSrgb,
        "rgba8snorm" => GpuTextureFormat.Rgba8snorm,
        "rgba8uint" => GpuTextureFormat.Rgba8uint,
        "rgba8sint" => GpuTextureFormat.Rgba8sint,
        "bgra8unorm" => GpuTextureFormat.Bgra8unorm,
        "bgra8unorm-srgb" => GpuTextureFormat.Bgra8unormSrgb,
        "rgb9e5ufloat" => GpuTextureFormat.Rgb9e5ufloat,
        "rgb10a2uint" => GpuTextureFormat.Rgb10a2uint,
        "rgb10a2unorm" => GpuTextureFormat.Rgb10a2unorm,
        "rg11b10ufloat" => GpuTextureFormat.Rg11b10ufloat,
        "rg32uint" => GpuTextureFormat.Rg32uint,
        "rg32sint" => GpuTextureFormat.Rg32sint,
        "rg32float" => GpuTextureFormat.Rg32float,
        "rgba16unorm" => GpuTextureFormat.Rgba16unorm,
        "rgba16snorm" => GpuTextureFormat.Rgba16snorm,
        "rgba16uint" => GpuTextureFormat.Rgba16uint,
        "rgba16sint" => GpuTextureFormat.Rgba16sint,
        "rgba16float" => GpuTextureFormat.Rgba16float,
        "rgba32uint" => GpuTextureFormat.Rgba32uint,
        "rgba32sint" => GpuTextureFormat.Rgba32sint,
        "rgba32float" => GpuTextureFormat.Rgba32float,
        "stencil8" => GpuTextureFormat.Stencil8,
        "depth16unorm" => GpuTextureFormat.Depth16unorm,
        "depth24plus" => GpuTextureFormat.Depth24plus,
        "depth24plus-stencil8" => GpuTextureFormat.Depth24plusStencil8,
        "depth32float" => GpuTextureFormat.Depth32float,
        "depth32float-stencil8" => GpuTextureFormat.Depth32floatStencil8,
        "bc1-rgba-unorm" => GpuTextureFormat.Bc1RgbaUnorm,
        "bc1-rgba-unorm-srgb" => GpuTextureFormat.Bc1RgbaUnormSrgb,
        "bc2-rgba-unorm" => GpuTextureFormat.Bc2RgbaUnorm,
        "bc2-rgba-unorm-srgb" => GpuTextureFormat.Bc2RgbaUnormSrgb,
        "bc3-rgba-unorm" => GpuTextureFormat.Bc3RgbaUnorm,
        "bc3-rgba-unorm-srgb" => GpuTextureFormat.Bc3RgbaUnormSrgb,
        "bc4-r-unorm" => GpuTextureFormat.Bc4RUnorm,
        "bc4-r-snorm" => GpuTextureFormat.Bc4RSnorm,
        "bc5-rg-unorm" => GpuTextureFormat.Bc5RgUnorm,
        "bc5-rg-snorm" => GpuTextureFormat.Bc5RgSnorm,
        "bc6h-rgb-ufloat" => GpuTextureFormat.Bc6hRgbUfloat,
        "bc6h-rgb-float" => GpuTextureFormat.Bc6hRgbFloat,
        "bc7-rgba-unorm" => GpuTextureFormat.Bc7RgbaUnorm,
        "bc7-rgba-unorm-srgb" => GpuTextureFormat.Bc7RgbaUnormSrgb,
        "etc2-rgb8unorm" => GpuTextureFormat.Etc2Rgb8unorm,
        "etc2-rgb8unorm-srgb" => GpuTextureFormat.Etc2Rgb8unormSrgb,
        "etc2-rgb8a1unorm" => GpuTextureFormat.Etc2Rgb8a1unorm,
        "etc2-rgb8a1unorm-srgb" => GpuTextureFormat.Etc2Rgb8a1unormSrgb,
        "etc2-rgba8unorm" => GpuTextureFormat.Etc2Rgba8unorm,
        "etc2-rgba8unorm-srgb" => GpuTextureFormat.Etc2Rgba8unormSrgb,
        "eac-r11unorm" => GpuTextureFormat.EacR11unorm,
        "eac-r11snorm" => GpuTextureFormat.EacR11snorm,
        "eac-rg11unorm" => GpuTextureFormat.EacRg11unorm,
        "eac-rg11snorm" => GpuTextureFormat.EacRg11snorm,
        "astc-4x4-unorm" => GpuTextureFormat.Astc4x4Unorm,
        "astc-4x4-unorm-srgb" => GpuTextureFormat.Astc4x4UnormSrgb,
        "astc-5x4-unorm" => GpuTextureFormat.Astc5x4Unorm,
        "astc-5x4-unorm-srgb" => GpuTextureFormat.Astc5x4UnormSrgb,
        "astc-5x5-unorm" => GpuTextureFormat.Astc5x5Unorm,
        "astc-5x5-unorm-srgb" => GpuTextureFormat.Astc5x5UnormSrgb,
        "astc-6x5-unorm" => GpuTextureFormat.Astc6x5Unorm,
        "astc-6x5-unorm-srgb" => GpuTextureFormat.Astc6x5UnormSrgb,
        "astc-6x6-unorm" => GpuTextureFormat.Astc6x6Unorm,
        "astc-6x6-unorm-srgb" => GpuTextureFormat.Astc6x6UnormSrgb,
        "astc-8x5-unorm" => GpuTextureFormat.Astc8x5Unorm,
        "astc-8x5-unorm-srgb" => GpuTextureFormat.Astc8x5UnormSrgb,
        "astc-8x6-unorm" => GpuTextureFormat.Astc8x6Unorm,
        "astc-8x6-unorm-srgb" => GpuTextureFormat.Astc8x6UnormSrgb,
        "astc-8x8-unorm" => GpuTextureFormat.Astc8x8Unorm,
        "astc-8x8-unorm-srgb" => GpuTextureFormat.Astc8x8UnormSrgb,
        "astc-10x5-unorm" => GpuTextureFormat.Astc10x5Unorm,
        "astc-10x5-unorm-srgb" => GpuTextureFormat.Astc10x5UnormSrgb,
        "astc-10x6-unorm" => GpuTextureFormat.Astc10x6Unorm,
        "astc-10x6-unorm-srgb" => GpuTextureFormat.Astc10x6UnormSrgb,
        "astc-10x8-unorm" => GpuTextureFormat.Astc10x8Unorm,
        "astc-10x8-unorm-srgb" => GpuTextureFormat.Astc10x8UnormSrgb,
        "astc-10x10-unorm" => GpuTextureFormat.Astc10x10Unorm,
        "astc-10x10-unorm-srgb" => GpuTextureFormat.Astc10x10UnormSrgb,
        "astc-12x10-unorm" => GpuTextureFormat.Astc12x10Unorm,
        "astc-12x10-unorm-srgb" => GpuTextureFormat.Astc12x10UnormSrgb,
        "astc-12x12-unorm" => GpuTextureFormat.Astc12x12Unorm,
        "astc-12x12-unorm-srgb" => GpuTextureFormat.Astc12x12UnormSrgb,
        _ => null,
    };
}
