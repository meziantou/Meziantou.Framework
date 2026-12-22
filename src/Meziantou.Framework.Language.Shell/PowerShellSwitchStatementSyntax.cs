using System.ComponentModel;

namespace Meziantou.Framework.Language.Shell;

/// <summary>Represents a <c>switch</c> statement.</summary>
/// <remarks>
/// PowerShell accepts the parameters of the statement on both sides of its value: <c>switch -file a.txt -regex { }</c> has
/// one in <see cref="ParameterTokens"/> and one in <see cref="TrailingParameterTokens"/>.
/// </remarks>
public sealed partial class PowerShellSwitchStatementSyntax
{
    /// <summary>The signature from before <see cref="TrailingParameterTokens"/> was added; the parameters are kept.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public PowerShellSwitchStatementSyntax Update(SyntaxToken switchKeyword, SyntaxTokenList parameterTokens, SyntaxToken openParenToken, ShellStatementListSyntax condition, SyntaxToken closeParenToken, SyntaxToken openBraceToken, SyntaxList<PowerShellSwitchClauseSyntax> clauses, SyntaxToken closeBraceToken)
        => Update(switchKeyword, parameterTokens, openParenToken, condition, closeParenToken, TrailingParameterTokens, openBraceToken, clauses, closeBraceToken);
}
