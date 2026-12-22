namespace Meziantou.Framework.Language.Shell;

public static partial class SyntaxFactory
{
    /// <summary>Builds a <see cref="CmdParenthesizedBlockSyntax"/> with nothing in front of its opening parenthesis.</summary>
    public static CmdParenthesizedBlockSyntax CmdParenthesizedBlock(SyntaxToken openParenToken, ShellStatementListSyntax statements, SyntaxToken closeParenToken, SyntaxList<ShellRedirectionSyntax> redirections)
        => CmdParenthesizedBlock(leadingElements: default, openParenToken, statements, closeParenToken, redirections);
}
