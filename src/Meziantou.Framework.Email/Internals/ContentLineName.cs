using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Email.Internals;

/// <summary>Checks the names of the properties, parameters and components: they are written as they are, so a line break in a name would start another property.</summary>
internal static class ContentLineName
{
    /// <summary>Gets whether a text is a name of a property or of a parameter: letters, digits, <c>-</c> and <c>_</c>.</summary>
    public static bool IsName(ReadOnlySpan<char> name)
    {
        foreach (var c in name)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))
            {
                return false;
            }
        }

        return name.Length > 0;
    }

    public static bool HasLineBreak(ReadOnlySpan<char> value) => value.IndexOfAny('\r', '\n') >= 0;

    public static void ThrowIfNotName(string name, [CallerArgumentExpression(nameof(name))] string? parameterName = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name, parameterName);
        if (!IsName(name))
        {
            throw new ArgumentException("The name has a character other than the ASCII letters, the digits, '-' and '_'.", parameterName);
        }
    }

    public static void ThrowIfLineBreak(string? value, [CallerArgumentExpression(nameof(value))] string? parameterName = null)
    {
        if (HasLineBreak(value))
        {
            throw new ArgumentException("The value has a line break.", parameterName);
        }
    }
}
