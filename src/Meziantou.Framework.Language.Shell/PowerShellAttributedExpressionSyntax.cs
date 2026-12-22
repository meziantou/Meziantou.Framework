namespace Meziantou.Framework.Language.Shell;

/// <summary>Represents an attribute in front of an expression, as in <c>[ValidateRange(1, 5)]$x = 3</c>.</summary>
/// <remarks>A type in front of an expression, <c>[int]$x</c>, is a <see cref="PowerShellCastExpressionSyntax"/>.</remarks>
public sealed partial class PowerShellAttributedExpressionSyntax
{
}
