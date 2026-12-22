using System.Reflection;

namespace Meziantou.Framework.Csv.Internals;

/// <summary>Parses the members of an enumeration.</summary>
internal static class CsvEnum
{
    /// <summary>Parses the name or the number of a member. Without <see cref="FlagsAttribute"/>, a list of names and a value that is not defined are not valid.</summary>
    public static bool TryParse<TEnum>(ReadOnlySpan<char> value, bool ignoreCase, bool allowUndefinedValues, out TEnum result)
        where TEnum : struct, Enum
    {
        if (!Enum.TryParse(value, ignoreCase, out result))
            return false;

        if (allowUndefinedValues || Metadata<TEnum>.IsFlags)
            return true;

        // The names are combined with a bitwise OR: the result can be another member, which is defined. A single name is the name of a member: only a
        // number, which starts with a digit or a sign after the spaces, can be a value that is not defined.
        if (!value.Contains(',') && (value.TrimStart() is not [(>= '0' and <= '9') or '-' or '+', ..] || Enum.IsDefined(result)))
            return true;

        result = default;
        return false;
    }

    private static class Metadata<TEnum>
        where TEnum : struct, Enum
    {
        public static readonly bool IsFlags = typeof(TEnum).IsDefined(typeof(FlagsAttribute), inherit: false);
    }
}
