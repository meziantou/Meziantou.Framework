using System.ComponentModel;

namespace Meziantou.Framework.Language.Shell;

/// <summary>Represents a parameter expansion such as <c>$name</c>, <c>${name}</c>, or <c>%NAME%</c>.</summary>
public sealed partial class ShellVariableReferenceSyntax
{
    /// <summary>
    /// The name of the referenced variable, without the introducer or braces. For an expansion with an operator, such
    /// as <c>${name:-default}</c>, this is the whole text between the braces.
    /// </summary>
    /// <remarks>
    /// The text of an expansion that runs a command, as in <c>${name:-$(cmd)}</c>, is split between
    /// <see cref="NameToken"/>, which holds the text in front of the command, and <see cref="NameParts"/>, which holds
    /// the command and the text after it.
    /// </remarks>
    public string Name => ShellWordPartSyntax.GetText(NameToken, NameParts);

    /// <summary>Returns <see langword="true"/> when the reference uses the braced form.</summary>
    public bool IsBraced => OpenBraceToken.IsPresent();

    /// <summary>The signature from before <see cref="NameParts"/> was added; the value is kept.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ShellVariableReferenceSyntax Update(SyntaxToken introducerToken, SyntaxToken openBraceToken, SyntaxToken nameToken, SyntaxToken closeBraceToken)
        => Update(introducerToken, openBraceToken, nameToken, NameParts, closeBraceToken);
}
