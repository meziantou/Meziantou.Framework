using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Markdown.Mathematics;

/// <summary>The characters and the commands that are a single symbol.</summary>
internal static partial class LatexMathSymbols
{
    public static bool TryCreateCharacter(string character, [NotNullWhen(true)] out MathMLNode? node)
    {
        node = character switch
        {
            "-" => MathMLNode.Token("mo", "\u2212", MathAtomClass.Binary),
            "*" => MathMLNode.Token("mo", "\u2217", MathAtomClass.Binary),
            "+" or "\u00B1" or "\u00D7" or "\u00F7" or "\u22C5" => MathMLNode.Token("mo", character, MathAtomClass.Binary),
            "=" or "<" or ">" or ":" => MathMLNode.Token("mo", character, MathAtomClass.Relation),
            "," or ";" => MathMLNode.Token("mo", character, MathAtomClass.Punctuation),
            "(" or "[" => MathMLNode.Token("mo", character, MathAtomClass.Open, " stretchy=\"false\""),
            ")" or "]" => MathMLNode.Token("mo", character, MathAtomClass.Close, " stretchy=\"false\""),
            "|" => MathMLNode.Token("mo", character, attributes: " stretchy=\"false\" lspace=\"0\" rspace=\"0\""),
            "/" => MathMLNode.Token("mo", character, attributes: " lspace=\"0\" rspace=\"0\""),
            "!" or "?" => MathMLNode.Token("mo", character, MathAtomClass.Close),
            "." => MathMLNode.Token("mi", character, attributes: " mathvariant=\"normal\""),
            "~" => MathMLNode.Token("mtext", "\u00A0", MathAtomClass.Space),
            _ => null,
        };
        return node is not null;
    }

    public static bool TryCreateCommand(string command, [NotNullWhen(true)] out MathMLNode? node)
    {
        node = command switch
        {
            "\\{" or "\\lbrace" => MathMLNode.Token("mo", "{", MathAtomClass.Open, " stretchy=\"false\""),
            "\\}" or "\\rbrace" => MathMLNode.Token("mo", "}", MathAtomClass.Close, " stretchy=\"false\""),
            "\\ " => MathMLNode.Token("mtext", "\u00A0", MathAtomClass.Space),
            "\\%" or "\\#" or "\\&" or "\\_" or "\\$" => MathMLNode.Token("mi", command[1..], attributes: " mathvariant=\"normal\""),
            _ => null,
        };
        return node is not null;
    }
}
