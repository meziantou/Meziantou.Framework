#pragma warning disable MA0048 // File name must match type name: the commands recorded by the encoders
using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>A resolved <c>GPUExtent3D</c>.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct GpuExtent(uint Width, uint Height, uint DepthOrArrayLayers);

/// <summary>A resolved <c>GPUOrigin3D</c>.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct GpuOrigin(uint X, uint Y, uint Z);

/// <summary>The resolved layout of the texels of a copy in a buffer (https://gpuweb.github.io/gpuweb/#gputexelcopybufferlayout).</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct GpuTexelLayout(ulong Offset, ulong BytesPerRow, ulong RowsPerImage);

/// <summary>A subresource region of a copy (https://gpuweb.github.io/gpuweb/#gputexelcopytextureinfo).</summary>
internal sealed record GpuTextureCopyRegion(GpuTexture Texture, uint MipLevel, GpuOrigin Origin, GpuTextureAspect Aspect);

/// <summary>A command of a command buffer, validated by the encoder.</summary>
internal abstract record GpuCommand;

internal sealed record GpuCopyBufferToBufferCommand(GpuBuffer Source, ulong SourceOffset, GpuBuffer Destination, ulong DestinationOffset, ulong Size) : GpuCommand;

internal sealed record GpuClearBufferCommand(GpuBuffer Buffer, ulong Offset, ulong Size) : GpuCommand;

internal sealed record GpuCopyBufferToTextureCommand(GpuBuffer Buffer, GpuTexelLayout Layout, GpuTextureCopyRegion Destination, GpuExtent Size) : GpuCommand;

internal sealed record GpuCopyTextureToBufferCommand(GpuTextureCopyRegion Source, GpuBuffer Buffer, GpuTexelLayout Layout, GpuExtent Size) : GpuCommand;

internal sealed record GpuCopyTextureToTextureCommand(GpuTextureCopyRegion Source, GpuTextureCopyRegion Destination, GpuExtent Size) : GpuCommand;

internal sealed record GpuResolveQuerySetCommand(GpuQuerySet QuerySet, uint FirstQuery, uint QueryCount, GpuBuffer Destination, ulong DestinationOffset) : GpuCommand;

internal sealed record GpuWriteTimestampCommand(GpuQuerySet QuerySet, uint QueryIndex) : GpuCommand;

/// <summary>A bind group set by <c>setBindGroup()</c>, with its dynamic offsets.</summary>
internal sealed record GpuBoundGroup(GpuBindGroup Group, uint[] DynamicOffsets);

/// <summary>A dispatch of a compute pass, with the state of the pass.</summary>
internal sealed record GpuDispatchCommand(GpuComputePipeline Pipeline, GpuBoundGroup?[] BindGroups, byte[] Immediates, uint X, uint Y, uint Z, GpuBuffer? IndirectBuffer, ulong IndirectOffset);

internal sealed record GpuComputePassCommand(IReadOnlyList<GpuDispatchCommand> Dispatches, GpuQuerySet? TimestampQuerySet, uint? BeginningOfPassWriteIndex, uint? EndOfPassWriteIndex) : GpuCommand;

/// <summary>A resolved color attachment of a render pass (https://gpuweb.github.io/gpuweb/#color-attachments).</summary>
internal sealed record GpuColorAttachment(GpuTextureView View, uint DepthSlice, GpuTextureView? ResolveTarget, double[] ClearValue, GpuLoadOp LoadOp, GpuStoreOp StoreOp);

/// <summary>A resolved depth-stencil attachment of a render pass.</summary>
internal sealed record GpuDepthStencilAttachment(GpuTextureView View, float DepthClearValue, GpuLoadOp? DepthLoadOp, GpuStoreOp? DepthStoreOp, bool DepthReadOnly, uint StencilClearValue, GpuLoadOp? StencilLoadOp, GpuStoreOp? StencilStoreOp, bool StencilReadOnly);

/// <summary>A command of a render pass.</summary>
internal abstract record GpuRenderCommand;

internal sealed record GpuSetViewportCommand(float X, float Y, float Width, float Height, float MinDepth, float MaxDepth) : GpuRenderCommand;

internal sealed record GpuSetScissorRectCommand(uint X, uint Y, uint Width, uint Height) : GpuRenderCommand;

internal sealed record GpuSetBlendConstantCommand(double R, double G, double B, double A) : GpuRenderCommand;

internal sealed record GpuSetStencilReferenceCommand(uint Reference) : GpuRenderCommand;

internal sealed record GpuBeginOcclusionQueryCommand(uint QueryIndex) : GpuRenderCommand;

internal sealed record GpuEndOcclusionQueryCommand : GpuRenderCommand;

/// <summary>A vertex buffer set by <c>setVertexBuffer()</c>.</summary>
internal sealed record GpuVertexBufferBinding(GpuBuffer Buffer, ulong Offset, ulong Size);

/// <summary>The index buffer set by <c>setIndexBuffer()</c>.</summary>
internal sealed record GpuIndexBufferBinding(GpuBuffer Buffer, GpuIndexFormat Format, ulong Offset, ulong Size);

/// <summary>A draw, with the state of the pass or of the bundle.</summary>
internal sealed record GpuDrawCommand(
    GpuRenderPipeline Pipeline,
    GpuBoundGroup?[] BindGroups,
    byte[] Immediates,
    GpuVertexBufferBinding?[] VertexBuffers,
    GpuIndexBufferBinding? IndexBuffer,
    bool Indexed,
    uint Count,
    uint InstanceCount,
    uint First,
    int BaseVertex,
    uint FirstInstance,
    GpuBuffer? IndirectBuffer,
    ulong IndirectOffset) : GpuRenderCommand;

/// <summary>The execution of the draws of a bundle: the bundle is referenced, as the same one can be executed thousands of times.</summary>
internal sealed record GpuExecuteBundleCommand(GpuRenderBundle Bundle) : GpuRenderCommand;

internal sealed record GpuRenderPassCommand(
    GpuColorAttachment?[] ColorAttachments,
    GpuDepthStencilAttachment? DepthStencilAttachment,
    GpuQuerySet? OcclusionQuerySet,
    GpuQuerySet? TimestampQuerySet,
    uint? BeginningOfPassWriteIndex,
    uint? EndOfPassWriteIndex,
    uint Width,
    uint Height,
    uint SampleCount,
    IReadOnlyList<GpuRenderCommand> Commands) : GpuCommand;
