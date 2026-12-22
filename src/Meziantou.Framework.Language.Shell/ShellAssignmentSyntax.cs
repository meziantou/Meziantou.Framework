using System.ComponentModel;

namespace Meziantou.Framework.Language.Shell;

/// <summary>Represents a variable assignment such as <c>NAME=value</c>.</summary>
public sealed partial class ShellAssignmentSyntax
{
    /// <summary>The name of the variable, with its subscript when there is one, as in <c>name[1]=value</c>.</summary>
    /// <remarks>
    /// The text of a subscript that runs a command, as in <c>name[$(cmd)]=value</c>, is split between
    /// <see cref="NameToken"/>, which holds the text in front of the command, and <see cref="NameParts"/>, which holds
    /// the command and the text after it.
    /// </remarks>
    public string Name => ShellWordPartSyntax.GetText(NameToken, NameParts);

    /// <summary>Returns <see langword="true"/> for the bash and zsh append form, <c>name+=value</c>.</summary>
    public bool IsAppend => EqualsToken.Kind() == SyntaxKind.PlusEqualsToken;

    /// <summary>The signature from before <see cref="NameParts"/> was added; the value is kept.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ShellAssignmentSyntax Update(SyntaxToken nameToken, SyntaxToken equalsToken, ShellWordSyntax? value)
        => Update(nameToken, NameParts, equalsToken, value);
}
