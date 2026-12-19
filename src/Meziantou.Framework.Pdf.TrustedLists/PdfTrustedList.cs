using System.Security.Cryptography.X509Certificates;
using Meziantou.Framework.Pdf.Signing;

namespace Meziantou.Framework.Pdf.TrustedLists;

/// <summary>
/// A trusted list (ETSI TS 119 612): the list of the trust services of a territory and their statuses, or the list of
/// trusted lists of the European Union, which points to the lists of the member states. As an
/// <see cref="IPdfTrustServiceProvider"/>, it gives the service that issued a certificate.
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Pdf.TrustedLists.Tests/PdfTrustedListTests.cs" ref:region="PdfTrustedLists_Verify" ref:dedent="true">
/// // The list of a territory, its signature checked with a certificate the list of trusted lists gives for it
/// var trustedList = PdfTrustedLists.OpenSigned(listFile, [listSignerCertificate]);
///
/// // The services of the list are trust anchors: the chain of the signer is built to the authority that issued it
/// var verificationOptions = new PdfSignatureVerificationOptions();
/// verificationOptions.TrustServiceProviders.Add(trustedList);
/// var signature = PdfSignatureVerifier.Verify(signedFile, options: null, verificationOptions).Single();
/// var isQualified = signature.IsValid &amp;&amp; signature.IsTrusted == true &amp;&amp; signature.TrustService?.IsQualified == true;
/// </code>
/// </example>
public sealed class PdfTrustedList : IPdfTrustServiceProvider
{
    private const int MaxChainLength = 8;
    private readonly byte[] _data;

    internal PdfTrustedList(byte[] data, string? territory, int sequenceNumber, string? listType, string? schemeOperatorName, DateTimeOffset? issueDate, DateTimeOffset? nextUpdate, IReadOnlyList<PdfTrustedListPointer> pointers, IReadOnlyList<PdfTrustService> services)
    {
        _data = data;
        Territory = territory;
        SequenceNumber = sequenceNumber;
        ListType = listType;
        SchemeOperatorName = schemeOperatorName;
        IssueDate = issueDate;
        NextUpdate = nextUpdate;
        Pointers = pointers;
        Services = services;
    }

    /// <summary>Gets the territory of the list, such as <c>FR</c>, or <c>EU</c> for the list of trusted lists.</summary>
    public string? Territory { get; }

    /// <summary>Gets the sequence number of the list: it grows with each new list.</summary>
    public int SequenceNumber { get; }

    /// <summary>Gets the type of the list, such as <c>http://uri.etsi.org/TrstSvc/TrustedList/TSLType/EUgeneric</c>.</summary>
    public string? ListType { get; }

    /// <summary>Gets the name of the operator of the list, or <see langword="null"/>.</summary>
    public string? SchemeOperatorName { get; }

    /// <summary>Gets the time the list was issued.</summary>
    public DateTimeOffset? IssueDate { get; }

    /// <summary>Gets the time the next list is issued at the latest: the list is out of date after it.</summary>
    public DateTimeOffset? NextUpdate { get; }

    /// <summary>Gets the pointers to other lists: the lists of the member states, for the list of trusted lists.</summary>
    public IReadOnlyList<PdfTrustedListPointer> Pointers { get; }

    /// <summary>Gets the trust services of the list.</summary>
    public IReadOnlyList<PdfTrustService> Services { get; }

    /// <summary>Reads a list that was saved with <see cref="Save"/>, without checking its signature again.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The list.</returns>
    /// <remarks>Load the lists the application saved itself only: the signature is not checked.</remarks>
    /// <exception cref="InvalidDataException">The stream does not hold a trusted list.</exception>
    public static PdfTrustedList Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return Read(PdfTrustedLists.ReadAll(stream));
    }

    /// <summary>Writes the list as it was read, signature included, so that <see cref="Load"/> reads it back.</summary>
    /// <param name="stream">The stream.</param>
    public void Save(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        stream.Write(_data);
    }

    /// <inheritdoc/>
    public PdfTrustServiceStatus? GetTrustService(X509Certificate2 certificate, IReadOnlyCollection<X509Certificate2> otherCertificates, DateTimeOffset time)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(otherCertificates);
        return FindTrustService(Services, certificate, otherCertificates, time);
    }

    internal byte[] GetData() => _data;

    internal static PdfTrustedList Read(byte[] data) => TrustedListReader.Read(data, TrustedListSignature.Load(data));

    /// <summary>
    /// The status of the service that issued a certificate: the service whose certificate is the certificate, or issued
    /// it, or issued one of the certificates of its chain, the closest one first.
    /// </summary>
    internal static PdfTrustServiceStatus? FindTrustService(IEnumerable<PdfTrustService> services, X509Certificate2 certificate, IReadOnlyCollection<X509Certificate2> otherCertificates, DateTimeOffset time)
    {
        var current = certificate;
        for (var depth = 0; depth < MaxChainLength; depth++)
        {
            foreach (var service in services)
            {
                foreach (var identity in service.AllCertificates)
                {
                    if (identity.RawData.AsSpan().SequenceEqual(current.RawData) || CertificateHelpers.IsIssuedBy(current, identity))
                    {
                        if (service.GetStatus(certificate, time, identity) is { } status)
                            return status;
                    }
                }
            }

            // The issuer of the certificate, among the other certificates
            if (current.SubjectName.RawData.AsSpan().SequenceEqual(current.IssuerName.RawData))
                return null;

            var issuer = otherCertificates.FirstOrDefault(item => !item.RawData.AsSpan().SequenceEqual(current.RawData) && CertificateHelpers.IsIssuedBy(current, item));
            if (issuer is null)
                return null;

            current = issuer;
        }

        return null;
    }
}
