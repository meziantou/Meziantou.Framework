using System.Diagnostics.CodeAnalysis;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Language.Regex.Syntax.InternalSyntax;

/// <content>What the parser asks of a quoted literal it has just read.</content>
internal sealed partial class RegexQuotedLiteralSyntax
{
    /// <summary>Gets the characters between the delimiters.</summary>
    public string Text => _textToken is GreenToken token ? token.Text : "";

    /// <summary>
    /// Separates the first or the last character from the others, for a construct that applies to that character only. Returns
    /// <see langword="false"/> when the quote has fewer than two characters.
    /// </summary>
    /// <param name="atEnd">Whether to separate the last character, rather than the first one.</param>
    /// <param name="first">The literal that keeps the <c>\Q</c>.</param>
    /// <param name="second">The literal that keeps the <c>\E</c>.</param>
    public bool TrySplit(bool atEnd, [NotNullWhen(true)] out RegexQuotedLiteralSyntax? first, [NotNullWhen(true)] out RegexQuotedLiteralSyntax? second)
    {
        first = null;
        second = null;

        var text = Text;
        var index = atEnd ? text.Length - 1 : 1;
        if (index > 0 && index < text.Length && char.IsSurrogatePair(text[index - 1], text[index]))
        {
            index += atEnd ? -1 : 1;
        }

        if (index <= 0 || index >= text.Length)
            return false;

        first = new RegexQuotedLiteralSyntax(_startToken, SyntaxFactory.Token(SyntaxKind.QuoteTextToken, text[..index]), endToken: null, Options);
        second = new RegexQuotedLiteralSyntax(startToken: null, SyntaxFactory.Token(SyntaxKind.QuoteTextToken, text[index..]), _endToken, Options);

        return true;
    }
}
