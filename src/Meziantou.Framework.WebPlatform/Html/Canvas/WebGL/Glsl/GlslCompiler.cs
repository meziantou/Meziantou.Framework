using System.Text;

namespace Meziantou.Framework.WebPlatform.Glsl;

/// <summary>Compiles GLSL ES 1.00 and 3.00 shaders: preprocessing, parsing and type checking, with the restrictions of WebGL.</summary>
internal static class GlslCompiler
{
    /// <summary>The GLSL extensions of WebGL 1 shaders.</summary>
    internal static readonly string[] Version100Extensions = ["GL_OES_standard_derivatives", "GL_EXT_frag_depth", "GL_EXT_shader_texture_lod", "GL_EXT_draw_buffers"];

    internal static readonly HashSet<string> Keywords100 = new(StringComparer.Ordinal)
    {
        "attribute", "const", "uniform", "varying", "break", "continue", "do", "for", "while", "if", "else", "in", "out", "inout",
        "float", "int", "void", "bool", "true", "false", "lowp", "mediump", "highp", "precision", "invariant", "discard", "return",
        "mat2", "mat3", "mat4", "vec2", "vec3", "vec4", "ivec2", "ivec3", "ivec4", "bvec2", "bvec3", "bvec4", "sampler2D", "samplerCube", "struct",
    };

    internal static readonly HashSet<string> Reserved100 = new(StringComparer.Ordinal)
    {
        "asm", "class", "union", "enum", "typedef", "template", "this", "packed", "goto", "switch", "default", "inline", "noinline", "volatile",
        "public", "static", "extern", "external", "interface", "flat", "long", "short", "double", "half", "fixed", "unsigned", "superp", "input",
        "output", "hvec2", "hvec3", "hvec4", "dvec2", "dvec3", "dvec4", "fvec2", "fvec3", "fvec4", "sampler1D", "sampler3D", "sampler1DShadow",
        "sampler2DShadow", "sampler2DRect", "sampler3DRect", "sampler2DRectShadow", "sizeof", "cast", "namespace", "using",
    };

    internal static readonly HashSet<string> Keywords300 = new(StringComparer.Ordinal)
    {
        "const", "uniform", "layout", "centroid", "flat", "smooth", "break", "continue", "do", "for", "while", "switch", "case", "default", "if", "else",
        "in", "out", "inout", "float", "int", "void", "bool", "true", "false", "invariant", "discard", "return", "mat2", "mat3", "mat4",
        "mat2x2", "mat2x3", "mat2x4", "mat3x2", "mat3x3", "mat3x4", "mat4x2", "mat4x3", "mat4x4", "vec2", "vec3", "vec4", "ivec2", "ivec3", "ivec4",
        "bvec2", "bvec3", "bvec4", "uint", "uvec2", "uvec3", "uvec4", "lowp", "mediump", "highp", "precision", "sampler2D", "sampler3D", "samplerCube",
        "sampler2DShadow", "samplerCubeShadow", "sampler2DArray", "sampler2DArrayShadow", "isampler2D", "isampler3D", "isamplerCube", "isampler2DArray",
        "usampler2D", "usampler3D", "usamplerCube", "usampler2DArray", "struct",
    };

    internal static readonly HashSet<string> Reserved300 = new(StringComparer.Ordinal)
    {
        "attribute", "varying", "coherent", "volatile", "restrict", "readonly", "writeonly", "resource", "atomic_uint", "noperspective", "patch", "sample",
        "subroutine", "common", "partition", "active", "asm", "class", "union", "enum", "typedef", "template", "this", "goto", "inline", "noinline",
        "public", "static", "extern", "external", "interface", "long", "short", "double", "half", "fixed", "unsigned", "superp", "input", "output",
        "hvec2", "hvec3", "hvec4", "dvec2", "dvec3", "dvec4", "fvec2", "fvec3", "fvec4", "sampler3DRect", "filter", "image1D", "image2D", "image3D",
        "imageCube", "iimage1D", "iimage2D", "iimage3D", "iimageCube", "uimage1D", "uimage2D", "uimage3D", "uimageCube", "image1DArray", "image2DArray",
        "iimage1DArray", "iimage2DArray", "uimage1DArray", "uimage2DArray", "imageBuffer", "iimageBuffer", "uimageBuffer", "sampler1D", "sampler1DShadow",
        "sampler1DArray", "sampler1DArrayShadow", "isampler1D", "isampler1DArray", "usampler1D", "usampler1DArray", "sampler2DRect", "sampler2DRectShadow",
        "isampler2DRect", "usampler2DRect", "samplerBuffer", "isamplerBuffer", "usamplerBuffer", "sampler2DMS", "isampler2DMS", "usampler2DMS",
        "sampler2DMSArray", "isampler2DMSArray", "usampler2DMSArray", "sizeof", "cast", "namespace", "using",
    };

    /// <summary>Compiles a shader. Never throws: the errors are reported in the info log.</summary>
    public static GlslShader Compile(string source, GlslShaderStage stage, GlslCompileOptions options)
    {
        var diagnostics = new GlslDiagnostics();
        var version = 100;
        var translated = "";
        try
        {
            var preprocessed = GlslPreprocessor.Run(source, stage, options, diagnostics);
            version = preprocessed.Version;
            translated = FormatTokens(preprocessed.Tokens);
            var unit = GlslParser.Parse(preprocessed, stage, options, diagnostics);
            if (diagnostics.HasErrors)
                return new GlslShader(stage, success: false, diagnostics.Log, version, translated, unit: null, options);

            return new GlslShader(stage, success: true, diagnostics.Log, version, translated, unit, options);
        }
        catch (GlslCompileException)
        {
            return new GlslShader(stage, success: false, diagnostics.Log, version, translated, unit: null, options);
        }
    }

    private static string FormatTokens(List<GlslToken> tokens)
    {
        var sb = new StringBuilder();
        var line = tokens.Count > 0 ? tokens[0].Line : 0;
        foreach (var token in tokens)
        {
            if (token.Line != line)
            {
                sb.Append('\n');
                line = token.Line;
            }
            else if (sb.Length > 0 && sb[^1] != '\n')
            {
                sb.Append(' ');
            }

            sb.Append(token.Text);
        }

        if (sb.Length > 0)
            sb.Append('\n');

        return sb.ToString();
    }
}
