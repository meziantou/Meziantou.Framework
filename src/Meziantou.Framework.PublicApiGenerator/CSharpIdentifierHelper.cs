namespace Meziantou.Framework.PublicApiGenerator;

internal static class CSharpIdentifierHelper
{
    // The keywords that can never be used as an identifier, including the undocumented ones
    private static readonly HashSet<string> CSharpKeywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const",
        "continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit",
        "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in",
        "int", "interface", "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator",
        "out", "override", "params", "private", "protected", "public", "readonly", "ref", "return",
        "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string", "struct", "switch", "this",
        "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual",
        "void", "volatile", "while",
        "__arglist", "__makeref", "__reftype", "__refvalue",
    };

    // The contextual keywords that cannot name a type, or that have another meaning at the start of a type reference.
    // The other contextual keywords are never ambiguous in a declaration.
    private static readonly HashSet<string> TypeContextualKeywords = new(StringComparer.Ordinal)
    {
        "allows", "async", "await", "closed", "dynamic", "extension", "field", "file", "global", "managed", "nameof", "nint",
        "notnull", "nuint", "partial", "record", "required", "safe", "scoped", "union", "unmanaged", "var", "when", "where", "yield", "_",
    };

    /// <summary>Escapes the name of a member or of a parameter.</summary>
    public static string EscapeIdentifier(string identifier)
    {
        return CSharpKeywords.Contains(identifier) ? "@" + identifier : identifier;
    }

    /// <summary>Escapes the name of a type or of a type parameter, or a segment of a namespace.</summary>
    public static string EscapeTypeName(string identifier)
    {
        return CSharpKeywords.Contains(identifier) || TypeContextualKeywords.Contains(identifier) ? "@" + identifier : identifier;
    }

    /// <summary>Escapes each segment of a namespace.</summary>
    public static string EscapeNamespace(string namespaceName) => ReplaceSegments(namespaceName, EscapeTypeName);

    /// <summary>Gets the escaped name of a member or of a parameter. The characters that are not valid in an identifier are replaced, so the name can be written to a C# file.</summary>
    public static string GetValidIdentifier(string name) => EscapeIdentifier(ReplaceInvalidCharacters(name));

    /// <summary>Gets the escaped name of a type or of a type parameter. The characters that are not valid in an identifier are replaced, so the name can be written to a C# file.</summary>
    public static string GetValidTypeName(string name) => EscapeTypeName(ReplaceInvalidCharacters(name));

    /// <summary>Gets the escaped name of a namespace. The characters that are not valid in an identifier are replaced, so the name can be written to a C# file.</summary>
    public static string GetValidNamespace(string namespaceName) => ReplaceSegments(namespaceName, GetValidTypeName);

    /// <summary>
    /// Gets a value indicating whether a name is a C# identifier. The formatting characters (category Cf) are allowed in source code, but the compiler removes them
    /// from the name, so a name that contains one of them cannot be written in C#.
    /// </summary>
    public static bool IsValidIdentifier(string name)
    {
        if (name.Length == 0 || !IsIdentifierStartCharacter(name[0]))
            return false;

        for (var i = 1; i < name.Length; i++)
        {
            if (!IsIdentifierPartCharacter(name[i]))
                return false;
        }

        return true;
    }

    /// <summary>Gets a value indicating whether each segment of a namespace is a C# identifier. The global namespace is valid.</summary>
    public static bool IsValidNamespace(string namespaceName)
    {
        return namespaceName.Length == 0 || namespaceName.Split('.').All(IsValidIdentifier);
    }

    private static string ReplaceSegments(string namespaceName, Func<string, string> replace)
    {
        return namespaceName.Contains('.', StringComparison.Ordinal)
            ? string.Join('.', namespaceName.Split('.').Select(replace))
            : replace(namespaceName);
    }

    private static string ReplaceInvalidCharacters(string name)
    {
        if (IsValidIdentifier(name))
            return name;

        var sb = new StringBuilder(name.Length + 1);
        if (name.Length == 0 || (!IsIdentifierStartCharacter(name[0]) && IsIdentifierPartCharacter(name[0])))
        {
            sb.Append('_');
        }

        foreach (var character in name)
        {
            sb.Append(IsIdentifierPartCharacter(character) ? character : '_');
        }

        return sb.ToString();
    }

    private static bool IsIdentifierStartCharacter(char character)
    {
        if (char.IsAscii(character))
            return char.IsAsciiLetter(character) || character == '_';

        return char.GetUnicodeCategory(character) is
            UnicodeCategory.UppercaseLetter or
            UnicodeCategory.LowercaseLetter or
            UnicodeCategory.TitlecaseLetter or
            UnicodeCategory.ModifierLetter or
            UnicodeCategory.OtherLetter or
            UnicodeCategory.LetterNumber;
    }

    private static bool IsIdentifierPartCharacter(char character)
    {
        if (char.IsAscii(character))
            return char.IsAsciiLetterOrDigit(character) || character == '_';

        return IsIdentifierStartCharacter(character) || char.GetUnicodeCategory(character) is
            UnicodeCategory.DecimalDigitNumber or
            UnicodeCategory.ConnectorPunctuation or
            UnicodeCategory.NonSpacingMark or
            UnicodeCategory.SpacingCombiningMark;
    }
}
