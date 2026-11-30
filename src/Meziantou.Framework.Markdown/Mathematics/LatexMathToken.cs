namespace Meziantou.Framework.Markdown.Mathematics;

/// <summary>A token of a formula. The position of a token of a macro is the one of the call of the macro. A primitive token is not a macro, whatever its name.</summary>
internal readonly record struct LatexMathToken(LatexMathTokenKind Kind, string Text, int Position, bool IsPrimitive = false)
{
    public bool IsCommand(string name) => Kind == LatexMathTokenKind.Command && Text == name;

    public bool IsCharacter(char c) => Kind == LatexMathTokenKind.Character && Text.Length == 1 && Text[0] == c;
}
