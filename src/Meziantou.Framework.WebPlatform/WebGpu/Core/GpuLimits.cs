namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>The limits of WebGPU (https://gpuweb.github.io/gpuweb/#limits), in the order of <see cref="GpuSupportedLimits"/>.</summary>
internal enum GpuLimit
{
    MaxTextureDimension1D,
    MaxTextureDimension2D,
    MaxTextureDimension3D,
    MaxTextureArrayLayers,
    MaxBindGroups,
    MaxBindGroupsPlusVertexBuffers,
    MaxImmediateSize,
    MaxBindingsPerBindGroup,
    MaxDynamicUniformBuffersPerPipelineLayout,
    MaxDynamicStorageBuffersPerPipelineLayout,
    MaxSampledTexturesPerShaderStage,
    MaxSamplersPerShaderStage,
    MaxStorageBuffersPerShaderStage,
    MaxStorageBuffersInVertexStage,
    MaxStorageBuffersInFragmentStage,
    MaxStorageTexturesPerShaderStage,
    MaxStorageTexturesInVertexStage,
    MaxStorageTexturesInFragmentStage,
    MaxUniformBuffersPerShaderStage,
    MaxUniformBufferBindingSize,
    MaxStorageBufferBindingSize,
    MinUniformBufferOffsetAlignment,
    MinStorageBufferOffsetAlignment,
    MaxVertexBuffers,
    MaxBufferSize,
    MaxVertexAttributes,
    MaxVertexBufferArrayStride,
    MaxInterStageShaderVariables,
    MaxColorAttachments,
    MaxColorAttachmentBytesPerSample,
    MaxComputeWorkgroupStorageSize,
    MaxComputeInvocationsPerWorkgroup,
    MaxComputeWorkgroupSizeX,
    MaxComputeWorkgroupSizeY,
    MaxComputeWorkgroupSizeZ,
    MaxComputeWorkgroupsPerDimension,
}

/// <summary>The names, default values and kinds of the limits (https://gpuweb.github.io/gpuweb/#limits).</summary>
internal static class GpuLimits
{
    public static readonly string[] Names =
    [
        "maxTextureDimension1D",
        "maxTextureDimension2D",
        "maxTextureDimension3D",
        "maxTextureArrayLayers",
        "maxBindGroups",
        "maxBindGroupsPlusVertexBuffers",
        "maxImmediateSize",
        "maxBindingsPerBindGroup",
        "maxDynamicUniformBuffersPerPipelineLayout",
        "maxDynamicStorageBuffersPerPipelineLayout",
        "maxSampledTexturesPerShaderStage",
        "maxSamplersPerShaderStage",
        "maxStorageBuffersPerShaderStage",
        "maxStorageBuffersInVertexStage",
        "maxStorageBuffersInFragmentStage",
        "maxStorageTexturesPerShaderStage",
        "maxStorageTexturesInVertexStage",
        "maxStorageTexturesInFragmentStage",
        "maxUniformBuffersPerShaderStage",
        "maxUniformBufferBindingSize",
        "maxStorageBufferBindingSize",
        "minUniformBufferOffsetAlignment",
        "minStorageBufferOffsetAlignment",
        "maxVertexBuffers",
        "maxBufferSize",
        "maxVertexAttributes",
        "maxVertexBufferArrayStride",
        "maxInterStageShaderVariables",
        "maxColorAttachments",
        "maxColorAttachmentBytesPerSample",
        "maxComputeWorkgroupStorageSize",
        "maxComputeInvocationsPerWorkgroup",
        "maxComputeWorkgroupSizeX",
        "maxComputeWorkgroupSizeY",
        "maxComputeWorkgroupSizeZ",
        "maxComputeWorkgroupsPerDimension",
    ];

    /// <summary>The default values: the limits of a device created without required limits.</summary>
    public static readonly ulong[] Defaults =
    [
        8192,
        8192,
        2048,
        256,
        4,
        24,
        64,
        1000,
        8,
        4,
        16,
        16,
        8,
        8,
        8,
        4,
        4,
        4,
        12,
        65536,
        134217728,
        256,
        256,
        8,
        268435456,
        16,
        2048,
        16,
        8,
        32,
        16384,
        256,
        256,
        256,
        64,
        65535,
    ];

    /// <summary>Whether the limit is an alignment (a lower value is better) rather than a maximum.</summary>
    public static bool IsAlignment(GpuLimit limit) => limit is GpuLimit.MinUniformBufferOffsetAlignment or GpuLimit.MinStorageBufferOffsetAlignment;

    /// <summary>Whether the value of the limit is an <c>unsigned long long</c> rather than an <c>unsigned long</c>.</summary>
    public static bool Is64Bit(GpuLimit limit) => limit is GpuLimit.MaxUniformBufferBindingSize or GpuLimit.MaxStorageBufferBindingSize or GpuLimit.MaxBufferSize;

    public static GpuLimit? Parse(string name)
    {
        var index = Array.IndexOf(Names, name);
        return index < 0 ? null : (GpuLimit)index;
    }
}
