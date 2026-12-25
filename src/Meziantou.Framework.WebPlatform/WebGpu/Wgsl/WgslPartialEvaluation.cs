namespace Meziantou.Framework.WebPlatform.Wgsl;

/// <summary>
/// The errors of the operations whose operands are partly known (const-expressions or override-expressions) while the others
/// are runtime values: a division by zero, a shift by the bit width or more, the bounds of <c>clamp()</c> and <c>smoothstep()</c>,
/// the bit range of <c>insertBits()</c> and <c>extractBits()</c>, the exponent of <c>ldexp()</c>, the index of an access.
/// They are shader-creation errors for the const-expressions and pipeline-creation errors for the override-expressions.
/// </summary>
internal static class WgslPartialEvaluation
{
    /// <summary>The operator of a compound assignment (e.g. "+" for <c>+=</c>).</summary>
    public static WgslBinaryOperator GetCompoundOperator(string op) => op switch
    {
        "+" => WgslBinaryOperator.Add,
        "-" => WgslBinaryOperator.Subtract,
        "*" => WgslBinaryOperator.Multiply,
        "/" => WgslBinaryOperator.Divide,
        "%" => WgslBinaryOperator.Remainder,
        "&" => WgslBinaryOperator.And,
        "|" => WgslBinaryOperator.Or,
        "^" => WgslBinaryOperator.Xor,
        "<<" => WgslBinaryOperator.ShiftLeft,
        ">>" => WgslBinaryOperator.ShiftRight,
        _ => throw new InvalidOperationException($"Unknown operator {op}"),
    };

    /// <summary>Returns the error of an expression whose known operands are given by <paramref name="valueOf"/> (null for a runtime value).</summary>
    public static string? Check(WgslExpression expression, Func<WgslExpression, WgslConst?> valueOf)
    {
        switch (expression)
        {
            case WgslBinaryExpression binary:
                return CheckBinary(binary.Operator, binary.Left.Type, valueOf(binary.Right));

            case WgslCallExpression { Target: WgslBuiltinCallTarget { Function.Name: "clamp" }, Arguments: [_, var low, var high] }:
                if (valueOf(low) is { } lowValue && valueOf(high) is { } highValue && Pairs(lowValue, highValue).Any(static pair => pair.A.AsDouble > pair.B.AsDouble))
                    return "the low bound of clamp() is greater than its high bound";

                break;

            case WgslCallExpression { Target: WgslBuiltinCallTarget { Function.Name: "smoothstep" }, Arguments: [var low, var high, _] }:
                if (valueOf(low) is { } lowEdge && valueOf(high) is { } highEdge && Pairs(lowEdge, highEdge).Any(static pair => pair.A.AsDouble == pair.B.AsDouble))
                    return "the edges of smoothstep() are equal";

                break;

            case WgslCallExpression { Target: WgslBuiltinCallTarget { Function.Name: ("subgroupShuffle" or "subgroupShuffleUp" or "subgroupShuffleDown" or "subgroupShuffleXor") and var shuffle }, Arguments: [_, var id] }:
                if (valueOf(id) is WgslScalarConst { Int: < 0 or > 127 })
                    return $"the {(shuffle == "subgroupShuffle" ? "id" : shuffle == "subgroupShuffleXor" ? "mask" : "delta")} of {shuffle}() must be in [0, 128)";

                break;

            case WgslCallExpression { Target: WgslBuiltinCallTarget { Function.Name: "bufferView" or "bufferArrayView" }, Arguments: [{ Type: WgslPointerType { StoreType: WgslBufferType buffer } }, ..] } bufferCall:
                return CheckBufferView(bufferCall, buffer, valueOf);

            case WgslCallExpression { Target: WgslFunctionCallTarget target } functionCall:
                // The views of the runtime-sized buffer parameters, with the fixed-size buffers of the arguments
                for (var parameter = 0; parameter < functionCall.Arguments.Count; parameter++)
                {
                    if (functionCall.Arguments[parameter].Type is not WgslPointerType { StoreType: WgslBufferType { IsRuntimeSized: false } argumentBuffer })
                        continue;

                    foreach (var viewCall in target.Function.GetBufferViews(parameter))
                    {
                        if (CheckBufferView(viewCall, argumentBuffer, valueOf) is { } error)
                            return error;
                    }
                }

                break;

            case WgslIndexExpression index when valueOf(index.Index) is WgslScalarConst position:
                var baseType = ValueType(index.Base.Type);
                var length = (baseType is WgslPointerType pointer ? pointer.StoreType : baseType) switch
                {
                    WgslVectorType vector => vector.Size,
                    WgslMatrixType matrix => matrix.Columns,
                    WgslArrayType { Count: { } arrayCount } => arrayCount,
                    _ => long.MaxValue,
                };

                if (position.Int < 0 || position.Int >= length)
                    return $"the index {position.Int} is out of bounds";

                break;

            case WgslCallExpression { Target: WgslBuiltinCallTarget { Function.Name: "insertBits" }, Arguments: [_, _, var offset, var count] }:
                return CheckBitRange(valueOf(offset), valueOf(count));

            case WgslCallExpression { Target: WgslBuiltinCallTarget { Function.Name: "extractBits" }, Arguments: [_, var offset, var count] }:
                return CheckBitRange(valueOf(offset), valueOf(count));

            case WgslCallExpression { Target: WgslBuiltinCallTarget { Function.Name: "ldexp" }, Arguments: [var fraction, var exponent] }:
                var bias = ValueType(fraction.Type)?.ScalarType?.Kind switch
                {
                    WgslScalarKind.F16 => 15,
                    WgslScalarKind.F32 => 127,
                    _ => int.MaxValue - 1,
                };

                if (valueOf(exponent) is { } exponentValue && Scalars(exponentValue).Any(value => value.Int > bias + 1))
                    return "the exponent of ldexp() is too large";

                break;
        }

        return null;
    }

    /// <summary>Returns the error of a binary operator whose right operand is known (also the operator of a compound assignment).</summary>
    public static string? CheckBinary(WgslBinaryOperator op, WgslType? leftType, WgslConst? right)
    {
        if (right is null)
            return null;

        var element = ValueType(leftType)?.ScalarType;
        if (element?.Kind is not (WgslScalarKind.I32 or WgslScalarKind.U32))
            return null;

        return op switch
        {
            WgslBinaryOperator.Divide or WgslBinaryOperator.Remainder when Scalars(right).Any(static value => value.Int == 0) => "division by zero",
            WgslBinaryOperator.ShiftLeft or WgslBinaryOperator.ShiftRight when Scalars(right).Any(static value => value.Int >= 32) => "the shift amount must be less than 32",
            _ => null,
        };
    }

    /// <summary>
    /// Checks a call of bufferView or bufferArrayView with the known values of its offset, its size and the size of the buffer
    /// (https://gpuweb.github.io/gpuweb/wgsl/#bufferview-builtin).
    /// </summary>
    private static string? CheckBufferView(WgslCallExpression call, WgslBufferType buffer, Func<WgslExpression, WgslConst?> valueOf)
    {
        var target = (WgslBuiltinCallTarget)call.Target!;
        var viewType = target.TemplateType!;
        var minSize = WgslLayout.MinTypeSizeOf(viewType);
        var alignment = WgslLayout.AlignOf(viewType);
        var offset = (valueOf(call.Arguments[1]) as WgslScalarConst)?.Int;
        var size = call.Arguments.Count > 2 ? (valueOf(call.Arguments[2]) as WgslScalarConst)?.Int : null;
        var bufferSize = buffer.Size ?? (buffer.OverrideSize is { } sizeExpression ? (valueOf(sizeExpression) as WgslScalarConst)?.Int : null);
        if (offset < 0)
            return "the offset of the buffer view must not be negative";

        if (offset is { } alignedOffset && alignedOffset % alignment != 0)
            return $"the offset of the buffer view must be a multiple of {alignment}";

        if (bufferSize is { } fixedSize && minSize > fixedSize)
            return $"the buffer ({fixedSize} bytes) is too small for {viewType.Name} ({minSize} bytes)";

        if (call.Arguments.Count == 2)
        {
            if (bufferSize is { } length && offset is { } start && start + minSize > length)
                return $"the view of {viewType.Name} at the offset {start} exceeds the buffer ({length} bytes)";

            return null;
        }

        if (size < 0)
            return "the size of the buffer view must not be negative";

        if (size is { } viewSize)
        {
            if (minSize > viewSize)
                return $"the size of the buffer view ({viewSize} bytes) is too small for {viewType.Name} ({minSize} bytes)";

            var array = WgslLayout.RuntimeSizedArrayOf(viewType)!;
            if ((viewSize - WgslLayout.ArrayOffsetOf(viewType)) % WgslLayout.StrideOf(array) != 0)
                return $"the size of the buffer view must be the offset of the runtime-sized array plus a multiple of its stride ({WgslLayout.StrideOf(array)})";
        }

        if (bufferSize is { } total && (offset is not null || size is not null) && (offset ?? 0) + (size ?? 0) > total)
            return $"the buffer view exceeds the buffer ({total} bytes)";

        return null;
    }

    /// <summary>The type of the value of an expression (the store type of a memory view).</summary>
    private static WgslType? ValueType(WgslType? type) => type switch
    {
        WgslReferenceType reference => reference.StoreType,
        WgslSwizzleViewType view => view.ValueType,
        _ => type,
    };

    private static string? CheckBitRange(WgslConst? offset, WgslConst? count)
    {
        if (offset is WgslScalarConst offsetValue && count is WgslScalarConst countValue && offsetValue.Int + countValue.Int > 32)
            return "the offset plus the count of the bits must be at most 32";

        return null;
    }

    private static IEnumerable<WgslScalarConst> Scalars(WgslConst value) => value is WgslScalarConst scalar ? [scalar] : ((WgslCompositeConst)value).Elements.SelectMany(Scalars);

    private static IEnumerable<(WgslScalarConst A, WgslScalarConst B)> Pairs(WgslConst a, WgslConst b) => Scalars(a).Zip(Scalars(b));
}
