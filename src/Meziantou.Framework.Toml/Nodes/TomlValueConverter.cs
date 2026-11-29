using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Meziantou.Framework.Toml.Helpers;
using Meziantou.Framework.Toml.Serialization.Internal;

namespace Meziantou.Framework.Toml.Nodes;

// Converts and compares the values of TomlValue, whatever .NET type stores them
internal static class TomlValueConverter
{
    public static bool TryConvert(object value, Type targetType, [NotNullWhen(true)] out object? result)
    {
        if (TryGetInteger(value, out var integer))
        {
            return TryConvertInteger(integer, targetType, out result);
        }

        if (TryGetFloat(value, out var floatValue))
        {
            if (targetType == typeof(double))
            {
                result = floatValue;
                return true;
            }

            if (targetType == typeof(float))
            {
                result = value is float f ? f : (float)floatValue;
                return true;
            }

            if (targetType == typeof(decimal))
            {
                if (value is decimal m)
                {
                    result = m;
                    return true;
                }

                if (value is TomlFloatLiteral literal && decimal.TryParse(literal.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                {
                    result = parsed;
                    return true;
                }

                if (double.IsFinite(floatValue) && Math.Abs(floatValue) < (double)decimal.MaxValue)
                {
                    result = (decimal)floatValue;
                    return true;
                }
            }

            result = null;
            return false;
        }

        if (TryGetDateTime(value, out var dateTime))
        {
            if (targetType == typeof(TomlDateTime))
            {
                result = dateTime;
                return true;
            }

            if (targetType == typeof(DateTimeOffset) && dateTime.Kind != TomlDateTimeKind.LocalTime)
            {
                result = dateTime.DateTime;
                return true;
            }

            if (targetType == typeof(DateTime) && dateTime.Kind != TomlDateTimeKind.LocalTime)
            {
                result = value is DateTime original ? original : ((IConvertible)dateTime).ToType(typeof(DateTime), CultureInfo.InvariantCulture);
                return true;
            }

            if (targetType == typeof(DateOnly) && dateTime.Kind == TomlDateTimeKind.LocalDate)
            {
                result = DateOnly.FromDateTime(dateTime.DateTime.DateTime);
                return true;
            }

            if (targetType == typeof(TimeOnly) && dateTime.Kind == TomlDateTimeKind.LocalTime)
            {
                result = TimeOnly.FromDateTime(dateTime.DateTime.DateTime);
                return true;
            }
        }

        result = null;
        return false;
    }

    private static bool TryConvertInteger(Int128 value, Type targetType, [NotNullWhen(true)] out object? result)
    {
        result = Type.GetTypeCode(targetType) switch
        {
            TypeCode.Int64 when value >= long.MinValue && value <= long.MaxValue => (long)value,
            TypeCode.Int32 when value >= int.MinValue && value <= int.MaxValue => (int)value,
            TypeCode.Int16 when value >= short.MinValue && value <= short.MaxValue => (short)value,
            TypeCode.SByte when value >= sbyte.MinValue && value <= sbyte.MaxValue => (sbyte)value,
            TypeCode.UInt64 when value >= 0 && value <= ulong.MaxValue => (ulong)value,
            TypeCode.UInt32 when value >= 0 && value <= uint.MaxValue => (uint)value,
            TypeCode.UInt16 when value >= 0 && value <= ushort.MaxValue => (ushort)value,
            TypeCode.Byte when value >= 0 && value <= byte.MaxValue => (byte)value,
            TypeCode.Double => (double)value,
            TypeCode.Single => (float)value,
            TypeCode.Decimal => (decimal)value,
            _ => null,
        };

        return result is not null;
    }

    public static bool ValueEquals(object left, object right)
    {
        if (TryGetInteger(left, out var leftInteger))
        {
            return TryGetInteger(right, out var rightInteger) && leftInteger == rightInteger;
        }

        if (TryGetFloat(left, out var leftFloat))
        {
            if (!TryGetFloat(right, out var rightFloat))
            {
                return false;
            }

            if (left is decimal leftDecimal && right is decimal rightDecimal)
            {
                return leftDecimal == rightDecimal;
            }

            return leftFloat.Equals(rightFloat);
        }

        if (TryGetDateTime(left, out var leftDateTime))
        {
            return TryGetDateTime(right, out var rightDateTime) && leftDateTime.Equals(rightDateTime);
        }

        return left.Equals(right);
    }

    public static int GetValueHashCode(object value)
    {
        if (TryGetInteger(value, out var integer))
        {
            return integer.GetHashCode();
        }

        if (TryGetFloat(value, out var floatValue))
        {
            return floatValue.GetHashCode();
        }

        if (TryGetDateTime(value, out var dateTime))
        {
            return dateTime.GetHashCode();
        }

        return value.GetHashCode();
    }

    private static bool TryGetInteger(object value, out Int128 result)
    {
        switch (value)
        {
            case long l:
                result = l;
                return true;
            case int i:
                result = i;
                return true;
            case short s:
                result = s;
                return true;
            case sbyte sb:
                result = sb;
                return true;
            case ulong ul:
                result = ul;
                return true;
            case uint ui:
                result = ui;
                return true;
            case ushort us:
                result = us;
                return true;
            case byte b:
                result = b;
                return true;
            default:
                result = 0;
                return false;
        }
    }

    private static bool TryGetFloat(object value, out double result)
    {
        switch (value)
        {
            case double d:
                result = d;
                return true;
            case float f:
                result = f;
                return true;
            case decimal m:
                result = (double)m;
                return true;
            case TomlFloatLiteral literal:
                result = double.Parse(literal.Text, NumberStyles.Float, CultureInfo.InvariantCulture);
                return true;
            default:
                result = 0;
                return false;
        }
    }

    private static bool TryGetDateTime(object value, out TomlDateTime result)
    {
        switch (value)
        {
            case TomlDateTime dateTime:
                result = dateTime;
                return true;
            case DateTime dateTime:
                result = TomlFormatHelper.ToTomlDateTime(dateTime);
                return true;
            case DateTimeOffset dateTimeOffset:
                result = TomlFormatHelper.ToTomlDateTime(dateTimeOffset);
                return true;
            case DateOnly date:
                result = TomlFormatHelper.ToTomlDateTime(date);
                return true;
            case TimeOnly time:
                result = TomlFormatHelper.ToTomlDateTime(time);
                return true;
            default:
                result = default;
                return false;
        }
    }
}
