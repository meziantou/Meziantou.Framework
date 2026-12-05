#pragma warning disable MA0048 // File name must match type name: the call targets
namespace Meziantou.Framework.WebPlatform.Wgsl;

/// <summary>What a call expression calls: a function, a built-in function or a value constructor.</summary>
internal abstract class WgslCallTarget
{
    /// <summary>The types of the parameters, after the conversion of the arguments.</summary>
    public required WgslType[] ParameterTypes { get; init; }

    /// <summary>The type of the result, or null for a function without return type.</summary>
    public WgslType? ReturnType { get; init; }
}

internal sealed class WgslFunctionCallTarget : WgslCallTarget
{
    public required WgslFunctionDeclaration Function { get; init; }
}

/// <summary>The kinds of the value constructors (https://gpuweb.github.io/gpuweb/wgsl/#value-constructor-builtin-function).</summary>
internal enum WgslConstructorKind : byte
{
    /// <summary>The zero value of the type.</summary>
    Zero,

    /// <summary>The identity or the conversion of a value of the same shape (scalar, vector, matrix).</summary>
    Conversion,

    /// <summary>A vector whose components are all the scalar argument.</summary>
    Splat,

    /// <summary>The components (scalars and vectors) of a vector, the columns or the elements of a matrix, the elements of an array, the members of a structure.</summary>
    Components,
}

internal sealed class WgslConstructorCallTarget : WgslCallTarget
{
    public required WgslType Type { get; init; }

    public WgslConstructorKind Kind { get; init; }
}

internal sealed class WgslBuiltinCallTarget : WgslCallTarget
{
    public required WgslBuiltinFunction Function { get; init; }

    /// <summary>The type of the template argument of <c>bitcast</c>.</summary>
    public WgslType? TemplateType { get; init; }

    /// <summary>The index of the offset parameter of a texture function (a const-expression in [-8, 7]), or -1.</summary>
    public int OffsetIndex { get; init; } = -1;
}
