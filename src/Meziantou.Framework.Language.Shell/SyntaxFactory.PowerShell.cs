using System.ComponentModel;

namespace Meziantou.Framework.Language.Shell;

public static partial class SyntaxFactory
{
    /// <inheritdoc cref="PowerShellDataStatement(SyntaxToken, SyntaxToken, SyntaxTokenList, ShellWordSyntax, PowerShellScriptBlockSyntax)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static PowerShellDataStatementSyntax PowerShellDataStatement(SyntaxToken dataKeyword, SyntaxToken nameToken, SyntaxTokenList parameterTokens, PowerShellScriptBlockSyntax body)
        => PowerShellDataStatement(dataKeyword, nameToken, parameterTokens, supportedCommands: null, body);

    /// <inheritdoc cref="PowerShellForEachStatement(SyntaxToken, SyntaxList{ShellWordSyntax}, SyntaxToken, ShellExpressionSyntax, SyntaxToken, ShellSyntaxNode, SyntaxToken, PowerShellScriptBlockSyntax)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static PowerShellForEachStatementSyntax PowerShellForEachStatement(SyntaxToken forEachKeyword, SyntaxToken openParenToken, ShellExpressionSyntax variable, SyntaxToken inKeyword, ShellSyntaxNode collection, SyntaxToken closeParenToken, PowerShellScriptBlockSyntax body)
        => PowerShellForEachStatement(forEachKeyword, parameters: default, openParenToken, variable, inKeyword, collection, closeParenToken, body);

    /// <inheritdoc cref="PowerShellMemberAccessExpression(ShellExpressionSyntax, SyntaxToken, SyntaxToken, ShellExpressionSyntax)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static PowerShellMemberAccessExpressionSyntax PowerShellMemberAccessExpression(ShellExpressionSyntax target, SyntaxToken operatorToken, SyntaxToken memberNameToken)
        => PowerShellMemberAccessExpression(target, operatorToken, memberNameToken, memberExpression: null);

    /// <inheritdoc cref="PowerShellSwitchStatement(SyntaxToken, SyntaxTokenList, SyntaxToken, ShellStatementListSyntax, SyntaxToken, SyntaxTokenList, SyntaxToken, SyntaxList{PowerShellSwitchClauseSyntax}, SyntaxToken)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static PowerShellSwitchStatementSyntax PowerShellSwitchStatement(SyntaxToken switchKeyword, SyntaxTokenList parameterTokens, SyntaxToken openParenToken, ShellStatementListSyntax condition, SyntaxToken closeParenToken, SyntaxToken openBraceToken, SyntaxList<PowerShellSwitchClauseSyntax> clauses, SyntaxToken closeBraceToken)
        => PowerShellSwitchStatement(switchKeyword, parameterTokens, openParenToken, condition, closeParenToken, trailingParameterTokens: default, openBraceToken, clauses, closeBraceToken);
}
