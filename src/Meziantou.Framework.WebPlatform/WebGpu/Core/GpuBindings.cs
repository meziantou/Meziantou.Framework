#pragma warning disable MA0048 // File name must match type name: the resolved entries of the bind group layouts and of the bind groups
namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>The type of a binding (https://gpuweb.github.io/gpuweb/#binding-type).</summary>
internal enum GpuBindingKind
{
    UniformBuffer,
    StorageBuffer,
    ReadOnlyStorageBuffer,
    Sampler,
    SampledTexture,
    StorageTexture,
    ExternalTexture,
}

/// <summary>
/// A resolved entry of a bind group layout: two layouts are group-equivalent when their entries are equal
/// (https://gpuweb.github.io/gpuweb/#group-equivalent).
/// </summary>
internal sealed record GpuLayoutEntry(
    uint Binding,
    uint Visibility,
    GpuBindingKind Kind,
    bool HasDynamicOffset = false,
    ulong MinBindingSize = 0,
    GpuSamplerBindingType SamplerType = GpuSamplerBindingType.Filtering,
    GpuTextureSampleType SampleType = GpuTextureSampleType.Float,
    GpuTextureViewDimension ViewDimension = GpuTextureViewDimension.TwoD,
    bool Multisampled = false,
    GpuStorageTextureAccess Access = GpuStorageTextureAccess.WriteOnly,
    GpuTextureFormat StorageFormat = GpuTextureFormat.Rgba8unorm)
{
    public bool IsBuffer => Kind is GpuBindingKind.UniformBuffer or GpuBindingKind.StorageBuffer or GpuBindingKind.ReadOnlyStorageBuffer;

    public bool IsStorageBuffer => Kind is GpuBindingKind.StorageBuffer or GpuBindingKind.ReadOnlyStorageBuffer;
}

/// <summary>A resource of a bind group.</summary>
internal abstract record GpuBoundResource;

internal sealed record GpuBufferResource(GpuBuffer Buffer, ulong Offset, ulong Size) : GpuBoundResource;

internal sealed record GpuSamplerResource(GpuSampler Sampler) : GpuBoundResource;

internal sealed record GpuTextureResource(GpuTextureView View) : GpuBoundResource;

internal sealed record GpuExternalTextureResource(GpuExternalTexture? ExternalTexture, GpuTextureView? View) : GpuBoundResource;

/// <summary>The number of bindings of each type, per shader stage, checked against the binding slot limits (https://gpuweb.github.io/gpuweb/#exceeds-the-binding-slot-limits).</summary>
internal sealed class GpuBindingCounts
{
    private readonly int[][] _counts = [new int[5], new int[5], new int[5]];
    private int _dynamicUniformBuffers;
    private int _dynamicStorageBuffers;

    private const int SampledTextures = 0;
    private const int Samplers = 1;
    private const int StorageBuffers = 2;
    private const int StorageTextures = 3;
    private const int UniformBuffers = 4;

    public void Add(GpuLayoutEntry entry)
    {
        if (entry.HasDynamicOffset)
        {
            if (entry.Kind == GpuBindingKind.UniformBuffer)
            {
                _dynamicUniformBuffers++;
            }
            else
            {
                _dynamicStorageBuffers++;
            }
        }

        for (var stage = 0; stage < 3; stage++)
        {
            if ((entry.Visibility & (1u << stage)) == 0)
                continue;

            switch (entry.Kind)
            {
                case GpuBindingKind.UniformBuffer:
                    _counts[stage][UniformBuffers]++;
                    break;
                case GpuBindingKind.StorageBuffer or GpuBindingKind.ReadOnlyStorageBuffer:
                    _counts[stage][StorageBuffers]++;
                    break;
                case GpuBindingKind.Sampler:
                    _counts[stage][Samplers]++;
                    break;
                case GpuBindingKind.SampledTexture:
                    _counts[stage][SampledTextures]++;
                    break;
                case GpuBindingKind.StorageTexture:
                    _counts[stage][StorageTextures]++;
                    break;
                case GpuBindingKind.ExternalTexture:
                    _counts[stage][SampledTextures] += 4;
                    _counts[stage][Samplers]++;
                    _counts[stage][UniformBuffers]++;
                    break;
            }
        }
    }

    /// <summary>Returns the message of the first limit exceeded, or null.</summary>
    public string? Validate(GpuDevice device)
    {
        if ((ulong)_dynamicUniformBuffers > device.Limit(GpuLimit.MaxDynamicUniformBuffersPerPipelineLayout))
            return "The number of uniform buffers with dynamic offsets exceeds the maxDynamicUniformBuffersPerPipelineLayout limit.";

        if ((ulong)_dynamicStorageBuffers > device.Limit(GpuLimit.MaxDynamicStorageBuffersPerPipelineLayout))
            return "The number of storage buffers with dynamic offsets exceeds the maxDynamicStorageBuffersPerPipelineLayout limit.";

        for (var stage = 0; stage < 3; stage++)
        {
            if ((ulong)_counts[stage][SampledTextures] > device.Limit(GpuLimit.MaxSampledTexturesPerShaderStage))
                return "The number of sampled textures exceeds the maxSampledTexturesPerShaderStage limit.";

            if ((ulong)_counts[stage][Samplers] > device.Limit(GpuLimit.MaxSamplersPerShaderStage))
                return "The number of samplers exceeds the maxSamplersPerShaderStage limit.";

            if ((ulong)_counts[stage][StorageBuffers] > device.Limit(GpuLimit.MaxStorageBuffersPerShaderStage))
                return "The number of storage buffers exceeds the maxStorageBuffersPerShaderStage limit.";

            if ((ulong)_counts[stage][StorageTextures] > device.Limit(GpuLimit.MaxStorageTexturesPerShaderStage))
                return "The number of storage textures exceeds the maxStorageTexturesPerShaderStage limit.";

            if ((ulong)_counts[stage][UniformBuffers] > device.Limit(GpuLimit.MaxUniformBuffersPerShaderStage))
                return "The number of uniform buffers exceeds the maxUniformBuffersPerShaderStage limit.";
        }

        if ((ulong)_counts[0][StorageBuffers] > device.Limit(GpuLimit.MaxStorageBuffersInVertexStage))
            return "The number of storage buffers of the vertex stage exceeds the maxStorageBuffersInVertexStage limit.";

        if ((ulong)_counts[1][StorageBuffers] > device.Limit(GpuLimit.MaxStorageBuffersInFragmentStage))
            return "The number of storage buffers of the fragment stage exceeds the maxStorageBuffersInFragmentStage limit.";

        if ((ulong)_counts[0][StorageTextures] > device.Limit(GpuLimit.MaxStorageTexturesInVertexStage))
            return "The number of storage textures of the vertex stage exceeds the maxStorageTexturesInVertexStage limit.";

        if ((ulong)_counts[1][StorageTextures] > device.Limit(GpuLimit.MaxStorageTexturesInFragmentStage))
            return "The number of storage textures of the fragment stage exceeds the maxStorageTexturesInFragmentStage limit.";

        return null;
    }
}
