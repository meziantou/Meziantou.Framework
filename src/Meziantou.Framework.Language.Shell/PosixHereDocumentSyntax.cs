using System.ComponentModel;

namespace Meziantou.Framework.Language.Shell;

/// <summary>Represents the body of a here-document, including its closing delimiter line.</summary>
/// <remarks>
/// The body starts at the first line break after the <c>&lt;&lt;</c> operator, not right after it, so it follows the
/// command line it belongs to rather than nesting inside it. <see cref="Redirection"/> links back to the redirection
/// that introduced it, and <see cref="ShellRedirectionSyntax.HereDocument"/> is the reverse link.
/// </remarks>
public sealed partial class PosixHereDocumentSyntax
{
    /// <summary>The body as it is written, from the line break it starts after to the line of the delimiter.</summary>
    /// <remarks>
    /// The shell runs the commands of the body when the delimiter is not quoted. The text is then split between
    /// <see cref="BodyToken"/>, which holds the text in front of the first command, and <see cref="BodyParts"/>, which
    /// holds the commands and the text around them.
    /// </remarks>
    public string BodyText => BodyParts.Count == 0 ? BodyToken.Text : BodyToken.Text + BodyParts.ToFullString();

    /// <summary>The redirection that introduced this here-document.</summary>
    /// <remarks>
    /// Worked out from the tree rather than stored. Bodies come in the order of the <c>&lt;&lt;</c> redirections that
    /// introduced them, so the n-th body pairs up with the n-th redirection.
    /// </remarks>
    public ShellRedirectionSyntax? Redirection => ShellRedirectionSyntax.GetHereDocumentPairs(this).GetRedirection(this);

    /// <summary>Returns <see langword="true"/> when the operator was <c>&lt;&lt;-</c>, which strips leading tabs at runtime.</summary>
    public bool StripsLeadingTabs => Redirection?.OperatorToken.Kind() == SyntaxKind.LessThanLessThanDashToken;

    /// <summary>
    /// Returns <see langword="true"/> when the delimiter was quoted, which disables expansion inside the body.
    /// </summary>
    public bool IsQuotedDelimiter => Redirection?.Target?.Parts.Any(part => part is ShellQuotedStringSyntax or ShellEscapeSequenceSyntax { Value.Length: > 0 }) == true;

    /// <summary>The signature from before <see cref="BodyParts"/> was added; the value is kept.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public PosixHereDocumentSyntax Update(SyntaxToken bodyToken, SyntaxToken delimiterToken)
        => Update(bodyToken, BodyParts, delimiterToken);
}
