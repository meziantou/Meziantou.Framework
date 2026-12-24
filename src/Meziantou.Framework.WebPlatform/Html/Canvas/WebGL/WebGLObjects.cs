using Meziantou.Framework.WebPlatform.Glsl;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The URLs of the WebGL specifications.</summary>
internal static class WebGLSpecs
{
    public const string WebGL1 = "https://registry.khronos.org/webgl/specs/latest/1.0/";
    public const string WebGL2 = "https://registry.khronos.org/webgl/specs/latest/2.0/";
}

/// <summary>The GPU a WebGL context prefers (https://registry.khronos.org/webgl/specs/latest/1.0/#5.2): it has no effect on the software implementation.</summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.2"/>
[IdlInterface("WebGLPowerPreference", WebGLSpecs.WebGL1 + "#5.2")]
public enum WebGLPowerPreference
{
    /// <summary>The user agent chooses.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.2"/>
    [IdlMember("default", WebGLSpecs.WebGL1 + "#5.2")]
    Default,

    /// <summary>A GPU that uses less power.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.2"/>
    [IdlMember("low-power", WebGLSpecs.WebGL1 + "#5.2")]
    LowPower,

    /// <summary>The fastest GPU.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.2"/>
    [IdlMember("high-performance", WebGLSpecs.WebGL1 + "#5.2")]
    HighPerformance,
}

/// <summary>
/// The attributes of the drawing buffer of a WebGL context (https://registry.khronos.org/webgl/specs/latest/1.0/#5.2): the
/// options of <c>canvas.getContext("webgl")</c>, and the result of <see cref="WebGLRenderingContextBase.GetContextAttributes"/>.
/// </summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.2"/>
[IdlInterface("WebGLContextAttributes", WebGLSpecs.WebGL1 + "#5.2")]
public sealed class WebGLContextAttributes
{
    /// <summary>Gets whether the drawing buffer has an alpha channel.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.2"/>
    [IdlMember("alpha", WebGLSpecs.WebGL1 + "#5.2")]
    public bool Alpha { get; init; } = true;

    /// <summary>Gets whether the drawing buffer has a depth buffer of at least 16 bits.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.2"/>
    [IdlMember("depth", WebGLSpecs.WebGL1 + "#5.2")]
    public bool Depth { get; init; } = true;

    /// <summary>Gets whether the drawing buffer has a stencil buffer of at least 8 bits.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.2"/>
    [IdlMember("stencil", WebGLSpecs.WebGL1 + "#5.2")]
    public bool Stencil { get; init; }

    /// <summary>Gets whether the drawing buffer is antialiased (the software implementation does not antialias: the attribute of the context is false).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.2"/>
    [IdlMember("antialias", WebGLSpecs.WebGL1 + "#5.2")]
    public bool Antialias { get; init; } = true;

    /// <summary>Gets whether the colors of the drawing buffer are premultiplied by their alpha.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.2"/>
    [IdlMember("premultipliedAlpha", WebGLSpecs.WebGL1 + "#5.2")]
    public bool PremultipliedAlpha { get; init; } = true;

    /// <summary>Gets whether the drawing buffer keeps its content after it is presented.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.2"/>
    [IdlMember("preserveDrawingBuffer", WebGLSpecs.WebGL1 + "#5.2")]
    public bool PreserveDrawingBuffer { get; init; }

    /// <summary>Gets the GPU the context prefers.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.2"/>
    [IdlMember("powerPreference", WebGLSpecs.WebGL1 + "#5.2")]
    public WebGLPowerPreference PowerPreference { get; init; }

    /// <summary>Gets whether the creation fails when the implementation is slow (the software implementation never fails).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.2"/>
    [IdlMember("failIfMajorPerformanceCaveat", WebGLSpecs.WebGL1 + "#5.2")]
    public bool FailIfMajorPerformanceCaveat { get; init; }

    /// <summary>Gets whether the canvas may be presented without synchronization with the event loop.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.2"/>
    [IdlMember("desynchronized", WebGLSpecs.WebGL1 + "#5.2")]
    public bool Desynchronized { get; init; }

    /// <summary>Gets whether the context can render to an XR device (https://immersive-web.github.io/webxr/#dom-webglcontextattributes-xrcompatible).</summary>
    /// <seealso href="https://immersive-web.github.io/webxr/#dom-webglcontextattributes-xrcompatible"/>
    [IdlMember("xrCompatible", "https://immersive-web.github.io/webxr/#dom-webglcontextattributes-xrcompatible")]
    public bool XRCompatible { get; init; }
}

/// <summary>The base class of the objects of a WebGL context (https://registry.khronos.org/webgl/specs/latest/1.0/#5.3).</summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.3"/>
[IdlInterface("WebGLObject", WebGLSpecs.WebGL1 + "#5.3")]
public abstract class WebGLObject
{
    private protected WebGLObject(WebGLRenderingContextBase context)
    {
        Context = context;
        ContextGeneration = context.Generation;
    }

    /// <summary>The context that created the object: an object is invalid in another context.</summary>
    internal WebGLRenderingContextBase Context { get; }

    /// <summary>The generation of the context that created the object: an object is invalid after the context was lost.</summary>
    internal int ContextGeneration { get; }

    /// <summary>Whether the object was deleted (its invalidated flag).</summary>
    internal bool IsDeleted { get; set; }

    /// <summary>
    /// The number of attachments of the framebuffers that reference the texture or the renderbuffer: once deleted, it keeps its images
    /// until the framebuffers that were not bound do not reference it any more.
    /// </summary>
    internal int AttachmentCount { get; set; }

    /// <summary>Whether the object was bound once: the <c>is*</c> functions return false before.</summary>
    internal bool WasBound { get; set; }

    /// <summary>Gets or sets the label of the object (https://registry.khronos.org/webgl/specs/latest/1.0/#5.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.3"/>
    [IdlMember("label", WebGLSpecs.WebGL1 + "#5.3")]
    public string Label { get; set; } = "";
}

/// <summary>A buffer of a WebGL context (https://registry.khronos.org/webgl/specs/latest/1.0/#5.4).</summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.4"/>
[IdlInterface("WebGLBuffer", WebGLSpecs.WebGL1 + "#5.4")]
public sealed class WebGLBuffer : WebGLObject
{
    internal WebGLBuffer(WebGLRenderingContextBase context)
        : base(context)
    {
    }

    /// <summary>The data of the buffer.</summary>
    internal byte[] Data { get; set; } = [];

    /// <summary>The usage hint of the buffer.</summary>
    internal uint Usage { get; set; } = WebGLConstants.STATIC_DRAW;

    /// <summary>The first target the buffer was bound to: <c>ELEMENT_ARRAY_BUFFER</c> buffers cannot be bound to another target.</summary>
    internal uint InitialTarget { get; set; }
}

/// <summary>A framebuffer of a WebGL context (https://registry.khronos.org/webgl/specs/latest/1.0/#5.5).</summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.5"/>
[IdlInterface("WebGLFramebuffer", WebGLSpecs.WebGL1 + "#5.5")]
public sealed class WebGLFramebuffer : WebGLObject
{
    internal WebGLFramebuffer(WebGLRenderingContextBase context)
        : base(context)
    {
    }

    /// <summary>The attachments, by attachment point.</summary>
    internal Dictionary<uint, WebGLAttachment> Attachments { get; } = [];

    /// <summary>The draw buffers (<c>drawBuffers</c>): <c>COLOR_ATTACHMENTi</c> or <c>NONE</c> per draw buffer.</summary>
    internal uint[] DrawBuffers { get; set; } = [WebGLConstants.COLOR_ATTACHMENT0];

    /// <summary>The read buffer (<c>readBuffer</c>).</summary>
    internal uint ReadBuffer { get; set; } = WebGLConstants.COLOR_ATTACHMENT0;
}

/// <summary>A program of a WebGL context (https://registry.khronos.org/webgl/specs/latest/1.0/#5.6).</summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.6"/>
[IdlInterface("WebGLProgram", WebGLSpecs.WebGL1 + "#5.6")]
public sealed class WebGLProgram : WebGLObject
{
    internal WebGLProgram(WebGLRenderingContextBase context)
        : base(context)
    {
    }

    /// <summary>The attached vertex shader.</summary>
    internal WebGLShader? VertexShader { get; set; }

    /// <summary>The attached fragment shader.</summary>
    internal WebGLShader? FragmentShader { get; set; }

    /// <summary>The locations given by <c>bindAttribLocation</c>, used by the next link.</summary>
    internal Dictionary<string, int> BoundAttributeLocations { get; } = new(StringComparer.Ordinal);

    /// <summary>The varyings given by <c>transformFeedbackVaryings</c>, used by the next link.</summary>
    internal (string[] Varyings, uint BufferMode) TransformFeedbackVaryings { get; set; } = ([], WebGLConstants.SEPARATE_ATTRIBS);

    /// <summary>The varyings that the transform feedback captures and their buffer mode, as given to the last link.</summary>
    internal (GlslActiveVariable[] Varyings, uint BufferMode) LinkedTransformFeedbackVaryings { get; set; } = ([], WebGLConstants.SEPARATE_ATTRIBS);

    /// <summary>The result of the last link, or null before the first link.</summary>
    internal GlslProgram? Linked { get; set; }

    /// <summary>The info log of the last link.</summary>
    internal string InfoLog { get; set; } = "";

    /// <summary>The number of the links: the uniform locations of a previous link are invalid.</summary>
    internal int LinkCount { get; set; }

    /// <summary>Whether the program is in use: a deleted program is only deleted when it is no longer used.</summary>
    internal bool ValidateStatus { get; set; }

    /// <summary>The number of the transform feedback objects that use the program while they are active.</summary>
    internal int ActiveTransformFeedbacks { get; set; }
}

/// <summary>A renderbuffer of a WebGL context (https://registry.khronos.org/webgl/specs/latest/1.0/#5.7).</summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.7"/>
[IdlInterface("WebGLRenderbuffer", WebGLSpecs.WebGL1 + "#5.7")]
public sealed class WebGLRenderbuffer : WebGLObject
{
    internal WebGLRenderbuffer(WebGLRenderingContextBase context)
        : base(context)
    {
    }

    /// <summary>The image of the renderbuffer, or null before <c>renderbufferStorage</c>.</summary>
    internal WebGLImage? Image { get; set; }

    /// <summary>The number of samples given by <c>renderbufferStorageMultisample</c>.</summary>
    internal int Samples { get; set; }
}

/// <summary>A shader of a WebGL context (https://registry.khronos.org/webgl/specs/latest/1.0/#5.8).</summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.8"/>
[IdlInterface("WebGLShader", WebGLSpecs.WebGL1 + "#5.8")]
public sealed class WebGLShader : WebGLObject
{
    internal WebGLShader(WebGLRenderingContextBase context, uint type)
        : base(context)
    {
        Type = type;
    }

    /// <summary>The type of the shader: <c>VERTEX_SHADER</c> or <c>FRAGMENT_SHADER</c>.</summary>
    internal uint Type { get; }

    /// <summary>The source given by <c>shaderSource</c>.</summary>
    internal string Source { get; set; } = "";

    /// <summary>The result of the last compilation, or null before the first compilation.</summary>
    internal GlslShader? Compiled { get; set; }

    /// <summary>The number of the programs the shader is attached to: a deleted shader is only deleted when it is detached.</summary>
    internal int AttachCount { get; set; }
}

/// <summary>A texture of a WebGL context (https://registry.khronos.org/webgl/specs/latest/1.0/#5.9).</summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.9"/>
[IdlInterface("WebGLTexture", WebGLSpecs.WebGL1 + "#5.9")]
public sealed class WebGLTexture : WebGLObject
{
    internal WebGLTexture(WebGLRenderingContextBase context)
        : base(context)
    {
    }

    /// <summary>The target of the texture: 0 until it is bound the first time.</summary>
    internal uint Target { get; set; }

    /// <summary>The images of the texture, by face (6 for a cube map, else 1) and level.</summary>
    internal Dictionary<(int Face, int Level), WebGLImage> Images { get; } = [];

    /// <summary>The parameters of the texture.</summary>
    internal WebGLSamplerState Parameters { get; } = new();

    /// <summary>The number of levels of the immutable storage given by <c>texStorage2D</c> or <c>texStorage3D</c>, or 0 when it is mutable.</summary>
    internal int ImmutableLevels { get; set; }

    /// <summary>The internal format of the immutable storage.</summary>
    internal uint ImmutableFormat { get; set; }
}

/// <summary>The location of a uniform variable in a linked program (https://registry.khronos.org/webgl/specs/latest/1.0/#5.10).</summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.10"/>
[IdlInterface("WebGLUniformLocation", WebGLSpecs.WebGL1 + "#5.10")]
public sealed class WebGLUniformLocation
{
    internal WebGLUniformLocation(WebGLProgram program, int linkCount, GlslUniformLocation location)
    {
        Program = program;
        LinkCount = linkCount;
        Location = location;
    }

    /// <summary>The program of the location.</summary>
    internal WebGLProgram Program { get; }

    /// <summary>The link of the program the location belongs to.</summary>
    internal int LinkCount { get; }

    /// <summary>The location in the linked program.</summary>
    internal GlslUniformLocation Location { get; }
}

/// <summary>The description of an active attribute or uniform of a program (https://registry.khronos.org/webgl/specs/latest/1.0/#5.11).</summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.11"/>
[IdlInterface("WebGLActiveInfo", WebGLSpecs.WebGL1 + "#5.11")]
public sealed class WebGLActiveInfo
{
    internal WebGLActiveInfo(string name, uint type, int size)
    {
        Name = name;
        Type = type;
        Size = size;
    }

    /// <summary>Gets the number of elements of the variable (1 when it is not an array).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.11"/>
    [IdlMember("size", WebGLSpecs.WebGL1 + "#5.11")]
    public int Size { get; }

    /// <summary>Gets the type of the variable (e.g. <c>FLOAT_VEC4</c>).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.11"/>
    [IdlMember("type", WebGLSpecs.WebGL1 + "#5.11")]
    public uint Type { get; }

    /// <summary>Gets the name of the variable (<c>name[0]</c> for an array).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.11"/>
    [IdlMember("name", WebGLSpecs.WebGL1 + "#5.11")]
    public string Name { get; }
}

/// <summary>The range and the precision of a precision qualifier of a shader type (https://registry.khronos.org/webgl/specs/latest/1.0/#5.12).</summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.12"/>
[IdlInterface("WebGLShaderPrecisionFormat", WebGLSpecs.WebGL1 + "#5.12")]
public sealed class WebGLShaderPrecisionFormat
{
    internal WebGLShaderPrecisionFormat(int rangeMin, int rangeMax, int precision)
    {
        RangeMin = rangeMin;
        RangeMax = rangeMax;
        Precision = precision;
    }

    /// <summary>Gets the base 2 logarithm of the absolute value of the smallest representable value.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.12"/>
    [IdlMember("rangeMin", WebGLSpecs.WebGL1 + "#5.12")]
    public int RangeMin { get; }

    /// <summary>Gets the base 2 logarithm of the absolute value of the largest representable value.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.12"/>
    [IdlMember("rangeMax", WebGLSpecs.WebGL1 + "#5.12")]
    public int RangeMax { get; }

    /// <summary>Gets the number of bits of precision.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.12"/>
    [IdlMember("precision", WebGLSpecs.WebGL1 + "#5.12")]
    public int Precision { get; }
}

/// <summary>A query of a WebGL 2 context (https://registry.khronos.org/webgl/specs/latest/2.0/#3.2).</summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.2"/>
[IdlInterface("WebGLQuery", WebGLSpecs.WebGL2 + "#3.2")]
public sealed class WebGLQuery : WebGLObject
{
    internal WebGLQuery(WebGLRenderingContextBase context)
        : base(context)
    {
    }

    /// <summary>The target of the query: 0 until it is begun the first time.</summary>
    internal uint Target { get; set; }

    /// <summary>The result of the query.</summary>
    internal long Result { get; set; }

    /// <summary>Whether the result is available: as in the browsers, not before the next task.</summary>
    internal bool ResultAvailable { get; set; }
}

/// <summary>A sampler of a WebGL 2 context (https://registry.khronos.org/webgl/specs/latest/2.0/#3.3).</summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.3"/>
[IdlInterface("WebGLSampler", WebGLSpecs.WebGL2 + "#3.3")]
public sealed class WebGLSampler : WebGLObject
{
    internal WebGLSampler(WebGLRenderingContextBase context)
        : base(context)
    {
    }

    /// <summary>The parameters of the sampler.</summary>
    internal WebGLSamplerState Parameters { get; } = new();
}

/// <summary>A sync object of a WebGL 2 context (https://registry.khronos.org/webgl/specs/latest/2.0/#3.4).</summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.4"/>
[IdlInterface("WebGLSync", WebGLSpecs.WebGL2 + "#3.4")]
public sealed class WebGLSync : WebGLObject
{
    internal WebGLSync(WebGLRenderingContextBase context)
        : base(context)
    {
    }

    /// <summary>Whether the sync object is signaled: as in the browsers, not before the next task.</summary>
    internal bool Signaled { get; set; }
}

/// <summary>A transform feedback object of a WebGL 2 context (https://registry.khronos.org/webgl/specs/latest/2.0/#3.5).</summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.5"/>
[IdlInterface("WebGLTransformFeedback", WebGLSpecs.WebGL2 + "#3.5")]
public sealed class WebGLTransformFeedback : WebGLObject
{
    internal WebGLTransformFeedback(WebGLRenderingContextBase context)
        : base(context)
    {
    }

    /// <summary>Whether the transform feedback is active (between <c>beginTransformFeedback</c> and <c>endTransformFeedback</c>).</summary>
    internal bool Active { get; set; }

    /// <summary>Whether the transform feedback is paused.</summary>
    internal bool Paused { get; set; }

    /// <summary>The program used when the transform feedback was begun.</summary>
    internal WebGLProgram? Program { get; set; }

    /// <summary>The primitives that are captured: <c>POINTS</c>, <c>LINES</c> or <c>TRIANGLES</c>.</summary>
    internal uint PrimitiveMode { get; set; }

    /// <summary>The number of bytes written to each buffer since the transform feedback was begun.</summary>
    internal long[] WrittenBytes { get; } = new long[WebGLLimits.MaxTransformFeedbackSeparateAttribs];

    /// <summary>The buffers bound to the indexed <c>TRANSFORM_FEEDBACK_BUFFER</c> binding points.</summary>
    internal WebGLIndexedBinding[] Buffers { get; } = new WebGLIndexedBinding[WebGLLimits.MaxTransformFeedbackSeparateAttribs];
}

/// <summary>A vertex array object of a WebGL 2 context (https://registry.khronos.org/webgl/specs/latest/2.0/#3.6).</summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.6"/>
[IdlInterface("WebGLVertexArrayObject", WebGLSpecs.WebGL2 + "#3.6")]
public sealed class WebGLVertexArrayObject : WebGLObject, IWebGLVertexArray
{
    internal WebGLVertexArrayObject(WebGLRenderingContextBase context)
        : base(context)
    {
        State = new WebGLVertexArrayState();
    }

    /// <summary>The vertex attribute arrays and the element array buffer.</summary>
    internal WebGLVertexArrayState State { get; }

    WebGLVertexArrayState IWebGLVertexArray.State => State;
}

/// <summary>The initialization dictionary of a <see cref="WebGLContextEvent"/> (https://registry.khronos.org/webgl/specs/latest/1.0/#5.15).</summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.15"/>
[IdlInterface("WebGLContextEventInit", WebGLSpecs.WebGL1 + "#5.15")]
public sealed class WebGLContextEventInit : EventInit
{
    /// <summary>Gets the message of the event.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.15"/>
    [IdlMember("statusMessage", WebGLSpecs.WebGL1 + "#5.15")]
    public string StatusMessage { get; init; } = "";
}

/// <summary>
/// The event fired at a canvas when its WebGL context is lost (<c>webglcontextlost</c>), restored (<c>webglcontextrestored</c>)
/// or cannot be created (<c>webglcontextcreationerror</c>) (https://registry.khronos.org/webgl/specs/latest/1.0/#5.15).
/// </summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.15"/>
[IdlInterface("WebGLContextEvent", WebGLSpecs.WebGL1 + "#5.15")]
public sealed class WebGLContextEvent : Event
{
    /// <summary>Creates an event with the given type and initialization dictionary.</summary>
    /// <param name="type">The type of the event.</param>
    /// <param name="eventInit">The initialization dictionary.</param>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.15"/>
    [IdlMember("constructor", WebGLSpecs.WebGL1 + "#5.15")]
    public WebGLContextEvent(string type, WebGLContextEventInit? eventInit = null)
        : base(type, eventInit)
    {
        StatusMessage = eventInit?.StatusMessage ?? "";
    }

    /// <summary>Gets the message of the event.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.15"/>
    [IdlMember("statusMessage", WebGLSpecs.WebGL1 + "#5.15")]
    public string StatusMessage { get; }
}
