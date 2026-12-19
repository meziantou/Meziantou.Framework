namespace Meziantou.Framework.Pdf.TrustedLists;

/// <summary>A trusted list that <see cref="PdfTrustedLists.OpenEuAsync"/> could not read: it could not be downloaded, its signature is not valid, or it is not a trusted list.</summary>
/// <param name="Territory">The territory of the list, or <see langword="null"/>.</param>
/// <param name="Location">The address of the list.</param>
/// <param name="Exception">The error.</param>
public sealed record PdfTrustedListFailure(string? Territory, Uri Location, Exception Exception);
