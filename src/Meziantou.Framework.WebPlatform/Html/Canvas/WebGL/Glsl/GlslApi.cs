using System.Numerics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Glsl;

/// <summary>The stage of a shader.</summary>
internal enum GlslShaderStage
{
    Vertex,
    Fragment,
}

/// <summary>The kind of the components of a generic vertex attribute value.</summary>
internal enum GlslScalarKind
{
    Float,
    Int,
    UInt,
}

/// <summary>The options of the compilation of a shader: the WebGL version, the enabled extensions and the implementation limits.</summary>
internal sealed class GlslCompileOptions
{
    /// <summary>Gets whether the context is a WebGL 2 context (<c>#version 300 es</c> is accepted).</summary>
    public bool IsWebGL2 { get; init; }

    /// <summary>Gets the extensions enabled by <c>getExtension</c> (WebGL names such as <c>OES_standard_derivatives</c>, or the GLSL names).</summary>
    public IReadOnlySet<string> EnabledExtensions { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Gets the value of <c>gl_MaxDrawBuffers</c>.</summary>
    public int MaxDrawBuffers { get; init; } = 1;

    /// <summary>Gets the value of <c>gl_MaxVertexAttribs</c>.</summary>
    public int MaxVertexAttribs { get; init; } = 16;

    /// <summary>Gets the value of <c>gl_MaxVertexUniformVectors</c>.</summary>
    public int MaxVertexUniformVectors { get; init; } = 256;

    /// <summary>Gets the value of <c>gl_MaxFragmentUniformVectors</c>.</summary>
    public int MaxFragmentUniformVectors { get; init; } = 224;

    /// <summary>Gets the value of <c>gl_MaxVaryingVectors</c> (ES 1.00) and <c>gl_MaxFragmentInputVectors</c> (ES 3.00; <c>gl_MaxVertexOutputVectors</c> is one more).</summary>
    public int MaxVaryingVectors { get; init; } = 15;

    /// <summary>Gets the value of <c>gl_MaxVertexTextureImageUnits</c>.</summary>
    public int MaxVertexTextureImageUnits { get; init; } = 16;

    /// <summary>Gets the value of <c>gl_MaxTextureImageUnits</c>.</summary>
    public int MaxTextureImageUnits { get; init; } = 16;

    /// <summary>Gets the value of <c>gl_MaxCombinedTextureImageUnits</c>.</summary>
    public int MaxCombinedTextureImageUnits { get; init; } = 32;

    /// <summary>Gets the value of <c>gl_MinProgramTexelOffset</c>.</summary>
    public int MinProgramTexelOffset { get; init; } = -8;

    /// <summary>Gets the value of <c>gl_MaxProgramTexelOffset</c>.</summary>
    public int MaxProgramTexelOffset { get; init; } = 7;

    /// <summary>Gets whether an extension is enabled, by its WebGL name or its GLSL name.</summary>
    internal bool IsExtensionEnabled(string glslName)
    {
        if (EnabledExtensions.Contains(glslName))
            return true;

        var webglName = glslName switch
        {
            "GL_OES_standard_derivatives" => "OES_standard_derivatives",
            "GL_EXT_frag_depth" => "EXT_frag_depth",
            "GL_EXT_shader_texture_lod" => "EXT_shader_texture_lod",
            "GL_EXT_draw_buffers" => "WEBGL_draw_buffers",
            _ => null,
        };

        return webglName is not null && EnabledExtensions.Contains(webglName);
    }
}

/// <summary>A compiled shader: the result of <see cref="GlslCompiler.Compile"/>.</summary>
internal sealed class GlslShader
{
    internal GlslShader(GlslShaderStage stage, bool success, string infoLog, int version, string translatedSource, GlslTranslationUnit? unit, GlslCompileOptions options)
    {
        Stage = stage;
        Success = success;
        InfoLog = infoLog;
        Version = version;
        TranslatedSource = translatedSource;
        Unit = unit;
        Options = options;
    }

    public GlslShaderStage Stage { get; }

    public bool Success { get; }

    /// <summary>Gets the errors and the warnings (<c>ERROR: 0:3: 'foo' : undeclared identifier</c>), or an empty string.</summary>
    public string InfoLog { get; }

    /// <summary>Gets the version of the shader: 100 or 300.</summary>
    public int Version { get; }

    /// <summary>Gets the preprocessed source (WEBGL_debug_shaders).</summary>
    public string TranslatedSource { get; }

    internal GlslTranslationUnit? Unit { get; }

    internal GlslCompileOptions Options { get; }
}

/// <summary>An active attribute, or a transform feedback varying.</summary>
internal sealed record GlslActiveVariable(string Name, int GLType, int Size, int Location);

/// <summary>An active uniform (GL naming: <c>a[0]</c> for arrays, <c>s.f</c> for the fields of structures, <c>Block.member</c> for the members of a block with an instance name).</summary>
internal sealed record GlslActiveUniform(string Name, int GLType, int Size, int BlockIndex, int Offset, int ArrayStride, int MatrixStride, bool IsRowMajor);

/// <summary>An active uniform block (std140 layout).</summary>
internal sealed record GlslUniformBlock(string Name, int DataSize, IReadOnlyList<int> ActiveUniformIndices, bool ReferencedByVertexShader, bool ReferencedByFragmentShader);

/// <summary>An output of the fragment shader.</summary>
internal sealed record GlslFragmentOutputInfo(string Name, int Location, int GLType, int ArraySize);

/// <summary>The value of a generic vertex attribute. <see cref="Kind"/> tells which fields hold the value; the unsigned values are stored bit-reinterpreted in <see cref="IX"/>..<see cref="IW"/>.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct GlslAttributeValue(GlslScalarKind Kind, float X, float Y, float Z, float W, int IX, int IY, int IZ, int IW);

/// <summary>The built-in inputs of a fragment shader invocation.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct GlslFragmentInput(Vector4 FragCoord, bool FrontFacing, Vector2 PointCoord);

/// <summary>The outputs of a vertex shader invocation.</summary>
internal sealed class GlslVertexOutput
{
    public Vector4 Position;
    public float PointSize;

    /// <summary>The varyings (<see cref="GlslProgram.VaryingComponentCount"/> components); the integer varyings are stored as bit patterns (<see cref="BitConverter.Int32BitsToSingle"/>).</summary>
    public float[] Varyings = [];
}

/// <summary>The outputs of a fragment shader invocation.</summary>
internal sealed class GlslFragmentOutput
{
    public bool Discarded;

    public float? FragDepth;

    /// <summary>The colors, by location; the components of the integer outputs are stored as bit patterns.</summary>
    public Vector4[] Colors = [];

    /// <summary>Whether an output is declared at a location.</summary>
    public bool[] Written = [];
}

/// <summary>The services a shader invocation uses: the textures and the uniform buffers.</summary>
internal interface IGlslEnvironment
{
    /// <summary>
    /// Samples a texture. <paramref name="unit"/> is the value of the sampler (the texture unit), <paramref name="samplerType"/> the
    /// GL type of the sampler. <paramref name="coords"/>: (s, t) for 2D, (s, t, r) for 3D and cube, (s, t, layer) for 2D arrays;
    /// projective lookups are already divided. <paramref name="lod"/> is the explicit level of detail, or null (implicit, with
    /// <paramref name="bias"/>). <paramref name="compare"/> is the reference of the shadow samplers. <paramref name="offset"/> is empty
    /// or holds the texel offset. The integer samplers return their integer components bit-reinterpreted in the floats.
    /// </summary>
    Vector4 Sample(int unit, int samplerType, ReadOnlySpan<float> coords, float? lod, float bias, float? compare, ReadOnlySpan<int> offset);

    /// <summary>Gets the size of a level of a texture (<c>textureSize</c>).</summary>
    (int Width, int Height, int Depth) TextureSize(int unit, int samplerType, int lod);

    /// <summary>Fetches a texel (<c>texelFetch</c>); the integer samplers return bit patterns.</summary>
    Vector4 TexelFetch(int unit, int samplerType, int x, int y, int z, int lod);

    /// <summary>Gets the std140 data of the buffer bound to a uniform buffer binding point (range applied), or an empty span.</summary>
    ReadOnlySpan<byte> GetUniformBlockData(int bindingPoint);
}

/// <summary>A location of a uniform (an element of an array uniform).</summary>
internal sealed class GlslUniformLocation
{
    internal GlslUniformLocation(GlslUniformInfo uniform, int element)
    {
        Uniform = uniform;
        Element = element;
    }

    internal GlslUniformInfo Uniform { get; }

    internal int Element { get; }

    /// <summary>Gets the GL type of the leaf type.</summary>
    public int GLType => Uniform.Type.GLType;

    /// <summary>Gets the number of array elements from this location to the end of the array (1 for non-arrays).</summary>
    public int RemainingArrayElements => Math.Max(Uniform.ArrayLength, 1) - Element;

    /// <summary>Gets whether the uniform is a sampler.</summary>
    public bool IsSampler => Uniform.Type.BaseType == GlslBaseType.Sampler;

    /// <summary>Gets whether the uniform is an array.</summary>
    public bool IsArray => Uniform.ArrayLength > 0;

    /// <summary>Gets the number of components of an element.</summary>
    public int ComponentCount => Uniform.Type.SlotCount;
}
