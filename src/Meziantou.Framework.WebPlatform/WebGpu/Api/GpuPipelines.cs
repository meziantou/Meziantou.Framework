#pragma warning disable MA0048 // File name must match type name: the compute and the render pipelines
using Meziantou.Framework.WebPlatform.Wgsl;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>The base of the pipelines (the <c>GPUPipelineBase</c> mixin).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpupipelinebase"/>
[IdlInterface("GPUPipelineBase", "https://gpuweb.github.io/gpuweb/#gpupipelinebase")]
public abstract class GpuPipelineBase : GpuObjectBase
{
    private protected GpuPipelineBase(GpuDevice device, string? label)
        : base(device, label)
    {
    }

    /// <summary>The minimum size of the buffers bound to the resources of the shaders (https://gpuweb.github.io/gpuweb/#minimum-buffer-binding-size).</summary>
    internal Dictionary<(uint Group, uint Binding), ulong> MinBufferBindingSizes { get; } = [];

    /// <summary>The layout of the pipeline (the default layout derived from the shaders for the "auto" layout).</summary>
    internal GpuPipelineLayout? Layout { get; private protected set; }

    /// <summary>The 4-byte slots of the immediate data that the shaders statically use, and that must be set before a draw or a dispatch.</summary>
    internal bool[] RequiredImmediateSlots { get; private set; } = [];

    /// <summary>Returns the layout of a bind group of the pipeline.</summary>
    /// <param name="index">The index of the bind group.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpupipelinebase-getbindgrouplayout"/>
    [IdlMember("getBindGroupLayout", "https://gpuweb.github.io/gpuweb/#dom-gpupipelinebase-getbindgrouplayout")]
    public GpuBindGroupLayout GetBindGroupLayout(uint index)
    {
        if (!IsValid || Layout is null)
        {
            Device.ValidationError($"{Describe()} is invalid.");
            return InvalidLayout();
        }

        if (index >= Device.Limit(GpuLimit.MaxBindGroups))
        {
            Device.ValidationError($"The index of the bind group layout ({index}) is out of range.");
            return InvalidLayout();
        }

        // Each call returns a new object, a copy of the layout: the indices past the layouts of the pipeline layout are empty layouts
        return index < Layout.BindGroupLayouts.Length
            ? new GpuBindGroupLayout(Device, label: null, Layout.BindGroupLayouts[index].Entries, Layout.BindGroupLayouts[index].ExclusivePipeline)
            : new GpuBindGroupLayout(Device, label: null, [], exclusivePipeline: null);

        GpuBindGroupLayout InvalidLayout()
        {
            var layout = new GpuBindGroupLayout(Device, null, [], exclusivePipeline: null);
            layout.Invalidate();
            return layout;
        }
    }

    /// <summary>
    /// Validates the descriptor of a pipeline, and returns its error. A browser application cannot continue a deep recursion on
    /// another stack: the pipeline is valid but cannot be created, which is an internal error.
    /// </summary>
    private protected static GpuError? GetCreationError(Func<string?> validate)
    {
        try
        {
            return validate() is { } error ? new GpuValidationError(error) : null;
        }
        catch (InsufficientExecutionStackException)
        {
            return new GpuInternalError("The shaders of the pipeline are too complex for the remaining stack.");
        }
    }

    private static GpuLayoutEntry? FindEntry(GpuPipelineLayout layout, WgslVariableDeclaration variable)
        => variable.Group >= 0 && variable.Group < layout.BindGroupLayouts.Length && variable.Binding >= 0 ? layout.BindGroupLayouts[variable.Group].FindEntry((uint)variable.Binding) : null;

    /// <summary>
    /// Resolves the layout of a pipeline: the given layout, whose bind group layouts must match the resources of the stages,
    /// or the default layout (https://gpuweb.github.io/gpuweb/#default-pipeline-layout).
    /// </summary>
    private protected string? ResolveLayout(GpuPipelineLayoutOrAutoLayoutMode layout, IReadOnlyList<(WgslFunctionDeclaration EntryPoint, uint Stage)> entryPoints)
    {
        var device = Device;
        var stages = entryPoints.Select(static entryPoint => (Resources: GpuShaderReflection.GetResources(entryPoint.EntryPoint), entryPoint.Stage)).ToList();
        foreach (var (resources, _) in stages)
        {
            foreach (var resource in resources)
            {
                if (resource.Variable.AddressSpace is WgslAddressSpace.Uniform or WgslAddressSpace.Storage)
                {
                    var key = (resource.Group, resource.Binding);
                    MinBufferBindingSizes[key] = Math.Max(MinBufferBindingSizes.GetValueOrDefault(key), resource.MinBindingSize);
                }
            }
        }

        // The immediate data: each stage uses at most one immediate variable, at the offset 0
        uint immediateSize = 0;
        foreach (var (entryPoint, _) in entryPoints)
        {
            var (size, slots) = GpuShaderReflection.GetImmediates(entryPoint, device.Limit(GpuLimit.MaxImmediateSize));
            immediateSize = Math.Max(immediateSize, size);
            if (slots.Length > RequiredImmediateSlots.Length)
            {
                var required = new bool[slots.Length];
                RequiredImmediateSlots.CopyTo(required, 0);
                RequiredImmediateSlots = required;
            }

            for (var i = 0; i < slots.Length; i++)
            {
                RequiredImmediateSlots[i] |= slots[i];
            }
        }

        if (layout.Value is GpuPipelineLayout pipelineLayout)
        {
            if (!pipelineLayout.IsValidToUseWith(device))
                return $"{pipelineLayout.Describe()} is invalid.";

            if (immediateSize > pipelineLayout.ImmediateSize)
                return $"The shaders use {immediateSize} bytes of immediate data, more than the immediateSize of the layout ({pipelineLayout.ImmediateSize}).";

            foreach (var (resources, stage) in stages)
            {
                foreach (var resource in resources)
                {
                    if (resource.Group >= pipelineLayout.BindGroupLayouts.Length || pipelineLayout.BindGroupLayouts[resource.Group].FindEntry(resource.Binding) is not { } entry)
                        return $"The binding {resource.Binding} of the group {resource.Group} is not in the layout of the pipeline.";

                    if ((entry.Visibility & stage) == 0)
                        return $"The binding {resource.Binding} of the group {resource.Group} is not visible to the stage of the shader.";

                    if (resource.CheckCompatible(entry) is { } error)
                        return error;
                }
            }

            // A filtering sampler cannot sample a texture whose sample type is not "float" (https://gpuweb.github.io/gpuweb/#abstract-opdef-validating-gpuprogrammablestage)
            foreach (var (entryPoint, _) in entryPoints)
            {
                foreach (var (texture, sampler) in entryPoint.TransitiveUses.TextureSamplerPairs)
                {
                    if (FindEntry(pipelineLayout, sampler) is { Kind: GpuBindingKind.Sampler, SamplerType: GpuSamplerBindingType.Filtering }
                        && FindEntry(pipelineLayout, texture) is { Kind: GpuBindingKind.SampledTexture, SampleType: not GpuTextureSampleType.Float })
                    {
                        return $"The texture '{texture.Name}' is not filterable and is sampled with the filtering sampler '{sampler.Name}'.";
                    }
                }
            }

            Layout = pipelineLayout;
            return null;
        }

        // The default layout: the bindings of all the stages, merged, and the immediate data of the largest stage
        if (immediateSize > device.Limit(GpuLimit.MaxImmediateSize))
            return $"The shaders use {immediateSize} bytes of immediate data, more than the maxImmediateSize limit.";

        var groups = new List<Dictionary<uint, GpuLayoutEntry>>();
        for (var stageIndex = 0; stageIndex < stages.Count; stageIndex++)
        {
            var (resources, stage) = stages[stageIndex];
            var entryPoint = entryPoints[stageIndex].EntryPoint;
            foreach (var resource in resources)
            {
                if (resource.Group >= device.Limit(GpuLimit.MaxBindGroups))
                    return $"The group {resource.Group} exceeds the maxBindGroups limit.";

                while (groups.Count <= resource.Group)
                {
                    groups.Add([]);
                }

                var entry = resource.ToDefaultEntry(stage, entryPoint.TransitiveUses.SamplesTextureParameter || entryPoint.TransitiveUses.SampledTextures.Contains(resource.Variable));
                if (groups[(int)resource.Group].TryGetValue(resource.Binding, out var existing))
                {
                    // A texture is "float" when a stage samples it, and "unfilterable-float" in the other stages
                    var sampleType = existing.SampleType;
                    if (existing.SampleType != entry.SampleType && existing.SampleType is GpuTextureSampleType.Float or GpuTextureSampleType.UnfilterableFloat && entry.SampleType is GpuTextureSampleType.Float or GpuTextureSampleType.UnfilterableFloat)
                    {
                        sampleType = GpuTextureSampleType.Float;
                    }

                    if (existing with { Visibility = 0, MinBindingSize = 0, SampleType = sampleType } != entry with { Visibility = 0, MinBindingSize = 0, SampleType = sampleType })
                        return $"The binding {resource.Binding} of the group {resource.Group} has different types in the stages of the pipeline.";

                    entry = existing with { Visibility = existing.Visibility | stage, MinBindingSize = Math.Max(existing.MinBindingSize, entry.MinBindingSize), SampleType = sampleType };
                }

                groups[(int)resource.Group][resource.Binding] = entry;
            }
        }

        var counts = new GpuBindingCounts();
        var layouts = new GpuBindGroupLayout[groups.Count];
        for (var i = 0; i < groups.Count; i++)
        {
            foreach (var entry in groups[i].Values)
            {
                if (entry.Binding >= device.Limit(GpuLimit.MaxBindingsPerBindGroup))
                    return $"The binding {entry.Binding} exceeds the maxBindingsPerBindGroup limit.";

                // The bind group layouts of the default layout are validated as by createBindGroupLayout()
                if (entry.Kind == GpuBindingKind.StorageTexture
                    && GpuBindGroupLayout.ValidateStorageTextureFormat(device.EnabledFeatures, entry.StorageFormat, entry.Access) is { } formatError)
                {
                    return formatError;
                }

                counts.Add(entry);
            }

            layouts[i] = new GpuBindGroupLayout(device, null, groups[i].Values, exclusivePipeline: this);
        }

        if (counts.Validate(device) is { } limitError)
            return limitError;

        Layout = new GpuPipelineLayout(device, null, layouts, immediateSize);
        return null;
    }

    /// <summary>
    /// Returns the workgroup memory of the entry point, with the override-sized arrays and buffers of the workgroup variables
    /// sized by the override values of the pipeline. The module is shared by the pipelines, so the sizes are not stored in its
    /// types: the compiler of the backend evaluates them again with the values of its pipeline.
    /// </summary>
    internal static long ResolveWorkgroupMemory(WgslFunctionDeclaration entryPoint, WgslOverrideValues overrides, bool f16)
    {
        long total = 0;
        foreach (var declaration in entryPoint.TransitiveUses.Globals)
        {
            if (declaration is not WgslVariableDeclaration { AddressSpace: WgslAddressSpace.Workgroup } variable)
                continue;

            long size;
            if (variable.StoreType is WgslArrayType { OverrideCount: { } countExpression } array)
            {
                var count = (WgslScalarConst)overrides.Evaluate(countExpression);
                if (count.Int <= 0)
                    throw new WgslConstEvalException($"the element count of the array '{variable.Name}' must be greater than 0");

                size = Math.Min(count.Int, int.MaxValue) * WgslLayout.StrideOf(array);
            }
            else if (variable.StoreType is WgslBufferType { OverrideSize: { } sizeExpression })
            {
                var bufferSize = (WgslScalarConst)overrides.Evaluate(sizeExpression);
                if (WgslChecker.CheckBufferSize(bufferSize.Int, f16) is { } error)
                    throw new WgslConstEvalException($"{error} ('{variable.Name}')");

                size = Math.Min(bufferSize.Int, int.MaxValue);
            }
            else
            {
                size = WgslLayout.SizeOf(variable.StoreType!);
            }

            total += (size + 15) / 16 * 16;
        }

        return total;
    }
}

/// <summary>A compute pipeline: a compute shader and the layout of its resources.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpucomputepipeline"/>
[IdlInterface("GPUComputePipeline", "https://gpuweb.github.io/gpuweb/#gpucomputepipeline")]
public sealed class GpuComputePipeline : GpuPipelineBase
{
    private GpuComputePipeline(GpuDevice device, string? label)
        : base(device, label)
    {
    }

    internal WgslFunctionDeclaration? EntryPoint { get; private set; }

    internal WgslOverrideValues? Overrides { get; private set; }

    internal GpuShaderModule? Module { get; private set; }

    /// <summary>The size of the workgroups.</summary>
    internal (uint X, uint Y, uint Z) WorkgroupSize { get; private set; }

    /// <summary>The size of the subgroups set by the <c>@subgroup_size</c> attribute of the entry point, or 0.</summary>
    internal uint SubgroupSize { get; private set; }

    /// <summary>The program of the backend, created by the first dispatch.</summary>
    internal object? Program { get; set; }

    /// <summary>Whether the linear indices of a dispatch overflow a u32: the workgroup_index or global_invocation_index built-in values of the entry point (https://gpuweb.github.io/gpuweb/#dom-gpucomputepassencoder-dispatchworkgroups).</summary>
    internal bool LinearIndicesOverflow(uint workgroupCountX, uint workgroupCountY, uint workgroupCountZ)
    {
        if (EntryPoint is not { } entryPoint)
            return false;

        var workgroups = (UInt128)workgroupCountX * workgroupCountY * workgroupCountZ;
        if (workgroups > uint.MaxValue && entryPoint.Inputs.Exists(static input => input.Builtin == "workgroup_index"))
            return true;

        var invocations = workgroups * WorkgroupSize.X * WorkgroupSize.Y * WorkgroupSize.Z;
        return invocations > uint.MaxValue && entryPoint.Inputs.Exists(static input => input.Builtin == "global_invocation_index");
    }

    // https://gpuweb.github.io/gpuweb/#dom-gpudevice-createcomputepipeline
    internal static (GpuComputePipeline Pipeline, GpuError? Error) Create(GpuDevice device, GpuComputePipelineDescriptor descriptor)
    {
        var pipeline = new GpuComputePipeline(device, descriptor.Label);
        var error = GetCreationError(() => pipeline.Validate(descriptor));
        if (error is not null || device.IsLost)
        {
            pipeline.Invalidate();
        }

        return (pipeline, error);
    }

    private string? Validate(GpuComputePipelineDescriptor descriptor)
    {
        var device = Device;
        var stage = descriptor.Compute;
        var (entryPoint, overrides, error) = GpuShaderReflection.ResolveStage(device, stage.Module, stage.EntryPoint, stage.Constants, WgslShaderStage.Compute);
        if (error is not null)
            return error;

        EntryPoint = entryPoint;
        Overrides = overrides;
        Module = stage.Module;
        var layoutError = ResolveLayout(descriptor.Layout, [(entryPoint!, GpuShaderStage.Compute)]);
        if (layoutError is not null)
            return layoutError;

        try
        {
            var sizes = new uint[3];
            for (var i = 0; i < 3; i++)
            {
                sizes[i] = 1;
                if (entryPoint!.WorkgroupSize is { } workgroupSize && i < workgroupSize.Length && workgroupSize[i] is { } expression)
                {
                    var value = (WgslScalarConst)overrides!.Evaluate(expression);
                    if (value.Int <= 0)
                        return "The workgroup size must be greater than 0.";

                    sizes[i] = (uint)Math.Min(value.Int, uint.MaxValue);
                }
            }

            if (sizes[0] > device.Limit(GpuLimit.MaxComputeWorkgroupSizeX) || sizes[1] > device.Limit(GpuLimit.MaxComputeWorkgroupSizeY) || sizes[2] > device.Limit(GpuLimit.MaxComputeWorkgroupSizeZ))
                return "The workgroup size exceeds the maxComputeWorkgroupSize limits.";

            if ((ulong)sizes[0] * sizes[1] * sizes[2] > device.Limit(GpuLimit.MaxComputeInvocationsPerWorkgroup))
                return "The number of invocations of a workgroup exceeds the maxComputeInvocationsPerWorkgroup limit.";

            WorkgroupSize = (sizes[0], sizes[1], sizes[2]);
            if (entryPoint!.SubgroupSize is { } subgroupSizeExpression)
            {
                // https://gpuweb.github.io/gpuweb/wgsl/#subgroup-size-attr
                var subgroupSize = ((WgslScalarConst)overrides!.Evaluate(subgroupSizeExpression)).Int;
                if (subgroupSize <= 0 || !long.IsPow2(subgroupSize))
                    return "The subgroup size must be a power of two.";

                var adapterInfo = device.AdapterInfo;
                if (subgroupSize < adapterInfo.SubgroupMinSize || subgroupSize > adapterInfo.SubgroupMaxSize)
                    return $"The subgroup size must be between {adapterInfo.SubgroupMinSize} and {adapterInfo.SubgroupMaxSize}.";

                if (sizes[0] % subgroupSize != 0)
                    return "The x-dimension of the workgroup size must be a multiple of the subgroup size.";

                SubgroupSize = (uint)subgroupSize;
            }

            var f16 = stage.Module.Module.Unit?.Enables.Exists(static token => token.Text == "f16") == true;
            if (ResolveWorkgroupMemory(entryPoint!, overrides!, f16) > (long)device.Limit(GpuLimit.MaxComputeWorkgroupStorageSize))
                return "The workgroup memory exceeds the maxComputeWorkgroupStorageSize limit.";
        }
        catch (WgslConstEvalException exception)
        {
            return $"An override-expression cannot be evaluated: {exception.Message}";
        }

        return null;
    }
}

/// <summary>A render pipeline: the vertex and fragment shaders, and the fixed-function state of the rasterization.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpurenderpipeline"/>
[IdlInterface("GPURenderPipeline", "https://gpuweb.github.io/gpuweb/#gpurenderpipeline")]
public sealed class GpuRenderPipeline : GpuPipelineBase
{
    private GpuRenderPipeline(GpuDevice device, GpuRenderPipelineDescriptor descriptor)
        : base(device, descriptor.Label)
    {
        Descriptor = descriptor;
    }

    internal GpuRenderPipelineDescriptor Descriptor { get; }

    internal WgslFunctionDeclaration? VertexEntryPoint { get; private set; }

    internal WgslOverrideValues? VertexOverrides { get; private set; }

    internal WgslFunctionDeclaration? FragmentEntryPoint { get; private set; }

    internal WgslOverrideValues? FragmentOverrides { get; private set; }

    /// <summary>The program of the backend, created by the first draw.</summary>
    internal object? Program { get; set; }

    /// <summary>The formats of the color targets, the depth-stencil format and the sample count (https://gpuweb.github.io/gpuweb/#abstract-opdef-derive-render-targets-layout-from-pipeline).</summary>
    internal GpuRenderTargetsLayout TargetsLayout { get; private set; } = GpuRenderTargetsLayout.Empty;

    /// <summary>Whether the pipeline writes the depth or the stencil (https://gpuweb.github.io/gpuweb/#dom-gpurenderpipeline-writesdepth-slot).</summary>
    internal bool WritesDepth { get; private set; }

    internal bool WritesStencil { get; private set; }

    /// <summary>The number of vertex buffer slots used (the last non-null buffer + 1).</summary>
    internal int VertexBufferCount { get; private set; }

    // https://gpuweb.github.io/gpuweb/#dom-gpudevice-createrenderpipeline
    internal static (GpuRenderPipeline Pipeline, GpuError? Error) Create(GpuDevice device, GpuRenderPipelineDescriptor descriptor)
    {
        if (descriptor.Primitive.UnclippedDepth && !device.HasFeature(GpuFeatureName.DepthClipControl))
            throw new Dom.TypeErrorException("unclippedDepth requires the feature 'depth-clip-control'.");

        if (descriptor.DepthStencil is { } depthStencil)
        {
            GpuTexture.RequireFormatFeature(device, depthStencil.Format);
        }

        foreach (var target in descriptor.Fragment?.Targets ?? [])
        {
            if (target is not null)
            {
                GpuTexture.RequireFormatFeature(device, target.Format);
            }
        }

        var pipeline = new GpuRenderPipeline(device, descriptor);
        var error = GetCreationError(pipeline.Validate);
        if (error is not null || device.IsLost)
        {
            pipeline.Invalidate();
        }

        return (pipeline, error);
    }

    private string? Validate()
    {
        var device = Device;
        var descriptor = Descriptor;
        var features = device.EnabledFeatures;
        var vertex = descriptor.Vertex;
        var (vertexEntryPoint, vertexOverrides, error) = GpuShaderReflection.ResolveStage(device, vertex.Module, vertex.EntryPoint, vertex.Constants, WgslShaderStage.Vertex);
        if (error is not null)
            return error;

        VertexEntryPoint = vertexEntryPoint;
        VertexOverrides = vertexOverrides;
        var stages = new List<(WgslFunctionDeclaration, uint)> { (vertexEntryPoint!, GpuShaderStage.Vertex) };
        if (descriptor.Fragment is { } fragment)
        {
            var (fragmentEntryPoint, fragmentOverrides, fragmentError) = GpuShaderReflection.ResolveStage(device, fragment.Module, fragment.EntryPoint, fragment.Constants, WgslShaderStage.Fragment);
            if (fragmentError is not null)
                return fragmentError;

            FragmentEntryPoint = fragmentEntryPoint;
            FragmentOverrides = fragmentOverrides;
            stages.Add((fragmentEntryPoint!, GpuShaderStage.Fragment));
        }

        var layoutError = ResolveLayout(descriptor.Layout, stages);
        if (layoutError is not null)
            return layoutError;

        return ValidateVertexState(device, vertexEntryPoint!)
            ?? ValidatePrimitiveState(descriptor)
            ?? ValidateDepthStencilState(descriptor)
            ?? ValidateMultisampleState(descriptor)
            ?? ValidateFragmentState(device, features, descriptor)
            ?? ValidateInterStage(device)
            ?? ValidateTargetsLayout(device)
            ?? ValidateHasAttachment(descriptor);
    }

    // A render pipeline renders to at least one attachment: a color target, or the depth-stencil attachment
    private static string? ValidateHasAttachment(GpuRenderPipelineDescriptor descriptor)
    {
        if (descriptor.DepthStencil is not null)
            return null;

        if (descriptor.Fragment is { } fragment && fragment.Targets.Any(static target => target is not null))
            return null;

        return "A render pipeline must have a color target or a depth-stencil state.";
    }

    // https://gpuweb.github.io/gpuweb/#abstract-opdef-validating-gpuvertexstate
    private string? ValidateVertexState(GpuDevice device, WgslFunctionDeclaration entryPoint)
    {
        var buffers = Descriptor.Vertex.Buffers;
        if ((ulong)buffers.Count > device.Limit(GpuLimit.MaxVertexBuffers))
            return $"The number of vertex buffers ({buffers.Count}) exceeds the maxVertexBuffers limit.";

        var attributes = new Dictionary<uint, GpuVertexFormat>();
        for (var i = 0; i < buffers.Count; i++)
        {
            if (buffers[i] is not { } buffer)
                continue;

            VertexBufferCount = i + 1;
            if (buffer.ArrayStride > device.Limit(GpuLimit.MaxVertexBufferArrayStride))
                return $"The arrayStride of the vertex buffer {i} exceeds the maxVertexBufferArrayStride limit.";

            if (buffer.ArrayStride % 4 != 0)
                return $"The arrayStride of the vertex buffer {i} must be a multiple of 4.";

            foreach (var attribute in buffer.Attributes)
            {
                var (size, _, _) = GpuVertexFormats.Get(attribute.Format);
                var limit = buffer.ArrayStride == 0 ? device.Limit(GpuLimit.MaxVertexBufferArrayStride) : buffer.ArrayStride;
                if (attribute.Offset + (ulong)size > limit)
                    return $"The attribute at the location {attribute.ShaderLocation} is out of the stride of the vertex buffer {i}.";

                if (attribute.Offset % (ulong)Math.Min(4, size) != 0)
                    return $"The offset of the attribute at the location {attribute.ShaderLocation} is not aligned.";

                if (attribute.ShaderLocation >= device.Limit(GpuLimit.MaxVertexAttributes))
                    return $"The location {attribute.ShaderLocation} exceeds the maxVertexAttributes limit.";

                if (!attributes.TryAdd(attribute.ShaderLocation, attribute.Format))
                    return $"The location {attribute.ShaderLocation} is used by several attributes.";
            }
        }

        if ((ulong)attributes.Count > device.Limit(GpuLimit.MaxVertexAttributes))
            return "The number of vertex attributes exceeds the maxVertexAttributes limit.";

        foreach (var input in entryPoint.Inputs)
        {
            if (input.Location is not { } location)
                continue;

            if (!attributes.TryGetValue((uint)location, out var format))
                return $"The vertex shader input at the location {location} has no vertex attribute.";

            var (_, _, kind) = GpuVertexFormats.Get(format);
            var scalar = input.Type switch
            {
                WgslVectorType vector => vector.Element.Kind,
                WgslScalarType scalarType => scalarType.Kind,
                _ => WgslScalarKind.F32,
            };

            var compatible = kind switch
            {
                GpuVertexComponentKind.Float => scalar is WgslScalarKind.F32 or WgslScalarKind.F16,
                GpuVertexComponentKind.Uint => scalar == WgslScalarKind.U32,
                _ => scalar == WgslScalarKind.I32,
            };

            if (!compatible)
                return $"The vertex format '{format.ToIdlString()}' is not compatible with the type of the vertex shader input at the location {location}.";
        }

        if ((ulong)(Layout!.BindGroupLayouts.Length + VertexBufferCount) > device.Limit(GpuLimit.MaxBindGroupsPlusVertexBuffers))
            return "The number of bind groups and vertex buffers exceeds the maxBindGroupsPlusVertexBuffers limit.";

        return null;
    }

    // https://gpuweb.github.io/gpuweb/#abstract-opdef-validating-gpuprimitivestate
    private static string? ValidatePrimitiveState(GpuRenderPipelineDescriptor descriptor)
    {
        var primitive = descriptor.Primitive;
        if (primitive.StripIndexFormat is not null && primitive.Topology is not (GpuPrimitiveTopology.LineStrip or GpuPrimitiveTopology.TriangleStrip))
            return "The stripIndexFormat can only be set for the strip topologies.";

        return null;
    }

    // https://gpuweb.github.io/gpuweb/#abstract-opdef-validating-gpudepthstencilstate
    private string? ValidateDepthStencilState(GpuRenderPipelineDescriptor descriptor)
    {
        if (descriptor.DepthStencil is not { } state)
            return null;

        var info = GpuFormats.Get(state.Format);
        if (!info.IsDepthOrStencil)
            return $"The format '{state.Format.ToIdlString()}' is not a depth-stencil format.";

        var stencilUsesDepthFail = state.StencilFront.DepthFailOp != GpuStencilOperation.Keep || state.StencilBack.DepthFailOp != GpuStencilOperation.Keep;
        if (info.HasDepth)
        {
            if (state.DepthWriteEnabled is null)
                return "The depthWriteEnabled of a depth format must be specified.";

            if (state.DepthCompare is null && (state.DepthWriteEnabled == true || stencilUsesDepthFail))
                return "The depthCompare must be specified when the depth is written or used by the stencil operations.";
        }
        else
        {
            if (state.DepthWriteEnabled == true)
                return "The depth cannot be written to a format without depth.";

            if (state.DepthCompare is not null and not GpuCompareFunction.Always)
                return "The depth cannot be compared with a format without depth.";
        }

        if (!info.HasStencil && (!IsDefault(state.StencilFront) || !IsDefault(state.StencilBack)))
            return "The stencil operations require a format with stencil.";

        if ((state.DepthBias != 0 || state.DepthBiasSlopeScale != 0 || state.DepthBiasClamp != 0) && descriptor.Primitive.Topology is not (GpuPrimitiveTopology.TriangleList or GpuPrimitiveTopology.TriangleStrip))
            return "The depth bias can only be used with the triangle topologies.";

        WritesDepth = info.HasDepth && state.DepthWriteEnabled == true;
        WritesStencil = info.HasStencil && state.StencilWriteMask != 0 && ((descriptor.Primitive.CullMode != GpuCullMode.Front && !IsReadOnly(state.StencilFront)) || (descriptor.Primitive.CullMode != GpuCullMode.Back && !IsReadOnly(state.StencilBack)));
        return null;

        static bool IsDefault(GpuStencilFaceState face) => face.Compare == GpuCompareFunction.Always && face.FailOp == GpuStencilOperation.Keep && face.DepthFailOp == GpuStencilOperation.Keep && face.PassOp == GpuStencilOperation.Keep;

        static bool IsReadOnly(GpuStencilFaceState face) => face.FailOp == GpuStencilOperation.Keep && face.DepthFailOp == GpuStencilOperation.Keep && face.PassOp == GpuStencilOperation.Keep;
    }

    private static string? ValidateMultisampleState(GpuRenderPipelineDescriptor descriptor)
    {
        var multisample = descriptor.Multisample;
        if (multisample.Count is not (1 or 4))
            return $"The multisample count ({multisample.Count}) must be 1 or 4.";

        if (multisample.AlphaToCoverageEnabled && multisample.Count == 1)
            return "alphaToCoverageEnabled requires a multisample count of 4.";

        if (multisample.AlphaToCoverageEnabled && descriptor.Fragment is null)
            return "alphaToCoverageEnabled requires a fragment stage.";

        return null;
    }

    // https://gpuweb.github.io/gpuweb/#abstract-opdef-validating-gpufragmentstate
    private string? ValidateFragmentState(GpuDevice device, IReadOnlySet<GpuFeatureName> features, GpuRenderPipelineDescriptor descriptor)
    {
        if (descriptor.Fragment is not { } fragment)
            return null;

        var targets = fragment.Targets;
        if ((ulong)targets.Count > device.Limit(GpuLimit.MaxColorAttachments))
            return $"The number of color targets ({targets.Count}) exceeds the maxColorAttachments limit.";

        var entryPoint = FragmentEntryPoint!;
        var usesBlendSource = entryPoint.Outputs.Exists(static output => output.BlendSource is not null);
        for (var i = 0; i < targets.Count; i++)
        {
            if (targets[i] is not { } target)
                continue;

            var info = GpuFormats.Get(target.Format);
            if (!info.IsColor || !info.IsRenderable(features))
                return $"The format '{target.Format.ToIdlString()}' of the color target {i} is not a renderable color format.";

            if (target.WriteMask > 0xF)
                return $"The writeMask of the color target {i} contains unknown flags.";

            if (target.Blend is { } blend)
            {
                if (!info.IsBlendable(features))
                    return $"The format '{target.Format.ToIdlString()}' of the color target {i} is not blendable.";

                if ((ValidateBlendComponent(blend.Color, features, usesBlendSource, i) ?? ValidateBlendComponent(blend.Alpha, features, usesBlendSource, i)) is { } blendError)
                    return blendError;
            }

            var output = entryPoint.Outputs.Find(output => output.Location == i && output.BlendSource is null or 0);
            if (output is null)
            {
                if (target.WriteMask != 0)
                    return $"The fragment shader has no output at the location {i} of a color target.";

                continue;
            }

            var (scalar, components) = output.Type switch
            {
                WgslVectorType vector => (vector.Element.Kind, vector.Size),
                WgslScalarType scalarType => (scalarType.Kind, 1),
                _ => (WgslScalarKind.F32, 4),
            };

            var compatible = info.SampleType switch
            {
                GpuFormatSampleType.Uint => scalar == WgslScalarKind.U32,
                GpuFormatSampleType.Sint => scalar == WgslScalarKind.I32,
                _ => scalar is WgslScalarKind.F32 or WgslScalarKind.F16,
            };

            if (!compatible)
                return $"The type of the fragment output at the location {i} is not compatible with the format '{target.Format.ToIdlString()}'.";

            if (components < info.Components)
                return $"The fragment output at the location {i} has fewer components than the format '{target.Format.ToIdlString()}'.";

            if (target.Blend is { } alphaBlend && components < 4 && UsesSourceAlpha(alphaBlend))
                return $"The blending of the color target {i} uses the alpha of a fragment output without alpha.";
        }

        if (usesBlendSource && targets.Count > 1)
            return "A fragment shader with @blend_src outputs must have one color target.";

        if (Descriptor.Multisample.AlphaToCoverageEnabled)
        {
            if (targets.Count == 0 || targets[0] is not { } firstTarget || entryPoint.Outputs.Find(static output => output.Location == 0) is not { Type: WgslVectorType { Size: 4 } })
                return "alphaToCoverageEnabled requires a fragment output with alpha at the location 0.";

            var firstInfo = GpuFormats.Get(firstTarget.Format);
            if (!firstInfo.IsBlendable(features) || firstInfo.Components != 4)
                return $"alphaToCoverageEnabled requires the format of the color target 0 ('{firstTarget.Format.ToIdlString()}') to be blendable and to have an alpha channel.";

            if (entryPoint.Outputs.Exists(static output => output.Builtin == "sample_mask"))
                return "alphaToCoverageEnabled cannot be used with a fragment shader that outputs sample_mask.";
        }

        if (entryPoint.Outputs.Exists(static output => output.Builtin == "frag_depth") && (descriptor.DepthStencil is not { } depthStencil || !GpuFormats.Get(depthStencil.Format).HasDepth))
            return "A fragment shader that outputs frag_depth requires a depth-stencil state with a depth aspect.";

        return null;
    }

    // Only the factors of the color component matter: the alpha component reads the alpha of the output anyway
    // (https://gpuweb.github.io/gpuweb/#abstract-opdef-validating-gpufragmentstate)
    private static bool UsesSourceAlpha(GpuBlendState blend)
    {
        return IsSourceAlpha(blend.Color.SrcFactor) || IsSourceAlpha(blend.Color.DstFactor);

        static bool IsSourceAlpha(GpuBlendFactor factor) => factor is GpuBlendFactor.SrcAlpha or GpuBlendFactor.OneMinusSrcAlpha or GpuBlendFactor.SrcAlphaSaturated
            or GpuBlendFactor.Src1Alpha or GpuBlendFactor.OneMinusSrc1Alpha;
    }

    private static string? ValidateBlendComponent(GpuBlendComponent component, IReadOnlySet<GpuFeatureName> features, bool usesBlendSource, int target)
    {
        if (component.Operation is GpuBlendOperation.Min or GpuBlendOperation.Max && (component.SrcFactor != GpuBlendFactor.One || component.DstFactor != GpuBlendFactor.One))
            return $"The min and max blend operations of the color target {target} require the factors 'one'.";

        if (IsDualSource(component.SrcFactor) || IsDualSource(component.DstFactor))
        {
            if (!features.Contains(GpuFeatureName.DualSourceBlending))
                return "The dual-source blend factors require the feature 'dual-source-blending'.";

            if (!usesBlendSource)
                return "The dual-source blend factors require a fragment shader with @blend_src outputs.";
        }

        return null;

        static bool IsDualSource(GpuBlendFactor factor) => factor is GpuBlendFactor.Src1 or GpuBlendFactor.OneMinusSrc1 or GpuBlendFactor.Src1Alpha or GpuBlendFactor.OneMinusSrc1Alpha;
    }

    // https://gpuweb.github.io/gpuweb/#abstract-opdef-validating-inter-stage-interfaces
    private string? ValidateInterStage(GpuDevice device)
    {
        var vertexOutputs = VertexEntryPoint!.Outputs.Where(static output => output.Location is not null).ToList();
        var maxVariables = device.Limit(GpuLimit.MaxInterStageShaderVariables);

        // The clip distances use the variables at the end of the range (4 distances per variable), the point size of a
        // point-list uses one more variable
        var clipDistanceVariables = VertexEntryPoint.Outputs.FirstOrDefault(static output => output.Builtin == "clip_distances")?.Type is WgslArrayType { Count: { } clipDistances } ? (ulong)(clipDistances + 3) / 4 : 0;
        var maxVertexOutputs = maxVariables - clipDistanceVariables - (Descriptor.Primitive.Topology == GpuPrimitiveTopology.PointList ? 1UL : 0UL);
        if ((ulong)vertexOutputs.Count > maxVertexOutputs)
            return "The number of vertex outputs exceeds the maxInterStageShaderVariables limit.";

        foreach (var output in vertexOutputs)
        {
            if ((ulong)output.Location!.Value >= maxVariables - clipDistanceVariables)
                return $"The vertex output location {output.Location} exceeds the maxInterStageShaderVariables limit.";
        }

        if (FragmentEntryPoint is not { } fragment)
            return null;

        var builtinInputs = fragment.Inputs.Count(static input => input.Builtin is "front_facing" or "sample_index" or "sample_mask" or "primitive_index" or "subgroup_invocation_id" or "subgroup_size");
        foreach (var input in fragment.Inputs)
        {
            if (input.Location is not { } location)
                continue;

            if ((ulong)location >= maxVariables)
                return $"The fragment input location {location} exceeds the maxInterStageShaderVariables limit.";

            var output = vertexOutputs.Find(output => output.Location == location);
            if (output is null)
                return $"The fragment input at the location {location} has no vertex output.";

            if (!output.Type.Equals(input.Type))
                return $"The type of the fragment input at the location {location} does not match the vertex output.";

            if (Normalize(output.Interpolation, output.Type) != Normalize(input.Interpolation, input.Type))
                return $"The interpolation of the fragment input at the location {location} does not match the vertex output.";
        }

        if ((ulong)(fragment.Inputs.Count(static input => input.Location is not null) + builtinInputs) > maxVariables)
            return "The number of fragment inputs exceeds the maxInterStageShaderVariables limit.";

        return null;

        static WgslInterpolation Normalize(WgslInterpolation? interpolation, WgslType type)
        {
            var scalar = type switch
            {
                WgslVectorType vector => vector.Element.Kind,
                WgslScalarType scalarType => scalarType.Kind,
                _ => WgslScalarKind.F32,
            };

            if (interpolation is null)
                return scalar is WgslScalarKind.I32 or WgslScalarKind.U32 ? new WgslInterpolation("flat", "first") : new WgslInterpolation("perspective", "center");

            return interpolation.Type == "flat" ? interpolation with { Sampling = interpolation.Sampling ?? "first" } : interpolation with { Sampling = interpolation.Sampling ?? "center" };
        }
    }

    private string? ValidateTargetsLayout(GpuDevice device)
    {
        var descriptor = Descriptor;
        var colorFormats = (descriptor.Fragment?.Targets ?? []).Select(static target => target?.Format).ToArray();
        TargetsLayout = new GpuRenderTargetsLayout(colorFormats, descriptor.DepthStencil?.Format, descriptor.Multisample.Count);
        return TargetsLayout.ValidateBytesPerSample(device);
    }
}

/// <summary>The formats and the sample count of the attachments of a render pass, a pipeline or a bundle (https://gpuweb.github.io/gpuweb/#gpurenderpasslayout).</summary>
internal sealed record GpuRenderTargetsLayout(GpuTextureFormat?[] ColorFormats, GpuTextureFormat? DepthStencilFormat, uint SampleCount)
{
    public static GpuRenderTargetsLayout Empty { get; } = new([], null, 1);

    /// <summary>Whether two layouts are equal, ignoring the trailing null color formats (https://gpuweb.github.io/gpuweb/#abstract-opdef-render-targets-layout-equal).</summary>
    public bool IsCompatibleWith(GpuRenderTargetsLayout other)
    {
        if (DepthStencilFormat != other.DepthStencilFormat || SampleCount != other.SampleCount)
            return false;

        var count = Math.Max(ColorFormats.Length, other.ColorFormats.Length);
        for (var i = 0; i < count; i++)
        {
            var a = i < ColorFormats.Length ? ColorFormats[i] : null;
            var b = i < other.ColorFormats.Length ? other.ColorFormats[i] : null;
            if (a != b)
                return false;
        }

        return true;
    }

    /// <summary>Checks the bytes per sample of the color formats (https://gpuweb.github.io/gpuweb/#abstract-opdef-calculating-color-attachment-bytes-per-sample).</summary>
    public string? ValidateBytesPerSample(GpuDevice device)
    {
        var total = 0;
        foreach (var format in ColorFormats)
        {
            if (format is not { } colorFormat)
                continue;

            var info = GpuFormats.Get(colorFormat);
            total = (total + info.RenderTargetAlignment - 1) / info.RenderTargetAlignment * info.RenderTargetAlignment;
            total += info.RenderTargetByteCost;
        }

        return (ulong)total > device.Limit(GpuLimit.MaxColorAttachmentBytesPerSample) ? "The color attachments exceed the maxColorAttachmentBytesPerSample limit." : null;
    }
}
