using System.ComponentModel;

namespace Meziantou.Framework.Language.Shell;

/// <summary>Represents member access, <c>$x.Name</c> or <c>[Type]::Member</c>.</summary>
/// <remarks>
/// A name that is a plain word, a constant string, or a variable is in <see cref="MemberNameToken"/>. The expression that
/// computes any other name, as in <c>$x.$(Get-Name)</c> or <c>$x."$a$b"</c>, is in <see cref="MemberExpression"/>, and then
/// <see cref="MemberNameToken"/> is absent.
/// </remarks>
public sealed partial class PowerShellMemberAccessExpressionSyntax
{
    /// <summary>Returns <see langword="true"/> for the static member operator, <c>::</c>.</summary>
    public bool IsStatic => OperatorToken.Kind() == SyntaxKind.ColonColonToken;

    /// <summary>
    /// The signature from before <see cref="MemberExpression"/> was added; the expression is kept when
    /// <paramref name="memberNameToken"/> is absent.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public PowerShellMemberAccessExpressionSyntax Update(ShellExpressionSyntax target, SyntaxToken operatorToken, SyntaxToken memberNameToken)
        => Update(target, operatorToken, memberNameToken, memberNameToken.IsPresent() ? null : MemberExpression);
}
