namespace Meziantou.Framework.ResxSourceGenerator;

/// <summary>
/// Counts the arguments that a composite format string needs, with the rules of <c>System.Text.CompositeFormat</c>, or
/// the ones of .NET Framework.
/// </summary>
internal static class FormatStringParser
{
    /// <summary>
    /// A method has a parameter for each index up to the highest one, so a typing error such as {1000000} would generate
    /// megabytes of code.
    /// </summary>
    public const int MaxArgumentCount = 100;

    /// <param name="isNetFramework">
    /// <c>string.Format</c> supports escaped braces in the format of a placeholder, such as <c>{0:{{N}}}</c>, on .NET Framework only.
    /// </param>
    public static FormatStringInfo Parse(string text, bool isNetFramework)
    {
        var argumentCount = 0;
        var hasTooManyArguments = false;
        var position = 0;
        while (position < text.Length)
        {
            var c = text[position];
            if (c is not ('{' or '}'))
            {
                position++;
                continue;
            }

            if (position + 1 < text.Length && text[position + 1] == c)
            {
                position += 2;
                continue;
            }

            if (c is '}' || !TryReadPlaceholder(text, isNetFramework, ref position, out var index))
                return new FormatStringInfo(ContainsPlaceholder(text) ? FormatStringKind.InvalidFormat : FormatStringKind.NotAFormat, ArgumentCount: 0);

            if (index >= MaxArgumentCount)
            {
                hasTooManyArguments = true;
            }
            else
            {
                argumentCount = Math.Max(argumentCount, index + 1);
            }
        }

        return hasTooManyArguments
            ? new FormatStringInfo(FormatStringKind.TooManyArguments, ArgumentCount: 0)
            : new FormatStringInfo(FormatStringKind.Valid, argumentCount);
    }

    /// <summary>
    /// Many texts that have braces are not format strings, such as a JSON document or a style sheet. An invalid format
    /// is only worth a diagnostic when the text also has a placeholder.
    /// </summary>
    private static bool ContainsPlaceholder(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is not '{')
                continue;

            // The text can be written for the other framework
            var position = i;
            if (TryReadPlaceholder(text, isNetFramework: false, ref position, out _) || TryReadPlaceholder(text, isNetFramework: true, ref position, out _))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Reads <c>{index[,alignment][:format]}</c>. The position is moved after the placeholder when it is valid.
    /// </summary>
    private static bool TryReadPlaceholder(string text, bool isNetFramework, ref int position, out int index)
    {
        var i = position + 1;
        if (!TryReadNumber(text, ref i, out index))
            return false;

        SkipSpaces(text, ref i);
        if (i < text.Length && text[i] is ',')
        {
            i++;
            SkipSpaces(text, ref i);
            if (i < text.Length && text[i] is '-')
            {
                i++;
            }

            if (!TryReadNumber(text, ref i, out var alignment) || alignment > MaxAlignment)
                return false;

            SkipSpaces(text, ref i);
        }

        if (i < text.Length && text[i] is ':')
        {
            while (i < text.Length)
            {
                if (text[i] is not ('{' or '}'))
                {
                    i++;
                }
                else if (isNetFramework && i + 1 < text.Length && text[i + 1] == text[i])
                {
                    i += 2;
                }
                else
                {
                    break;
                }
            }
        }

        if (i >= text.Length || text[i] is not '}')
            return false;

        position = i + 1;
        return true;
    }

    private static bool TryReadNumber(string text, ref int position, out int value)
    {
        var start = position;
        value = 0;
        while (position < text.Length && text[position] is >= '0' and <= '9')
        {
            // The exact value does not matter over the limits
            value = Math.Min((value * 10) + (text[position] - '0'), MaxAlignment + 1);
            position++;
        }

        return position > start;
    }

    private static void SkipSpaces(string text, ref int position)
    {
        while (position < text.Length && text[position] is ' ')
        {
            position++;
        }
    }

    // The limit of string.Format. CompositeFormat has none, but it is not available on all the frameworks.
    private const int MaxAlignment = 9_999_999;
}
