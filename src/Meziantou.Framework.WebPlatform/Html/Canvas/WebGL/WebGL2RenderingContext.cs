using System.Numerics;
using Meziantou.Framework.WebPlatform.Glsl;
using Meziantou.Framework.WebPlatform.Scripting;
using static Meziantou.Framework.WebPlatform.Dom.WebGLConstants;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The WebGL 2 rendering context of a canvas (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7): the OpenGL ES 3.0 API,
/// rendered by a software rasterizer.
/// </summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7"/>
[IdlInterface("WebGL2RenderingContext", WebGLSpecs.WebGL2 + "#3.7")]
public sealed partial class WebGL2RenderingContext : WebGLRenderingContextBase
{
    private WebGLTransformFeedback _defaultTransformFeedback;
    private readonly Dictionary<uint, WebGLQuery> _activeQueries = [];

    internal WebGL2RenderingContext(HtmlCanvasElement canvas, WebGLContextAttributes attributes)
        : base(canvas, attributes)
    {
        _defaultTransformFeedback = new WebGLTransformFeedback(this) { WasBound = true };
        TransformFeedback = _defaultTransformFeedback;
    }

    internal WebGL2RenderingContext(OffscreenCanvas canvas, WebGLContextAttributes attributes)
        : base(canvas, attributes)
    {
        _defaultTransformFeedback = new WebGLTransformFeedback(this) { WasBound = true };
        TransformFeedback = _defaultTransformFeedback;
    }

    internal override bool IsWebGL2 => true;

    private protected override void ResetState()
    {
        base.ResetState();
        _activeQueries.Clear();
        _defaultTransformFeedback = new WebGLTransformFeedback(this) { WasBound = true };
        TransformFeedback = _defaultTransformFeedback;
    }

    /// <summary>The bound transform feedback object.</summary>
    internal WebGLTransformFeedback TransformFeedback { get; private set; }

    // ---- Buffers

    /// <summary>Creates and initializes the data store of the bound buffer from a range of an <c>ArrayBufferView</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.3"/>
    [IdlMember("bufferData", WebGLSpecs.WebGL2 + "#3.7.3")]
    public void BufferData(uint target, object srcData, uint usage, ulong srcOffset, uint length = 0)
    {
        if (!Begin())
            return;

        if (GetViewRange(srcData, srcOffset, length) is { } bytes)
        {
            SetBufferData(target, bytes.Span, usage);
        }
    }

    /// <summary>Writes a range of an <c>ArrayBufferView</c> into the data store of the bound buffer (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.3"/>
    [IdlMember("bufferSubData", WebGLSpecs.WebGL2 + "#3.7.3")]
    public void BufferSubData(uint target, long dstByteOffset, object srcData, ulong srcOffset, uint length = 0)
    {
        if (!Begin())
            return;

        if (GetViewRange(srcData, srcOffset, length) is not { } bytes)
            return;

        WriteBufferSubData(target, dstByteOffset, bytes.Span);
    }

    /// <summary>Returns the bytes of the elements [srcOffset, srcOffset + length) of a view (length 0: to the end), or null with an <c>INVALID_VALUE</c>.</summary>
    private Memory<byte>? GetViewRange(object view, ulong srcOffset, uint length)
    {
        if (!WebGLData.TryGetBytes(view, out var bytes, out var kind))
            throw new TypeErrorException("The value is not an ArrayBufferView");

        var elementSize = view is JsBufferSource ? Math.Max(1, JsBufferSource.GetElementSize(kind)) : 1;
        var elements = (ulong)(bytes.Length / elementSize);
        if (srcOffset > elements || (length != 0 && srcOffset + length > elements))
        {
            SynthesizeError(INVALID_VALUE);
            return null;
        }

        var count = length == 0 ? elements - srcOffset : length;
        return bytes.Slice((int)srcOffset * elementSize, (int)count * elementSize);
    }

    /// <summary>Copies a range of the data of a buffer into another buffer (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.3"/>
    [IdlMember("copyBufferSubData", WebGLSpecs.WebGL2 + "#3.7.3")]
    public void CopyBufferSubData(uint readTarget, uint writeTarget, long readOffset, long writeOffset, long size)
    {
        if (!Begin())
            return;

        var read = GetBoundBuffer(readTarget, out var validRead);
        var write = GetBoundBuffer(writeTarget, out var validWrite);
        if (!validRead || !validWrite)
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (read is null || write is null)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        if (readOffset < 0 || writeOffset < 0 || size < 0 || readOffset + size > read.Data.Length || writeOffset + size > write.Data.Length)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (read == write && Math.Abs(readOffset - writeOffset) < size)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (!ValidateBufferTarget(write, writeTarget) || !ValidateBufferTarget(read, readTarget))
            return;

        read.Data.AsSpan((int)readOffset, (int)size).CopyTo(write.Data.AsSpan((int)writeOffset));
    }

    /// <summary>Reads a range of the data of the bound buffer into an <c>ArrayBufferView</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.3"/>
    [IdlMember("getBufferSubData", WebGLSpecs.WebGL2 + "#3.7.3")]
    public void GetBufferSubData(uint target, long srcByteOffset, object dstBuffer, ulong dstOffset = 0, uint length = 0)
    {
        if (!Begin())
            return;

        var buffer = GetBoundBuffer(target, out var valid);
        if (!valid)
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (buffer is null || (target == TRANSFORM_FEEDBACK_BUFFER && TransformFeedback.Active))
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        if (srcByteOffset < 0)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (GetViewRange(dstBuffer, dstOffset, length) is not { } destination)
            return;

        if (srcByteOffset + destination.Length > buffer.Data.Length)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        buffer.Data.AsSpan((int)srcByteOffset, destination.Length).CopyTo(destination.Span);
    }

    // ---- Framebuffers

    /// <summary>Copies a rectangle of the read framebuffer to the draw framebuffer, with scaling (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.4).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.4"/>
    [IdlMember("blitFramebuffer", WebGLSpecs.WebGL2 + "#3.7.4")]
    public void BlitFramebuffer(int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1, uint mask, uint filter)
    {
        if (!Begin())
            return;

        if ((mask & ~(COLOR_BUFFER_BIT | DEPTH_BUFFER_BIT | STENCIL_BUFFER_BIT)) != 0)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (filter is not (NEAREST or LINEAR))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (filter == LINEAR && (mask & (DEPTH_BUFFER_BIT | STENCIL_BUFFER_BIT)) != 0)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        if (GetDrawTarget() is not { } target)
            return;

        if (ReadFramebufferBinding is { } readFramebuffer && GetFramebufferStatus(readFramebuffer) != FRAMEBUFFER_COMPLETE)
        {
            SynthesizeError(INVALID_FRAMEBUFFER_OPERATION);
            return;
        }

        WebGLReadSource? colorSource = null;
        if ((mask & COLOR_BUFFER_BIT) != 0)
        {
            if (!TryGetReadSource(out var source))
            {
                // No read color buffer: the color bit is ignored
                ClearError();
            }
            else
            {
                colorSource = source;
                foreach (var color in target.Colors)
                {
                    if (color is not var (image, z))
                        continue;

                    var sourceInteger = source.Format.Kind;
                    var destinationInteger = image.Format.Kind;
                    if ((sourceInteger is WebGLComponentKind.Int or WebGLComponentKind.UnsignedInt || destinationInteger is WebGLComponentKind.Int or WebGLComponentKind.UnsignedInt) && sourceInteger != destinationInteger)
                    {
                        SynthesizeError(INVALID_OPERATION);
                        return;
                    }

                    if (source.Format.IsInteger && filter == LINEAR)
                    {
                        SynthesizeError(INVALID_OPERATION);
                        return;
                    }

                    if (image == source.Image && z == source.Z)
                    {
                        SynthesizeError(INVALID_OPERATION);
                        return;
                    }
                }
            }
        }

        var (readDepth, readStencil) = GetReadDepthStencil();
        if ((mask & DEPTH_BUFFER_BIT) != 0 && readDepth is var (readDepthImage, _) && target.Depth is var (drawDepthImage, _))
        {
            if (readDepthImage.Format.InternalFormat != drawDepthImage.Format.InternalFormat || readDepthImage == drawDepthImage)
            {
                SynthesizeError(INVALID_OPERATION);
                return;
            }
        }

        if ((mask & STENCIL_BUFFER_BIT) != 0 && readStencil is var (readStencilImage, _) && target.Stencil is var (drawStencilImage, _))
        {
            if (readStencilImage.Format.InternalFormat != drawStencilImage.Format.InternalFormat || readStencilImage == drawStencilImage)
            {
                SynthesizeError(INVALID_OPERATION);
                return;
            }
        }

        var x0 = Math.Min(dstX0, dstX1);
        var x1 = Math.Max(dstX0, dstX1);
        var y0 = Math.Min(dstY0, dstY1);
        var y1 = Math.Max(dstY0, dstY1);
        if (IsCapabilityEnabled(SCISSOR_TEST))
        {
            x0 = Math.Max(x0, Scissor.X);
            y0 = Math.Max(y0, Scissor.Y);
            x1 = (int)Math.Min(x1, (long)Scissor.X + Scissor.Width);
            y1 = (int)Math.Min(y1, (long)Scissor.Y + Scissor.Height);
        }

        x0 = Math.Max(x0, 0);
        y0 = Math.Max(y0, 0);
        x1 = Math.Min(x1, target.Width);
        y1 = Math.Min(y1, target.Height);
        var scaleX = (double)(srcX1 - srcX0) / (dstX1 - dstX0);
        var scaleY = (double)(srcY1 - srcY0) / (dstY1 - dstY0);
        if (dstX1 == dstX0 || dstY1 == dstY0 || srcX1 == srcX0 || srcY1 == srcY0)
            return;

        var drawn = false;
        for (var y = y0; y < y1; y++)
        {
            var sy = srcY0 + ((y + 0.5 - dstY0) * scaleY);
            for (var x = x0; x < x1; x++)
            {
                var sx = srcX0 + ((x + 0.5 - dstX0) * scaleX);
                var ix = (int)Math.Floor(sx);
                var iy = (int)Math.Floor(sy);
                if (colorSource is { } source && ix >= 0 && iy >= 0 && ix < source.Image.Width && iy < source.Image.Height)
                {
                    foreach (var color in target.Colors)
                    {
                        if (color is not var (image, z))
                            continue;

                        if (source.Format.IsInteger)
                        {
                            var (r, g, b, a) = source.Image.GetInteger(ix, iy, source.Z);
                            image.SetInteger(x, y, z, r, g, b, a);
                        }
                        else
                        {
                            // The colors are converted between the encodings of the source and of the destination
                            image.SetLinearColor(x, y, z, filter == LINEAR ? SampleLinear(source, sx, sy) : source.Image.GetLinearColor(ix, iy, source.Z));
                        }
                    }

                    drawn = true;
                }

                if ((mask & DEPTH_BUFFER_BIT) != 0 && readDepth is var (depthImage, depthZ) && target.Depth is var (destinationDepth, destinationDepthZ) && ix >= 0 && iy >= 0 && ix < depthImage.Width && iy < depthImage.Height)
                {
                    destinationDepth.SetDepth(x, y, destinationDepthZ, depthImage.GetDepth(ix, iy, depthZ));
                }

                if ((mask & STENCIL_BUFFER_BIT) != 0 && readStencil is var (stencilImage, stencilZ) && target.Stencil is var (destinationStencil, destinationStencilZ) && ix >= 0 && iy >= 0 && ix < stencilImage.Width && iy < stencilImage.Height)
                {
                    destinationStencil.SetStencil(x, y, destinationStencilZ, stencilImage.GetStencil(ix, iy, stencilZ));
                }
            }
        }

        if (drawn || (mask & (DEPTH_BUFFER_BIT | STENCIL_BUFFER_BIT)) != 0)
        {
            OnDrawingBufferChanged(target.IsDefault);
        }
    }

    private static Vector4 SampleLinear(WebGLReadSource source, double x, double y)
    {
        var image = source.Image;
        var x0 = (int)Math.Floor(x - 0.5);
        var y0 = (int)Math.Floor(y - 0.5);
        var a = (float)(x - 0.5 - x0);
        var b = (float)(y - 0.5 - y0);
        Vector4 Get(int i, int j) => image.GetLinearColor(Math.Clamp(i, 0, image.Width - 1), Math.Clamp(j, 0, image.Height - 1), source.Z);
        return Vector4.Lerp(Vector4.Lerp(Get(x0, y0), Get(x0 + 1, y0), a), Vector4.Lerp(Get(x0, y0 + 1), Get(x0 + 1, y0 + 1), a), b);
    }

    /// <summary>Returns the depth and the stencil images of the read framebuffer.</summary>
    private ((WebGLImage Image, int Z)? Depth, (WebGLImage Image, int Z)? Stencil) GetReadDepthStencil()
    {
        if (ReadFramebufferBinding is not { } framebuffer)
            return (DrawingBuffer.Depth is { } depth ? (depth, 0) : null, DrawingBuffer.Stencil is { } stencil ? (stencil, 0) : null);

        (WebGLImage, int)? Get(uint point) => framebuffer.Attachments.TryGetValue(point, out var attachment) && attachment.Image is { } image ? (image, attachment.Z) : null;
        return (Get(DEPTH_ATTACHMENT), Get(STENCIL_ATTACHMENT));
    }

    /// <summary>Removes the last error (an error of a helper that the caller ignores).</summary>
    private void ClearError() => GetError();

    /// <summary>Attaches a layer of a 3D texture or of a 2D array texture to the bound framebuffer (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.4).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.4"/>
    [IdlMember("framebufferTextureLayer", WebGLSpecs.WebGL2 + "#3.7.4")]
    public void FramebufferTextureLayer(uint target, uint attachment, WebGLTexture? texture, int level, int layer)
    {
        if (!Begin() || !ValidateObject(texture))
            return;

        if (GetFramebufferTarget(target) is not { } framebuffer)
            return;

        if (!(attachment is DEPTH_ATTACHMENT or STENCIL_ATTACHMENT or DEPTH_STENCIL_ATTACHMENT || (attachment >= COLOR_ATTACHMENT0 && attachment < COLOR_ATTACHMENT0 + (uint)WebGLLimits.MaxColorAttachments)))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (texture is not null)
        {
            if (texture.Target is not (TEXTURE_3D or TEXTURE_2D_ARRAY))
            {
                SynthesizeError(INVALID_OPERATION);
                return;
            }

            var maxLayer = texture.Target == TEXTURE_3D ? WebGLLimits.Max3DTextureSize : WebGLLimits.MaxArrayTextureLayers;
            var maxLevel = BitOperations.Log2((uint)(texture.Target == TEXTURE_3D ? WebGLLimits.Max3DTextureSize : WebGLLimits.MaxTextureSize));
            if (layer < 0 || layer >= maxLayer || level < 0 || level > maxLevel)
            {
                SynthesizeError(INVALID_VALUE);
                return;
            }
        }

        SetAttachment(framebuffer, attachment, texture is null ? null : new WebGLAttachment(null, texture, texture.Target, level, layer));
    }

    /// <summary>Hints that the content of attachments is no longer needed (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.4).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.4"/>
    [IdlMember("invalidateFramebuffer", WebGLSpecs.WebGL2 + "#3.7.4")]
    public void InvalidateFramebuffer(uint target, IReadOnlyList<uint> attachments)
    {
        ArgumentNullException.ThrowIfNull(attachments);
        if (Begin())
        {
            _ = GetFramebufferTarget(target, allowDefault: true);
        }
    }

    /// <summary>Hints that the content of a rectangle of attachments is no longer needed (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.4).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.4"/>
    [IdlMember("invalidateSubFramebuffer", WebGLSpecs.WebGL2 + "#3.7.4")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "IDE0060:Remove unused parameter", Justification = "The arguments of the IDL operation: the invalidation is a hint, so the rectangle is not used")]
    public void InvalidateSubFramebuffer(uint target, IReadOnlyList<uint> attachments, int x, int y, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(attachments);
        if (!Begin())
            return;

        if (width < 0 || height < 0)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        _ = GetFramebufferTarget(target, allowDefault: true);
    }

    /// <summary>Selects the color buffer of the read framebuffer (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.4).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.4"/>
    [IdlMember("readBuffer", WebGLSpecs.WebGL2 + "#3.7.4")]
    public void ReadBuffer(uint src)
    {
        if (!Begin())
            return;

        var isColorAttachment = src >= COLOR_ATTACHMENT0 && src < COLOR_ATTACHMENT0 + (uint)WebGLLimits.MaxColorAttachments;
        if (src is not (BACK or NONE) && !isColorAttachment)
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (ReadFramebufferBinding is { } framebuffer)
        {
            if (src == BACK)
            {
                SynthesizeError(INVALID_OPERATION);
                return;
            }

            framebuffer.ReadBuffer = src;
            return;
        }

        if (isColorAttachment)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        DefaultReadBuffer = src;
    }

    /// <summary>Returns a parameter of an internal format: the numbers of samples it supports (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.5).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.5"/>
    [IdlMember("getInternalformatParameter", WebGLSpecs.WebGL2 + "#3.7.5")]
    public object? GetInternalformatParameter(uint target, uint internalformat, uint pname)
    {
        if (IsContextLost())
            return null;

        if (target != RENDERBUFFER || pname != SAMPLES)
        {
            SynthesizeError(INVALID_ENUM);
            return null;
        }

        var format = WebGLFormats.Get(internalformat);
        if (format is null || format.IsUnsized || format.IsCompressed || !(format.ColorRenderable || format.IsDepthOrStencil || (format.FloatRenderable && Extensions.ColorBufferFloat)))
        {
            SynthesizeError(INVALID_ENUM);
            return null;
        }

        return WebGLData.ToTypedArray(format.IsInteger ? [] : new[] { WebGLLimits.MaxSamples });
    }

    /// <summary>Creates the multisampled data store of the bound renderbuffer (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.5).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.5"/>
    [IdlMember("renderbufferStorageMultisample", WebGLSpecs.WebGL2 + "#3.7.5")]
    public void RenderbufferStorageMultisample(uint target, int samples, uint internalformat, int width, int height)
    {
        if (!Begin())
            return;

        if (samples < 0)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (samples > WebGLLimits.MaxSamples || (samples > 0 && WebGLFormats.Get(internalformat) is { IsInteger: true }))
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        SetRenderbufferStorage(target, samples, internalformat, width, height);
    }

    // ---- Textures

    /// <summary>Specifies the immutable storage of all the levels of a 2D texture or a cube map (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6"/>
    [IdlMember("texStorage2D", WebGLSpecs.WebGL2 + "#3.7.6")]
    public void TexStorage2D(uint target, int levels, uint internalformat, int width, int height)
    {
        if (!Begin())
            return;

        if (target is not (TEXTURE_2D or TEXTURE_CUBE_MAP))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        TexStorage(target, levels, internalformat, width, height, 1);
    }

    /// <summary>Specifies the immutable storage of all the levels of a 3D texture or a 2D array texture (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6"/>
    [IdlMember("texStorage3D", WebGLSpecs.WebGL2 + "#3.7.6")]
    public void TexStorage3D(uint target, int levels, uint internalformat, int width, int height, int depth)
    {
        if (!Begin())
            return;

        if (target is not (TEXTURE_3D or TEXTURE_2D_ARRAY))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        TexStorage(target, levels, internalformat, width, height, depth);
    }

    private void TexStorage(uint target, int levels, uint internalformat, int width, int height, int depth)
    {
        var texture = GetBoundTexture(target);
        if (texture is null)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        var format = WebGLFormats.Get(internalformat);
        if (format is null || format.IsUnsized || (format.IsCompressed && !Extensions.CompressedTextureS3tc) || (format.Extension is { } extension && !Extensions.Enabled.Contains(extension) && !format.IsCompressed))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (levels < 1 || width < 1 || height < 1 || depth < 1)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (texture.ImmutableLevels > 0)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        // The depth formats and the compressed formats cannot be 3D textures
        if (target == TEXTURE_3D && (format.IsDepthOrStencil || format.IsCompressed))
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        var maxSize = target switch
        {
            TEXTURE_CUBE_MAP => WebGLLimits.MaxCubeMapTextureSize,
            TEXTURE_3D => WebGLLimits.Max3DTextureSize,
            _ => WebGLLimits.MaxTextureSize,
        };
        if (width > maxSize || height > maxSize || (target == TEXTURE_3D && depth > maxSize) || (target == TEXTURE_2D_ARRAY && depth > WebGLLimits.MaxArrayTextureLayers) || (target == TEXTURE_CUBE_MAP && width != height))
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        var largest = Math.Max(width, Math.Max(height, target == TEXTURE_3D ? depth : 1));
        if (levels > BitOperations.Log2((uint)largest) + 1)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        // The compressed formats have blocks of 4x4 texels
        if (format.IsCompressed && (width % 4 != 0 || height % 4 != 0))
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        // The storage of the levels, which replace the images of the texture
        var faces = target == TEXTURE_CUBE_MAP ? 6 : 1;
        var largestBytes = (long)width * height * depth * WebGLImage.BytesPerTexel;
        long bytes = 0;
        for (var level = 0; level < levels; level++)
        {
            bytes += (long)Math.Max(1, width >> level) * Math.Max(1, height >> level) * (target == TEXTURE_3D ? Math.Max(1, depth >> level) : depth) * WebGLImage.BytesPerTexel * faces;
        }

        if (!ReserveTextureStorage(texture, largestBytes, bytes, texture.Images.Values.Sum(image => image.StorageBytes)))
            return;

        texture.Images.Clear();
        for (var level = 0; level < levels; level++)
        {
            var w = Math.Max(1, width >> level);
            var h = Math.Max(1, height >> level);
            var d = target == TEXTURE_3D ? Math.Max(1, depth >> level) : depth;
            for (var face = 0; face < faces; face++)
            {
                texture.Images[(face, level)] = new WebGLImage(w, h, d, format, format.Types.Length > 0 ? format.Types[0] : UNSIGNED_BYTE);
            }
        }

        texture.ImmutableLevels = levels;
        texture.ImmutableFormat = internalformat;
    }

    /// <summary>Specifies a level of a 3D texture or of a 2D array texture from the pixel unpack buffer (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6"/>
    [IdlMember("texImage3D", WebGLSpecs.WebGL2 + "#3.7.6")]
    public void TexImage3D(uint target, int level, int internalformat, int width, int height, int depth, int border, uint format, uint type, long pboOffset)
    {
        if (Begin())
        {
            TexImageFromUnpackBuffer(target, level, internalformat, width, height, depth, border, format, type, pboOffset, is3D: true);
        }
    }

    /// <summary>Specifies a level of a 3D texture or of a 2D array texture from an <c>ArrayBufferView</c> or an image source (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6"/>
    [IdlMember("texImage3D", WebGLSpecs.WebGL2 + "#3.7.6")]
    public void TexImage3D(uint target, int level, int internalformat, int width, int height, int depth, int border, uint format, uint type, object? srcData)
    {
        if (!Begin())
            return;

        if (srcData is not (null or JsBufferSource) && !WebGLData.TryGetBytes(srcData, out _, out _))
        {
            TexImage3DFromSource(target, level, internalformat, width, height, depth, border, format, type, srcData);
            return;
        }

        TexImage(target, level, internalformat, width, height, depth, border, format, type, srcData, 0, is3D: true);
    }

    /// <summary>Specifies a level of a 3D texture or of a 2D array texture from an <c>ArrayBufferView</c>, from an element offset (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6"/>
    [IdlMember("texImage3D", WebGLSpecs.WebGL2 + "#3.7.6")]
    public void TexImage3D(uint target, int level, int internalformat, int width, int height, int depth, int border, uint format, uint type, object srcData, ulong srcOffset)
    {
        if (Begin())
        {
            TexImage(target, level, internalformat, width, height, depth, border, format, type, srcData, (long)Math.Min(srcOffset, long.MaxValue), is3D: true);
        }
    }

    /// <summary>Specifies a level of a 3D texture from an image source: its rows are the rows of the slices, from the first one.</summary>
    private void TexImage3DFromSource(uint target, int level, int internalformat, int width, int height, int depth, int border, uint format, uint type, object source)
    {
        if (PixelUnpackBufferBinding is not null)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        var bitmap = GetSourceBitmap(source);
        if (bitmap is null)
            return;

        if ((long)height * depth > bitmap.Height || width > bitmap.Width)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        var decoded = DecodeSourceBitmap(bitmap, width, height * depth, format);
        TexImageFromDecoded(target, level, internalformat, width, height, depth, border, format, type, decoded);
    }

    /// <summary>Updates a rectangle of a level of a 3D texture or of a 2D array texture from the pixel unpack buffer (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6"/>
    [IdlMember("texSubImage3D", WebGLSpecs.WebGL2 + "#3.7.6")]
    public void TexSubImage3D(uint target, int level, int xoffset, int yoffset, int zoffset, int width, int height, int depth, uint format, uint type, long pboOffset)
    {
        if (!Begin())
            return;

        if (PixelUnpackBufferBinding is not { } buffer)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        if (pboOffset < 0 || pboOffset > buffer.Data.Length)
        {
            SynthesizeError(pboOffset < 0 ? INVALID_VALUE : INVALID_OPERATION);
            return;
        }

        PixelUnpackBufferBinding = null;
        try
        {
            TexSubImage(target, level, xoffset, yoffset, zoffset, width, height, depth, format, type, buffer.Data.AsMemory((int)pboOffset), 0, is3D: true);
        }
        finally
        {
            PixelUnpackBufferBinding = buffer;
        }
    }

    /// <summary>Updates a rectangle of a level of a 3D texture or of a 2D array texture from an image source (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6"/>
    [IdlMember("texSubImage3D", WebGLSpecs.WebGL2 + "#3.7.6")]
    public void TexSubImage3D(uint target, int level, int xoffset, int yoffset, int zoffset, int width, int height, int depth, uint format, uint type, object? source)
    {
        if (!Begin())
            return;

        if (source is JsBufferSource || WebGLData.TryGetBytes(source, out _, out _))
        {
            TexSubImage(target, level, xoffset, yoffset, zoffset, width, height, depth, format, type, source, 0, is3D: true);
            return;
        }

        TexSubImageFromSource(target, level, xoffset, yoffset, zoffset, width, height, format, type, source, is3D: true, depth);
    }

    /// <summary>Updates a rectangle of a level of a 3D texture or of a 2D array texture from an <c>ArrayBufferView</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6"/>
    [IdlMember("texSubImage3D", WebGLSpecs.WebGL2 + "#3.7.6")]
    public void TexSubImage3D(uint target, int level, int xoffset, int yoffset, int zoffset, int width, int height, int depth, uint format, uint type, object? srcData, ulong srcOffset = 0)
    {
        if (!Begin())
            return;

        if (srcData is null)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        TexSubImage(target, level, xoffset, yoffset, zoffset, width, height, depth, format, type, srcData, (long)Math.Min(srcOffset, long.MaxValue), is3D: true);
    }

    /// <summary>Copies a rectangle of the read framebuffer into a layer of a 3D texture or of a 2D array texture (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6"/>
    [IdlMember("copyTexSubImage3D", WebGLSpecs.WebGL2 + "#3.7.6")]
    public void CopyTexSubImage3D(uint target, int level, int xoffset, int yoffset, int zoffset, int x, int y, int width, int height)
    {
        if (Begin())
        {
            CopyTexSubImage(target, level, xoffset, yoffset, zoffset, x, y, width, height, is3D: true);
        }
    }

    /// <summary>Specifies a level of a compressed 3D texture from the pixel unpack buffer (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6"/>
    [IdlMember("compressedTexImage3D", WebGLSpecs.WebGL2 + "#3.7.6")]
    public void CompressedTexImage3D(uint target, int level, uint internalformat, int width, int height, int depth, int border, int imageSize, long offset)
    {
        if (Begin() && GetUnpackBufferRange(imageSize, offset) is { } data)
        {
            CompressedTexImage(target, level, internalformat, width, height, depth, border, data, 0, 0, is3D: true);
        }
    }

    /// <summary>Specifies a level of a compressed 3D texture from an <c>ArrayBufferView</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6"/>
    [IdlMember("compressedTexImage3D", WebGLSpecs.WebGL2 + "#3.7.6")]
    public void CompressedTexImage3D(uint target, int level, uint internalformat, int width, int height, int depth, int border, object srcData, ulong srcOffset = 0, uint srcLengthOverride = 0)
    {
        if (Begin() && ValidateUploadOfView())
        {
            CompressedTexImage(target, level, internalformat, width, height, depth, border, srcData, (long)Math.Min(srcOffset, long.MaxValue), (int)Math.Min(srcLengthOverride, int.MaxValue), is3D: true);
        }
    }

    /// <summary>Updates a rectangle of a level of a compressed 3D texture from the pixel unpack buffer (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6"/>
    [IdlMember("compressedTexSubImage3D", WebGLSpecs.WebGL2 + "#3.7.6")]
    public void CompressedTexSubImage3D(uint target, int level, int xoffset, int yoffset, int zoffset, int width, int height, int depth, uint format, int imageSize, long offset)
    {
        if (Begin() && GetUnpackBufferRange(imageSize, offset) is { } data)
        {
            CompressedTexSubImage(target, level, xoffset, yoffset, zoffset, width, height, depth, format, data, 0, 0, is3D: true);
        }
    }

    /// <summary>Updates a rectangle of a level of a compressed 3D texture from an <c>ArrayBufferView</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6"/>
    [IdlMember("compressedTexSubImage3D", WebGLSpecs.WebGL2 + "#3.7.6")]
    public void CompressedTexSubImage3D(uint target, int level, int xoffset, int yoffset, int zoffset, int width, int height, int depth, uint format, object srcData, ulong srcOffset = 0, uint srcLengthOverride = 0)
    {
        if (Begin() && ValidateUploadOfView())
        {
            CompressedTexSubImage(target, level, xoffset, yoffset, zoffset, width, height, depth, format, srcData, (long)Math.Min(srcOffset, long.MaxValue), (int)Math.Min(srcLengthOverride, int.MaxValue), is3D: true);
        }
    }

    /// <summary>Returns a range of the pixel unpack buffer for the compressed uploads, or null with an error.</summary>
    private byte[]? GetUnpackBufferRange(int imageSize, long offset)
    {
        if (PixelUnpackBufferBinding is not { } buffer)
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        if (imageSize < 0 || offset < 0)
        {
            SynthesizeError(INVALID_VALUE);
            return null;
        }

        if (offset + imageSize > buffer.Data.Length)
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        return buffer.Data.AsSpan((int)offset, imageSize).ToArray();
    }

    // The overloads of WebGL 2 of the 2D uploads (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6)

    /// <summary>Specifies a level of a 2D texture or of a face of a cube map from the pixel unpack buffer.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6"/>
    [IdlMember("texImage2D", WebGLSpecs.WebGL2 + "#3.7.6")]
    public void TexImage2D(uint target, int level, int internalformat, int width, int height, int border, uint format, uint type, long pboOffset)
    {
        if (Begin())
        {
            TexImageFromUnpackBuffer(target, level, internalformat, width, height, 1, border, format, type, pboOffset, is3D: false);
        }
    }

    /// <summary>Specifies a level of a 2D texture or of a face of a cube map from an <c>ArrayBufferView</c>, from an element offset.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6"/>
    [IdlMember("texImage2D", WebGLSpecs.WebGL2 + "#3.7.6")]
    public void TexImage2D(uint target, int level, int internalformat, int width, int height, int border, uint format, uint type, object srcData, ulong srcOffset)
    {
        if (Begin())
        {
            TexImage(target, level, internalformat, width, height, 1, border, format, type, srcData, (long)Math.Min(srcOffset, long.MaxValue), is3D: false);
        }
    }

    /// <summary>Updates a rectangle of a level of a 2D texture or of a face of a cube map from the pixel unpack buffer.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6"/>
    [IdlMember("texSubImage2D", WebGLSpecs.WebGL2 + "#3.7.6")]
    public void TexSubImage2D(uint target, int level, int xoffset, int yoffset, int width, int height, uint format, uint type, long pboOffset)
    {
        if (!Begin())
            return;

        if (PixelUnpackBufferBinding is not { } buffer)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        if (pboOffset < 0 || pboOffset > buffer.Data.Length)
        {
            SynthesizeError(pboOffset < 0 ? INVALID_VALUE : INVALID_OPERATION);
            return;
        }

        PixelUnpackBufferBinding = null;
        try
        {
            TexSubImage(target, level, xoffset, yoffset, 0, width, height, 1, format, type, buffer.Data.AsMemory((int)pboOffset), 0, is3D: false);
        }
        finally
        {
            PixelUnpackBufferBinding = buffer;
        }
    }

    /// <summary>Updates a rectangle of a level of a 2D texture or of a face of a cube map from an <c>ArrayBufferView</c>, from an element offset.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6"/>
    [IdlMember("texSubImage2D", WebGLSpecs.WebGL2 + "#3.7.6")]
    public void TexSubImage2D(uint target, int level, int xoffset, int yoffset, int width, int height, uint format, uint type, object srcData, ulong srcOffset)
    {
        if (Begin())
        {
            TexSubImage(target, level, xoffset, yoffset, 0, width, height, 1, format, type, srcData, (long)Math.Min(srcOffset, long.MaxValue), is3D: false);
        }
    }

    /// <summary>Specifies a level of a compressed 2D texture from the pixel unpack buffer.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6"/>
    [IdlMember("compressedTexImage2D", WebGLSpecs.WebGL2 + "#3.7.6")]
    public void CompressedTexImage2D(uint target, int level, uint internalformat, int width, int height, int border, int imageSize, long offset)
    {
        if (Begin() && GetUnpackBufferRange(imageSize, offset) is { } data)
        {
            CompressedTexImage(target, level, internalformat, width, height, 1, border, data, 0, 0, is3D: false);
        }
    }

    /// <summary>Specifies a level of a compressed 2D texture from a range of an <c>ArrayBufferView</c>.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6"/>
    [IdlMember("compressedTexImage2D", WebGLSpecs.WebGL2 + "#3.7.6")]
    public void CompressedTexImage2D(uint target, int level, uint internalformat, int width, int height, int border, object srcData, ulong srcOffset, uint srcLengthOverride = 0)
    {
        if (Begin() && ValidateUploadOfView())
        {
            CompressedTexImage(target, level, internalformat, width, height, 1, border, srcData, (long)Math.Min(srcOffset, long.MaxValue), (int)Math.Min(srcLengthOverride, int.MaxValue), is3D: false);
        }
    }

    /// <summary>Updates a rectangle of a level of a compressed 2D texture from the pixel unpack buffer.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6"/>
    [IdlMember("compressedTexSubImage2D", WebGLSpecs.WebGL2 + "#3.7.6")]
    public void CompressedTexSubImage2D(uint target, int level, int xoffset, int yoffset, int width, int height, uint format, int imageSize, long offset)
    {
        if (Begin() && GetUnpackBufferRange(imageSize, offset) is { } data)
        {
            CompressedTexSubImage(target, level, xoffset, yoffset, 0, width, height, 1, format, data, 0, 0, is3D: false);
        }
    }

    /// <summary>Updates a rectangle of a level of a compressed 2D texture from a range of an <c>ArrayBufferView</c>.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.6"/>
    [IdlMember("compressedTexSubImage2D", WebGLSpecs.WebGL2 + "#3.7.6")]
    public void CompressedTexSubImage2D(uint target, int level, int xoffset, int yoffset, int width, int height, uint format, object srcData, ulong srcOffset, uint srcLengthOverride = 0)
    {
        if (Begin() && ValidateUploadOfView())
        {
            CompressedTexSubImage(target, level, xoffset, yoffset, 0, width, height, 1, format, srcData, (long)Math.Min(srcOffset, long.MaxValue), (int)Math.Min(srcLengthOverride, int.MaxValue), is3D: false);
        }
    }

    /// <summary>Reads pixels of the read framebuffer into the pixel pack buffer (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.10"/>
    [IdlMember("readPixels", WebGLSpecs.WebGL2 + "#3.7.10")]
    public void ReadPixels(int x, int y, int width, int height, uint format, uint type, long offset)
    {
        if (!Begin())
            return;

        if (PixelPackBufferBinding is not { } buffer)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        if (offset < 0)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        ReadPixelsCore(x, y, width, height, format, type, buffer.Data.AsMemory(), offset);
    }

    /// <summary>Reads pixels of the read framebuffer into an <c>ArrayBufferView</c>, from an element offset (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.10"/>
    [IdlMember("readPixels", WebGLSpecs.WebGL2 + "#3.7.10")]
    public void ReadPixels(int x, int y, int width, int height, uint format, uint type, object dstData, ulong dstOffset)
    {
        if (Begin())
        {
            ReadPixelsToView(x, y, width, height, format, type, dstData, (long)Math.Min(dstOffset, long.MaxValue));
        }
    }

    // ---- Programs

    /// <summary>Returns the location of an output of the fragment shader, or -1 (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.7).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.7"/>
    [IdlMember("getFragDataLocation", WebGLSpecs.WebGL2 + "#3.7.7")]
    public int GetFragDataLocation(WebGLProgram program, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (IsContextLost() || !ValidateObject(program) || !ValidateName(name))
            return -1;

        if (program.Linked is not { Success: true } linked)
        {
            SynthesizeError(INVALID_OPERATION);
            return -1;
        }

        return linked.GetFragDataLocation(name);
    }

    // ---- Uniforms

    /// <summary>Sets a uint uniform (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniform1ui", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void Uniform1ui(WebGLUniformLocation? location, uint v0) => SetUniformUInts(location, 1, [v0], isArrayFunction: false);

    /// <summary>Sets a uvec2 uniform (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniform2ui", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void Uniform2ui(WebGLUniformLocation? location, uint v0, uint v1) => SetUniformUInts(location, 2, [v0, v1], isArrayFunction: false);

    /// <summary>Sets a uvec3 uniform (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniform3ui", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void Uniform3ui(WebGLUniformLocation? location, uint v0, uint v1, uint v2) => SetUniformUInts(location, 3, [v0, v1, v2], isArrayFunction: false);

    /// <summary>Sets a uvec4 uniform (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniform4ui", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void Uniform4ui(WebGLUniformLocation? location, uint v0, uint v1, uint v2, uint v3) => SetUniformUInts(location, 4, [v0, v1, v2, v3], isArrayFunction: false);

    private static uint Offset(ulong value) => (uint)Math.Min(value, uint.MaxValue);

    /// <summary>Sets uint uniforms from a range of a <c>Uint32List</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniform1uiv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void Uniform1uiv(WebGLUniformLocation? location, object? data, ulong srcOffset = 0, uint srcLength = 0) => SetUniformUIntList(location, 1, data, Offset(srcOffset), srcLength);

    /// <summary>Sets uvec2 uniforms from a range of a <c>Uint32List</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniform2uiv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void Uniform2uiv(WebGLUniformLocation? location, object? data, ulong srcOffset = 0, uint srcLength = 0) => SetUniformUIntList(location, 2, data, Offset(srcOffset), srcLength);

    /// <summary>Sets uvec3 uniforms from a range of a <c>Uint32List</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniform3uiv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void Uniform3uiv(WebGLUniformLocation? location, object? data, ulong srcOffset = 0, uint srcLength = 0) => SetUniformUIntList(location, 3, data, Offset(srcOffset), srcLength);

    /// <summary>Sets uvec4 uniforms from a range of a <c>Uint32List</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniform4uiv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void Uniform4uiv(WebGLUniformLocation? location, object? data, ulong srcOffset = 0, uint srcLength = 0) => SetUniformUIntList(location, 4, data, Offset(srcOffset), srcLength);

    /// <summary>Sets float uniforms from a range of a <c>Float32List</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniform1fv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void Uniform1fv(WebGLUniformLocation? location, object? data, ulong srcOffset, uint srcLength = 0) => SetUniformFloatList(location, 1, data, Offset(srcOffset), srcLength);

    /// <summary>Sets vec2 uniforms from a range of a <c>Float32List</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniform2fv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void Uniform2fv(WebGLUniformLocation? location, object? data, ulong srcOffset, uint srcLength = 0) => SetUniformFloatList(location, 2, data, Offset(srcOffset), srcLength);

    /// <summary>Sets vec3 uniforms from a range of a <c>Float32List</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniform3fv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void Uniform3fv(WebGLUniformLocation? location, object? data, ulong srcOffset, uint srcLength = 0) => SetUniformFloatList(location, 3, data, Offset(srcOffset), srcLength);

    /// <summary>Sets vec4 uniforms from a range of a <c>Float32List</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniform4fv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void Uniform4fv(WebGLUniformLocation? location, object? data, ulong srcOffset, uint srcLength = 0) => SetUniformFloatList(location, 4, data, Offset(srcOffset), srcLength);

    /// <summary>Sets int uniforms from a range of an <c>Int32List</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniform1iv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void Uniform1iv(WebGLUniformLocation? location, object? data, ulong srcOffset, uint srcLength = 0) => SetUniformIntList(location, 1, data, Offset(srcOffset), srcLength);

    /// <summary>Sets ivec2 uniforms from a range of an <c>Int32List</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniform2iv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void Uniform2iv(WebGLUniformLocation? location, object? data, ulong srcOffset, uint srcLength = 0) => SetUniformIntList(location, 2, data, Offset(srcOffset), srcLength);

    /// <summary>Sets ivec3 uniforms from a range of an <c>Int32List</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniform3iv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void Uniform3iv(WebGLUniformLocation? location, object? data, ulong srcOffset, uint srcLength = 0) => SetUniformIntList(location, 3, data, Offset(srcOffset), srcLength);

    /// <summary>Sets ivec4 uniforms from a range of an <c>Int32List</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniform4iv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void Uniform4iv(WebGLUniformLocation? location, object? data, ulong srcOffset, uint srcLength = 0) => SetUniformIntList(location, 4, data, Offset(srcOffset), srcLength);

    /// <summary>Sets mat2 uniforms from a range of a <c>Float32List</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniformMatrix2fv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void UniformMatrix2fv(WebGLUniformLocation? location, bool transpose, object? data, ulong srcOffset, uint srcLength = 0) => SetUniformMatrixList(location, 4, transpose, data, Offset(srcOffset), srcLength);

    /// <summary>Sets mat3 uniforms from a range of a <c>Float32List</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniformMatrix3fv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void UniformMatrix3fv(WebGLUniformLocation? location, bool transpose, object? data, ulong srcOffset, uint srcLength = 0) => SetUniformMatrixList(location, 9, transpose, data, Offset(srcOffset), srcLength);

    /// <summary>Sets mat4 uniforms from a range of a <c>Float32List</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniformMatrix4fv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void UniformMatrix4fv(WebGLUniformLocation? location, bool transpose, object? data, ulong srcOffset, uint srcLength = 0) => SetUniformMatrixList(location, 16, transpose, data, Offset(srcOffset), srcLength);

    /// <summary>Sets mat3x2 uniforms (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniformMatrix3x2fv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void UniformMatrix3x2fv(WebGLUniformLocation? location, bool transpose, object? data, ulong srcOffset = 0, uint srcLength = 0) => SetUniformMatrixList(location, 6, transpose, data, Offset(srcOffset), srcLength);

    /// <summary>Sets mat4x2 uniforms (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniformMatrix4x2fv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void UniformMatrix4x2fv(WebGLUniformLocation? location, bool transpose, object? data, ulong srcOffset = 0, uint srcLength = 0) => SetUniformMatrixList(location, 8, transpose, data, Offset(srcOffset), srcLength);

    /// <summary>Sets mat2x3 uniforms (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniformMatrix2x3fv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void UniformMatrix2x3fv(WebGLUniformLocation? location, bool transpose, object? data, ulong srcOffset = 0, uint srcLength = 0) => SetUniformMatrixList(location, 6, transpose, data, Offset(srcOffset), srcLength);

    /// <summary>Sets mat4x3 uniforms (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniformMatrix4x3fv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void UniformMatrix4x3fv(WebGLUniformLocation? location, bool transpose, object? data, ulong srcOffset = 0, uint srcLength = 0) => SetUniformMatrixList(location, 12, transpose, data, Offset(srcOffset), srcLength);

    /// <summary>Sets mat2x4 uniforms (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniformMatrix2x4fv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void UniformMatrix2x4fv(WebGLUniformLocation? location, bool transpose, object? data, ulong srcOffset = 0, uint srcLength = 0) => SetUniformMatrixList(location, 8, transpose, data, Offset(srcOffset), srcLength);

    /// <summary>Sets mat3x4 uniforms (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("uniformMatrix3x4fv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void UniformMatrix3x4fv(WebGLUniformLocation? location, bool transpose, object? data, ulong srcOffset = 0, uint srcLength = 0) => SetUniformMatrixList(location, 12, transpose, data, Offset(srcOffset), srcLength);

    // ---- Vertex attributes

    /// <summary>Sets an integer generic vertex attribute (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("vertexAttribI4i", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void VertexAttribI4i(uint index, int x, int y, int z, int w) => SetGenericAttribute(index, GlslScalarKind.Int, x, y, z, w);

    /// <summary>Sets an integer generic vertex attribute from an <c>Int32List</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("vertexAttribI4iv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void VertexAttribI4iv(uint index, object? values)
    {
        var data = GetIntList(values);
        if (data.Length < 4)
        {
            if (Begin())
            {
                SynthesizeError(INVALID_VALUE);
            }

            return;
        }

        SetGenericAttribute(index, GlslScalarKind.Int, data[0], data[1], data[2], data[3]);
    }

    /// <summary>Sets an unsigned integer generic vertex attribute (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("vertexAttribI4ui", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void VertexAttribI4ui(uint index, uint x, uint y, uint z, uint w) => SetGenericAttribute(index, GlslScalarKind.UInt, (int)x, (int)y, (int)z, (int)w);

    /// <summary>Sets an unsigned integer generic vertex attribute from a <c>Uint32List</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("vertexAttribI4uiv", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void VertexAttribI4uiv(uint index, object? values)
    {
        var data = GetUIntList(values);
        if (data.Length < 4)
        {
            if (Begin())
            {
                SynthesizeError(INVALID_VALUE);
            }

            return;
        }

        SetGenericAttribute(index, GlslScalarKind.UInt, (int)data[0], (int)data[1], (int)data[2], (int)data[3]);
    }

    /// <summary>Sets the integer attribute array of an attribute (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("vertexAttribIPointer", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void VertexAttribIPointer(uint index, int size, uint type, int stride, long offset)
    {
        if (!Begin())
            return;

        if (index >= WebGLLimits.MaxVertexAttribs)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (type is not (BYTE or UNSIGNED_BYTE or SHORT or UNSIGNED_SHORT or INT or UNSIGNED_INT))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        SetAttributePointer(index, size, type, normalized: false, stride, offset, integer: true);
    }

    /// <summary>Sets the divisor of an attribute array (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.8"/>
    [IdlMember("vertexAttribDivisor", WebGLSpecs.WebGL2 + "#3.7.8")]
    public void VertexAttribDivisor(uint index, uint divisor) => SetAttributeDivisor(index, divisor);

    // ---- Draws

    /// <summary>Draws instances of primitives from the attribute arrays (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.9"/>
    [IdlMember("drawArraysInstanced", WebGLSpecs.WebGL2 + "#3.7.9")]
    public void DrawArraysInstanced(uint mode, int first, int count, int instanceCount) => DrawArraysCore(mode, first, count, instanceCount, instanced: true);

    /// <summary>Draws instances of primitives from the indices of the element array buffer (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.9"/>
    [IdlMember("drawElementsInstanced", WebGLSpecs.WebGL2 + "#3.7.9")]
    public void DrawElementsInstanced(uint mode, int count, uint type, long offset, int instanceCount) => DrawElementsCore(mode, count, type, offset, instanceCount, instanced: true, rangeEnd: null);

    /// <summary>Draws primitives from the indices of the element array buffer, which are in [start, end] (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.9"/>
    [IdlMember("drawRangeElements", WebGLSpecs.WebGL2 + "#3.7.9")]
    public void DrawRangeElements(uint mode, uint start, uint end, int count, uint type, long offset) => DrawElementsCore(mode, count, type, offset, 1, instanced: false, ((int)Math.Min(start, int.MaxValue), (int)Math.Min(end, int.MaxValue)));

    /// <summary>Selects the color buffers the outputs of the fragment shader are written to (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.9"/>
    [IdlMember("drawBuffers", WebGLSpecs.WebGL2 + "#3.7.9")]
    public void DrawBuffers(IReadOnlyList<uint> buffers) => SetDrawBuffers(buffers);

    /// <summary>Clears a color draw buffer of a float or normalized format (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.9"/>
    [IdlMember("clearBufferfv", WebGLSpecs.WebGL2 + "#3.7.9")]
    public void ClearBufferfv(uint buffer, int drawbuffer, object? values, ulong srcOffset = 0)
    {
        var data = GetFloatList(values);
        if (!Begin() || ValidateClearBuffer(buffer, drawbuffer, data.Length, srcOffset, COLOR, DEPTH) is not { } target)
            return;

        var offset = (int)srcOffset;
        if (buffer == DEPTH)
        {
            ClearDepthBuffer(target, Math.Clamp(data[offset], 0, 1));
        }
        else
        {
            if (target.Colors.Length > drawbuffer && target.Colors[drawbuffer] is { Image.Format.IsInteger: true })
            {
                SynthesizeError(INVALID_OPERATION);
                return;
            }

            ClearColorBuffer(target, drawbuffer, new Vector4(data[offset], data[offset + 1], data[offset + 2], data[offset + 3]), null);
        }

        OnDrawingBufferChanged(target.IsDefault);
    }

    /// <summary>Clears a color draw buffer of a signed integer format, or the stencil buffer (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.9"/>
    [IdlMember("clearBufferiv", WebGLSpecs.WebGL2 + "#3.7.9")]
    public void ClearBufferiv(uint buffer, int drawbuffer, object? values, ulong srcOffset = 0)
    {
        var data = GetIntList(values);
        if (!Begin() || ValidateClearBuffer(buffer, drawbuffer, data.Length, srcOffset, COLOR, STENCIL) is not { } target)
            return;

        var offset = (int)srcOffset;
        if (buffer == STENCIL)
        {
            ClearStencilBuffer(target, data[offset]);
        }
        else
        {
            if (target.Colors.Length > drawbuffer && target.Colors[drawbuffer] is { } color && color.Image.Format.Kind != WebGLComponentKind.Int)
            {
                SynthesizeError(INVALID_OPERATION);
                return;
            }

            ClearColorBuffer(target, drawbuffer, default, (data[offset], data[offset + 1], data[offset + 2], data[offset + 3]));
        }

        OnDrawingBufferChanged(target.IsDefault);
    }

    /// <summary>Clears a color draw buffer of an unsigned integer format (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.9"/>
    [IdlMember("clearBufferuiv", WebGLSpecs.WebGL2 + "#3.7.9")]
    public void ClearBufferuiv(uint buffer, int drawbuffer, object? values, ulong srcOffset = 0)
    {
        var data = GetUIntList(values);
        if (!Begin() || ValidateClearBuffer(buffer, drawbuffer, data.Length, srcOffset, COLOR, COLOR) is not { } target)
            return;

        if (target.Colors.Length > drawbuffer && target.Colors[drawbuffer] is { } color && color.Image.Format.Kind != WebGLComponentKind.UnsignedInt)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        var offset = (int)srcOffset;
        ClearColorBuffer(target, drawbuffer, default, ((int)data[offset], (int)data[offset + 1], (int)data[offset + 2], (int)data[offset + 3]));
        OnDrawingBufferChanged(target.IsDefault);
    }

    /// <summary>Clears the depth and the stencil buffers (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.9"/>
    [IdlMember("clearBufferfi", WebGLSpecs.WebGL2 + "#3.7.9")]
    public void ClearBufferfi(uint buffer, int drawbuffer, float depth, int stencil)
    {
        if (!Begin())
            return;

        if (buffer != DEPTH_STENCIL)
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (drawbuffer != 0)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (GetDrawTarget() is not { } target)
            return;

        ClearDepthBuffer(target, Math.Clamp(depth, 0, 1));
        ClearStencilBuffer(target, stencil);
        OnDrawingBufferChanged(target.IsDefault);
    }

    /// <summary>Validates the arguments of a <c>clearBuffer*</c> call and returns the draw target.</summary>
    private WebGLRenderTarget? ValidateClearBuffer(uint buffer, int drawbuffer, int length, ulong srcOffset, uint colorBuffer, uint otherBuffer)
    {
        if (buffer != colorBuffer && buffer != otherBuffer)
        {
            SynthesizeError(INVALID_ENUM);
            return null;
        }

        var isColor = buffer == COLOR;
        if (drawbuffer < 0 || (isColor ? drawbuffer >= WebGLLimits.MaxDrawBuffers : drawbuffer != 0))
        {
            SynthesizeError(INVALID_VALUE);
            return null;
        }

        var needed = isColor ? 4 : 1;
        if (srcOffset > (ulong)length || (ulong)length - srcOffset < (ulong)needed)
        {
            SynthesizeError(INVALID_VALUE);
            return null;
        }

        return GetDrawTarget();
    }

    // ---- Queries

    /// <summary>Creates a query (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.12).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.12"/>
    [IdlMember("createQuery", WebGLSpecs.WebGL2 + "#3.7.12")]
    public WebGLQuery CreateQuery() => new(this) { IsDeleted = IsContextLost() };

    /// <summary>Deletes a query (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.12).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.12"/>
    [IdlMember("deleteQuery", WebGLSpecs.WebGL2 + "#3.7.12")]
    public void DeleteQuery(WebGLQuery? query)
    {
        if (!Begin() || !ValidateObject(query, allowDeleted: true) || query is null)
            return;

        query.IsDeleted = true;
        foreach (var (target, active) in _activeQueries)
        {
            if (active == query)
            {
                _activeQueries.Remove(target);
                break;
            }
        }
    }

    /// <summary>Returns whether a value is a live query of the context (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.12).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.12"/>
    [IdlMember("isQuery", WebGLSpecs.WebGL2 + "#3.7.12")]
    public bool IsQuery(WebGLQuery? query) => IsLive(query);

    private static bool IsQueryTarget(uint target) => target is ANY_SAMPLES_PASSED or ANY_SAMPLES_PASSED_CONSERVATIVE or TRANSFORM_FEEDBACK_PRIMITIVES_WRITTEN;

    private static uint GetQuerySlot(uint target) => target == ANY_SAMPLES_PASSED_CONSERVATIVE ? ANY_SAMPLES_PASSED : target;

    /// <summary>Starts a query (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.12).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.12"/>
    [IdlMember("beginQuery", WebGLSpecs.WebGL2 + "#3.7.12")]
    public void BeginQuery(uint target, WebGLQuery query)
    {
        if (!Begin() || !ValidateObject(query))
            return;

        if (!IsQueryTarget(target))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (_activeQueries.ContainsKey(GetQuerySlot(target)) || _activeQueries.ContainsValue(query) || (query.Target != 0 && query.Target != target))
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        query.Target = target;
        query.WasBound = true;
        query.ResultAvailable = false;
        query.Result = 0;
        _activeQueries[GetQuerySlot(target)] = query;
        if (target != TRANSFORM_FEEDBACK_PRIMITIVES_WRITTEN)
        {
            SamplesPassed = 0;
        }
        else
        {
            PrimitivesWritten = 0;
        }
    }

    /// <summary>Ends a query: its result is available in a later task (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.12).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.12"/>
    [IdlMember("endQuery", WebGLSpecs.WebGL2 + "#3.7.12")]
    public void EndQuery(uint target)
    {
        if (!Begin())
            return;

        if (!IsQueryTarget(target))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (!_activeQueries.Remove(GetQuerySlot(target), out var query) || query.Target != target)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        query.Result = target == TRANSFORM_FEEDBACK_PRIMITIVES_WRITTEN ? PrimitivesWritten : SamplesPassed > 0 ? 1 : 0;
        QueueDeferredTask(() => query.ResultAvailable = true);
    }

    /// <summary>Returns the active query of a target (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.12).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.12"/>
    [IdlMember("getQuery", WebGLSpecs.WebGL2 + "#3.7.12")]
    public WebGLQuery? GetQuery(uint target, uint pname)
    {
        if (IsContextLost())
            return null;

        if (!IsQueryTarget(target) || pname != CURRENT_QUERY)
        {
            SynthesizeError(INVALID_ENUM);
            return null;
        }

        return _activeQueries.TryGetValue(GetQuerySlot(target), out var query) && query.Target == target ? query : null;
    }

    /// <summary>Returns the result of a query, or whether it is available (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.12).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.12"/>
    [IdlMember("getQueryParameter", WebGLSpecs.WebGL2 + "#3.7.12")]
    public object? GetQueryParameter(WebGLQuery query, uint pname)
    {
        if (IsContextLost() || !ValidateObject(query))
            return null;

        if (query.Target == 0 || _activeQueries.ContainsValue(query))
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        switch (pname)
        {
            case QUERY_RESULT:
                return query.ResultAvailable ? query.Target == TRANSFORM_FEEDBACK_PRIMITIVES_WRITTEN ? (object)(uint)query.Result : query.Result != 0 : (object)(query.Target == TRANSFORM_FEEDBACK_PRIMITIVES_WRITTEN ? 0u : false);
            case QUERY_RESULT_AVAILABLE:
                return query.ResultAvailable;
            default:
                SynthesizeError(INVALID_ENUM);
                return null;
        }
    }

    // ---- Samplers

    /// <summary>Creates a sampler (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.13).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.13"/>
    [IdlMember("createSampler", WebGLSpecs.WebGL2 + "#3.7.13")]
    public WebGLSampler CreateSampler() => new(this) { IsDeleted = IsContextLost(), WasBound = true };

    /// <summary>Deletes a sampler: it is unbound from the texture units (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.13).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.13"/>
    [IdlMember("deleteSampler", WebGLSpecs.WebGL2 + "#3.7.13")]
    public void DeleteSampler(WebGLSampler? sampler)
    {
        if (!Begin() || !ValidateObject(sampler, allowDeleted: true) || sampler is null)
            return;

        sampler.IsDeleted = true;
        for (var i = 0; i < SamplerUnits.Length; i++)
        {
            if (SamplerUnits[i] == sampler)
            {
                SamplerUnits[i] = null;
            }
        }
    }

    /// <summary>Returns whether a value is a live sampler of the context (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.13).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.13"/>
    [IdlMember("isSampler", WebGLSpecs.WebGL2 + "#3.7.13")]
    public bool IsSampler(WebGLSampler? sampler) => IsLive(sampler);

    /// <summary>Binds a sampler to a texture unit (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.13).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.13"/>
    [IdlMember("bindSampler", WebGLSpecs.WebGL2 + "#3.7.13")]
    public void BindSampler(uint unit, WebGLSampler? sampler)
    {
        if (!Begin() || !ValidateObject(sampler))
            return;

        if (unit >= WebGLLimits.MaxCombinedTextureImageUnits)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        SamplerUnits[unit] = sampler;
    }

    /// <summary>Sets an integer parameter of a sampler (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.13).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.13"/>
    [IdlMember("samplerParameteri", WebGLSpecs.WebGL2 + "#3.7.13")]
    public void SamplerParameteri(WebGLSampler sampler, uint pname, int param)
    {
        if (Begin() && ValidateObject(sampler))
        {
            SetSamplerParameter(sampler.Parameters, pname, param, isTexture: false);
        }
    }

    /// <summary>Sets a float parameter of a sampler (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.13).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.13"/>
    [IdlMember("samplerParameterf", WebGLSpecs.WebGL2 + "#3.7.13")]
    public void SamplerParameterf(WebGLSampler sampler, uint pname, float param)
    {
        if (Begin() && ValidateObject(sampler))
        {
            SetSamplerParameter(sampler.Parameters, pname, param, isTexture: false);
        }
    }

    /// <summary>Returns a parameter of a sampler (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.13).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.13"/>
    [IdlMember("getSamplerParameter", WebGLSpecs.WebGL2 + "#3.7.13")]
    public object? GetSamplerParameter(WebGLSampler sampler, uint pname)
    {
        if (IsContextLost() || !ValidateObject(sampler))
            return null;

        return GetSamplerParameterValue(sampler.Parameters, pname);
    }

    // ---- Sync objects

    /// <summary>Creates a fence: it is signaled in a later task (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.14).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.14"/>
    [IdlMember("fenceSync", WebGLSpecs.WebGL2 + "#3.7.14")]
    public WebGLSync? FenceSync(uint condition, uint flags)
    {
        if (!Begin())
            return null;

        if (condition != SYNC_GPU_COMMANDS_COMPLETE)
        {
            SynthesizeError(INVALID_ENUM);
            return null;
        }

        if (flags != 0)
        {
            SynthesizeError(INVALID_VALUE);
            return null;
        }

        var sync = new WebGLSync(this) { WasBound = true };
        QueueDeferredTask(() => sync.Signaled = true);
        return sync;
    }

    /// <summary>Returns whether a value is a live sync object of the context (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.14).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.14"/>
    [IdlMember("isSync", WebGLSpecs.WebGL2 + "#3.7.14")]
    public bool IsSync(WebGLSync? sync) => IsLive(sync);

    /// <summary>Deletes a sync object (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.14).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.14"/>
    [IdlMember("deleteSync", WebGLSpecs.WebGL2 + "#3.7.14")]
    public void DeleteSync(WebGLSync? sync)
    {
        if (Begin() && ValidateObject(sync, allowDeleted: true) && sync is not null)
        {
            sync.IsDeleted = true;
        }
    }

    /// <summary>Returns whether a sync object is signaled; the timeout is not waited (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.14).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.14"/>
    [IdlMember("clientWaitSync", WebGLSpecs.WebGL2 + "#3.7.14")]
    public uint ClientWaitSync(WebGLSync sync, uint flags, ulong timeout)
    {
        if (IsContextLost())
            return WAIT_FAILED;

        if (!ValidateObject(sync))
            return WAIT_FAILED;

        if ((flags & ~SYNC_FLUSH_COMMANDS_BIT) != 0 || timeout > 0)
        {
            SynthesizeError(INVALID_VALUE);
            return WAIT_FAILED;
        }

        return sync.Signaled ? ALREADY_SIGNALED : TIMEOUT_EXPIRED;
    }

    /// <summary>Waits a sync object on the server: nothing to do (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.14).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.14"/>
    [IdlMember("waitSync", WebGLSpecs.WebGL2 + "#3.7.14")]
    public void WaitSync(WebGLSync sync, uint flags, long timeout)
    {
        if (!Begin() || !ValidateObject(sync))
            return;

        if (flags != 0 || timeout != -1)
        {
            SynthesizeError(INVALID_VALUE);
        }
    }

    /// <summary>Returns a parameter of a sync object (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.14).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.14"/>
    [IdlMember("getSyncParameter", WebGLSpecs.WebGL2 + "#3.7.14")]
    public object? GetSyncParameter(WebGLSync sync, uint pname)
    {
        if (IsContextLost() || !ValidateObject(sync))
            return null;

        switch (pname)
        {
            case OBJECT_TYPE: return SYNC_FENCE;
            case SYNC_STATUS: return sync.Signaled ? SIGNALED : UNSIGNALED;
            case SYNC_CONDITION: return SYNC_GPU_COMMANDS_COMPLETE;
            case SYNC_FLAGS: return 0u;
            default:
                SynthesizeError(INVALID_ENUM);
                return null;
        }
    }

    // ---- Vertex array objects

    /// <summary>Creates a vertex array object (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.17).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.17"/>
    [IdlMember("createVertexArray", WebGLSpecs.WebGL2 + "#3.7.17")]
    public WebGLVertexArrayObject CreateVertexArray() => new(this) { IsDeleted = IsContextLost() };

    /// <summary>Deletes a vertex array object (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.17).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.17"/>
    [IdlMember("deleteVertexArray", WebGLSpecs.WebGL2 + "#3.7.17")]
    public void DeleteVertexArray(WebGLVertexArrayObject? vertexArray) => DeleteVertexArrayCore(vertexArray);

    /// <summary>Returns whether a value is a live vertex array object of the context (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.17).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.17"/>
    [IdlMember("isVertexArray", WebGLSpecs.WebGL2 + "#3.7.17")]
    public bool IsVertexArray(WebGLVertexArrayObject? vertexArray) => IsVertexArrayCore(vertexArray);

    /// <summary>Binds a vertex array object; null binds the default one (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.17).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.17"/>
    [IdlMember("bindVertexArray", WebGLSpecs.WebGL2 + "#3.7.17")]
    public void BindVertexArray(WebGLVertexArrayObject? array) => BindVertexArrayCore(array);

    /// <summary>Queues a task of the context (the results of the queries, the fences): it runs after the current task.</summary>
    private void QueueDeferredTask(Action action)
    {
        if (Global is { } global)
        {
            global.QueueGlobalTask(action);
        }
        else
        {
            action();
        }
    }
}
