namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>The limits of an adapter or of a device (<c>GPUSupportedLimits</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpusupportedlimits"/>
[IdlInterface("GPUSupportedLimits", "https://gpuweb.github.io/gpuweb/#gpusupportedlimits")]
public sealed class GpuSupportedLimits
{
    private readonly ulong[] _values;

    internal GpuSupportedLimits(ulong[] values) => _values = values;

    /// <summary>Gets the <c>maxTextureDimension1D</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxtexturedimension1d"/>
    [IdlMember("maxTextureDimension1D", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxtexturedimension1d")]
    public uint MaxTextureDimension1D => (uint)_values[(int)GpuLimit.MaxTextureDimension1D];

    /// <summary>Gets the <c>maxTextureDimension2D</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxtexturedimension2d"/>
    [IdlMember("maxTextureDimension2D", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxtexturedimension2d")]
    public uint MaxTextureDimension2D => (uint)_values[(int)GpuLimit.MaxTextureDimension2D];

    /// <summary>Gets the <c>maxTextureDimension3D</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxtexturedimension3d"/>
    [IdlMember("maxTextureDimension3D", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxtexturedimension3d")]
    public uint MaxTextureDimension3D => (uint)_values[(int)GpuLimit.MaxTextureDimension3D];

    /// <summary>Gets the <c>maxTextureArrayLayers</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxtexturearraylayers"/>
    [IdlMember("maxTextureArrayLayers", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxtexturearraylayers")]
    public uint MaxTextureArrayLayers => (uint)_values[(int)GpuLimit.MaxTextureArrayLayers];

    /// <summary>Gets the <c>maxBindGroups</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxbindgroups"/>
    [IdlMember("maxBindGroups", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxbindgroups")]
    public uint MaxBindGroups => (uint)_values[(int)GpuLimit.MaxBindGroups];

    /// <summary>Gets the <c>maxBindGroupsPlusVertexBuffers</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxbindgroupsplusvertexbuffers"/>
    [IdlMember("maxBindGroupsPlusVertexBuffers", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxbindgroupsplusvertexbuffers")]
    public uint MaxBindGroupsPlusVertexBuffers => (uint)_values[(int)GpuLimit.MaxBindGroupsPlusVertexBuffers];

    /// <summary>Gets the <c>maxImmediateSize</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maximmediatesize"/>
    [IdlMember("maxImmediateSize", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maximmediatesize")]
    public uint MaxImmediateSize => (uint)_values[(int)GpuLimit.MaxImmediateSize];

    /// <summary>Gets the <c>maxBindingsPerBindGroup</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxbindingsperbindgroup"/>
    [IdlMember("maxBindingsPerBindGroup", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxbindingsperbindgroup")]
    public uint MaxBindingsPerBindGroup => (uint)_values[(int)GpuLimit.MaxBindingsPerBindGroup];

    /// <summary>Gets the <c>maxDynamicUniformBuffersPerPipelineLayout</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxdynamicuniformbuffersperpipelinelayout"/>
    [IdlMember("maxDynamicUniformBuffersPerPipelineLayout", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxdynamicuniformbuffersperpipelinelayout")]
    public uint MaxDynamicUniformBuffersPerPipelineLayout => (uint)_values[(int)GpuLimit.MaxDynamicUniformBuffersPerPipelineLayout];

    /// <summary>Gets the <c>maxDynamicStorageBuffersPerPipelineLayout</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxdynamicstoragebuffersperpipelinelayout"/>
    [IdlMember("maxDynamicStorageBuffersPerPipelineLayout", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxdynamicstoragebuffersperpipelinelayout")]
    public uint MaxDynamicStorageBuffersPerPipelineLayout => (uint)_values[(int)GpuLimit.MaxDynamicStorageBuffersPerPipelineLayout];

    /// <summary>Gets the <c>maxSampledTexturesPerShaderStage</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxsampledtexturespershaderstage"/>
    [IdlMember("maxSampledTexturesPerShaderStage", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxsampledtexturespershaderstage")]
    public uint MaxSampledTexturesPerShaderStage => (uint)_values[(int)GpuLimit.MaxSampledTexturesPerShaderStage];

    /// <summary>Gets the <c>maxSamplersPerShaderStage</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxsamplerspershaderstage"/>
    [IdlMember("maxSamplersPerShaderStage", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxsamplerspershaderstage")]
    public uint MaxSamplersPerShaderStage => (uint)_values[(int)GpuLimit.MaxSamplersPerShaderStage];

    /// <summary>Gets the <c>maxStorageBuffersPerShaderStage</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxstoragebufferspershaderstage"/>
    [IdlMember("maxStorageBuffersPerShaderStage", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxstoragebufferspershaderstage")]
    public uint MaxStorageBuffersPerShaderStage => (uint)_values[(int)GpuLimit.MaxStorageBuffersPerShaderStage];

    /// <summary>Gets the <c>maxStorageBuffersInVertexStage</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxstoragebuffersinvertexstage"/>
    [IdlMember("maxStorageBuffersInVertexStage", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxstoragebuffersinvertexstage")]
    public uint MaxStorageBuffersInVertexStage => (uint)_values[(int)GpuLimit.MaxStorageBuffersInVertexStage];

    /// <summary>Gets the <c>maxStorageBuffersInFragmentStage</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxstoragebuffersinfragmentstage"/>
    [IdlMember("maxStorageBuffersInFragmentStage", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxstoragebuffersinfragmentstage")]
    public uint MaxStorageBuffersInFragmentStage => (uint)_values[(int)GpuLimit.MaxStorageBuffersInFragmentStage];

    /// <summary>Gets the <c>maxStorageTexturesPerShaderStage</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxstoragetexturespershaderstage"/>
    [IdlMember("maxStorageTexturesPerShaderStage", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxstoragetexturespershaderstage")]
    public uint MaxStorageTexturesPerShaderStage => (uint)_values[(int)GpuLimit.MaxStorageTexturesPerShaderStage];

    /// <summary>Gets the <c>maxStorageTexturesInVertexStage</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxstoragetexturesinvertexstage"/>
    [IdlMember("maxStorageTexturesInVertexStage", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxstoragetexturesinvertexstage")]
    public uint MaxStorageTexturesInVertexStage => (uint)_values[(int)GpuLimit.MaxStorageTexturesInVertexStage];

    /// <summary>Gets the <c>maxStorageTexturesInFragmentStage</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxstoragetexturesinfragmentstage"/>
    [IdlMember("maxStorageTexturesInFragmentStage", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxstoragetexturesinfragmentstage")]
    public uint MaxStorageTexturesInFragmentStage => (uint)_values[(int)GpuLimit.MaxStorageTexturesInFragmentStage];

    /// <summary>Gets the <c>maxUniformBuffersPerShaderStage</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxuniformbufferspershaderstage"/>
    [IdlMember("maxUniformBuffersPerShaderStage", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxuniformbufferspershaderstage")]
    public uint MaxUniformBuffersPerShaderStage => (uint)_values[(int)GpuLimit.MaxUniformBuffersPerShaderStage];

    /// <summary>Gets the <c>maxUniformBufferBindingSize</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxuniformbufferbindingsize"/>
    [IdlMember("maxUniformBufferBindingSize", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxuniformbufferbindingsize")]
    public ulong MaxUniformBufferBindingSize => _values[(int)GpuLimit.MaxUniformBufferBindingSize];

    /// <summary>Gets the <c>maxStorageBufferBindingSize</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxstoragebufferbindingsize"/>
    [IdlMember("maxStorageBufferBindingSize", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxstoragebufferbindingsize")]
    public ulong MaxStorageBufferBindingSize => _values[(int)GpuLimit.MaxStorageBufferBindingSize];

    /// <summary>Gets the <c>minUniformBufferOffsetAlignment</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-minuniformbufferoffsetalignment"/>
    [IdlMember("minUniformBufferOffsetAlignment", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-minuniformbufferoffsetalignment")]
    public uint MinUniformBufferOffsetAlignment => (uint)_values[(int)GpuLimit.MinUniformBufferOffsetAlignment];

    /// <summary>Gets the <c>minStorageBufferOffsetAlignment</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-minstoragebufferoffsetalignment"/>
    [IdlMember("minStorageBufferOffsetAlignment", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-minstoragebufferoffsetalignment")]
    public uint MinStorageBufferOffsetAlignment => (uint)_values[(int)GpuLimit.MinStorageBufferOffsetAlignment];

    /// <summary>Gets the <c>maxVertexBuffers</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxvertexbuffers"/>
    [IdlMember("maxVertexBuffers", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxvertexbuffers")]
    public uint MaxVertexBuffers => (uint)_values[(int)GpuLimit.MaxVertexBuffers];

    /// <summary>Gets the <c>maxBufferSize</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxbuffersize"/>
    [IdlMember("maxBufferSize", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxbuffersize")]
    public ulong MaxBufferSize => _values[(int)GpuLimit.MaxBufferSize];

    /// <summary>Gets the <c>maxVertexAttributes</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxvertexattributes"/>
    [IdlMember("maxVertexAttributes", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxvertexattributes")]
    public uint MaxVertexAttributes => (uint)_values[(int)GpuLimit.MaxVertexAttributes];

    /// <summary>Gets the <c>maxVertexBufferArrayStride</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxvertexbufferarraystride"/>
    [IdlMember("maxVertexBufferArrayStride", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxvertexbufferarraystride")]
    public uint MaxVertexBufferArrayStride => (uint)_values[(int)GpuLimit.MaxVertexBufferArrayStride];

    /// <summary>Gets the <c>maxInterStageShaderVariables</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxinterstageshadervariables"/>
    [IdlMember("maxInterStageShaderVariables", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxinterstageshadervariables")]
    public uint MaxInterStageShaderVariables => (uint)_values[(int)GpuLimit.MaxInterStageShaderVariables];

    /// <summary>Gets the <c>maxColorAttachments</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxcolorattachments"/>
    [IdlMember("maxColorAttachments", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxcolorattachments")]
    public uint MaxColorAttachments => (uint)_values[(int)GpuLimit.MaxColorAttachments];

    /// <summary>Gets the <c>maxColorAttachmentBytesPerSample</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxcolorattachmentbytespersample"/>
    [IdlMember("maxColorAttachmentBytesPerSample", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxcolorattachmentbytespersample")]
    public uint MaxColorAttachmentBytesPerSample => (uint)_values[(int)GpuLimit.MaxColorAttachmentBytesPerSample];

    /// <summary>Gets the <c>maxComputeWorkgroupStorageSize</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxcomputeworkgroupstoragesize"/>
    [IdlMember("maxComputeWorkgroupStorageSize", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxcomputeworkgroupstoragesize")]
    public uint MaxComputeWorkgroupStorageSize => (uint)_values[(int)GpuLimit.MaxComputeWorkgroupStorageSize];

    /// <summary>Gets the <c>maxComputeInvocationsPerWorkgroup</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxcomputeinvocationsperworkgroup"/>
    [IdlMember("maxComputeInvocationsPerWorkgroup", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxcomputeinvocationsperworkgroup")]
    public uint MaxComputeInvocationsPerWorkgroup => (uint)_values[(int)GpuLimit.MaxComputeInvocationsPerWorkgroup];

    /// <summary>Gets the <c>maxComputeWorkgroupSizeX</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxcomputeworkgroupsizex"/>
    [IdlMember("maxComputeWorkgroupSizeX", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxcomputeworkgroupsizex")]
    public uint MaxComputeWorkgroupSizeX => (uint)_values[(int)GpuLimit.MaxComputeWorkgroupSizeX];

    /// <summary>Gets the <c>maxComputeWorkgroupSizeY</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxcomputeworkgroupsizey"/>
    [IdlMember("maxComputeWorkgroupSizeY", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxcomputeworkgroupsizey")]
    public uint MaxComputeWorkgroupSizeY => (uint)_values[(int)GpuLimit.MaxComputeWorkgroupSizeY];

    /// <summary>Gets the <c>maxComputeWorkgroupSizeZ</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxcomputeworkgroupsizez"/>
    [IdlMember("maxComputeWorkgroupSizeZ", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxcomputeworkgroupsizez")]
    public uint MaxComputeWorkgroupSizeZ => (uint)_values[(int)GpuLimit.MaxComputeWorkgroupSizeZ];

    /// <summary>Gets the <c>maxComputeWorkgroupsPerDimension</c> limit.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxcomputeworkgroupsperdimension"/>
    [IdlMember("maxComputeWorkgroupsPerDimension", "https://gpuweb.github.io/gpuweb/#dom-supported-limits-maxcomputeworkgroupsperdimension")]
    public uint MaxComputeWorkgroupsPerDimension => (uint)_values[(int)GpuLimit.MaxComputeWorkgroupsPerDimension];

    internal ulong this[GpuLimit limit] => _values[(int)limit];
}
