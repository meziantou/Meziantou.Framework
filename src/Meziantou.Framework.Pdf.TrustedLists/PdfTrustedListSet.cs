using System.Security.Cryptography.X509Certificates;
using System.Xml;
using Meziantou.Framework.Pdf.Signing;

namespace Meziantou.Framework.Pdf.TrustedLists;

/// <summary>
/// The list of trusted lists of the European Union and the lists of the member states it points to, their signatures
/// checked. As an <see cref="IPdfTrustServiceProvider"/>, it gives the service of any of the lists that issued a certificate.
/// </summary>
public sealed class PdfTrustedListSet : IPdfTrustServiceProvider
{
    private const string ContainerNamespace = "urn:meziantou:pdf:trusted-lists";

    // The saved lists, in base64: each list is up to 64 MB, and the European lists are much smaller
    private const int MaxSavedSize = 1024 * 1024 * 1024;

    private readonly Lazy<TrustServiceIndex> _index;

    internal PdfTrustedListSet(PdfTrustedList listOfTrustedLists, IReadOnlyList<PdfTrustedList> lists, IReadOnlyList<PdfTrustedListFailure> failures)
    {
        ListOfTrustedLists = listOfTrustedLists;
        Lists = lists;
        Failures = failures;
        _index = new(() => new TrustServiceIndex(lists.Prepend(listOfTrustedLists).SelectMany(list => list.Services)));
    }

    /// <summary>Gets the list of trusted lists.</summary>
    public PdfTrustedList ListOfTrustedLists { get; }

    /// <summary>Gets the lists of the territories, their signatures checked with the certificates the list of trusted lists gives for them.</summary>
    public IReadOnlyList<PdfTrustedList> Lists { get; }

    /// <summary>Gets the lists that could not be read: their services are not known.</summary>
    public IReadOnlyList<PdfTrustedListFailure> Failures { get; }

    /// <summary>Reads lists saved with <see cref="Save"/>, without checking their signatures again.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The lists.</returns>
    /// <remarks>Load the lists the application saved itself only: the signatures are not checked.</remarks>
    /// <exception cref="InvalidDataException">The stream does not hold saved lists, or is larger than 1 GB.</exception>
    public static PdfTrustedListSet Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var document = TrustedListSignature.Load(PdfTrustedLists.ReadAll(stream, MaxSavedSize), MaxSavedSize);
        if (document.DocumentElement is not { LocalName: "TrustedLists", NamespaceURI: ContainerNamespace } root)
            throw new InvalidDataException("The stream does not hold saved trusted lists");

        var lists = new List<PdfTrustedList>();
        foreach (var element in root.ChildNodes.OfType<XmlElement>().Where(item => item.LocalName == "List" && item.NamespaceURI == ContainerNamespace))
        {
            byte[] data;
            try
            {
                data = Convert.FromBase64String(element.InnerText);
            }
            catch (FormatException ex)
            {
                throw new InvalidDataException("A saved trusted list is not valid base64", ex);
            }

            lists.Add(PdfTrustedList.Read(data));
        }

        if (lists.Count == 0)
            throw new InvalidDataException("The saved trusted lists have no list of trusted lists");

        return new PdfTrustedListSet(lists[0], lists[1..], []);
    }

    /// <summary>Writes the lists as they were read, signatures included, so that <see cref="Load"/> reads them back. The failures are not written.</summary>
    /// <param name="stream">The stream.</param>
    public void Save(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var writer = XmlWriter.Create(stream, new XmlWriterSettings { Indent = true, CloseOutput = false });
        writer.WriteStartElement("TrustedLists", ContainerNamespace);
        foreach (var list in Lists.Prepend(ListOfTrustedLists))
        {
            writer.WriteStartElement("List", ContainerNamespace);
            writer.WriteAttributeString("territory", list.Territory ?? "");
            writer.WriteString(Convert.ToBase64String(list.GetData()));
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
    }

    /// <inheritdoc/>
    public PdfTrustServiceStatus? GetTrustService(X509Certificate2 certificate, IReadOnlyCollection<X509Certificate2> otherCertificates, DateTimeOffset time)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(otherCertificates);
        return _index.Value.Find(certificate, otherCertificates, time);
    }
}
