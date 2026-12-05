#pragma warning disable MA0048 // File name must match type name: the bind group layouts, the bind groups and the pipeline layouts
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>The layout of a bind group: the type and the visibility of each binding.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpubindgrouplayout"/>
[IdlInterface("GPUBindGroupLayout", "https://gpuweb.github.io/gpuweb/#gpubindgrouplayout")]
public sealed class GpuBindGroupLayout : GpuObjectBase
{
    internal GpuBindGroupLayout(GpuDevice device, string? label, IEnumerable<GpuLayoutEntry> entries, object? exclusivePipeline)
        : base(device, label)
    {
        Entries = entries.OrderBy(static entry => entry.Binding).ToArray();
        ExclusivePipeline = exclusivePipeline;
        DynamicEntries = Entries.Where(static entry => entry.HasDynamicOffset).ToArray();
    }

    /// <summary>The entries, by binding number.</summary>
    internal GpuLayoutEntry[] Entries { get; }

    /// <summary>The entries with a dynamic offset, by binding number: the order of the dynamic offsets of <c>setBindGroup()</c>.</summary>
    internal GpuLayoutEntry[] DynamicEntries { get; }

    /// <summary>The pipeline whose default layout created this layout (https://gpuweb.github.io/gpuweb/#dom-gpubindgrouplayout-exclusivepipeline-slot).</summary>
    internal object? ExclusivePipeline { get; }

    internal GpuLayoutEntry? FindEntry(uint binding)
    {
        foreach (var entry in Entries)
        {
            if (entry.Binding == binding)
                return entry;
        }

        return null;
    }

    /// <summary>Whether two layouts are group-equivalent (https://gpuweb.github.io/gpuweb/#group-equivalent).</summary>
    internal bool IsEquivalentTo(GpuBindGroupLayout other) => ReferenceEquals(this, other) || (ExclusivePipeline == other.ExclusivePipeline && Entries.AsSpan().SequenceEqual(other.Entries));

    // https://gpuweb.github.io/gpuweb/#dom-gpudevice-createbindgrouplayout
    internal static GpuBindGroupLayout Create(GpuDevice device, GpuBindGroupLayoutDescriptor descriptor)
    {
        var entries = new List<GpuLayoutEntry>();
        var error = Resolve(device, descriptor, entries);
        var layout = new GpuBindGroupLayout(device, descriptor.Label, entries, exclusivePipeline: null);
        if (error is not null)
        {
            device.ValidationError(error);
            layout.Invalidate();
        }
        else if (device.IsLost)
        {
            layout.Invalidate();
        }

        return layout;
    }

    private static string? Resolve(GpuDevice device, GpuBindGroupLayoutDescriptor descriptor, List<GpuLayoutEntry> entries)
    {
        var features = device.EnabledFeatures;
        var bindings = new HashSet<uint>();
        var counts = new GpuBindingCounts();
        foreach (var entry in descriptor.Entries)
        {
            if (entry.Binding >= device.Limit(GpuLimit.MaxBindingsPerBindGroup))
                return $"The binding {entry.Binding} exceeds the maxBindingsPerBindGroup limit.";

            if (!bindings.Add(entry.Binding))
                return $"The binding {entry.Binding} is declared twice.";

            if ((entry.Visibility & ~7u) != 0)
                return $"The visibility of the binding {entry.Binding} contains unknown flags.";

            var memberCount = (entry.Buffer is null ? 0 : 1) + (entry.Sampler is null ? 0 : 1) + (entry.Texture is null ? 0 : 1) + (entry.StorageTexture is null ? 0 : 1) + (entry.ExternalTexture is null ? 0 : 1);
            if (memberCount != 1)
                return $"The binding {entry.Binding} must have exactly one of buffer, sampler, texture, storageTexture and externalTexture.";

            var vertex = (entry.Visibility & GpuShaderStage.Vertex) != 0;
            GpuLayoutEntry resolved;
            if (entry.Buffer is { } buffer)
            {
                var kind = buffer.Type switch
                {
                    GpuBufferBindingType.Uniform => GpuBindingKind.UniformBuffer,
                    GpuBufferBindingType.Storage => GpuBindingKind.StorageBuffer,
                    _ => GpuBindingKind.ReadOnlyStorageBuffer,
                };

                if (kind == GpuBindingKind.StorageBuffer && vertex)
                    return $"The storage buffer of the binding {entry.Binding} cannot be visible to the vertex stage.";

                resolved = new GpuLayoutEntry(entry.Binding, entry.Visibility, kind, buffer.HasDynamicOffset, buffer.MinBindingSize);
            }
            else if (entry.Sampler is { } sampler)
            {
                resolved = new GpuLayoutEntry(entry.Binding, entry.Visibility, GpuBindingKind.Sampler, SamplerType: sampler.Type);
            }
            else if (entry.Texture is { } texture)
            {
                if (texture.Multisampled)
                {
                    if (texture.ViewDimension != GpuTextureViewDimension.TwoD)
                        return $"The multisampled texture of the binding {entry.Binding} must have the view dimension '2d'.";

                    if (texture.SampleType == GpuTextureSampleType.Float)
                        return $"The multisampled texture of the binding {entry.Binding} cannot have the sample type 'float'.";
                }

                resolved = new GpuLayoutEntry(entry.Binding, entry.Visibility, GpuBindingKind.SampledTexture, SampleType: texture.SampleType, ViewDimension: texture.ViewDimension, Multisampled: texture.Multisampled);
            }
            else if (entry.StorageTexture is { } storageTexture)
            {
                if (storageTexture.ViewDimension is GpuTextureViewDimension.Cube or GpuTextureViewDimension.CubeArray)
                    return $"The storage texture of the binding {entry.Binding} cannot have a cube view dimension.";

                GpuTexture.RequireFormatFeature(device, storageTexture.Format);
                if (ValidateStorageTextureFormat(features, storageTexture.Format, storageTexture.Access) is { } formatError)
                    return formatError;

                if (vertex && storageTexture.Access != GpuStorageTextureAccess.ReadOnly)
                    return $"The writable storage texture of the binding {entry.Binding} cannot be visible to the vertex stage.";

                resolved = new GpuLayoutEntry(entry.Binding, entry.Visibility, GpuBindingKind.StorageTexture, ViewDimension: storageTexture.ViewDimension, Access: storageTexture.Access, StorageFormat: storageTexture.Format);
            }
            else
            {
                resolved = new GpuLayoutEntry(entry.Binding, entry.Visibility, GpuBindingKind.ExternalTexture);
            }

            counts.Add(resolved);
            entries.Add(resolved);
        }

        return counts.Validate(device);
    }

    /// <summary>Validates the format of a storage texture binding for its access mode.</summary>
    internal static string? ValidateStorageTextureFormat(IReadOnlySet<GpuFeatureName> features, GpuTextureFormat format, GpuStorageTextureAccess access)
    {
        var info = GpuFormats.Get(format);
        if (!info.IsStorageCapable(features))
            return $"The format '{format.ToIdlString()}' cannot be used for storage textures.";

        if (access == GpuStorageTextureAccess.ReadWrite && !info.IsReadWriteStorageCapable(features))
            return $"The format '{format.ToIdlString()}' cannot be used for read-write storage textures.";

        // The feature bgra8unorm-storage only allows the write-only storage textures
        if (format == GpuTextureFormat.Bgra8unorm && access != GpuStorageTextureAccess.WriteOnly)
            return "The format 'bgra8unorm' can only be used for write-only storage textures.";

        return null;
    }
}

/// <summary>The layout of the bind groups of a pipeline.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpupipelinelayout"/>
[IdlInterface("GPUPipelineLayout", "https://gpuweb.github.io/gpuweb/#gpupipelinelayout")]
public sealed class GpuPipelineLayout : GpuObjectBase
{
    internal GpuPipelineLayout(GpuDevice device, string? label, GpuBindGroupLayout[] bindGroupLayouts, uint immediateSize)
        : base(device, label)
    {
        BindGroupLayouts = bindGroupLayouts;
        ImmediateSize = immediateSize;
    }

    /// <summary>The bind group layouts (an empty layout for a null entry of the descriptor).</summary>
    internal GpuBindGroupLayout[] BindGroupLayouts { get; }

    internal uint ImmediateSize { get; }

    // https://gpuweb.github.io/gpuweb/#dom-gpudevice-createpipelinelayout
    internal static GpuPipelineLayout Create(GpuDevice device, GpuPipelineLayoutDescriptor descriptor)
    {
        var layouts = descriptor.BindGroupLayouts.Select(layout => layout ?? new GpuBindGroupLayout(device, null, [], exclusivePipeline: null)).ToArray();
        var pipelineLayout = new GpuPipelineLayout(device, descriptor.Label, layouts, descriptor.ImmediateSize);
        var error = Validate(device, descriptor, layouts);
        if (error is not null)
        {
            device.ValidationError(error);
            pipelineLayout.Invalidate();
        }
        else if (device.IsLost)
        {
            pipelineLayout.Invalidate();
        }

        return pipelineLayout;
    }

    private static string? Validate(GpuDevice device, GpuPipelineLayoutDescriptor descriptor, GpuBindGroupLayout[] layouts)
    {
        if ((ulong)layouts.Length > device.Limit(GpuLimit.MaxBindGroups))
            return $"The number of bind group layouts ({layouts.Length}) exceeds the maxBindGroups limit.";

        var counts = new GpuBindingCounts();
        foreach (var layout in layouts)
        {
            if (!layout.IsValidToUseWith(device))
                return $"{layout.Describe()} is invalid.";

            if (layout.ExclusivePipeline is not null)
                return $"{layout.Describe()} was created by the default layout of a pipeline.";

            foreach (var entry in layout.Entries)
            {
                counts.Add(entry);
            }
        }

        if (descriptor.ImmediateSize % 4 != 0)
            return "The immediateSize must be a multiple of 4.";

        if (descriptor.ImmediateSize > device.Limit(GpuLimit.MaxImmediateSize))
            return "The immediateSize exceeds the maxImmediateSize limit.";

        return counts.Validate(device);
    }
}

/// <summary>A bind group: the resources bound to the bindings of a layout.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpubindgroup"/>
[IdlInterface("GPUBindGroup", "https://gpuweb.github.io/gpuweb/#gpubindgroup")]
public sealed class GpuBindGroup : GpuObjectBase
{
    private GpuBindGroup(GpuDevice device, string? label, GpuBindGroupLayout layout)
        : base(device, label)
    {
        Layout = layout;
    }

    internal GpuBindGroupLayout Layout { get; }

    /// <summary>The resources, by binding number.</summary>
    internal Dictionary<uint, GpuBoundResource> Resources { get; } = [];

    // https://gpuweb.github.io/gpuweb/#dom-gpudevice-createbindgroup
    internal static GpuBindGroup Create(GpuDevice device, GpuBindGroupDescriptor descriptor)
    {
        var group = new GpuBindGroup(device, descriptor.Label, descriptor.Layout);
        var error = group.Resolve(descriptor);
        if (error is not null)
        {
            device.ValidationError(error);
            group.Invalidate();
        }
        else if (device.IsLost)
        {
            group.Invalidate();
        }

        return group;
    }

    private string? Resolve(GpuBindGroupDescriptor descriptor)
    {
        var device = Device;
        var features = device.EnabledFeatures;
        if (!Layout.IsValidToUseWith(device))
            return $"{Layout.Describe()} is invalid.";

        if (descriptor.Entries.Count != Layout.Entries.Length)
            return $"The number of entries ({descriptor.Entries.Count}) is not the number of entries of the layout ({Layout.Entries.Length}).";

        foreach (var entry in descriptor.Entries)
        {
            if (Layout.FindEntry(entry.Binding) is not { } layoutEntry)
                return $"The layout has no binding {entry.Binding}.";

            if (Resources.ContainsKey(entry.Binding))
                return $"The binding {entry.Binding} is set twice.";

            var (resource, error) = ResolveResource(device, features, layoutEntry, entry.Resource.Value);
            if (error is not null)
                return error;

            Resources[entry.Binding] = resource!;
        }

        return null;
    }

    private static (GpuBoundResource? Resource, string? Error) ResolveResource(GpuDevice device, IReadOnlySet<GpuFeatureName> features, GpuLayoutEntry layoutEntry, object value)
    {
        var binding = layoutEntry.Binding;
        switch (layoutEntry.Kind)
        {
            case GpuBindingKind.Sampler:
            {
                if (value is not GpuSampler sampler)
                    return (null, $"The resource of the binding {binding} must be a GPUSampler.");

                if (!sampler.IsValidToUseWith(device))
                    return (null, $"{sampler.Describe()} is invalid.");

                var valid = layoutEntry.SamplerType switch
                {
                    GpuSamplerBindingType.Filtering => !sampler.IsComparison,
                    GpuSamplerBindingType.NonFiltering => !sampler.IsComparison && !sampler.IsFiltering,
                    _ => sampler.IsComparison,
                };

                return valid ? (new GpuSamplerResource(sampler), null) : (null, $"{sampler.Describe()} does not match the sampler type '{layoutEntry.SamplerType.ToIdlString()}' of the binding {binding}.");
            }

            case GpuBindingKind.SampledTexture or GpuBindingKind.StorageTexture:
            {
                var view = value switch
                {
                    GpuTextureView textureView => textureView,
                    GpuTexture texture => texture.GetDefaultView(),
                    _ => null,
                };

                if (view is null)
                    return (null, $"The resource of the binding {binding} must be a GPUTextureView.");

                if (!view.IsValidToUseWith(device))
                    return (null, $"{view.Describe()} is invalid.");

                if (view.Dimension != layoutEntry.ViewDimension)
                    return (null, $"The dimension of the view '{view.Dimension.ToIdlString()}' does not match the view dimension '{layoutEntry.ViewDimension.ToIdlString()}' of the binding {binding}.");

                var info = view.FormatInfo;
                if (layoutEntry.Kind == GpuBindingKind.SampledTexture)
                {
                    if ((view.Usage & GpuTextureUsage.TextureBinding) == 0)
                        return (null, $"The view of the binding {binding} does not have the TEXTURE_BINDING usage.");

                    if (info.Kind == GpuFormatKind.DepthStencil)
                        return (null, $"The view of the binding {binding} must select one aspect of its depth-stencil format.");

                    if (!IsSampleTypeCompatible(info, features, layoutEntry.SampleType))
                        return (null, $"The format of the view '{view.Format.ToIdlString()}' is not compatible with the sample type '{layoutEntry.SampleType.ToIdlString()}' of the binding {binding}.");

                    if ((view.Texture.SampleCount > 1) != layoutEntry.Multisampled)
                        return (null, $"The multisampling of the view does not match the binding {binding}.");
                }
                else
                {
                    if ((view.Usage & GpuTextureUsage.StorageBinding) == 0)
                        return (null, $"The view of the binding {binding} does not have the STORAGE_BINDING usage.");

                    if (view.Swizzle != "rgba")
                        return (null, $"The view of the storage texture of the binding {binding} cannot have a swizzle.");

                    if (view.Format != layoutEntry.StorageFormat)
                        return (null, $"The format of the view '{view.Format.ToIdlString()}' is not the format '{layoutEntry.StorageFormat.ToIdlString()}' of the binding {binding}.");

                    if (view.MipLevelCount != 1)
                        return (null, $"The view of the storage texture of the binding {binding} must have one mip level.");
                }

                return (new GpuTextureResource(view), null);
            }

            case GpuBindingKind.ExternalTexture:
            {
                if (value is GpuExternalTexture externalTexture)
                    return externalTexture.IsValidToUseWith(device) ? (new GpuExternalTextureResource(externalTexture, null), null) : (null, $"{externalTexture.Describe()} is invalid.");

                var view = value switch
                {
                    GpuTextureView textureView => textureView,
                    GpuTexture texture => texture.GetDefaultView(),
                    _ => null,
                };

                if (view is null)
                    return (null, $"The resource of the binding {binding} must be a GPUExternalTexture or a GPUTextureView.");

                if (!view.IsValidToUseWith(device))
                    return (null, $"{view.Describe()} is invalid.");

                if (view.Dimension != GpuTextureViewDimension.TwoD || view.MipLevelCount != 1 || view.Texture.SampleCount != 1 || (view.Usage & GpuTextureUsage.TextureBinding) == 0
                    || view.Format is not (GpuTextureFormat.Rgba8unorm or GpuTextureFormat.Bgra8unorm or GpuTextureFormat.Rgba16float))
                {
                    return (null, $"The view of the external texture of the binding {binding} is not a single 2D mip level of a rgba8unorm, bgra8unorm or rgba16float texture.");
                }

                return (new GpuExternalTextureResource(null, view), null);
            }

            default:
            {
                var (buffer, offset, size) = value switch
                {
                    GpuBuffer whole => (whole, 0UL, (ulong?)null),
                    GpuBufferBinding bufferBinding => (bufferBinding.Buffer, bufferBinding.Offset, bufferBinding.Size),
                    _ => (null, 0UL, null),
                };

                if (buffer is null)
                    return (null, $"The resource of the binding {binding} must be a GPUBuffer or a GPUBufferBinding.");

                if (!buffer.IsValidToUseWith(device))
                    return (null, $"{buffer.Describe()} is invalid.");

                if (offset > buffer.Size)
                    return (null, $"The offset of the binding {binding} ({offset}) is out of the bounds of the buffer.");

                var boundSize = size ?? buffer.Size - offset;
                if (boundSize > buffer.Size - offset)
                    return (null, $"The range of the binding {binding} is out of the bounds of the buffer.");

                if (boundSize == 0)
                    return (null, $"The size of the binding {binding} must not be 0.");

                if (layoutEntry.Kind == GpuBindingKind.UniformBuffer)
                {
                    if ((buffer.Usage & GpuBufferUsage.Uniform) == 0)
                        return (null, $"{buffer.Describe()} does not have the UNIFORM usage.");

                    if (boundSize > device.Limit(GpuLimit.MaxUniformBufferBindingSize))
                        return (null, $"The size of the binding {binding} exceeds the maxUniformBufferBindingSize limit.");

                    if (offset % device.Limit(GpuLimit.MinUniformBufferOffsetAlignment) != 0)
                        return (null, $"The offset of the binding {binding} is not a multiple of the minUniformBufferOffsetAlignment limit.");
                }
                else
                {
                    if ((buffer.Usage & GpuBufferUsage.Storage) == 0)
                        return (null, $"{buffer.Describe()} does not have the STORAGE usage.");

                    if (boundSize > device.Limit(GpuLimit.MaxStorageBufferBindingSize))
                        return (null, $"The size of the binding {binding} exceeds the maxStorageBufferBindingSize limit.");

                    if (boundSize % 4 != 0)
                        return (null, $"The size of the storage buffer binding {binding} must be a multiple of 4.");

                    if (offset % device.Limit(GpuLimit.MinStorageBufferOffsetAlignment) != 0)
                        return (null, $"The offset of the binding {binding} is not a multiple of the minStorageBufferOffsetAlignment limit.");
                }

                if (boundSize < layoutEntry.MinBindingSize)
                    return (null, $"The size of the binding {binding} is smaller than its minBindingSize.");

                return (new GpuBufferResource(buffer, offset, boundSize), null);
            }
        }
    }

    /// <summary>Whether a format can be bound with a sample type (https://gpuweb.github.io/gpuweb/#texture-format-caps).</summary>
    internal static bool IsSampleTypeCompatible(GpuFormatInfo info, IReadOnlySet<GpuFeatureName> features, GpuTextureSampleType sampleType) => info.SampleType switch
    {
        GpuFormatSampleType.Float => sampleType is GpuTextureSampleType.Float or GpuTextureSampleType.UnfilterableFloat,
        GpuFormatSampleType.UnfilterableFloat => sampleType == GpuTextureSampleType.UnfilterableFloat || (sampleType == GpuTextureSampleType.Float && features.Contains(GpuFeatureName.Float32Filterable)),
        GpuFormatSampleType.Uint => sampleType == GpuTextureSampleType.Uint,
        GpuFormatSampleType.Sint => sampleType == GpuTextureSampleType.Sint,
        _ => info.Kind == GpuFormatKind.Stencil ? sampleType == GpuTextureSampleType.Uint : sampleType is GpuTextureSampleType.Depth or GpuTextureSampleType.UnfilterableFloat,
    };
}
