using System.ComponentModel;

namespace Meziantou.Framework.Language.Shell;

/// <summary>Represents an array assignment such as <c>files=(a b c)</c>.</summary>
public sealed partial class PosixArrayAssignmentSyntax
{
    /// <summary>The name of the variable, with its subscript when there is one, as in <c>name[1]=(a b)</c>.</summary>
    /// <remarks>
    /// The text of a subscript that runs a command is split between <see cref="NameToken"/>, which holds the text in
    /// front of the command, and <see cref="NameParts"/>, which holds the command and the text after it.
    /// </remarks>
    public string Name => ShellWordPartSyntax.GetText(NameToken, NameParts);

    /// <summary>The signature from before <see cref="NameParts"/> was added; the value is kept.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public PosixArrayAssignmentSyntax Update(SyntaxToken nameToken, SyntaxToken equalsToken, SyntaxToken openParenToken, SyntaxList<ShellWordSyntax> elements, SyntaxToken closeParenToken)
        => Update(nameToken, NameParts, equalsToken, openParenToken, elements, closeParenToken);
}
