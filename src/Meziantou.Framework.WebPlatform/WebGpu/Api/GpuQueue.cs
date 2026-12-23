using System.ComponentModel;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Rendering;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>The queue of a device: it runs the command buffers and the writes.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpuqueue"/>
[IdlInterface("GPUQueue", "https://gpuweb.github.io/gpuweb/#gpuqueue")]
public sealed class GpuQueue : GpuObjectBase
{
    internal GpuQueue(GpuDevice device, string? label)
        : base(device, label)
    {
    }

    /// <summary>Runs command buffers. A command buffer can be submitted once.</summary>
    /// <param name="commandBuffers">The command buffers.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuqueue-submit"/>
    [IdlMember("submit", "https://gpuweb.github.io/gpuweb/#dom-gpuqueue-submit")]
    public void Submit(IReadOnlyList<GpuCommandBuffer> commandBuffers)
    {
        ArgumentNullException.ThrowIfNull(commandBuffers);
        var device = Device;
        if (device.IsLost)
            return;

        var error = ValidateSubmit(device, commandBuffers);
        foreach (var commandBuffer in commandBuffers)
        {
            commandBuffer.IsSubmitted = true;
            commandBuffer.Invalidate();
        }

        if (error is not null)
        {
            device.ValidationError(error);
            return;
        }

        // The commands run as long as the script that submits them may run, and until the event loop is stopped
        Exception? scriptInterruption = null;
        var checkScriptInterrupt = RunningScript.InterruptCheck;
        var eventLoop = device.Global.EventLoop;
        void CheckInterrupt()
        {
            try
            {
                checkScriptInterrupt?.Invoke();
            }
            catch (Exception ex)
            {
                scriptInterruption = ex;
                throw;
            }

            if (eventLoop.IsStopping)
                throw new GpuBackendDeviceLostException("The event loop stopped while the commands were running.");
        }

        foreach (var commandBuffer in commandBuffers)
        {
            try
            {
                device.Backend.Execute(commandBuffer.Commands, CheckInterrupt);
            }
            catch (Exception ex) when (ReferenceEquals(ex, scriptInterruption))
            {
                // The script is terminated: the commands are partly executed
                device.Lose(GpuDeviceLostReason.Unknown, "The script was terminated while the commands were running.");
                throw;
            }
            catch (GpuBackendDeviceLostException ex)
            {
                device.Lose(GpuDeviceLostReason.Unknown, ex.Message);
                return;
            }
            catch (InsufficientExecutionStackException)
            {
                // A browser application cannot continue a deep recursion on another stack, and the commands are partly executed
                device.Lose(GpuDeviceLostReason.Unknown, "The shaders are too complex for the remaining stack.");
                return;
            }
#pragma warning disable CA1031 // The commands are partly executed: a failure of the backend is a loss of the device, as a crash of the GPU process
            catch (Exception ex)
#pragma warning restore CA1031
            {
                device.Lose(GpuDeviceLostReason.Unknown, $"The backend failed to run the commands ({ex.GetType().Name}: {ex.Message}).");
                return;
            }

            foreach (var texture in commandBuffer.Resources.Textures)
            {
                texture.CanvasContext?.OnTextureChanged();
            }
        }
    }

    private static string? ValidateSubmit(GpuDevice device, IReadOnlyList<GpuCommandBuffer> commandBuffers)
    {
        var seen = new HashSet<GpuCommandBuffer>();
        foreach (var commandBuffer in commandBuffers)
        {
            if (commandBuffer.IsSubmitted)
                return $"{commandBuffer.Describe()} was already submitted.";

            if (!commandBuffer.IsValidToUseWith(device))
                return $"{commandBuffer.Describe()} is invalid.";

            if (!seen.Add(commandBuffer))
                return $"{commandBuffer.Describe()} is submitted twice.";

            if (commandBuffer.Resources.ValidateForSubmit() is { } error)
                return error;
        }

        return null;
    }

    /// <summary>Returns a promise resolved when the work submitted so far is done.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuqueue-onsubmittedworkdone"/>
    [IdlMember("onSubmittedWorkDone", "https://gpuweb.github.io/gpuweb/#dom-gpuqueue-onsubmittedworkdone")]
    public Task OnSubmittedWorkDone()
    {
        // The software backends run the work when it is submitted: the promise is resolved by the next task
        var result = new TaskCompletionSource();
        Device.Global.QueueGlobalTask(() => result.TrySetResult());
        return result.Task;
    }

    /// <summary>Writes data in a buffer.</summary>
    /// <param name="buffer">The buffer.</param>
    /// <param name="bufferOffset">The offset in the buffer, in bytes.</param>
    /// <param name="data">The data: an <c>ArrayBuffer</c>, a typed array or a <c>DataView</c> from a script, or a <see cref="byte"/> array.</param>
    /// <param name="dataOffset">The offset in the data, in elements of the typed array (else in bytes).</param>
    /// <param name="size">The size of the data, in elements of the typed array (else in bytes), or null for the rest of the data.</param>
    /// <exception cref="DomException">An <c>OperationError</c> when the range is out of the bounds of the data or is not a multiple of 4 bytes.</exception>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuqueue-writebuffer"/>
    [IdlMember("writeBuffer", "https://gpuweb.github.io/gpuweb/#dom-gpuqueue-writebuffer")]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteBuffer(GpuBuffer buffer, ulong bufferOffset, object data, ulong dataOffset = 0, ulong? size = null)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(data);
        WriteBufferCore(buffer, bufferOffset, GpuBufferSources.GetRange(data, dataOffset, size).Span);
    }

    /// <summary>Writes data in a buffer.</summary>
    /// <param name="buffer">The buffer.</param>
    /// <param name="bufferOffset">The offset in the buffer, in bytes.</param>
    /// <param name="data">The data. Its size must be a multiple of 4.</param>
    /// <exception cref="DomException">An <c>OperationError</c> when the size is not a multiple of 4 bytes.</exception>
    [NotInIdl("A .NET overload of writeBuffer()")]
    public void WriteBuffer(GpuBuffer buffer, ulong bufferOffset, ReadOnlySpan<byte> data)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        WriteBufferCore(buffer, bufferOffset, data);
    }

    private void WriteBufferCore(GpuBuffer buffer, ulong bufferOffset, ReadOnlySpan<byte> data)
    {
        if (data.Length % 4 != 0)
            throw new DomException("The size of the data must be a multiple of 4 bytes.", "OperationError");

        var device = Device;
        if (device.IsLost)
            return;

        string? error = null;
        if (!buffer.IsValidToUseWith(device))
        {
            error = $"{buffer.Describe()} is invalid.";
        }
        else if (buffer.IsDestroyed)
        {
            error = $"{buffer.Describe()} is destroyed.";
        }
        else if (buffer.IsMappedOrPending)
        {
            error = $"{buffer.Describe()} is mapped.";
        }
        else if ((buffer.Usage & GpuBufferUsage.CopyDst) == 0)
        {
            error = $"{buffer.Describe()} does not have the COPY_DST usage.";
        }
        else if (bufferOffset % 4 != 0)
        {
            error = "The buffer offset must be a multiple of 4.";
        }
        else if (bufferOffset > buffer.Size || (ulong)data.Length > buffer.Size - bufferOffset)
        {
            error = $"The write is out of the bounds of {buffer.Describe()}.";
        }

        if (error is not null)
        {
            device.ValidationError(error);
            return;
        }

        buffer.Storage?.Write(bufferOffset, data);
    }

    /// <summary>Writes data in a texture.</summary>
    /// <param name="destination">The texture and the subresource.</param>
    /// <param name="data">The data: an <c>ArrayBuffer</c>, a typed array or a <c>DataView</c> from a script, or a <see cref="byte"/> array.</param>
    /// <param name="dataLayout">The layout of the texels in the data.</param>
    /// <param name="size">The size of the region.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuqueue-writetexture"/>
    [IdlMember("writeTexture", "https://gpuweb.github.io/gpuweb/#dom-gpuqueue-writetexture")]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteTexture(GpuTexelCopyTextureInfo destination, object data, GpuTexelCopyBufferLayout dataLayout, GpuExtent3D size)
    {
        ArgumentNullException.ThrowIfNull(data);
        WriteTexture(destination, GpuBufferSources.GetRange(data, 0, null).Span, dataLayout, size);
    }

    /// <summary>Writes data in a texture.</summary>
    /// <param name="destination">The texture and the subresource.</param>
    /// <param name="data">The data.</param>
    /// <param name="dataLayout">The layout of the texels in the data.</param>
    /// <param name="size">The size of the region.</param>
    [NotInIdl("A .NET overload of writeTexture()")]
    public void WriteTexture(GpuTexelCopyTextureInfo destination, ReadOnlySpan<byte> data, GpuTexelCopyBufferLayout dataLayout, GpuExtent3D size)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(dataLayout);
        var region = GpuCopyValidation.Resolve(destination);
        var extent = GpuConversions.ToExtent(size);
        var device = Device;
        if (device.IsLost)
            return;

        var (layout, error) = ValidateWriteTexture(device, region, data.Length, dataLayout, extent);
        if (error is not null)
        {
            device.ValidationError(error);
            return;
        }

        device.Backend.WriteTexture(region, data, layout, extent);
        region.Texture.CanvasContext?.OnTextureChanged();
    }

    private static (GpuTexelLayout Layout, string? Error) ValidateWriteTexture(GpuDevice device, GpuTextureCopyRegion region, int dataLength, GpuTexelCopyBufferLayout dataLayout, GpuExtent size)
    {
        if (GpuCopyValidation.ValidateTextureCopy(device, region, size) is { } error)
            return (default, error);

        var texture = region.Texture;
        if (texture.IsDestroyed)
            return (default, $"{texture.Describe()} is destroyed.");

        if ((texture.Usage & GpuTextureUsage.CopyDst) == 0)
            return (default, $"{texture.Describe()} does not have the COPY_DST usage.");

        if (texture.SampleCount != 1)
            return (default, "A multisampled texture cannot be written.");

        var info = texture.FormatInfo;
        var blockBytes = GpuFormats.GetCopyBlockBytes(info, region.Aspect, destination: true);
        if (blockBytes == 0 || (info.Kind == GpuFormatKind.DepthStencil && region.Aspect == GpuTextureAspect.All))
            return (default, $"The aspect '{region.Aspect.ToIdlString()}' of the format '{texture.Format.ToIdlString()}' cannot be written.");

        return GpuCopyValidation.ValidateLinearData(dataLayout, (ulong)dataLength, info, blockBytes, size);
    }

    /// <summary>Copies the pixels of an image, a canvas, a video or a frame to a texture.</summary>
    /// <param name="source">The image and the origin of the region.</param>
    /// <param name="destination">The texture, the subresource, and how the pixels are converted.</param>
    /// <param name="copySize">The size of the region.</param>
    /// <exception cref="DomException">
    /// A <c>SecurityError</c> when the source is not origin-clean, an <c>OperationError</c> when the region is out of the
    /// bounds of the source, an <c>InvalidStateError</c> when the source has no pixels.
    /// </exception>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuqueue-copyexternalimagetotexture"/>
    [IdlMember("copyExternalImageToTexture", "https://gpuweb.github.io/gpuweb/#dom-gpuqueue-copyexternalimagetotexture")]
    public void CopyExternalImageToTexture(GpuCopyExternalImageSourceInfo source, GpuCopyExternalImageDestInfo destination, GpuExtent3D copySize)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        var extent = GpuConversions.ToExtent(copySize);
        var origin = GpuConversions.ToOrigin(source.Origin);
        var region = GpuCopyValidation.Resolve(destination);
        var device = Device;
        var pixels = ImageBitmapFactory.GetSourceBitmap(device.Global, source.Source.Value, new ImageBitmapOptions());
        if (!pixels.IsOriginClean)
            throw new DomException("The source is not origin-clean.", "SecurityError");

        if ((ulong)origin.X + extent.Width > (ulong)pixels.Width || (ulong)origin.Y + extent.Height > (ulong)pixels.Height || extent.DepthOrArrayLayers > 1)
            throw new DomException("The copy is out of the bounds of the source.", "OperationError");

        if (device.IsLost)
            return;

        if (ValidateExternalCopy(device, region, extent) is { } error)
        {
            device.ValidationError(error);
            return;
        }

        if (extent.Width == 0 || extent.Height == 0 || extent.DepthOrArrayLayers == 0)
            return;

        var texture = region.Texture;
        var blockBytes = texture.FormatInfo.BlockBytes;
        var bytesPerRow = (ulong)extent.Width * (ulong)blockBytes;
        var data = new byte[bytesPerRow * extent.Height];
        var rgba = pixels.Rgba;
        if (pixels.ColorSpace == RenderingColorSpace.DisplayP3 && destination.ColorSpace != PredefinedColorSpace.DisplayP3)
        {
            rgba = (byte[])rgba.Clone();
            CanvasRenderingContext2DBase.ConvertColorSpace(rgba, PredefinedColorSpace.DisplayP3, destination.ColorSpace);
        }
        else if (pixels.ColorSpace == RenderingColorSpace.Srgb && destination.ColorSpace != PredefinedColorSpace.Srgb)
        {
            rgba = (byte[])rgba.Clone();
            CanvasRenderingContext2DBase.ConvertColorSpace(rgba, PredefinedColorSpace.Srgb, destination.ColorSpace);
        }

        Span<double> value = stackalloc double[4];
        var isSrgbFormat = texture.FormatInfo.IsSrgb;
        for (var y = 0; y < extent.Height; y++)
        {
            var sourceY = source.FlipY ? origin.Y + extent.Height - 1 - (uint)y : origin.Y + (uint)y;
            for (var x = 0; x < extent.Width; x++)
            {
                var index = (((long)sourceY * pixels.Width) + origin.X + x) * 4;
                var alpha = rgba[index + 3] / 255.0;
                for (var c = 0; c < 3; c++)
                {
                    var component = rgba[index + c] / 255.0;
                    if (destination.PremultipliedAlpha)
                    {
                        component *= alpha;
                    }

                    // The sRGB formats store the encoded values: their texel value is the decoded one
                    value[c] = isSrgbFormat ? GpuTexelCodec.SrgbToLinear(component) : component;
                }

                value[3] = alpha;
                GpuTexelCodec.Encode(texture.Format, value, data.AsSpan((int)(((ulong)y * bytesPerRow) + ((ulong)x * (ulong)blockBytes)), blockBytes));
            }
        }

        device.Backend.WriteTexture(region, data, new GpuTexelLayout(0, bytesPerRow, extent.Height), extent);
        texture.CanvasContext?.OnTextureChanged();
    }

    private static string? ValidateExternalCopy(GpuDevice device, GpuTextureCopyRegion region, GpuExtent size)
    {
        if (GpuCopyValidation.ValidateTextureCopy(device, region, size) is { } error)
            return error;

        var texture = region.Texture;
        if (texture.IsDestroyed)
            return $"{texture.Describe()} is destroyed.";

        if (size.DepthOrArrayLayers > 1)
            return "The depthOrArrayLayers of the copy must be 1.";

        if (region.Aspect != GpuTextureAspect.All)
            return "The aspect of the destination must be 'all'.";

        if (texture.Dimension != GpuTextureDimension.TwoD)
            return "The destination must be a 2D texture.";

        if ((texture.Usage & (GpuTextureUsage.RenderAttachment | GpuTextureUsage.CopyDst)) != (GpuTextureUsage.RenderAttachment | GpuTextureUsage.CopyDst))
            return $"{texture.Describe()} does not have the RENDER_ATTACHMENT and COPY_DST usages.";

        if (texture.SampleCount != 1)
            return "The destination must not be multisampled.";

        // A renderable plain color format of unorm, unorm-srgb, float or ufloat components (not snorm, uint or sint)
        var info = texture.FormatInfo;
        if (info.Kind != GpuFormatKind.Color || !info.IsRenderable(device.EnabledFeatures) || info.SampleType is not (GpuFormatSampleType.Float or GpuFormatSampleType.UnfilterableFloat) || texture.Format.ToIdlString().Contains("snorm", StringComparison.Ordinal))
            return $"The format '{texture.Format.ToIdlString()}' cannot be the destination of an external image copy.";

        return null;
    }
}
