using System.Collections.Immutable;
using System.ComponentModel;

namespace Meziantou.Framework.Language.Shell;

public sealed partial class PosixCaseClauseSyntax
{
    /// <summary>The <c>|</c> tokens separating alternative patterns.</summary>
    public ImmutableArray<SyntaxToken> PatternSeparatorTokens
    {
        get
        {
            var separators = ImmutableArray.CreateBuilder<SyntaxToken>(Patterns.SeparatorCount);
            for (var index = 0; index < Patterns.SeparatorCount; index++)
            {
                separators.Add(Patterns.GetSeparator(index));
            }

            return separators.MoveToImmutable();
        }
    }

    /// <summary>The signature from before <see cref="HereDocuments"/> was added; the value is kept.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public PosixCaseClauseSyntax Update(SyntaxToken openParenToken, SeparatedSyntaxList<ShellWordSyntax> patterns, SyntaxToken closeParenToken, ShellStatementListSyntax body, SyntaxToken terminatorToken)
        => Update(openParenToken, patterns, closeParenToken, body, terminatorToken, HereDocuments);
}
