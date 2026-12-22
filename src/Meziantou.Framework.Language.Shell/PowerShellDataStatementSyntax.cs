using System.ComponentModel;

namespace Meziantou.Framework.Language.Shell;

/// <summary>Represents a <c>data</c> section, <c>data $name -supportedCommand Get-Item { }</c>.</summary>
public sealed partial class PowerShellDataStatementSyntax
{
    /// <summary>The signature from before <see cref="SupportedCommands"/> was added; the commands are kept.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public PowerShellDataStatementSyntax Update(SyntaxToken dataKeyword, SyntaxToken nameToken, SyntaxTokenList parameterTokens, PowerShellScriptBlockSyntax body)
        => Update(dataKeyword, nameToken, parameterTokens, SupportedCommands, body);
}
