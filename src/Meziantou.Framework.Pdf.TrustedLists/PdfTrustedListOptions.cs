using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.TrustedLists;

/// <summary>The options of <see cref="PdfTrustedLists.OpenEuAsync"/>: where the list of trusted lists is, and the certificates it can be signed with.</summary>
/// <remarks>
/// The European Commission publishes the certificates that sign the list of trusted lists in the Official Journal of the
/// European Union. Pin them, or their SHA-256 digests, from that publication: the list is refused when it is signed by
/// another certificate.
/// </remarks>
public sealed class PdfTrustedListOptions
{
    /// <summary>The address of the list of trusted lists of the European Union.</summary>
    public static readonly Uri EuListOfTrustedListsUri = new("https://ec.europa.eu/tools/lotl/eu-lotl.xml");

    /// <summary>Gets the address of the list of trusted lists; the default is <see cref="EuListOfTrustedListsUri"/>.</summary>
    public Uri ListOfTrustedListsUri { get; init; } = EuListOfTrustedListsUri;

    /// <summary>Gets the certificates the list of trusted lists can be signed with.</summary>
    public X509Certificate2Collection ListOfTrustedListsSigningCertificates { get; } = [];

    /// <summary>Gets the SHA-256 digests of the certificates the list of trusted lists can be signed with, in hexadecimal (the colons and spaces are ignored).</summary>
    public IList<string> ListOfTrustedListsSigningCertificateDigests { get; } = [];

    /// <summary>
    /// Gets a value indicating whether the lists past their next update, or closed (without next update), are read. By
    /// default, such a list of trusted lists is refused, and such a list of a territory is reported in
    /// <see cref="PdfTrustedListSet.Failures"/>.
    /// </summary>
    public bool AllowExpiredLists { get; init; }

    /// <summary>Gets the territories whose lists are read, such as <c>FR</c>; empty (the default) for all of them.</summary>
    public IList<string> Territories { get; } = [];

    /// <summary>Gets the maximum size of a list, in bytes. The default is 16 MB.</summary>
    public int MaxListSize
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, TrustedListReader.MaxListSize);
            field = value;
        }
    } = 16 * 1024 * 1024;
}
