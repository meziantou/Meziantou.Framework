#pragma warning disable MA0048 // File name must match type name: the built-in functions
using System.Numerics;

namespace Meziantou.Framework.WebPlatform.Wgsl;

/// <summary>The scalar types an overload accepts for its type parameter S.</summary>
[Flags]
internal enum WgslScalarSet : byte
{
    None = 0,
    AbstractInt = 1,
    AbstractFloat = 2,
    I32 = 4,
    U32 = 8,
    F32 = 16,
    F16 = 32,
    Bool = 64,

    Float = AbstractFloat | F32 | F16,
    Integer = I32 | U32,
    AbstractInteger = AbstractInt | I32 | U32,
    SignedNumeric = AbstractInt | AbstractFloat | I32 | F32 | F16,
    Numeric = AbstractInt | AbstractFloat | I32 | U32 | F32 | F16,
    Scalar = Numeric | Bool,
}

/// <summary>
/// An overload of a built-in function: the patterns of its parameters and of its result. A pattern is <c>T</c> (S or
/// vecN&lt;S&gt;), <c>S</c>, <c>vN</c> (vecN&lt;S&gt;), <c>v2</c>/<c>v3</c>/<c>v4</c>, <c>M</c> (matCxR&lt;S&gt;),
/// <c>MT</c> (matRxC&lt;S&gt;), <c>MS</c> (matNxN&lt;S&gt;), <c>B</c> (bool with the shape of T), <c>I</c> (i32 with the
/// shape of T), <c>U</c> (u32 with the shape of T), or a concrete type name (u32, vec4&lt;f32&gt;, ...).
/// </summary>
internal sealed record WgslOverload(string[] Parameters, string? Result, WgslScalarSet Set);

/// <summary>A built-in function (https://gpuweb.github.io/gpuweb/wgsl/#builtin-functions).</summary>
internal sealed class WgslBuiltinFunction
{
    public required string Name { get; init; }

    public List<WgslOverload> Overloads { get; } = [];

    /// <summary>The resolution of the functions whose overloads are not described by patterns (textures, atomics, ...).</summary>
    public Func<WgslType?, IReadOnlyList<WgslExpression>, WgslType[], WgslBuiltinResolution>? Resolver { get; init; }

    /// <summary>The evaluation of a call whose arguments are constant; null for the functions that only run in a shader.</summary>
    public Func<WgslConst[], WgslBuiltinCallTarget, WgslConst>? Evaluate { get; set; }

    /// <summary>Whether each component of the result depends only on the same component of the arguments (the scalars apply to all the components).</summary>
    public bool IsComponentWise { get; set; }

    /// <summary>A function whose result may be ignored (the atomics): it is not @must_use.</summary>
    public bool IsCallStatementAllowed { get; init; }

    /// <summary>The enable-extension the function requires.</summary>
    public string? Extension { get; init; }

    /// <summary>The shader stages that can call the function (null: all).</summary>
    public WgslShaderStage[]? Stages { get; init; }

    /// <summary>A component-wise function on the floating point types (the computation is done on doubles, then rounded).</summary>
    public Func<double, double>? Float1 { get; init; }

    public Func<double, double, double>? Float2 { get; init; }

    public Func<double, double, double, double>? Float3 { get; init; }

    /// <summary>A component-wise function on the integer types: (value, type) -> value.</summary>
    public Func<long, WgslScalarKind, long>? Int1 { get; init; }

    public Func<long, long, WgslScalarKind, long>? Int2 { get; init; }

    public Func<long, long, long, WgslScalarKind, long>? Int3 { get; init; }

    /// <summary>The conversion of the components of a vector to a 32-bit integer.</summary>
    public WgslPackFunction? Pack { get; init; }

    /// <summary>The conversion of a 32-bit integer to the components of a vector.</summary>
    public WgslUnpackFunction? Unpack { get; init; }
}

internal delegate uint WgslPackFunction(ReadOnlySpan<double> values);

internal delegate void WgslUnpackFunction(uint value, Span<double> result);

internal sealed record WgslBuiltinResolution(WgslBuiltinCallTarget? Target, string? Error);

/// <summary>The table of the built-in functions, their overload resolution and their evaluation on constant values.</summary>
internal static partial class WgslBuiltins
{
    // The stages are declared before the functions in this file: the static fields of a partial class are initialized in
    // the textual order of each file, and the order of the files is unspecified
    private static readonly WgslShaderStage[] FragmentAndCompute = [WgslShaderStage.Fragment, WgslShaderStage.Compute];
    private static readonly WgslShaderStage[] FragmentOnly = [WgslShaderStage.Fragment];

    private static readonly Dictionary<string, WgslBuiltinFunction> Functions = CreateFunctions();

    public static bool IsBuiltinFunction(string name) => Functions.ContainsKey(name);

    public static WgslBuiltinFunction? Get(string name) => Functions.GetValueOrDefault(name);

    /// <summary>Resolves the overload of a call (https://gpuweb.github.io/gpuweb/wgsl/#overload-resolution-section).</summary>
    public static WgslBuiltinResolution Resolve(string name, WgslType? templateType, IReadOnlyList<WgslExpression> arguments, WgslType[] argumentTypes)
    {
        var function = Functions[name];
        if (function.Resolver is { } resolver)
        {
            var resolution = resolver(templateType, arguments, argumentTypes);
            if (resolution.Target is { } resolved && !ReferenceEquals(resolved.Function, function))
            {
                return new WgslBuiltinResolution(new WgslBuiltinCallTarget { Function = function, ParameterTypes = resolved.ParameterTypes, ReturnType = resolved.ReturnType, TemplateType = resolved.TemplateType, OffsetIndex = resolved.OffsetIndex }, null);
            }

            return resolution;
        }

        if (templateType is not null)
            return Error($"'{name}' does not take template arguments");

        WgslType[]? bestParameters = null;
        WgslType? bestResult = null;
        var bestRank = int.MaxValue;
        foreach (var overload in function.Overloads)
        {
            if (TryMatch(overload, argumentTypes, out var parameters, out var result, out var rank) && rank < bestRank)
            {
                bestRank = rank;
                bestParameters = parameters;
                bestResult = result;
            }
        }

        if (bestParameters is null)
            return Error($"no matching overload for {name}({WgslNames.FormatTypes(argumentTypes)})");

        return new WgslBuiltinResolution(new WgslBuiltinCallTarget { Function = function, ParameterTypes = bestParameters, ReturnType = bestResult }, null);
    }

    private static WgslBuiltinResolution Error(string message) => new(null, message);

    private static WgslBuiltinResolution Ok(WgslType[] parameters, WgslType? result) => new(new WgslBuiltinCallTarget { Function = Placeholder, ParameterTypes = parameters, ReturnType = result }, null);

    private static WgslBuiltinResolution Ok(WgslType[] parameters, WgslType? result, WgslType? templateType) => new(new WgslBuiltinCallTarget { Function = Placeholder, ParameterTypes = parameters, ReturnType = result, TemplateType = templateType }, null);

    private static WgslBuiltinResolution OkWithOffset(WgslType[] parameters, WgslType? result, int offsetIndex) => new(new WgslBuiltinCallTarget { Function = Placeholder, ParameterTypes = parameters, ReturnType = result, OffsetIndex = offsetIndex }, null);

    private static readonly WgslBuiltinFunction Placeholder = new() { Name = "" };

    // ---- Pattern matching

    private static bool TryMatch(WgslOverload overload, WgslType[] arguments, out WgslType[] parameters, out WgslType? result, out int rank)
    {
        parameters = [];
        result = null;
        rank = 0;
        if (arguments.Length != overload.Parameters.Length)
            return false;

        // Infer the shape variables (N, C, R) and the candidate element types of S
        int? n = null;
        int? columns = null;
        int? rows = null;
        var elements = new List<WgslScalarType>();
        for (var i = 0; i < arguments.Length; i++)
        {
            if (!Infer(overload.Parameters[i], arguments[i], ref n, ref columns, ref rows, elements))
                return false;
        }

        // The element type: the type all the candidates convert to, in the set of the overload, with the lowest rank
        WgslScalarType? s = null;
        if (elements.Count > 0)
        {
            var common = elements[0];
            foreach (var element in elements)
            {
                if (WgslConversions.CommonType(common, element) is not WgslScalarType next)
                    return false;

                common = next;
            }

            s = PickInSet(common, overload.Set);
            if (s is null)
                return false;
        }

        parameters = new WgslType[arguments.Length];
        for (var i = 0; i < arguments.Length; i++)
        {
            // ldexp: the exponent of an abstract fraction is abstract-int or i32
            var isConcreteExponent = overload.Parameters[i] == "I" && arguments[i].ScalarType is { IsAbstract: false };
            var parameter = Substitute(overload.Parameters[i], isConcreteExponent ? WgslScalarType.F32 : s, n, columns, rows);
            if (parameter is null)
                return false;

            var parameterRank = WgslConversions.Rank(arguments[i], parameter);
            if (parameterRank == int.MaxValue)
                return false;

            rank += parameterRank;
            parameters[i] = parameter;
        }

        if (overload.Result is not null)
        {
            result = Substitute(overload.Result, s, n, columns, rows);
            if (result is null)
                return false;
        }

        return true;
    }

    /// <summary>The scalar of the set to which a type converts with the lowest rank (the type itself when it is in the set).</summary>
    private static WgslScalarType? PickInSet(WgslScalarType type, WgslScalarSet set)
    {
        WgslScalarType? best = null;
        var bestRank = int.MaxValue;
        foreach (var candidate in new[] { WgslScalarType.AbstractInt, WgslScalarType.AbstractFloat, WgslScalarType.I32, WgslScalarType.U32, WgslScalarType.F32, WgslScalarType.F16, WgslScalarType.Bool })
        {
            if (!set.HasFlag(ToSet(candidate)))
                continue;

            var rank = WgslConversions.Rank(type, candidate);
            if (rank < bestRank)
            {
                bestRank = rank;
                best = candidate;
            }
        }

        return best;
    }

    private static WgslScalarSet ToSet(WgslScalarType type) => type.Kind switch
    {
        WgslScalarKind.AbstractInt => WgslScalarSet.AbstractInt,
        WgslScalarKind.AbstractFloat => WgslScalarSet.AbstractFloat,
        WgslScalarKind.I32 => WgslScalarSet.I32,
        WgslScalarKind.U32 => WgslScalarSet.U32,
        WgslScalarKind.F32 => WgslScalarSet.F32,
        WgslScalarKind.F16 => WgslScalarSet.F16,
        _ => WgslScalarSet.Bool,
    };

    private static bool Infer(string pattern, WgslType argument, ref int? n, ref int? columns, ref int? rows, List<WgslScalarType> elements)
    {
        switch (pattern)
        {
            case "T":
            {
                var size = argument switch
                {
                    WgslScalarType => 0,
                    WgslVectorType vector => vector.Size,
                    _ => -1,
                };

                if (size < 0 || (n is { } existing && existing != size))
                    return false;

                n = size;
                elements.Add(argument.ScalarType!);
                return true;
            }

            case "S":
                if (argument is not WgslScalarType scalar)
                    return false;

                elements.Add(scalar);
                return true;

            case "vN":
                if (argument is not WgslVectorType vectorN || (n is { } existingN && existingN != vectorN.Size))
                    return false;

                n = vectorN.Size;
                elements.Add(vectorN.Element);
                return true;

            case "v2" or "v3" or "v4":
                if (argument is not WgslVectorType fixedVector || fixedVector.Size != pattern[1] - '0')
                    return false;

                elements.Add(fixedVector.Element);
                return true;

            case "M" or "MS":
                if (argument is not WgslMatrixType matrix)
                    return false;

                if (pattern == "MS" && matrix.Columns != matrix.Rows)
                    return false;

                columns = matrix.Columns;
                rows = matrix.Rows;
                elements.Add(matrix.Element);
                return true;

            case "B" or "I" or "U":
            {
                var size = argument switch
                {
                    WgslScalarType => 0,
                    WgslVectorType vector => vector.Size,
                    _ => -1,
                };

                if (size < 0 || (n is { } existing && existing != size))
                    return false;

                n = size;
                return true;
            }

            default:
                return true;
        }
    }

    private static WgslType? Substitute(string pattern, WgslScalarType? s, int? n, int? columns, int? rows)
    {
        switch (pattern)
        {
            case "T":
                return s is null ? null : n is null or 0 ? s : new WgslVectorType(n.Value, s);
            case "S":
                return s;
            case "vN":
                return s is null || n is null or 0 ? null : new WgslVectorType(n.Value, s);
            case "v2" or "v3" or "v4":
                return s is null ? null : new WgslVectorType(pattern[1] - '0', s);
            case "M" or "MS":
                return s is null || columns is null ? null : new WgslMatrixType(columns.Value, rows!.Value, s);
            case "MT":
                return s is null || columns is null ? null : new WgslMatrixType(rows!.Value, columns.Value, s);
            case "B":
                return n is null or 0 ? WgslScalarType.Bool : new WgslVectorType(n.Value, WgslScalarType.Bool);
            case "I":
            {
                // i32, or abstract-int when the element type is abstract (ldexp)
                var element = s is { IsAbstract: true } ? WgslScalarType.AbstractInt : WgslScalarType.I32;
                return n is null or 0 ? element : new WgslVectorType(n.Value, element);
            }

            case "U":
                return n is null or 0 ? WgslScalarType.U32 : new WgslVectorType(n.Value, WgslScalarType.U32);
            case "frexp":
                return s is null ? null : FrexpResult(n ?? 0, s);
            case "modf":
                return s is null ? null : ModfResult(n ?? 0, s);
            default:
                return ParseConcreteType(pattern);
        }
    }

    private static WgslType? ParseConcreteType(string name) => name switch
    {
        "bool" => WgslScalarType.Bool,
        "i32" => WgslScalarType.I32,
        "u32" => WgslScalarType.U32,
        "f32" => WgslScalarType.F32,
        "vec2<f32>" => new WgslVectorType(2, WgslScalarType.F32),
        "vec4<f32>" => new WgslVectorType(4, WgslScalarType.F32),
        "vec4<i32>" => new WgslVectorType(4, WgslScalarType.I32),
        "vec4<u32>" => new WgslVectorType(4, WgslScalarType.U32),
        _ => null,
    };

    // ---- The predeclared result structures (https://gpuweb.github.io/gpuweb/wgsl/#frexp-builtin)

    private static readonly Dictionary<string, WgslStructType> ResultStructs = new(StringComparer.Ordinal);

    private static WgslStructType GetResultStruct(string name, params (string Name, WgslType Type)[] members)
    {
        lock (ResultStructs)
        {
            if (ResultStructs.TryGetValue(name, out var existing))
                return existing;

            var type = new WgslStructType(name, isBuiltin: true);
            for (var i = 0; i < members.Length; i++)
            {
                type.AddMember(new WgslStructMember { Name = members[i].Name, Type = members[i].Type, Index = i });
            }

            WgslLayout.ComputeStructLayout(type, checker: null, diagnostics: null);
            ResultStructs[name] = type;
            return type;
        }
    }

    public static WgslStructType FrexpResult(int size, WgslScalarType element)
    {
        var exponent = element.IsAbstract ? WgslScalarType.AbstractInt : WgslScalarType.I32;
        return size == 0
            ? GetResultStruct("__frexp_result_" + element.Name, ("fract", element), ("exp", exponent))
            : GetResultStruct($"__frexp_result_vec{size}_{element.Name}", ("fract", new WgslVectorType(size, element)), ("exp", new WgslVectorType(size, exponent)));
    }

    public static WgslStructType ModfResult(int size, WgslScalarType element) => size == 0
        ? GetResultStruct("__modf_result_" + element.Name, ("fract", element), ("whole", element))
        : GetResultStruct($"__modf_result_vec{size}_{element.Name}", ("fract", new WgslVectorType(size, element)), ("whole", new WgslVectorType(size, element)));

    public static WgslStructType AtomicCompareExchangeResult(WgslScalarType element) =>
        GetResultStruct("__atomic_compare_exchange_result_" + element.Name, ("old_value", element), ("exchanged", WgslScalarType.Bool));

    /// <summary>The concrete structure of an abstract frexp or modf result.</summary>
    public static WgslStructType ConcretizeResultStruct(WgslStructType type)
    {
        var first = type.Members[0].Type;
        var size = (first as WgslVectorType)?.Size ?? 0;
        return type.Name.StartsWith("__frexp", StringComparison.Ordinal) ? FrexpResult(size, WgslScalarType.F32) : ModfResult(size, WgslScalarType.F32);
    }

    // ---- Arguments that must be const-expressions

    public static void CheckConstArguments(WgslCallExpression call, WgslBuiltinCallTarget target, WgslDiagnostics diagnostics)
    {
        var name = call.Callee.Name;
        if (name is "subgroupBroadcast" or "quadBroadcast")
        {
            // The id of the invocation: a const-expression in [0, 128) (in [0, 4) for a quad)
            var id = call.Arguments[1];
            var count = name == "quadBroadcast" ? 4 : 128;
            // (the value of a short-circuited operand whose evaluation failed is invented: it is not checked)
            if (id.HasPlaceholderValue)
                return;

            if (id.Constant is not WgslScalarConst value)
            {
                diagnostics.Fail(id.Offset, id.Length, $"the id of {name}() must be a const-expression");
            }
            else if (value.Int < 0 || value.Int >= count)
            {
                diagnostics.Fail(id.Offset, id.Length, $"the id of {name}() must be in [0, {count})");
            }

            return;
        }

        if (!name.StartsWith("texture", StringComparison.Ordinal))
            return;

        for (var i = 0; i < call.Arguments.Count; i++)
        {
            var argument = call.Arguments[i];
            var parameterType = target.ParameterTypes[i];

            // The value of a short-circuited operand whose evaluation failed is invented: it is not checked
            if (argument.HasPlaceholderValue)
                continue;

            // The offset of the sampling functions: a const-expression in [-8, 7]
            if (i == target.OffsetIndex && argument.Constant is null)
            {
                diagnostics.Fail(argument.Offset, argument.Length, "the offset must be a const-expression");
            }

            if (i == target.OffsetIndex && argument.Constant is WgslCompositeConst offset)
            {
                foreach (var component in offset.Elements)
                {
                    if (((WgslScalarConst)component).Int is < -8 or > 7)
                    {
                        diagnostics.Fail(argument.Offset, argument.Length, "the components of the offset must be in [-8, 7]");
                    }
                }
            }

            // The component of textureGather: a const-expression in [0, 3]
            if (name == "textureGather" && i == 0 && parameterType is WgslScalarType)
            {
                if (argument.Constant is not WgslScalarConst component)
                {
                    diagnostics.Fail(argument.Offset, argument.Length, "the component must be a const-expression");
                    return;
                }

                if (component.Int is < 0 or > 3)
                {
                    diagnostics.Fail(argument.Offset, argument.Length, "the component must be in [0, 3]");
                }
            }
        }
    }

    // ---- Helpers of the evaluation

    internal static double F(WgslConst value) => ((WgslScalarConst)value).Float;

    internal static long I(WgslConst value) => ((WgslScalarConst)value).Int;

    internal static WgslScalarType ElementOf(WgslType type) => type.ScalarType!;

    /// <summary>A component-wise evaluation of a function with one argument.</summary>
    private static Func<WgslConst[], WgslBuiltinCallTarget, WgslConst> ComponentWise1(WgslBuiltinFunction function)
    {
        function.IsComponentWise = true;
        return (arguments, target) => WgslConstEvaluator.Map(arguments[0], target.ReturnType!, x => Apply1(function, x, target));
    }

    private static WgslScalarConst Apply1(WgslBuiltinFunction function, WgslScalarConst x, WgslBuiltinCallTarget target)
    {
        var type = ElementOf(target.ReturnType!);
        if (type.IsFloat && function.Float1 is { } f)
            return WgslConstEvaluator.MakeFloat(type, f(x.Float));

        if (function.Int1 is { } i)
            return MakeIntChecked(type, () => i(x.Int, type.Kind));

        throw new WgslConstEvalException($"'{function.Name}' cannot be evaluated");
    }

    private static Func<WgslConst[], WgslBuiltinCallTarget, WgslConst> ComponentWise2(WgslBuiltinFunction function)
    {
        function.IsComponentWise = true;
        return (arguments, target) => WgslConstEvaluator.Map2(arguments[0], arguments[1], target.ReturnType!, (x, y) =>
        {
            var type = ElementOf(target.ReturnType!);
            if (type.IsFloat && function.Float2 is { } f)
                return WgslConstEvaluator.MakeFloat(type, f(x.Float, y.Float));

            if (function.Int2 is { } i)
                return MakeIntChecked(type, () => i(x.Int, y.Int, type.Kind));

            throw new WgslConstEvalException($"'{function.Name}' cannot be evaluated");
        });
    }

    private static Func<WgslConst[], WgslBuiltinCallTarget, WgslConst> ComponentWise3(WgslBuiltinFunction function)
    {
        function.IsComponentWise = true;
        return ComponentWise3Core(function);
    }

    private static Func<WgslConst[], WgslBuiltinCallTarget, WgslConst> ComponentWise3Core(WgslBuiltinFunction function) => (arguments, target) =>
    {
        var type = ElementOf(target.ReturnType!);
        var result = target.ReturnType!;
        return Map3(arguments[0], arguments[1], arguments[2], result, (x, y, z) =>
        {
            if (type.IsFloat && function.Float3 is { } f)
                return WgslConstEvaluator.MakeFloat(type, f(x.Float, y.Float, z.Float));

            if (function.Int3 is { } i)
                return MakeIntChecked(type, () => i(x.Int, y.Int, z.Int, type.Kind));

            throw new WgslConstEvalException($"'{function.Name}' cannot be evaluated");
        });
    };

    internal static WgslConst Map3(WgslConst a, WgslConst b, WgslConst c, WgslType resultType, Func<WgslScalarConst, WgslScalarConst, WgslScalarConst, WgslScalarConst> function)
    {
        if (resultType is WgslScalarType)
            return function((WgslScalarConst)a, (WgslScalarConst)b, (WgslScalarConst)c);

        var vector = (WgslVectorType)resultType;
        var elements = new WgslConst[vector.Size];
        for (var i = 0; i < elements.Length; i++)
        {
            elements[i] = function(
                (WgslScalarConst)(a is WgslScalarConst ? a : a.GetElement(i)),
                (WgslScalarConst)(b is WgslScalarConst ? b : b.GetElement(i)),
                (WgslScalarConst)(c is WgslScalarConst ? c : c.GetElement(i)));
        }

        return new WgslCompositeConst(resultType, elements);
    }

    private static WgslScalarConst MakeIntChecked(WgslScalarType type, Func<long> compute)
    {
        try
        {
            return WgslConstEvaluator.MakeInt(type, compute());
        }
        catch (OverflowException)
        {
            throw new WgslConstEvalException($"the result cannot be represented as {type.Name}");
        }
    }

    /// <summary>Wraps an integer to its concrete type (the runtime semantics).</summary>
    internal static long Wrap(long value, WgslScalarKind kind) => kind switch
    {
        WgslScalarKind.I32 => unchecked((int)value),
        WgslScalarKind.U32 => unchecked((uint)value),
        _ => value,
    };

    internal static int BitWidth(WgslScalarKind kind) => kind == WgslScalarKind.AbstractInt ? 64 : 32;

    internal static BigInteger ToBig(long value) => value;
}
