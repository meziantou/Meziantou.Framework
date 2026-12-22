using System.ComponentModel;

namespace Meziantou.Framework.Language.Shell;

/// <summary>Represents a <c>foreach</c> loop, <c>foreach ($item in $items) { }</c>.</summary>
/// <remarks>
/// <see cref="Parameters"/> holds the <c>-parallel</c> and <c>-throttlelimit</c> parameters of a Windows PowerShell workflow,
/// with their value.
/// </remarks>
public sealed partial class PowerShellForEachStatementSyntax
{
    /// <summary>The signature from before <see cref="Parameters"/> was added; the parameters are kept.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public PowerShellForEachStatementSyntax Update(SyntaxToken forEachKeyword, SyntaxToken openParenToken, ShellExpressionSyntax variable, SyntaxToken inKeyword, ShellSyntaxNode collection, SyntaxToken closeParenToken, PowerShellScriptBlockSyntax body)
        => Update(forEachKeyword, Parameters, openParenToken, variable, inKeyword, collection, closeParenToken, body);
}
