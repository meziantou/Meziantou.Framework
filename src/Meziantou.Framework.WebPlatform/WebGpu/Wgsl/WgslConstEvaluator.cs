using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace Meziantou.Framework.WebPlatform.Wgsl;

/// <summary>An error of the evaluation of a const-expression or an override-expression (e.g. an overflow).</summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Internal control flow of the compiler")]
[SuppressMessage("Design", "CA1064:Exceptions should be public", Justification = "Internal control flow of the compiler")]
internal sealed class WgslConstEvalException(string message) : Exception(message);

/// <summary>
/// Evaluates the operators, the conversions and the value constructors on constant values
/// (https://gpuweb.github.io/gpuweb/wgsl/#const-expr): the values that cannot be represented in their type (overflows,
/// infinities, NaN) are errors.
/// </summary>
internal static class WgslConstEvaluator
{
    // ---- Scalars

    /// <summary>Creates a scalar of a type from a double, checking that it is representable (finite for the floats).</summary>
    public static WgslScalarConst MakeFloat(WgslScalarType type, double value)
    {
        var rounded = type.Kind switch
        {
            WgslScalarKind.F32 => (float)value,
            WgslScalarKind.F16 => (double)(Half)value,
            _ => value,
        };

        if (!double.IsFinite(rounded))
            throw new WgslConstEvalException($"the value {value} cannot be represented as {type.Name}");

        return WgslScalarConst.Create(type, rounded);
    }

    /// <summary>Creates an integer of a type, checking that it is representable.</summary>
    public static WgslScalarConst MakeInt(WgslScalarType type, BigInteger value)
    {
        var (min, max) = type.Kind switch
        {
            WgslScalarKind.I32 => ((BigInteger)int.MinValue, (BigInteger)int.MaxValue),
            WgslScalarKind.U32 => (BigInteger.Zero, (BigInteger)uint.MaxValue),
            _ => ((BigInteger)long.MinValue, (BigInteger)long.MaxValue),
        };

        if (value < min || value > max)
            throw new WgslConstEvalException($"the value {value} cannot be represented as {type.Name}");

        return WgslScalarConst.CreateInt(type, (long)value);
    }

    /// <summary>
    /// The result of an addition, a subtraction, a multiplication or a negation: the concrete integers wrap around
    /// (https://gpuweb.github.io/gpuweb/wgsl/#arithmetic-expr), only the abstract integers overflow.
    /// </summary>
    internal static WgslScalarConst MakeWrappingInt(WgslScalarType type, BigInteger value) => type.Kind switch
    {
        WgslScalarKind.I32 => WgslScalarConst.CreateInt(type, unchecked((int)(uint)(value & uint.MaxValue))),
        WgslScalarKind.U32 => WgslScalarConst.CreateInt(type, (uint)(value & uint.MaxValue)),
        _ => MakeInt(type, value),
    };

    // ---- Conversions

    /// <summary>
    /// Converts a value to a type: the automatic conversion of an abstract value, or a value conversion. The composite values
    /// already converted are read from <paramref name="cache"/>: the uses of a constant, and the elements that share a value,
    /// share the converted value too.
    /// </summary>
    public static WgslConst Convert(WgslConst value, WgslType target, Dictionary<(WgslCompositeConst Value, WgslType Type), WgslConst>? cache = null)
    {
        if (value.Type.Equals(target))
            return value;

        if (value is WgslScalarConst scalar && target is WgslScalarType scalarType)
            return ConvertScalar(scalar, scalarType, explicitConversion: false);

        // The composite values compare by reference
        if (value is not WgslCompositeConst composite || target is not (WgslVectorType or WgslMatrixType or WgslArrayType or WgslStructType))
            throw new WgslConstEvalException($"cannot convert a value of type {value.Type.Name} to {target.Name}");

        if (cache is not null && cache.TryGetValue((composite, target), out var converted))
            return converted;

        var elements = new WgslConst[composite.Elements.Length];
        for (var i = 0; i < elements.Length; i++)
        {
            var elementType = target switch
            {
                WgslVectorType vector => vector.Element,
                WgslMatrixType matrix => matrix.ColumnType,
                WgslArrayType array => array.Element,
                _ => ((WgslStructType)target).Members[i].Type,
            };
            elements[i] = Convert(composite.Elements[i], elementType, cache);
        }

        converted = new WgslCompositeConst(target, elements);
        cache?.Add((composite, target), converted);
        return converted;
    }

    /// <summary>
    /// Converts a scalar (https://gpuweb.github.io/gpuweb/wgsl/#conversion-expr): an explicit conversion truncates and clamps
    /// the floats converted to integers; an automatic conversion must be exact for the integers.
    /// </summary>
    public static WgslScalarConst ConvertScalar(WgslScalarConst value, WgslScalarType target, bool explicitConversion)
    {
        if (value.Type == target)
            return value;

        var source = value.Type;
        switch (target.Kind)
        {
            case WgslScalarKind.Bool:
                return WgslScalarConst.CreateBool(source.Kind == WgslScalarKind.Bool ? value.Bool : source.IsFloat ? value.Float != 0 : value.Int != 0);

            case WgslScalarKind.AbstractFloat or WgslScalarKind.F32 or WgslScalarKind.F16:
            {
                if (source.Kind == WgslScalarKind.Bool)
                    return WgslScalarConst.Create(target, value.Bool ? 1 : 0);

                if (source.IsFloat)
                    return MakeFloat(target, value.Float);

                // An integer is converted to the nearest representable value; an out-of-range value is an error
                var converted = (double)value.Int;
                if (target.Kind == WgslScalarKind.F16 && Math.Abs(converted) > 65504)
                {
                    if (!explicitConversion || Math.Abs(converted) >= 65520)
                        throw new WgslConstEvalException($"the value {value.Int} cannot be represented as {target.Name}");
                }

                return MakeFloat(target, converted);
            }

            default:
            {
                if (source.Kind == WgslScalarKind.Bool)
                    return WgslScalarConst.CreateInt(target, value.Bool ? 1 : 0);

                if (source.IsFloat)
                {
                    if (!explicitConversion)
                        throw new WgslConstEvalException($"cannot convert a value of type {source.Name} to {target.Name}");

                    // Truncation toward zero, clamped to the range of the integer type
                    // (the bounds are the largest values representable in both types)
                    var truncated = Math.Truncate(value.Float);
                    var fromDouble = source.Kind == WgslScalarKind.AbstractFloat;
                    return target.Kind switch
                    {
                        WgslScalarKind.I32 => WgslScalarConst.CreateInt(target, (long)Math.Clamp(truncated, int.MinValue, fromDouble ? int.MaxValue : 2147483520.0)),
                        WgslScalarKind.U32 => WgslScalarConst.CreateInt(target, (long)Math.Clamp(truncated, 0, fromDouble ? uint.MaxValue : 4294967040.0)),
                        _ => WgslScalarConst.CreateInt(target, (long)Math.Clamp(truncated, long.MinValue, 9223372036854774784.0)),
                    };
                }

                if (explicitConversion && source.Kind is WgslScalarKind.I32 or WgslScalarKind.U32)
                {
                    // A bit reinterpretation between i32 and u32
                    return WgslScalarConst.CreateInt(target, value.Int);
                }

                return MakeInt(target, value.Int);
            }
        }
    }

    // ---- Unary operators

    public static WgslConst Unary(WgslUnaryOperator op, WgslConst operand) => Map(operand, operand.Type, scalar => op switch
    {
        WgslUnaryOperator.Negate when scalar.Type.IsFloat => MakeFloat(scalar.Type, -scalar.Float),
        // The negation of the largest negative integer is itself (https://gpuweb.github.io/gpuweb/wgsl/#arithmetic-expr)
        WgslUnaryOperator.Negate when scalar.Type.Kind == WgslScalarKind.AbstractInt && scalar.Int == long.MinValue => scalar,
        WgslUnaryOperator.Negate => MakeWrappingInt(scalar.Type, -(BigInteger)scalar.Int),
        WgslUnaryOperator.LogicalNot => WgslScalarConst.CreateBool(!scalar.Bool),
        WgslUnaryOperator.BitwiseNot => WgslScalarConst.CreateInt(scalar.Type, ~scalar.Int),
        _ => throw new WgslConstEvalException("invalid operator"),
    });

    /// <summary>Applies a function to the components of a scalar, a vector or a matrix.</summary>
    public static WgslConst Map(WgslConst value, WgslType resultType, Func<WgslScalarConst, WgslScalarConst> function)
    {
        if (value is WgslScalarConst scalar)
            return function(scalar);

        var composite = (WgslCompositeConst)value;
        var elementType = resultType switch
        {
            WgslVectorType vector => (WgslType)vector.Element,
            WgslMatrixType matrix => matrix.ColumnType,
            _ => resultType,
        };

        return new WgslCompositeConst(resultType, Array.ConvertAll(composite.Elements, element => Map(element, elementType, function)));
    }

    /// <summary>Applies a function to the components of two values of the same shape (a scalar is broadcast).</summary>
    public static WgslConst Map2(WgslConst left, WgslConst right, WgslType resultType, Func<WgslScalarConst, WgslScalarConst, WgslScalarConst> function)
    {
        if (left is WgslScalarConst leftScalar && right is WgslScalarConst rightScalar)
            return function(leftScalar, rightScalar);

        var elementType = resultType switch
        {
            WgslVectorType vector => (WgslType)vector.Element,
            WgslMatrixType matrix => matrix.ColumnType,
            _ => resultType,
        };

        var count = left is WgslCompositeConst leftComposite ? leftComposite.Elements.Length : ((WgslCompositeConst)right).Elements.Length;
        var elements = new WgslConst[count];
        for (var i = 0; i < count; i++)
        {
            elements[i] = Map2(left is WgslScalarConst ? left : left.GetElement(i), right is WgslScalarConst ? right : right.GetElement(i), elementType, function);
        }

        return new WgslCompositeConst(resultType, elements);
    }

    // ---- Binary operators

    public static WgslConst Binary(WgslBinaryOperator op, WgslConst left, WgslConst right, WgslType resultType)
    {
        switch (op)
        {
            case WgslBinaryOperator.Multiply when left.Type is WgslMatrixType || right.Type is WgslMatrixType:
                return MatrixMultiply(left, right, resultType);
            case WgslBinaryOperator.LogicalAnd:
                return WgslScalarConst.CreateBool(((WgslScalarConst)left).Bool && ((WgslScalarConst)right).Bool);
            case WgslBinaryOperator.LogicalOr:
                return WgslScalarConst.CreateBool(((WgslScalarConst)left).Bool || ((WgslScalarConst)right).Bool);
            default:
                return Map2(left, right, resultType, (a, b) => ScalarBinary(op, a, b));
        }
    }

    public static WgslScalarConst ScalarBinary(WgslBinaryOperator op, WgslScalarConst a, WgslScalarConst b)
    {
        var type = a.Type;
        switch (op)
        {
            case WgslBinaryOperator.Equal:
                return WgslScalarConst.CreateBool(type.IsFloat ? a.Float == b.Float : a.Int == b.Int && a.Bool == b.Bool);
            case WgslBinaryOperator.NotEqual:
                return WgslScalarConst.CreateBool(type.IsFloat ? a.Float != b.Float : a.Int != b.Int || a.Bool != b.Bool);
            case WgslBinaryOperator.Less:
                return WgslScalarConst.CreateBool(type.IsFloat ? a.Float < b.Float : a.Int < b.Int);
            case WgslBinaryOperator.LessEqual:
                return WgslScalarConst.CreateBool(type.IsFloat ? a.Float <= b.Float : a.Int <= b.Int);
            case WgslBinaryOperator.Greater:
                return WgslScalarConst.CreateBool(type.IsFloat ? a.Float > b.Float : a.Int > b.Int);
            case WgslBinaryOperator.GreaterEqual:
                return WgslScalarConst.CreateBool(type.IsFloat ? a.Float >= b.Float : a.Int >= b.Int);
        }

        if (type.Kind == WgslScalarKind.Bool)
        {
            return op switch
            {
                WgslBinaryOperator.And => WgslScalarConst.CreateBool(a.Bool & b.Bool),
                WgslBinaryOperator.Or => WgslScalarConst.CreateBool(a.Bool | b.Bool),
                _ => throw new WgslConstEvalException("invalid operator"),
            };
        }

        if (type.IsFloat)
        {
            return op switch
            {
                WgslBinaryOperator.Add => MakeFloat(type, a.Float + b.Float),
                WgslBinaryOperator.Subtract => MakeFloat(type, a.Float - b.Float),
                WgslBinaryOperator.Multiply => MakeFloat(type, a.Float * b.Float),
                WgslBinaryOperator.Divide => MakeFloat(type, a.Float / b.Float),

                // The remainder is e1 - e2 * trunc(e1 / e2)
                WgslBinaryOperator.Remainder => MakeFloat(type, a.Float - (b.Float * Math.Truncate(a.Float / b.Float))),
                _ => throw new WgslConstEvalException("invalid operator"),
            };
        }

        BigInteger x = a.Int;
        BigInteger y = b.Int;
        switch (op)
        {
            case WgslBinaryOperator.Add:
                return MakeWrappingInt(type, x + y);
            case WgslBinaryOperator.Subtract:
                return MakeWrappingInt(type, x - y);
            case WgslBinaryOperator.Multiply:
                return MakeWrappingInt(type, x * y);
            case WgslBinaryOperator.Divide:
                if (y.IsZero)
                    throw new WgslConstEvalException("division by zero");

                return MakeInt(type, BigInteger.Divide(x, y));
            case WgslBinaryOperator.Remainder:
                if (y.IsZero)
                    throw new WgslConstEvalException("division by zero");

                // The remainder of the most negative value by -1 overflows the division
                _ = MakeInt(type, BigInteger.Divide(x, y));
                return MakeInt(type, BigInteger.Remainder(x, y));
            case WgslBinaryOperator.And:
                return WgslScalarConst.CreateInt(type, a.Int & b.Int);
            case WgslBinaryOperator.Or:
                return WgslScalarConst.CreateInt(type, a.Int | b.Int);
            case WgslBinaryOperator.Xor:
                return WgslScalarConst.CreateInt(type, a.Int ^ b.Int);
            case WgslBinaryOperator.ShiftLeft:
                return ShiftLeft(type, a.Int, b.Int);
            case WgslBinaryOperator.ShiftRight:
                return ShiftRight(type, a.Int, b.Int);
            default:
                throw new WgslConstEvalException("invalid operator");
        }
    }

    /// <summary>
    /// A left shift (https://gpuweb.github.io/gpuweb/wgsl/#bit-expr): the bits shifted out must be the same as the sign bit of
    /// the result for the signed types, and zero for u32.
    /// </summary>
    private static WgslScalarConst ShiftLeft(WgslScalarType type, long value, long amount)
    {
        var bits = type.Kind == WgslScalarKind.AbstractInt ? 64 : 32;

        // An abstract value may be shifted by any amount: every bit shifted out must be the sign bit of the result, so only 0
        // can be shifted by 64 bits or more
        if (type.Kind == WgslScalarKind.AbstractInt && amount >= bits)
            return value == 0 ? WgslScalarConst.CreateInt(type, 0) : throw new WgslConstEvalException($"the shift overflows {type.Name}");

        if (amount < 0 || amount >= bits)
            throw new WgslConstEvalException($"the shift amount {amount} must be less than {bits}");

        if (type.Kind == WgslScalarKind.U32)
        {
            var unsigned = (ulong)(uint)value;
            if (amount > 0 && (unsigned >> (int)(32 - amount)) != 0)
                throw new WgslConstEvalException("the shift overflows u32");

            return WgslScalarConst.CreateInt(type, (uint)(unsigned << (int)amount));
        }

        // The amount + 1 most significant bits must be equal
        var mask = bits == 64 ? ~0UL : 0xFFFF_FFFFUL;
        var raw = (ulong)value & mask;
        var topBits = (int)amount + 1;
        var top = raw >> (bits - topBits);
        var allOnes = topBits == 64 ? ~0UL : (1UL << topBits) - 1;
        if (top != 0 && top != allOnes)
            throw new WgslConstEvalException($"the shift overflows {type.Name}");

        var shifted = value << (int)amount;
        return WgslScalarConst.CreateInt(type, type.Kind == WgslScalarKind.I32 ? (int)shifted : shifted);
    }

    private static WgslScalarConst ShiftRight(WgslScalarType type, long value, long amount)
    {
        var bits = type.Kind == WgslScalarKind.AbstractInt ? 64 : 32;
        if (amount < 0)
            throw new WgslConstEvalException($"the shift amount {amount} must not be negative");

        // An abstract integer can be shifted right by its width or more: all the bits are shifted out (the sign remains)
        if (amount >= bits && type.Kind != WgslScalarKind.AbstractInt)
            throw new WgslConstEvalException($"the shift amount {amount} must be less than {bits}");

        return type.Kind switch
        {
            WgslScalarKind.AbstractInt when amount >= 64 => WgslScalarConst.CreateInt(type, value >> 63),
            WgslScalarKind.U32 => WgslScalarConst.CreateInt(type, (uint)value >> (int)amount),
            WgslScalarKind.I32 => WgslScalarConst.CreateInt(type, (int)value >> (int)amount),
            _ => WgslScalarConst.CreateInt(type, value >> (int)amount),
        };
    }

    private static WgslConst MatrixMultiply(WgslConst left, WgslConst right, WgslType resultType)
    {
        var element = resultType.ScalarType!;
        switch (left.Type, right.Type)
        {
            case (WgslMatrixType, WgslScalarType):
                return Map(left, resultType, scalar => MakeFloat(element, scalar.Float * ((WgslScalarConst)right).Float));
            case (WgslScalarType, WgslMatrixType):
                return Map(right, resultType, scalar => MakeFloat(element, ((WgslScalarConst)left).Float * scalar.Float));
            case (WgslMatrixType matrix, WgslVectorType):
            {
                // The sum of the columns weighted by the components of the vector
                var result = new WgslConst[matrix.Rows];
                for (var row = 0; row < matrix.Rows; row++)
                {
                    double sum = 0;
                    for (var column = 0; column < matrix.Columns; column++)
                    {
                        sum += Component(left, column, row) * ((WgslScalarConst)right.GetElement(column)).Float;
                    }

                    result[row] = MakeFloat(element, sum);
                }

                return new WgslCompositeConst(resultType, result);
            }

            case (WgslVectorType, WgslMatrixType matrix):
            {
                var result = new WgslConst[matrix.Columns];
                for (var column = 0; column < matrix.Columns; column++)
                {
                    double sum = 0;
                    for (var row = 0; row < matrix.Rows; row++)
                    {
                        sum += ((WgslScalarConst)left.GetElement(row)).Float * Component(right, column, row);
                    }

                    result[column] = MakeFloat(element, sum);
                }

                return new WgslCompositeConst(resultType, result);
            }

            case (WgslMatrixType leftMatrix, WgslMatrixType rightMatrix):
            {
                var columns = new WgslConst[rightMatrix.Columns];
                var columnType = new WgslVectorType(leftMatrix.Rows, element);
                for (var column = 0; column < rightMatrix.Columns; column++)
                {
                    var values = new WgslConst[leftMatrix.Rows];
                    for (var row = 0; row < leftMatrix.Rows; row++)
                    {
                        double sum = 0;
                        for (var k = 0; k < leftMatrix.Columns; k++)
                        {
                            sum += Component(left, k, row) * Component(right, column, k);
                        }

                        values[row] = MakeFloat(element, sum);
                    }

                    columns[column] = new WgslCompositeConst(columnType, values);
                }

                return new WgslCompositeConst(resultType, columns);
            }

            default:
                throw new WgslConstEvalException("invalid matrix multiplication");
        }
    }

    private static double Component(WgslConst matrix, int column, int row) => ((WgslScalarConst)matrix.GetElement(column).GetElement(row)).Float;

    // ---- Value constructors

    public static WgslConst Construct(WgslConstructorCallTarget target, WgslConst[] arguments)
    {
        var type = target.Type;
        switch (target.Kind)
        {
            case WgslConstructorKind.Zero:
                return WgslConst.Zero(type);

            case WgslConstructorKind.Conversion:
            {
                var argument = arguments[0];
                return type switch
                {
                    WgslScalarType scalar => ConvertScalar((WgslScalarConst)argument, scalar, explicitConversion: true),
                    _ => Map(argument, type, scalar => ConvertScalar(scalar, type.ScalarType!, explicitConversion: true)),
                };
            }

            case WgslConstructorKind.Splat:
            {
                var vector = (WgslVectorType)type;
                var elements = new WgslConst[vector.Size];
                Array.Fill(elements, arguments[0]);
                return new WgslCompositeConst(type, elements);
            }

            default:
                switch (type)
                {
                    case WgslVectorType vector:
                    {
                        // The components of the scalar and vector arguments
                        var elements = new List<WgslConst>();
                        foreach (var argument in arguments)
                        {
                            if (argument is WgslCompositeConst composite)
                            {
                                elements.AddRange(composite.Elements);
                            }
                            else
                            {
                                elements.Add(argument);
                            }
                        }

                        return new WgslCompositeConst(vector, [.. elements]);
                    }

                    case WgslMatrixType matrix when arguments.Length == matrix.Columns * matrix.Rows:
                    {
                        var columns = new WgslConst[matrix.Columns];
                        for (var column = 0; column < matrix.Columns; column++)
                        {
                            columns[column] = new WgslCompositeConst(matrix.ColumnType, arguments.AsSpan(column * matrix.Rows, matrix.Rows).ToArray());
                        }

                        return new WgslCompositeConst(matrix, columns);
                    }

                    default:
                        return new WgslCompositeConst(type, arguments);
                }
        }
    }
}
