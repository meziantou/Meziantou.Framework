using System.Reflection;

namespace Meziantou.Framework.Csv.Internals;

/// <summary>Parses the members of an enumeration.</summary>
internal static class CsvEnum
{
    /// <summary>Parses a name or a number. Without <see cref="FlagsAttribute"/>, a list of names is not valid.</summary>
    /// <remarks>
    /// <see cref="Enum.TryParse{TEnum}(ReadOnlySpan{char}, bool, out TEnum)"/> combines the names of a list with a bitwise OR, whatever the enumeration:
    /// <c>Monday,Tuesday</c> would be <c>Wednesday</c>. A number that no member has is valid, as it is the number that is written for such a value.
    /// </remarks>
    public static bool TryParse<TEnum>(ReadOnlySpan<char> value, bool ignoreCase, out TEnum result)
        where TEnum : struct, Enum
    {
        if (!Metadata<TEnum>.IsFlags && value.Contains(','))
        {
            result = default;
            return false;
        }

        return Enum.TryParse(value, ignoreCase, out result);
    }

    private static class Metadata<TEnum>
        where TEnum : struct, Enum
    {
        public static readonly bool IsFlags = typeof(TEnum).IsDefined(typeof(FlagsAttribute), inherit: false);
    }
}
