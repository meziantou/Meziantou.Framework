using System.ComponentModel;

namespace Meziantou.Framework.Language.Shell;

/// <summary>
/// Represents expression text kept verbatim, without further structure. Used for constructs whose inner grammar the
/// tree does not model, and as the never-throw fallback when text cannot be parsed as an expression.
/// </summary>
public sealed partial class ShellRawExpressionSyntax
{
    /// <summary>The raw expression text.</summary>
    /// <remarks>
    /// The commands that the shell runs before it evaluates the expression are in <see cref="TextParts"/>, with the text
    /// around them; <see cref="TextToken"/> holds the text in front of the first one.
    /// </remarks>
    public string Text => TextParts.Count == 0 ? TextToken.Text : TextToken.Text + TextParts.ToFullString();

    /// <summary>The signature from before <see cref="TextParts"/> was added; the value is kept.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ShellRawExpressionSyntax Update(SyntaxToken textToken)
        => Update(textToken, TextParts);
}
