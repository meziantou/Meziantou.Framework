using System.Text;

namespace Meziantou.Framework.Markdown.Mathematics;

/// <summary>Reads the tokens of a formula. An unpaired surrogate and U+0000 are U+FFFD.</summary>
internal sealed class LatexMathTokenizer(string text)
{
    /// <summary>Gets the position of the next token.</summary>
    public int Position { get; set; }

    public LatexMathToken Read()
    {
        while (Position < text.Length && text[Position] == '%')
        {
            SkipComment();
        }

        var start = Position;
        if (start >= text.Length)
        {
            return new(LatexMathTokenKind.End, "", text.Length);
        }

        var c = text[start];
        if (IsSpace(c))
        {
            do
            {
                Position++;
            }
            while (Position < text.Length && IsSpace(text[Position]));

            return new(LatexMathTokenKind.Space, " ", start);
        }

        if (c == '\\')
        {
            return ReadCommand(start);
        }

        var kind = c switch
        {
            '{' => LatexMathTokenKind.OpenBrace,
            '}' => LatexMathTokenKind.CloseBrace,
            '^' => LatexMathTokenKind.Superscript,
            '_' => LatexMathTokenKind.Subscript,
            '&' => LatexMathTokenKind.Alignment,
            '#' => LatexMathTokenKind.Parameter,
            _ => LatexMathTokenKind.Character,
        };
        return new(kind, ReadCodePoint(), start);
    }

    private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f' or '\v';

    private LatexMathToken ReadCommand(int start)
    {
        Position++;
        if (Position >= text.Length)
        {
            return new(LatexMathTokenKind.Command, "\\", start);
        }

        if (!char.IsAsciiLetter(text[Position]))
        {
            // A backslash before a line ending is a space, as before a space
            return new(LatexMathTokenKind.Command, IsSpace(text[Position]) ? ReadControlSpace() : "\\" + ReadCodePoint(), start);
        }

        while (Position < text.Length && char.IsAsciiLetter(text[Position]))
        {
            Position++;
        }

        return new(LatexMathTokenKind.Command, text[start..Position], start);
    }

    private string ReadControlSpace()
    {
        Position++;
        return "\\ ";
    }

    private string ReadCodePoint()
    {
        _ = Rune.DecodeFromUtf16(text.AsSpan(Position), out var rune, out var length);
        Position += length;
        return rune.Value == 0 ? "\uFFFD" : rune.ToString();
    }

    private void SkipComment()
    {
        var end = text.AsSpan(Position).IndexOf('\n');
        Position = end < 0 ? text.Length : Position + end + 1;
    }
}
