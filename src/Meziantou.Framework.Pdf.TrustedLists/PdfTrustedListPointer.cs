using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.TrustedLists;

/// <summary>A pointer of a trusted list to another list (ETSI TS 119 612, 5.3.13): where it is, and the certificates it is signed with.</summary>
public sealed class PdfTrustedListPointer
{
    internal PdfTrustedListPointer(Uri location, string? territory, string? mimeType, string? listType, IReadOnlyList<X509Certificate2> certificates)
    {
        Location = location;
        Territory = territory;
        MimeType = mimeType;
        ListType = listType;
        Certificates = certificates;
    }

    /// <summary>Gets the address of the list.</summary>
    public Uri Location { get; }

    /// <summary>Gets the territory of the list, such as <c>FR</c>, or <see langword="null"/>.</summary>
    public string? Territory { get; }

    /// <summary>Gets the media type of the list: <c>application/vnd.etsi.tsl+xml</c> for the XML form, or <see langword="null"/>.</summary>
    public string? MimeType { get; }

    /// <summary>Gets the type of the list, such as <c>http://uri.etsi.org/TrstSvc/TrustedList/TSLType/EUgeneric</c>, or <see langword="null"/>.</summary>
    public string? ListType { get; }

    /// <summary>Gets the certificates the list can be signed with.</summary>
    public IReadOnlyList<X509Certificate2> Certificates { get; }
}
