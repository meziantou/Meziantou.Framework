#pragma warning disable MA0048 // File name must match type name: the render pass encoder, the render bundles and their encoder
namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>A render pass encoder: records the draws of a render pass.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpurenderpassencoder"/>
[IdlInterface("GPURenderPassEncoder", "https://gpuweb.github.io/gpuweb/#gpurenderpassencoder")]
public sealed class GpuRenderPassEncoder : GpuRenderCommandsMixin
{
    private readonly GpuCommandEncoder _encoder;
    private readonly GpuRenderPassDescriptor _descriptor;
    private readonly HashSet<uint> _usedOcclusionQueries = [];
    private readonly HashSet<GpuRenderBundle> _executedBundles = [];
    private uint? _activeOcclusionQuery;
    private GpuColorAttachment?[] _colorAttachments = [];
    private GpuDepthStencilAttachment? _depthStencilAttachment;

    private GpuRenderPassEncoder(GpuCommandEncoder encoder, GpuRenderPassDescriptor descriptor, GpuRenderTargetsLayout layout, bool depthReadOnly, bool stencilReadOnly)
        : base(encoder.Device, descriptor.Label, layout, depthReadOnly, stencilReadOnly)
    {
        _encoder = encoder;
        _descriptor = descriptor;
    }

    internal uint Width { get; private set; }

    internal uint Height { get; private set; }

    // https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-beginrenderpass
    internal static GpuRenderPassEncoder Begin(GpuCommandEncoder encoder, GpuRenderPassDescriptor descriptor)
    {
        // The shapes of the clear values are checked on the content timeline
        var clearValues = descriptor.ColorAttachments.Select(static attachment => attachment is null ? null : GpuConversions.ToColor(attachment.ClearValue)).ToArray();
        var colorViews = descriptor.ColorAttachments.Select(static attachment => attachment is null ? null : GpuConversions.ToView(attachment.View)).ToArray();
        var depthStencil = descriptor.DepthStencilAttachment;
        var depthStencilView = depthStencil is null ? null : GpuConversions.ToView(depthStencil.View);
        var layout = new GpuRenderTargetsLayout(
            [.. colorViews.Select(static view => view?.Format)],
            depthStencilView?.Format,
            colorViews.FirstOrDefault(static view => view is not null)?.Texture.SampleCount ?? depthStencilView?.Texture.SampleCount ?? 1);
        var depthReadOnly = depthStencil?.DepthReadOnly == true || (depthStencilView is not null && !depthStencilView.FormatInfo.HasDepth);
        var stencilReadOnly = depthStencil?.StencilReadOnly == true || (depthStencilView is not null && !depthStencilView.FormatInfo.HasStencil);
        var pass = new GpuRenderPassEncoder(encoder, descriptor, layout, depthReadOnly, stencilReadOnly);
        if (!encoder.ValidateState())
        {
            pass.Invalidate();
            pass.State = GpuEncoderState.Ended;
            return pass;
        }

        encoder.State = GpuEncoderState.Locked;
        pass.Check(pass.ValidateDescriptor(colorViews, clearValues, depthStencilView));
        return pass;
    }

    // https://gpuweb.github.io/gpuweb/#abstract-opdef-validating-gpurenderpassdescriptor
    private string? ValidateDescriptor(GpuTextureView?[] colorViews, double[]?[] clearValues, GpuTextureView? depthStencilView)
    {
        var device = Device;
        var features = device.EnabledFeatures;
        var descriptor = _descriptor;
        if ((ulong)descriptor.ColorAttachments.Count > device.Limit(GpuLimit.MaxColorAttachments))
            return $"The number of color attachments ({descriptor.ColorAttachments.Count}) exceeds the maxColorAttachments limit.";

        if (colorViews.All(static view => view is null) && depthStencilView is null)
            return "A render pass must have at least one attachment.";

        uint? width = null;
        uint? height = null;
        uint? sampleCount = null;
        var colorAttachments = new GpuColorAttachment?[colorViews.Length];
        var renderedSubresources = new HashSet<(GpuTexture, uint, uint, uint)>();
        for (var i = 0; i < colorViews.Length; i++)
        {
            if (colorViews[i] is not { } view)
                continue;

            var attachment = descriptor.ColorAttachments[i]!;
            if (!view.IsValidToUseWith(device))
                return $"{view.Describe()} is invalid.";

            var info = view.FormatInfo;
            if (!info.IsColor || !info.IsRenderable(features))
                return $"The format '{view.Format.ToIdlString()}' of the color attachment {i} is not a renderable color format.";

            if (ValidateAttachmentView(view, i.ToString(System.Globalization.CultureInfo.InvariantCulture)) is { } viewError)
                return viewError;

            var depthSlice = 0u;
            if (view.Dimension == GpuTextureViewDimension.ThreeD)
            {
                if (attachment.DepthSlice is not { } slice)
                    return $"The depthSlice of the color attachment {i} of a 3D view must be specified.";

                if (slice >= view.Texture.GetLogicalSize(view.BaseMipLevel).DepthOrArrayLayers)
                    return $"The depthSlice of the color attachment {i} is out of the range of the texture.";

                depthSlice = slice;
            }
            else if (attachment.DepthSlice is not null)
            {
                return $"The depthSlice of the color attachment {i} can only be specified for a 3D view.";
            }

            if (!renderedSubresources.Add((view.Texture, view.BaseMipLevel, view.BaseArrayLayer, depthSlice)))
                return $"The color attachment {i} renders to the same subresource as another color attachment.";

            if (CheckSize(view, ref width, ref height, ref sampleCount) is { } sizeError)
                return sizeError;

            GpuTextureView? resolveTarget = null;
            if (attachment.ResolveTarget is { } resolve)
            {
                resolveTarget = GpuConversions.ToView(resolve);
                if (!resolveTarget.IsValidToUseWith(device))
                    return $"{resolveTarget.Describe()} is invalid.";

                if (view.Texture.SampleCount == 1)
                    return $"The color attachment {i} has a resolveTarget but is not multisampled.";

                if (resolveTarget.Texture.SampleCount != 1)
                    return $"The resolveTarget of the color attachment {i} is multisampled.";

                if (resolveTarget.Format != view.Format)
                    return $"The format of the resolveTarget of the color attachment {i} does not match the attachment.";

                if (!info.IsResolvable(features))
                    return $"The format '{view.Format.ToIdlString()}' cannot be resolved.";

                if (ValidateAttachmentView(resolveTarget, $"resolveTarget {i}") is { } resolveError)
                    return resolveError;

                if (resolveTarget.Dimension is not (GpuTextureViewDimension.TwoD or GpuTextureViewDimension.TwoDArray))
                    return $"The resolveTarget of the color attachment {i} must be a 2D view.";

                if (IsTransient(resolveTarget))
                    return $"The resolveTarget of the color attachment {i} cannot be a transient attachment.";

                var resolveSize = resolveTarget.GetBaseSize();
                var attachmentSize = view.GetBaseSize();
                if (resolveSize.Width != attachmentSize.Width || resolveSize.Height != attachmentSize.Height)
                    return $"The size of the resolveTarget of the color attachment {i} does not match the attachment.";

                if (!renderedSubresources.Add((resolveTarget.Texture, resolveTarget.BaseMipLevel, resolveTarget.BaseArrayLayer, 0)))
                    return $"The resolveTarget of the color attachment {i} is the same subresource as another resolveTarget.";
            }

            // The content of a transient attachment is never loaded nor stored
            if (IsTransient(view) && (attachment.LoadOp != GpuLoadOp.Clear || attachment.StoreOp != GpuStoreOp.Discard))
                return $"The color attachment {i} is a transient attachment: its loadOp must be 'clear' and its storeOp 'discard'.";

            colorAttachments[i] = new GpuColorAttachment(view, depthSlice, resolveTarget, clearValues[i]!, attachment.LoadOp, attachment.StoreOp);
            UsageScope.Add(view, GpuInternalUsage.Attachment);
            Resources.Add(view.Texture);
            if (resolveTarget is not null)
            {
                UsageScope.Add(resolveTarget, GpuInternalUsage.Attachment);
                Resources.Add(resolveTarget.Texture);
            }
        }

        if (TargetsLayout.ValidateBytesPerSample(device) is { } bytesError)
            return bytesError;

        if (descriptor.DepthStencilAttachment is { } depthStencil)
        {
            var view = depthStencilView!;
            if (!view.IsValidToUseWith(device))
                return $"{view.Describe()} is invalid.";

            var info = view.FormatInfo;
            if (!info.IsDepthOrStencil)
                return $"The format '{view.Format.ToIdlString()}' of the depth-stencil attachment is not a depth-stencil format.";

            if (view.Aspect != GpuTextureAspect.All && view.Format != view.Texture.Format)
                return "The view of the depth-stencil attachment must select all the aspects of its texture.";

            if (ValidateAttachmentView(view, "depth-stencil") is { } viewError)
                return viewError;

            if (CheckSize(view, ref width, ref height, ref sampleCount) is { } sizeError)
                return sizeError;

            if (ValidateAspectOps(info.HasDepth, depthStencil.DepthReadOnly, depthStencil.DepthLoadOp, depthStencil.DepthStoreOp, "depth") is { } depthError)
                return depthError;

            if (ValidateAspectOps(info.HasStencil, depthStencil.StencilReadOnly, depthStencil.StencilLoadOp, depthStencil.StencilStoreOp, "stencil") is { } stencilError)
                return stencilError;

            if (IsTransient(view)
                && ((info.HasDepth && (depthStencil.DepthLoadOp != GpuLoadOp.Clear || depthStencil.DepthStoreOp != GpuStoreOp.Discard))
                    || (info.HasStencil && (depthStencil.StencilLoadOp != GpuLoadOp.Clear || depthStencil.StencilStoreOp != GpuStoreOp.Discard))))
            {
                return "The depth-stencil attachment is a transient attachment: the load operations of its aspects must be 'clear' and their store operations 'discard'.";
            }

            float depthClearValue = 0;
            if (info.HasDepth && depthStencil.DepthLoadOp == GpuLoadOp.Clear)
            {
                if (depthStencil.DepthClearValue is not { } clearValue)
                    return "The depthClearValue must be specified when the depth is cleared.";

                if (clearValue is < 0 or > 1 || float.IsNaN(clearValue))
                    return "The depthClearValue must be between 0 and 1.";

                depthClearValue = clearValue;
            }

            _depthStencilAttachment = new GpuDepthStencilAttachment(view, depthClearValue, depthStencil.DepthLoadOp, depthStencil.DepthStoreOp, depthStencil.DepthReadOnly, depthStencil.StencilClearValue, depthStencil.StencilLoadOp, depthStencil.StencilStoreOp, depthStencil.StencilReadOnly);
            if (view.Texture.FormatInfo.Kind == GpuFormatKind.DepthStencil)
            {
                UsageScope.Add(view, GpuTextureAspect.DepthOnly, DepthReadOnly ? GpuInternalUsage.AttachmentRead : GpuInternalUsage.Attachment);
                UsageScope.Add(view, GpuTextureAspect.StencilOnly, StencilReadOnly ? GpuInternalUsage.AttachmentRead : GpuInternalUsage.Attachment);
            }
            else
            {
                var readOnly = view.Texture.FormatInfo.HasDepth ? DepthReadOnly : StencilReadOnly;
                UsageScope.Add(view, readOnly ? GpuInternalUsage.AttachmentRead : GpuInternalUsage.Attachment);
            }

            Resources.Add(view.Texture);
        }

        if (descriptor.OcclusionQuerySet is { } occlusionQuerySet)
        {
            if (!occlusionQuerySet.IsValidToUseWith(device))
                return $"{occlusionQuerySet.Describe()} is invalid.";

            if (occlusionQuerySet.Type != GpuQueryType.Occlusion)
                return "The occlusionQuerySet must be an occlusion query set.";

            Resources.Add(occlusionQuerySet);
        }

        if (descriptor.TimestampWrites is { } timestampWrites)
        {
            if (ValidateTimestampWrites(device, timestampWrites.QuerySet, timestampWrites.BeginningOfPassWriteIndex, timestampWrites.EndOfPassWriteIndex) is { } timestampError)
                return timestampError;

            Resources.Add(timestampWrites.QuerySet);
        }

        _colorAttachments = colorAttachments;
        Width = width ?? 0;
        Height = height ?? 0;
        return null;
    }

    private static string? CheckSize(GpuTextureView view, ref uint? width, ref uint? height, ref uint? sampleCount)
    {
        var size = view.GetBaseSize();
        if ((width is not null && width != size.Width) || (height is not null && height != size.Height))
            return "The attachments of a render pass must have the same size.";

        if (sampleCount is not null && sampleCount != view.Texture.SampleCount)
            return "The attachments of a render pass must have the same sample count.";

        width = size.Width;
        height = size.Height;
        sampleCount = view.Texture.SampleCount;
        return null;
    }

    private static string? ValidateAttachmentView(GpuTextureView view, string name)
    {
        if ((view.Usage & GpuTextureUsage.RenderAttachment) == 0)
            return $"The view of the {name} attachment does not have the RENDER_ATTACHMENT usage.";

        if (view.Swizzle != "rgba")
            return $"The view of the {name} attachment cannot have a swizzle.";

        if (view.MipLevelCount != 1)
            return $"The view of the {name} attachment must have one mip level.";

        if (view.ArrayLayerCount != 1)
            return $"The view of the {name} attachment must have one array layer.";

        if (view.Dimension is not (GpuTextureViewDimension.TwoD or GpuTextureViewDimension.TwoDArray or GpuTextureViewDimension.ThreeD))
            return $"The view of the {name} attachment must be a 2D or 3D view.";

        return null;
    }

    private static bool IsTransient(GpuTextureView view) => (view.Texture.Usage & GpuTextureUsage.TransientAttachment) != 0;

    private static string? ValidateAspectOps(bool hasAspect, bool readOnly, GpuLoadOp? loadOp, GpuStoreOp? storeOp, string aspect)
    {
        if (hasAspect && !readOnly)
        {
            if (loadOp is null || storeOp is null)
                return $"The {aspect}LoadOp and the {aspect}StoreOp of the depth-stencil attachment must be specified.";
        }
        else if (loadOp is not null || storeOp is not null)
        {
            return $"The {aspect}LoadOp and the {aspect}StoreOp of a read-only or missing {aspect} aspect must not be specified.";
        }

        return null;
    }

    internal static string? ValidateTimestampWrites(GpuDevice device, GpuQuerySet querySet, uint? beginning, uint? end)
    {
        if (!querySet.IsValidToUseWith(device))
            return $"{querySet.Describe()} is invalid.";

        if (querySet.Type != GpuQueryType.Timestamp)
            return "The query set of the timestampWrites must be a timestamp query set.";

        if (beginning is null && end is null)
            return "The timestampWrites must have at least one write index.";

        if (beginning == end)
            return "The write indices of the timestampWrites must be different.";

        if (beginning >= querySet.Count || end >= querySet.Count)
            return "The write indices of the timestampWrites are out of the range of the query set.";

        return null;
    }

    /// <summary>Sets the viewport.</summary>
    /// <param name="x">The minimum X of the viewport.</param>
    /// <param name="y">The minimum Y of the viewport.</param>
    /// <param name="width">The width of the viewport.</param>
    /// <param name="height">The height of the viewport.</param>
    /// <param name="minDepth">The minimum depth of the viewport.</param>
    /// <param name="maxDepth">The maximum depth of the viewport.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassencoder-setviewport"/>
    [IdlMember("setViewport", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassencoder-setviewport")]
    public void SetViewport(float x, float y, float width, float height, float minDepth, float maxDepth)
    {
        if (!ValidateState())
            return;

        var maxSize = (double)Device.Limit(GpuLimit.MaxTextureDimension2D);
        var maxViewport = 2.0 * maxSize;
        string? error = null;
        if (width < 0 || height < 0)
        {
            error = "The size of the viewport must not be negative.";
        }
        else if (width > maxSize || height > maxSize)
        {
            error = "The size of the viewport exceeds the maxTextureDimension2D limit.";
        }
        else if (x < -maxViewport || y < -maxViewport || x + (double)width > maxViewport - 1 || y + (double)height > maxViewport - 1)
        {
            error = "The viewport is out of the allowed range.";
        }
        else if (minDepth is < 0 or > 1 || maxDepth is < 0 or > 1 || minDepth > maxDepth)
        {
            error = "The depth range of the viewport must be within [0, 1] with minDepth <= maxDepth.";
        }

        if (Check(error))
        {
            RenderCommands.Add(new GpuSetViewportCommand(x, y, width, height, minDepth, maxDepth));
        }
    }

    /// <summary>Sets the scissor rectangle.</summary>
    /// <param name="x">The minimum X of the rectangle.</param>
    /// <param name="y">The minimum Y of the rectangle.</param>
    /// <param name="width">The width of the rectangle.</param>
    /// <param name="height">The height of the rectangle.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassencoder-setscissorrect"/>
    [IdlMember("setScissorRect", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassencoder-setscissorrect")]
    public void SetScissorRect(uint x, uint y, uint width, uint height)
    {
        if (!ValidateState())
            return;

        if (Check((ulong)x + width > Width || (ulong)y + height > Height ? "The scissor rectangle is out of the bounds of the attachments." : null))
        {
            RenderCommands.Add(new GpuSetScissorRectCommand(x, y, width, height));
        }
    }

    /// <summary>Sets the constant of the blend factors <c>constant</c> and <c>one-minus-constant</c>.</summary>
    /// <param name="color">The constant color.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassencoder-setblendconstant"/>
    [IdlMember("setBlendConstant", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassencoder-setblendconstant")]
    public void SetBlendConstant(GpuColor color)
    {
        var value = GpuConversions.ToColor(color);
        if (ValidateState())
        {
            RenderCommands.Add(new GpuSetBlendConstantCommand(value[0], value[1], value[2], value[3]));
        }
    }

    /// <summary>Sets the stencil reference value.</summary>
    /// <param name="reference">The reference value.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassencoder-setstencilreference"/>
    [IdlMember("setStencilReference", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassencoder-setstencilreference")]
    public void SetStencilReference(uint reference)
    {
        if (ValidateState())
        {
            RenderCommands.Add(new GpuSetStencilReferenceCommand(reference));
        }
    }

    /// <summary>Begins an occlusion query: counts the samples that pass the tests of the next draws.</summary>
    /// <param name="queryIndex">The index of the query in the occlusion query set of the pass.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassencoder-beginocclusionquery"/>
    [IdlMember("beginOcclusionQuery", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassencoder-beginocclusionquery")]
    public void BeginOcclusionQuery(uint queryIndex)
    {
        if (!ValidateState())
            return;

        string? error = null;
        if (_descriptor.OcclusionQuerySet is not { } querySet)
        {
            error = "The render pass has no occlusionQuerySet.";
        }
        else if (queryIndex >= querySet.Count)
        {
            error = "The query index is out of the range of the occlusion query set.";
        }
        else if (_activeOcclusionQuery is not null)
        {
            error = "An occlusion query is already active.";
        }
        else if (!_usedOcclusionQueries.Add(queryIndex))
        {
            error = $"The occlusion query {queryIndex} was already used in this pass.";
        }

        if (Check(error))
        {
            _activeOcclusionQuery = queryIndex;
            RenderCommands.Add(new GpuBeginOcclusionQueryCommand(queryIndex));
        }
    }

    /// <summary>Ends the active occlusion query.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassencoder-endocclusionquery"/>
    [IdlMember("endOcclusionQuery", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassencoder-endocclusionquery")]
    public void EndOcclusionQuery()
    {
        if (!ValidateState())
            return;

        if (Check(_activeOcclusionQuery is null ? "No occlusion query is active." : null))
        {
            _activeOcclusionQuery = null;
            RenderCommands.Add(new GpuEndOcclusionQueryCommand());
        }
    }

    /// <summary>Executes the draws of render bundles. The state of the pass is reset afterwards.</summary>
    /// <param name="bundles">The render bundles.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassencoder-executebundles"/>
    [IdlMember("executeBundles", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassencoder-executebundles")]
    public void ExecuteBundles(IReadOnlyList<GpuRenderBundle> bundles)
    {
        ArgumentNullException.ThrowIfNull(bundles);
        if (!ValidateState())
            return;

        foreach (var bundle in bundles)
        {
            string? error = null;
            if (!bundle.IsValidToUseWith(Device))
            {
                error = $"{bundle.Describe()} is invalid.";
            }
            else if (!TargetsLayout.IsCompatibleWith(bundle.TargetsLayout))
            {
                error = $"The attachments of {bundle.Describe()} do not match the attachments of the pass.";
            }
            else if (WritesReadOnlyAspect(bundle))
            {
                error = $"{bundle.Describe()} may write a read-only aspect of the depth-stencil attachment.";
            }

            if (!Check(error))
                return;
        }

        foreach (var bundle in bundles)
        {
            RenderCommands.Add(new GpuExecuteBundleCommand(bundle));
            if (_executedBundles.Add(bundle))
            {
                UsageScope.Merge(bundle.UsageScope);
                Resources.Merge(bundle.Resources);
            }

            AddDrawCount(bundle.DrawCount);
        }

        ResetState();
    }

    private void ResetState()
    {
        Array.Clear(BindGroups);
        Array.Clear(VertexBuffers);
        ResetImmediates();
        ClearPipelineState();
    }

    private protected override void OnDraw()
    {
        if (DrawCount > _descriptor.MaxDrawCount)
        {
            InvalidateWith("The number of draws exceeds the maxDrawCount of the render pass.");
        }
    }

    // The read-only flags of the descriptor are compared, even for an aspect that the format does not have
    // (https://gpuweb.github.io/gpuweb/#dom-gpurenderpassencoder-executebundles)
    private bool WritesReadOnlyAspect(GpuRenderBundle bundle)
    {
        var attachment = _descriptor.DepthStencilAttachment;
        return (attachment?.DepthReadOnly == true && !bundle.DepthReadOnly) || (attachment?.StencilReadOnly == true && !bundle.StencilReadOnly);
    }

    /// <summary>Ends the pass: its commands are added to the command encoder.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpassencoder-end"/>
    [IdlMember("end", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpassencoder-end")]
    public void End()
    {
        if (State == GpuEncoderState.Ended)
        {
            Device.ValidationError($"{Describe()} is already ended.");
            return;
        }

        State = GpuEncoderState.Ended;
        if (_encoder.State != GpuEncoderState.Locked)
            return;

        if (HasOpenDebugGroups)
        {
            InvalidateWith("The debug groups of the pass are not all popped.");
        }

        if (_activeOcclusionQuery is not null)
        {
            InvalidateWith("An occlusion query is still active.");
        }

        if (UsageScope.Validate() is { } usageError)
        {
            InvalidateWith(usageError);
        }

        var timestampWrites = _descriptor.TimestampWrites;
        var command = new GpuRenderPassCommand(_colorAttachments, _depthStencilAttachment, _descriptor.OcclusionQuerySet, timestampWrites?.QuerySet, timestampWrites?.BeginningOfPassWriteIndex, timestampWrites?.EndOfPassWriteIndex, Width, Height, TargetsLayout.SampleCount, RenderCommands);
        _encoder.OnPassEnded(command, Resources);
        if (!IsValid)
        {
            _encoder.InvalidateWith(FirstError ?? $"{Describe()} is invalid.");
        }
    }
}

/// <summary>A render bundle encoder: records draws executed by render passes.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpurenderbundleencoder"/>
[IdlInterface("GPURenderBundleEncoder", "https://gpuweb.github.io/gpuweb/#gpurenderbundleencoder")]
public sealed class GpuRenderBundleEncoder : GpuRenderCommandsMixin
{
    private GpuRenderBundleEncoder(GpuDevice device, GpuRenderBundleEncoderDescriptor descriptor, GpuRenderTargetsLayout layout)
        : base(device, descriptor.Label, layout, descriptor.DepthReadOnly, descriptor.StencilReadOnly)
    {
    }

    // https://gpuweb.github.io/gpuweb/#dom-gpudevice-createrenderbundleencoder
    internal static GpuRenderBundleEncoder Create(GpuDevice device, GpuRenderBundleEncoderDescriptor descriptor)
    {
        foreach (var format in descriptor.ColorFormats)
        {
            if (format is { } colorFormat)
            {
                GpuTexture.RequireFormatFeature(device, colorFormat);
            }
        }

        if (descriptor.DepthStencilFormat is { } depthStencilFormat)
        {
            GpuTexture.RequireFormatFeature(device, depthStencilFormat);
        }

        var layout = new GpuRenderTargetsLayout([.. descriptor.ColorFormats], descriptor.DepthStencilFormat, descriptor.SampleCount);
        var encoder = new GpuRenderBundleEncoder(device, descriptor, layout);
        var error = Validate(device, descriptor, layout);
        if (error is not null)
        {
            device.ValidationError(error);
            encoder.Invalidate();
        }
        else if (device.IsLost)
        {
            encoder.Invalidate();
        }

        return encoder;
    }

    private static string? Validate(GpuDevice device, GpuRenderBundleEncoderDescriptor descriptor, GpuRenderTargetsLayout layout)
    {
        var features = device.EnabledFeatures;
        if ((ulong)descriptor.ColorFormats.Count > device.Limit(GpuLimit.MaxColorAttachments))
            return "The number of color formats exceeds the maxColorAttachments limit.";

        if (descriptor.ColorFormats.All(static format => format is null) && descriptor.DepthStencilFormat is null)
            return "A render bundle must have at least one attachment format.";

        foreach (var format in descriptor.ColorFormats)
        {
            if (format is { } colorFormat && (!GpuFormats.Get(colorFormat).IsColor || !GpuFormats.Get(colorFormat).IsRenderable(features)))
                return $"The format '{colorFormat.ToIdlString()}' is not a renderable color format.";
        }

        if (descriptor.DepthStencilFormat is { } depthStencilFormat && !GpuFormats.Get(depthStencilFormat).IsDepthOrStencil)
            return $"The format '{depthStencilFormat.ToIdlString()}' is not a depth-stencil format.";

        if (descriptor.SampleCount is not (1 or 4))
            return "The sample count of a render bundle must be 1 or 4.";

        return layout.ValidateBytesPerSample(device);
    }

    /// <summary>Ends the encoding: returns the render bundle.</summary>
    /// <param name="descriptor">The label of the bundle.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderbundleencoder-finish"/>
    [IdlMember("finish", "https://gpuweb.github.io/gpuweb/#dom-gpurenderbundleencoder-finish")]
    public GpuRenderBundle Finish(GpuRenderBundleDescriptor? descriptor = null)
    {
        var bundle = new GpuRenderBundle(Device, descriptor?.Label, TargetsLayout, DepthReadOnly, StencilReadOnly, RenderCommands, DrawCount, UsageScope, Resources);
        string? error = null;
        if (State == GpuEncoderState.Ended)
        {
            error = $"{Describe()} is already finished.";
        }
        else if (!IsValid)
        {
            error = FirstError ?? $"{Describe()} is invalid.";
        }
        else if (HasOpenDebugGroups)
        {
            error = "The debug groups of the bundle are not all popped.";
        }
        else if (UsageScope.Validate() is { } usageError)
        {
            error = usageError;
        }

        State = GpuEncoderState.Ended;
        if (error is not null)
        {
            Device.ValidationError(error);
            bundle.Invalidate();
        }
        else if (Device.IsLost)
        {
            bundle.Invalidate();
        }

        return bundle;
    }
}

/// <summary>A render bundle: recorded draws, executed by render passes.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpurenderbundle"/>
[IdlInterface("GPURenderBundle", "https://gpuweb.github.io/gpuweb/#gpurenderbundle")]
public sealed class GpuRenderBundle : GpuObjectBase
{
    internal GpuRenderBundle(GpuDevice device, string? label, GpuRenderTargetsLayout layout, bool depthReadOnly, bool stencilReadOnly, IReadOnlyList<GpuRenderCommand> commands, ulong drawCount, GpuUsageScope usageScope, GpuResourceSet resources)
        : base(device, label)
    {
        TargetsLayout = layout;
        DepthReadOnly = depthReadOnly;
        StencilReadOnly = stencilReadOnly;
        Commands = commands;
        DrawCount = drawCount;
        UsageScope = usageScope;
        Resources = resources;
    }

    internal GpuRenderTargetsLayout TargetsLayout { get; }

    internal bool DepthReadOnly { get; }

    internal bool StencilReadOnly { get; }

    internal IReadOnlyList<GpuRenderCommand> Commands { get; }

    /// <summary>The number of draws of <see cref="Commands"/>.</summary>
    internal ulong DrawCount { get; }

    internal GpuUsageScope UsageScope { get; }

    internal GpuResourceSet Resources { get; }
}
