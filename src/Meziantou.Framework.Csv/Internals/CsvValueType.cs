using System.Numerics;

namespace Meziantou.Framework.Csv.Internals;

/// <summary>What the writers know about the text of the values of type <typeparamref name="T"/>.</summary>
internal static class CsvValueType<T>
{
    /// <summary>Gets a value indicating whether the values can carry any text, such as text from a user: a spreadsheet could run it as a formula.</summary>
    /// <remarks>The numbers, the dates and times, the Boolean values, the GUIDs and the enumerations are what their type says, whatever writes them.</remarks>
    public static readonly bool IsText = !IsKnownType(Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));

    private static bool IsKnownType(Type type)
    {
        if (type.IsEnum)
            return true;

        // A character can start a formula
        if (type == typeof(char))
            return false;

        return type.IsPrimitive || type == typeof(decimal) || type == typeof(Half) || type == typeof(Int128) || type == typeof(UInt128) || type == typeof(BigInteger) ||
            type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly) || type == typeof(TimeOnly) || type == typeof(TimeSpan) || type == typeof(Guid);
    }
}
