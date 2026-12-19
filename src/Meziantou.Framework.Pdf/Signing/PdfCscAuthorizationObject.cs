namespace Meziantou.Framework.Pdf.Signing;

/// <summary>An authorization factor of a credential of a remote signing service (CSC API v2, 11.5, <c>auth/objects</c>): a PIN or a one-time password the user gives.</summary>
/// <param name="Id">The identifier of the factor, the key of its value in <see cref="PdfCscAuthorization.AuthorizationDataProvider"/>, such as <c>PIN</c> or <c>OTP</c>.</param>
/// <param name="Type">The type of the factor, such as <c>Password</c>.</param>
/// <param name="Format">The format of the value: <c>A</c> (alphanumeric) or <c>N</c> (numeric), or <see langword="null"/>.</param>
/// <param name="Label">The label to show to the user, or <see langword="null"/>.</param>
/// <param name="Description">The description to show to the user, or <see langword="null"/>.</param>
public sealed record PdfCscAuthorizationObject(string Id, string? Type, string? Format, string? Label, string? Description);
