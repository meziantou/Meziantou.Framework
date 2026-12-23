using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Meziantou.Framework.WebPlatform.Scripting;
using static Meziantou.Framework.WebPlatform.Dom.WebGLConstants;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The members shared by <see cref="WebGLRenderingContext"/> and <see cref="WebGL2RenderingContext"/>
/// (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14): a software implementation of OpenGL ES 2.0 and 3.0, with the
/// restrictions of WebGL. The draws are rasterized by the CPU, the shaders are interpreted, and the drawing buffer is
/// presented as the bitmap of the canvas.
/// </summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14"/>
[IdlInterface("WebGLRenderingContextBase", WebGLSpecs.WebGL1 + "#5.14")]
public abstract partial class WebGLRenderingContextBase : ICanvasPixelContext
{
    private readonly ICanvasHost _host;
    private readonly List<uint> _errors = [];
    private readonly WebGLExtensionSet _extensions = new();
    private bool _contextLost;
    private bool _lostContextErrorPending;
    private bool _restoreAllowed;

    private protected WebGLRenderingContextBase(HtmlCanvasElement canvas, WebGLContextAttributes attributes)
        : this((ICanvasHost)canvas, canvas, attributes, canvas.RelevantGlobal ?? GlobalScope.Current)
    {
    }

    private protected WebGLRenderingContextBase(OffscreenCanvas canvas, WebGLContextAttributes attributes)
        : this((ICanvasHost)canvas, canvas, attributes, canvas.RelevantGlobal ?? GlobalScope.Current)
    {
    }

    private WebGLRenderingContextBase(ICanvasHost host, object canvas, WebGLContextAttributes attributes, GlobalScope? global)
    {
        _host = host;
        Canvas = canvas;
        Global = global;

        // The software implementation does not antialias, and its depth and stencil buffers have 24 and 8 bits
        Attributes = new WebGLContextAttributes
        {
            Alpha = attributes.Alpha,
            Depth = attributes.Depth,
            Stencil = attributes.Stencil,
            Antialias = false,
            PremultipliedAlpha = attributes.PremultipliedAlpha,
            PreserveDrawingBuffer = attributes.PreserveDrawingBuffer,
            PowerPreference = attributes.PowerPreference,
            FailIfMajorPerformanceCaveat = attributes.FailIfMajorPerformanceCaveat,
            Desynchronized = attributes.Desynchronized,
            XRCompatible = attributes.XRCompatible,
        };

        ResetBindings();
        DrawingBuffer = new WebGLDrawingBuffer(Attributes);
        DrawingBuffer.Resize(host.BitmapWidth, host.BitmapHeight);
        Viewport = (0, 0, DrawingBuffer.Width, DrawingBuffer.Height);
        Scissor = (0, 0, DrawingBuffer.Width, DrawingBuffer.Height);
    }

    /// <summary>The number of the restorations of the context: the objects of a previous generation are invalid.</summary>
    internal int Generation { get; private set; }

    /// <summary>Whether the context is a WebGL 2 context.</summary>
    internal abstract bool IsWebGL2 { get; }

    /// <summary>The global of the context.</summary>
    internal GlobalScope? Global { get; }

    /// <summary>The attributes of the context (the requested ones, with the ones the implementation does not support turned off).</summary>
    internal WebGLContextAttributes Attributes { get; }

    /// <summary>The extensions enabled by <see cref="GetExtension"/>.</summary>
    internal WebGLExtensionSet Extensions => _extensions;

    /// <summary>The default framebuffer of the context.</summary>
    internal WebGLDrawingBuffer DrawingBuffer { get; }

    /// <summary>
    /// Gets the canvas of the context: an <see cref="HtmlCanvasElement"/> or an <see cref="OffscreenCanvas"/>
    /// (https://registry.khronos.org/webgl/specs/latest/1.0/#DOM-WebGLRenderingContext-canvas).
    /// </summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#DOM-WebGLRenderingContext-canvas"/>
    [IdlMember("canvas", WebGLSpecs.WebGL1 + "#DOM-WebGLRenderingContext-canvas")]
    public object Canvas { get; }

    /// <summary>Gets the width of the drawing buffer (https://registry.khronos.org/webgl/specs/latest/1.0/#DOM-WebGLRenderingContext-drawingBufferWidth).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#DOM-WebGLRenderingContext-drawingBufferWidth"/>
    [IdlMember("drawingBufferWidth", WebGLSpecs.WebGL1 + "#DOM-WebGLRenderingContext-drawingBufferWidth")]
    public int DrawingBufferWidth => _contextLost ? 0 : DrawingBuffer.Width;

    /// <summary>Gets the height of the drawing buffer (https://registry.khronos.org/webgl/specs/latest/1.0/#DOM-WebGLRenderingContext-drawingBufferHeight).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#DOM-WebGLRenderingContext-drawingBufferHeight"/>
    [IdlMember("drawingBufferHeight", WebGLSpecs.WebGL1 + "#DOM-WebGLRenderingContext-drawingBufferHeight")]
    public int DrawingBufferHeight => _contextLost ? 0 : DrawingBuffer.Height;

    /// <summary>Gets the sized format of the color buffer of the drawing buffer (https://registry.khronos.org/webgl/specs/latest/1.0/#DOM-WebGLRenderingContext-drawingBufferFormat).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#DOM-WebGLRenderingContext-drawingBufferFormat"/>
    [IdlMember("drawingBufferFormat", WebGLSpecs.WebGL1 + "#DOM-WebGLRenderingContext-drawingBufferFormat")]
    public uint DrawingBufferFormat => DrawingBuffer.Color.Format.InternalFormat;

    /// <summary>Gets or sets the color space of the drawing buffer (https://registry.khronos.org/webgl/specs/latest/1.0/#DOM-WebGLRenderingContext-drawingBufferColorSpace).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#DOM-WebGLRenderingContext-drawingBufferColorSpace"/>
    [IdlMember("drawingBufferColorSpace", WebGLSpecs.WebGL1 + "#DOM-WebGLRenderingContext-drawingBufferColorSpace")]
    public PredefinedColorSpace DrawingBufferColorSpace { get; set; }

    /// <summary>Gets or sets the color space the uploaded images are converted to (https://registry.khronos.org/webgl/specs/latest/1.0/#DOM-WebGLRenderingContext-unpackColorSpace).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#DOM-WebGLRenderingContext-unpackColorSpace"/>
    [IdlMember("unpackColorSpace", WebGLSpecs.WebGL1 + "#DOM-WebGLRenderingContext-unpackColorSpace")]
    public PredefinedColorSpace UnpackColorSpace { get; set; }

    /// <summary>The tone mapping of the drawing buffer (<see cref="DrawingBufferToneMapping"/>).</summary>
    internal CanvasToneMappingMode ToneMapping { get; private set; }

    /// <summary>
    /// Returns the tone mapping of the drawing buffer, after setting it when a value is given
    /// (https://github.com/ccameron-chromium/webgpu-hdr/blob/main/EXPLAINER.md, as implemented by Chromium): it changes how the
    /// colors brighter than white are presented, not the drawing buffer.
    /// </summary>
    /// <param name="toneMapping">The new tone mapping, or null to only read it.</param>
    /// <returns>A new dictionary of the tone mapping.</returns>
    /// <seealso href="https://github.com/ccameron-chromium/webgpu-hdr/blob/main/EXPLAINER.md#webgl"/>
    [IdlMember("drawingBufferToneMapping", "https://github.com/ccameron-chromium/webgpu-hdr/blob/main/EXPLAINER.md#webgl")]
    [Experimental(ExperimentalApis.WebGLDrawingBufferToneMapping, UrlFormat = ExperimentalApis.UrlFormat)]
    public CanvasToneMapping DrawingBufferToneMapping(CanvasToneMapping? toneMapping = null)
    {
        if (toneMapping is not null)
        {
            ToneMapping = toneMapping.Mode;
        }

        return new CanvasToneMapping { Mode = ToneMapping };
    }

    /// <summary>Returns the attributes of the context, or null when it is lost (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.2).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.2"/>
    [IdlMember("getContextAttributes", WebGLSpecs.WebGL1 + "#5.14.2")]
    public WebGLContextAttributes? GetContextAttributes() => _contextLost ? null : new WebGLContextAttributes
    {
        Alpha = Attributes.Alpha,
        Depth = Attributes.Depth,
        Stencil = Attributes.Stencil,
        Antialias = Attributes.Antialias,
        PremultipliedAlpha = Attributes.PremultipliedAlpha,
        PreserveDrawingBuffer = Attributes.PreserveDrawingBuffer,
        PowerPreference = Attributes.PowerPreference,
        FailIfMajorPerformanceCaveat = Attributes.FailIfMajorPerformanceCaveat,
        Desynchronized = Attributes.Desynchronized,
        XRCompatible = Attributes.XRCompatible,
    };

    /// <summary>Returns whether the context is lost (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.13).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.13"/>
    [IdlMember("isContextLost", WebGLSpecs.WebGL1 + "#5.14.13")]
    public bool IsContextLost() => _contextLost;

    /// <summary>
    /// Makes the context compatible with the XR device (https://immersive-web.github.io/webxr/#dom-webglrenderingcontextbase-makexrcompatible):
    /// the software implementation renders for any device, so the promise is resolved, unless the context is lost.
    /// </summary>
    /// <seealso href="https://immersive-web.github.io/webxr/#dom-webglrenderingcontextbase-makexrcompatible"/>
    [IdlMember("makeXRCompatible", "https://immersive-web.github.io/webxr/#dom-webglrenderingcontextbase-makexrcompatible")]
    public Task MakeXRCompatible() => _contextLost ? Task.FromException(new DomException("The context is lost", "InvalidStateError")) : Task.CompletedTask;

    /// <summary>
    /// Replaces the drawing buffer by one of the given sized format and size (https://registry.khronos.org/webgl/specs/latest/1.0/#DOM-WebGLRenderingContext-drawingBufferStorage):
    /// <c>RGBA8</c>, <c>SRGB8_ALPHA8</c> or <c>RGBA16F</c>.
    /// </summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#DOM-WebGLRenderingContext-drawingBufferStorage"/>
    [IdlMember("drawingBufferStorage", WebGLSpecs.WebGL1 + "#DOM-WebGLRenderingContext-drawingBufferStorage")]
    public void DrawingBufferStorage(uint sizedFormat, uint width, uint height)
    {
        if (!Begin())
            return;

        if (sizedFormat is not (RGBA8 or SRGB8_ALPHA8 or RGBA16F) || (sizedFormat == SRGB8_ALPHA8 && !IsWebGL2))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (width > WebGLLimits.MaxRenderbufferSize || height > WebGLLimits.MaxRenderbufferSize)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        DrawingBuffer.SetStorage(WebGLFormats.Get(sizedFormat)!, (int)width, (int)height);
    }

    /// <summary>
    /// Returns the first error recorded since the last call, and removes it (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3):
    /// <c>NO_ERROR</c> when there is none, <c>CONTEXT_LOST_WEBGL</c> once after the context is lost.
    /// </summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("getError", WebGLSpecs.WebGL1 + "#5.14.3")]
    public uint GetError()
    {
        if (_lostContextErrorPending)
        {
            _lostContextErrorPending = false;
            return CONTEXT_LOST_WEBGL;
        }

        if (_errors.Count == 0)
            return NO_ERROR;

        var error = _errors[0];
        _errors.RemoveAt(0);
        return error;
    }

    /// <summary>Records an error, unless an error of the same code is already recorded.</summary>
    internal void SynthesizeError(uint error)
    {
        if (!_errors.Contains(error))
        {
            _errors.Add(error);
        }
    }

    /// <summary>
    /// Starts a call that needs a context that is not lost: returns false when the context is lost (the call does nothing),
    /// and presents the drawing buffer first when it was presented and must be cleared.
    /// </summary>
    private protected bool Begin()
    {
        if (_contextLost)
            return false;

        DrawingBuffer.ClearIfPresented(Attributes.PreserveDrawingBuffer);
        return true;
    }

    /// <summary>
    /// Returns whether an object can be used by the context: an object of another context, or created before the context was
    /// lost, is an <c>INVALID_OPERATION</c>, a deleted object an <c>INVALID_VALUE</c> (WebGL 1) or an <c>INVALID_OPERATION</c>
    /// (WebGL 2).
    /// </summary>
    private protected bool ValidateObject(WebGLObject? value, bool allowDeleted = false)
    {
        if (value is null)
            return true;

        if (!IsFromContext(value))
        {
            SynthesizeError(INVALID_OPERATION);
            return false;
        }

        if (value.IsDeleted && !allowDeleted)
        {
            SynthesizeError(IsWebGL2 ? INVALID_OPERATION : INVALID_VALUE);
            return false;
        }

        return true;
    }

    /// <summary>Whether an object was created by the context, and not before the context was lost.</summary>
    internal bool IsFromContext(WebGLObject value) => value.Context == this && value.ContextGeneration == Generation;

    /// <summary>Returns whether an object of the context is live (<c>is*</c> functions).</summary>
    private protected bool IsLive(WebGLObject? value) => !_contextLost && value is not null && IsFromContext(value) && !value.IsDeleted && value.WasBound;

    // ---- The extensions

    /// <summary>The names of the extensions the implementation supports.</summary>
    private string[] SupportedExtensions => IsWebGL2
        ? ["EXT_color_buffer_float", "EXT_color_buffer_half_float", "EXT_texture_filter_anisotropic", "OES_texture_float_linear", "WEBGL_compressed_texture_s3tc", "WEBGL_debug_renderer_info", "WEBGL_debug_shaders", "WEBGL_lose_context"]
        : ["ANGLE_instanced_arrays", "EXT_blend_minmax", "EXT_color_buffer_half_float", "EXT_frag_depth", "EXT_shader_texture_lod", "EXT_texture_filter_anisotropic", "OES_element_index_uint", "OES_standard_derivatives", "OES_texture_float", "OES_texture_float_linear", "OES_texture_half_float", "OES_texture_half_float_linear", "OES_vertex_array_object", "WEBGL_color_buffer_float", "WEBGL_compressed_texture_s3tc", "WEBGL_debug_renderer_info", "WEBGL_debug_shaders", "WEBGL_depth_texture", "WEBGL_draw_buffers", "WEBGL_lose_context"];

    private readonly Dictionary<string, object> _extensionObjects = new(StringComparer.Ordinal);

    /// <summary>Returns the names of the extensions the context supports, or null when it is lost (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.14).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.14"/>
    [IdlMember("getSupportedExtensions", WebGLSpecs.WebGL1 + "#5.14.14")]
    public IReadOnlyList<string>? GetSupportedExtensions() => _contextLost ? null : SupportedExtensions;

    /// <summary>
    /// Enables an extension and returns its object (the same object for each call), or null when the extension is not
    /// supported; the names are compared ASCII case-insensitively (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.14).
    /// </summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.14"/>
    [IdlMember("getExtension", WebGLSpecs.WebGL1 + "#5.14.14")]
    public object? GetExtension(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (_contextLost && !string.Equals(name, "WEBGL_lose_context", StringComparison.OrdinalIgnoreCase))
            return null;

        var supported = Array.Find(SupportedExtensions, n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        if (supported is null)
            return null;

        if (_extensionObjects.TryGetValue(supported, out var existing))
            return existing;

        object extension = supported switch
        {
            "WEBGL_lose_context" => new WebGLLoseContextExtension(this),
            "WEBGL_debug_shaders" => new WebGLDebugShadersExtension(this),
            "ANGLE_instanced_arrays" => new AngleInstancedArraysExtension(this),
            "OES_vertex_array_object" => new OesVertexArrayObjectExtension(this),
            "WEBGL_draw_buffers" => new WebGLDrawBuffersExtension(this),
            "EXT_blend_minmax" => new ExtBlendMinMaxExtension(),
            "EXT_color_buffer_half_float" => new ExtColorBufferHalfFloatExtension(),
            "EXT_frag_depth" => new ExtFragDepthExtension(),
            "EXT_shader_texture_lod" => new ExtShaderTextureLodExtension(),
            "EXT_texture_filter_anisotropic" => new ExtTextureFilterAnisotropicExtension(),
            "OES_element_index_uint" => new OesElementIndexUintExtension(),
            "OES_standard_derivatives" => new OesStandardDerivativesExtension(),
            "OES_texture_float" => new OesTextureFloatExtension(),
            "OES_texture_float_linear" => new OesTextureFloatLinearExtension(),
            "OES_texture_half_float" => new OesTextureHalfFloatExtension(),
            "OES_texture_half_float_linear" => new OesTextureHalfFloatLinearExtension(),
            "WEBGL_color_buffer_float" => new WebGLColorBufferFloatExtension(),
            "WEBGL_compressed_texture_s3tc" => new WebGLCompressedTextureS3tcExtension(),
            "WEBGL_debug_renderer_info" => new WebGLDebugRendererInfoExtension(),
            "WEBGL_depth_texture" => new WebGLDepthTextureExtension(),
            "EXT_color_buffer_float" => new ExtColorBufferFloatExtension(),
            _ => throw new InvalidOperationException("Unknown extension " + supported),
        };

        _extensions.Enabled.Add(supported);
        _extensionObjects[supported] = extension;
        return extension;
    }

    /// <summary>
    /// Returns whether an extension object can be used: the ones that were created before the context was lost are invalid (an
    /// <c>INVALID_OPERATION</c>), the application must call <see cref="GetExtension"/> again.
    /// </summary>
    internal bool ValidateExtension(int generation)
    {
        if (_contextLost || generation == Generation)
            return true;

        SynthesizeError(INVALID_OPERATION);
        return false;
    }

    // ---- The context loss

    /// <summary>
    /// Loses the context (https://registry.khronos.org/webgl/specs/latest/1.0/#CONTEXT_LOST): its objects are invalidated, its
    /// functions do nothing, and a <c>webglcontextlost</c> event is fired at the canvas in a task.
    /// </summary>
    internal void LoseContext(bool restorable)
    {
        if (_contextLost)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        _contextLost = true;
        _lostContextErrorPending = true;
        _errors.Clear();
        QueueTask(() =>
        {
            var lostEvent = new WebGLContextEvent("webglcontextlost", new WebGLContextEventInit { Cancelable = true });
            if (Canvas is EventTarget target)
            {
                target.DispatchEvent(lostEvent);
            }

            _restoreAllowed = restorable && lostEvent.DefaultPrevented;
        });
    }

    /// <summary>Restores a context lost by <c>WEBGL_lose_context</c> (https://registry.khronos.org/webgl/specs/latest/1.0/#restore-the-drawing-buffer).</summary>
    internal void RestoreContext()
    {
        if (!_contextLost)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        QueueTask(() =>
        {
            if (!_restoreAllowed)
                return;

            _contextLost = false;
            _restoreAllowed = false;
            ResetState();
            if (Canvas is EventTarget target)
            {
                target.DispatchEvent(new WebGLContextEvent("webglcontextrestored"));
            }
        });
    }

    private void QueueTask(Action action)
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

    /// <summary>
    /// Gives to a restored context the state of a new one (https://registry.khronos.org/webgl/specs/latest/1.0/#CONTEXT_RESTORED):
    /// the objects created before the loss are invalid, and the extensions must be enabled again.
    /// </summary>
    private protected virtual void ResetState()
    {
        Generation++;
        _lostContextErrorPending = false;
        _errors.Clear();
        _extensions.Enabled.Clear();
        foreach (var name in _extensionObjects.Keys)
        {
            // WEBGL_lose_context keeps working: it is the extension that restored the context
            if (name != "WEBGL_lose_context")
            {
                _extensionObjects.Remove(name);
            }
        }

        ResetBindings();
        ResetTextureStorage();
        DrawingBuffer.Reset(_host.BitmapWidth, _host.BitmapHeight);
        ResetFixedFunctionState();
    }

    /// <summary>Removes the objects bound to the context, and sets the initial vertex attributes.</summary>
    [MemberNotNull(nameof(DefaultVertexArray), nameof(BoundVertexArray), nameof(TextureUnits), nameof(SamplerUnits), nameof(UniformBufferBindings), nameof(GenericAttributes))]
    private void ResetBindings()
    {
        ArrayBufferBinding = null;
        CopyReadBufferBinding = null;
        CopyWriteBufferBinding = null;
        PixelPackBufferBinding = null;
        PixelUnpackBufferBinding = null;
        TransformFeedbackBufferBinding = null;
        UniformBufferBinding = null;
        UniformBufferBindings = new WebGLIndexedBinding[WebGLLimits.MaxUniformBufferBindings];
        DefaultVertexArray = new WebGLVertexArrayState();
        BoundVertexArray = DefaultVertexArray;
        BoundVertexArrayObject = null;
        DrawFramebufferBinding = null;
        ReadFramebufferBinding = null;
        DefaultDrawBuffer = BACK;
        DefaultReadBuffer = BACK;
        RenderbufferBinding = null;
        CurrentProgram = null;
        ActiveTextureUnit = 0;
        SamplerUnits = new WebGLSampler?[WebGLLimits.MaxCombinedTextureImageUnits];
        TextureUnits = new WebGLTexture?[WebGLLimits.MaxCombinedTextureImageUnits][];
        for (var i = 0; i < TextureUnits.Length; i++)
        {
            TextureUnits[i] = new WebGLTexture?[5];
        }

        GenericAttributes = new Glsl.GlslAttributeValue[WebGLLimits.MaxVertexAttribs];
        Array.Fill(GenericAttributes, new Glsl.GlslAttributeValue(Glsl.GlslScalarKind.Float, 0, 0, 0, 1, 0, 0, 0, 1));
    }

    // ---- The presentation

    /// <summary>The canvas was resized: the drawing buffer is replaced by a cleared one of the new size.</summary>
    internal void OnCanvasResized()
    {
        if (DrawingBuffer.Resize(_host.BitmapWidth, _host.BitmapHeight))
        {
            _host.OnBitmapChanged();
        }
    }

    /// <summary>The drawing buffer was drawn: the canvas is presented again.</summary>
    private protected void OnDrawingBufferChanged(bool defaultFramebuffer)
    {
        if (defaultFramebuffer)
        {
            DrawingBuffer.MarkDrawn();
            _host.OnBitmapChanged();
        }
    }

    /// <summary>
    /// Returns the pixels of the drawing buffer (https://registry.khronos.org/webgl/specs/latest/1.0/#2.2): the pixels drawn
    /// since the last presentation, else the presented ones; they are not premultiplied.
    /// </summary>
    internal BitmapPixels GetBitmap() => DrawingBuffer.GetSnapshot(Attributes.PremultipliedAlpha);

    /// <summary>
    /// Presents the drawing buffer (https://registry.khronos.org/webgl/specs/latest/1.0/#2.2): returns its pixels, and marks it
    /// to be cleared before the next call when the drawing buffer is not preserved.
    /// </summary>
    internal BitmapPixels Present() => DrawingBuffer.Present(Attributes.PremultipliedAlpha);

    bool ICanvasPixelContext.IsOpaque => !Attributes.Alpha;

    CanvasToneMappingMode ICanvasPixelContext.ToneMapping => ToneMapping;

    BitmapPixels ICanvasPixelContext.GetBitmap() => GetBitmap();

    BitmapPixels ICanvasPixelContext.Present() => Present();

    void ICanvasPixelContext.OnCanvasResized() => OnCanvasResized();
}
