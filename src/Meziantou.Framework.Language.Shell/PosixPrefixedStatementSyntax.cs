using System.ComponentModel;

namespace Meziantou.Framework.Language.Shell;

/// <summary>Represents a <c>time</c> or <c>coproc</c> prefix and the statement it applies to, or a C-style <c>for</c> loop.</summary>
public sealed partial class PosixPrefixedStatementSyntax
{
    /// <summary>The signature from before <see cref="OptionTokens"/> was added; the value is kept.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public PosixPrefixedStatementSyntax Update(SyntaxToken keyword, SyntaxToken nameToken, ShellStatementSyntax statement)
        => Update(keyword, OptionTokens, nameToken, statement);
}
