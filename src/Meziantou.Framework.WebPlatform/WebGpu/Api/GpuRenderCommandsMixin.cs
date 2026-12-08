namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>The base of the render pass and render bundle encoders (the <c>GPURenderCommandsMixin</c> mixin): the draws.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpurendercommandsmixin"/>
[IdlInterface("GPURenderCommandsMixin", "https://gpuweb.github.io/gpuweb/#gpurendercommandsmixin")]
public abstract class GpuRenderCommandsMixin : GpuBindingCommandsMixin
{
    private protected GpuRenderCommandsMixin(GpuDevice device, string? label, GpuRenderTargetsLayout layout, bool depthReadOnly, bool stencilReadOnly)
        : base(device, label)
    {
        TargetsLayout = layout;
        DepthReadOnly = depthReadOnly;
        StencilReadOnly = stencilReadOnly;
        VertexBuffers = new GpuVertexBufferBinding?[(int)device.Limit(GpuLimit.MaxVertexBuffers)];
    }

    internal GpuRenderTargetsLayout TargetsLayout { get; }

    internal bool DepthReadOnly { get; }

    internal bool StencilReadOnly { get; }

    internal GpuRenderPipeline? Pipeline { get; private set; }

    internal GpuIndexBufferBinding? IndexBuffer { get; private set; }

    internal GpuVertexBufferBinding?[] VertexBuffers { get; }

    /// <summary>The recorded commands.</summary>
    internal List<GpuRenderCommand> RenderCommands { get; } = [];

    /// <summary>The usages of the resources of the pass: the attachments, and every bind group, vertex, index and indirect buffer set in the pass.</summary>
    internal GpuUsageScope UsageScope { get; } = new();

    internal ulong DrawCount { get; private set; }

    /// <summary>Unsets the pipeline and the index buffer (after <c>executeBundles()</c>).</summary>
    private protected void ClearPipelineState()
    {
        Pipeline = null;
        IndexBuffer = null;
    }

    /// <summary>Sets the pipeline of the next draws.</summary>
    /// <param name="pipeline">The render pipeline.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurendercommandsmixin-setpipeline"/>
    [IdlMember("setPipeline", "https://gpuweb.github.io/gpuweb/#dom-gpurendercommandsmixin-setpipeline")]
    public void SetPipeline(GpuRenderPipeline pipeline)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        if (!ValidateState())
            return;

        string? error = null;
        if (!pipeline.IsValidToUseWith(Device))
        {
            error = $"{pipeline.Describe()} is invalid.";
        }
        else if (!TargetsLayout.IsCompatibleWith(pipeline.TargetsLayout))
        {
            error = $"The attachments of {pipeline.Describe()} do not match the attachments of {Describe()}.";
        }
        else if (pipeline.WritesDepth && DepthReadOnly)
        {
            error = $"{pipeline.Describe()} writes the depth of a read-only depth attachment.";
        }
        else if (pipeline.WritesStencil && StencilReadOnly)
        {
            error = $"{pipeline.Describe()} writes the stencil of a read-only stencil attachment.";
        }

        if (Check(error))
        {
            Pipeline = pipeline;
        }
    }

    /// <summary>Sets the index buffer of the next indexed draws.</summary>
    /// <param name="buffer">The buffer, with the INDEX usage.</param>
    /// <param name="indexFormat">The format of the indices.</param>
    /// <param name="offset">The offset of the indices in the buffer.</param>
    /// <param name="size">The size of the indices in bytes (the rest of the buffer by default).</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurendercommandsmixin-setindexbuffer"/>
    [IdlMember("setIndexBuffer", "https://gpuweb.github.io/gpuweb/#dom-gpurendercommandsmixin-setindexbuffer")]
    public void SetIndexBuffer(GpuBuffer buffer, GpuIndexFormat indexFormat, ulong offset = 0, ulong? size = null)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (!ValidateState())
            return;

        var boundSize = size ?? (offset <= buffer.Size ? buffer.Size - offset : 0);
        string? error = null;
        if (!buffer.IsValidToUseWith(Device))
        {
            error = $"{buffer.Describe()} is invalid.";
        }
        else if ((buffer.Usage & GpuBufferUsage.Index) == 0)
        {
            error = $"{buffer.Describe()} does not have the INDEX usage.";
        }
        else if (offset % (indexFormat == GpuIndexFormat.Uint16 ? 2UL : 4UL) != 0)
        {
            error = "The offset of the index buffer is not a multiple of the size of the indices.";
        }
        else if (offset > buffer.Size || (UInt128)offset + boundSize > buffer.Size)
        {
            error = "The index buffer range is out of the bounds of the buffer.";
        }

        if (!Check(error))
            return;

        Resources.Add(buffer);
        UsageScope.Add(buffer, GpuInternalUsage.Input);
        IndexBuffer = new GpuIndexBufferBinding(buffer, indexFormat, offset, boundSize);
    }

    /// <summary>Sets a vertex buffer of the next draws.</summary>
    /// <param name="slot">The slot of the vertex buffer.</param>
    /// <param name="buffer">The buffer, with the VERTEX usage, or null to unset the slot.</param>
    /// <param name="offset">The offset of the vertices in the buffer, a multiple of 4.</param>
    /// <param name="size">The size of the vertices in bytes (the rest of the buffer by default).</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurendercommandsmixin-setvertexbuffer"/>
    [IdlMember("setVertexBuffer", "https://gpuweb.github.io/gpuweb/#dom-gpurendercommandsmixin-setvertexbuffer")]
    public void SetVertexBuffer(uint slot, GpuBuffer? buffer, ulong offset = 0, ulong? size = null)
    {
        if (!ValidateState())
            return;

        if (slot >= Device.Limit(GpuLimit.MaxVertexBuffers))
        {
            InvalidateWith($"The vertex buffer slot {slot} exceeds the maxVertexBuffers limit.");
            return;
        }

        if (buffer is null)
        {
            VertexBuffers[slot] = null;
            return;
        }

        var boundSize = size ?? (offset <= buffer.Size ? buffer.Size - offset : 0);
        string? error = null;
        if (!buffer.IsValidToUseWith(Device))
        {
            error = $"{buffer.Describe()} is invalid.";
        }
        else if ((buffer.Usage & GpuBufferUsage.Vertex) == 0)
        {
            error = $"{buffer.Describe()} does not have the VERTEX usage.";
        }
        else if (offset % 4 != 0)
        {
            error = "The offset of a vertex buffer must be a multiple of 4.";
        }
        else if (offset > buffer.Size || (UInt128)offset + boundSize > buffer.Size)
        {
            error = "The vertex buffer range is out of the bounds of the buffer.";
        }

        if (!Check(error))
            return;

        Resources.Add(buffer);
        UsageScope.Add(buffer, GpuInternalUsage.Input);
        VertexBuffers[slot] = new GpuVertexBufferBinding(buffer, offset, boundSize);
    }

    /// <summary>Draws primitives.</summary>
    /// <param name="vertexCount">The number of vertices.</param>
    /// <param name="instanceCount">The number of instances.</param>
    /// <param name="firstVertex">The index of the first vertex.</param>
    /// <param name="firstInstance">The index of the first instance.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurendercommandsmixin-draw"/>
    [IdlMember("draw", "https://gpuweb.github.io/gpuweb/#dom-gpurendercommandsmixin-draw")]
    public void Draw(uint vertexCount, uint instanceCount = 1, uint firstVertex = 0, uint firstInstance = 0)
    {
        if (!ValidateState())
            return;

        if (!Check(ValidateDraw(indexed: false) ?? ValidateVertexBufferRanges(GpuVertexStepMode.Vertex, (ulong)firstVertex + vertexCount) ?? ValidateVertexBufferRanges(GpuVertexStepMode.Instance, (ulong)firstInstance + instanceCount)))
            return;

        AddDraw(new GpuDrawCommand(Pipeline!, SnapshotBindGroups(Pipeline!), Immediates, [.. VertexBuffers], null, Indexed: false, vertexCount, instanceCount, firstVertex, 0, firstInstance, null, 0));
    }

    /// <summary>Draws indexed primitives.</summary>
    /// <param name="indexCount">The number of indices.</param>
    /// <param name="instanceCount">The number of instances.</param>
    /// <param name="firstIndex">The index of the first index in the index buffer.</param>
    /// <param name="baseVertex">The value added to the indices.</param>
    /// <param name="firstInstance">The index of the first instance.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurendercommandsmixin-drawindexed"/>
    [IdlMember("drawIndexed", "https://gpuweb.github.io/gpuweb/#dom-gpurendercommandsmixin-drawindexed")]
    public void DrawIndexed(uint indexCount, uint instanceCount = 1, uint firstIndex = 0, int baseVertex = 0, uint firstInstance = 0)
    {
        if (!ValidateState())
            return;

        if (!Check(ValidateDraw(indexed: true) ?? ValidateVertexBufferRanges(GpuVertexStepMode.Instance, (ulong)firstInstance + instanceCount)))
            return;

        var index = IndexBuffer!;
        var indexSize = index.Format == GpuIndexFormat.Uint16 ? 2UL : 4UL;
        if (!Check((ulong)firstIndex + indexCount > index.Size / indexSize ? "The indices are out of the bounds of the index buffer." : null))
            return;

        AddDraw(new GpuDrawCommand(Pipeline!, SnapshotBindGroups(Pipeline!), Immediates, [.. VertexBuffers], index, Indexed: true, indexCount, instanceCount, firstIndex, baseVertex, firstInstance, null, 0));
    }

    /// <summary>Draws primitives whose parameters are read from a buffer.</summary>
    /// <param name="indirectBuffer">The buffer, with the INDIRECT usage.</param>
    /// <param name="indirectOffset">The offset of the four 32-bit parameters, a multiple of 4.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurendercommandsmixin-drawindirect"/>
    [IdlMember("drawIndirect", "https://gpuweb.github.io/gpuweb/#dom-gpurendercommandsmixin-drawindirect")]
    public void DrawIndirect(GpuBuffer indirectBuffer, ulong indirectOffset)
    {
        ArgumentNullException.ThrowIfNull(indirectBuffer);
        if (!ValidateState())
            return;

        if (!Check(ValidateDraw(indexed: false) ?? ValidateIndirectBuffer(Device, indirectBuffer, indirectOffset, 16)))
            return;

        Resources.Add(indirectBuffer);
        UsageScope.Add(indirectBuffer, GpuInternalUsage.Input);
        AddDraw(new GpuDrawCommand(Pipeline!, SnapshotBindGroups(Pipeline!), Immediates, [.. VertexBuffers], null, Indexed: false, 0, 0, 0, 0, 0, indirectBuffer, indirectOffset));
    }

    /// <summary>Draws indexed primitives whose parameters are read from a buffer.</summary>
    /// <param name="indirectBuffer">The buffer, with the INDIRECT usage.</param>
    /// <param name="indirectOffset">The offset of the five 32-bit parameters, a multiple of 4.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurendercommandsmixin-drawindexedindirect"/>
    [IdlMember("drawIndexedIndirect", "https://gpuweb.github.io/gpuweb/#dom-gpurendercommandsmixin-drawindexedindirect")]
    public void DrawIndexedIndirect(GpuBuffer indirectBuffer, ulong indirectOffset)
    {
        ArgumentNullException.ThrowIfNull(indirectBuffer);
        if (!ValidateState())
            return;

        if (!Check(ValidateDraw(indexed: true) ?? ValidateIndirectBuffer(Device, indirectBuffer, indirectOffset, 20)))
            return;

        Resources.Add(indirectBuffer);
        UsageScope.Add(indirectBuffer, GpuInternalUsage.Input);
        AddDraw(new GpuDrawCommand(Pipeline!, SnapshotBindGroups(Pipeline!), Immediates, [.. VertexBuffers], IndexBuffer, Indexed: true, 0, 0, 0, 0, 0, indirectBuffer, indirectOffset));
    }

    internal static string? ValidateIndirectBuffer(GpuDevice device, GpuBuffer buffer, ulong offset, ulong size)
    {
        if (!buffer.IsValidToUseWith(device))
            return $"{buffer.Describe()} is invalid.";

        if ((buffer.Usage & GpuBufferUsage.Indirect) == 0)
            return $"{buffer.Describe()} does not have the INDIRECT usage.";

        if (offset % 4 != 0)
            return "The indirect offset must be a multiple of 4.";

        if ((UInt128)offset + size > buffer.Size)
            return "The indirect parameters are out of the bounds of the buffer.";

        return null;
    }

    private void AddDraw(GpuDrawCommand command)
    {
        RenderCommands.Add(command);
        AddDrawCount(1);
    }

    /// <summary>Counts draws (also the draws of the render bundles executed by a render pass).</summary>
    private protected void AddDrawCount(ulong count)
    {
        DrawCount += count;
        OnDraw();
    }

    // In a render pass, the bind groups are part of the usage scope even when no draw uses them
    // (https://gpuweb.github.io/gpuweb/#dom-gpubindingcommandsmixin-setbindgroup)
    private protected override void OnBindGroupSet(GpuBindGroup bindGroup) => AddUsages(UsageScope, bindGroup);

    /// <summary>Called after a draw is recorded (the render pass checks its maxDrawCount).</summary>
    private protected virtual void OnDraw()
    {
    }

    // https://gpuweb.github.io/gpuweb/#abstract-opdef-valid-to-draw
    private string? ValidateDraw(bool indexed)
    {
        if (Pipeline is not { } pipeline)
            return "No pipeline is set.";

        if (ValidateBindGroups(pipeline) is { } error)
            return error;

        if (ValidateImmediates(pipeline) is { } immediateError)
            return immediateError;

        var buffers = pipeline.Descriptor.Vertex.Buffers;
        for (var i = 0; i < buffers.Count; i++)
        {
            if (buffers[i] is not null && VertexBuffers[i] is null)
                return $"The vertex buffer {i} is not set.";
        }

        if (indexed)
        {
            if (IndexBuffer is not { } index)
                return "No index buffer is set.";

            // An indexed draw of a strip topology requires the stripIndexFormat of the pipeline, equal to the format of the index buffer
            var primitive = pipeline.Descriptor.Primitive;
            if (primitive.Topology is GpuPrimitiveTopology.LineStrip or GpuPrimitiveTopology.TriangleStrip && primitive.StripIndexFormat != index.Format)
                return "The format of the index buffer does not match the stripIndexFormat of the pipeline.";
        }

        return null;
    }

    private string? ValidateVertexBufferRanges(GpuVertexStepMode stepMode, ulong strideCount)
    {
        var buffers = Pipeline!.Descriptor.Vertex.Buffers;
        for (var i = 0; i < buffers.Count; i++)
        {
            if (buffers[i] is not { } layout || layout.StepMode != stepMode || strideCount == 0)
                continue;

            var lastStride = 0UL;
            foreach (var attribute in layout.Attributes)
            {
                lastStride = Math.Max(lastStride, attribute.Offset + (ulong)GpuVertexFormats.Get(attribute.Format).ByteSize);
            }

            var required = (UInt128)(strideCount - 1) * layout.ArrayStride + lastStride;
            if (required > VertexBuffers[i]!.Size)
                return $"The draw reads out of the bounds of the vertex buffer {i}.";
        }

        return null;
    }
}
