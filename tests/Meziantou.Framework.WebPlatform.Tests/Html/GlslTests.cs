using System.Numerics;
using Meziantou.Framework.WebPlatform.Glsl;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Tests.Html;

/// <summary>The GLSL ES front end, linker and interpreter of the WebGL contexts.</summary>
public sealed class GlslTests
{
    private const string SimpleVertex = "attribute vec2 p; void main() { gl_Position = vec4(p, 0, 1); }";
    private const string SimpleFragment = "void main() { gl_FragColor = vec4(1, 0, 0, 1); }";

    private static readonly GlslCompileOptions WebGL1 = new();
    private static readonly GlslCompileOptions WebGL2 = new() { IsWebGL2 = true, MaxDrawBuffers = 4 };

    private static GlslShader Compile(string source, GlslShaderStage stage, GlslCompileOptions? options = null) => GlslCompiler.Compile(source, stage, options ?? WebGL1);

    private static GlslShader CompileOk(string source, GlslShaderStage stage, GlslCompileOptions? options = null)
    {
        var shader = Compile(source, stage, options);
        Assert.True(shader.Success, shader.InfoLog);
        return shader;
    }

    private static GlslProgram Link(string vertex, string fragment, GlslCompileOptions? options = null, IReadOnlyDictionary<string, int>? bound = null)
    {
        var vs = CompileOk(vertex, GlslShaderStage.Vertex, options);
        var fs = CompileOk(fragment, GlslShaderStage.Fragment, options);
        return GlslLinker.Link(vs, fs, bound ?? new Dictionary<string, int>(StringComparer.Ordinal), 16);
    }

    private static GlslProgram LinkOk(string vertex, string fragment, GlslCompileOptions? options = null, IReadOnlyDictionary<string, int>? bound = null)
    {
        var program = Link(vertex, fragment, options, bound);
        Assert.True(program.Success, program.InfoLog);
        return program;
    }

    private static string CompileError(string source, GlslShaderStage stage, GlslCompileOptions? options = null)
    {
        var shader = Compile(source, stage, options);
        Assert.False(shader.Success);
        Assert.StartsWith("ERROR: ", shader.InfoLog, StringComparison.Ordinal);
        return shader.InfoLog;
    }

    /// <summary>Runs a fragment shader that writes gl_FragColor (or o) with constant inputs.</summary>
    private static Vector4 RunFragmentColor(GlslProgram program, IGlslEnvironment? environment = null, float[]? varyings = null)
    {
        var output = program.RunFragment(varyings ?? new float[program.VaryingComponentCount], new GlslFragmentInput(new Vector4(0.5f, 0.5f, 0.5f, 1), FrontFacing: true, Vector2.Zero), environment ?? new TestEnvironment());
        Assert.False(output.Discarded);
        return output.Colors[0];
    }

    private static void AssertColor(Vector4 expected, Vector4 actual)
    {
        Assert.Equal(expected.X, actual.X, 0.0001f);
        Assert.Equal(expected.Y, actual.Y, 0.0001f);
        Assert.Equal(expected.Z, actual.Z, 0.0001f);
        Assert.Equal(expected.W, actual.W, 0.0001f);
    }

    private static Vector4 Evaluate(string expression, GlslCompileOptions? options = null)
    {
        var version = options?.IsWebGL2 == true ? "#version 300 es\n" : "";
        var output = options?.IsWebGL2 == true ? "out vec4 o;\n" : "";
        var target = options?.IsWebGL2 == true ? "o" : "gl_FragColor";
        var fragment = version + "precision highp float;\nprecision highp int;\n" + output + "void main() { " + target + " = " + expression + "; }";
        var vertex = version + "void main() { gl_Position = vec4(0.0); }";
        var program = LinkOk(vertex, fragment, options);
        return RunFragmentColor(program);
    }

    private sealed class TestEnvironment : IGlslEnvironment
    {
        public byte[] BlockData { get; set; } = [];

        public Vector4 Sample(int unit, int samplerType, ReadOnlySpan<float> coords, float? lod, float bias, float? compare, ReadOnlySpan<int> offset)
            => new(coords[0], coords.Length > 1 ? coords[1] : 0, unit, lod ?? -1);

        public (int Width, int Height, int Depth) TextureSize(int unit, int samplerType, int lod) => (16 >> lod, 8 >> lod, 1);

        public Vector4 TexelFetch(int unit, int samplerType, int x, int y, int z, int lod) => new(x, y, z, lod);

        public ReadOnlySpan<byte> GetUniformBlockData(int bindingPoint) => BlockData;
    }

    [Fact]
    public void Compile_WptShaders()
    {
        CompileOk(SimpleVertex, GlslShaderStage.Vertex);
        CompileOk(SimpleFragment, GlslShaderStage.Fragment);
        CompileOk("void main() { gl_Position = vec4(0.0, 0.0, 0.0, 1.0); gl_PointSize = 1.0; }", GlslShaderStage.Vertex);
        CompileOk("void main() { gl_FragColor = vec4(1.0); }", GlslShaderStage.Fragment);
        var shader = CompileOk(SimpleVertex, GlslShaderStage.Vertex);
        Assert.Equal(100, shader.Version);
        Assert.Equal("", shader.InfoLog);
    }

    [Fact]
    public void Compile_FragmentFloatWithoutPrecision_Fails()
    {
        var log = CompileError("void main() { float x = 1.0; gl_FragColor = vec4(x); }", GlslShaderStage.Fragment);
        Assert.Contains("No precision specified", log, StringComparison.Ordinal);
        CompileOk("precision mediump float; void main() { float x = 1.0; gl_FragColor = vec4(x); }", GlslShaderStage.Fragment);
    }

    [Fact]
    public void Compile_UndeclaredIdentifier_InfoLog()
    {
        var log = CompileError("void main() {\n gl_Position = vec4(0);\n foo = 1.0;\n}", GlslShaderStage.Vertex);
        Assert.Equal("ERROR: 0:3: 'foo' : undeclared identifier\n", log);
    }

    [Theory]
    [InlineData("void main() { gl_Position = vec4(0) }")]
    [InlineData("void main() { gl_Position = 1.0; }")]
    [InlineData("void f(); void main() { f(); }")]
    [InlineData("void f() { f(); } void main() { f(); }")]
    [InlineData("void main() { int x = 1.0; }")]
    [InlineData("void main() { vec4 v = vec4(1, 2, 3, 4, 5); }")]
    [InlineData("void main() { vec4 v = vec4(1, 2); }")]
    [InlineData("void main() { const float x; }")]
    [InlineData("float webgl_x; void main() { }")]
    [InlineData("float gl_x; void main() { }")]
    [InlineData("float a__b; void main() { }")]
    [InlineData("void main() { float a[2]; a[2] = 1.0; }")]
    [InlineData("void main() { vec2 v; v.xz = vec2(1.0); }")]
    [InlineData("void main() { vec2 v; v.xx = vec2(1.0); }")]
    [InlineData("uniform float u; void main() { u = 1.0; }")]
    [InlineData("void main() { int i = 0; while (i < 2) { i++; } }")]
    [InlineData("void main() { for (int i = 0; i < 4; i++) { i = 2; } }")]
    [InlineData("uniform int n; void main() { for (int i = 0; i < n; i++) { } }")]
    [InlineData("void main() { int x = 1 % 2; }")]
    [InlineData("void main() { uint x = 1u; }")]
    [InlineData("void main() { } void main() { }")]
    [InlineData("void foo() { }")]
    [InlineData("void main() { gl_Position = vec4(0); } $")]
    [InlineData("void main() { gl_Position = vec4(0); } \"")]
    [InlineData("#version 300 es\nvoid main() { }")]
    [InlineData("void main() { float sin = 1.0; gl_Position = vec4(sin(1.0)); }")]
    [InlineData("int f(int x) { return x; } float f(int x) { return 1.0; } void main() { }")]
    public void Compile_InvalidVertexShaders(string source)
    {
        CompileError(source, GlslShaderStage.Vertex);
    }

    [Fact]
    public void Compile_LongIdentifier()
    {
        var name = new string('a', 257);
        CompileError("float " + name + "; void main() { }", GlslShaderStage.Vertex);
        CompileOk("float " + name + "; void main() { }", GlslShaderStage.Vertex, WebGL2);
        CompileOk("float " + new string('a', 256) + "; void main() { }", GlslShaderStage.Vertex);
    }

    [Fact]
    public void Preprocessor_Directives()
    {
        const string Source = """
            #define SIZE 4
            #define ADD(a, b) ((a) + (b))
            #if defined(SIZE) && SIZE > 3 && GL_ES
            const int n = ADD(SIZE, 1);
            #elif 1
            #error unreachable
            #else
            #error unreachable
            #endif
            #ifdef MISSING
            garbage here
            #endif
            #undef SIZE
            #ifndef SIZE
            uniform float values[n];
            #endif
            #pragma optimize(on)
            #line 100
            void main() { gl_Position = vec4(values[0] + float(__LINE__) + float(__VERSION__)); }
            """;
        var shader = CompileOk(Source, GlslShaderStage.Vertex);
        Assert.Contains("uniform float values [ n ] ;", shader.TranslatedSource, StringComparison.Ordinal);
        Assert.Contains("float ( 100 ) + float ( 100 )", shader.TranslatedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Preprocessor_Errors()
    {
        Assert.Contains("error message", CompileError("#error error message\nvoid main() { }", GlslShaderStage.Vertex), StringComparison.Ordinal);
        CompileError("#if UNDEFINED\n#endif\nvoid main() { }", GlslShaderStage.Vertex);
        CompileError("#if 1\nvoid main() { }", GlslShaderStage.Vertex);
        CompileError("#endif\nvoid main() { }", GlslShaderStage.Vertex);
        CompileError("#define GL_FOO 1\nvoid main() { }", GlslShaderStage.Vertex);
        CompileError("#define A 1\n#define A 2\nvoid main() { }", GlslShaderStage.Vertex);
        CompileError("#undef GL_ES\nvoid main() { }", GlslShaderStage.Vertex);
        CompileError("#if 1 / 0\n#endif\nvoid main() { }", GlslShaderStage.Vertex);
        CompileError("#foo\nvoid main() { }", GlslShaderStage.Vertex);
        CompileError("void main() { }\n#version 100", GlslShaderStage.Vertex);
        CompileError("#version 300 es\nvoid main() { }", GlslShaderStage.Vertex);
        CompileError("/* unterminated\nvoid main() { }", GlslShaderStage.Vertex);
        CompileError("#extension GL_OES_standard_derivatives : require\nvoid main() { }", GlslShaderStage.Fragment);
        Assert.StartsWith("WARNING", CompileOk("#extension GL_OES_standard_derivatives : enable\nvoid main() { }", GlslShaderStage.Fragment).InfoLog, StringComparison.Ordinal);
    }

    [Fact]
    public void Preprocessor_RecursiveMacrosTerminate()
    {
        CompileOk("#define foo foo\n#define bar(x) bar(x)\nfloat foo; float baz(float x) { return x; }\nvoid main() { gl_Position = vec4(foo); }", GlslShaderStage.Vertex);
        var exponential = "#define A0 x x\n" + string.Concat(Enumerable.Range(1, 30).Select(i => $"#define A{i} A{i - 1} A{i - 1}\n")) + "A30\nvoid main() { }";
        CompileError(exponential, GlslShaderStage.Vertex);
    }

    [Fact]
    public void Preprocessor_LargeArgumentUsedManyTimesFailsBeforeBuildingTheBody()
    {
        // B13 expands to 16,384 tokens and A uses its parameter 1,000 times: the substituted body would have 16 million tokens
        var source = "#define B0 x x\n"
            + string.Concat(Enumerable.Range(1, 13).Select(i => $"#define B{i} B{i - 1} B{i - 1}\n"))
            + "#define A(x)" + string.Concat(Enumerable.Repeat(" x", 1000)) + "\n"
            + "A(B13)\nvoid main() { }";

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var log = CompileError(source, GlslShaderStage.Vertex);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

        Assert.Contains("macro expansion is too large", log, StringComparison.Ordinal);
        Assert.True(allocated < 256L * 1024 * 1024, $"Allocated {allocated} bytes");
    }

    [Fact]
    public void UnsizedArrayConstructor_LargerThanTheLimitOfTheVariables_IsAnError()
    {
        CompileOk("#version 300 es\nvoid main() { float x = float[](1.0, 2.0)[1]; }", GlslShaderStage.Vertex, WebGL2);

        // 70,000 elements: more slots than a declared variable can have
        var arguments = string.Join(',', Enumerable.Repeat("1.0", 70_000));
        var log = CompileError($"#version 300 es\nvoid main() {{ float x = float[]({arguments})[0]; }}", GlslShaderStage.Vertex, WebGL2);
        Assert.Contains("exceeds implementation-defined limit", log, StringComparison.Ordinal);
    }

    [Fact(DisableParallelization = true)]
    public void Preprocessor_ManyParameters_SubstitutedInLinearTime()
    {
        // The parameter of each token of the body is resolved once, not searched in the list of parameters at each invocation
        // (the names have the same length: comparing them reads their characters)
        const int Count = 30_000;
        var prefix = new string('p', 64);
        var parameters = string.Join(',', Enumerable.Range(0, Count).Select(i => $"{prefix}{i:D5}"));
        var body = string.Concat(Enumerable.Repeat($" {prefix}zzzzz", Count));
        var arguments = string.Join(',', Enumerable.Repeat("1", Count));
        var source = $"#define A({parameters}){body}\n" + string.Concat(Enumerable.Repeat($"A({arguments})\n", 4)) + "void main() { }";

        CpuTimeBudget.Run("Substituting many macro parameters", TimeSpan.FromSeconds(5), () => CompileError(source, GlslShaderStage.Vertex));
    }

    [Fact]
    public void Preprocessor_CommentsAndContinuations()
    {
        CompileOk("// comment é\n/* block\n comment ü */ void main() { gl_Position = vec4(0); }", GlslShaderStage.Vertex);
        CompileOk("#define A \\\n 1.0\nvoid main() { gl_Position = vec4(A); }", GlslShaderStage.Vertex);
    }

    [Fact]
    public void Extensions()
    {
        const string Derivatives = "#extension GL_OES_standard_derivatives : enable\nprecision mediump float; void main() { gl_FragColor = vec4(dFdx(1.0)); }";
        CompileError("precision mediump float; void main() { gl_FragColor = vec4(dFdx(1.0)); }", GlslShaderStage.Fragment);
        var options = new GlslCompileOptions { EnabledExtensions = new HashSet<string>(StringComparer.Ordinal) { "OES_standard_derivatives", "EXT_frag_depth", "WEBGL_draw_buffers" }, MaxDrawBuffers = 4 };
        CompileOk(Derivatives, GlslShaderStage.Fragment, options);
        CompileOk("#ifdef GL_OES_standard_derivatives\n#extension GL_OES_standard_derivatives : require\n#endif\nvoid main() { }", GlslShaderStage.Fragment, options);
        CompileOk("#extension GL_EXT_frag_depth : require\nvoid main() { gl_FragDepthEXT = 0.5; }", GlslShaderStage.Fragment, options);
        var program = LinkOk(SimpleVertex, "#extension GL_EXT_draw_buffers : require\nvoid main() { gl_FragData[0] = vec4(1); gl_FragData[3] = vec4(2); }", options);
        Assert.Single(program.FragmentOutputs);
        Assert.Equal(4, program.FragmentOutputs[0].ArraySize);
        var output = program.RunFragment([], default, new TestEnvironment());
        Assert.Equal(new Vector4(2), output.Colors[3]);
        CompileError("void main() { gl_FragColor = vec4(1); gl_FragData[0] = vec4(1); }", GlslShaderStage.Fragment);
    }

    [Fact]
    public void Version300_Block()
    {
        const string Vertex = """
            #version 300 es
            layout(std140) uniform Globals { mat4 view; vec4 tint; };
            uniform vec4 color;
            out vec4 v_color;
            void main() { gl_Position = view * vec4(0.0, 0.0, 0.0, 1.0) + tint; v_color = color; }
            """;
        const string Fragment = """
            #version 300 es
            precision highp float;
            in vec4 v_color;
            out vec4 o;
            void main() { o = v_color; }
            """;
        var program = LinkOk(Vertex, Fragment, WebGL2);
        var view = Assert.Single(program.ActiveUniforms, u => u.Name == "view");
        var tint = Assert.Single(program.ActiveUniforms, u => u.Name == "tint");
        var colorUniform = Assert.Single(program.ActiveUniforms, u => u.Name == "color");
        Assert.Equal(0, view.BlockIndex);
        Assert.Equal(0, view.Offset);
        Assert.Equal(16, view.MatrixStride);
        Assert.Equal(64, tint.Offset);
        Assert.Equal(-1, colorUniform.BlockIndex);
        Assert.Equal(GlslGLTypes.FloatMat4, view.GLType);
        var block = Assert.Single(program.UniformBlocks);
        Assert.Equal("Globals", block.Name);
        Assert.Equal(80, block.DataSize);
        Assert.True(block.ReferencedByVertexShader);
        Assert.False(block.ReferencedByFragmentShader);
        Assert.Equal(0, program.GetUniformBlockIndex("Globals"));
        Assert.Equal(-1, program.GetUniformBlockIndex("Missing"));
        Assert.Null(program.GetUniformLocation("view"));
        var color = program.GetUniformLocation("color");
        Assert.NotNull(color);
        program.SetUniform(color, [0.25f, 0.5f, 0.75f, 1f]);
        Assert.Equal(new[] { 0.25f, 0.5f, 0.75f, 1f }, (float[])program.GetUniformValue(color));
        Assert.Equal(0, program.GetFragDataLocation("o"));

        // The block data: an identity matrix translated by (1, 2, 3) and a tint
        var data = new byte[80];
        var values = new float[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 1, 2, 3, 1, 0.5f, 0, 0, 0 };
        Buffer.BlockCopy(values, 0, data, 0, data.Length);
        var environment = new TestEnvironment { BlockData = data };
        var vertex = program.RunVertex([], 0, 0, environment);
        Assert.Equal(new Vector4(1.5f, 2, 3, 1), vertex.Position);
        Assert.Equal(new[] { 0.25f, 0.5f, 0.75f, 1f }, vertex.Varyings);
        AssertColor(new Vector4(0.25f, 0.5f, 0.75f, 1f), RunFragmentColor(program, environment, vertex.Varyings));
    }

    [Fact]
    public void Std140_Offsets()
    {
        const string Vertex = """
            #version 300 es
            struct S { vec3 a; float b; vec2 c[2]; };
            layout(std140, row_major) uniform Block { float f; vec3 v; mat3 m; S s; int i[3]; layout(column_major) mat2x3 n; bool b; } inst;
            void main() { gl_Position = vec4(inst.f); }
            """;
        var program = LinkOk(Vertex, "#version 300 es\nvoid main() { }", WebGL2);
        var uniforms = program.ActiveUniforms.ToDictionary(u => u.Name, StringComparer.Ordinal);
        Assert.Equal(0, uniforms["Block.f"].Offset);
        Assert.Equal(16, uniforms["Block.v"].Offset);
        Assert.Equal(32, uniforms["Block.m"].Offset);
        Assert.True(uniforms["Block.m"].IsRowMajor);
        Assert.Equal(80, uniforms["Block.s.a"].Offset);
        Assert.Equal(92, uniforms["Block.s.b"].Offset);
        Assert.Equal(96, uniforms["Block.s.c[0]"].Offset);
        Assert.Equal(16, uniforms["Block.s.c[0]"].ArrayStride);
        Assert.Equal(2, uniforms["Block.s.c[0]"].Size);
        Assert.Equal(128, uniforms["Block.i[0]"].Offset);
        Assert.Equal(16, uniforms["Block.i[0]"].ArrayStride);
        Assert.Equal(176, uniforms["Block.n"].Offset);
        Assert.False(uniforms["Block.n"].IsRowMajor);
        Assert.Equal(208, uniforms["Block.b"].Offset);
        Assert.Equal(224, Assert.Single(program.UniformBlocks).DataSize);
    }

    [Fact]
    public void Uniforms_NamingAndLocations()
    {
        const string Fragment = """
            precision mediump float;
            struct Light { vec3 color; float intensity[2]; };
            uniform Light lights[2];
            uniform Light single;
            uniform float values[3];
            uniform mat2 m;
            uniform bool flag;
            uniform sampler2D tex;
            uniform float unused;
            void main() { gl_FragColor = vec4(lights[1].color * lights[0].intensity[1] * single.intensity[0], values[2]) + texture2D(tex, vec2(0)) + vec4(m[0], 0, 0) * float(flag); }
            """;
        var program = LinkOk(SimpleVertex, Fragment);
        var names = program.ActiveUniforms.Select(u => u.Name).ToArray();
        Assert.Equal(["lights[0].color", "lights[0].intensity[0]", "lights[1].color", "lights[1].intensity[0]", "single.color", "single.intensity[0]", "values[0]", "m", "flag", "tex"], names);
        Assert.Equal(2, program.ActiveUniforms[1].Size);
        Assert.Equal(3, program.ActiveUniforms[6].Size);
        Assert.Equal(GlslGLTypes.Sampler2D, program.ActiveUniforms[9].GLType);
        Assert.Null(program.GetUniformLocation("unused"));
        Assert.Null(program.GetUniformLocation("lights"));
        Assert.Null(program.GetUniformLocation("values[3]"));
        Assert.Null(program.GetUniformLocation("values[01]"));
        Assert.NotNull(program.GetUniformLocation("lights[1].intensity[1]"));
        Assert.NotNull(program.GetUniformLocation("single.color"));
        var values = program.GetUniformLocation("values")!;
        Assert.Equal(3, values.RemainingArrayElements);
        program.SetUniform(values, [1f, 2f, 3f, 4f]);
        Assert.Equal(new[] { 3f }, (float[])program.GetUniformValue(program.GetUniformLocation("values[2]")!));
        var element = program.GetUniformLocation("values[1]")!;
        Assert.Equal(2, element.RemainingArrayElements);
        var flag = program.GetUniformLocation("flag")!;
        program.SetUniform(flag, [5]);
        Assert.Equal(new[] { true }, (bool[])program.GetUniformValue(flag));
        var tex = program.GetUniformLocation("tex")!;
        Assert.True(tex.IsSampler);
        program.SetUniform(tex, [3]);
        Assert.Equal(new[] { 3 }, (int[])program.GetUniformValue(tex));
    }

    [Fact]
    public void Link_Rules()
    {
        // A varying used in the fragment shader but not declared in the vertex shader
        Assert.False(Link(SimpleVertex, "precision mediump float; varying vec2 v; void main() { gl_FragColor = vec4(v, 0, 1); }").Success);

        // Declared but unused: allowed
        LinkOk(SimpleVertex, "precision mediump float; varying vec2 v; void main() { gl_FragColor = vec4(1); }");

        // Type mismatch
        Assert.False(Link("varying vec3 v; void main() { v = vec3(0); gl_Position = vec4(0); }", "precision mediump float; varying vec2 v; void main() { gl_FragColor = vec4(v, 0, 1); }").Success);

        // Uniform type and precision mismatch
        Assert.False(Link("uniform vec3 u; void main() { gl_Position = vec4(u, 1); }", "precision mediump float; uniform vec4 u; void main() { gl_FragColor = u; }").Success);
        Assert.False(Link("uniform highp vec4 u; void main() { gl_Position = u; }", "precision mediump float; uniform mediump vec4 u; void main() { gl_FragColor = u; }").Success);

        // Versions differ
        var vs = CompileOk("#version 300 es\nvoid main() { gl_Position = vec4(0); }", GlslShaderStage.Vertex, WebGL2);
        var fs = CompileOk(SimpleFragment, GlslShaderStage.Fragment, WebGL2);
        Assert.False(GlslLinker.Link(vs, fs, new Dictionary<string, int>(StringComparer.Ordinal), 16).Success);

        // Not compiled
        var failed = Compile("void main() { x; }", GlslShaderStage.Fragment);
        Assert.False(GlslLinker.Link(vs, failed, new Dictionary<string, int>(StringComparer.Ordinal), 16).Success);

        // Too many varyings
        var many = string.Concat(Enumerable.Range(0, 20).Select(i => $"varying vec4 v{i};"));
        var sum = string.Join(" + ", Enumerable.Range(0, 20).Select(i => $"v{i}"));
        var writes = string.Concat(Enumerable.Range(0, 20).Select(i => $"v{i} = vec4(0);"));
        Assert.False(Link(many + "void main() { " + writes + " gl_Position = vec4(0); }", "precision mediump float;" + many + "void main() { gl_FragColor = " + sum + "; }").Success);
    }

    [Fact]
    public void Link_Attributes()
    {
        const string Vertex = "attribute vec4 a; attribute mat2 m; attribute vec2 b; attribute float unused; void main() { gl_Position = a + vec4(m[0], b); }";
        var program = LinkOk(Vertex, SimpleFragment);
        Assert.Equal(["a", "m", "b"], program.ActiveAttributes.Select(a => a.Name).ToArray());
        Assert.Equal(0, program.GetAttributeLocation("a"));
        Assert.Equal(1, program.GetAttributeLocation("m"));
        Assert.Equal(3, program.GetAttributeLocation("b"));
        Assert.Equal(-1, program.GetAttributeLocation("unused"));

        var bound = LinkOk(Vertex, SimpleFragment, bound: new Dictionary<string, int>(StringComparer.Ordinal) { ["b"] = 0, ["unused"] = 0 });
        Assert.Equal(0, bound.GetAttributeLocation("b"));
        Assert.Equal(1, bound.GetAttributeLocation("a"));
        Assert.Equal(2, bound.GetAttributeLocation("m"));

        Assert.False(Link(Vertex, SimpleFragment, bound: new Dictionary<string, int>(StringComparer.Ordinal) { ["b"] = 0, ["a"] = 0 }).Success);
        Assert.False(Link(Vertex, SimpleFragment, bound: new Dictionary<string, int>(StringComparer.Ordinal) { ["m"] = 15 }).Success);

        var layout = LinkOk("#version 300 es\nlayout(location = 3) in vec4 a; in vec4 b; void main() { gl_Position = a + b; }", "#version 300 es\nvoid main() { }", WebGL2);
        Assert.Equal(3, layout.GetAttributeLocation("a"));
        Assert.Equal(0, layout.GetAttributeLocation("b"));

        Assert.False(Link("#version 300 es\nlayout(location = 2147483647) in vec4 a; void main() { gl_Position = a; }", "#version 300 es\nvoid main() { }", WebGL2).Success);
    }

    [Fact]
    public void Link_FragmentOutputs300()
    {
        CompileError("#version 300 es\nprecision mediump float; out vec4 a; out vec4 b; void main() { }", GlslShaderStage.Fragment, WebGL2);
        CompileError("#version 300 es\nprecision mediump float; layout(location = 0) out vec4 a; layout(location = 0) out vec4 b; void main() { }", GlslShaderStage.Fragment, WebGL2);
        CompileError("#version 300 es\nprecision mediump float; void main() { gl_FragColor = vec4(1); }", GlslShaderStage.Fragment, WebGL2);
        var program = LinkOk("#version 300 es\nvoid main() { gl_Position = vec4(0); }", "#version 300 es\nprecision mediump float; layout(location = 1) out vec4 a; layout(location = 0) out ivec4 b; void main() { a = vec4(1, 2, 3, 4); b = ivec4(-1); }", WebGL2);
        Assert.Equal(1, program.GetFragDataLocation("a"));
        Assert.Equal(0, program.GetFragDataLocation("b"));
        Assert.Equal(GlslGLTypes.IntVec4, program.FragmentOutputs.Single(o => o.Name == "b").GLType);
        var output = program.RunFragment([], default, new TestEnvironment());
        Assert.Equal(new Vector4(1, 2, 3, 4), output.Colors[1]);
        Assert.Equal(-1, BitConverter.SingleToInt32Bits(output.Colors[0].X));
    }

    [Fact]
    public void Link_TransformFeedbackCandidates()
    {
        const string Vertex = "#version 300 es\nout float a; flat out ivec2 b; out vec3 c; void main() { gl_Position = vec4(1); a = 1.0; b = ivec2(2, 3); c = vec3(4, 5, 6); }";
        const string Fragment = "#version 300 es\nprecision mediump float; in vec3 c; out vec4 o; void main() { o = vec4(c, 1); }";
        var program = LinkOk(Vertex, Fragment, WebGL2);
        var candidates = program.TransformFeedbackVaryingCandidates.ToDictionary(v => v.Name, v => v.Location, StringComparer.Ordinal);
        Assert.Equal(-1, candidates["gl_Position"]);
        Assert.Equal(-1, candidates["gl_PointSize"]);
        Assert.Equal(6, program.VaryingComponentCount);
        var output = program.RunVertex([], 0, 0, new TestEnvironment());
        Assert.Equal(1f, output.Varyings[candidates["a"]]);
        Assert.Equal(2, BitConverter.SingleToInt32Bits(output.Varyings[candidates["b"]]));
        Assert.Equal(3, BitConverter.SingleToInt32Bits(output.Varyings[candidates["b"] + 1]));
        Assert.Equal(new[] { 4f, 5f, 6f }, output.Varyings.AsSpan(candidates["c"], 3).ToArray());
    }

    [Fact]
    public void Run_TexturedQuad()
    {
        const string Vertex = "attribute vec2 a_vertex; attribute vec2 a_tex; varying vec2 v_tex; void main(){ gl_Position=vec4(a_vertex,0.0,1.0); v_tex=a_tex; }";
        const string Fragment = "precision mediump float; uniform sampler2D u_image; varying vec2 v_tex; void main(){ gl_FragColor = texture2D(u_image, v_tex); }";
        var program = LinkOk(Vertex, Fragment);
        program.SetUniform(program.GetUniformLocation("u_image")!, [2]);
        GlslAttributeValue[] attributes = [new(GlslScalarKind.Float, 0.5f, -0.5f, 0, 1, 0, 0, 0, 0), new(GlslScalarKind.Float, 0.25f, 0.75f, 0, 1, 0, 0, 0, 0)];
        var location = program.GetAttributeLocation("a_tex");
        if (location == 0)
            attributes = [attributes[1], attributes[0]];

        var vertex = program.RunVertex(attributes, 0, 0, new TestEnvironment());
        Assert.Equal(new Vector4(0.5f, -0.5f, 0, 1), vertex.Position);
        Assert.Equal(2, program.VaryingComponentCount);
        Assert.Equal(new[] { 0.25f, 0.75f }, vertex.Varyings);
        Assert.False(program.VaryingIsFlat[0]);
        AssertColor(new Vector4(0.25f, 0.75f, 2, -1), RunFragmentColor(program, varyings: vertex.Varyings));
    }

    [Fact]
    public void Run_Expressions()
    {
        AssertColor(new Vector4(1, 0, 0, 1), RunFragmentColor(LinkOk(SimpleVertex, SimpleFragment)));
        AssertColor(new Vector4(3, 7, 0, 1), Evaluate("vec4(mat2(1, 2, 3, 4) * vec2(1, 1) - vec2(1, -1), 0, 1)"));
        AssertColor(new Vector4(5, 11, 0, 1), Evaluate("vec4(vec2(1, 2) * mat2(1, 2, 3, 4), 0, 1)"));
        AssertColor(new Vector4(4, 2, 1, 3), Evaluate("vec4(2, 4, 1, 3).yxzw"));
        AssertColor(new Vector4(1, 0, 1, 0), Evaluate("vec4(lessThan(vec2(1, 2), vec2(2, 1)), equal(ivec2(1), ivec2(1, 2)))"));
        AssertColor(new Vector4(0.5f, 1, 0.25f, 1), Evaluate("vec4(clamp(0.5, 0.0, 1.0), max(1.0, 0.5), mix(0.0, 1.0, 0.25), step(0.5, 0.75))"));
        AssertColor(new Vector4(5, 1, 0.5f, 2), Evaluate("vec4(length(vec2(3, 4)), dot(vec2(1, 0), vec2(1, 1)), fract(2.5), sqrt(4.0))"));
        AssertColor(new Vector4(0, 0, 1, 0), Evaluate("vec4(cross(vec3(1, 0, 0), vec3(0, 1, 0)), 0)"));
        AssertColor(new Vector4(2, 1, 0, 1), Evaluate("vec4(mat3(2.0)[0].x, mat3(mat2(1.0))[2].z, mat4(1.0)[0].y, float(true))"));
        AssertColor(new Vector4(1, 2, 3, 4), Evaluate("vec4(ivec2(1.9, 2.1), bvec2(true, false)) + vec4(0, 0, 2, 4)"));
    }

    [Fact]
    public void Run_Version300Builtins()
    {
        AssertColor(new Vector4(3, 1, 7, 2), Evaluate("vec4(float(7 / 2), float(7 % 3), float((3 << 1) | 1), float(17u >> 3))", WebGL2));
        AssertColor(new Vector4(1, 1, 2, 5), Evaluate("vec4(float(-7 / 0 == 0), float(int(-2147483648) / -1 == int(-2147483648)), float(abs(-2)), float(sign(-3) + 6))", WebGL2));
        AssertColor(new Vector4(-1, 2, 2, 1), Evaluate("vec4(trunc(-1.5), round(1.5), roundEven(2.5), float(isnan(0.0 / 0.0)))", WebGL2));
        AssertColor(new Vector4(1, 0.5f, 1, 1), Evaluate("vec4(intBitsToFloat(floatBitsToInt(1.0)), unpackHalf2x16(packHalf2x16(vec2(0.5, 1.0))), uintBitsToFloat(0x3F800000u))", WebGL2));
        AssertColor(new Vector4(-2, 1.5f, 1, -0.5f), Evaluate("vec4(inverse(mat2(1, 3, 2, 4)))", WebGL2));
        AssertColor(new Vector4(-2, 1, 3, 2), Evaluate("vec4(determinant(mat2(1, 3, 2, 4)), transpose(mat2x3(1, 2, 3, 4, 5, 6))[0].x, outerProduct(vec2(1, 2), vec3(3, 4, 5))[0].x, float(float[3](1.0, 2.0, 3.0).length()) - 1.0)", WebGL2));

        const string Fragment = "#version 300 es\nprecision highp float; uniform highp sampler2D s; out vec4 o; void main() { float ip; float fp = modf(1.5, ip); o = vec4(ip, fp, vec2(textureSize(s, 1))); }";
        var program = LinkOk("#version 300 es\nvoid main() { gl_Position = vec4(0); }", Fragment, WebGL2);
        AssertColor(new Vector4(1, 0.5f, 8, 4), RunFragmentColor(program));
    }

    [Fact]
    public void Run_SwitchAndLoops()
    {
        const string Fragment = """
            #version 300 es
            precision highp float;
            out vec4 o;
            float f(inout float x, out int y) { x += 1.0; y = 3; return x * 2.0; }
            void main() {
                int sum = 0;
                for (int i = 0; i < 10; i++) { if (i == 2) continue; if (i == 6) break; sum += i; }
                int k = 0;
                do { k++; } while (k < 5);
                int s = 0;
                switch (k) { case 4: s = 4; break; case 5: s = 5; case 6: s += 10; break; default: s = -1; }
                float x = 1.0; int y = 0;
                float r = f(x, y);
                float a[3] = float[3](1.0, 2.0, 3.0);
                int idx = 7;
                o = vec4(float(sum), float(s), r + x + float(y), a[idx] + a[-idx]);
            }
            """;
        var program = LinkOk("#version 300 es\nvoid main() { gl_Position = vec4(0); }", Fragment, WebGL2);
        AssertColor(new Vector4(13, 15, 9, 4), RunFragmentColor(program));
    }

    [Theory]
    [InlineData("vec4 f(float x) { if (x < 1.0) { return vec4(x); } }", "o = f(gl_FragCoord.x);")]
    [InlineData("", "switch (int(gl_FragCoord.x)) { case 0: vec4 v = vec4(gl_FragCoord.x); default: o = v; }")]
    [InlineData("", "switch (int(gl_FragCoord.x)) { case 0: float a = 1.0; case 1: vec4 v = vec4(gl_FragCoord.x), w = vec4(a); default: o = v + w - a; }")]
    public void Run_UndefinedValuesAreNotTheOnesOfThePreviousInvocation(string declarations, string statements)
    {
        // The value of a function that ends without a return statement, and a variable whose declaration is skipped by a label
        var program = LinkOk("#version 300 es\nvoid main() { gl_Position = vec4(0); }", $"#version 300 es\nprecision highp float; out vec4 o; {declarations} void main() {{ {statements} }}", WebGL2);
        AssertColor(Vector4.Zero, Run(5));
        AssertColor(new Vector4(0.5f), Run(0.5f));
        AssertColor(Vector4.Zero, Run(5));

        Vector4 Run(float x) => program.RunFragment([], new GlslFragmentInput(new Vector4(x, 0.5f, 0.5f, 1), FrontFacing: true, Vector2.Zero), new TestEnvironment()).Colors[0];
    }

    [Fact]
    public void Run_DeclarationsInTheConditionsOfTheLoops()
    {
        const string Fragment = """
            #version 300 es
            precision highp float;
            out vec4 o;
            void main() {
                int i = 0;
                int trues = 0;
                while (bool b = i < 3) { i++; if (b) { trues++; } b = false; }
                int sum = 0;
                for (int j = 0; bool c = j < 5; c ? j++ : j--) { if (j == 1) { continue; } sum += j; }
                int count = 0;
                bool b = true;
                for (; const bool d = true;) { count++; if (count == 4 && d && b) { break; } }
                while (bool b = bool(count - 6)) { count++; }
                o = vec4(float(i), float(trues), float(sum), float(count));
            }
            """;
        var program = LinkOk("#version 300 es\nvoid main() { gl_Position = vec4(0); }", Fragment, WebGL2);
        AssertColor(new Vector4(3, 3, 9, 6), RunFragmentColor(program));

        var essl1 = LinkOk(SimpleVertex, "precision mediump float; void main() { int i = 0; while (bool b = i < 3) { i++; } gl_FragColor = vec4(float(i)); }", new GlslCompileOptions { IsWebGL2 = true });
        AssertColor(new Vector4(3), RunFragmentColor(essl1));
    }

    [Theory]
    [InlineData("while (int i = 1) { }", "boolean expression expected")]
    [InlineData("for (; int i = 1;) { }", "boolean expression expected")]
    [InlineData("while (bool b) { }", "syntax error")]
    [InlineData("while (bool b = true, c = true) { }", "syntax error")]
    [InlineData("while (bool b = 1) { }", "cannot convert")]
    [InlineData("while (bool b = false) { } b = true;", "undeclared identifier")]
    [InlineData("do { } while (bool b = false);", "syntax error")]
    [InlineData("if (bool b = false) { }", "syntax error")]
    public void Compile_InvalidDeclarationsInConditions(string statement, string message)
        => Assert.Contains(message, CompileError("#version 300 es\nvoid main() { gl_Position = vec4(0); " + statement + " }", GlslShaderStage.Vertex, WebGL2), StringComparison.Ordinal);

    [Fact]
    public void Compile_TheMemoryOfTheOverloadsIsProportionalToTheirNumber()
    {
        string[] types = ["float", "int", "uint", "bool", "vec2", "vec3", "vec4", "ivec2", "ivec3", "ivec4", "uvec2", "uvec3", "uvec4", "mat2", "mat3", "mat4"];
        _ = GetAllocatedBytes(20);
        var small = GetAllocatedBytes(500);
        var large = GetAllocatedBytes(2000);
        Assert.InRange(large, 0, small * 8);

        long GetAllocatedBytes(int count)
        {
            var source = "#version 300 es\nprecision highp float;\n"
                + string.Concat(Enumerable.Range(0, count).Select(i => $"float f({types[i % 16]} a, {types[i / 16 % 16]} b, {types[i / 256]} c) {{ return {i}.0; }}\n"))
                + "out vec4 o; void main() { o = vec4(f(1.0, 1.0, 1.0), f(1, 1.0, 1.0), f(1.0, 1, 1.0), f(vec4(1), 1.0, 1.0)); }";
            var before = GC.GetAllocatedBytesForCurrentThread();
            CompileOk(source, GlslShaderStage.Fragment, WebGL2);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    [Fact]
    public void Run_Discard()
    {
        var program = LinkOk(SimpleVertex, "precision mediump float; void f() { discard; } void main() { gl_FragColor = vec4(1); if (gl_FragCoord.x > 0.25) f(); }");
        Assert.True(program.RunFragment([], new GlslFragmentInput(new Vector4(0.5f), FrontFacing: true, Vector2.Zero), new TestEnvironment()).Discarded);
        Assert.False(program.RunFragment([], new GlslFragmentInput(new Vector4(0.1f), FrontFacing: true, Vector2.Zero), new TestEnvironment()).Discarded);
    }

    [Fact]
    public void Robustness_InfiniteLoopIsAborted()
    {
        var program = LinkOk("#version 300 es\nvoid main() { gl_Position = vec4(1); while (true) { } }", "#version 300 es\nprecision mediump float; out vec4 o; void main() { for (;;) { o = vec4(1); } }", WebGL2);
        var vertex = program.RunVertex([], 0, 0, new TestEnvironment());
        Assert.Equal(Vector4.Zero, vertex.Position);
        Assert.True(program.RunFragment([], default, new TestEnvironment()).Discarded);
    }

    [Fact]
    public void Robustness_InvocationsShareTheBudgetOfTheDraw()
    {
        var program = LinkOk("#version 300 es\nvoid main() { gl_Position = vec4(1); }", "#version 300 es\nprecision mediump float; out vec4 o; void main() { for (;;) { o = vec4(1); } }", WebGL2);
        program.BeginDraw(new WorkBudget((2 * GlslMachine.LoopBudget) + (GlslMachine.LoopBudget / 2), checkInterrupt: null));
        Assert.True(program.RunFragment([], default, new TestEnvironment()).Discarded);
        Assert.True(program.RunFragment([], default, new TestEnvironment()).Discarded);
        Assert.Throws<WorkBudgetExceededException>(() => program.RunFragment([], default, new TestEnvironment()));

        // A new draw has a new budget, and an invocation without loop costs 1
        program.BeginDraw(new WorkBudget(2, checkInterrupt: null));
        program.RunVertex([], 0, 0, new TestEnvironment());
        program.RunVertex([], 0, 0, new TestEnvironment());
        Assert.Throws<WorkBudgetExceededException>(() => program.RunVertex([], 0, 0, new TestEnvironment()));
    }

    [Theory]
    [InlineData("if (x < THRESHOLD) { a = HEAVY; } a = sin(a);")]
    [InlineData("if (x >= THRESHOLD) { a = sin(a); } else { a = HEAVY; }")]
    [InlineData("if (x < THRESHOLD) { for (int j = 0; j < 100; j++) { a = sin(a); } }")]
    [InlineData("a = x < THRESHOLD ? HEAVY : sin(a);")]
    [InlineData("a = x >= THRESHOLD ? sin(a) : HEAVY;")]
    [InlineData("a = float(x < THRESHOLD && HEAVY > 0.0) + sin(a);")]
    [InlineData("a = float(x >= THRESHOLD || HEAVY > 0.0) + sin(a);")]
    [InlineData("switch (x < THRESHOLD ? 1 : 0) { case 0: a = sin(a); break; case 1: a = HEAVY; break; default: a = HEAVY; }")]
    [InlineData("switch (x < THRESHOLD ? 1 : 0) { case 1: a = 0.5; default: a = sin(a); if (x >= THRESHOLD) break; a = HEAVY; }")]
    [InlineData("if (x >= THRESHOLD) { a = sin(a); continue; } a = HEAVY;")]
    [InlineData("a = early(a, x < THRESHOLD);")]
    public void Robustness_TheCodeThatDoesNotRunIsNotCharged(string statement)
    {
        var heavy = "(" + string.Join(" + ", Enumerable.Repeat("sin(a)", 100)) + ")";
        var light = GetWork("a = sin(a);");
        var skipped = GetWork(statement.Replace("THRESHOLD", "-1000.0", StringComparison.Ordinal));
        var executed = GetWork(statement.Replace("THRESHOLD", "1000.0", StringComparison.Ordinal));
        Assert.True(skipped < 5 * light, $"{light}, {skipped}, {executed}");
        Assert.True(executed > 10 * light, $"{light}, {skipped}, {executed}");

        long GetWork(string body)
        {
            const long Budget = 10_000_000;
            var source = "#version 300 es\nprecision highp float; out vec4 o;"
                + "float early(float a, bool run) { if (!run) return sin(a); return HEAVY; }"
                + "void main() { float x = gl_FragCoord.x; float a = x; for (int i = 0; i < 1000; i++) { " + body + " } o = vec4(a); }";
            var program = LinkOk("#version 300 es\nvoid main() { gl_Position = vec4(1); }", source.Replace("HEAVY", heavy, StringComparison.Ordinal), WebGL2);
            var budget = new WorkBudget(Budget, checkInterrupt: null);
            program.BeginDraw(budget);
            Assert.False(program.RunFragment([], default, new TestEnvironment()).Discarded);
            return Budget - budget.Remaining;
        }
    }

    [Fact]
    public void Robustness_TheWorkOfAnInvocationDependsOnItsOperations()
    {
        var one = GetWork("float a = gl_FragCoord.x; for (int i = 0; i < 1000; i++) { a = sin(a); } o = vec4(a);");
        var hundred = GetWork("float a = gl_FragCoord.x; for (int i = 0; i < 1000; i++) { a = " + string.Join(" + ", Enumerable.Repeat("sin(a)", 100)) + "; } o = vec4(a);");
        Assert.True(one is >= 1000 and < 10_000, $"{one}");
        Assert.True(hundred > 10 * one, $"{one}, {hundred}");

        // The functions that a function calls are work too: a chain of 24 functions runs the last one 16 million times
        var functions = "float f0(float x) { return x * 1.01; }" + string.Concat(Enumerable.Range(1, 24).Select(i => $"float f{i}(float x) {{ return f{i - 1}(x) + f{i - 1}(x + 1.0); }}"));
        var program = Link("o = vec4(f24(gl_FragCoord.x));", functions);
        program.BeginDraw(new WorkBudget(100_000, checkInterrupt: null));
        Assert.Throws<WorkBudgetExceededException>(() => program.RunFragment([], default, new TestEnvironment()));

        // The interruption is checked while the invocation runs
        var checks = 0;
        program.BeginDraw(new WorkBudget(long.MaxValue, () =>
        {
            if (++checks == 3)
                throw new OperationCanceledException();
        }));
        Assert.Throws<OperationCanceledException>(() => program.RunFragment([], default, new TestEnvironment()));

        static GlslProgram Link(string main, string functions = "") => LinkOk("#version 300 es\nvoid main() { gl_Position = vec4(1); }", "#version 300 es\nprecision highp float; out vec4 o; " + functions + " void main() { " + main + " }", WebGL2);

        static long GetWork(string main)
        {
            const long Budget = 10_000_000;
            var program = Link(main);
            var budget = new WorkBudget(Budget, checkInterrupt: null);
            program.BeginDraw(budget);
            Assert.False(program.RunFragment([], default, new TestEnvironment()).Discarded);
            return Budget - budget.Remaining;
        }
    }

    [Fact]
    public void Robustness_DeepNesting()
    {
        var parentheses = new string('(', 10_000) + "1.0" + new string(')', 10_000);
        Assert.Contains("too complex", CompileError("void main() { gl_Position = vec4(" + parentheses + "); }", GlslShaderStage.Vertex), StringComparison.OrdinalIgnoreCase);
        var sum = "1.0" + string.Concat(Enumerable.Repeat(" + 1.0", 10_000));
        CompileError("void main() { gl_Position = vec4(" + sum + "); }", GlslShaderStage.Vertex);
        var blocks = new string('{', 10_000) + new string('}', 10_000);
        CompileError("void main() " + blocks, GlslShaderStage.Vertex);
        var unary = string.Concat(Enumerable.Repeat("-", 10_000)) + "1.0";
        CompileError("void main() { gl_Position = vec4(" + unary + "); }", GlslShaderStage.Vertex);
        var functions = string.Concat(Enumerable.Range(1, 3000).Select(i => $"float f{i}(float x) {{ return f{i - 1}(x) + 1.0; }}\n"));
        CompileError("float f0(float x) { return x; }\n" + functions + "void main() { gl_Position = vec4(f3000(1.0)); }", GlslShaderStage.Vertex, WebGL2);
    }

    [Fact]
    public void Robustness_ManyDeclaratorsAndConstructorArguments()
    {
        var declarators = string.Join(", ", Enumerable.Range(0, 200_000).Select(i => $"a{i}"));
        var declarations = LinkOk(SimpleVertex, "precision mediump float; void main() { float " + declarators + "; gl_FragColor = vec4(a0, a199999, 0, 1); }");
        AssertColor(new Vector4(0, 0, 0, 1), RunFragmentColor(declarations));

        var arguments = string.Join(", ", Enumerable.Repeat("u + 1.0", 65_536));
        var constructor = LinkOk("#version 300 es\nvoid main() { gl_Position = vec4(0); }", "#version 300 es\nprecision mediump float; uniform float u; out vec4 o; void main() { float a[65536] = float[65536](" + arguments + "); o = vec4(a[0], a[65535], 0, 1); }", WebGL2);
        AssertColor(new Vector4(1, 1, 0, 1), RunFragmentColor(constructor));
    }

    [Fact]
    public void Robustness_LargeStructuresAndUniformBlocks()
    {
        const string SizeError = "Size of declared variable exceeds implementation-defined limit";

        // 32768 fields of 65536 slots: the total does not fit in an int
        var fields = string.Concat(Enumerable.Range(0, 32_768).Select(i => $"float m{i}[65536]; "));
        Assert.Contains(SizeError, CompileError("#version 300 es\nlayout(std140) uniform Block { " + fields + "} b; void main() { gl_Position = vec4(b.m1[0]); }", GlslShaderStage.Vertex, WebGL2), StringComparison.Ordinal);
        Assert.Contains(SizeError, CompileError("struct S { " + fields + "}; S s; void main() { gl_Position = vec4(s.m1[0]); }", GlslShaderStage.Vertex), StringComparison.Ordinal);

        Assert.Contains(SizeError, CompileError("#version 300 es\nlayout(std140) uniform Block { float a[65536]; float b[1]; } b; void main() { gl_Position = vec4(b.a[0]); }", GlslShaderStage.Vertex, WebGL2), StringComparison.Ordinal);
        CompileOk("#version 300 es\nlayout(std140) uniform Block { float a[65535]; float b[1]; } b[2]; void main() { gl_Position = vec4(b[1].b[0]); }", GlslShaderStage.Vertex, WebGL2);
    }

    [Theory]
    [InlineData("float round(float x) { return x + 100.0; }", "round(1.5)", 101.5f)]
    [InlineData("float trunc(float x) { return x + 100.0; }", "trunc(1.5)", 101.5f)]
    [InlineData("float tanh(float x) { return x + 100.0; }", "tanh(1.5)", 101.5f)]
    [InlineData("bool isnan(float x) { return !(x == x); }", "float(isnan(1.5))", 0f)]
    [InlineData("vec4 texture(sampler2D s, vec2 p) { return texture2D(s, p); } uniform sampler2D s;", "texture(s, vec2(7.0, 0.0)).x", 7f)]
    [InlineData("mat4 inverse(mat4 m) { return m * 2.0; }", "inverse(mat4(3.0))[0][0]", 6f)]
    [InlineData("mat2 transpose(mat2 m) { return m * 2.0; }", "transpose(mat2(3.0))[0][0]", 6f)]
    [InlineData("float dFdx(float x) { return x + 100.0; }", "dFdx(1.0)", 101f)]
    [InlineData("float fwidth(float x) { return x + 100.0; }", "fwidth(1.0)", 101f)]
    [InlineData("vec4 texture2DLodEXT(sampler2D s, vec2 p, float lod) { return vec4(9.0); } uniform sampler2D s;", "texture2DLodEXT(s, vec2(0.0), 0.0).x", 9f)]
    [InlineData("vec4 textureProjLod(sampler2D s, vec3 p, float lod) { return vec4(9.0); } uniform sampler2D s;", "textureProjLod(s, vec3(0.0), 0.0).x", 9f)]
    [InlineData("float mod(int a, int b) { return mod(float(a), float(b)) + 100.0; }", "mod(7, 4) + mod(7.0, 4.0)", 106f)]
    [InlineData("float sin(bool x) { return x ? 5.0 : 6.0; }", "sin(true) + sin(0.0)", 5f)]
    [InlineData("float mod(int a, int b); float g() { return mod(1, 2); } float mod(int a, int b) { return 3.0; }", "g()", 3f)]
    public void Run_GlslEs100_FunctionsCanOverloadTheBuiltInFunctions(string declaration, string call, float expected)
    {
        foreach (var options in new[] { WebGL1, WebGL2 })
        {
            var program = LinkOk(SimpleVertex, $"precision highp float; {declaration} void main() {{ gl_FragColor = vec4({call}); }}", options);
            AssertColor(new Vector4(expected), RunFragmentColor(program));
        }
    }

    [Theory]
    [InlineData("float sin(float x) { return x; }")]
    [InlineData("float sin(float x);")]
    [InlineData("vec3 mix(vec3 a, vec3 b, float c) { return a; }")]
    [InlineData("vec4 texture2D(sampler2D s, vec2 p) { return vec4(0.0); }")]
    [InlineData("vec4 texture2D(sampler2D s, vec2 p, float b) { return vec4(0.0); }")]
    [InlineData("float dFdx(float x) { return x; }")]
    public void Compile_GlslEs100_BuiltInFunctionsCannotBeRedefined(string declaration)
    {
        CompileError("#extension GL_OES_standard_derivatives : enable\nprecision highp float; " + declaration + " void main() { gl_FragColor = vec4(1.0); }", GlslShaderStage.Fragment, new GlslCompileOptions { EnabledExtensions = new HashSet<string>(StringComparer.Ordinal) { "GL_OES_standard_derivatives" } });
    }

    [Theory]
    [InlineData("float sin(float x) { return x; }", false)]
    [InlineData("float sin(bool x) { return 1.0; }", false)]
    [InlineData("float round(bool x) { return 1.0; }", false)]
    [InlineData("vec4 texture(float x) { return vec4(1.0); }", false)]
    [InlineData("vec4 texture2D(float x) { return vec4(1.0); }", true)]
    [InlineData("vec4 texture2DLodEXT(float x) { return vec4(1.0); }", true)]
    public void Compile_GlslEs300_FunctionsCannotHaveTheNameOfABuiltInFunction(string declaration, bool isValid)
    {
        var shader = Compile("#version 300 es\nprecision highp float; out vec4 o; " + declaration + " void main() { o = vec4(1.0); }", GlslShaderStage.Fragment, WebGL2);
        Assert.Equal(isValid, shader.Success);
    }

    [Theory]
    [InlineData("a[i] = float(i += 6);")]
    [InlineData("a[i] += float(i += 6);")]
    [InlineData("a[i] = float(change(i));")]
    public void Run_TheIndexOfAnAssignmentIsEvaluatedBeforeTheValue(string statement)
    {
        var program = LinkOk("#version 300 es\nvoid main() { gl_Position = vec4(0); }", "#version 300 es\nprecision highp float; out vec4 o; int change(inout int i) { i = 7; return i; } void main() { float a[8] = float[8](0., 0., 0., 0., 0., 0., 0., 0.); int i = 1; " + statement + " o = vec4(a[1], a[7], float(i), 0.0); }", WebGL2);
        AssertColor(new Vector4(7, 0, 7, 0), RunFragmentColor(program));
    }

    [Fact]
    public void Run_TheOperandsOfAnAssignmentAreEvaluatedOnce()
    {
        var program = LinkOk("#version 300 es\nvoid main() { gl_Position = vec4(0); }", """
            #version 300 es
            precision highp float;
            out vec4 o;
            void main() {
                int calls = 0;
                mat4 m[2] = mat4[2](mat4(1.0), mat4(2.0));
                m[calls++][calls++].wy = vec2(float(calls), 9.0);
                m[calls - 1][calls].x *= float(calls++) + 2.0;
                m[calls - 2][0][calls] += 1.0;
                vec4 v = vec4(1.0, 2.0, 3.0, 4.0);
                v.xy = v.yx;
                o = vec4(m[0][1].w, m[0][1].y + float(calls) * 10.0, m[1][0][3], v.x * 10.0 + v.y);
            }
            """, WebGL2);
        AssertColor(new Vector4(2, 39, 1, 21), RunFragmentColor(program));
    }

    [Fact]
    public void Robustness_TheFoldedConstantsAreLimited()
    {
        const string Declarations = """
            struct A { mat4 a, b, c, d; }; struct B { A a, b, c, d, e, f, g, h; }; struct C { B a, b, c, d, e, f, g, h; }; struct D { C a, b, c, d, e, f, g, h; };
            const mat4 m = mat4(1.0); const A a = A(m, m, m, m); const B b = B(a, a, a, a, a, a, a, a); const C c = C(b, b, b, b, b, b, b, b);
            const D d = D(c, c, c, c, c, c, c, c);

            """;
        var statements = string.Concat(Enumerable.Repeat("D(c, c, c, c, c, c, c, c);\n", 4000));
        var before = GC.GetAllocatedBytesForCurrentThread();
        var log = CompileError(Declarations + "void main() { " + statements + " gl_Position = vec4(0.0); }", GlslShaderStage.Vertex);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Contains("constant", log, StringComparison.Ordinal);

        // 4000 constants of 32768 components are 1 GB
        Assert.True(allocated < 200_000_000, $"{allocated} bytes");

        CompileOk(Declarations + "void main() { D(c, c, c, c, c, c, c, c); gl_Position = vec4(0.0); }", GlslShaderStage.Vertex);
    }

    [Fact]
    public void Robustness_OutOfBoundsIndexing()
    {
        var program = LinkOk(SimpleVertex, "precision mediump float; uniform int i; uniform float a[2]; void main() { gl_FragColor = vec4(a[i], vec3(1)[i], 0, 1); }", new GlslCompileOptions { IsWebGL2 = true });
        program.SetUniform(program.GetUniformLocation("a")!, [3f, 4f]);
        program.SetUniform(program.GetUniformLocation("i")!, [100]);
        AssertColor(new Vector4(4, 1, 0, 1), RunFragmentColor(program));
        program.SetUniform(program.GetUniformLocation("i")!, [-100]);
        AssertColor(new Vector4(3, 1, 0, 1), RunFragmentColor(program));
    }

    [Fact]
    public void ConstantFolding()
    {
        CompileOk("const int n = 2 * 3 + 1; float a[n]; const vec2 v = vec2(1, 2) * 2.0; float b[int(v.y)]; float c[int(sin(0.0)) + 1]; void main() { gl_Position = vec4(a[6] + b[3] + c[0]); }", GlslShaderStage.Vertex);
        CompileError("uniform int u; float a[u]; void main() { }", GlslShaderStage.Vertex);
        CompileError("float a[0]; void main() { }", GlslShaderStage.Vertex);
        CompileError("float a[-1]; void main() { }", GlslShaderStage.Vertex);
    }

    [Fact]
    public void WebGL1_LoopsAndIndexing()
    {
        CompileOk("uniform vec4 u[4]; void main() { vec4 s = vec4(0); for (int i = 0; i < 4; i++) s += u[i]; gl_Position = s; }", GlslShaderStage.Vertex);
        CompileOk("precision mediump float; uniform vec4 u[4]; void main() { vec4 s = vec4(0); for (int i = 0; i < 4; i++) s += u[i + 1 - 1]; gl_FragColor = s; }", GlslShaderStage.Fragment);
        CompileError("precision mediump float; uniform vec4 u[4]; uniform int k; void main() { gl_FragColor = u[k]; }", GlslShaderStage.Fragment);
        CompileOk("precision mediump float; uniform vec4 u[4]; uniform int k; void main() { gl_FragColor = u[k]; }", GlslShaderStage.Fragment, new GlslCompileOptions { IsWebGL2 = true });
        CompileError("void main() { for (int i = 0; i < 4; i += 1) { } for (float f = 0.0; f < 1.0; f *= 2.0) { } }", GlslShaderStage.Vertex);
        CompileOk("void main() { for (float f = 0.0; f < 1.0; f += 0.25) { } }", GlslShaderStage.Vertex);
    }
}
