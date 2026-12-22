namespace Meziantou.Framework.Language.Shell;

/// <summary>Represents the <c>static</c> or the <c>hidden</c> keyword of a class member.</summary>
public sealed partial class PowerShellMemberModifierSyntax
{
    internal static bool Contains(SyntaxList<ShellSyntaxNode> modifiers, string keyword)
        => modifiers.OfType<PowerShellMemberModifierSyntax>().Any(modifier => string.Equals(modifier.Keyword.Text, keyword, StringComparison.OrdinalIgnoreCase));
}
