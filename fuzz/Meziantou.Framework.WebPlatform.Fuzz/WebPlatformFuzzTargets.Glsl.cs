using System.Numerics;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Glsl;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the GLSL ES compiler, linker and interpreter of WebGL. The input is a shader, or a vertex and a fragment shader
/// separated by a <c>---</c> line. The shaders are compiled for WebGL 1 and WebGL 2: the compilation never throws, a failure
/// has an info log, and the result is deterministic. The shaders that compile are linked (with a trivial shader of the other
/// stage when needed), and the programs that link run a vertex and a fragment
/// invocation within the budget of a draw call: the same invocation costs the same work.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private static string[] GlslTokens =>
    [
        "#version 300 es\n", "#version 100\n", "#define ", "#undef ", "#if ", "#ifdef ", "#ifndef ", "#elif ", "#else\n", "#endif\n", "#extension ", " : enable\n",
        " : require\n", "#pragma ", "#line ", "#error ", "defined", "__LINE__", "__FILE__", "__VERSION__", "GL_ES", "GL_OES_standard_derivatives", "GL_EXT_draw_buffers",
        "GL_EXT_frag_depth", "GL_EXT_shader_texture_lod", "\n---\n", "precision ", "highp ", "mediump ", "lowp ", "attribute ", "varying ", "uniform ", "const ", "in ", "out ",
        "inout ", "flat ", "smooth ", "centroid ", "invariant ", "layout(location = 0) ", "layout(std140) ", "row_major", "struct ", "void ", "float ", "int ", "uint ", "bool ",
        "vec2", "vec3", "vec4", "ivec2", "ivec4", "uvec4", "bvec3", "mat2", "mat3", "mat4", "mat2x3", "mat4x2", "sampler2D ", "samplerCube ", "sampler3D ", "sampler2DArray ",
        "isampler2D ", "usampler2D ", "sampler2DShadow ", "main", "void main() {", "}", "return", "discard;", "if (", "else", "for (int i = 0; i < 4; i++)", "while (",
        "do {", "switch (", "case 1:", "default:", "break;", "continue;", "gl_Position", "gl_PointSize", "gl_FragColor", "gl_FragData[0]", "gl_FragCoord", "gl_FragDepth",
        "gl_FragDepthEXT", "gl_FrontFacing", "gl_PointCoord", "gl_VertexID", "gl_InstanceID", "gl_DepthRange.near", "gl_MaxDrawBuffers", "texture2D(", "texture(", "textureLod(",
        "textureProj(", "texelFetch(", "textureSize(", "textureOffset(", "dFdx(", "sin(", "pow(", "clamp(", "mix(", "dot(", "normalize(", "inverse(", "transpose(",
        "determinant(", "outerProduct(", "packHalf2x16(", "floatBitsToInt(", "modf(", ".xyzw", ".rgb", ".length()", "[0]", "[1]", "(", ")", "{", "}", "[", "]", ";", ",", ".",
        "+", "-", "*", "/", "%", "<<", ">>", "&", "|", "^", "~", "!", "&&", "||", "^^", "==", "!=", "<", ">=", "?", ":", "=", "+=", "*=", "++", "--", "0", "1", "1.0", "0.5",
        "1e10", "0x7FFFFFFF", "4294967295u", "true", "false",
    ];

    /// <summary>The work of the invocations of the target: the loops stop quickly.</summary>
    private const long GlslDrawBudget = 1_000_000;

    [FuzzTarget("webplatform-glsl")]
    [FuzzSeedSource(nameof(GetGlslSeeds))]
    [FuzzDictionary(nameof(GlslTokens))]
    public static void GlslShaders(string source)
    {
        var separator = source.IndexOf("\n---\n", StringComparison.Ordinal);
        var vertexSource = separator < 0 ? source : source[..separator];
        var fragmentSource = separator < 0 ? source : source[(separator + 5)..];
        foreach (var isWebGL2 in (ReadOnlySpan<bool>)[false, true])
        {
            var options = new GlslCompileOptions
            {
                IsWebGL2 = isWebGL2,
                MaxDrawBuffers = 4,
                EnabledExtensions = new HashSet<string>(StringComparer.Ordinal) { "OES_standard_derivatives", "EXT_frag_depth", "EXT_shader_texture_lod", "WEBGL_draw_buffers" },
            };

            var vertex = CompileGlsl(vertexSource, GlslShaderStage.Vertex, options);
            var fragment = CompileGlsl(fragmentSource, GlslShaderStage.Fragment, options);
            if (vertex.Success && fragment.Success)
                LinkAndRunGlsl(vertex, fragment);

            if (vertex.Success)
                LinkAndRunGlsl(vertex, CompileGlsl(vertex.Version == 300 ? "#version 300 es\nvoid main() { }" : "void main() { }", GlslShaderStage.Fragment, options));

            if (fragment.Success)
                LinkAndRunGlsl(CompileGlsl(fragment.Version == 300 ? "#version 300 es\nvoid main() { gl_Position = vec4(0.0); }" : "void main() { gl_Position = vec4(0.0); }", GlslShaderStage.Vertex, options), fragment);
        }
    }

    private static GlslShader CompileGlsl(string source, GlslShaderStage stage, GlslCompileOptions options)
    {
        var shader = GlslCompiler.Compile(source, stage, options);
        FuzzAssert.True(shader.Success || shader.InfoLog.Contains("ERROR", StringComparison.Ordinal), "A failed compilation has no error in its info log");
        FuzzAssert.True(shader.Version is 100 or 300, $"Invalid version {shader.Version}");
        var again = GlslCompiler.Compile(source, stage, options);
        FuzzAssert.Equal(shader.Success, again.Success, "The compilation is not deterministic");
        FuzzAssert.Equal(shader.InfoLog, again.InfoLog, "The info log is not deterministic");
        FuzzAssert.Equal(shader.TranslatedSource, again.TranslatedSource, "The translated source is not deterministic");
        return shader;
    }

    private static void LinkAndRunGlsl(GlslShader vertex, GlslShader fragment)
    {
        if (!vertex.Success || !fragment.Success)
            return;

        var program = GlslLinker.Link(vertex, fragment, new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1 }, 16);
        if (!program.Success)
        {
            FuzzAssert.True(program.InfoLog.Length > 0, "A failed link has no info log");
            return;
        }

        foreach (var uniform in program.ActiveUniforms)
        {
            if (uniform.BlockIndex >= 0)
            {
                FuzzAssert.True(uniform.BlockIndex < program.UniformBlocks.Count, $"Invalid block index of {uniform.Name}");
                FuzzAssert.True(program.GetUniformLocation(uniform.Name) is null, $"A block member has a location: {uniform.Name}");
                continue;
            }

            var location = program.GetUniformLocation(uniform.Name);
            FuzzAssert.True(location is not null, $"An active uniform has no location: {uniform.Name}");
            FuzzAssert.Equal(uniform.GLType, location.GLType, $"The type of the location of {uniform.Name} differs");
            program.SetUniform(location, new float[location.ComponentCount * location.RemainingArrayElements]);
            FuzzAssert.Equal(location.ComponentCount, program.GetUniformValue(location).Length, $"The value of {uniform.Name} has the wrong size");
        }

        foreach (var attribute in program.ActiveAttributes)
            FuzzAssert.Equal(attribute.Location, program.GetAttributeLocation(attribute.Name), $"The location of the attribute {attribute.Name} differs");

        var environment = new GlslFuzzEnvironment();
        var work = GetWork(program, environment);
        FuzzAssert.Equal(work, GetWork(program, environment), "The work of the invocations is not deterministic");
        if (work is null)
            return;

        program.BeginDraw(new WorkBudget(GlslDrawBudget, checkInterrupt: null));
        var output = program.RunVertex([], 0, 0, environment);
        FuzzAssert.Equal(program.VaryingComponentCount, output.Varyings.Length, "The vertex output has the wrong number of varyings");
        FuzzAssert.Equal(program.VaryingComponentCount, program.VaryingIsFlat.Length, "The flat flags have the wrong length");
        var fragmentOutput = program.RunFragment(output.Varyings, new GlslFragmentInput(new Vector4(0.5f, 0.5f, 0.5f, 1), FrontFacing: true, new Vector2(0.5f)), environment);
        FuzzAssert.True(fragmentOutput.Discarded || fragmentOutput.Colors.Length > 0, "The fragment output has no color");
    }

    /// <summary>The work of a vertex and of a fragment invocation, or null when it exceeds the budget.</summary>
    private static long? GetWork(GlslProgram program, GlslFuzzEnvironment environment)
    {
        var budget = new WorkBudget(GlslDrawBudget, checkInterrupt: null);
        program.BeginDraw(budget);
        try
        {
            var output = program.RunVertex([], 0, 0, environment);
            program.RunFragment(output.Varyings, new GlslFragmentInput(new Vector4(0.5f, 0.5f, 0.5f, 1), FrontFacing: true, new Vector2(0.5f)), environment);
        }
        catch (WorkBudgetExceededException)
        {
            return null;
        }

        var work = GlslDrawBudget - budget.Remaining;
        FuzzAssert.True(work is >= 2 and <= GlslDrawBudget, $"Invalid work: {work}");
        return work;
    }

    private sealed class GlslFuzzEnvironment : IGlslEnvironment
    {
        private readonly byte[] _blockData = new byte[256];

        public Vector4 Sample(int unit, int samplerType, ReadOnlySpan<float> coords, float? lod, float bias, float? compare, ReadOnlySpan<int> offset) => new(0.25f, 0.5f, 0.75f, 1);

        public (int Width, int Height, int Depth) TextureSize(int unit, int samplerType, int lod) => (1, 1, 1);

        public Vector4 TexelFetch(int unit, int samplerType, int x, int y, int z, int lod) => Vector4.One;

        public ReadOnlySpan<byte> GetUniformBlockData(int bindingPoint) => _blockData;
    }
}
