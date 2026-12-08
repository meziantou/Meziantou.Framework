#pragma warning disable MA0048 // File name must match type name: the command encoders and the command buffers
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>The state of an encoder (https://gpuweb.github.io/gpuweb/#encoder-state).</summary>
internal enum GpuEncoderState
{
    Open,
    Locked,
    Ended,
}

/// <summary>The base of the encoders (the <c>GPUCommandsMixin</c> and <c>GPUDebugCommandsMixin</c> mixins).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpudebugcommandsmixin"/>
[IdlInterface("GPUDebugCommandsMixin", "https://gpuweb.github.io/gpuweb/#gpudebugcommandsmixin")]
public abstract class GpuDebugCommandsMixin : GpuObjectBase
{
    private int _debugGroupDepth;

    private protected GpuDebugCommandsMixin(GpuDevice device, string? label)
        : base(device, label)
    {
    }

    internal GpuEncoderState State { get; set; }

    /// <summary>The message of the first error that invalidated the encoder, reported by <c>finish()</c> or <c>end()</c>.</summary>
    internal string? FirstError { get; private set; }

    internal bool HasOpenDebugGroups => _debugGroupDepth > 0;

    /// <summary>Begins a debug group.</summary>
    /// <param name="groupLabel">The label of the group.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudebugcommandsmixin-pushdebuggroup"/>
    [IdlMember("pushDebugGroup", "https://gpuweb.github.io/gpuweb/#dom-gpudebugcommandsmixin-pushdebuggroup")]
    public void PushDebugGroup(string groupLabel)
    {
        ArgumentNullException.ThrowIfNull(groupLabel);
        if (ValidateState())
        {
            _debugGroupDepth++;
        }
    }

    /// <summary>Ends the last debug group.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudebugcommandsmixin-popdebuggroup"/>
    [IdlMember("popDebugGroup", "https://gpuweb.github.io/gpuweb/#dom-gpudebugcommandsmixin-popdebuggroup")]
    public void PopDebugGroup()
    {
        if (!ValidateState())
            return;

        if (_debugGroupDepth == 0)
        {
            InvalidateWith("There is no debug group to pop.");
            return;
        }

        _debugGroupDepth--;
    }

    /// <summary>Inserts a debug marker.</summary>
    /// <param name="markerLabel">The label of the marker.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudebugcommandsmixin-insertdebugmarker"/>
    [IdlMember("insertDebugMarker", "https://gpuweb.github.io/gpuweb/#dom-gpudebugcommandsmixin-insertdebugmarker")]
    public void InsertDebugMarker(string markerLabel)
    {
        ArgumentNullException.ThrowIfNull(markerLabel);
        ValidateState();
    }

    /// <summary>
    /// Validates the encoder state (https://gpuweb.github.io/gpuweb/#abstract-opdef-validate-the-encoder-state): a locked
    /// encoder is invalidated, and the use of an ended encoder is a validation error.
    /// </summary>
    internal bool ValidateState()
    {
        switch (State)
        {
            case GpuEncoderState.Open:
                return true;

            case GpuEncoderState.Locked:
                InvalidateWith($"{Describe()} is locked by a pass.");
                return false;

            default:
                Device.ValidationError($"{Describe()} is ended.");
                return false;
        }
    }

    /// <summary>Invalidates the encoder (https://gpuweb.github.io/gpuweb/#abstract-opdef-invalidate): the error is reported when it ends.</summary>
    internal void InvalidateWith(string message)
    {
        FirstError ??= message;
        Invalidate();
    }

    /// <summary>Runs the validation of a command: an error invalidates the encoder.</summary>
    internal bool Check(string? error)
    {
        if (error is null)
            return true;

        InvalidateWith(error);
        return false;
    }
}

/// <summary>A command encoder: records the copies and the passes of a command buffer.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpucommandencoder"/>
[IdlInterface("GPUCommandEncoder", "https://gpuweb.github.io/gpuweb/#gpucommandencoder")]
public sealed class GpuCommandEncoder : GpuDebugCommandsMixin
{
    internal GpuCommandEncoder(GpuDevice device, string? label)
        : base(device, label)
    {
        if (device.IsLost)
        {
            Invalidate();
        }
    }

    internal List<GpuCommand> Commands { get; } = [];

    /// <summary>The resources used by the commands, checked by <c>submit()</c>.</summary>
    internal GpuResourceSet Resources { get; } = new();

    /// <summary>Begins a render pass.</summary>
    /// <param name="descriptor">The attachments of the pass.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-beginrenderpass"/>
    [IdlMember("beginRenderPass", "https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-beginrenderpass")]
    public GpuRenderPassEncoder BeginRenderPass(GpuRenderPassDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return GpuRenderPassEncoder.Begin(this, descriptor);
    }

    /// <summary>Begins a compute pass.</summary>
    /// <param name="descriptor">The timestamp writes of the pass.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-begincomputepass"/>
    [IdlMember("beginComputePass", "https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-begincomputepass")]
    public GpuComputePassEncoder BeginComputePass(GpuComputePassDescriptor? descriptor = null) => GpuComputePassEncoder.Begin(this, descriptor ?? new GpuComputePassDescriptor());

    /// <summary>Copies the beginning of a buffer to the beginning of another buffer.</summary>
    /// <param name="source">The source buffer.</param>
    /// <param name="destination">The destination buffer.</param>
    /// <param name="size">The number of bytes (the size of the source by default).</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-copybuffertobuffer"/>
    [IdlMember("copyBufferToBuffer", "https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-copybuffertobuffer")]
    public void CopyBufferToBuffer(GpuBuffer source, GpuBuffer destination, ulong? size = null) => CopyBufferToBuffer(source, 0, destination, 0, size);

    /// <summary>Copies a range of a buffer to another buffer.</summary>
    /// <param name="source">The source buffer.</param>
    /// <param name="sourceOffset">The offset in the source, a multiple of 4.</param>
    /// <param name="destination">The destination buffer.</param>
    /// <param name="destinationOffset">The offset in the destination, a multiple of 4.</param>
    /// <param name="size">The number of bytes, a multiple of 4 (the rest of the source by default).</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-copybuffertobuffer-source-sourceoffset-destination-destinationoffset-size"/>
    [IdlMember("copyBufferToBuffer", "https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-copybuffertobuffer-source-sourceoffset-destination-destinationoffset-size")]
    public void CopyBufferToBuffer(GpuBuffer source, ulong sourceOffset, GpuBuffer destination, ulong destinationOffset, ulong? size = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        if (!ValidateState())
            return;

        var copySize = size ?? (sourceOffset <= source.Size ? source.Size - sourceOffset : 0);
        if (size is null && sourceOffset > source.Size)
        {
            InvalidateWith("The source offset is out of the bounds of the source buffer.");
            return;
        }

        if (!Check(ValidateBufferToBuffer(source, sourceOffset, destination, destinationOffset, copySize)))
            return;

        Resources.Add(source);
        Resources.Add(destination);
        if (copySize > 0)
        {
            Commands.Add(new GpuCopyBufferToBufferCommand(source, sourceOffset, destination, destinationOffset, copySize));
        }
    }

    private string? ValidateBufferToBuffer(GpuBuffer source, ulong sourceOffset, GpuBuffer destination, ulong destinationOffset, ulong size)
    {
        if (!source.IsValidToUseWith(Device))
            return $"{source.Describe()} is invalid.";

        if (!destination.IsValidToUseWith(Device))
            return $"{destination.Describe()} is invalid.";

        if ((source.Usage & GpuBufferUsage.CopySrc) == 0)
            return $"{source.Describe()} does not have the COPY_SRC usage.";

        if ((destination.Usage & GpuBufferUsage.CopyDst) == 0)
            return $"{destination.Describe()} does not have the COPY_DST usage.";

        if (size % 4 != 0 || sourceOffset % 4 != 0 || destinationOffset % 4 != 0)
            return "The size and the offsets of a copy between buffers must be multiples of 4.";

        if ((UInt128)sourceOffset + size > source.Size)
            return "The copy is out of the bounds of the source buffer.";

        if ((UInt128)destinationOffset + size > destination.Size)
            return "The copy is out of the bounds of the destination buffer.";

        if (source == destination)
            return "The source and the destination of a copy must be different buffers.";

        return null;
    }

    /// <summary>Copies texels from a buffer to a texture.</summary>
    /// <param name="source">The buffer and the layout of the texels in the buffer.</param>
    /// <param name="destination">The texture, its mip level, the origin and the aspect.</param>
    /// <param name="copySize">The size of the copy.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-copybuffertotexture"/>
    [IdlMember("copyBufferToTexture", "https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-copybuffertotexture")]
    public void CopyBufferToTexture(GpuTexelCopyBufferInfo source, GpuTexelCopyTextureInfo destination, GpuExtent3D copySize)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        var size = GpuConversions.ToExtent(copySize);
        var region = GpuCopyValidation.Resolve(destination);
        if (!ValidateState())
            return;

        var (layout, error) = GpuCopyValidation.ValidateBufferTextureCopy(Device, source, region, size, toTexture: true);
        if (!Check(error))
            return;

        Resources.Add(source.Buffer);
        Resources.Add(region.Texture);
        Commands.Add(new GpuCopyBufferToTextureCommand(source.Buffer, layout, region, size));
    }

    /// <summary>Copies texels from a texture to a buffer.</summary>
    /// <param name="source">The texture, its mip level, the origin and the aspect.</param>
    /// <param name="destination">The buffer and the layout of the texels in the buffer.</param>
    /// <param name="copySize">The size of the copy.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-copytexturetobuffer"/>
    [IdlMember("copyTextureToBuffer", "https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-copytexturetobuffer")]
    public void CopyTextureToBuffer(GpuTexelCopyTextureInfo source, GpuTexelCopyBufferInfo destination, GpuExtent3D copySize)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        var size = GpuConversions.ToExtent(copySize);
        var region = GpuCopyValidation.Resolve(source);
        if (!ValidateState())
            return;

        var (layout, error) = GpuCopyValidation.ValidateBufferTextureCopy(Device, destination, region, size, toTexture: false);
        if (!Check(error))
            return;

        Resources.Add(destination.Buffer);
        Resources.Add(region.Texture);
        Commands.Add(new GpuCopyTextureToBufferCommand(region, destination.Buffer, layout, size));
    }

    /// <summary>Copies texels from a texture to another texture.</summary>
    /// <param name="source">The source texture, its mip level, the origin and the aspect.</param>
    /// <param name="destination">The destination texture, its mip level, the origin and the aspect.</param>
    /// <param name="copySize">The size of the copy.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-copytexturetotexture"/>
    [IdlMember("copyTextureToTexture", "https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-copytexturetotexture")]
    public void CopyTextureToTexture(GpuTexelCopyTextureInfo source, GpuTexelCopyTextureInfo destination, GpuExtent3D copySize)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        var size = GpuConversions.ToExtent(copySize);
        var sourceRegion = GpuCopyValidation.Resolve(source);
        var destinationRegion = GpuCopyValidation.Resolve(destination);
        if (!ValidateState())
            return;

        if (!Check(ValidateTextureToTexture(sourceRegion, destinationRegion, size)))
            return;

        Resources.Add(sourceRegion.Texture);
        Resources.Add(destinationRegion.Texture);
        Commands.Add(new GpuCopyTextureToTextureCommand(sourceRegion, destinationRegion, size));
    }

    // https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-copytexturetotexture
    private string? ValidateTextureToTexture(GpuTextureCopyRegion source, GpuTextureCopyRegion destination, GpuExtent size)
    {
        if (GpuCopyValidation.ValidateTextureCopy(Device, source, size) is { } sourceError)
            return sourceError;

        if (GpuCopyValidation.ValidateTextureCopy(Device, destination, size) is { } destinationError)
            return destinationError;

        var sourceTexture = source.Texture;
        var destinationTexture = destination.Texture;
        if ((sourceTexture.Usage & GpuTextureUsage.CopySrc) == 0)
            return $"{sourceTexture.Describe()} does not have the COPY_SRC usage.";

        if ((destinationTexture.Usage & GpuTextureUsage.CopyDst) == 0)
            return $"{destinationTexture.Describe()} does not have the COPY_DST usage.";

        if (sourceTexture.SampleCount != destinationTexture.SampleCount)
            return "The source and the destination textures must have the same sample count.";

        if (sourceTexture.Format != destinationTexture.Format && GpuFormats.Get(sourceTexture.Format).SrgbPair != destinationTexture.Format)
            return "The formats of the source and the destination textures are not copy-compatible.";

        var info = sourceTexture.FormatInfo;
        if (info.IsDepthOrStencil && (source.Aspect != GpuTextureAspect.All && !IsOnlyAspect(info, source.Aspect) || destination.Aspect != GpuTextureAspect.All && !IsOnlyAspect(info, destination.Aspect)))
            return "A copy of a depth-stencil texture must copy all its aspects.";

        if (sourceTexture == destinationTexture)
        {
            // The subresources of the copy must not overlap
            var sourceLayers = sourceTexture.Dimension == GpuTextureDimension.TwoD ? (source.Origin.Z, size.DepthOrArrayLayers) : (0u, 1u);
            var destinationLayers = destinationTexture.Dimension == GpuTextureDimension.TwoD ? (destination.Origin.Z, size.DepthOrArrayLayers) : (0u, 1u);
            if (source.MipLevel == destination.MipLevel && sourceLayers.Item1 < destinationLayers.Item1 + destinationLayers.Item2 && destinationLayers.Item1 < sourceLayers.Item1 + sourceLayers.Item2)
                return "The source and the destination subresources of a copy must not overlap.";
        }

        return null;

        static bool IsOnlyAspect(GpuFormatInfo info, GpuTextureAspect aspect) => info.Kind != GpuFormatKind.DepthStencil && GpuFormats.HasAspect(info, aspect);
    }

    /// <summary>Fills a range of a buffer with zeros.</summary>
    /// <param name="buffer">The buffer.</param>
    /// <param name="offset">The offset of the range, a multiple of 4.</param>
    /// <param name="size">The size of the range, a multiple of 4 (the rest of the buffer by default).</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-clearbuffer"/>
    [IdlMember("clearBuffer", "https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-clearbuffer")]
    public void ClearBuffer(GpuBuffer buffer, ulong offset = 0, ulong? size = null)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (!ValidateState())
            return;

        if (size is null && offset > buffer.Size)
        {
            InvalidateWith("The offset is out of the bounds of the buffer.");
            return;
        }

        var clearSize = size ?? buffer.Size - offset;
        string? error = null;
        if (!buffer.IsValidToUseWith(Device))
        {
            error = $"{buffer.Describe()} is invalid.";
        }
        else if ((buffer.Usage & GpuBufferUsage.CopyDst) == 0)
        {
            error = $"{buffer.Describe()} does not have the COPY_DST usage.";
        }
        else if (clearSize % 4 != 0 || offset % 4 != 0)
        {
            error = "The offset and the size of a clear must be multiples of 4.";
        }
        else if ((UInt128)offset + clearSize > buffer.Size)
        {
            error = "The clear is out of the bounds of the buffer.";
        }

        if (!Check(error))
            return;

        Resources.Add(buffer);
        if (clearSize > 0)
        {
            Commands.Add(new GpuClearBufferCommand(buffer, offset, clearSize));
        }
    }

    /// <summary>Writes the results of queries to a buffer, as 64-bit unsigned integers.</summary>
    /// <param name="querySet">The query set.</param>
    /// <param name="firstQuery">The index of the first query.</param>
    /// <param name="queryCount">The number of queries.</param>
    /// <param name="destination">The buffer, with the QUERY_RESOLVE usage.</param>
    /// <param name="destinationOffset">The offset in the buffer, a multiple of 256.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-resolvequeryset"/>
    [IdlMember("resolveQuerySet", "https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-resolvequeryset")]
    public void ResolveQuerySet(GpuQuerySet querySet, uint firstQuery, uint queryCount, GpuBuffer destination, ulong destinationOffset)
    {
        ArgumentNullException.ThrowIfNull(querySet);
        ArgumentNullException.ThrowIfNull(destination);
        if (!ValidateState())
            return;

        string? error = null;
        if (!querySet.IsValidToUseWith(Device))
        {
            error = $"{querySet.Describe()} is invalid.";
        }
        else if (!destination.IsValidToUseWith(Device))
        {
            error = $"{destination.Describe()} is invalid.";
        }
        else if ((destination.Usage & GpuBufferUsage.QueryResolve) == 0)
        {
            error = $"{destination.Describe()} does not have the QUERY_RESOLVE usage.";
        }
        else if (firstQuery >= querySet.Count || (ulong)firstQuery + queryCount > querySet.Count)
        {
            error = "The queries are out of the range of the query set.";
        }
        else if (destinationOffset % 256 != 0)
        {
            error = "The destination offset must be a multiple of 256.";
        }
        else if ((UInt128)destinationOffset + 8UL * queryCount > destination.Size)
        {
            error = "The results are out of the bounds of the destination buffer.";
        }

        if (!Check(error))
            return;

        Resources.Add(querySet);
        Resources.Add(destination);
        Commands.Add(new GpuResolveQuerySetCommand(querySet, firstQuery, queryCount, destination, destinationOffset));
    }

    /// <summary>Ends the encoding: returns a command buffer to submit to the queue.</summary>
    /// <param name="descriptor">The label of the command buffer.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-finish"/>
    [IdlMember("finish", "https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-finish")]
    public GpuCommandBuffer Finish(GpuCommandBufferDescriptor? descriptor = null)
    {
        var commandBuffer = new GpuCommandBuffer(Device, descriptor?.Label, Commands, Resources);
        string? error = null;
        if (State == GpuEncoderState.Ended)
        {
            error = $"{Describe()} is already finished.";
        }
        else if (State == GpuEncoderState.Locked)
        {
            error = $"{Describe()} has a pass that was not ended.";
        }
        else if (!IsValid)
        {
            error = FirstError ?? $"{Describe()} is invalid.";
        }
        else if (HasOpenDebugGroups)
        {
            error = "The debug groups of the encoder are not all popped.";
        }

        State = GpuEncoderState.Ended;
        if (error is not null)
        {
            Device.ValidationError(error);
            commandBuffer.Invalidate();
        }
        else if (Device.IsLost)
        {
            commandBuffer.Invalidate();
        }

        return commandBuffer;
    }

    /// <summary>Adds the commands and the resources of a pass that ended.</summary>
    internal void OnPassEnded(GpuCommand command, GpuResourceSet resources)
    {
        State = GpuEncoderState.Open;
        Commands.Add(command);
        Resources.Merge(resources);
    }
}

/// <summary>The resources used by a command buffer, whose state is checked by <c>submit()</c>.</summary>
internal sealed class GpuResourceSet
{
    public HashSet<GpuBuffer> Buffers { get; } = [];

    public HashSet<GpuTexture> Textures { get; } = [];

    public HashSet<GpuQuerySet> QuerySets { get; } = [];

    public HashSet<GpuExternalTexture> ExternalTextures { get; } = [];

    public void Add(GpuBuffer buffer) => Buffers.Add(buffer);

    public void Add(GpuTexture texture) => Textures.Add(texture);

    public void Add(GpuQuerySet querySet) => QuerySets.Add(querySet);

    public void Add(GpuBindGroup group)
    {
        foreach (var resource in group.Resources.Values)
        {
            switch (resource)
            {
                case GpuBufferResource buffer:
                    Buffers.Add(buffer.Buffer);
                    break;
                case GpuTextureResource texture:
                    Textures.Add(texture.View.Texture);
                    break;
                case GpuExternalTextureResource { ExternalTexture: { } external }:
                    ExternalTextures.Add(external);
                    break;
                case GpuExternalTextureResource { View: { } view }:
                    Textures.Add(view.Texture);
                    break;
            }
        }
    }

    public void Merge(GpuResourceSet other)
    {
        Buffers.UnionWith(other.Buffers);
        Textures.UnionWith(other.Textures);
        QuerySets.UnionWith(other.QuerySets);
        ExternalTextures.UnionWith(other.ExternalTextures);
    }

    /// <summary>Returns why the resources cannot be used by a submitted command buffer, or null (https://gpuweb.github.io/gpuweb/#dom-gpuqueue-submit).</summary>
    public string? ValidateForSubmit()
    {
        foreach (var buffer in Buffers)
        {
            if (buffer.IsDestroyed)
                return $"{buffer.Describe()} is destroyed.";

            if (buffer.IsMappedOrPending)
                return $"{buffer.Describe()} is mapped.";
        }

        foreach (var texture in Textures)
        {
            if (texture.IsDestroyed)
                return $"{texture.Describe()} is destroyed.";
        }

        foreach (var querySet in QuerySets)
        {
            if (querySet.IsDestroyed)
                return $"{querySet.Describe()} is destroyed.";
        }

        foreach (var externalTexture in ExternalTextures)
        {
            if (externalTexture.IsExpired)
                return $"{externalTexture.Describe()} is expired.";
        }

        return null;
    }
}

/// <summary>A command buffer: the recorded commands of an encoder, submitted once to the queue.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpucommandbuffer"/>
[IdlInterface("GPUCommandBuffer", "https://gpuweb.github.io/gpuweb/#gpucommandbuffer")]
public sealed class GpuCommandBuffer : GpuObjectBase
{
    internal GpuCommandBuffer(GpuDevice device, string? label, IReadOnlyList<GpuCommand> commands, GpuResourceSet resources)
        : base(device, label)
    {
        Commands = commands;
        Resources = resources;
    }

    internal IReadOnlyList<GpuCommand> Commands { get; }

    internal GpuResourceSet Resources { get; }

    internal bool IsSubmitted { get; set; }
}
