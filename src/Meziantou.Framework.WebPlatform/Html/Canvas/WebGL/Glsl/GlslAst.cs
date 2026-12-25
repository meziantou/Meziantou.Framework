using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Glsl;

/// <summary>The storage qualifier of a variable.</summary>
internal enum GlslStorage : byte
{
    /// <summary>A local variable, or a global variable without storage qualifier.</summary>
    None,
    Const,
    Uniform,

    /// <summary>A vertex shader input (<c>attribute</c>, or <c>in</c> in ES 3.00).</summary>
    VertexInput,

    /// <summary>A vertex shader output (<c>varying</c>, or <c>out</c> in ES 3.00).</summary>
    VertexOutput,

    /// <summary>A fragment shader input (<c>varying</c>, or <c>in</c> in ES 3.00).</summary>
    FragmentInput,

    /// <summary>A fragment shader output (ES 3.00 <c>out</c>).</summary>
    FragmentOutput,
    ParameterIn,
    ParameterOut,
    ParameterInOut,

    /// <summary>A built-in variable (gl_Position, gl_FragCoord, ...).</summary>
    BuiltIn,
}

/// <summary>A variable: a global, a local, a parameter, a built-in variable or a member of a uniform block.</summary>
internal sealed class GlslVariable(string name, GlslType type, GlslStorage storage)
{
    public string Name { get; } = name;

    public GlslType Type { get; set; } = type;

    public GlslStorage Storage { get; } = storage;

    public GlslPrecision Precision { get; set; }

    /// <summary>The value of a constant variable.</summary>
    public float[]? ConstantValue { get; set; }

    public bool IsReadOnly { get; set; }

    public bool IsGlobal { get; set; }

    public bool IsFlat { get; set; }

    public bool IsCentroid { get; set; }

    public bool IsInvariant { get; set; }

    /// <summary>The location of a <c>layout(location = n)</c> qualifier, or -1.</summary>
    public int Location { get; set; } = -1;

    /// <summary>The block of a member of a uniform block.</summary>
    public GlslInterfaceBlock? Block { get; set; }

    /// <summary>Whether a member of a block is laid out row-major.</summary>
    public bool IsRowMajor { get; set; }

    public int Line { get; set; }

    /// <summary>Whether a loop index of a WebGL 1 <c>for</c> loop (Appendix A).</summary>
    public bool IsLoopIndex { get; set; }

    public override string ToString() => Name;
}

/// <summary>A uniform block.</summary>
internal sealed class GlslInterfaceBlock(string name, string? instanceName, int arrayLength)
{
    public string Name { get; } = name;

    public string? InstanceName { get; } = instanceName;

    /// <summary>The length of an array of instances, or 0.</summary>
    public int ArrayLength { get; } = arrayLength;

    public List<GlslVariable> Members { get; } = [];

    /// <summary>The variable of the instance (for blocks with an instance name).</summary>
    public GlslVariable? Instance { get; set; }

    public bool IsRowMajor { get; set; }
}

/// <summary>The types of the parameters of a function, which identify it among its overloads.</summary>
internal readonly struct GlslParameterTypes(List<GlslType> types) : IEquatable<GlslParameterTypes>
{
    private readonly List<GlslType> _types = types;

    public bool Equals(GlslParameterTypes other) => CollectionsMarshal.AsSpan(_types).SequenceEqual(CollectionsMarshal.AsSpan(other._types));

    public override bool Equals([NotNullWhen(true)] object? obj) => obj is GlslParameterTypes other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var type in _types)
        {
            hash.Add(type);
        }

        return hash.ToHashCode();
    }
}

/// <summary>A user-defined function.</summary>
internal sealed class GlslFunction(string name, GlslType returnType, List<GlslVariable> parameters)
{
    public string Name { get; } = name;

    public GlslType ReturnType { get; } = returnType;

    public List<GlslVariable> Parameters { get; } = parameters;

    public GlslBlockStatement? Body { get; set; }

    public int Line { get; set; }

    /// <summary>The variables referenced by the body.</summary>
    public HashSet<GlslVariable> References { get; } = [];

    /// <summary>The variables written by the body.</summary>
    public HashSet<GlslVariable> Writes { get; } = [];

    public HashSet<GlslFunction> Calls { get; } = [];

    /// <summary>The deepest nesting of the body (statements and expressions, calls included), for the stack limit.</summary>
    public int StackDepth { get; set; }

    public string Signature => Name + "(" + string.Join(", ", Parameters.Select(p => p.Type.ToString())) + ")";
}

/// <summary>A checked shader: the globals, the functions and the interface of the shader.</summary>
internal sealed class GlslTranslationUnit
{
    public GlslShaderStage Stage { get; init; }

    public int Version { get; init; }

    /// <summary>The declarations of the global variables, in order (their initializers run before main).</summary>
    public List<GlslDeclarationStatement> GlobalDeclarations { get; } = [];

    public List<GlslVariable> Globals { get; } = [];

    public List<GlslFunction> Functions { get; } = [];

    public GlslFunction? Main { get; set; }

    /// <summary>The pseudo function of the initializers of the global variables (its references and calls).</summary>
    public GlslFunction GlobalInitializer { get; } = new("<global>", GlslType.Void, []);

    public List<GlslInterfaceBlock> Blocks { get; } = [];

    public Dictionary<string, GlslVariable> BuiltIns { get; } = new(StringComparer.Ordinal);

    public HashSet<string> EnabledExtensions { get; } = new(StringComparer.Ordinal);

    /// <summary>The variables statically used by the functions reachable from main (and the global initializers).</summary>
    public HashSet<GlslVariable> UsedVariables { get; } = [];

    /// <summary>The variables written by the functions reachable from main.</summary>
    public HashSet<GlslVariable> WrittenVariables { get; } = [];

    public int MaxDrawBuffers { get; init; }
}

/// <summary>The operators of the expressions.</summary>
internal enum GlslOperator : byte
{
    Add,
    Subtract,
    Multiply,
    Divide,
    Modulo,
    ShiftLeft,
    ShiftRight,
    BitwiseAnd,
    BitwiseOr,
    BitwiseXor,
    Less,
    Greater,
    LessEqual,
    GreaterEqual,
    Equal,
    NotEqual,
    LogicalAnd,
    LogicalOr,
    LogicalXor,
    Negate,
    Plus,
    LogicalNot,
    BitwiseNot,
    PreIncrement,
    PreDecrement,
    PostIncrement,
    PostDecrement,
    Assign,
}

/// <summary>A checked expression.</summary>
internal abstract class GlslExpression
{
    public required GlslType Type { get; init; }

    public int Line { get; init; }

    /// <summary>The folded value of a constant expression.</summary>
    public float[]? Constant { get; set; }

    /// <summary>The depth of the tree.</summary>
    public int Depth { get; init; }

    /// <summary>Whether the expression calls a user function (that may discard).</summary>
    public bool HasCall { get; init; }
}

internal sealed class GlslLiteralExpression : GlslExpression;

internal sealed class GlslVariableExpression : GlslExpression
{
    public required GlslVariable Variable { get; init; }
}

internal sealed class GlslBinaryExpression : GlslExpression
{
    public required GlslOperator Operator { get; init; }

    public required GlslExpression Left { get; init; }

    public required GlslExpression Right { get; init; }
}

internal sealed class GlslUnaryExpression : GlslExpression
{
    public required GlslOperator Operator { get; init; }

    public required GlslExpression Operand { get; init; }
}

/// <summary>An assignment: <see cref="Operator"/> is <see cref="GlslOperator.Assign"/> or the binary operator of a compound assignment.</summary>
internal sealed class GlslAssignmentExpression : GlslExpression
{
    public required GlslOperator Operator { get; init; }

    public required GlslExpression Target { get; init; }

    public required GlslExpression Value { get; init; }
}

internal sealed class GlslConditionalExpression : GlslExpression
{
    public required GlslExpression Condition { get; init; }

    public required GlslExpression WhenTrue { get; init; }

    public required GlslExpression WhenFalse { get; init; }
}

internal sealed class GlslSequenceExpression : GlslExpression
{
    public required GlslExpression Left { get; init; }

    public required GlslExpression Right { get; init; }
}

internal sealed class GlslIndexExpression : GlslExpression
{
    public required GlslExpression Base { get; init; }

    public required GlslExpression Index { get; init; }
}

internal sealed class GlslFieldExpression : GlslExpression
{
    public required GlslExpression Base { get; init; }

    public required int FieldIndex { get; init; }
}

internal sealed class GlslSwizzleExpression : GlslExpression
{
    public required GlslExpression Base { get; init; }

    public required int[] Components { get; init; }
}

internal sealed class GlslConstructorExpression : GlslExpression
{
    public required GlslExpression[] Arguments { get; init; }
}

internal sealed class GlslCallExpression : GlslExpression
{
    public required GlslFunction Function { get; init; }

    public required GlslExpression[] Arguments { get; init; }
}

internal sealed class GlslBuiltinCallExpression : GlslExpression
{
    public required GlslBuiltinOverload Builtin { get; init; }

    public required GlslExpression[] Arguments { get; init; }
}

/// <summary>A checked statement.</summary>
internal abstract class GlslStatement
{
    public int Line { get; init; }
}

internal sealed class GlslBlockStatement : GlslStatement
{
    public List<GlslStatement> Statements { get; } = [];
}

internal sealed class GlslExpressionStatement : GlslStatement
{
    public required GlslExpression Expression { get; init; }
}

internal sealed class GlslDeclarationStatement : GlslStatement
{
    public List<(GlslVariable Variable, GlslExpression? Initializer)> Declarations { get; } = [];
}

internal sealed class GlslIfStatement : GlslStatement
{
    public required GlslExpression Condition { get; init; }

    public required GlslStatement Then { get; init; }

    public GlslStatement? Else { get; init; }
}

internal sealed class GlslForStatement : GlslStatement
{
    public GlslStatement? Initializer { get; init; }

    public GlslExpression? Condition { get; init; }

    public GlslExpression? Step { get; init; }

    public required GlslStatement Body { get; init; }
}

internal sealed class GlslWhileStatement : GlslStatement
{
    public required GlslExpression Condition { get; init; }

    public required GlslStatement Body { get; init; }

    public bool IsDoWhile { get; init; }
}

internal sealed class GlslSwitchStatement : GlslStatement
{
    public required GlslExpression Selector { get; init; }

    public required List<GlslStatement> Body { get; init; }
}

/// <summary>A case label (<see cref="Value"/> is null for <c>default</c>).</summary>
internal sealed class GlslCaseStatement : GlslStatement
{
    public int? Value { get; init; }

    /// <summary>The type of the label expression.</summary>
    public GlslType? LabelType { get; init; }
}

internal sealed class GlslJumpStatement : GlslStatement
{
    /// <summary>One of break, continue, discard, return.</summary>
    public required string Kind { get; init; }

    public GlslExpression? Value { get; init; }
}
