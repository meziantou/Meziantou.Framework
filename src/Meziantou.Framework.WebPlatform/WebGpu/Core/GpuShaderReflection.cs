using Meziantou.Framework.WebPlatform.Wgsl;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>A resource binding of an entry point: a module-scope variable with <c>@group</c> and <c>@binding</c>.</summary>
/// <param name="BufferViewSize">The largest minimum size of the types that the buffer views of the entry point view in a runtime-sized buffer variable.</param>
internal sealed record GpuShaderResource(uint Group, uint Binding, WgslVariableDeclaration Variable, long BufferViewSize = 0)
{
    /// <summary>The minimum size of a buffer bound to the variable (https://gpuweb.github.io/gpuweb/#minimum-buffer-binding-size).</summary>
    public ulong MinBindingSize => Variable.StoreType is WgslBufferType { IsRuntimeSized: true }
        ? (ulong)BufferViewSize
        : (ulong)WgslLayout.SizeOf(Variable.StoreType!);

    /// <summary>The entry of the default layout of the pipeline for the variable (https://gpuweb.github.io/gpuweb/#default-pipeline-layout).</summary>
    /// <param name="visibility">The stages that use the variable.</param>
    /// <param name="usedWithSampler">Whether a texture built-in function uses the variable with a sampler: an f32 texture is then "float", and "unfilterable-float" otherwise.</param>
    public GpuLayoutEntry ToDefaultEntry(uint visibility, bool usedWithSampler = true)
    {
        var type = Variable.StoreType!;
        switch (Variable.AddressSpace)
        {
            case WgslAddressSpace.Uniform:
                return new GpuLayoutEntry(Binding, visibility, GpuBindingKind.UniformBuffer, MinBindingSize: MinBindingSize);

            case WgslAddressSpace.Storage:
                return new GpuLayoutEntry(Binding, visibility, Variable.AccessMode == WgslAccessMode.ReadWrite ? GpuBindingKind.StorageBuffer : GpuBindingKind.ReadOnlyStorageBuffer, MinBindingSize: MinBindingSize);
        }

        switch (type)
        {
            case WgslSamplerType sampler:
                return new GpuLayoutEntry(Binding, visibility, GpuBindingKind.Sampler, SamplerType: sampler.IsComparison ? GpuSamplerBindingType.Comparison : GpuSamplerBindingType.Filtering);

            case WgslTextureType { Kind: WgslTextureKind.External }:
                return new GpuLayoutEntry(Binding, visibility, GpuBindingKind.ExternalTexture);

            case WgslTextureType { Kind: WgslTextureKind.Storage } storage:
                return new GpuLayoutEntry(Binding, visibility, GpuBindingKind.StorageTexture, ViewDimension: ToViewDimension(storage.Dimension), Access: storage.Access switch
                {
                    WgslAccessMode.Read => GpuStorageTextureAccess.ReadOnly,
                    WgslAccessMode.Write => GpuStorageTextureAccess.WriteOnly,
                    _ => GpuStorageTextureAccess.ReadWrite,
                }, StorageFormat: GpuEnumStrings.ParseTextureFormat(storage.TexelFormat!) ?? GpuTextureFormat.Rgba8unorm);

            case WgslTextureType texture:
            {
                var multisampled = texture.Kind is WgslTextureKind.Multisampled or WgslTextureKind.DepthMultisampled;
                var sampleType = texture.Kind is WgslTextureKind.Depth or WgslTextureKind.DepthMultisampled
                    ? GpuTextureSampleType.Depth
                    : texture.SampledType!.Kind switch
                    {
                        WgslScalarKind.I32 => GpuTextureSampleType.Sint,
                        WgslScalarKind.U32 => GpuTextureSampleType.Uint,
                        _ => !multisampled && usedWithSampler ? GpuTextureSampleType.Float : GpuTextureSampleType.UnfilterableFloat,
                    };
                return new GpuLayoutEntry(Binding, visibility, GpuBindingKind.SampledTexture, SampleType: sampleType, ViewDimension: ToViewDimension(texture.Dimension), Multisampled: multisampled);
            }

            default:
                return new GpuLayoutEntry(Binding, visibility, GpuBindingKind.UniformBuffer);
        }
    }

    /// <summary>Returns why a layout entry cannot be used for the variable, or null (https://gpuweb.github.io/gpuweb/#abstract-opdef-validating-shader-binding).</summary>
    public string? CheckCompatible(GpuLayoutEntry entry)
    {
        var name = $"The binding {Binding} of the group {Group} ('{Variable.Name}')";
        var type = Variable.StoreType!;
        switch (Variable.AddressSpace)
        {
            case WgslAddressSpace.Uniform:
            case WgslAddressSpace.Storage:
            {
                var expected = Variable.AddressSpace == WgslAddressSpace.Uniform ? GpuBindingKind.UniformBuffer : Variable.AccessMode == WgslAccessMode.ReadWrite ? GpuBindingKind.StorageBuffer : GpuBindingKind.ReadOnlyStorageBuffer;
                if (entry.Kind != expected)
                    return $"{name} is not a buffer binding of the type of the layout.";

                if (entry.MinBindingSize != 0 && entry.MinBindingSize < MinBindingSize)
                    return $"{name} requires a minBindingSize of at least {MinBindingSize}.";

                return null;
            }
        }

        switch (type)
        {
            case WgslSamplerType sampler:
                if (entry.Kind != GpuBindingKind.Sampler || (entry.SamplerType == GpuSamplerBindingType.Comparison) != sampler.IsComparison)
                    return $"{name} is not a sampler binding of the type of the layout.";

                return null;

            case WgslTextureType { Kind: WgslTextureKind.External }:
                return entry.Kind == GpuBindingKind.ExternalTexture ? null : $"{name} is not an external texture binding.";

            case WgslTextureType { Kind: WgslTextureKind.Storage }:
            {
                var expected = ToDefaultEntry(entry.Visibility);
                // A read-write binding of the layout also accepts a write-only storage texture of the shader
                var accessMatches = entry.Access == expected.Access || (entry.Access == GpuStorageTextureAccess.ReadWrite && expected.Access == GpuStorageTextureAccess.WriteOnly);
                if (entry.Kind != GpuBindingKind.StorageTexture || !accessMatches || entry.StorageFormat != expected.StorageFormat || entry.ViewDimension != expected.ViewDimension)
                    return $"{name} is not a storage texture binding of the format, access and dimension of the layout.";

                return null;
            }

            case WgslTextureType texture:
            {
                var expected = ToDefaultEntry(entry.Visibility);
                if (entry.Kind != GpuBindingKind.SampledTexture || entry.ViewDimension != expected.ViewDimension || entry.Multisampled != expected.Multisampled)
                    return $"{name} is not a texture binding of the dimension of the layout.";

                var compatible = texture.Kind switch
                {
                    WgslTextureKind.Depth or WgslTextureKind.DepthMultisampled => entry.SampleType is GpuTextureSampleType.Depth,
                    _ => texture.SampledType!.Kind switch
                    {
                        WgslScalarKind.I32 => entry.SampleType == GpuTextureSampleType.Sint,
                        WgslScalarKind.U32 => entry.SampleType == GpuTextureSampleType.Uint,
                        _ => entry.SampleType is GpuTextureSampleType.Float or GpuTextureSampleType.UnfilterableFloat,
                    },
                };

                return compatible ? null : $"{name} does not match the sample type '{entry.SampleType.ToIdlString()}' of the layout.";
            }

            default:
                return $"{name} is not a resource.";
        }
    }

    private static GpuTextureViewDimension ToViewDimension(WgslTextureDimension dimension) => dimension switch
    {
        WgslTextureDimension.D1 => GpuTextureViewDimension.OneD,
        WgslTextureDimension.D2 => GpuTextureViewDimension.TwoD,
        WgslTextureDimension.D2Array => GpuTextureViewDimension.TwoDArray,
        WgslTextureDimension.D3 => GpuTextureViewDimension.ThreeD,
        WgslTextureDimension.Cube => GpuTextureViewDimension.Cube,
        _ => GpuTextureViewDimension.CubeArray,
    };
}

/// <summary>The resources and the stage information of the entry points (https://gpuweb.github.io/gpuweb/#abstract-opdef-validating-gpuprogrammablestage).</summary>
internal static class GpuShaderReflection
{
    /// <summary>The resource bindings statically used by an entry point.</summary>
    public static List<GpuShaderResource> GetResources(WgslFunctionDeclaration entryPoint)
    {
        var result = new List<GpuShaderResource>();
        foreach (var declaration in entryPoint.TransitiveUses.Globals)
        {
            if (declaration is WgslVariableDeclaration { Group: >= 0, Binding: >= 0 } variable)
            {
                result.Add(new GpuShaderResource((uint)variable.Group, (uint)variable.Binding, variable, entryPoint.TransitiveUses.BufferViewSizes.GetValueOrDefault(variable)));
            }
        }

        result.Sort(static (a, b) => a.Group != b.Group ? a.Group.CompareTo(b.Group) : a.Binding.CompareTo(b.Binding));
        return result;
    }

    /// <summary>
    /// The immediate data statically used by an entry point: the size of its immediate variable (0 if none), and the 4-byte slots
    /// that hold the bytes of the variable that are not padding. The slots are empty when the size exceeds <paramref name="maxSize"/>
    /// (the pipeline is then invalid).
    /// </summary>
    public static (uint Size, bool[] Slots) GetImmediates(WgslFunctionDeclaration entryPoint, ulong maxSize)
    {
        foreach (var declaration in entryPoint.TransitiveUses.Globals)
        {
            if (declaration is WgslVariableDeclaration { AddressSpace: WgslAddressSpace.Immediate, StoreType: { } type })
            {
                var size = WgslLayout.RoundUp(4, WgslLayout.SizeOf(type));
                if ((ulong)size > maxSize)
                    return ((uint)size, []);

                var slots = new bool[size / 4];
                MarkImmediateSlots(type, 0, slots);
                return ((uint)size, slots);
            }
        }

        return (0, []);
    }

    private static void MarkImmediateSlots(WgslType type, int offset, bool[] slots)
    {
        switch (type)
        {
            case WgslStructType structure:
                foreach (var member in structure.Members)
                {
                    MarkImmediateSlots(member.Type, offset + member.Offset, slots);
                }

                break;
            case WgslMatrixType matrix:
                var stride = WgslLayout.RoundUp(WgslLayout.AlignOf(matrix.ColumnType), WgslLayout.SizeOf(matrix.ColumnType));
                for (var column = 0; column < matrix.Columns; column++)
                {
                    MarkImmediateSlots(matrix.ColumnType, offset + (column * stride), slots);
                }

                break;
            default:
                slots.AsSpan(offset / 4, ((offset + WgslLayout.SizeOf(type) + 3) / 4) - (offset / 4)).Fill(value: true);
                break;
        }
    }

    /// <summary>
    /// Resolves the entry point and the overrides of a programmable stage (https://gpuweb.github.io/gpuweb/#abstract-opdef-validating-gpuprogrammablestage).
    /// Returns the message of the first error.
    /// </summary>
    public static (WgslFunctionDeclaration? EntryPoint, WgslOverrideValues? Overrides, string? Error) ResolveStage(GpuDevice device, GpuShaderModule module, string? entryPointName, IReadOnlyList<KeyValuePair<string, double>> constants, WgslShaderStage stage)
    {
        if (!module.IsValidToUseWith(device))
            return (null, null, $"{module.Describe()} is invalid.");

        var entryPoint = module.Module.FindEntryPoint(entryPointName, stage);
        if (entryPoint is null)
        {
            return (null, null, entryPointName is null
                ? $"{module.Describe()} must have exactly one {stage.ToString().ToLowerInvariant()} entry point when the entry point is not specified."
                : $"{module.Describe()} has no {stage.ToString().ToLowerInvariant()} entry point named '{entryPointName}'.");
        }

        var used = new HashSet<WgslDeclaration>(entryPoint.TransitiveUses.Globals);
        var (overrides, error) = WgslOverrideValues.Resolve(module.Module.Unit!, constants, used);
        if (error is not null)
            return (null, null, error);

        if (overrides!.ValidateFunctions(entryPoint) is { } functionError)
            return (null, null, functionError);

        return (entryPoint, overrides, null);
    }
}
