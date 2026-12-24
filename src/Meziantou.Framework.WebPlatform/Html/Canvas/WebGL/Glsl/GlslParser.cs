using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Meziantou.Framework.WebPlatform.Glsl;

/// <summary>
/// Parses and checks a preprocessed shader in one pass (as ANGLE does): the symbols are resolved, the expressions typed and
/// the constant expressions folded while parsing. It stops at the first error.
/// </summary>
internal sealed partial class GlslParser
{
    /// <summary>The deepest expression tree (Chrome limits the expression complexity to 256).</summary>
    internal const int MaxExpressionDepth = 256;

    /// <summary>The deepest nesting of statements.</summary>
    internal const int MaxStatementDepth = 256;

    /// <summary>The deepest nesting of statements and expressions along a call chain (it bounds the stack of the interpreter).</summary>
    internal const int MaxStackDepth = 2048;

    /// <summary>The largest variable, in 32-bit slots.</summary>
    internal const int MaxVariableSlots = 1 << 16;

    /// <summary>The largest private storage (globals and locals) of a shader, in 32-bit slots.</summary>
    internal const int MaxPrivateSlots = 1 << 20;

    /// <summary>
    /// The largest memory of a stage of a program (the variables, the temporaries and the constants), in 32-bit slots. The
    /// constant expressions that the parser evaluates have the same limit, in all.
    /// </summary>
    internal const int MaxMemorySlots = MaxPrivateSlots * 8;

    private readonly List<GlslToken> _tokens;
    private readonly GlslDiagnostics _diagnostics;
    private readonly GlslCompileOptions _options;
    private readonly GlslShaderStage _stage;
    private readonly int _version;
    private readonly GlslTranslationUnit _unit;
    private readonly List<Scope> _scopes = [];
    private readonly Dictionary<string, Dictionary<GlslParameterTypes, GlslFunction>> _functions = new(StringComparer.Ordinal);
    private readonly HashSet<GlslVariable> _protectedLoopIndices = [];
    private readonly HashSet<string> _blockNames = new(StringComparer.Ordinal);
    private int _position;
    private GlslFunction? _currentFunction;
    private int _loopDepth;
    private int _switchDepth;
    private int _statementDepth;
    private int _recursionDepth;
    private int _privateSlots;
    private long _constantSlots;
    private bool _defaultRowMajor;
    private int _anonymousStructCount;

    private GlslParser(GlslPreprocessedShader preprocessed, GlslShaderStage stage, GlslCompileOptions options, GlslDiagnostics diagnostics)
    {
        _tokens = preprocessed.Tokens;
        _diagnostics = diagnostics;
        _options = options;
        _stage = stage;
        _version = preprocessed.Version;
        var maxDrawBuffers = preprocessed.EnabledExtensions.Contains("GL_EXT_draw_buffers") || _version == 300 ? Math.Max(1, options.MaxDrawBuffers) : 1;
        _unit = new GlslTranslationUnit { Stage = stage, Version = _version, MaxDrawBuffers = maxDrawBuffers };
        foreach (var extension in preprocessed.EnabledExtensions)
            _unit.EnabledExtensions.Add(extension);

        InvariantAll = preprocessed.InvariantAll;
    }

    private bool InvariantAll { get; }

    /// <summary>Whether the restrictions of the Appendix A of GLSL ES 1.00 apply (WebGL 1).</summary>
    private bool IsWebGL1Strict => !_options.IsWebGL2 && _version == 100;

    private GlslFunction CurrentScopeFunction => _currentFunction ?? _unit.GlobalInitializer;

    public static GlslTranslationUnit Parse(GlslPreprocessedShader preprocessed, GlslShaderStage stage, GlslCompileOptions options, GlslDiagnostics diagnostics)
    {
        var parser = new GlslParser(preprocessed, stage, options, diagnostics);
        return parser.ParseTranslationUnit();
    }

    private GlslTranslationUnit ParseTranslationUnit()
    {
        _scopes.Add(new Scope());
        DeclareBuiltIns();
        _scopes.Add(new Scope());
        while (Peek().Kind != GlslTokenKind.EndOfFile)
            ParseExternalDeclaration();

        FinishTranslationUnit();
        return _unit;
    }

    private sealed class Scope
    {
        public Dictionary<string, object> Symbols { get; } = new(StringComparer.Ordinal);

        public Dictionary<int, GlslPrecision> Precisions { get; } = [];
    }

    private struct Qualifiers
    {
        public bool Const;
        public bool Uniform;
        public bool Attribute;
        public bool Varying;
        public bool In;
        public bool Out;
        public bool InOut;
        public bool Invariant;
        public bool Flat;
        public bool Smooth;
        public bool Centroid;
        public GlslPrecision Precision;
        public List<(string Name, int? Value, GlslToken Token)>? Layout;
        public GlslToken First;
        public bool Any;

        public readonly bool HasStorage => Const || Uniform || Attribute || Varying || In || Out || InOut;
    }

    private GlslToken Peek(int offset = 0)
    {
        var index = _position + offset;
        if (index < _tokens.Count)
            return _tokens[index];

        var last = _tokens.Count > 0 ? _tokens[^1] : default;
        return new GlslToken(GlslTokenKind.EndOfFile, "end of file", last.Line, last.File, leadingSpace: false);
    }

    private GlslToken Next()
    {
        var token = Peek();
        if (_position < _tokens.Count)
            _position++;

        return token;
    }

    private bool IsPunctuator(string text, int offset = 0) => Peek(offset).Is(text);

    private bool IsKeyword(string text, int offset = 0)
    {
        var token = Peek(offset);
        return token.Kind == GlslTokenKind.Identifier && token.Text == text && IsKeywordText(text);
    }

    private bool IsKeywordText(string text) => _version == 300 ? GlslCompiler.Keywords300.Contains(text) : GlslCompiler.Keywords100.Contains(text);

    private bool TryAccept(string text)
    {
        if (Peek().Kind != GlslTokenKind.EndOfFile && Peek().Text == text)
        {
            _position++;
            return true;
        }

        return false;
    }

    private GlslToken Expect(string text)
    {
        var token = Peek();
        if (token.Kind == GlslTokenKind.EndOfFile || token.Text != text)
            Fail(token, "syntax error: expected '" + text + "'");

        _position++;
        return token;
    }

    [DoesNotReturn]
    private void Fail(GlslToken token, string message) => _diagnostics.Fail(token.File, token.Line, token.Text, message);

    private GlslCompileException Error(GlslToken token, string message)
    {
        _diagnostics.Error(token.File, token.Line, token.Text, message);
        return new GlslCompileException(message);
    }

    [DoesNotReturn]
    private void Fail(int line, string token, string message) => _diagnostics.Fail(Peek().File, line, token, message);

    private void Warn(GlslToken token, string message) => _diagnostics.Warning(token.File, token.Line, token.Text, message);

    /// <summary>Reads an identifier that names a new symbol and checks the naming rules of GLSL ES and WebGL.</summary>
    private GlslToken ExpectNewIdentifier()
    {
        var token = Next();
        if (token.Kind != GlslTokenKind.Identifier)
            Fail(token, "syntax error: expected an identifier");

        CheckIdentifier(token);
        if (IsKeywordText(token.Text))
            Fail(token, "syntax error: unexpected keyword");

        if (token.Text.StartsWith("gl_", StringComparison.Ordinal))
            Fail(token, "reserved built-in name");

        if (token.Text.StartsWith("webgl_", StringComparison.Ordinal) || token.Text.StartsWith("_webgl_", StringComparison.Ordinal))
            Fail(token, "reserved WebGL identifier");

        if (token.Text.Contains("__", StringComparison.Ordinal))
            Fail(token, "identifiers containing two consecutive underscores (__) are reserved as possible future keywords");

        return token;
    }

    /// <summary>Checks the length of an identifier and the reserved words.</summary>
    private void CheckIdentifier(GlslToken token)
    {
        if (token.Text.Length > (_options.IsWebGL2 ? 1024 : 256))
            Fail(token, "identifier exceeds the maximum length");

        var reserved = _version == 300 ? GlslCompiler.Reserved300 : GlslCompiler.Reserved100;
        if (reserved.Contains(token.Text))
            Fail(token, "Illegal use of reserved word");
    }

    private void PushScope() => _scopes.Add(new Scope());

    private void PopScope() => _scopes.RemoveAt(_scopes.Count - 1);

    private object? Lookup(string name)
    {
        for (var i = _scopes.Count - 1; i >= 0; i--)
        {
            if (_scopes[i].Symbols.TryGetValue(name, out var symbol))
                return symbol;
        }

        return null;
    }

    private void DeclareSymbol(GlslToken token, object symbol)
    {
        var scope = _scopes[^1];
        if (scope.Symbols.ContainsKey(token.Text) || (_scopes.Count == 2 && _functions.ContainsKey(token.Text)))
            Fail(token, "redefinition");

        scope.Symbols.Add(token.Text, symbol);
    }

    private GlslPrecision GetDefaultPrecision(GlslType type)
    {
        var key = GetPrecisionKey(type);
        for (var i = _scopes.Count - 1; i >= 0; i--)
        {
            if (_scopes[i].Precisions.TryGetValue(key, out var precision))
                return precision;
        }

        return GlslPrecision.None;
    }

    private static int GetPrecisionKey(GlslType type) => type.BaseType switch
    {
        GlslBaseType.Sampler => type.SamplerType,
        GlslBaseType.UInt => (int)GlslBaseType.Int,
        _ => (int)type.BaseType,
    };

    /// <summary>Gets the precision of a declaration, and reports the types that have no default precision.</summary>
    private GlslPrecision ResolvePrecision(GlslType type, GlslPrecision explicitPrecision, GlslToken token)
    {
        var element = type.IsArray ? type.ElementType! : type;
        if (element.BaseType is not (GlslBaseType.Float or GlslBaseType.Int or GlslBaseType.UInt or GlslBaseType.Sampler))
            return GlslPrecision.None;

        if (explicitPrecision != GlslPrecision.None)
            return explicitPrecision;

        var precision = GetDefaultPrecision(element);
        if (precision == GlslPrecision.None)
            Fail(token, "No precision specified for (" + element + ")");

        return precision;
    }

    private void DeclareBuiltIns()
    {
        var scope = _scopes[0].Precisions;
        if (_stage == GlslShaderStage.Vertex)
        {
            scope[(int)GlslBaseType.Float] = GlslPrecision.High;
            scope[(int)GlslBaseType.Int] = GlslPrecision.High;
        }
        else
        {
            scope[(int)GlslBaseType.Int] = GlslPrecision.Medium;
        }

        scope[GlslGLTypes.Sampler2D] = GlslPrecision.Low;
        scope[GlslGLTypes.SamplerCube] = GlslPrecision.Low;

        if (_stage == GlslShaderStage.Vertex)
        {
            AddBuiltIn("gl_Position", GlslType.Vec4, readOnly: false);
            AddBuiltIn("gl_PointSize", GlslType.Float, readOnly: false);
            if (_version == 300)
            {
                AddBuiltIn("gl_VertexID", GlslType.Int, readOnly: true);
                AddBuiltIn("gl_InstanceID", GlslType.Int, readOnly: true);
            }
        }
        else
        {
            AddBuiltIn("gl_FragCoord", GlslType.Vec4, readOnly: true);
            AddBuiltIn("gl_FrontFacing", GlslType.Bool, readOnly: true);
            AddBuiltIn("gl_PointCoord", GlslType.Vec2, readOnly: true);
            if (_version == 100)
            {
                AddBuiltIn("gl_FragColor", GlslType.Vec4, readOnly: false);
                AddBuiltIn("gl_FragData", GlslType.Vec4.MakeArray(_unit.MaxDrawBuffers), readOnly: false);
                if (_unit.EnabledExtensions.Contains("GL_EXT_frag_depth"))
                    AddBuiltIn("gl_FragDepthEXT", GlslType.Float, readOnly: false);
            }
            else
            {
                AddBuiltIn("gl_FragDepth", GlslType.Float, readOnly: false);
            }
        }

        var depthRange = new GlslStructDefinition("gl_DepthRangeParameters",
        [
            new GlslStructField("near", GlslType.Float, GlslPrecision.High),
            new GlslStructField("far", GlslType.Float, GlslPrecision.High),
            new GlslStructField("diff", GlslType.Float, GlslPrecision.High),
        ]);
        _scopes[0].Symbols["gl_DepthRangeParameters"] = depthRange;
        AddBuiltIn("gl_DepthRange", GlslType.GetStruct(depthRange), readOnly: true);

        AddConstant("gl_MaxVertexAttribs", _options.MaxVertexAttribs);
        AddConstant("gl_MaxVertexUniformVectors", _options.MaxVertexUniformVectors);
        AddConstant("gl_MaxVertexTextureImageUnits", _options.MaxVertexTextureImageUnits);
        AddConstant("gl_MaxCombinedTextureImageUnits", _options.MaxCombinedTextureImageUnits);
        AddConstant("gl_MaxTextureImageUnits", _options.MaxTextureImageUnits);
        AddConstant("gl_MaxFragmentUniformVectors", _options.MaxFragmentUniformVectors);
        AddConstant("gl_MaxDrawBuffers", _version == 300 ? Math.Max(1, _options.MaxDrawBuffers) : _unit.MaxDrawBuffers);
        if (_version == 100)
        {
            AddConstant("gl_MaxVaryingVectors", _options.MaxVaryingVectors);
        }
        else
        {
            AddConstant("gl_MaxVertexOutputVectors", _options.MaxVaryingVectors + 1);
            AddConstant("gl_MaxFragmentInputVectors", _options.MaxVaryingVectors);
            AddConstant("gl_MinProgramTexelOffset", _options.MinProgramTexelOffset);
            AddConstant("gl_MaxProgramTexelOffset", _options.MaxProgramTexelOffset);
        }
    }

    private void AddBuiltIn(string name, GlslType type, bool readOnly)
    {
        var variable = new GlslVariable(name, type, GlslStorage.BuiltIn) { IsReadOnly = readOnly, IsGlobal = true, Precision = GlslPrecision.High };
        _scopes[0].Symbols[name] = variable;
        _unit.BuiltIns[name] = variable;
    }

    private void AddConstant(string name, int value)
    {
        var variable = new GlslVariable(name, GlslType.Int, GlslStorage.Const) { IsReadOnly = true, IsGlobal = true, Precision = GlslPrecision.Medium, ConstantValue = [BitConverter.Int32BitsToSingle(value)] };
        _scopes[0].Symbols[name] = variable;
    }

    private bool IsPrecisionKeyword(GlslToken token) => token.Kind == GlslTokenKind.Identifier && token.Text is "lowp" or "mediump" or "highp";

    private static GlslPrecision ToPrecision(string text) => text switch
    {
        "lowp" => GlslPrecision.Low,
        "mediump" => GlslPrecision.Medium,
        _ => GlslPrecision.High,
    };

    /// <summary>Gets whether a token starts a type specifier: a type keyword, a structure name or <c>struct</c>.</summary>
    private bool IsTypeName(GlslToken token)
    {
        if (token.Kind != GlslTokenKind.Identifier)
            return false;

        if (IsKeywordText(token.Text))
            return token.Text == "struct" || GetBuiltinType(token.Text) is not null;

        return Lookup(token.Text) is GlslStructDefinition;
    }

    private GlslType? GetBuiltinType(string name)
    {
        if (!IsKeywordText(name))
            return null;

        return name switch
        {
            "void" => GlslType.Void,
            "float" => GlslType.Float,
            "vec2" => GlslType.Vec2,
            "vec3" => GlslType.Vec3,
            "vec4" => GlslType.Vec4,
            "int" => GlslType.Int,
            "ivec2" => GlslType.IVec2,
            "ivec3" => GlslType.IVec3,
            "ivec4" => GlslType.IVec4,
            "uint" => GlslType.UInt,
            "uvec2" => GlslType.UVec2,
            "uvec3" => GlslType.UVec3,
            "uvec4" => GlslType.UVec4,
            "bool" => GlslType.Bool,
            "bvec2" => GlslType.BVec2,
            "bvec3" => GlslType.BVec3,
            "bvec4" => GlslType.BVec4,
            "mat2" or "mat2x2" => GlslType.GetMatrix(2, 2),
            "mat3" or "mat3x3" => GlslType.GetMatrix(3, 3),
            "mat4" or "mat4x4" => GlslType.GetMatrix(4, 4),
            "mat2x3" => GlslType.GetMatrix(2, 3),
            "mat2x4" => GlslType.GetMatrix(2, 4),
            "mat3x2" => GlslType.GetMatrix(3, 2),
            "mat3x4" => GlslType.GetMatrix(3, 4),
            "mat4x2" => GlslType.GetMatrix(4, 2),
            "mat4x3" => GlslType.GetMatrix(4, 3),
            "sampler2D" => GlslType.GetSampler(GlslGLTypes.Sampler2D),
            "samplerCube" => GlslType.GetSampler(GlslGLTypes.SamplerCube),
            "sampler3D" => GlslType.GetSampler(GlslGLTypes.Sampler3D),
            "sampler2DShadow" => GlslType.GetSampler(GlslGLTypes.Sampler2DShadow),
            "samplerCubeShadow" => GlslType.GetSampler(GlslGLTypes.SamplerCubeShadow),
            "sampler2DArray" => GlslType.GetSampler(GlslGLTypes.Sampler2DArray),
            "sampler2DArrayShadow" => GlslType.GetSampler(GlslGLTypes.Sampler2DArrayShadow),
            "isampler2D" => GlslType.GetSampler(GlslGLTypes.IntSampler2D),
            "isampler3D" => GlslType.GetSampler(GlslGLTypes.IntSampler3D),
            "isamplerCube" => GlslType.GetSampler(GlslGLTypes.IntSamplerCube),
            "isampler2DArray" => GlslType.GetSampler(GlslGLTypes.IntSampler2DArray),
            "usampler2D" => GlslType.GetSampler(GlslGLTypes.UnsignedIntSampler2D),
            "usampler3D" => GlslType.GetSampler(GlslGLTypes.UnsignedIntSampler3D),
            "usamplerCube" => GlslType.GetSampler(GlslGLTypes.UnsignedIntSamplerCube),
            "usampler2DArray" => GlslType.GetSampler(GlslGLTypes.UnsignedIntSampler2DArray),
            _ => null,
        };
    }

    private Qualifiers ParseQualifiers()
    {
        var qualifiers = new Qualifiers { First = Peek() };
        while (true)
        {
            var token = Peek();
            if (token.Kind != GlslTokenKind.Identifier || !IsKeywordText(token.Text))
                break;

            switch (token.Text)
            {
                case "const":
                    qualifiers.Const = true;
                    break;
                case "uniform":
                    qualifiers.Uniform = true;
                    break;
                case "attribute":
                    qualifiers.Attribute = true;
                    break;
                case "varying":
                    qualifiers.Varying = true;
                    break;
                case "in":
                    qualifiers.In = true;
                    break;
                case "out":
                    qualifiers.Out = true;
                    break;
                case "inout":
                    qualifiers.InOut = true;
                    break;
                case "invariant":
                    qualifiers.Invariant = true;
                    break;
                case "flat":
                    qualifiers.Flat = true;
                    break;
                case "smooth":
                    qualifiers.Smooth = true;
                    break;
                case "centroid":
                    qualifiers.Centroid = true;
                    break;
                case "lowp":
                case "mediump":
                case "highp":
                    qualifiers.Precision = ToPrecision(token.Text);
                    break;
                case "layout":
                    _position++;
                    ParseLayout(ref qualifiers);
                    qualifiers.Any = true;
                    continue;
                default:
                    return qualifiers;
            }

            _position++;
            qualifiers.Any = true;
        }

        return qualifiers;
    }

    private void ParseLayout(ref Qualifiers qualifiers)
    {
        Expect("(");
        qualifiers.Layout ??= [];
        while (true)
        {
            var name = Next();
            if (name.Kind != GlslTokenKind.Identifier)
                Fail(name, "syntax error: expected a layout qualifier");

            int? value = null;
            if (TryAccept("="))
            {
                var number = Next();
                if (number.Kind != GlslTokenKind.Number || !TryParseIntegerLiteral(number.Text, out var parsed, out _) || parsed < 0 || parsed > int.MaxValue)
                    throw Error(number, "invalid layout qualifier value");

                value = (int)parsed;
            }

            qualifiers.Layout.Add((name.Text, value, name));
            if (TryAccept(","))
                continue;

            Expect(")");
            break;
        }
    }

    private void ParseExternalDeclaration()
    {
        var token = Peek();
        if (token.Is(";"))
        {
            _position++;
            return;
        }

        if (IsKeyword("precision"))
        {
            ParsePrecisionStatement();
            return;
        }

        if (IsKeyword("invariant") && Peek(1).Kind == GlslTokenKind.Identifier && !IsKeywordText(Peek(1).Text))
        {
            ParseInvariantRedeclaration();
            return;
        }

        var qualifiers = ParseQualifiers();
        if (qualifiers.InOut)
            Fail(qualifiers.First, "'inout' is only allowed on function parameters");

        if (qualifiers.Uniform && Peek().Kind == GlslTokenKind.Identifier && !IsTypeName(Peek()) && IsPunctuator("{", 1))
        {
            ParseUniformBlock(qualifiers);
            return;
        }

        if (qualifiers.Layout is not null && IsPunctuator(";"))
        {
            if (!qualifiers.Uniform || qualifiers.Const || qualifiers.In || qualifiers.Out)
                Fail(Peek(), "syntax error: a default layout qualifier applies to uniform blocks only");

            foreach (var (name, _, layoutToken) in qualifiers.Layout)
            {
                switch (name)
                {
                    case "std140" or "shared" or "packed":
                        break;
                    case "row_major":
                        _defaultRowMajor = true;
                        break;
                    case "column_major":
                        _defaultRowMajor = false;
                        break;
                    default:
                        Fail(layoutToken, "invalid layout qualifier for a uniform block");
                        break;
                }
            }

            _position++;
            return;
        }

        var typeToken = Peek();
        var type = ParseTypeSpecifier(out var typePrecision, allowStructDefinition: true);
        if (qualifiers.Precision == GlslPrecision.None)
            qualifiers.Precision = typePrecision;

        if (TryAccept(";"))
        {
            if (type.Struct is null)
                Warn(typeToken, "useless declaration");

            return;
        }

        var nameToken = Peek();
        if (nameToken.Kind == GlslTokenKind.Identifier && IsPunctuator("(", 1))
        {
            if (qualifiers.HasStorage || qualifiers.Invariant || qualifiers.Layout is not null)
                Fail(qualifiers.First, "a function cannot have storage qualifiers");

            ParseFunction(type, qualifiers.Precision, typeToken);
            return;
        }

        var declaration = new GlslDeclarationStatement { Line = typeToken.Line };
        ParseDeclarators(qualifiers, type, typeToken, declaration, isGlobal: true);
        _unit.GlobalDeclarations.Add(declaration);
    }

    private void ParsePrecisionStatement()
    {
        var keyword = Next();
        var precisionToken = Next();
        if (!IsPrecisionKeyword(precisionToken))
            Fail(precisionToken, "syntax error: expected a precision qualifier");

        var typeToken = Next();
        var type = GetBuiltinType(typeToken.Text);
        if (type is null || type.IsVector || type.IsMatrix || type.BaseType is not (GlslBaseType.Float or GlslBaseType.Int or GlslBaseType.Sampler))
            Fail(typeToken, "illegal type argument for default precision qualifier");

        Expect(";");
        _scopes[^1].Precisions[GetPrecisionKey(type)] = ToPrecision(precisionToken.Text);
        _ = keyword;
    }

    private void ParseInvariantRedeclaration()
    {
        var keyword = Next();
        while (true)
        {
            var name = Next();
            if (Lookup(name.Text) is not GlslVariable variable)
                throw Error(name, "undeclared identifier");

            var isOutput = variable.Storage is GlslStorage.VertexOutput || (variable.Storage == GlslStorage.BuiltIn && variable.Name is "gl_Position" or "gl_PointSize")
                || (_version == 100 && variable.Storage == GlslStorage.FragmentInput) || (variable.Storage == GlslStorage.FragmentOutput) || (variable.Storage == GlslStorage.BuiltIn && variable.Name is "gl_FragCoord" or "gl_PointCoord" or "gl_FrontFacing" or "gl_FragColor" or "gl_FragData");
            if (!isOutput)
                Fail(name, "can only declare an output variable invariant");

            variable.IsInvariant = true;
            if (TryAccept(","))
                continue;

            Expect(";");
            break;
        }

        _ = keyword;
    }

    /// <summary>Parses a type specifier: a precision, a type keyword or structure name (or a structure definition), and an ES 3.00 array size.</summary>
    private GlslType ParseTypeSpecifier(out GlslPrecision precision, bool allowStructDefinition)
    {
        precision = GlslPrecision.None;
        if (IsPrecisionKeyword(Peek()))
            precision = ToPrecision(Next().Text);

        var token = Next();
        GlslType type;
        if (token.Kind == GlslTokenKind.Identifier && token.Text == "struct" && IsKeywordText("struct"))
        {
            if (!allowStructDefinition)
                Fail(token, "structure definitions are not allowed here");

            type = ParseStructDefinition(token);
        }
        else
        {
            var builtin = token.Kind == GlslTokenKind.Identifier ? GetBuiltinType(token.Text) : null;
            if (builtin is not null)
            {
                type = builtin;
            }
            else if (token.Kind == GlslTokenKind.Identifier && Lookup(token.Text) is GlslStructDefinition structure)
            {
                type = GlslType.GetStruct(structure);
            }
            else
            {
                if (token.Kind == GlslTokenKind.Identifier)
                {
                    CheckIdentifier(token);
                    if (IsKeywordText(token.Text))
                        Fail(token, "syntax error");

                    throw Error(token, "undeclared identifier: not a type");
                }

                throw Error(token, "syntax error");
            }
        }

        if (IsPunctuator("["))
        {
            if (_version != 300)
                Fail(Peek(), "array type syntax requires GLSL ES 3.00");

            type = ParseArraySuffix(type, allowUnsized: true);
        }

        return type;
    }

    /// <summary>Parses <c>[size]</c> (or <c>[]</c> when allowed: the size comes from the initializer).</summary>
    private GlslType ParseArraySuffix(GlslType type, bool allowUnsized)
    {
        var open = Expect("[");
        if (type.IsArray)
            Fail(open, "arrays of arrays are not allowed in GLSL ES " + (_version == 300 ? "3.00" : "1.00"));

        if (TryAccept("]"))
        {
            if (!allowUnsized || _version != 300)
                Fail(open, "unsized arrays are not allowed here");

            return type.MakeArray(-1);
        }

        var size = ParseConstantIntegerExpression(open, "array size");
        Expect("]");
        if (size <= 0)
            Fail(open, "array size must be greater than zero");

        if ((long)size * Math.Max(type.SlotCount, 1) > MaxVariableSlots)
            Fail(open, "Size of declared variable exceeds implementation-defined limit");

        if (type.BaseType == GlslBaseType.Void)
            Fail(open, "illegal use of type 'void'");

        return type.MakeArray(size);
    }

    private int ParseConstantIntegerExpression(GlslToken token, string what)
    {
        var expression = ParseConditional();
        if (expression.Constant is null || !expression.Type.IsScalar || !expression.Type.IsInteger || (_version == 100 && expression.Type.BaseType != GlslBaseType.Int))
            Fail(token, what + " must be a constant integer expression");

        var bits = BitConverter.SingleToInt32Bits(expression.Constant[0]);
        if (expression.Type.BaseType == GlslBaseType.UInt && bits < 0)
            return int.MaxValue;

        return bits;
    }

    private GlslType ParseStructDefinition(GlslToken keyword)
    {
        GlslToken? nameToken = null;
        if (Peek().Kind == GlslTokenKind.Identifier && !IsPunctuator("{"))
            nameToken = ExpectNewIdentifier();

        Expect("{");
        var fields = new List<GlslStructField>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        while (!IsPunctuator("}"))
        {
            if (IsKeywordText(Peek().Text) && Peek().Text is "const" or "uniform" or "in" or "out" or "attribute" or "varying" or "invariant" or "flat" or "smooth" or "centroid" or "layout")
                Fail(Peek(), "structure fields cannot have qualifiers");

            var fieldTypeToken = Peek();
            var fieldType = ParseTypeSpecifier(out var precision, allowStructDefinition: false);
            if (fieldType.BaseType == GlslBaseType.Void)
                Fail(fieldTypeToken, "illegal use of type 'void'");

            if (fieldType.ArrayLength < 0)
                Fail(fieldTypeToken, "unsized arrays are not allowed in structures");

            while (true)
            {
                var fieldName = ExpectNewIdentifier();
                var type = fieldType;
                if (IsPunctuator("["))
                    type = ParseArraySuffix(type, allowUnsized: false);

                if (!names.Add(fieldName.Text))
                    Fail(fieldName, "duplicate field name in structure");

                fields.Add(new GlslStructField(fieldName.Text, type, ResolvePrecision(type, precision, fieldName)));
                if (TryAccept(","))
                    continue;

                Expect(";");
                break;
            }
        }

        Expect("}");
        if (fields.Count == 0)
            Fail(keyword, "structure must have at least one field");

        var name = nameToken?.Text ?? ("<anonymous" + (++_anonymousStructCount).ToString(CultureInfo.InvariantCulture) + ">");
        var definition = new GlslStructDefinition(name, fields);
        if (definition.SlotCount > MaxVariableSlots)
            Fail(keyword, "Size of declared variable exceeds implementation-defined limit");

        if (nameToken is { } declaredName)
            DeclareSymbol(declaredName, definition);

        return GlslType.GetStruct(definition);
    }

    private void ParseUniformBlock(Qualifiers qualifiers)
    {
        var nameToken = ExpectNewIdentifier();
        if (_version != 300)
            Fail(nameToken, "uniform blocks require GLSL ES 3.00");

        if (qualifiers.Const || qualifiers.In || qualifiers.Out || qualifiers.Attribute || qualifiers.Varying || qualifiers.Invariant || qualifiers.Flat || qualifiers.Smooth || qualifiers.Centroid || qualifiers.Precision != GlslPrecision.None)
            Fail(nameToken, "invalid qualifiers on a uniform block");

        var rowMajor = _defaultRowMajor;
        if (qualifiers.Layout is not null)
        {
            foreach (var (name, _, token) in qualifiers.Layout)
            {
                switch (name)
                {
                    case "std140" or "shared" or "packed":
                        break;
                    case "row_major":
                        rowMajor = true;
                        break;
                    case "column_major":
                        rowMajor = false;
                        break;
                    default:
                        Fail(token, "invalid layout qualifier for a uniform block");
                        break;
                }
            }
        }

        if (!_blockNames.Add(nameToken.Text) || Lookup(nameToken.Text) is GlslStructDefinition)
            Fail(nameToken, "redefinition of a uniform block");

        Expect("{");
        var members = new List<(GlslToken Name, GlslType Type, GlslPrecision Precision, bool RowMajor)>();
        while (!IsPunctuator("}"))
        {
            var memberQualifiers = ParseQualifiers();
            if (memberQualifiers.Const || memberQualifiers.In || memberQualifiers.Out || memberQualifiers.Attribute || memberQualifiers.Varying || memberQualifiers.Invariant || memberQualifiers.Flat || memberQualifiers.Smooth || memberQualifiers.Centroid)
                Fail(memberQualifiers.First, "invalid qualifiers on a uniform block member");

            var memberRowMajor = rowMajor;
            if (memberQualifiers.Layout is not null)
            {
                foreach (var (name, _, token) in memberQualifiers.Layout)
                {
                    switch (name)
                    {
                        case "row_major":
                            memberRowMajor = true;
                            break;
                        case "column_major":
                            memberRowMajor = false;
                            break;
                        default:
                            Fail(token, "invalid layout qualifier for a uniform block member");
                            break;
                    }
                }
            }

            var typeToken = Peek();
            var memberType = ParseTypeSpecifier(out var typePrecision, allowStructDefinition: false);
            if (memberQualifiers.Precision == GlslPrecision.None)
                memberQualifiers.Precision = typePrecision;

            if (memberType.BaseType == GlslBaseType.Void || memberType.ContainsSampler)
                Fail(typeToken, "invalid type of a uniform block member");

            while (true)
            {
                var memberName = ExpectNewIdentifier();
                var type = memberType;
                if (IsPunctuator("["))
                    type = ParseArraySuffix(type, allowUnsized: false);

                if (type.ArrayLength < 0)
                    Fail(memberName, "unsized arrays are not allowed in uniform blocks");

                members.Add((memberName, type, ResolvePrecision(type, memberQualifiers.Precision, memberName), memberRowMajor));
                if (TryAccept(","))
                    continue;

                Expect(";");
                break;
            }
        }

        var close = Expect("}");
        if (members.Count == 0)
            Fail(close, "a uniform block must have at least one member");

        string? instanceName = null;
        GlslToken instanceToken = default;
        var arrayLength = 0;
        if (Peek().Kind == GlslTokenKind.Identifier)
        {
            instanceToken = ExpectNewIdentifier();
            instanceName = instanceToken.Text;
            if (IsPunctuator("["))
            {
                var open = Expect("[");
                arrayLength = ParseConstantIntegerExpression(open, "array size");
                Expect("]");
                if (arrayLength <= 0 || arrayLength > 64)
                    Fail(open, "invalid size of an array of uniform blocks");
            }
        }

        Expect(";");
        var block = new GlslInterfaceBlock(nameToken.Text, instanceName, arrayLength) { IsRowMajor = rowMajor };
        var memberNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (memberName, type, precision, memberRowMajor) in members)
        {
            if (!memberNames.Add(memberName.Text))
                Fail(memberName, "duplicate member name in a uniform block");

            var variable = new GlslVariable(memberName.Text, type, GlslStorage.Uniform) { Block = block, IsGlobal = true, IsReadOnly = true, Precision = precision, IsRowMajor = memberRowMajor, Line = memberName.Line };
            block.Members.Add(variable);
            if (instanceName is null)
                DeclareSymbol(memberName, variable);
        }

        if (instanceName is not null)
        {
            var structure = new GlslStructDefinition(nameToken.Text, block.Members.Select(m => new GlslStructField(m.Name, m.Type, m.Precision)).ToList());
            if (structure.SlotCount > MaxVariableSlots)
                Fail(instanceToken, "Size of declared variable exceeds implementation-defined limit");

            var type = GlslType.GetStruct(structure);
            if (arrayLength > 0)
                type = type.MakeArray(arrayLength);

            var instance = new GlslVariable(instanceName, type, GlslStorage.Uniform) { Block = block, IsGlobal = true, IsReadOnly = true, Line = instanceToken.Line };
            block.Instance = instance;
            DeclareSymbol(instanceToken, instance);
        }

        _unit.Blocks.Add(block);
    }

    private void ParseFunction(GlslType returnType, GlslPrecision returnPrecision, GlslToken typeToken)
    {
        var nameToken = Next();
        if (nameToken.Kind != GlslTokenKind.Identifier || IsKeywordText(nameToken.Text))
            Fail(nameToken, "syntax error");

        CheckIdentifier(nameToken);
        if (nameToken.Text.StartsWith("gl_", StringComparison.Ordinal))
            Fail(nameToken, "reserved built-in name");

        if (nameToken.Text.StartsWith("webgl_", StringComparison.Ordinal) || nameToken.Text.StartsWith("_webgl_", StringComparison.Ordinal))
            Fail(nameToken, "reserved WebGL identifier");

        if (nameToken.Text.Contains("__", StringComparison.Ordinal))
            Fail(nameToken, "identifiers containing two consecutive underscores (__) are reserved as possible future keywords");

        // GLSL ES 3.00 reserves the names of the built-in functions; GLSL ES 1.00 only refuses the same parameters, checked below
        if (_version == 300 && GlslBuiltins.IsBuiltinName(nameToken.Text, _version))
            Fail(nameToken, "redefinition of a built-in function");

        if (_scopes[1].Symbols.ContainsKey(nameToken.Text))
            Fail(nameToken, "redefinition");

        if (returnType.ArrayLength < 0)
            Fail(typeToken, "a function cannot return an unsized array");

        if (returnType.IsArray && _version == 100)
            Fail(typeToken, "a function cannot return an array in GLSL ES 1.00");

        if (returnType.ContainsSampler)
            Fail(typeToken, "a function cannot return a sampler");

        if (returnType.BaseType != GlslBaseType.Void)
            ResolvePrecision(returnType, returnPrecision, typeToken);

        Expect("(");
        var parameters = new List<GlslVariable>();
        var parameterTokens = new List<GlslToken?>();
        if (IsKeyword("void") && IsPunctuator(")", 1))
        {
            _position++;
        }

        if (!IsPunctuator(")"))
        {
            while (true)
            {
                var qualifiers = ParseQualifiers();
                if (qualifiers.Uniform || qualifiers.Attribute || qualifiers.Varying || qualifiers.Invariant || qualifiers.Flat || qualifiers.Smooth || qualifiers.Centroid || qualifiers.Layout is not null)
                    Fail(qualifiers.First, "invalid qualifier on a function parameter");

                if ((qualifiers.In ? 1 : 0) + (qualifiers.Out ? 1 : 0) + (qualifiers.InOut ? 1 : 0) > 1)
                    Fail(qualifiers.First, "a parameter has several parameter qualifiers");

                if (qualifiers.Const && (qualifiers.Out || qualifiers.InOut))
                    Fail(qualifiers.First, "a const parameter cannot be an output");

                var parameterTypeToken = Peek();
                var type = ParseTypeSpecifier(out var typePrecision, allowStructDefinition: false);
                if (qualifiers.Precision == GlslPrecision.None)
                    qualifiers.Precision = typePrecision;

                if (type.BaseType == GlslBaseType.Void)
                    Fail(parameterTypeToken, "illegal use of type 'void'");

                GlslToken? parameterName = null;
                if (Peek().Kind == GlslTokenKind.Identifier && !IsKeywordText(Peek().Text))
                {
                    parameterName = ExpectNewIdentifier();
                }

                if (IsPunctuator("["))
                    type = ParseArraySuffix(type, allowUnsized: false);

                if (type.ArrayLength < 0)
                    Fail(parameterTypeToken, "unsized array parameters are not allowed");

                var storage = qualifiers.Out ? GlslStorage.ParameterOut : qualifiers.InOut ? GlslStorage.ParameterInOut : GlslStorage.ParameterIn;
                if (type.ContainsSampler && storage != GlslStorage.ParameterIn)
                    Fail(parameterTypeToken, "samplers cannot be output parameters");

                var precision = ResolvePrecision(type, qualifiers.Precision, parameterName ?? parameterTypeToken);
                var parameter = new GlslVariable(parameterName?.Text ?? "", type, storage) { Precision = precision, IsReadOnly = qualifiers.Const || type.ContainsSampler, Line = parameterTypeToken.Line };
                parameters.Add(parameter);
                parameterTokens.Add(parameterName);
                if (TryAccept(","))
                    continue;

                break;
            }
        }

        Expect(")");

        var parameterTypes = parameters.ConvertAll(p => p.Type);
        if (FindBuiltin(nameToken.Text, parameterTypes, out _) is not null)
            Fail(nameToken, "redefinition of a built-in function");

        if (!_functions.TryGetValue(nameToken.Text, out var overloads))
        {
            overloads = [];
            _functions.Add(nameToken.Text, overloads);
        }

        var signature = new GlslParameterTypes(parameterTypes);
        if (overloads.TryGetValue(signature, out var function))
        {
            if (!function.ReturnType.Equals(returnType))
                Fail(nameToken, "function return types do not match: overloaded functions must have different parameter types");

            for (var i = 0; i < parameters.Count; i++)
            {
                if (function.Parameters[i].Storage != parameters[i].Storage)
                    Fail(nameToken, "function parameter qualifiers do not match the previous declaration");
            }
        }

        if (nameToken.Text == "main")
        {
            if (parameters.Count != 0 || returnType.BaseType != GlslBaseType.Void || returnType.IsArray)
                Fail(nameToken, "main function must have the signature 'void main()'");
        }

        if (TryAccept(";"))
        {
            if (function is null)
            {
                function = new GlslFunction(nameToken.Text, returnType, parameters) { Line = nameToken.Line };
                overloads.Add(signature, function);
                _unit.Functions.Add(function);
            }

            return;
        }

        if (function is null)
        {
            function = new GlslFunction(nameToken.Text, returnType, parameters) { Line = nameToken.Line };
            overloads.Add(signature, function);
            _unit.Functions.Add(function);
        }
        else if (function.Body is not null)
        {
            Fail(nameToken, "function already has a body");
        }
        else
        {
            // The parameters of the definition are the ones in scope (their names may differ from the prototype)
            function.Parameters.Clear();
            function.Parameters.AddRange(parameters);
        }

        if (nameToken.Text == "main")
            _unit.Main = function;

        if (!IsPunctuator("{"))
            Fail(Peek(), "syntax error: expected '{'");

        _currentFunction = function;
        PushScope();
        for (var i = 0; i < parameters.Count; i++)
        {
            if (parameterTokens[i] is { } parameterToken)
                DeclareSymbol(parameterToken, parameters[i]);
        }

        var body = new GlslBlockStatement { Line = Peek().Line };
        Expect("{");
        function.Body = body;
        while (!IsPunctuator("}"))
        {
            if (Peek().Kind == GlslTokenKind.EndOfFile)
                Fail(Peek(), "syntax error: unexpected end of file");

            body.Statements.Add(ParseStatement());
        }

        _position++;
        PopScope();
        _currentFunction = null;
    }

    private void ParseDeclarators(Qualifiers qualifiers, GlslType baseType, GlslToken typeToken, GlslDeclarationStatement declaration, bool isGlobal)
    {
        while (true)
        {
            var nameToken = ExpectNewIdentifier();
            var type = baseType;
            if (IsPunctuator("["))
                type = ParseArraySuffix(type, allowUnsized: true);

            GlslExpression? initializer = null;
            if (TryAccept("="))
                initializer = ParseAssignment();

            var variable = DeclareVariable(qualifiers, type, typeToken, nameToken, initializer, isGlobal);
            declaration.Declarations.Add((variable, variable.Storage == GlslStorage.Const ? null : initializer));
            if (TryAccept(","))
                continue;

            Expect(";");
            break;
        }
    }

    private GlslVariable DeclareVariable(Qualifiers qualifiers, GlslType type, GlslToken typeToken, GlslToken nameToken, GlslExpression? initializer, bool isGlobal)
    {
        if (type.BaseType == GlslBaseType.Void)
            Fail(typeToken, "illegal use of type 'void'");

        var storage = GlslStorage.None;
        if (qualifiers.Const)
        {
            if (qualifiers.Uniform || qualifiers.Attribute || qualifiers.Varying || qualifiers.In || qualifiers.Out)
                Fail(qualifiers.First, "invalid combination of storage qualifiers");

            storage = GlslStorage.Const;
        }
        else if (qualifiers.Uniform)
        {
            if (qualifiers.Attribute || qualifiers.Varying || qualifiers.In || qualifiers.Out)
                Fail(qualifiers.First, "invalid combination of storage qualifiers");

            storage = GlslStorage.Uniform;
        }
        else if (qualifiers.Attribute)
        {
            if (_version != 100 || _stage != GlslShaderStage.Vertex)
                Fail(qualifiers.First, "attribute is only allowed in GLSL ES 1.00 vertex shaders");

            storage = GlslStorage.VertexInput;
        }
        else if (qualifiers.Varying)
        {
            if (_version != 100)
                Fail(qualifiers.First, "varying is not allowed in GLSL ES 3.00");

            storage = _stage == GlslShaderStage.Vertex ? GlslStorage.VertexOutput : GlslStorage.FragmentInput;
        }
        else if (qualifiers.In || qualifiers.Out)
        {
            if (_version != 300)
                Fail(qualifiers.First, "in and out global qualifiers require GLSL ES 3.00");

            if (qualifiers.In && qualifiers.Out)
                Fail(qualifiers.First, "invalid combination of storage qualifiers");

            storage = qualifiers.In
                ? (_stage == GlslShaderStage.Vertex ? GlslStorage.VertexInput : GlslStorage.FragmentInput)
                : (_stage == GlslShaderStage.Vertex ? GlslStorage.VertexOutput : GlslStorage.FragmentOutput);
        }

        if (!isGlobal && storage is not (GlslStorage.None or GlslStorage.Const))
            Fail(qualifiers.First, "storage qualifier not allowed for local variables");

        if (!isGlobal && (qualifiers.Invariant || qualifiers.Layout is not null || qualifiers.Flat || qualifiers.Smooth || qualifiers.Centroid))
            Fail(qualifiers.First, "qualifier not allowed for local variables");

        var isVarying = storage is GlslStorage.VertexOutput or GlslStorage.FragmentInput;
        if ((qualifiers.Flat || qualifiers.Smooth || qualifiers.Centroid) && !(isVarying && _version == 300))
            Fail(qualifiers.First, "interpolation qualifiers are only allowed on vertex outputs and fragment inputs");

        if (qualifiers.Flat && qualifiers.Smooth)
            Fail(qualifiers.First, "invalid combination of interpolation qualifiers");

        if (qualifiers.Invariant && !(storage == GlslStorage.VertexOutput || (storage == GlslStorage.FragmentInput && _version == 100)))
            Fail(qualifiers.First, "can only declare an output variable invariant");

        var location = -1;
        if (qualifiers.Layout is not null)
        {
            foreach (var (name, value, token) in qualifiers.Layout)
            {
                if (name == "location" && value is not null && (storage == GlslStorage.VertexInput || storage == GlslStorage.FragmentOutput))
                {
                    location = value.Value;
                    continue;
                }

                Fail(token, "invalid layout qualifier");
            }
        }

        var element = type.IsArray ? type.ElementType! : type;
        switch (storage)
        {
            case GlslStorage.VertexInput:
                if (type.IsArray || element.BaseType is GlslBaseType.Bool or GlslBaseType.Struct or GlslBaseType.Sampler || (_version == 100 && element.BaseType != GlslBaseType.Float))
                    Fail(typeToken, "invalid type for a vertex shader input");

                break;
            case GlslStorage.VertexOutput:
            case GlslStorage.FragmentInput:
                if (type.ContainsBool || type.ContainsSampler || (_version == 100 && (element.BaseType != GlslBaseType.Float || type.Struct is not null)) || (type.Struct is not null && type.IsArray))
                    Fail(typeToken, "invalid type for a varying");

                if (_version == 300 && type.ContainsInteger && !qualifiers.Flat)
                    Fail(typeToken, "integer varyings must be qualified flat");

                break;
            case GlslStorage.FragmentOutput:
                if (element.IsMatrix || element.BaseType is GlslBaseType.Bool or GlslBaseType.Struct or GlslBaseType.Sampler)
                    Fail(typeToken, "invalid type for a fragment shader output");

                break;
        }

        if (type.ContainsSampler && storage != GlslStorage.Uniform)
            Fail(typeToken, "samplers must be uniform");

        if (initializer is not null)
        {
            if (storage is not (GlslStorage.None or GlslStorage.Const))
                Fail(nameToken, "cannot initialize this type of qualifier");

            if (type.IsArray && _version == 100)
                Fail(nameToken, "arrays cannot be initialized in GLSL ES 1.00");

            if (type.ArrayLength < 0 && initializer.Type.IsArray && initializer.Type.ElementType!.Equals(type.ElementType))
                type = initializer.Type;

            if (!initializer.Type.Equals(type))
                Fail(nameToken, "cannot convert from '" + initializer.Type + "' to '" + type + "'");

            if (storage == GlslStorage.Const && initializer.Constant is null)
                Fail(nameToken, "assigning non-constant to 'const " + type + "'");

            if (isGlobal && _version == 300 && initializer.Constant is null)
                Fail(nameToken, "global variable initializers must be constant expressions");
        }
        else if (storage == GlslStorage.Const)
        {
            Fail(nameToken, "variables with qualifier 'const' must be initialized");
        }

        if (type.ArrayLength < 0)
            Fail(nameToken, "implicitly sized arrays need an initializer");

        if (type.SlotCount > MaxVariableSlots)
            Fail(nameToken, "Size of declared variable exceeds implementation-defined limit");

        if (storage is GlslStorage.None or GlslStorage.Const)
        {
            _privateSlots += type.SlotCount;
            if (_privateSlots > MaxPrivateSlots)
                Fail(nameToken, "Total size of declared private variables exceeds implementation-defined limit");
        }

        var precision = ResolvePrecision(type, qualifiers.Precision, nameToken);
        var variable = new GlslVariable(nameToken.Text, type, storage)
        {
            Precision = precision,
            IsGlobal = isGlobal,
            IsReadOnly = storage is GlslStorage.Const or GlslStorage.Uniform or GlslStorage.VertexInput or GlslStorage.FragmentInput,
            IsFlat = qualifiers.Flat || (isVarying && type.ContainsInteger),
            IsCentroid = qualifiers.Centroid,
            IsInvariant = qualifiers.Invariant || (InvariantAll && storage == GlslStorage.VertexOutput),
            Location = location,
            Line = nameToken.Line,
            ConstantValue = storage == GlslStorage.Const ? initializer!.Constant : null,
        };

        DeclareSymbol(nameToken, variable);
        if (isGlobal)
            _unit.Globals.Add(variable);

        return variable;
    }

    private GlslStatement ParseStatement()
    {
        _statementDepth++;
        if (_statementDepth > MaxStatementDepth)
            Fail(Peek(), "statements are nested too deeply");

        var statement = ParseStatementCore();
        _statementDepth--;
        return statement;
    }

    private GlslStatement ParseStatementCore()
    {
        var token = Peek();
        if (token.Kind == GlslTokenKind.EndOfFile)
            Fail(token, "syntax error: unexpected end of file");

        if (token.Is("{"))
            return ParseBlock(newScope: true);

        if (token.Is(";"))
        {
            _position++;
            return new GlslBlockStatement { Line = token.Line };
        }

        if (token.Kind == GlslTokenKind.Identifier && IsKeywordText(token.Text))
        {
            switch (token.Text)
            {
                case "if":
                    return ParseIf();
                case "for":
                    return ParseFor();
                case "while":
                    return ParseWhile();
                case "do":
                    return ParseDoWhile();
                case "switch":
                    return ParseSwitch();
                case "case":
                case "default":
                    return ParseCaseLabel();
                case "break":
                    _position++;
                    Expect(";");
                    if (_loopDepth == 0 && _switchDepth == 0)
                        Fail(token, "break statement only allowed in loops and switch statements");

                    return new GlslJumpStatement { Kind = "break", Line = token.Line };
                case "continue":
                    _position++;
                    Expect(";");
                    if (_loopDepth == 0)
                        Fail(token, "continue statement only allowed in loops");

                    return new GlslJumpStatement { Kind = "continue", Line = token.Line };
                case "discard":
                    _position++;
                    Expect(";");
                    if (_stage != GlslShaderStage.Fragment)
                        Fail(token, "discard is only allowed in fragment shaders");

                    return new GlslJumpStatement { Kind = "discard", Line = token.Line };
                case "return":
                    return ParseReturn();
                case "precision":
                    ParsePrecisionStatement();
                    return new GlslBlockStatement { Line = token.Line };
                case "else":
                    Fail(token, "syntax error: unexpected 'else'");
                    break;
            }
        }

        if (IsDeclarationStart())
            return ParseLocalDeclaration();

        var expression = ParseExpression();
        Expect(";");
        return new GlslExpressionStatement { Expression = expression, Line = token.Line };
    }

    private bool IsDeclarationStart()
    {
        var token = Peek();
        if (token.Kind != GlslTokenKind.Identifier)
            return false;

        if (IsKeywordText(token.Text) && token.Text is "const" or "lowp" or "mediump" or "highp" or "struct" or "invariant" or "uniform" or "in" or "out" or "inout" or "attribute" or "varying" or "flat" or "smooth" or "centroid" or "layout")
            return true;

        if (!IsTypeName(token))
            return false;

        var next = Peek(1);
        if (next.Kind == GlslTokenKind.Identifier)
            return true;

        if (next.Is("["))
        {
            var depth = 0;
            for (var i = 1; ; i++)
            {
                var t = Peek(i);
                if (t.Kind == GlslTokenKind.EndOfFile)
                    return false;

                if (t.Is("["))
                {
                    depth++;
                }
                else if (t.Is("]"))
                {
                    depth--;
                    if (depth == 0)
                        return !Peek(i + 1).Is("(");
                }
            }
        }

        return next.Is(";");
    }

    private GlslStatement ParseLocalDeclaration()
    {
        var first = Peek();
        var qualifiers = ParseQualifiers();
        var typeToken = Peek();
        var type = ParseTypeSpecifier(out var typePrecision, allowStructDefinition: true);
        if (qualifiers.Precision == GlslPrecision.None)
            qualifiers.Precision = typePrecision;

        if (TryAccept(";"))
            return new GlslBlockStatement { Line = first.Line };

        var declaration = new GlslDeclarationStatement { Line = first.Line };
        ParseDeclarators(qualifiers, type, typeToken, declaration, isGlobal: false);
        return declaration;
    }

    private GlslBlockStatement ParseBlock(bool newScope)
    {
        var open = Expect("{");
        if (newScope)
            PushScope();

        var block = new GlslBlockStatement { Line = open.Line };
        while (!IsPunctuator("}"))
        {
            if (Peek().Kind == GlslTokenKind.EndOfFile)
                Fail(Peek(), "syntax error: unexpected end of file");

            block.Statements.Add(ParseStatement());
        }

        _position++;
        if (newScope)
            PopScope();

        return block;
    }

    /// <summary>Parses the body of a loop or a branch: a compound statement without a new scope of its own, or a simple statement in a new scope.</summary>
    private GlslStatement ParseSubStatement()
    {
        PushScope();
        var statement = IsPunctuator("{") ? ParseBlockStatementInCurrentScope() : ParseStatement();
        PopScope();
        return statement;
    }

    /// <summary>
    /// Parses the body of a <c>while</c> or a <c>for</c> loop: it is in the scope of the variables that the loop declares, which it cannot
    /// declare again (<c>statement_no_new_scope</c>).
    /// </summary>
    private GlslStatement ParseLoopBody() => IsPunctuator("{") ? ParseBlockStatementInCurrentScope() : ParseStatement();

    private GlslBlockStatement ParseBlockStatementInCurrentScope()
    {
        _statementDepth++;
        if (_statementDepth > MaxStatementDepth)
            Fail(Peek(), "statements are nested too deeply");

        var block = ParseBlock(newScope: false);
        _statementDepth--;
        return block;
    }

    /// <summary>
    /// Parses the <c>condition</c> of the grammar, for a <c>while</c> or a <c>for</c> loop: an expression, or the declaration of
    /// a variable whose initializer is evaluated and tested by each iteration
    /// (https://registry.khronos.org/OpenGL/specs/es/3.0/GLSL_ES_Specification_3.00.pdf, chapter 9).
    /// </summary>
    private GlslExpression ParseLoopCondition(string statement)
    {
        var first = Peek();
        GlslExpression condition;
        if (IsDeclarationStart())
        {
            var qualifiers = ParseQualifiers();
            var typeToken = Peek();
            var type = ParseTypeSpecifier(out var typePrecision, allowStructDefinition: false);
            if (qualifiers.Precision == GlslPrecision.None)
                qualifiers.Precision = typePrecision;

            var nameToken = ExpectNewIdentifier();
            Expect("=");
            var initializer = ParseAssignment();
            var variable = DeclareVariable(qualifiers, type, typeToken, nameToken, initializer, isGlobal: false);
            condition = new GlslVariableExpression { Variable = variable, Type = variable.Type, Line = nameToken.Line, Depth = 1, Constant = variable.ConstantValue };
            if (condition.Constant is null)
            {
                condition = new GlslAssignmentExpression { Operator = GlslOperator.Assign, Target = condition, Value = initializer, Type = variable.Type, Line = nameToken.Line, Depth = ComputeDepth(nameToken, condition, initializer), HasCall = initializer.HasCall };
            }
        }
        else
        {
            condition = ParseExpression();
        }

        if (!condition.Type.Equals(GlslType.Bool))
            Fail(first.Line, statement, "boolean expression expected");

        return condition;
    }

    private GlslExpression ParseCondition()
    {
        Expect("(");
        var condition = ParseExpression();
        Expect(")");
        if (!condition.Type.Equals(GlslType.Bool))
            Fail(condition.Line, "(", "boolean expression expected");

        return condition;
    }

    private GlslIfStatement ParseIf()
    {
        var keyword = Next();
        var condition = ParseCondition();
        var then = ParseSubStatement();
        GlslStatement? otherwise = null;
        if (IsKeyword("else"))
        {
            _position++;
            otherwise = ParseSubStatement();
        }

        return new GlslIfStatement { Condition = condition, Then = then, Else = otherwise, Line = keyword.Line };
    }

    private GlslWhileStatement ParseWhile()
    {
        var keyword = Next();
        if (IsWebGL1Strict)
            Fail(keyword, "This type of loop is not allowed");

        // The variable that the condition declares is in the scope of the body
        PushScope();
        Expect("(");
        var condition = ParseLoopCondition("while");
        Expect(")");
        _loopDepth++;
        var body = ParseLoopBody();
        _loopDepth--;
        PopScope();
        return new GlslWhileStatement { Condition = condition, Body = body, Line = keyword.Line };
    }

    private GlslWhileStatement ParseDoWhile()
    {
        var keyword = Next();
        if (IsWebGL1Strict)
            Fail(keyword, "This type of loop is not allowed");

        _loopDepth++;
        var body = ParseSubStatement();
        _loopDepth--;
        if (!IsKeyword("while"))
            Fail(Peek(), "syntax error: expected 'while'");

        _position++;
        var condition = ParseCondition();
        Expect(";");
        return new GlslWhileStatement { Condition = condition, Body = body, IsDoWhile = true, Line = keyword.Line };
    }

    private GlslForStatement ParseFor()
    {
        var keyword = Next();
        Expect("(");
        PushScope();
        GlslStatement? initializer = null;
        if (!TryAccept(";"))
        {
            if (IsDeclarationStart())
            {
                initializer = ParseLocalDeclaration();
            }
            else
            {
                var expression = ParseExpression();
                Expect(";");
                initializer = new GlslExpressionStatement { Expression = expression, Line = expression.Line };
            }
        }

        GlslVariable? loopIndex = null;
        if (IsWebGL1Strict)
            loopIndex = CheckLoopInitializer(keyword, initializer);

        GlslExpression? condition = null;
        if (!IsPunctuator(";"))
        {
            condition = ParseLoopCondition("for");
        }

        Expect(";");
        GlslExpression? step = null;
        if (!IsPunctuator(")"))
            step = ParseExpression();

        Expect(")");
        if (loopIndex is not null)
            CheckLoopConditionAndStep(keyword, loopIndex, condition, step);

        _loopDepth++;
        if (loopIndex is not null)
            _protectedLoopIndices.Add(loopIndex);

        var body = ParseLoopBody();
        if (loopIndex is not null)
            _protectedLoopIndices.Remove(loopIndex);

        _loopDepth--;
        PopScope();
        return new GlslForStatement { Initializer = initializer, Condition = condition, Step = step, Body = body, Line = keyword.Line };
    }

    private GlslVariable CheckLoopInitializer(GlslToken keyword, GlslStatement? initializer)
    {
        if (initializer is not GlslDeclarationStatement { Declarations.Count: 1 } declaration)
            throw Error(keyword, "Invalid init declaration");

        var (variable, init) = declaration.Declarations[0];
        if (!(variable.Type.Equals(GlslType.Int) || variable.Type.Equals(GlslType.Float)))
            Fail(keyword, "Invalid type for loop index");

        if (init is null || init.Constant is null)
        {
            if (variable.ConstantValue is null)
                Fail(keyword, "Loop index cannot be initialized with non-constant expression");
        }

        variable.IsLoopIndex = true;
        return variable;
    }

    private void CheckLoopConditionAndStep(GlslToken keyword, GlslVariable loopIndex, GlslExpression? condition, GlslExpression? step)
    {
        if (condition is not GlslBinaryExpression { Operator: GlslOperator.Less or GlslOperator.Greater or GlslOperator.LessEqual or GlslOperator.GreaterEqual or GlslOperator.Equal or GlslOperator.NotEqual } binary
            || binary.Left is not GlslVariableExpression { } left || left.Variable != loopIndex)
        {
            throw Error(keyword, "Invalid condition: the loop condition must compare the loop index");
        }

        if (binary.Right.Constant is null)
            Fail(keyword, "Loop index cannot be compared with non-constant expression");

        var valid = step switch
        {
            GlslUnaryExpression { Operator: GlslOperator.PreIncrement or GlslOperator.PreDecrement or GlslOperator.PostIncrement or GlslOperator.PostDecrement, Operand: GlslVariableExpression v } => v.Variable == loopIndex,
            GlslAssignmentExpression { Operator: GlslOperator.Add or GlslOperator.Subtract, Target: GlslVariableExpression v, Value: var value } => v.Variable == loopIndex && value.Constant is not null,
            _ => false,
        };

        if (!valid)
            Fail(keyword, "Invalid expression: the loop expression must increment or decrement the loop index by a constant");
    }

    private GlslSwitchStatement ParseSwitch()
    {
        var keyword = Next();
        if (_version != 300)
            Fail(keyword, "Illegal use of reserved word");

        Expect("(");
        var selector = ParseExpression();
        Expect(")");
        if (!selector.Type.IsScalar || !selector.Type.IsInteger)
            Fail(keyword, "init-expression in a switch statement must be a scalar integer");

        Expect("{");
        PushScope();
        _switchDepth++;
        var statements = new List<GlslStatement>();
        var values = new HashSet<int>();
        var sawDefault = false;
        while (!IsPunctuator("}"))
        {
            if (Peek().Kind == GlslTokenKind.EndOfFile)
                Fail(Peek(), "syntax error: unexpected end of file");

            var statement = ParseStatement();
            if (statements.Count == 0 && statement is not GlslCaseStatement)
                Fail(keyword, "statement before the first label");

            if (statement is GlslCaseStatement label)
            {
                if (label.Value is { } value)
                {
                    if (!values.Add(value))
                        Fail(label.Line, "case", "duplicate case label");
                }
                else
                {
                    if (sawDefault)
                        Fail(label.Line, "default", "duplicate default label");

                    sawDefault = true;
                }

                if (label.LabelType is not null && !label.LabelType.Equals(selector.Type))
                    Fail(label.Line, "case", "case label type does not match the switch init-expression type");
            }

            statements.Add(statement);
        }

        _position++;
        _switchDepth--;
        PopScope();
        if (statements.Count > 0 && statements[^1] is GlslCaseStatement)
            Fail(keyword, "label followed by no statement");

        return new GlslSwitchStatement { Selector = selector, Body = statements, Line = keyword.Line };
    }

    private GlslCaseStatement ParseCaseLabel()
    {
        var keyword = Next();
        if (_version != 300)
            Fail(keyword, "Illegal use of reserved word");

        if (_switchDepth == 0)
            Fail(keyword, "case labels need to be inside switch statements");

        if (keyword.Text == "default")
        {
            Expect(":");
            return new GlslCaseStatement { Line = keyword.Line };
        }

        var value = ParseExpression();
        Expect(":");
        if (value.Constant is null || !value.Type.IsScalar || !value.Type.IsInteger)
            Fail(keyword, "case label must be a constant integer expression");

        return new GlslCaseStatement { Value = BitConverter.SingleToInt32Bits(value.Constant[0]), Line = keyword.Line, LabelType = value.Type };
    }

    private GlslJumpStatement ParseReturn()
    {
        var keyword = Next();
        var function = _currentFunction!;
        if (TryAccept(";"))
        {
            if (function.ReturnType.BaseType != GlslBaseType.Void)
                Fail(keyword, "non-void function must return a value");

            return new GlslJumpStatement { Kind = "return", Line = keyword.Line };
        }

        var value = ParseExpression();
        Expect(";");
        if (function.ReturnType.BaseType == GlslBaseType.Void)
            Fail(keyword, "void function cannot return a value");

        if (!value.Type.Equals(function.ReturnType))
            Fail(keyword, "function return is not matching type");

        return new GlslJumpStatement { Kind = "return", Value = value, Line = keyword.Line };
    }
}
