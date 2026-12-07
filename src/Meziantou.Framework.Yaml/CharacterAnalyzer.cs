using System.Diagnostics;

namespace Meziantou.Framework.Yaml;

internal static class CharacterAnalyzer
{
    public static bool IsPrintable(this ILookAheadBuffer buffer, int offset)
    {
        char character = buffer.Peek(offset);
        return Emitter.IsPrintable(character);
    }

    public static bool IsPrintable(this ILookAheadBuffer buffer)
    {
        return IsPrintable(buffer, 0);
    }

    public static bool IsSpace(this ILookAheadBuffer buffer, int offset)
    {
        return Check(buffer, ' ', offset);
    }

    public static bool IsSpace(this ILookAheadBuffer buffer)
    {
        return IsSpace(buffer, 0);
    }

    /// <summary>Check if the character at the specified position is NUL.</summary>
    public static bool IsZero(this ILookAheadBuffer buffer, int offset)
    {
        return Check(buffer, '\0', offset);
    }

    /// <summary>Check if the character at the specified position is tab.</summary>
    public static bool IsTab(this ILookAheadBuffer buffer, int offset)
    {
        return Check(buffer, '\t', offset);
    }

    /// <summary>Check if the character at the specified position is blank (space or tab).</summary>
    public static bool IsBlank(this ILookAheadBuffer buffer, int offset)
    {
        return IsSpace(buffer, offset) || IsTab(buffer, offset);
    }

    /// <summary>Check if the character at the specified position is a line break.</summary>
    /// <remarks>
    /// YAML 1.1 also treated NEL (U+0085), LS (U+2028), and PS (U+2029) as line breaks. YAML 1.2 excludes them for
    /// JSON compatibility and reads them as ordinary content, so folding them here would corrupt scalar values.
    /// </remarks>
    public static bool IsBreak(this ILookAheadBuffer buffer, int offset)
    {
        return Check(buffer, "\r\n", offset);
    }

    public static bool IsBreak(this ILookAheadBuffer buffer)
    {
        return IsBreak(buffer, 0);
    }

    /// <summary>Check if the character is a line break or NUL.</summary>
    public static bool IsBreakOrZero(this ILookAheadBuffer buffer, int offset)
    {
        return IsBreak(buffer, offset) || IsZero(buffer, offset);
    }

    /// <summary>Check if the character is a line break, space, tab, or NUL.</summary>
    public static bool IsBlankOrBreakOrZero(this ILookAheadBuffer buffer, int offset)
    {
        return IsBlank(buffer, offset) || IsBreakOrZero(buffer, offset);
    }

    public static bool IsBlankOrBreakOrZero(this ILookAheadBuffer buffer)
    {
        return IsBlankOrBreakOrZero(buffer, 0);
    }

    public static bool Check(this ILookAheadBuffer buffer, char expected)
    {
        return Check(buffer, expected, 0);
    }

    public static bool Check(this ILookAheadBuffer buffer, char expected, int offset)
    {
        return buffer.Peek(offset) == expected;
    }

    public static bool Check(this ILookAheadBuffer buffer, string expectedCharacters)
    {
        return Check(buffer, expectedCharacters, 0);
    }

    public static bool Check(this ILookAheadBuffer buffer, string expectedCharacters, int offset)
    {
        Debug.Assert(expectedCharacters.Length > 1, "Use Check(char, int) instead.");

        char character = buffer.Peek(offset);

        foreach (var expected in expectedCharacters)
        {
            if (expected == character)
            {
                return true;
            }
        }
        return false;
    }
}