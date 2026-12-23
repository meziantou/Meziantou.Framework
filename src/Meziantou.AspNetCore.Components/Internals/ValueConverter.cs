using System.ComponentModel;

namespace Meziantou.AspNetCore.Components.Internals;

/// <summary>
/// Converts values between <see cref="string"/> and arbitrary CLR types using <see cref="TypeConverter"/>.
/// Query string services and text-based inputs share this so a value written by one is readable by the other.
/// </summary>
internal static class ValueConverter
{
    /// <summary>
    /// Returns whether a value is written as several values in a query string, such as an array. A type that is enumerable
    /// but has its own representation as a string is a single value.
    /// </summary>
    public static bool IsCollection(object value)
        => value is System.Collections.IEnumerable and not string && !TypeDescriptor.GetConverter(value.GetType()).CanConvertFrom(typeof(string));

    /// <summary>Converts the items of a collection. A <see langword="null"/> item is converted to an empty string.</summary>
    public static string[] ConvertItemsToStrings(System.Collections.IEnumerable values)
        => [.. values.Cast<object?>().Select(static value => ConvertToString(value) ?? "")];

    /// <summary>Converts the values to an array. Returns <see langword="false"/> when any of them is not valid.</summary>
    public static bool TryConvertFromStrings(IReadOnlyList<string?> values, Type elementType, [NotNullWhen(true)] out Array? result)
    {
        var array = Array.CreateInstance(elementType, values.Count);
        for (var i = 0; i < values.Count; i++)
        {
            if (!TryConvertFromString(values[i], elementType, out var value))
            {
                result = null;
                return false;
            }

            array.SetValue(value, i);
        }

        result = array;
        return true;
    }

    public static bool TryConvertFromString(string? value, Type type, out object? result)
    {
        if (type == typeof(string))
        {
            result = value;
            return true;
        }

        if (string.IsNullOrEmpty(value))
        {
            // An empty value maps to null for reference and nullable types, and to the default value otherwise
            var isNullable = !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;
            result = isNullable ? null : Activator.CreateInstance(type);
            return true;
        }

        var converter = TypeDescriptor.GetConverter(type);
        if (!converter.CanConvertFrom(typeof(string)))
        {
            result = null;
            return false;
        }

        try
        {
            result = converter.ConvertFromString(context: null, CultureInfo.InvariantCulture, value);
            return true;
        }
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception)
#pragma warning restore CA1031
        {
            // TypeConverter reports invalid input by throwing, and the exception type is not part of its contract.
            // For instance BaseNumberConverter throws a plain Exception wrapping the original FormatException.
            result = null;
            return false;
        }
    }

    public static string? ConvertToString(object? value)
    {
        if (value is null)
            return null;

        if (value is string s)
            return s;

        var converter = TypeDescriptor.GetConverter(value.GetType());
        if (converter.CanConvertTo(typeof(string)))
        {
            try
            {
                return converter.ConvertToString(context: null, CultureInfo.InvariantCulture, value);
            }
#pragma warning disable CA1031 // Do not catch general exception types
            catch (Exception)
#pragma warning restore CA1031
            {
                // Fall back to ToString below
            }
        }

        return value.ToString();
    }
}
