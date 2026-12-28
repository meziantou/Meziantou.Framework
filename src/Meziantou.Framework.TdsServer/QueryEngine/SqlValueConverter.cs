namespace Meziantou.Framework.Tds.QueryEngine;

/// <summary>Converts the values with the rules of SQL Server where they differ from <see cref="Convert"/>.</summary>
internal static class SqlValueConverter
{
    /// <summary>The unseparated formats of SQL Server, which the .NET parsers do not know.</summary>
    private static readonly string[] UnseparatedDateFormats = ["yyyyMMdd", "yyyyMMdd HH:mm", "yyyyMMdd HH:mm:ss", "yyyyMMdd HH:mm:ss.FFFFFFF"];

    /// <param name="value">The value, which is not NULL.</param>
    /// <param name="targetType">The type of the result, which is not a <see cref="Nullable{T}"/>.</param>
    public static object ChangeType(object value, Type targetType)
    {
        if (targetType.IsInstanceOfType(value))
        {
            return value;
        }

        if (targetType == typeof(DateTime))
        {
            return value switch
            {
                DateOnly date => date.ToDateTime(TimeOnly.MinValue),
                DateTimeOffset dateTimeOffset => dateTimeOffset.DateTime,
                string text => ParseDateTime(text),
                _ => Convert.ChangeType(value, targetType, CultureInfo.InvariantCulture),
            };
        }

        if (targetType == typeof(DateOnly))
        {
            return value switch
            {
                DateTime dateTime => DateOnly.FromDateTime(dateTime),
                DateTimeOffset dateTimeOffset => DateOnly.FromDateTime(dateTimeOffset.DateTime),
                string text => DateOnly.FromDateTime(ParseDateTime(text)),
                _ => throw new InvalidCastException(),
            };
        }

        if (targetType == typeof(DateTimeOffset))
        {
            return value switch
            {
                DateTime dateTime => new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Unspecified), TimeSpan.Zero),
                DateOnly date => new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
                string text => ParseDateTimeOffset(text),
                _ => throw new InvalidCastException(),
            };
        }

        if (targetType == typeof(TimeSpan))
        {
            return value switch
            {
                TimeOnly time => time.ToTimeSpan(),
                DateTime dateTime => dateTime.TimeOfDay,
                DateTimeOffset dateTimeOffset => dateTimeOffset.TimeOfDay,
                string text => TimeSpan.Parse(text, CultureInfo.InvariantCulture),
                _ => throw new InvalidCastException(),
            };
        }

        if (targetType == typeof(TimeOnly))
        {
            return value switch
            {
                TimeSpan time => TimeOnly.FromTimeSpan(time),
                DateTime dateTime => TimeOnly.FromDateTime(dateTime),
                string text => TimeOnly.Parse(text, CultureInfo.InvariantCulture),
                _ => throw new InvalidCastException(),
            };
        }

        if (targetType == typeof(Guid))
        {
            return value is string text ? Guid.Parse(text) : throw new InvalidCastException();
        }

        if (targetType == typeof(bool) && value is string booleanText)
        {
            return ParseBoolean(booleanText);
        }

        if (IsIntegerType(targetType) || targetType == typeof(float) || targetType == typeof(double))
        {
            // An empty text is 0, except for a decimal, for which it is an error
            if (value is string numberText && string.IsNullOrWhiteSpace(numberText))
            {
                value = 0;
            }
        }

        if (IsIntegerType(targetType))
        {
            // The fractional part is removed, while Convert rounds
            value = value switch
            {
                decimal number => decimal.Truncate(number),
                double number => Math.Truncate(number),
                float number => Math.Truncate((double)number),
                _ => value,
            };
        }

        return Convert.ChangeType(value, targetType, CultureInfo.InvariantCulture);
    }

    /// <summary>Whether converting a number to an integer type changes its value, or fails.</summary>
    public static bool IsLossyIntegerConversion(object value, Type targetType)
    {
        if (!IsIntegerType(targetType) || value is not (byte or sbyte or short or ushort or int or uint or long or ulong or decimal or float or double))
        {
            return false;
        }

        try
        {
            var converted = ChangeType(value, targetType);
            return value switch
            {
                double number => Convert.ToDouble(converted, CultureInfo.InvariantCulture) != number,
                float number => Convert.ToSingle(converted, CultureInfo.InvariantCulture) != number,
                _ => Convert.ToDecimal(converted, CultureInfo.InvariantCulture) != Convert.ToDecimal(value, CultureInfo.InvariantCulture),
            };
        }
        catch (OverflowException)
        {
            return true;
        }
    }

    private static bool IsIntegerType(Type type)
    {
        return type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte) ||
               type == typeof(uint) || type == typeof(ulong) || type == typeof(ushort) || type == typeof(sbyte);
    }

    private static bool ParseBoolean(string text)
    {
        var trimmedText = text.AsSpan().Trim();
        if (trimmedText.IsEmpty)
        {
            return false;
        }

        return bool.TryParse(trimmedText, out var result) ? result : long.Parse(trimmedText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) != 0;
    }

    private static DateTime ParseDateTime(string text)
    {
        return DateTime.TryParseExact(text.AsSpan().Trim(), UnseparatedDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var result)
            ? result
            : DateTime.Parse(text, CultureInfo.InvariantCulture);
    }

    private static DateTimeOffset ParseDateTimeOffset(string text)
    {
        // As SQL Server, a text without an offset is in UTC
        return DateTimeOffset.TryParseExact(text.AsSpan().Trim(), UnseparatedDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var result)
            ? result
            : DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
    }
}
