using System.Buffers.Binary;
using System.Numerics;
using Meziantou.Framework.WebPlatform.Scripting;
using static Meziantou.Framework.WebPlatform.Dom.WebGLConstants;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The images a draw or a clear writes: the color images of the draw buffers, the depth and the stencil images.</summary>
internal sealed class WebGLRenderTarget
{
    public required (WebGLImage Image, int Z)?[] Colors { get; init; }

    public (WebGLImage Image, int Z)? Depth { get; init; }

    public (WebGLImage Image, int Z)? Stencil { get; init; }

    public required int Width { get; init; }

    public required int Height { get; init; }

    public required bool IsDefault { get; init; }
}

/// <summary>The color image of the read framebuffer.</summary>
internal readonly record struct WebGLReadSource(WebGLImage Image, int Z, WebGLAttachment? Attachment)
{
    public WebGLFormat Format => Image.Format;
}

// The framebuffers: their attachments and completeness, the clears and the reads of their pixels
public abstract partial class WebGLRenderingContextBase
{
    private bool IsColorAttachment(uint attachment)
    {
        var max = IsWebGL2 || _extensions.Enabled.Contains("WEBGL_draw_buffers") ? WebGLLimits.MaxColorAttachments : 1;
        return attachment >= COLOR_ATTACHMENT0 && attachment < COLOR_ATTACHMENT0 + max;
    }

    private bool IsValidAttachment(uint attachment) => IsColorAttachment(attachment) || attachment is DEPTH_ATTACHMENT or STENCIL_ATTACHMENT or DEPTH_STENCIL_ATTACHMENT;

    /// <summary>Returns the framebuffer bound to a target of <c>framebuffer*</c>, with the errors (the drawing buffer cannot be changed).</summary>
    private protected WebGLFramebuffer? GetFramebufferTarget(uint target, bool allowDefault = false)
    {
        if (target is not FRAMEBUFFER && !(IsWebGL2 && target is DRAW_FRAMEBUFFER or READ_FRAMEBUFFER))
        {
            SynthesizeError(INVALID_ENUM);
            return null;
        }

        var framebuffer = target == READ_FRAMEBUFFER ? ReadFramebufferBinding : DrawFramebufferBinding;
        if (framebuffer is null && !allowDefault)
        {
            SynthesizeError(INVALID_OPERATION);
        }

        return framebuffer;
    }

    /// <summary>Sets an attachment of a framebuffer; a DEPTH_STENCIL_ATTACHMENT of WebGL 2 sets the depth and the stencil attachments.</summary>
    private protected void SetAttachment(WebGLFramebuffer framebuffer, uint attachment, WebGLAttachment? value)
    {
        if (attachment == DEPTH_STENCIL_ATTACHMENT && IsWebGL2)
        {
            SetAttachment(framebuffer, DEPTH_ATTACHMENT, value);
            SetAttachment(framebuffer, STENCIL_ATTACHMENT, value);
            return;
        }

        framebuffer.Attachments.Remove(attachment, out var previous);
        if (value is not null)
        {
            framebuffer.Attachments.Add(attachment, value);
            value.Object.AttachmentCount++;
        }

        ReleaseAttachment(previous);
    }

    /// <summary>Releases the images of a deleted texture or renderbuffer when the attachment of a framebuffer that is removed was the last one that references it.</summary>
    private void ReleaseAttachment(WebGLAttachment? attachment)
    {
        if (attachment is null)
            return;

        attachment.Object.AttachmentCount--;
        ReleaseImagesOfUnusedObject(attachment.Object);
    }

    /// <summary>Attaches a renderbuffer to the bound framebuffer (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.6).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.6"/>
    [IdlMember("framebufferRenderbuffer", WebGLSpecs.WebGL1 + "#5.14.6")]
    public void FramebufferRenderbuffer(uint target, uint attachment, uint renderbuffertarget, WebGLRenderbuffer? renderbuffer)
    {
        if (!Begin() || !ValidateObject(renderbuffer))
            return;

        if (GetFramebufferTarget(target) is not { } framebuffer)
            return;

        if (!IsValidAttachment(attachment) || renderbuffertarget != RENDERBUFFER)
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        SetAttachment(framebuffer, attachment, renderbuffer is null ? null : new WebGLAttachment(renderbuffer, null, 0, 0, 0));
    }

    /// <summary>Attaches a level of a 2D texture or of a face of a cube map to the bound framebuffer (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.6).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.6"/>
    [IdlMember("framebufferTexture2D", WebGLSpecs.WebGL1 + "#5.14.6")]
    public void FramebufferTexture2D(uint target, uint attachment, uint textarget, WebGLTexture? texture, int level)
    {
        if (!Begin() || !ValidateObject(texture))
            return;

        if (GetFramebufferTarget(target) is not { } framebuffer)
            return;

        if (!IsValidAttachment(attachment) || (textarget != TEXTURE_2D && !IsCubeFace(textarget)))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (texture is not null)
        {
            if ((texture.Target == TEXTURE_2D) != (textarget == TEXTURE_2D) || (texture.Target != TEXTURE_2D && texture.Target != TEXTURE_CUBE_MAP))
            {
                SynthesizeError(INVALID_OPERATION);
                return;
            }

            if (level < 0 || level > BitOperations.Log2((uint)GetMaxTextureSize(textarget)) || (!IsWebGL2 && level != 0))
            {
                SynthesizeError(INVALID_VALUE);
                return;
            }
        }

        SetAttachment(framebuffer, attachment, texture is null ? null : new WebGLAttachment(null, texture, textarget, level, 0));
    }

    /// <summary>Returns the completeness status of the bound framebuffer (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.6).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.6"/>
    [IdlMember("checkFramebufferStatus", WebGLSpecs.WebGL1 + "#5.14.6")]
    public uint CheckFramebufferStatus(uint target)
    {
        if (_contextLost)
            return FRAMEBUFFER_UNSUPPORTED;

        if (target is not FRAMEBUFFER && !(IsWebGL2 && target is DRAW_FRAMEBUFFER or READ_FRAMEBUFFER))
        {
            SynthesizeError(INVALID_ENUM);
            return 0;
        }

        var framebuffer = target == READ_FRAMEBUFFER ? ReadFramebufferBinding : DrawFramebufferBinding;
        return framebuffer is null ? FRAMEBUFFER_COMPLETE : GetFramebufferStatus(framebuffer);
    }

    /// <summary>
    /// The completeness of a framebuffer (https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf, 4.4.4, and the rules
    /// of WebGL: https://registry.khronos.org/webgl/specs/latest/1.0/#6.6).
    /// </summary>
    internal uint GetFramebufferStatus(WebGLFramebuffer framebuffer)
    {
        if (framebuffer.Attachments.Count == 0)
            return FRAMEBUFFER_INCOMPLETE_MISSING_ATTACHMENT;

        (int Width, int Height)? size = null;
        int? samples = null;
        foreach (var (point, attachment) in framebuffer.Attachments)
        {
            var image = attachment.Image;
            if (image is null || image.Width == 0 || image.Height == 0)
                return FRAMEBUFFER_INCOMPLETE_ATTACHMENT;

            var format = image.Format;
            var valid = point switch
            {
                DEPTH_ATTACHMENT => format.HasDepth && (IsWebGL2 || !format.HasStencil),
                STENCIL_ATTACHMENT => format.HasStencil && (IsWebGL2 || !format.HasDepth),
                DEPTH_STENCIL_ATTACHMENT => format.HasDepth && format.HasStencil,
                _ => !format.IsDepthOrStencil && !format.IsCompressed && (format.ColorRenderable || (format.FloatRenderable && (format.ColorBits[0] == 16 || format.InternalFormat is R11F_G11F_B10F ? _extensions.ColorBufferHalfFloat || _extensions.ColorBufferFloat : _extensions.ColorBufferFloat)))
                    && (IsWebGL2 || format.InternalFormat is not (LUMINANCE or LUMINANCE_ALPHA or ALPHA)),
            };

            if (!valid)
                return FRAMEBUFFER_INCOMPLETE_ATTACHMENT;

            if (attachment.Texture?.Target is TEXTURE_3D or TEXTURE_2D_ARRAY && attachment.Layer >= image.Depth)
                return FRAMEBUFFER_INCOMPLETE_ATTACHMENT;

            // WebGL 1: the attachments have the same size; WebGL 2 draws in their intersection
            if (!IsWebGL2 && size is { } previous && previous != (image.Width, image.Height))
                return FRAMEBUFFER_INCOMPLETE_DIMENSIONS;

            size ??= (image.Width, image.Height);
            var attachmentSamples = attachment.Renderbuffer?.Samples ?? 0;
            if (samples is { } previousSamples && previousSamples != attachmentSamples)
                return FRAMEBUFFER_INCOMPLETE_MULTISAMPLE;

            samples = attachmentSamples;
        }

        // WebGL 1: a depth and a depth-stencil attachment cannot be combined; WebGL 2: the depth and the stencil attachments are the same image
        var hasDepth = framebuffer.Attachments.TryGetValue(DEPTH_ATTACHMENT, out var depth);
        var hasStencil = framebuffer.Attachments.TryGetValue(STENCIL_ATTACHMENT, out var stencil);
        var hasDepthStencil = framebuffer.Attachments.ContainsKey(DEPTH_STENCIL_ATTACHMENT);
        if (!IsWebGL2 && ((hasDepth && hasStencil) || (hasDepthStencil && (hasDepth || hasStencil))))
            return FRAMEBUFFER_UNSUPPORTED;

        if (IsWebGL2 && hasDepth && hasStencil && depth!.Object != stencil!.Object)
            return FRAMEBUFFER_UNSUPPORTED;

        return FRAMEBUFFER_COMPLETE;
    }

    /// <summary>Returns a parameter of an attachment of the bound framebuffer (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.6).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.6"/>
    [IdlMember("getFramebufferAttachmentParameter", WebGLSpecs.WebGL1 + "#5.14.6")]
    public object? GetFramebufferAttachmentParameter(uint target, uint attachment, uint pname)
    {
        if (_contextLost)
            return null;

        var framebuffer = GetFramebufferTarget(target, allowDefault: IsWebGL2);
        if (framebuffer is null)
        {
            if (!IsWebGL2 || (target is not (FRAMEBUFFER or DRAW_FRAMEBUFFER or READ_FRAMEBUFFER)))
                return null;

            // The drawing buffer (WebGL 2): BACK, DEPTH and STENCIL
            if (attachment is not (BACK or DEPTH or STENCIL))
            {
                SynthesizeError(INVALID_ENUM);
                return null;
            }

            var defaultImage = attachment switch { BACK => DrawingBuffer.Color, DEPTH => DrawingBuffer.Depth, _ => DrawingBuffer.Stencil };
            if (pname == FRAMEBUFFER_ATTACHMENT_OBJECT_TYPE)
                return defaultImage is null ? NONE : FRAMEBUFFER_DEFAULT;

            if (defaultImage is null)
            {
                SynthesizeError(INVALID_OPERATION);
                return null;
            }

            return GetAttachmentImageParameter(defaultImage, pname);
        }

        if (!IsValidAttachment(attachment))
        {
            SynthesizeError(INVALID_ENUM);
            return null;
        }

        var key = attachment == DEPTH_STENCIL_ATTACHMENT && IsWebGL2 ? DEPTH_ATTACHMENT : attachment;
        if (!framebuffer.Attachments.TryGetValue(key, out var value))
        {
            if (pname == FRAMEBUFFER_ATTACHMENT_OBJECT_TYPE)
                return NONE;

            if (pname == FRAMEBUFFER_ATTACHMENT_OBJECT_NAME)
                return null;

            SynthesizeError(IsWebGL2 ? INVALID_OPERATION : INVALID_ENUM);
            return null;
        }

        switch (pname)
        {
            case FRAMEBUFFER_ATTACHMENT_OBJECT_TYPE:
                return value.Renderbuffer is null ? TEXTURE : RENDERBUFFER;
            case FRAMEBUFFER_ATTACHMENT_OBJECT_NAME:
                return value.Object;
            case FRAMEBUFFER_ATTACHMENT_TEXTURE_LEVEL when value.Texture is not null:
                return value.Level;
            case FRAMEBUFFER_ATTACHMENT_TEXTURE_CUBE_MAP_FACE when value.Texture is not null:
                return IsCubeFace(value.TextureTarget) ? value.TextureTarget : 0u;
            case FRAMEBUFFER_ATTACHMENT_TEXTURE_LAYER when IsWebGL2 && value.Texture is not null:
                return value.Layer;
        }

        if (IsWebGL2 && value.Image is { } image)
        {
            if (attachment == DEPTH_STENCIL_ATTACHMENT && pname == FRAMEBUFFER_ATTACHMENT_COMPONENT_TYPE)
            {
                SynthesizeError(INVALID_OPERATION);
                return null;
            }

            return GetAttachmentImageParameter(image, pname);
        }

        SynthesizeError(INVALID_ENUM);
        return null;
    }

    private object? GetAttachmentImageParameter(WebGLImage image, uint pname)
    {
        var format = image.Format;
        switch (pname)
        {
            case FRAMEBUFFER_ATTACHMENT_RED_SIZE: return format.IsDepthOrStencil ? 0 : format.ColorBits[0];
            case FRAMEBUFFER_ATTACHMENT_GREEN_SIZE: return format.IsDepthOrStencil ? 0 : format.ColorBits[1];
            case FRAMEBUFFER_ATTACHMENT_BLUE_SIZE: return format.IsDepthOrStencil ? 0 : format.ColorBits[2];
            case FRAMEBUFFER_ATTACHMENT_ALPHA_SIZE: return format.IsDepthOrStencil ? 0 : format.ColorBits[3];
            case FRAMEBUFFER_ATTACHMENT_DEPTH_SIZE: return format.DepthBits;
            case FRAMEBUFFER_ATTACHMENT_STENCIL_SIZE: return format.StencilBits;
            case FRAMEBUFFER_ATTACHMENT_COMPONENT_TYPE:
                return format.Kind switch
                {
                    WebGLComponentKind.Float => FLOAT,
                    WebGLComponentKind.Int => INT,
                    WebGLComponentKind.UnsignedInt => UNSIGNED_INT,
                    WebGLComponentKind.SignedNormalized => SIGNED_NORMALIZED,
                    _ => UNSIGNED_NORMALIZED,
                };
            case FRAMEBUFFER_ATTACHMENT_COLOR_ENCODING:
                return format.IsSrgb ? SRGB : LINEAR;
            default:
                SynthesizeError(INVALID_ENUM);
                return null;
        }
    }

    /// <summary>Returns the images the draws write, or null with an <c>INVALID_FRAMEBUFFER_OPERATION</c> when the draw framebuffer is not complete.</summary>
    internal WebGLRenderTarget? GetDrawTarget()
    {
        if (DrawFramebufferBinding is not { } framebuffer)
        {
            var drawBuffer = DefaultDrawBuffer == NONE ? null : ((WebGLImage, int)?)(DrawingBuffer.Color, 0);
            return new WebGLRenderTarget
            {
                Colors = [drawBuffer],
                Depth = DrawingBuffer.Depth is { } depthImage ? (depthImage, 0) : null,
                Stencil = DrawingBuffer.Stencil is { } stencilImage ? (stencilImage, 0) : null,
                Width = DrawingBuffer.Width,
                Height = DrawingBuffer.Height,
                IsDefault = true,
            };
        }

        if (GetFramebufferStatus(framebuffer) != FRAMEBUFFER_COMPLETE)
        {
            SynthesizeError(INVALID_FRAMEBUFFER_OPERATION);
            return null;
        }

        var colors = new (WebGLImage Image, int Z)?[framebuffer.DrawBuffers.Length];
        var width = int.MaxValue;
        var height = int.MaxValue;
        for (var i = 0; i < colors.Length; i++)
        {
            if (framebuffer.DrawBuffers[i] != NONE && framebuffer.Attachments.TryGetValue(framebuffer.DrawBuffers[i], out var attachment) && attachment.Image is { } image)
            {
                colors[i] = (image, attachment.Z);
            }
        }

        foreach (var attachment in framebuffer.Attachments.Values)
        {
            if (attachment.Image is { } image)
            {
                width = Math.Min(width, image.Width);
                height = Math.Min(height, image.Height);
            }
        }

        (WebGLImage, int)? GetImage(uint point, bool depth)
        {
            if (framebuffer.Attachments.TryGetValue(point, out var a) && a.Image is { } image)
                return (image, a.Z);

            if (!IsWebGL2 && framebuffer.Attachments.TryGetValue(DEPTH_STENCIL_ATTACHMENT, out a) && a.Image is { } depthStencil)
                return (depthStencil, 0);

            _ = depth;
            return null;
        }

        return new WebGLRenderTarget
        {
            Colors = colors,
            Depth = GetImage(DEPTH_ATTACHMENT, depth: true),
            Stencil = GetImage(STENCIL_ATTACHMENT, depth: false),
            Width = width,
            Height = height,
            IsDefault = false,
        };
    }

    /// <summary>The draw buffer of the drawing buffer: <c>BACK</c> or <c>NONE</c> (<c>drawBuffers</c>).</summary>
    internal uint DefaultDrawBuffer { get; private protected set; } = BACK;

    /// <summary>The read buffer of the drawing buffer: <c>BACK</c> or <c>NONE</c> (<c>readBuffer</c>).</summary>
    internal uint DefaultReadBuffer { get; private protected set; } = BACK;

    /// <summary>
    /// Returns the color image of the read framebuffer, or false with an error: an <c>INVALID_FRAMEBUFFER_OPERATION</c> when the
    /// framebuffer is not complete, an <c>INVALID_OPERATION</c> when it has no read color buffer.
    /// </summary>
    internal bool TryGetReadSource(out WebGLReadSource source)
    {
        source = default;
        if (ReadFramebufferBinding is not { } framebuffer)
        {
            if (DefaultReadBuffer == NONE)
            {
                SynthesizeError(INVALID_OPERATION);
                return false;
            }

            source = new WebGLReadSource(DrawingBuffer.Color, 0, null);
            return true;
        }

        if (GetFramebufferStatus(framebuffer) != FRAMEBUFFER_COMPLETE)
        {
            SynthesizeError(INVALID_FRAMEBUFFER_OPERATION);
            return false;
        }

        if (framebuffer.ReadBuffer == NONE || !framebuffer.Attachments.TryGetValue(framebuffer.ReadBuffer, out var attachment) || attachment.Image is not { } image)
        {
            SynthesizeError(INVALID_OPERATION);
            return false;
        }

        source = new WebGLReadSource(image, attachment.Z, attachment);
        return true;
    }

    private static WebGLTexture? GetAttachedTexture(WebGLReadSource source) => source.Attachment?.Texture;

    /// <summary>
    /// Copies a rectangle of the read framebuffer into an image, with the components of its format; the pixels outside the
    /// framebuffer are transparent black. The source and the destination have the same encoding: the stored values are copied.
    /// </summary>
    private protected static void CopyFromReadSource(WebGLReadSource source, WebGLImage destination, int x, int y, int xoffset, int yoffset, int zoffset, int width, int height)
    {
        var image = source.Image;
        for (var row = 0; row < height; row++)
        {
            for (var column = 0; column < width; column++)
            {
                var sx = x + column;
                var sy = y + row;
                var inside = sx >= 0 && sy >= 0 && sx < image.Width && sy < image.Height;
                if (destination.Format.IsInteger)
                {
                    var (r, g, b, a) = inside ? image.GetInteger(sx, sy, source.Z) : (0, 0, 0, 0);
                    destination.SetInteger(xoffset + column, yoffset + row, zoffset, r, g, b, a);
                }
                else
                {
                    var color = inside ? image.GetColor(sx, sy, source.Z) : Vector4.Zero;
                    destination.SetColor(xoffset + column, yoffset + row, zoffset, ApplyFormat(color, destination.Format.Format));
                }
            }
        }
    }

    // ---- Clears

    /// <summary>Clears the buffers of the draw framebuffer in the scissor box (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.11).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.11"/>
    [IdlMember("clear", WebGLSpecs.WebGL1 + "#5.14.11")]
    public void Clear(uint mask)
    {
        if (!Begin())
            return;

        if ((mask & ~(COLOR_BUFFER_BIT | DEPTH_BUFFER_BIT | STENCIL_BUFFER_BIT)) != 0)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (GetDrawTarget() is not { } target)
            return;

        if ((mask & COLOR_BUFFER_BIT) != 0)
        {
            // https://registry.khronos.org/webgl/specs/latest/2.0/#5.21: an integer color buffer cannot be cleared by clear()
            foreach (var color in target.Colors)
            {
                if (color is { Image.Format.IsInteger: true })
                {
                    SynthesizeError(INVALID_OPERATION);
                    return;
                }
            }

            for (var i = 0; i < target.Colors.Length; i++)
            {
                ClearColorBuffer(target, i, ClearColorValue, null);
            }
        }

        if ((mask & DEPTH_BUFFER_BIT) != 0)
        {
            ClearDepthBuffer(target, ClearDepthValue);
        }

        if ((mask & STENCIL_BUFFER_BIT) != 0)
        {
            ClearStencilBuffer(target, ClearStencilValue);
        }

        OnDrawingBufferChanged(target.IsDefault);
    }

    /// <summary>Returns the rectangle a clear writes: the scissor box when the scissor test is enabled, in the target.</summary>
    private (int X0, int Y0, int X1, int Y1) GetClearRectangle(WebGLRenderTarget target)
    {
        var (x0, y0, x1, y1) = (0, 0, target.Width, target.Height);
        if (IsCapabilityEnabled(SCISSOR_TEST))
        {
            x0 = Math.Max(x0, Scissor.X);
            y0 = Math.Max(y0, Scissor.Y);
            x1 = (int)Math.Min(x1, (long)Scissor.X + Scissor.Width);
            y1 = (int)Math.Min(y1, (long)Scissor.Y + Scissor.Height);
        }

        return (x0, y0, x1, y1);
    }

    /// <summary>Clears a draw buffer with a color (or integer components), with the color mask.</summary>
    private protected void ClearColorBuffer(WebGLRenderTarget target, int drawBuffer, Vector4 color, (int R, int G, int B, int A)? integer)
    {
        if (drawBuffer >= target.Colors.Length || target.Colors[drawBuffer] is not var (image, z))
            return;

        var (x0, y0, x1, y1) = GetClearRectangle(target);
        var mask = ColorWriteMask;
        color = image.Encode(color);
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                if (image.Format.IsInteger)
                {
                    var current = image.GetInteger(x, y, z);
                    var value = integer ?? ((int)color.X, (int)color.Y, (int)color.Z, (int)color.W);
                    image.SetInteger(x, y, z, mask[0] ? value.R : current.R, mask[1] ? value.G : current.G, mask[2] ? value.B : current.B, mask[3] ? value.A : current.A);
                }
                else
                {
                    var current = image.GetColor(x, y, z);
                    image.SetColor(x, y, z, new Vector4(mask[0] ? color.X : current.X, mask[1] ? color.Y : current.Y, mask[2] ? color.Z : current.Z, mask[3] ? color.W : current.W));
                }
            }
        }
    }

    private protected void ClearDepthBuffer(WebGLRenderTarget target, float depth)
    {
        if (!DepthWriteMask || target.Depth is not var (image, z))
            return;

        var (x0, y0, x1, y1) = GetClearRectangle(target);
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                image.SetDepth(x, y, z, depth);
            }
        }
    }

    private protected void ClearStencilBuffer(WebGLRenderTarget target, int stencil)
    {
        if (target.Stencil is not var (image, z))
            return;

        var mask = (byte)StencilWriteMaskFront;
        var (x0, y0, x1, y1) = GetClearRectangle(target);
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                var current = image.GetStencil(x, y, z);
                image.SetStencil(x, y, z, (byte)((current & ~mask) | (stencil & mask)));
            }
        }
    }

    // ---- Reads

    /// <summary>
    /// Reads a rectangle of the pixels of the read framebuffer into an <c>ArrayBufferView</c> (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.12):
    /// the pixels outside the framebuffer are not written.
    /// </summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.12"/>
    [IdlMember("readPixels", WebGLSpecs.WebGL1 + "#5.14.12")]
    public void ReadPixels(int x, int y, int width, int height, uint format, uint type, object? pixels)
    {
        if (Begin())
        {
            ReadPixelsToView(x, y, width, height, format, type, pixels, 0);
        }
    }

    /// <summary>Reads pixels into an <c>ArrayBufferView</c>: an <c>INVALID_OPERATION</c> when a pixel pack buffer is bound.</summary>
    private protected void ReadPixelsToView(int x, int y, int width, int height, uint format, uint type, object? pixels, long dstOffset)
    {
        if (PixelPackBufferBinding is not null)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        ReadPixelsCore(x, y, width, height, format, type, pixels, dstOffset);
    }

    /// <summary>The format and the type <c>readPixels</c> accepts besides <c>RGBA</c>/<c>UNSIGNED_BYTE</c> for a read buffer.</summary>
    private static (uint Format, uint Type) GetImplementationReadFormat(WebGLFormat format) => format.Kind switch
    {
        WebGLComponentKind.Float => (RGBA, FLOAT),
        WebGLComponentKind.Int => (RGBA_INTEGER, INT),
        WebGLComponentKind.UnsignedInt => (RGBA_INTEGER, UNSIGNED_INT),
        _ => (RGBA, UNSIGNED_BYTE),
    };

    private protected void ReadPixelsCore(int x, int y, int width, int height, uint format, uint type, object? pixels, long dstOffset)
    {
        if (pixels is null)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (!WebGLData.TryGetBytes(pixels, out var bytes, out var kind))
            throw new TypeErrorException("The pixels are not an ArrayBufferView");

        if (format is not (RGBA or RGB or ALPHA or RGBA_INTEGER or RED or RG or RED_INTEGER or RG_INTEGER or RGB_INTEGER) || (!IsWebGL2 && format is not (RGBA or RGB or ALPHA)) || !WebGLFormats.IsValidType(type, IsWebGL2, _extensions))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (width < 0 || height < 0)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (!TryGetReadSource(out var source))
            return;

        var readFormat = source.Format;
        var standard = readFormat.Kind switch
        {
            WebGLComponentKind.Int => (RGBA_INTEGER, INT),
            WebGLComponentKind.UnsignedInt => (RGBA_INTEGER, UNSIGNED_INT),
            WebGLComponentKind.Float => (RGBA, FLOAT),
            _ => (RGBA, UNSIGNED_BYTE),
        };
        if ((format, type) != standard && (format, type) != GetImplementationReadFormat(readFormat))
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        var expectedKind = WebGLFormats.GetArrayKind(type);
        if (pixels is JsBufferSource && kind != expectedKind && !(kind == JsBufferKind.Uint8ClampedArray && expectedKind == JsBufferKind.Uint8Array))
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        var elementSize = pixels is JsBufferSource ? JsBufferSource.GetElementSize(kind) : 1;
        var start = dstOffset * elementSize;
        var pixelSize = WebGLFormats.GetPixelSize(format, type);
        var rowLength = IsWebGL2 && PackRowLength > 0 ? PackRowLength : width;
        long rowStride = ((((long)rowLength * pixelSize) + PackAlignment - 1) / PackAlignment) * PackAlignment;
        var skip = (IsWebGL2 ? (PackSkipRows * rowStride) + ((long)PackSkipPixels * pixelSize) : 0) + start;
        if (width > 0 && height > 0 && skip + ((height - 1) * rowStride) + ((long)width * pixelSize) > bytes.Length)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        var data = bytes.Span;
        var image = source.Image;
        for (var row = 0; row < height; row++)
        {
            var sy = y + row;
            if (sy < 0 || sy >= image.Height)
                continue;

            for (var column = 0; column < width; column++)
            {
                var sx = x + column;
                if (sx < 0 || sx >= image.Width)
                    continue;

                var destination = data.Slice((int)(skip + (row * rowStride) + ((long)column * pixelSize)), pixelSize);
                var components = format switch { RED or RED_INTEGER or ALPHA => 1, RG or RG_INTEGER => 2, RGB or RGB_INTEGER => 3, _ => 4 };
                if (readFormat.IsInteger)
                {
                    var (r, g, b, a) = image.GetInteger(sx, sy, source.Z);
                    ReadOnlySpan<int> values = [r, g, b, a];
                    for (var i = 0; i < components; i++)
                    {
                        BinaryPrimitives.WriteInt32LittleEndian(destination[(i * 4)..], values[i]);
                    }
                }
                else
                {
                    var color = image.GetColor(sx, sy, source.Z);
                    ReadOnlySpan<float> values = format == ALPHA ? [color.W] : [color.X, color.Y, color.Z, color.W];
                    for (var i = 0; i < components; i++)
                    {
                        if (type == FLOAT)
                        {
                            BinaryPrimitives.WriteSingleLittleEndian(destination[(i * 4)..], values[i]);
                        }
                        else
                        {
                            destination[i] = WebGLDrawingBuffer.ToByte(values[i]);
                        }
                    }
                }
            }
        }
    }
}
