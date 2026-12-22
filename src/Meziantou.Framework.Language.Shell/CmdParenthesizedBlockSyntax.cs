using System.Collections.Immutable;
using System.ComponentModel;

namespace Meziantou.Framework.Language.Shell;

/// <summary>Represents a parenthesized block, <c>( ... )</c>, and the redirections that apply to all of it.</summary>
/// <remarks>
/// cmd accepts the redirections of a block on both sides, as in <c>&gt;out.txt (echo a) 2&gt;nul</c>.
/// <see cref="LeadingElements"/> holds the ones in front of the block, and <see cref="Redirections"/> the ones after it.
/// </remarks>
public sealed partial class CmdParenthesizedBlockSyntax
{
    /// <summary>The redirections in front of the block, which apply to all of it like the ones after it.</summary>
    public ImmutableArray<ShellRedirectionSyntax> LeadingRedirections => [.. LeadingElements.OfType<ShellRedirectionSyntax>()];

    /// <summary>The signature of version 3.0.0, from before <see cref="Redirections"/> was added; the redirections are kept.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public CmdParenthesizedBlockSyntax Update(SyntaxToken openParenToken, ShellStatementListSyntax statements, SyntaxToken closeParenToken)
        => Update(LeadingElements, openParenToken, statements, closeParenToken, Redirections);

    /// <summary>The signature from before <see cref="LeadingElements"/> was added; the leading elements are kept.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public CmdParenthesizedBlockSyntax Update(SyntaxToken openParenToken, ShellStatementListSyntax statements, SyntaxToken closeParenToken, SyntaxList<ShellRedirectionSyntax> redirections)
        => Update(LeadingElements, openParenToken, statements, closeParenToken, redirections);
}
