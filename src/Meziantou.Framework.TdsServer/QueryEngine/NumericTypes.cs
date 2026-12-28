using System.Linq.Expressions;

namespace Meziantou.Framework.Tds.QueryEngine;

/// <summary>Finds the types of the operations between numbers.</summary>
[RequiresDynamicCode(TdsQueryEngine.RequiresDynamicCodeMessage)]
internal static class NumericTypes
{
    public static bool IsNumeric(Type type)
    {
        type = GetUnderlyingType(type);
        return IsInteger(type) || type == typeof(float) || type == typeof(double) || type == typeof(decimal);
    }

    /// <summary>Gets the type of an arithmetic operation, which is at least an <see cref="int"/>.</summary>
    public static Type GetPromotionType(Type left, Type right)
    {
        left = GetUnderlyingType(left);
        right = GetUnderlyingType(right);
        if (left == typeof(decimal) || right == typeof(decimal))
        {
            return typeof(decimal);
        }

        if (left == typeof(double) || right == typeof(double))
        {
            return typeof(double);
        }

        if (left == typeof(float) || right == typeof(float))
        {
            return typeof(float);
        }

        // An unsigned type cannot hold the negative values of a signed operand
        if (left == typeof(ulong) || right == typeof(ulong))
        {
            return IsSigned(left) || IsSigned(right) ? typeof(decimal) : typeof(ulong);
        }

        if (left == typeof(long) || right == typeof(long))
        {
            return typeof(long);
        }

        if (left == typeof(uint) || right == typeof(uint))
        {
            return IsSigned(left) || IsSigned(right) ? typeof(long) : typeof(uint);
        }

        return typeof(int);
    }

    /// <summary>Gets a type that can hold the values of two numeric types, which is nullable when one of them is.</summary>
    public static Type GetCommonType(Type left, Type right)
    {
        var leftType = GetUnderlyingType(left);
        var rightType = GetUnderlyingType(right);

        // A decimal cannot hold all the values of a floating point type
        var type = leftType == rightType ? leftType
            : IsFloatingPoint(leftType) || IsFloatingPoint(rightType) ? typeof(double)
            : GetPromotionType(leftType, rightType);
        return left != leftType || right != rightType ? MakeNullable(type) : type;
    }

    /// <summary>Gets the type of the values that an expression chooses from, such as the branches of IIF.</summary>
    /// <remarks>It is the type of the first value, or a larger numeric type when it cannot hold the other values. The type of NULL does not count.</remarks>
    public static Type GetCommonType(params ReadOnlySpan<Expression> values)
    {
        Type? result = null;
        var isNullable = false;
        foreach (var value in values)
        {
            isNullable |= !value.Type.IsValueType || GetUnderlyingType(value.Type) != value.Type;
            if (value is ConstantExpression { Value: null })
            {
                isNullable = true;
                continue;
            }

            if (result is null)
            {
                result = value.Type;
            }
            else if (IsNumeric(result) && IsNumeric(value.Type) && !CanHoldConstant(result, value))
            {
                result = GetCommonType(result, value.Type);
            }
        }

        result ??= typeof(object);
        return isNullable ? MakeNullable(result) : result;
    }

    /// <summary>Whether converting numbers from a type to the other can fail or change their values.</summary>
    public static bool IsNarrowing(Type source, Type target)
    {
        return IsNumeric(source) && IsNumeric(target) && GetUnderlyingType(GetCommonType(source, target)) != GetUnderlyingType(target);
    }

    public static Type MakeNullable(Type type) => type.IsValueType && Nullable.GetUnderlyingType(type) is null ? typeof(Nullable<>).MakeGenericType(type) : type;

    private static bool CanHoldConstant(Type type, Expression value)
    {
        if (value is UnaryExpression { NodeType: ExpressionType.Convert } conversion)
        {
            value = conversion.Operand;
        }

        if (value is not ConstantExpression { Value: { } constant })
        {
            return false;
        }

        type = GetUnderlyingType(type);
        return IsInteger(type) ? !SqlValueConverter.IsLossyIntegerConversion(constant, type) : IsFloatingPoint(type) && constant is not double;
    }

    private static Type GetUnderlyingType(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    private static bool IsFloatingPoint(Type type) => type == typeof(float) || type == typeof(double);

    private static bool IsSigned(Type type) => type == typeof(sbyte) || type == typeof(short) || type == typeof(int) || type == typeof(long);

    private static bool IsInteger(Type type) => IsSigned(type) || type == typeof(byte) || type == typeof(ushort) || type == typeof(uint) || type == typeof(ulong);
}
