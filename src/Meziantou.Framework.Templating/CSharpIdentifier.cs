using Microsoft.CodeAnalysis.CSharp;

namespace Meziantou.Framework.Templating;

/// <summary>Validates and writes the names that are copied in the generated code. A name can start with <c>@</c>, as in C#.</summary>
internal static class CSharpIdentifier
{
    /// <summary>Determines whether a name is a C# identifier. A keyword is valid, as it can be written with <c>@</c>.</summary>
    public static bool IsValid(string name) => SyntaxFacts.IsValidIdentifier(RemoveEscape(name));

    /// <summary>Gets the C# syntax of a valid identifier: a keyword starts with <c>@</c>, and another name does not.</summary>
    public static string Escape(string name)
        => SyntaxFacts.GetKeywordKind(GetMetadataName(name)) is SyntaxKind.None ? RemoveEscape(name) : "@" + RemoveEscape(name);

    /// <summary>Gets the name that the compiler gives to the symbol: without <c>@</c>, nor the formatting characters that C# ignores.</summary>
    public static string GetMetadataName(string name) => SyntaxFactory.ParseToken("@" + RemoveEscape(name)).ValueText;

    public static string RemoveEscape(string name) => name is ['@', ..] ? name[1..] : name;
}
