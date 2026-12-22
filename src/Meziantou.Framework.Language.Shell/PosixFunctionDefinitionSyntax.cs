using System.ComponentModel;

namespace Meziantou.Framework.Language.Shell;

/// <summary>Represents a function definition, in either the <c>name() { }</c> or <c>function name { }</c> form.</summary>
public sealed partial class PosixFunctionDefinitionSyntax
{
    /// <summary>The name of the function, as it is written.</summary>
    /// <remarks>
    /// The text of a name that runs a command, which zsh accepts, is split between <see cref="NameToken"/>, which holds
    /// the text in front of the command, and <see cref="NameParts"/>, which holds the command and the text after it.
    /// </remarks>
    public string Name => ShellWordPartSyntax.GetText(NameToken, NameParts);

    /// <summary>Returns <see langword="true"/> for a zsh anonymous function, which has no name.</summary>
    public bool IsAnonymous => NameToken.IsMissing;

    /// <summary>The signature from before <see cref="NameParts"/> and <see cref="HereDocuments"/> were added; they are kept.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public PosixFunctionDefinitionSyntax Update(SyntaxToken functionKeyword, SyntaxToken nameToken, SyntaxToken openParenToken, SyntaxToken closeParenToken, ShellStatementSyntax body)
        => Update(functionKeyword, nameToken, NameParts, openParenToken, closeParenToken, HereDocuments, body);
}
