using Meziantou.Framework.WebPlatform.Scripting;
using static Meziantou.Framework.WebPlatform.Dom.WebGLConstants;

namespace Meziantou.Framework.WebPlatform.Dom;

// The objects of the context (buffers, framebuffers, renderbuffers, textures), their bindings and the data of the buffers
public abstract partial class WebGLRenderingContextBase
{
    internal WebGLBuffer? ArrayBufferBinding { get; private protected set; }

    internal WebGLBuffer? CopyReadBufferBinding { get; private protected set; }

    internal WebGLBuffer? CopyWriteBufferBinding { get; private protected set; }

    internal WebGLBuffer? PixelPackBufferBinding { get; private protected set; }

    internal WebGLBuffer? PixelUnpackBufferBinding { get; private protected set; }

    internal WebGLBuffer? TransformFeedbackBufferBinding { get; private protected set; }

    internal WebGLBuffer? UniformBufferBinding { get; private protected set; }

    internal WebGLIndexedBinding[] UniformBufferBindings { get; private set; }

    internal WebGLVertexArrayState DefaultVertexArray { get; private set; }

    internal WebGLVertexArrayState BoundVertexArray { get; private protected set; }

    internal WebGLObject? BoundVertexArrayObject { get; private protected set; }

    internal WebGLFramebuffer? DrawFramebufferBinding { get; private protected set; }

    internal WebGLFramebuffer? ReadFramebufferBinding { get; private protected set; }

    internal WebGLRenderbuffer? RenderbufferBinding { get; private set; }

    internal int ActiveTextureUnit { get; private set; }

    /// <summary>The textures bound to the units, by unit and target (<see cref="GetTargetIndex"/>).</summary>
    internal WebGLTexture?[][] TextureUnits { get; private set; }

    internal WebGLSampler?[] SamplerUnits { get; private set; }

    /// <summary>The index of a texture target in <see cref="TextureUnits"/>.</summary>
    internal static int GetTargetIndex(uint target) => target switch
    {
        TEXTURE_2D => 0,
        TEXTURE_CUBE_MAP => 1,
        TEXTURE_3D => 2,
        TEXTURE_2D_ARRAY => 3,
        _ => 4,
    };

    // ---- Buffers

    /// <summary>Creates a buffer (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.5).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.5"/>
    [IdlMember("createBuffer", WebGLSpecs.WebGL1 + "#5.14.5")]
    public WebGLBuffer CreateBuffer() => new(this) { IsDeleted = _contextLost };

    /// <summary>Returns whether a value is a buffer of the context that was bound and not deleted (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.5).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.5"/>
    [IdlMember("isBuffer", WebGLSpecs.WebGL1 + "#5.14.5")]
    public bool IsBuffer(WebGLBuffer? buffer) => IsLive(buffer);

    /// <summary>Returns the binding point of a buffer target, or false when the target is not valid.</summary>
    private bool TryGetBufferBinding(uint target, out Func<WebGLBuffer?> get, out Action<WebGLBuffer?> set)
    {
        switch (target)
        {
            case ARRAY_BUFFER:
                (get, set) = (() => ArrayBufferBinding, b => ArrayBufferBinding = b);
                return true;
            case ELEMENT_ARRAY_BUFFER:
                (get, set) = (() => BoundVertexArray.ElementArrayBuffer, b => BoundVertexArray.ElementArrayBuffer = b);
                return true;
            case COPY_READ_BUFFER when IsWebGL2:
                (get, set) = (() => CopyReadBufferBinding, b => CopyReadBufferBinding = b);
                return true;
            case COPY_WRITE_BUFFER when IsWebGL2:
                (get, set) = (() => CopyWriteBufferBinding, b => CopyWriteBufferBinding = b);
                return true;
            case PIXEL_PACK_BUFFER when IsWebGL2:
                (get, set) = (() => PixelPackBufferBinding, b => PixelPackBufferBinding = b);
                return true;
            case PIXEL_UNPACK_BUFFER when IsWebGL2:
                (get, set) = (() => PixelUnpackBufferBinding, b => PixelUnpackBufferBinding = b);
                return true;
            case TRANSFORM_FEEDBACK_BUFFER when IsWebGL2:
                (get, set) = (() => TransformFeedbackBufferBinding, b => TransformFeedbackBufferBinding = b);
                return true;
            case UNIFORM_BUFFER when IsWebGL2:
                (get, set) = (() => UniformBufferBinding, b => UniformBufferBinding = b);
                return true;
            default:
                (get, set) = (() => null, _ => { });
                return false;
        }
    }

    /// <summary>Returns the buffer bound to a target, or null with an error when the target is not valid.</summary>
    internal WebGLBuffer? GetBoundBuffer(uint target, out bool validTarget)
    {
        validTarget = TryGetBufferBinding(target, out var get, out _);
        return get();
    }

    /// <summary>
    /// Whether a buffer can be bound to a target (https://registry.khronos.org/webgl/specs/latest/2.0/#5.1): an element array
    /// buffer cannot be bound to another target, and another buffer cannot be bound as an element array buffer.
    /// </summary>
    internal bool ValidateBufferTarget(WebGLBuffer buffer, uint target)
    {
        if (buffer.InitialTarget == 0)
            return true;

        return (buffer.InitialTarget == ELEMENT_ARRAY_BUFFER) == (target == ELEMENT_ARRAY_BUFFER);
    }

    /// <summary>Binds a buffer to a target (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.5).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.5"/>
    [IdlMember("bindBuffer", WebGLSpecs.WebGL1 + "#5.14.5")]
    public void BindBuffer(uint target, WebGLBuffer? buffer)
    {
        if (!Begin() || !ValidateObject(buffer))
            return;

        if (!TryGetBufferBinding(target, out _, out var set))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (buffer is not null)
        {
            if (!ValidateBufferTarget(buffer, target))
            {
                SynthesizeError(INVALID_OPERATION);
                return;
            }

            if (buffer.InitialTarget == 0)
            {
                buffer.InitialTarget = target;
            }

            buffer.WasBound = true;
        }

        set(buffer);
    }

    /// <summary>Deletes a buffer: it is unbound from the binding points of the context (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.5).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.5"/>
    [IdlMember("deleteBuffer", WebGLSpecs.WebGL1 + "#5.14.5")]
    public void DeleteBuffer(WebGLBuffer? buffer)
    {
        if (!Begin() || buffer is null || !ValidateObject(buffer, allowDeleted: true) || buffer.IsDeleted)
            return;

        buffer.IsDeleted = true;
        foreach (var target in (ReadOnlySpan<uint>)[ARRAY_BUFFER, ELEMENT_ARRAY_BUFFER, COPY_READ_BUFFER, COPY_WRITE_BUFFER, PIXEL_PACK_BUFFER, PIXEL_UNPACK_BUFFER, TRANSFORM_FEEDBACK_BUFFER, UNIFORM_BUFFER])
        {
            if (TryGetBufferBinding(target, out var get, out var set) && get() == buffer)
            {
                set(null);
            }
        }

        foreach (var attribute in BoundVertexArray.Attributes)
        {
            if (attribute.Buffer == buffer)
            {
                attribute.Buffer = null;
            }
        }

        for (var i = 0; i < UniformBufferBindings.Length; i++)
        {
            if (UniformBufferBindings[i].Buffer == buffer)
            {
                UniformBufferBindings[i] = default;
            }
        }
    }

    /// <summary>Allocates the data of the bound buffer, initialized to zeros (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.5).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.5"/>
    [IdlMember("bufferData", WebGLSpecs.WebGL1 + "#5.14.5")]
    public void BufferData(uint target, long size, uint usage)
    {
        if (!Begin())
            return;

        if (size < 0)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (size > Array.MaxLength)
        {
            SynthesizeError(OUT_OF_MEMORY);
            return;
        }

        if (GetBufferDataTarget(target, usage) is { } buffer)
        {
            buffer.Data = AllocateBufferData(size);
        }
    }

    /// <summary>
    /// Sets the data of the bound buffer to a copy of a buffer source (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.5):
    /// an <c>ArrayBuffer</c> or a view, or a .NET array (e.g. a <see cref="float"/> array) or memory of bytes.
    /// </summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.5"/>
    [IdlMember("bufferData", WebGLSpecs.WebGL1 + "#5.14.5")]
    public void BufferData(uint target, object? data, uint usage)
    {
        if (!Begin())
            return;

        if (data is null)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (!WebGLData.TryGetBytes(data, out var bytes, out _))
            throw new TypeErrorException("The data is not a buffer source");

        SetBufferData(target, bytes.Span, usage);
    }

    private protected void SetBufferData(uint target, ReadOnlySpan<byte> data, uint usage)
    {
        if (GetBufferDataTarget(target, usage) is { } buffer)
        {
            var copy = AllocateBufferData(data.Length);
            data.CopyTo(copy);
            buffer.Data = copy;
        }
    }

    /// <summary>Returns the buffer whose data is replaced, after setting its usage, or null with an error.</summary>
    private WebGLBuffer? GetBufferDataTarget(uint target, uint usage)
    {
        if (!IsValidUsage(usage) || !TryGetBufferBinding(target, out var get, out _))
        {
            SynthesizeError(INVALID_ENUM);
            return null;
        }

        if (get() is not { } buffer)
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        buffer.Usage = usage;
        return buffer;
    }

    /// <summary>Allocates the data of a buffer, after the check of the memory limit of the script.</summary>
    private static byte[] AllocateBufferData(long size)
    {
        RunningScript.EnsureCanAllocate(size);
        return new byte[size];
    }

    private bool IsValidUsage(uint usage) => usage is STREAM_DRAW or STATIC_DRAW or DYNAMIC_DRAW || (IsWebGL2 && usage is STREAM_READ or STREAM_COPY or STATIC_READ or STATIC_COPY or DYNAMIC_READ or DYNAMIC_COPY);

    /// <summary>
    /// Writes a buffer source in the data of the bound buffer at an offset (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.5).
    /// A <c>NaN</c> offset is 0 (the conversion of a <see cref="long"/>).
    /// </summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.5"/>
    [IdlMember("bufferSubData", WebGLSpecs.WebGL1 + "#5.14.5")]
    public void BufferSubData(uint target, long offset, object data)
    {
        if (!Begin())
            return;

        if (!WebGLData.TryGetBytes(data, out var bytes, out _))
            throw new TypeErrorException("The data is not a buffer source");

        WriteBufferSubData(target, offset, bytes.Span);
    }

    private protected void WriteBufferSubData(uint target, long offset, ReadOnlySpan<byte> bytes)
    {
        if (!TryGetBufferBinding(target, out var get, out _))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (offset < 0)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (get() is not { } buffer)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        if (offset + bytes.Length > buffer.Data.Length)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        bytes.CopyTo(buffer.Data.AsSpan((int)offset));
    }

    /// <summary>Returns a parameter of the bound buffer: <c>BUFFER_SIZE</c> or <c>BUFFER_USAGE</c> (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.5).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.5"/>
    [IdlMember("getBufferParameter", WebGLSpecs.WebGL1 + "#5.14.5")]
    public object? GetBufferParameter(uint target, uint pname)
    {
        if (_contextLost)
            return null;

        if (!TryGetBufferBinding(target, out var get, out _) || pname is not (BUFFER_SIZE or BUFFER_USAGE))
        {
            SynthesizeError(INVALID_ENUM);
            return null;
        }

        if (get() is not { } buffer)
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        return pname == BUFFER_SIZE ? (object)buffer.Data.LongLength : buffer.Usage;
    }

    // ---- Framebuffers and renderbuffers

    /// <summary>Creates a framebuffer (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.6).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.6"/>
    [IdlMember("createFramebuffer", WebGLSpecs.WebGL1 + "#5.14.6")]
    public WebGLFramebuffer CreateFramebuffer() => new(this) { IsDeleted = _contextLost };

    /// <summary>Returns whether a value is a framebuffer of the context that was bound and not deleted (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.6).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.6"/>
    [IdlMember("isFramebuffer", WebGLSpecs.WebGL1 + "#5.14.6")]
    public bool IsFramebuffer(WebGLFramebuffer? framebuffer) => IsLive(framebuffer);

    /// <summary>Binds a framebuffer, or the drawing buffer when it is null (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.6).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.6"/>
    [IdlMember("bindFramebuffer", WebGLSpecs.WebGL1 + "#5.14.6")]
    public void BindFramebuffer(uint target, WebGLFramebuffer? framebuffer)
    {
        if (!Begin() || !ValidateObject(framebuffer))
            return;

        if (target is not FRAMEBUFFER && !(IsWebGL2 && target is DRAW_FRAMEBUFFER or READ_FRAMEBUFFER))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (framebuffer is not null)
        {
            framebuffer.WasBound = true;
        }

        if (target is FRAMEBUFFER or DRAW_FRAMEBUFFER)
        {
            DrawFramebufferBinding = framebuffer;
        }

        if (target is FRAMEBUFFER or READ_FRAMEBUFFER)
        {
            ReadFramebufferBinding = framebuffer;
        }
    }

    /// <summary>Deletes a framebuffer: the drawing buffer is bound instead when it is bound (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.6).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.6"/>
    [IdlMember("deleteFramebuffer", WebGLSpecs.WebGL1 + "#5.14.6")]
    public void DeleteFramebuffer(WebGLFramebuffer? framebuffer)
    {
        if (!Begin() || framebuffer is null || !ValidateObject(framebuffer, allowDeleted: true) || framebuffer.IsDeleted)
            return;

        framebuffer.IsDeleted = true;
        if (DrawFramebufferBinding == framebuffer)
        {
            DrawFramebufferBinding = null;
        }

        if (ReadFramebufferBinding == framebuffer)
        {
            ReadFramebufferBinding = null;
        }

        foreach (var attachment in framebuffer.Attachments.Values)
        {
            ReleaseAttachment(attachment);
        }

        framebuffer.Attachments.Clear();
    }

    /// <summary>Creates a renderbuffer (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.7).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.7"/>
    [IdlMember("createRenderbuffer", WebGLSpecs.WebGL1 + "#5.14.7")]
    public WebGLRenderbuffer CreateRenderbuffer() => new(this) { IsDeleted = _contextLost };

    /// <summary>Returns whether a value is a renderbuffer of the context that was bound and not deleted (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.7).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.7"/>
    [IdlMember("isRenderbuffer", WebGLSpecs.WebGL1 + "#5.14.7")]
    public bool IsRenderbuffer(WebGLRenderbuffer? renderbuffer) => IsLive(renderbuffer);

    /// <summary>Binds a renderbuffer (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.7).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.7"/>
    [IdlMember("bindRenderbuffer", WebGLSpecs.WebGL1 + "#5.14.7")]
    public void BindRenderbuffer(uint target, WebGLRenderbuffer? renderbuffer)
    {
        if (!Begin() || !ValidateObject(renderbuffer))
            return;

        if (target != RENDERBUFFER)
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (renderbuffer is not null)
        {
            renderbuffer.WasBound = true;
        }

        RenderbufferBinding = renderbuffer;
    }

    /// <summary>Deletes a renderbuffer: it is detached from the bound framebuffers (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.7).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.7"/>
    [IdlMember("deleteRenderbuffer", WebGLSpecs.WebGL1 + "#5.14.7")]
    public void DeleteRenderbuffer(WebGLRenderbuffer? renderbuffer)
    {
        if (!Begin() || renderbuffer is null || !ValidateObject(renderbuffer, allowDeleted: true) || renderbuffer.IsDeleted)
            return;

        renderbuffer.IsDeleted = true;
        if (RenderbufferBinding == renderbuffer)
        {
            RenderbufferBinding = null;
        }

        DetachFromBoundFramebuffers(renderbuffer);
        ReleaseImagesOfUnusedObject(renderbuffer);
    }

    /// <summary>Detaches a deleted object from the framebuffers bound to the context.</summary>
    private void DetachFromBoundFramebuffers(WebGLObject value)
    {
        foreach (var framebuffer in (ReadOnlySpan<WebGLFramebuffer?>)[DrawFramebufferBinding, ReadFramebufferBinding])
        {
            if (framebuffer is null)
                continue;

            foreach (var (point, attachment) in framebuffer.Attachments.ToArray())
            {
                if (attachment.Object == value)
                {
                    framebuffer.Attachments.Remove(point);
                    ReleaseAttachment(attachment);
                }
            }
        }
    }

    /// <summary>Allocates the image of the bound renderbuffer (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.7).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.7"/>
    [IdlMember("renderbufferStorage", WebGLSpecs.WebGL1 + "#5.14.7")]
    public void RenderbufferStorage(uint target, uint internalformat, int width, int height) => SetRenderbufferStorage(target, 0, internalformat, width, height);

    private protected void SetRenderbufferStorage(uint target, int samples, uint internalformat, int width, int height)
    {
        if (!Begin())
            return;

        if (target != RENDERBUFFER)
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        var format = GetRenderbufferFormat(internalformat);
        if (format is null)
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (width < 0 || height < 0 || width > WebGLLimits.MaxRenderbufferSize || height > WebGLLimits.MaxRenderbufferSize || samples < 0)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (samples > WebGLLimits.MaxSamples || (samples > 0 && format.IsInteger))
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        if (RenderbufferBinding is not { } renderbuffer)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        var bytes = (long)width * height * WebGLImage.BytesPerTexel;
        if (!ReserveTextureStorage(renderbuffer, bytes, bytes, renderbuffer.Image?.StorageBytes ?? 0))
            return;

        renderbuffer.Image = new WebGLImage(width, height, 1, format, 0);
        renderbuffer.Samples = samples == 0 ? 0 : WebGLLimits.MaxSamples;
    }

    /// <summary>Returns the format of a renderbuffer, or null when the internal format cannot be used for a renderbuffer.</summary>
    private WebGLFormat? GetRenderbufferFormat(uint internalformat)
    {
        switch (internalformat)
        {
            case RGBA4 or RGB565 or RGB5_A1 or DEPTH_COMPONENT16 or STENCIL_INDEX8:
                return WebGLFormats.Get(internalformat);

            // WebGL 1 has DEPTH_STENCIL, a 24-bit depth and an 8-bit stencil (https://registry.khronos.org/webgl/specs/latest/1.0/#6.6)
            case DEPTH_STENCIL:
                return WebGLFormats.Get(DEPTH24_STENCIL8);

            case RGBA8 or RGB8 when IsWebGL2:
                return WebGLFormats.Get(internalformat);
        }

        if (!IsWebGL2)
            return internalformat is RGBA32F or RGB32F && _extensions.ColorBufferFloat ? WebGLFormats.Get(internalformat) : internalformat is RGBA16F or RGB16F && _extensions.ColorBufferHalfFloat ? WebGLFormats.Get(internalformat) : null;

        var format = WebGLFormats.Get(internalformat);
        if (format is null || format.IsUnsized || format.IsCompressed)
            return null;

        return format.ColorRenderable || format.IsDepthOrStencil || (format.FloatRenderable && _extensions.ColorBufferFloat) ? format : null;
    }

    /// <summary>Returns a parameter of the bound renderbuffer (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.7).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.7"/>
    [IdlMember("getRenderbufferParameter", WebGLSpecs.WebGL1 + "#5.14.7")]
    public object? GetRenderbufferParameter(uint target, uint pname)
    {
        if (_contextLost)
            return null;

        if (target != RENDERBUFFER)
        {
            SynthesizeError(INVALID_ENUM);
            return null;
        }

        if (RenderbufferBinding is not { } renderbuffer)
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        var image = renderbuffer.Image;
        var format = image?.Format;
        switch (pname)
        {
            case RENDERBUFFER_WIDTH: return image?.Width ?? 0;
            case RENDERBUFFER_HEIGHT: return image?.Height ?? 0;
            case RENDERBUFFER_INTERNAL_FORMAT: return format is null ? RGBA4 : format.InternalFormat == DEPTH24_STENCIL8 && !IsWebGL2 ? DEPTH_STENCIL : format.InternalFormat;
            case RENDERBUFFER_RED_SIZE: return format?.IsDepthOrStencil == false ? format.ColorBits[0] : 0;
            case RENDERBUFFER_GREEN_SIZE: return format?.IsDepthOrStencil == false ? format.ColorBits[1] : 0;
            case RENDERBUFFER_BLUE_SIZE: return format?.IsDepthOrStencil == false ? format.ColorBits[2] : 0;
            case RENDERBUFFER_ALPHA_SIZE: return format?.IsDepthOrStencil == false ? format.ColorBits[3] : 0;
            case RENDERBUFFER_DEPTH_SIZE: return format?.DepthBits ?? 0;
            case RENDERBUFFER_STENCIL_SIZE: return format?.StencilBits ?? 0;
            case RENDERBUFFER_SAMPLES when IsWebGL2: return renderbuffer.Samples;
            default:
                SynthesizeError(INVALID_ENUM);
                return null;
        }
    }

    // ---- Textures

    /// <summary>Creates a texture (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8"/>
    [IdlMember("createTexture", WebGLSpecs.WebGL1 + "#5.14.8")]
    public WebGLTexture CreateTexture() => new(this) { IsDeleted = _contextLost };

    /// <summary>Returns whether a value is a texture of the context that was bound and not deleted (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8"/>
    [IdlMember("isTexture", WebGLSpecs.WebGL1 + "#5.14.8")]
    public bool IsTexture(WebGLTexture? texture) => IsLive(texture);

    /// <summary>Selects the active texture unit (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8"/>
    [IdlMember("activeTexture", WebGLSpecs.WebGL1 + "#5.14.8")]
    public void ActiveTexture(uint texture)
    {
        if (!Begin())
            return;

        var unit = texture - TEXTURE0;
        if (unit >= WebGLLimits.MaxCombinedTextureImageUnits)
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        ActiveTextureUnit = (int)unit;
    }

    private protected bool IsValidTextureTarget(uint target) => target is TEXTURE_2D or TEXTURE_CUBE_MAP || (IsWebGL2 && target is TEXTURE_3D or TEXTURE_2D_ARRAY);

    /// <summary>Binds a texture to a target of the active unit; a texture keeps the target it was first bound to (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8"/>
    [IdlMember("bindTexture", WebGLSpecs.WebGL1 + "#5.14.8")]
    public void BindTexture(uint target, WebGLTexture? texture)
    {
        if (!Begin() || !ValidateObject(texture))
            return;

        if (!IsValidTextureTarget(target))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (texture is not null)
        {
            if (texture.Target != 0 && texture.Target != target)
            {
                SynthesizeError(INVALID_OPERATION);
                return;
            }

            texture.Target = target;
            texture.WasBound = true;
        }

        TextureUnits[ActiveTextureUnit][GetTargetIndex(target)] = texture;
    }

    /// <summary>Deletes a texture: it is unbound from the units and detached from the bound framebuffers (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8"/>
    [IdlMember("deleteTexture", WebGLSpecs.WebGL1 + "#5.14.8")]
    public void DeleteTexture(WebGLTexture? texture)
    {
        if (!Begin() || texture is null || !ValidateObject(texture, allowDeleted: true) || texture.IsDeleted)
            return;

        texture.IsDeleted = true;
        for (var unit = 0; unit < TextureUnits.Length; unit++)
        {
            for (var target = 0; target < TextureUnits[unit].Length; target++)
            {
                if (TextureUnits[unit][target] == texture)
                {
                    TextureUnits[unit][target] = null;
                }
            }
        }

        DetachFromBoundFramebuffers(texture);
        ReleaseImagesOfUnusedObject(texture);
    }

    /// <summary>Returns the texture bound to a target of the active unit (the cube map for its faces).</summary>
    internal WebGLTexture? GetBoundTexture(uint target)
    {
        if (target is >= TEXTURE_CUBE_MAP_POSITIVE_X and <= TEXTURE_CUBE_MAP_NEGATIVE_Z)
        {
            target = TEXTURE_CUBE_MAP;
        }

        return TextureUnits[ActiveTextureUnit][GetTargetIndex(target)];
    }
}

/// <summary>The conversion of the buffer sources given by the scripts or by .NET code.</summary>
internal static class WebGLData
{
    /// <summary>
    /// Returns the bytes of a buffer source (a <see cref="JsBufferSource"/>), or of a .NET array or memory, and the type of its
    /// elements; false when the value is not one.
    /// </summary>
    public static bool TryGetBytes(object? value, out Memory<byte> bytes, out JsBufferKind kind)
    {
        switch (value)
        {
            case JsBufferSource source:
                bytes = source.CurrentBytes;
                kind = source.Kind;
                return true;
            case byte[] array:
                (bytes, kind) = (array, JsBufferKind.Uint8Array);
                return true;
            case Memory<byte> memory:
                (bytes, kind) = (memory, JsBufferKind.Uint8Array);
                return true;
            case sbyte[] array:
                (bytes, kind) = (ToBytes<sbyte>(array), JsBufferKind.Int8Array);
                return true;
            case short[] array:
                (bytes, kind) = (ToBytes<short>(array), JsBufferKind.Int16Array);
                return true;
            case ushort[] array:
                (bytes, kind) = (ToBytes<ushort>(array), JsBufferKind.Uint16Array);
                return true;
            case int[] array:
                (bytes, kind) = (ToBytes<int>(array), JsBufferKind.Int32Array);
                return true;
            case uint[] array:
                (bytes, kind) = (ToBytes<uint>(array), JsBufferKind.Uint32Array);
                return true;
            case float[] array:
                (bytes, kind) = (ToBytes<float>(array), JsBufferKind.Float32Array);
                return true;
            case double[] array:
                (bytes, kind) = (ToBytes<double>(array), JsBufferKind.Float64Array);
                return true;
            default:
                (bytes, kind) = (default, default);
                return false;
        }
    }

    private static byte[] ToBytes<T>(T[] array)
        where T : unmanaged => unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(array.AsSpan())).ToArray();

    /// <summary>Returns a <c>Float32Array</c> of values.</summary>
    public static JsBufferSource ToTypedArray(float[] values) => new(JsBufferKind.Float32Array, ToBytes(values));

    /// <summary>Returns an <c>Int32Array</c> of values.</summary>
    public static JsBufferSource ToTypedArray(int[] values) => new(JsBufferKind.Int32Array, ToBytes(values));

    /// <summary>Returns a <c>Uint32Array</c> of values.</summary>
    public static JsBufferSource ToTypedArray(uint[] values) => new(JsBufferKind.Uint32Array, ToBytes(values));

    /// <summary>Returns the values of a <c>Float32List</c> (a <c>Float32Array</c> or a sequence of numbers), or null.</summary>
    public static float[]? ToFloats(object? value) => value switch
    {
        JsBufferSource { Kind: JsBufferKind.Float32Array } source => unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(source.CurrentBytes.Span)).ToArray(),
        float[] array => array,
        IEnumerable<float> sequence => [.. sequence],
        IEnumerable<double> sequence => [.. sequence.Select(v => (float)v)],
        _ => null,
    };

    /// <summary>Returns the values of an <c>Int32List</c> (an <c>Int32Array</c> or a sequence of numbers), or null.</summary>
    public static int[]? ToInts(object? value) => value switch
    {
        JsBufferSource { Kind: JsBufferKind.Int32Array } source => unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(source.CurrentBytes.Span)).ToArray(),
        int[] array => array,
        IEnumerable<int> sequence => [.. sequence],
        _ => null,
    };

    /// <summary>Returns the values of a <c>Uint32List</c> (a <c>Uint32Array</c> or a sequence of numbers), or null.</summary>
    public static uint[]? ToUInts(object? value) => value switch
    {
        JsBufferSource { Kind: JsBufferKind.Uint32Array } source => unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(source.CurrentBytes.Span)).ToArray(),
        uint[] array => array,
        IEnumerable<uint> sequence => [.. sequence],
        _ => null,
    };
}
