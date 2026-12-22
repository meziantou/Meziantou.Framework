namespace Meziantou.Framework.Language.Shell.Syntax.InternalSyntax;

/// <summary>A here-document whose body has been announced by a redirection but not yet read.</summary>
/// <param name="Delimiter">The line that ends the body.</param>
/// <param name="IsQuoted">Whether the delimiter is quoted, so the shell takes the body as it is.</param>
/// <param name="StripsTabs">Whether the operator is <c>&lt;&lt;-</c>, which removes the leading tabs of each line.</param>
/// <param name="IsFollowedByCarriageReturn">Whether a carriage return follows the delimiter in the redirection.</param>
internal sealed record PendingHereDocument(string Delimiter, bool IsQuoted, bool StripsTabs, bool IsFollowedByCarriageReturn);
