using Microsoft.CodeAnalysis.CSharp;

namespace Meziantou.Framework.ResxSourceGenerator;

/// <summary>
/// Converts the names and the texts of the resx files, which are arbitrary, to C# code.
/// </summary>
internal static class CSharpText
{
    /// <summary>
    /// Formats a value read from the resx file as a C# string literal, quotes included. Resource names and
    /// resource file names are arbitrary text, so they cannot be concatenated into the generated source as-is.
    /// </summary>
    public static string ToLiteral(string value)
    {
        return SymbolDisplay.FormatLiteral(value, quote: true);
    }

    /// <summary>
    /// Splits a text on every line terminator of C#. All of them end a comment, so a text that is only split on some of
    /// them can write code after the comment that contains it.
    /// </summary>
    public static IEnumerable<string> SplitLines(string text)
    {
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (!IsLineTerminator(text[i]))
                continue;

            yield return text[start..i];
            if (text[i] is '\r' && i + 1 < text.Length && text[i + 1] is '\n')
            {
                i++;
            }

            start = i + 1;
        }

        yield return text[start..];
    }

    /// <summary>
    /// Converts a value to a text that can be written in a <c>//</c> comment.
    /// </summary>
    public static string ToSingleLine(string? value)
    {
        return value is null ? "" : string.Join(" ", SplitLines(value));
    }

    private static bool IsLineTerminator(char c)
    {
        return c is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029';
    }

    /// <summary>
    /// Converts any text to a C# identifier. The result can be a keyword: see <see cref="EscapeIdentifier"/>.
    /// </summary>
    public static string ToIdentifier(string name)
    {
        // https://docs.microsoft.com/en-us/dotnet/csharp/language-reference/language-specification/lexical-structure#identifiers
        // https://docs.microsoft.com/en-us/dotnet/api/system.globalization.unicodecategory?view=net-5.0
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            var category = char.GetUnicodeCategory(c);
            switch (category)
            {
                case UnicodeCategory.UppercaseLetter:
                case UnicodeCategory.LowercaseLetter:
                case UnicodeCategory.TitlecaseLetter:
                case UnicodeCategory.ModifierLetter:
                case UnicodeCategory.OtherLetter:
                case UnicodeCategory.LetterNumber:
                    sb.Append(c);
                    break;

                case UnicodeCategory.DecimalDigitNumber:
                case UnicodeCategory.ConnectorPunctuation:
                    if (sb.Length == 0)
                    {
                        sb.Append('_');
                    }

                    sb.Append(c);
                    break;

                // C# ignores these characters when it compares two identifiers, so they cannot make a name unique
                case UnicodeCategory.Format:
                    break;

                default:
                    sb.Append('_');
                    break;
            }
        }

        return sb.Length == 0 ? "_" : sb.ToString();
    }

    /// <summary>
    /// Reads an identifier written by the user, which can be a verbatim one (<c>@class</c>).
    /// </summary>
    /// <returns>The identifier without its <c>@</c> prefix, or <see langword="null"/> when it is not valid.</returns>
    public static string? ParseIdentifier(string value)
    {
        value = value.Trim();
        if (value.StartsWith("@", StringComparison.Ordinal))
        {
            value = value[1..];
        }

        if (!SyntaxFacts.IsValidIdentifier(value))
            return null;

        return RemoveFormatCharacters(value);
    }

    /// <summary>
    /// Reads a namespace written by the user.
    /// </summary>
    /// <returns>The namespace, with its keywords escaped, or <see langword="null"/> when it is not valid.</returns>
    public static string? ParseNamespace(string value)
    {
        var segments = value.Split('.');
        for (var i = 0; i < segments.Length; i++)
        {
            var identifier = ParseIdentifier(segments[i]);
            if (identifier is null)
                return null;

            segments[i] = EscapeIdentifier(identifier);
        }

        return string.Join(".", segments);
    }

    /// <summary>
    /// Converts the name of a project or the path of a folder, separated by dots, to a namespace.
    /// </summary>
    public static string ToNamespace(string value)
    {
        return string.Join(".", value
            .Split(['.'], StringSplitOptions.RemoveEmptyEntries)
            .Select(segment => EscapeIdentifier(ParseIdentifier(segment) ?? ToIdentifier(segment))));
    }

    /// <summary>
    /// Adds the <c>@</c> prefix to the keywords, contextual ones included, as some of them cannot name a type or a namespace.
    /// </summary>
    public static string EscapeIdentifier(string name)
    {
        return SyntaxFacts.GetKeywordKind(name) is not SyntaxKind.None || SyntaxFacts.GetContextualKeywordKind(name) is not SyntaxKind.None
            ? "@" + name
            : name;
    }

    /// <summary>
    /// Converts the name of a type, as written in a resx file ("System.Byte[], mscorlib"), to a C# type name.
    /// </summary>
    /// <returns>The name of the type, or <see langword="null"/> when it is not a type the generator supports.</returns>
    public static string? ParseAssemblyQualifiedTypeName(string value)
    {
        // The commas between brackets are part of the type: System.Int32[,], mscorlib
        var depth = 0;
        var length = 0;
        for (; length < value.Length; length++)
        {
            var c = value[length];
            if (c is '[')
            {
                depth++;
            }
            else if (c is ']')
            {
                depth--;
            }
            else if (c is ',' && depth <= 0)
            {
                break;
            }
        }

        var typeName = value[..length].Trim();
        var arrayIndex = typeName.IndexOf('[', StringComparison.Ordinal);
        var ranks = arrayIndex < 0 ? "" : typeName[arrayIndex..];
        if (!IsArrayRanks(ranks))
            return null;

        // A nested type is separated from its parent by a "+"
        var segments = (arrayIndex < 0 ? typeName : typeName[..arrayIndex]).Split('.', '+');
        for (var i = 0; i < segments.Length; i++)
        {
            if (!SyntaxFacts.IsValidIdentifier(segments[i]))
                return null;

            segments[i] = EscapeIdentifier(segments[i]);
        }

        return string.Join(".", segments) + ranks;

        static bool IsArrayRanks(string value)
        {
            var isOpen = false;
            foreach (var c in value)
            {
                switch (c)
                {
                    case '[' when !isOpen:
                        isOpen = true;
                        break;
                    case ']' when isOpen:
                        isOpen = false;
                        break;
                    case ',' when isOpen:
                        break;
                    default:
                        return false;
                }
            }

            return !isOpen;
        }
    }

    private static string RemoveFormatCharacters(string value)
    {
        if (!value.Any(c => char.GetUnicodeCategory(c) is UnicodeCategory.Format))
            return value;

        return string.Concat(value.Where(c => char.GetUnicodeCategory(c) is not UnicodeCategory.Format));
    }
}
