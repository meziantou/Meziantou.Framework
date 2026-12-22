using Meziantou.Framework.Language.InternalSyntax;

namespace Meziantou.Framework.Language.Shell;

/// <summary>One of the pieces a <see cref="ShellWordSyntax"/> is built from.</summary>
public abstract class ShellWordPartSyntax : ShellSyntaxNode
{
    private protected ShellWordPartSyntax(GreenNode green, SyntaxNode? parent, int position)
        : base(green, parent, position)
    {
    }

    /// <summary>
    /// Returns the text of a token whose construct goes on with <paramref name="followingParts"/>, which are the
    /// commands nested in this text and what follows them.
    /// </summary>
    internal static string GetText(SyntaxToken token, SyntaxList<ShellWordPartSyntax> followingParts)
        => followingParts.Count == 0 ? token.ValueText : token.ValueText + followingParts.ToFullString();
}
