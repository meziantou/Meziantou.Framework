namespace Meziantou.Framework.HumanReadable.Utils;

/// <summary>Finds the strings that would give the same text as another value, such as <c>null</c>, a number or an object.</summary>
internal static class AmbiguousStrings
{
    public static bool IsAmbiguous(ReadOnlySpan<char> value)
    {
        if (value.IsEmpty)
            return false;

        // A text that starts with a quote could be read as a quoted string
        if (value[0] is '"')
            return true;

        if (value is "<null>" or "<undefined>" or "[]" or "{}" or "true" or "false" || value.StartsWith("<cycle: "))
            return true;

        if (IsNumber(value) || IsNumberTuple(value))
            return true;

        // Every line is checked, as the name of a member can be written on several lines (a property of a JSON object)
        foreach (var (line, _) in StringUtils.EnumerateLines(value))
        {
            // Item: "- value", or "-" when the value is empty or starts on the next line
            if (line is "-" || line.StartsWith("- "))
                return true;

            // Member: "Name: value", or "Name:" when the value is empty or starts on the next line
            if (line.EndsWith(":") || line.Contains(": ", StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    public static string Quote(ReadOnlySpan<char> value)
    {
        // The backslashes are escaped too, so two different strings are never quoted the same way
        return "\"" + value.ToString().Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }

    private static bool IsNumber(ReadOnlySpan<char> value)
    {
        // Also accepts NaN and Infinity, and the numbers of any length
        const NumberStyles Styles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        return double.TryParse(value, Styles, CultureInfo.InvariantCulture, out _);
    }

    // Complex numbers and vectors: "<1; 2>"
    private static bool IsNumberTuple(ReadOnlySpan<char> value)
    {
        if (value is not ['<', .. var content, '>'])
            return false;

        foreach (var range in content.Split("; "))
        {
            if (!IsNumber(content[range]))
                return false;
        }

        return true;
    }
}
