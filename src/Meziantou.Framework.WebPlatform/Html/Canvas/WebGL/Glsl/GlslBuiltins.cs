namespace Meziantou.Framework.WebPlatform.Glsl;

/// <summary>The variant of a texture lookup function.</summary>
[Flags]
internal enum GlslTextureFlags
{
    None = 0,
    Sample = 1,
    Projective = 2,
    Lod = 4,
    Gradient = 8,
    Offset = 16,
    Fetch = 32,
    Size = 64,
    Bias = 128,
}

/// <summary>An overload of a built-in function.</summary>
internal sealed class GlslBuiltinOverload
{
    public required string Name { get; init; }

    public required GlslType ReturnType { get; init; }

    public required GlslType[] Parameters { get; init; }

    /// <summary>The bit i is set when the parameter i is an <c>out</c> parameter.</summary>
    public int OutParameters { get; init; }

    public int MinVersion { get; init; } = 100;

    public int MaxVersion { get; init; } = 300;

    /// <summary>The stage the function is restricted to, or null.</summary>
    public GlslShaderStage? Stage { get; init; }

    /// <summary>The GLSL extension the function requires (in ES 1.00 shaders), or null.</summary>
    public string? Extension { get; init; }

    public GlslTextureFlags Texture { get; init; }

    /// <summary>Whether the shaders of a version and a stage, with the enabled extensions, have the function.</summary>
    public bool IsAvailable(int version, GlslShaderStage stage, HashSet<string> enabledExtensions)
        => MinVersion <= version && version <= MaxVersion && (Stage is null || Stage == stage) && (Extension is null || enabledExtensions.Contains(Extension));

    /// <summary>Whether a call with constant arguments is a constant expression.</summary>
    public bool IsFoldable => Texture == GlslTextureFlags.None && Name is not ("dFdx" or "dFdy" or "fwidth");

    public override string ToString() => Name + "(" + string.Join(", ", Parameters.Select(p => p.ToString())) + ")";
}

/// <summary>The signatures of the built-in functions of GLSL ES 1.00 and 3.00.</summary>
internal static class GlslBuiltins
{
    private const string Derivatives = "GL_OES_standard_derivatives";
    private const string TextureLod = "GL_EXT_shader_texture_lod";

    private static readonly Dictionary<string, List<GlslBuiltinOverload>> Overloads = Build();

    /// <summary>Gets the overloads of a built-in function (of every version), or null.</summary>
    public static List<GlslBuiltinOverload>? GetOverloads(string name) => Overloads.TryGetValue(name, out var list) ? list : null;

    /// <summary>Gets whether a name is the name of a built-in function of a version, in any stage.</summary>
    public static bool IsBuiltinName(string name, int version) => GetOverloads(name)?.Exists(overload => overload.MinVersion <= version && version <= overload.MaxVersion) == true;

    private static Dictionary<string, List<GlslBuiltinOverload>> Build()
    {
        var result = new Dictionary<string, List<GlslBuiltinOverload>>(StringComparer.Ordinal);
        void AddSignature(string signature, int min = 100, int max = 300, GlslShaderStage? stage = null, string? extension = null, GlslTextureFlags texture = GlslTextureFlags.None)
        {
            foreach (var overload in Expand(signature, min, max, stage, extension, texture))
            {
                if (!result.TryGetValue(overload.Name, out var list))
                {
                    list = [];
                    result.Add(overload.Name, list);
                }

                list.Add(overload);
            }
        }

        // Angle and trigonometry
        foreach (var name in new[] { "radians", "degrees", "sin", "cos", "tan", "asin", "acos" })
            AddSignature("genF " + name + "(genF)");

        AddSignature("genF atan(genF,genF)");
        AddSignature("genF atan(genF)");
        foreach (var name in new[] { "sinh", "cosh", "tanh", "asinh", "acosh", "atanh" })
            AddSignature("genF " + name + "(genF)", min: 300);

        // Exponential
        AddSignature("genF pow(genF,genF)");
        foreach (var name in new[] { "exp", "log", "exp2", "log2", "sqrt", "inversesqrt" })
            AddSignature("genF " + name + "(genF)");

        // Common
        foreach (var name in new[] { "abs", "sign", "floor", "ceil", "fract" })
            AddSignature("genF " + name + "(genF)");

        AddSignature("genI abs(genI)", min: 300);
        AddSignature("genI sign(genI)", min: 300);
        foreach (var name in new[] { "trunc", "round", "roundEven" })
            AddSignature("genF " + name + "(genF)", min: 300);

        AddSignature("genF mod(genF,float)");
        AddSignature("genF mod(genF,genF)");
        AddSignature("genF modf(genF,out genF)", min: 300);
        foreach (var name in new[] { "min", "max" })
        {
            AddSignature("genF " + name + "(genF,genF)");
            AddSignature("genF " + name + "(genF,float)");
            AddSignature("genI " + name + "(genI,genI)", min: 300);
            AddSignature("genI " + name + "(genI,int)", min: 300);
            AddSignature("genU " + name + "(genU,genU)", min: 300);
            AddSignature("genU " + name + "(genU,uint)", min: 300);
        }

        AddSignature("genF clamp(genF,genF,genF)");
        AddSignature("genF clamp(genF,float,float)");
        AddSignature("genI clamp(genI,genI,genI)", min: 300);
        AddSignature("genI clamp(genI,int,int)", min: 300);
        AddSignature("genU clamp(genU,genU,genU)", min: 300);
        AddSignature("genU clamp(genU,uint,uint)", min: 300);
        AddSignature("genF mix(genF,genF,genF)");
        AddSignature("genF mix(genF,genF,float)");
        AddSignature("genF mix(genF,genF,genB)", min: 300);
        AddSignature("genF step(genF,genF)");
        AddSignature("genF step(float,genF)");
        AddSignature("genF smoothstep(genF,genF,genF)");
        AddSignature("genF smoothstep(float,float,genF)");
        AddSignature("genB isnan(genF)", min: 300);
        AddSignature("genB isinf(genF)", min: 300);
        AddSignature("genI floatBitsToInt(genF)", min: 300);
        AddSignature("genU floatBitsToUint(genF)", min: 300);
        AddSignature("genF intBitsToFloat(genI)", min: 300);
        AddSignature("genF uintBitsToFloat(genU)", min: 300);

        // Packing
        AddSignature("uint packSnorm2x16(vec2)", min: 300);
        AddSignature("vec2 unpackSnorm2x16(uint)", min: 300);
        AddSignature("uint packUnorm2x16(vec2)", min: 300);
        AddSignature("vec2 unpackUnorm2x16(uint)", min: 300);
        AddSignature("uint packHalf2x16(vec2)", min: 300);
        AddSignature("vec2 unpackHalf2x16(uint)", min: 300);

        // Geometric
        AddSignature("float length(genF)");
        AddSignature("float distance(genF,genF)");
        AddSignature("float dot(genF,genF)");
        AddSignature("vec3 cross(vec3,vec3)");
        AddSignature("genF normalize(genF)");
        AddSignature("genF faceforward(genF,genF,genF)");
        AddSignature("genF reflect(genF,genF)");
        AddSignature("genF refract(genF,genF,float)");

        // Matrix
        AddSignature("sqmat matrixCompMult(sqmat,sqmat)", max: 100);
        AddSignature("mat matrixCompMult(mat,mat)", min: 300);
        for (var columns = 2; columns <= 4; columns++)
        {
            for (var rows = 2; rows <= 4; rows++)
            {
                var matrix = GlslType.GetMatrix(columns, rows);
                Add(result, new GlslBuiltinOverload { Name = "outerProduct", ReturnType = matrix, Parameters = [GlslType.GetVector(GlslBaseType.Float, rows), GlslType.GetVector(GlslBaseType.Float, columns)], MinVersion = 300 });
                Add(result, new GlslBuiltinOverload { Name = "transpose", ReturnType = GlslType.GetMatrix(rows, columns), Parameters = [matrix], MinVersion = 300 });
            }

            var square = GlslType.GetMatrix(columns, columns);
            Add(result, new GlslBuiltinOverload { Name = "determinant", ReturnType = GlslType.Float, Parameters = [square], MinVersion = 300 });
            Add(result, new GlslBuiltinOverload { Name = "inverse", ReturnType = square, Parameters = [square], MinVersion = 300 });
        }

        // Vector relational
        foreach (var name in new[] { "lessThan", "lessThanEqual", "greaterThan", "greaterThanEqual" })
        {
            AddSignature("vecB " + name + "(vecF,vecF)");
            AddSignature("vecB " + name + "(vecI,vecI)");
            AddSignature("vecB " + name + "(vecU,vecU)", min: 300);
        }

        foreach (var name in new[] { "equal", "notEqual" })
        {
            AddSignature("vecB " + name + "(vecF,vecF)");
            AddSignature("vecB " + name + "(vecI,vecI)");
            AddSignature("vecB " + name + "(vecU,vecU)", min: 300);
            AddSignature("vecB " + name + "(vecB,vecB)");
        }

        AddSignature("bool any(vecB)");
        AddSignature("bool all(vecB)");
        AddSignature("vecB not(vecB)");

        // Derivatives
        foreach (var name in new[] { "dFdx", "dFdy", "fwidth" })
        {
            AddSignature("genF " + name + "(genF)", max: 100, stage: GlslShaderStage.Fragment, extension: Derivatives);
            AddSignature("genF " + name + "(genF)", min: 300, stage: GlslShaderStage.Fragment);
        }

        // ES 1.00 texture lookups
        const GlslTextureFlags S = GlslTextureFlags.Sample;
        const GlslTextureFlags P = GlslTextureFlags.Projective;
        const GlslTextureFlags L = GlslTextureFlags.Lod;
        const GlslTextureFlags G = GlslTextureFlags.Gradient;
        const GlslTextureFlags B = GlslTextureFlags.Bias;
        AddSignature("vec4 texture2D(sampler2D,vec2)", max: 100, texture: S);
        AddSignature("vec4 texture2D(sampler2D,vec2,float)", max: 100, stage: GlslShaderStage.Fragment, texture: S | B);
        AddSignature("vec4 texture2DProj(sampler2D,vec3)", max: 100, texture: S | P);
        AddSignature("vec4 texture2DProj(sampler2D,vec4)", max: 100, texture: S | P);
        AddSignature("vec4 texture2DProj(sampler2D,vec3,float)", max: 100, stage: GlslShaderStage.Fragment, texture: S | P | B);
        AddSignature("vec4 texture2DProj(sampler2D,vec4,float)", max: 100, stage: GlslShaderStage.Fragment, texture: S | P | B);
        AddSignature("vec4 textureCube(samplerCube,vec3)", max: 100, texture: S);
        AddSignature("vec4 textureCube(samplerCube,vec3,float)", max: 100, stage: GlslShaderStage.Fragment, texture: S | B);
        AddSignature("vec4 texture2DLod(sampler2D,vec2,float)", max: 100, stage: GlslShaderStage.Vertex, texture: S | L);
        AddSignature("vec4 texture2DProjLod(sampler2D,vec3,float)", max: 100, stage: GlslShaderStage.Vertex, texture: S | P | L);
        AddSignature("vec4 texture2DProjLod(sampler2D,vec4,float)", max: 100, stage: GlslShaderStage.Vertex, texture: S | P | L);
        AddSignature("vec4 textureCubeLod(samplerCube,vec3,float)", max: 100, stage: GlslShaderStage.Vertex, texture: S | L);
        AddSignature("vec4 texture2DLodEXT(sampler2D,vec2,float)", max: 100, stage: GlslShaderStage.Fragment, extension: TextureLod, texture: S | L);
        AddSignature("vec4 texture2DProjLodEXT(sampler2D,vec3,float)", max: 100, stage: GlslShaderStage.Fragment, extension: TextureLod, texture: S | P | L);
        AddSignature("vec4 texture2DProjLodEXT(sampler2D,vec4,float)", max: 100, stage: GlslShaderStage.Fragment, extension: TextureLod, texture: S | P | L);
        AddSignature("vec4 textureCubeLodEXT(samplerCube,vec3,float)", max: 100, stage: GlslShaderStage.Fragment, extension: TextureLod, texture: S | L);
        AddSignature("vec4 texture2DGradEXT(sampler2D,vec2,vec2,vec2)", max: 100, stage: GlslShaderStage.Fragment, extension: TextureLod, texture: S | G);
        AddSignature("vec4 texture2DProjGradEXT(sampler2D,vec3,vec2,vec2)", max: 100, stage: GlslShaderStage.Fragment, extension: TextureLod, texture: S | P | G);
        AddSignature("vec4 texture2DProjGradEXT(sampler2D,vec4,vec2,vec2)", max: 100, stage: GlslShaderStage.Fragment, extension: TextureLod, texture: S | P | G);
        AddSignature("vec4 textureCubeGradEXT(samplerCube,vec3,vec3,vec3)", max: 100, stage: GlslShaderStage.Fragment, extension: TextureLod, texture: S | G);

        AddTextureFunctions300(result);
        return result;
    }

    private static void Add(Dictionary<string, List<GlslBuiltinOverload>> result, GlslBuiltinOverload overload)
    {
        if (!result.TryGetValue(overload.Name, out var list))
        {
            list = [];
            result.Add(overload.Name, list);
        }

        list.Add(overload);
    }

    private static void AddTextureFunctions300(Dictionary<string, List<GlslBuiltinOverload>> result)
    {
        var samplers = new List<(int Type, int Kind, bool Shadow)>();
        foreach (var (f, i, u, kind) in new[]
        {
            (GlslGLTypes.Sampler2D, GlslGLTypes.IntSampler2D, GlslGLTypes.UnsignedIntSampler2D, 0),
            (GlslGLTypes.Sampler3D, GlslGLTypes.IntSampler3D, GlslGLTypes.UnsignedIntSampler3D, 1),
            (GlslGLTypes.SamplerCube, GlslGLTypes.IntSamplerCube, GlslGLTypes.UnsignedIntSamplerCube, 2),
            (GlslGLTypes.Sampler2DArray, GlslGLTypes.IntSampler2DArray, GlslGLTypes.UnsignedIntSampler2DArray, 3),
        })
        {
            samplers.Add((f, kind, false));
            samplers.Add((i, kind, false));
            samplers.Add((u, kind, false));
        }

        samplers.Add((GlslGLTypes.Sampler2DShadow, 0, true));
        samplers.Add((GlslGLTypes.SamplerCubeShadow, 2, true));
        samplers.Add((GlslGLTypes.Sampler2DArrayShadow, 3, true));

        foreach (var (samplerType, kind, shadow) in samplers)
        {
            var sampler = GlslType.GetSampler(samplerType);
            var resultType = shadow ? GlslType.Float : GlslType.GetVector(GlslGLTypes.GetSamplerResultType(samplerType), 4);
            var coordinateCount = kind == 0 ? 2 : 3;
            var p = GlslType.GetVector(GlslBaseType.Float, shadow ? coordinateCount + 1 : coordinateCount);
            var offset = kind == 1 ? GlslType.IVec3 : GlslType.IVec2;
            var gradient = GlslType.GetVector(GlslBaseType.Float, kind is 1 or 2 ? 3 : 2);
            var canOffset = kind != 2;
            var canLod = !(shadow && kind is 2 or 3);
            GlslType[] projectives = (kind, shadow) switch
            {
                (0, false) => [GlslType.Vec3, GlslType.Vec4],
                (1, false) => [GlslType.Vec4],
                (0, true) => [GlslType.Vec4],
                _ => [],
            };

            void AddTexture(string name, GlslType returnType, GlslTextureFlags flags, bool allowBias, params GlslType[] parameters)
            {
                Add(result, new GlslBuiltinOverload { Name = name, ReturnType = returnType, Parameters = [sampler, .. parameters], MinVersion = 300, Texture = flags });
                if (allowBias)
                    Add(result, new GlslBuiltinOverload { Name = name, ReturnType = returnType, Parameters = [sampler, .. parameters, GlslType.Float], MinVersion = 300, Stage = GlslShaderStage.Fragment, Texture = flags | GlslTextureFlags.Bias });
            }

            const GlslTextureFlags S = GlslTextureFlags.Sample;
            const GlslTextureFlags P = GlslTextureFlags.Projective;
            const GlslTextureFlags L = GlslTextureFlags.Lod;
            const GlslTextureFlags G = GlslTextureFlags.Gradient;
            const GlslTextureFlags O = GlslTextureFlags.Offset;
            Add(result, new GlslBuiltinOverload { Name = "textureSize", ReturnType = kind is 1 or 3 ? GlslType.IVec3 : GlslType.IVec2, Parameters = [sampler, GlslType.Int], MinVersion = 300, Texture = GlslTextureFlags.Size });
            AddTexture("texture", resultType, S, allowBias: !(shadow && kind == 3), p);
            AddTexture("textureGrad", resultType, S | G, allowBias: false, p, gradient, gradient);
            if (canLod)
                AddTexture("textureLod", resultType, S | L, allowBias: false, p, GlslType.Float);

            if (canOffset)
            {
                if (!(shadow && kind == 3))
                {
                    AddTexture("textureOffset", resultType, S | O, allowBias: true, p, offset);
                    AddTexture("textureLodOffset", resultType, S | L | O, allowBias: false, p, GlslType.Float, offset);
                }

                AddTexture("textureGradOffset", resultType, S | G | O, allowBias: false, p, gradient, gradient, offset);
            }

            if (!shadow && kind != 2)
            {
                var integerCoordinates = GlslType.GetVector(GlslBaseType.Int, coordinateCount);
                AddTexture("texelFetch", resultType, GlslTextureFlags.Fetch, allowBias: false, integerCoordinates, GlslType.Int);
                AddTexture("texelFetchOffset", resultType, GlslTextureFlags.Fetch | O, allowBias: false, integerCoordinates, GlslType.Int, offset);
            }

            foreach (var projective in projectives)
            {
                AddTexture("textureProj", resultType, S | P, allowBias: true, projective);
                AddTexture("textureProjOffset", resultType, S | P | O, allowBias: true, projective, offset);
                AddTexture("textureProjLod", resultType, S | P | L, allowBias: false, projective, GlslType.Float);
                AddTexture("textureProjLodOffset", resultType, S | P | L | O, allowBias: false, projective, GlslType.Float, offset);
                AddTexture("textureProjGrad", resultType, S | P | G, allowBias: false, projective, gradient, gradient);
                AddTexture("textureProjGradOffset", resultType, S | P | G | O, allowBias: false, projective, gradient, gradient, offset);
            }
        }
    }

    private static IEnumerable<GlslBuiltinOverload> Expand(string signature, int min, int max, GlslShaderStage? stage, string? extension, GlslTextureFlags texture)
    {
        var open = signature.IndexOf('(', StringComparison.Ordinal);
        var head = signature[..open].Split(' ');
        var parameters = signature[(open + 1)..^1].Split(',', StringSplitOptions.RemoveEmptyEntries);
        var tokens = parameters.Prepend(head[0]).ToArray();
        var hasGen = tokens.Any(t => t.Contains("gen", StringComparison.Ordinal));
        var hasVec = tokens.Any(t => t.Contains("vec", StringComparison.Ordinal) && t.Length == 4 && char.IsUpper(t[3]));
        var hasMatrix = tokens.Any(t => t is "mat" or "sqmat");
        var sizes = hasGen ? new[] { 1, 2, 3, 4 } : hasVec ? [2, 3, 4] : [0];
        var matrices = new List<GlslType?>();
        if (hasMatrix)
        {
            for (var columns = 2; columns <= 4; columns++)
            {
                for (var rows = 2; rows <= 4; rows++)
                {
                    if (!tokens.Contains("sqmat") || rows == columns)
                        matrices.Add(GlslType.GetMatrix(columns, rows));
                }
            }
        }
        else
        {
            matrices.Add(null);
        }

        foreach (var size in sizes)
        {
            foreach (var matrix in matrices)
            {
                var outMask = 0;
                var types = new GlslType[parameters.Length];
                for (var i = 0; i < parameters.Length; i++)
                {
                    var text = parameters[i];
                    if (text.StartsWith("out ", StringComparison.Ordinal))
                    {
                        outMask |= 1 << i;
                        text = text[4..];
                    }

                    types[i] = Resolve(text, size, matrix);
                }

                yield return new GlslBuiltinOverload
                {
                    Name = head[1],
                    ReturnType = Resolve(head[0], size, matrix),
                    Parameters = types,
                    OutParameters = outMask,
                    MinVersion = min,
                    MaxVersion = max,
                    Stage = stage,
                    Extension = extension,
                    Texture = texture,
                };
            }
        }
    }

    private static GlslType Resolve(string text, int size, GlslType? matrix) => text switch
    {
        "genF" or "vecF" => GlslType.GetVector(GlslBaseType.Float, size),
        "genI" or "vecI" => GlslType.GetVector(GlslBaseType.Int, size),
        "genU" or "vecU" => GlslType.GetVector(GlslBaseType.UInt, size),
        "genB" or "vecB" => GlslType.GetVector(GlslBaseType.Bool, size),
        "mat" or "sqmat" => matrix!,
        "float" => GlslType.Float,
        "vec2" => GlslType.Vec2,
        "vec3" => GlslType.Vec3,
        "vec4" => GlslType.Vec4,
        "int" => GlslType.Int,
        "uint" => GlslType.UInt,
        "bool" => GlslType.Bool,
        "sampler2D" => GlslType.GetSampler(GlslGLTypes.Sampler2D),
        "samplerCube" => GlslType.GetSampler(GlslGLTypes.SamplerCube),
        _ => throw new InvalidOperationException("Unknown type " + text),
    };
}
