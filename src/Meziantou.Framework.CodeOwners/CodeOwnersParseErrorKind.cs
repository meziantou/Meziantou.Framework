namespace Meziantou.Framework.CodeOwners;

/// <summary>Specifies why a CODEOWNERS file is invalid.</summary>
public enum CodeOwnersParseErrorKind
{
    /// <summary>No error. This is the value of a <see langword="default"/> <see cref="CodeOwnersParseError"/>.</summary>
    None,

    /// <summary>A section header is missing its closing <c>]</c>.</summary>
    UnterminatedSectionHeader,

    /// <summary>A required reviewer count is missing its closing <c>]</c>.</summary>
    UnterminatedRequiredReviewerCount,

    /// <summary>A required reviewer count is not a number.</summary>
    InvalidRequiredReviewerCount,

    /// <summary>An owner consists of a single <c>@</c>.</summary>
    EmptyOwner,

    /// <summary>An owner is neither a username nor an email address, or it is a name that no user, group or team can have, such as <c>@-user</c>.</summary>
    /// <remarks>With <see cref="CodeOwnersDialect.GitHub"/>, a name followed by punctuation, such as <c>@user,</c>, is an error. With <see cref="CodeOwnersDialect.GitLab"/>, it is the owner <c>user</c>.</remarks>
    InvalidOwner,
}
