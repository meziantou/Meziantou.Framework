using System.ComponentModel;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>The base of the pass encoders (the <c>GPUBindingCommandsMixin</c> mixin): the bind groups and the immediate data.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpubindingcommandsmixin"/>
[IdlInterface("GPUBindingCommandsMixin", "https://gpuweb.github.io/gpuweb/#gpubindingcommandsmixin")]
public abstract class GpuBindingCommandsMixin : GpuDebugCommandsMixin
{
    private protected GpuBindingCommandsMixin(GpuDevice device, string? label)
        : base(device, label)
    {
        BindGroups = new GpuBoundGroup?[(int)device.Limit(GpuLimit.MaxBindGroups)];
        Immediates = new byte[device.Limit(GpuLimit.MaxImmediateSize)];
        _immediateSlotsSet = new bool[Immediates.Length / 4];
    }

    /// <summary>The 4-byte slots of the immediate data set by <c>setImmediates()</c>.</summary>
    private readonly bool[] _immediateSlotsSet;

    /// <summary>The bind groups set by <c>setBindGroup()</c>.</summary>
    internal GpuBoundGroup?[] BindGroups { get; }

    /// <summary>The immediate data set by <c>setImmediates()</c>.</summary>
    internal byte[] Immediates { get; private set; }

    /// <summary>The resources used by the commands of the pass.</summary>
    internal GpuResourceSet Resources { get; } = new();

    /// <summary>Sets a bind group.</summary>
    /// <param name="index">The index of the bind group.</param>
    /// <param name="bindGroup">The bind group, or null to unset it.</param>
    /// <param name="dynamicOffsets">The dynamic offsets of the buffers of the bind group, in the order of their bindings.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubindingcommandsmixin-setbindgroup"/>
    [IdlMember("setBindGroup", "https://gpuweb.github.io/gpuweb/#dom-gpubindingcommandsmixin-setbindgroup")]
    public void SetBindGroup(uint index, GpuBindGroup? bindGroup, IReadOnlyList<uint>? dynamicOffsets = null) => SetBindGroupCore(index, bindGroup, dynamicOffsets is null ? [] : [.. dynamicOffsets]);

    /// <summary>Sets a bind group, with dynamic offsets read from an array.</summary>
    /// <param name="index">The index of the bind group.</param>
    /// <param name="bindGroup">The bind group, or null to unset it.</param>
    /// <param name="dynamicOffsetsData">The array of the dynamic offsets.</param>
    /// <param name="dynamicOffsetsDataStart">The index of the first dynamic offset in the array.</param>
    /// <param name="dynamicOffsetsDataLength">The number of dynamic offsets.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubindingcommandsmixin-setbindgroup-index-bindgroup-dynamicoffsetsdata-dynamicoffsetsdatastart-dynamicoffsetsdatalength"/>
    [IdlMember("setBindGroup", "https://gpuweb.github.io/gpuweb/#dom-gpubindingcommandsmixin-setbindgroup-index-bindgroup-dynamicoffsetsdata-dynamicoffsetsdatastart-dynamicoffsetsdatalength")]
    public void SetBindGroup(uint index, GpuBindGroup? bindGroup, uint[] dynamicOffsetsData, ulong dynamicOffsetsDataStart, uint dynamicOffsetsDataLength)
    {
        ArgumentNullException.ThrowIfNull(dynamicOffsetsData);
        if ((UInt128)dynamicOffsetsDataStart + dynamicOffsetsDataLength > (ulong)dynamicOffsetsData.Length)
            throw new RangeErrorException("The dynamic offsets are out of the bounds of the array.");

        SetBindGroupCore(index, bindGroup, dynamicOffsetsData.AsSpan((int)dynamicOffsetsDataStart, (int)dynamicOffsetsDataLength).ToArray());
    }

    private void SetBindGroupCore(uint index, GpuBindGroup? bindGroup, uint[] dynamicOffsets)
    {
        if (!ValidateState())
            return;

        if (index >= Device.Limit(GpuLimit.MaxBindGroups))
        {
            InvalidateWith($"The bind group index {index} exceeds the maxBindGroups limit.");
            return;
        }

        if (bindGroup is null)
        {
            BindGroups[index] = null;
            return;
        }

        if (!Check(ValidateBindGroup(bindGroup, dynamicOffsets)))
            return;

        Resources.Add(bindGroup);
        BindGroups[index] = new GpuBoundGroup(bindGroup, dynamicOffsets);
        OnBindGroupSet(bindGroup);
    }

    /// <summary>Called after a bind group is set (the render commands add its usages to the usage scope of the pass).</summary>
    private protected virtual void OnBindGroupSet(GpuBindGroup bindGroup)
    {
    }

    private string? ValidateBindGroup(GpuBindGroup bindGroup, uint[] dynamicOffsets)
    {
        if (!bindGroup.IsValidToUseWith(Device))
            return $"{bindGroup.Describe()} is invalid.";

        var dynamicEntries = bindGroup.Layout.DynamicEntries;
        if (dynamicOffsets.Length != dynamicEntries.Length)
            return $"The number of dynamic offsets ({dynamicOffsets.Length}) does not match the number of dynamic bindings ({dynamicEntries.Length}).";

        for (var i = 0; i < dynamicEntries.Length; i++)
        {
            var entry = dynamicEntries[i];
            var resource = (GpuBufferResource)bindGroup.Resources[entry.Binding];
            var alignment = entry.Kind == GpuBindingKind.UniformBuffer ? Device.Limit(GpuLimit.MinUniformBufferOffsetAlignment) : Device.Limit(GpuLimit.MinStorageBufferOffsetAlignment);
            if (dynamicOffsets[i] % alignment != 0)
                return $"The dynamic offset {dynamicOffsets[i]} is not a multiple of {alignment}.";

            if ((UInt128)resource.Offset + resource.Size + dynamicOffsets[i] > resource.Buffer.Size)
                return $"The dynamic offset {dynamicOffsets[i]} moves the binding {entry.Binding} out of the bounds of its buffer.";
        }

        return null;
    }

    /// <summary>Sets a range of the immediate data of the shaders.</summary>
    /// <param name="rangeOffset">The offset in the immediate data, a multiple of 4.</param>
    /// <param name="data">The data: an <c>ArrayBuffer</c>, a typed array or a <c>DataView</c>.</param>
    /// <param name="dataOffset">The offset in the data, in elements.</param>
    /// <param name="dataSize">The number of elements (the rest of the data by default).</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubindingcommandsmixin-setimmediates"/>
    [IdlMember("setImmediates", "https://gpuweb.github.io/gpuweb/#dom-gpubindingcommandsmixin-setimmediates")]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void SetImmediates(uint rangeOffset, object data, ulong dataOffset = 0, ulong? dataSize = null)
    {
        var bytes = GpuBufferSources.GetRange(data, dataOffset, dataSize);
        SetImmediates(rangeOffset, bytes.Span);
    }

    /// <summary>Sets a range of the immediate data of the shaders.</summary>
    /// <param name="rangeOffset">The offset in the immediate data, a multiple of 4.</param>
    /// <param name="data">The bytes.</param>
    [NotInIdl("The .NET counterpart of setImmediates()")]
    public void SetImmediates(uint rangeOffset, ReadOnlySpan<byte> data)
    {
        if (data.Length % 4 != 0)
            throw new DomException("The size of the immediate data must be a multiple of 4.", "OperationError");

        if (!ValidateState())
            return;

        if (rangeOffset % 4 != 0)
        {
            InvalidateWith("The offset of the immediate data must be a multiple of 4.");
            return;
        }

        if ((ulong)rangeOffset + (ulong)data.Length > Device.Limit(GpuLimit.MaxImmediateSize))
        {
            InvalidateWith("The immediate data exceeds the maxImmediateSize limit.");
            return;
        }

        var immediates = (byte[])Immediates.Clone();
        data.CopyTo(immediates.AsSpan((int)rangeOffset));
        Immediates = immediates;
        _immediateSlotsSet.AsSpan((int)rangeOffset / 4, data.Length / 4).Fill(value: true);
    }

    /// <summary>Unsets the immediate data (<c>executeBundles()</c> resets the state of the pass).</summary>
    private protected void ResetImmediates()
    {
        Immediates = new byte[Immediates.Length];
        Array.Clear(_immediateSlotsSet);
    }

    /// <summary>Checks that the immediate data statically used by the shaders of a pipeline is set.</summary>
    internal string? ValidateImmediates(GpuPipelineBase pipeline)
    {
        var required = pipeline.RequiredImmediateSlots;
        for (var i = 0; i < required.Length; i++)
        {
            if (required[i] && (i >= _immediateSlotsSet.Length || !_immediateSlotsSet[i]))
                return $"The bytes {i * 4} to {(i * 4) + 3} of the immediate data used by the shaders are not set.";
        }

        return null;
    }

    /// <summary>
    /// Checks that the bind groups match the layout of a pipeline (https://gpuweb.github.io/gpuweb/#abstract-opdef-validate-encoder-bind-groups),
    /// and that the bound buffers are large enough for the shaders.
    /// </summary>
    internal string? ValidateBindGroups(GpuPipelineBase pipeline)
    {
        var layouts = pipeline.Layout!.BindGroupLayouts;
        for (var i = 0; i < layouts.Length; i++)
        {
            var bound = i < BindGroups.Length ? BindGroups[i] : null;
            // An empty bind group layout is treated as null: the group is ignored, whatever is bound (even from another default layout)
            if (layouts[i].Entries.Length == 0)
                continue;

            if (bound is null)
                return $"The bind group {i} is not set.";

            if (!bound.Group.Layout.IsEquivalentTo(layouts[i]))
                return $"The layout of the bind group {i} is not compatible with the layout of the pipeline.";

            foreach (var (binding, resource) in bound.Group.Resources)
            {
                if (resource is GpuBufferResource buffer && pipeline.MinBufferBindingSizes.TryGetValue(((uint)i, binding), out var minSize) && buffer.Size < minSize)
                    return $"The buffer bound to the binding {binding} of the group {i} is smaller than the minimum binding size of the shader ({minSize}).";
            }
        }

        return ValidateWritableAliasing(layouts.Length);
    }

    /// <summary>
    /// Checks that no writable buffer range or storage texture subresource is bound twice for a shader stage
    /// (https://gpuweb.github.io/gpuweb/#abstract-opdef-encoder-bind-groups-alias-a-writable-resource).
    /// </summary>
    private string? ValidateWritableAliasing(int groupCount)
    {
        groupCount = Math.Min(groupCount, BindGroups.Length);
        var hasWritable = false;
        for (var i = 0; i < groupCount && !hasWritable; i++)
        {
            if (BindGroups[i] is { } bound)
            {
                hasWritable = bound.Group.Layout.Entries.Any(static entry => IsWritable(entry));
            }
        }

        if (!hasWritable)
            return null;

        var buffers = new List<(GpuBuffer Buffer, ulong Start, ulong End, bool Writable)>();
        var views = new List<(GpuTextureView View, bool Writable)>();
        foreach (var stage in (ReadOnlySpan<uint>)[GpuShaderStage.Vertex, GpuShaderStage.Fragment, GpuShaderStage.Compute])
        {
            buffers.Clear();
            views.Clear();
            for (var i = 0; i < groupCount; i++)
            {
                if (BindGroups[i] is not { } bound)
                    continue;

                var dynamicIndex = 0;
                foreach (var entry in bound.Group.Layout.Entries)
                {
                    // The dynamic offsets are in the order of the entries
                    var dynamicOffset = entry.HasDynamicOffset ? bound.DynamicOffsets[dynamicIndex++] : 0;
                    if ((entry.Visibility & stage) == 0)
                        continue;

                    var writable = IsWritable(entry);
                    switch (bound.Group.Resources[entry.Binding])
                    {
                        case GpuBufferResource buffer:
                            var start = buffer.Offset + dynamicOffset;
                            var end = start + buffer.Size;
                            foreach (var other in buffers)
                            {
                                if ((writable || other.Writable) && other.Buffer == buffer.Buffer && start < other.End && other.Start < end)
                                    return $"{buffer.Buffer.Describe()} is bound twice with overlapping ranges, and one of the bindings is writable.";
                            }

                            buffers.Add((buffer.Buffer, start, end, writable));
                            break;

                        case GpuTextureResource texture when entry.Kind == GpuBindingKind.StorageTexture:
                            foreach (var other in views)
                            {
                                if ((writable || other.Writable) && IsAliasing(texture.View, other.View))
                                    return $"{texture.View.Texture.Describe()} is bound twice as overlapping storage textures, and one of the bindings is writable.";
                            }

                            views.Add((texture.View, writable));
                            break;
                    }
                }
            }
        }

        return null;

        static bool IsWritable(GpuLayoutEntry entry) => entry.Kind == GpuBindingKind.StorageBuffer || (entry.Kind == GpuBindingKind.StorageTexture && entry.Access != GpuStorageTextureAccess.ReadOnly);

        // https://gpuweb.github.io/gpuweb/#texture-view-aliasing
        static bool IsAliasing(GpuTextureView a, GpuTextureView b)
        {
            return a.Texture == b.Texture
                && (a.Aspect == GpuTextureAspect.All || b.Aspect == GpuTextureAspect.All || a.Aspect == b.Aspect)
                && a.BaseMipLevel < b.BaseMipLevel + b.MipLevelCount && b.BaseMipLevel < a.BaseMipLevel + a.MipLevelCount
                && a.BaseArrayLayer < b.BaseArrayLayer + b.ArrayLayerCount && b.BaseArrayLayer < a.BaseArrayLayer + a.ArrayLayerCount;
        }
    }

    /// <summary>Adds the bind groups used by a pipeline to a usage scope.</summary>
    internal void AddBindGroupUsages(GpuUsageScope scope, GpuPipelineBase pipeline)
    {
        var layouts = pipeline.Layout!.BindGroupLayouts;
        for (var i = 0; i < layouts.Length && i < BindGroups.Length; i++)
        {
            if (BindGroups[i] is { } bound)
            {
                AddUsages(scope, bound.Group);
            }
        }
    }

    internal static void AddUsages(GpuUsageScope scope, GpuBindGroup group)
    {
        foreach (var entry in group.Layout.Entries)
        {
            switch (group.Resources[entry.Binding])
            {
                case GpuBufferResource buffer:
                    scope.Add(buffer.Buffer, entry.Kind switch
                    {
                        GpuBindingKind.UniformBuffer => GpuInternalUsage.Constant,
                        GpuBindingKind.StorageBuffer => GpuInternalUsage.Storage,
                        _ => GpuInternalUsage.StorageRead,
                    });
                    break;

                case GpuTextureResource texture:
                    scope.Add(texture.View, entry.Kind != GpuBindingKind.StorageTexture ? GpuInternalUsage.Constant : entry.Access switch
                    {
                        GpuStorageTextureAccess.ReadOnly => GpuInternalUsage.StorageRead,
                        GpuStorageTextureAccess.WriteOnly => GpuInternalUsage.StorageWrite,
                        _ => GpuInternalUsage.Storage,
                    });
                    break;

                case GpuExternalTextureResource { View: { } view }:
                    scope.Add(view, GpuInternalUsage.Constant);
                    break;
            }
        }
    }

    internal GpuBoundGroup?[] SnapshotBindGroups(GpuPipelineBase pipeline) => BindGroups.AsSpan(0, Math.Min(BindGroups.Length, pipeline.Layout!.BindGroupLayouts.Length)).ToArray();
}

/// <summary>The bytes of the buffer sources of the scripts.</summary>
internal static class GpuBufferSources
{
    /// <summary>The size in bytes of the elements of a buffer source.</summary>
    public static int GetElementSize(JsBufferKind kind) => kind switch
    {
        JsBufferKind.Int16Array or JsBufferKind.Uint16Array or JsBufferKind.Float16Array => 2,
        JsBufferKind.Int32Array or JsBufferKind.Uint32Array or JsBufferKind.Float32Array => 4,
        JsBufferKind.BigInt64Array or JsBufferKind.BigUint64Array or JsBufferKind.Float64Array => 8,
        _ => 1,
    };

    /// <summary>Returns a range of the elements of a buffer source, or throws an <c>OperationError</c> (https://gpuweb.github.io/gpuweb/#dom-gpuqueue-writebuffer).</summary>
    public static ReadOnlyMemory<byte> GetRange(object data, ulong dataOffset, ulong? size)
    {
        var (bytes, elementSize) = data switch
        {
            JsBufferSource source => ((ReadOnlyMemory<byte>)source.CurrentBytes, GetElementSize(source.Kind)),
            byte[] array => (array, 1),
            ReadOnlyMemory<byte> memory => (memory, 1),
            Memory<byte> memory => ((ReadOnlyMemory<byte>)memory, 1),
            _ => throw new TypeErrorException("The data is not a buffer source."),
        };

        var elementCount = (ulong)bytes.Length / (ulong)elementSize;
        if (dataOffset > elementCount)
            throw new DomException("The data offset is out of the bounds of the data.", "OperationError");

        var count = size ?? elementCount - dataOffset;
        if (count > elementCount - dataOffset)
            throw new DomException("The data size is out of the bounds of the data.", "OperationError");

        return bytes.Slice((int)(dataOffset * (ulong)elementSize), (int)(count * (ulong)elementSize));
    }
}
