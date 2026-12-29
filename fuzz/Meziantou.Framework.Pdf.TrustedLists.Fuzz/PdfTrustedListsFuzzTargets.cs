using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml;
using Meziantou.Framework.Fuzzing;
using static Meziantou.Framework.Pdf.TrustedLists.TestTrustedListBuilder;

namespace Meziantou.Framework.Pdf.TrustedLists.Fuzz;

/// <summary>The trusted lists (ETSI TS 119 612) and the checks of their XAdES signatures.</summary>
public static class PdfTrustedListsFuzzTargets
{
    private static readonly DateTimeOffset Time = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    // The signers of the lists, the authority of their services and the certificates it issued, the same for every input of a process
    private static readonly Lazy<(X509Certificate2 Signer, X509Certificate2 EcdsaSigner, X509Certificate2 Authority, X509Certificate2 Certificate, X509Certificate2 TimestampAuthority)> Certificates = new(() =>
    {
        var signer = CreateCertificate("Fuzz list signer", authority: false);
        var authority = CreateCertificate("Fuzz CA", authority: true);
        return (signer, CreateEcdsaCertificate("Fuzz ECDSA list signer", ECCurve.NamedCurves.nistP256), authority, CreateSigner(authority, "Fuzz signer", "0.4.0.194112.1.2"), CreateSigner(authority, "Fuzz time stamp authority", new SignerOptions { IsTimestampAuthority = true }));
    });

    private static readonly string[] Tokens =
    [
        "<", ">", "</", "/>", "=\"", "\"", "xmlns=\"http://uri.etsi.org/02231/v2#\"", "xmlns:ecc=\"http://uri.etsi.org/TrstSvc/SvcInfoExt/eSigDir-1999-93-EC-TrustedList/#\"",
        "xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"", "xmlns:xades=\"http://uri.etsi.org/01903/v1.3.2#\"", "TrustServiceStatusList", "SchemeInformation", "SchemeTerritory",
        "TSLSequenceNumber", "PointersToOtherTSL", "OtherTSLPointer", "TSLLocation", "AdditionalInformation", "OtherInformation", "MimeType", "TrustServiceProviderList",
        "TrustServiceProvider", "TSPServices", "TSPService", "ServiceInformation", "ServiceTypeIdentifier", "ServiceStatus", "StatusStartingTime", "ServiceDigitalIdentity",
        "DigitalId", "X509Certificate", "X509SKI", "X509SubjectName", "ServiceHistory", "ServiceHistoryInstance", "ServiceInformationExtensions", "Extension", "ecc:Qualifications", "ecc:QualificationElement",
        "ecc:Qualifiers", "ecc:Qualifier", "ecc:CriteriaList", "assert=\"all\"", "assert=\"atLeastOne\"", "assert=\"none\"", "ecc:KeyUsage", "ecc:KeyUsageBit", "ecc:PolicySet",
        "ecc:PolicyIdentifier", "xades:Identifier", "ds:Signature", "ds:SignedInfo", "ds:Reference", "URI=\"\"", "URI=\"#signed-properties\"", "Id=\"signed-properties\"",
        "ds:Transform", "ds:DigestValue", "ds:SignatureValue", "ds:KeyInfo", "ds:Object", "xades:SignedProperties", "xades:SigningCertificateV2", "xades:CertDigest",
        "http://uri.etsi.org/TrstSvc/Svctype/CA/QC", "http://uri.etsi.org/TrstSvc/Svctype/CA/PKC", "http://uri.etsi.org/TrstSvc/Svctype/TSA/QTST", "http://uri.etsi.org/TrstSvc/Svctype/Certstatus/OCSP/QC",
        "http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha256", "http://www.w3.org/2007/05/xmldsig-more#sha256-rsa-MGF1", "ds:SignatureMethod", "ds:HMACOutputLength", "http://uri.etsi.org/TrstSvc/TrustedList/Svcstatus/granted", "http://uri.etsi.org/TrstSvc/TrustedList/Svcstatus/withdrawn",
        "http://uri.etsi.org/TrstSvc/TrustedList/SvcInfoExt/QCForESig", "http://uri.etsi.org/TrstSvc/TrustedList/SvcInfoExt/NotQualified", "2026-01-01T00:00:00Z",
        "http://www.w3.org/2000/09/xmldsig#enveloped-signature", "http://www.w3.org/2001/10/xml-exc-c14n#", "<!DOCTYPE", "&#x0;",
    ];

    /// <summary>
    /// The input is a trusted list, read without its signature: the reader throws <see cref="InvalidDataException"/> only,
    /// the list saves to its bytes and reads back to the same services, and the services of a certificate have the
    /// anchors they were found with. The service of a certificate has a type that fits it, and does not depend on the
    /// order of the services.
    /// </summary>
    [FuzzTarget("pdf-trusted-list", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetListSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void TrustedList(ReadOnlySpan<byte> data)
    {
        PdfTrustedList list;
        try
        {
            list = PdfTrustedList.Load(new MemoryStream(data.ToArray()));
        }
        catch (InvalidDataException)
        {
            return;
        }

        FuzzAssert.True(TrustedLists.TrustedListSignature.CheckShape(data.ToArray()) <= TrustedLists.TrustedListSignature.MaxRepeatedNamespaceCharacters, "The namespaces of the list are over the limit");
        foreach (var service in list.Services)
        {
            FuzzAssert.Equal(service.Certificates.Count, service.Certificates.Select(certificate => certificate.GetCertHashString(HashAlgorithmName.SHA256)).Distinct(StringComparer.Ordinal).Count(), "A certificate of a service is repeated");
        }

        using var saved = new MemoryStream();
        list.Save(saved);
        FuzzAssert.True(saved.ToArray().AsSpan().SequenceEqual(data), "A saved list is not the list that was read");
        saved.Position = 0;
        var again = PdfTrustedList.Load(saved);
        FuzzAssert.Equal(list.Services.Count, again.Services.Count, "A saved list has other services");
        FuzzAssert.Equal(list.Pointers.Count, again.Pointers.Count, "A saved list has other pointers");

        var (_, _, _, certificate, timestampAuthority) = Certificates.Value;
        CheckTrustService(list, certificate, "http://uri.etsi.org/TrstSvc/Svctype/CA/QC", "http://uri.etsi.org/TrstSvc/Svctype/TSA");
        CheckTrustService(list, timestampAuthority, "http://uri.etsi.org/TrstSvc/Svctype/TSA/QTST", "http://uri.etsi.org/TrstSvc/Svctype/Certstatus");
        if (list.GetTrustService(certificate, [], Time) is { } status)
        {
            FuzzAssert.True(status.TrustAnchors.Count == 1 && list.Services.Any(service => service.Certificates.Contains(status.TrustAnchors[0]) || service.History.Any(item => item.Certificates.Contains(status.TrustAnchors[0]))), "The anchor of a service is not a certificate of the service");
            FuzzAssert.False(status.IsQualified && !status.IsGranted, "A service that is not granted is qualified");
        }

        foreach (var service in list.Services)
        {
            foreach (var identity in service.Certificates)
            {
                var serviceStatus = service.GetStatus(certificate, Time, identity);
                FuzzAssert.True(serviceStatus is null || ReferenceEquals(serviceStatus.TrustAnchors[0], identity), "The status of a service is not built to its anchor");
            }
        }
    }

    private static void CheckTrustService(PdfTrustedList list, X509Certificate2 certificate, string qualifiedType, string unexpectedType)
    {
        var status = list.GetTrustService(certificate, [], Time);
        FuzzAssert.False(status is { IsQualified: true } && status.ServiceType != qualifiedType, $"The service '{status?.ServiceType}' qualifies the certificate");
        FuzzAssert.False(status is not null && status.ServiceType.StartsWith(unexpectedType, StringComparison.Ordinal), $"The service '{status?.ServiceType}' does not issue such a certificate");

        var reversed = new TrustServiceIndex(list.Services.Reverse()).Find(certificate, [], Time);
        FuzzAssert.Equal(status?.ServiceType, reversed?.ServiceType, "The type of the service depends on the order of the services");
        FuzzAssert.Equal(status?.Status, reversed?.Status, "The status of the service depends on the order of the services");
        FuzzAssert.Equal(status?.IsGranted, reversed?.IsGranted, "The trust depends on the order of the services");
        FuzzAssert.Equal(status?.IsQualified, reversed?.IsQualified, "The qualification depends on the order of the services");

        // One of the services is alone a granted service of the type that qualifies the certificate
        if (status is { IsQualified: true })
        {
            FuzzAssert.True(list.Services.Any(service => new TrustServiceIndex([service]).Find(certificate, [], Time) is { IsGranted: true } single && single.ServiceType == qualifiedType), "No service of the list qualifies the certificate");
        }
    }

    /// <summary>
    /// The input is a signed trusted list: its XAdES signature is checked with the certificates of the signers of the seeds,
    /// the checks throw <see cref="CryptographicException"/> or <see cref="InvalidDataException"/> only, a list that passes
    /// passes again, and the reader without signature reads the same list.
    /// </summary>
    [FuzzTarget("pdf-trusted-list-signature", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetSignedListSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void TrustedListSignature(ReadOnlySpan<byte> data)
    {
        var (signer, ecdsaSigner, _, _, _) = Certificates.Value;
        var bytes = data.ToArray();
        PdfTrustedList list;
        try
        {
            list = PdfTrustedLists.OpenSigned(new MemoryStream(bytes), [signer, ecdsaSigner]);
            var again = PdfTrustedLists.OpenSigned(new MemoryStream(bytes), [signer, ecdsaSigner]);
            FuzzAssert.Equal(list.Services.Count, again.Services.Count, "A list read twice has other services");
        }
        catch (Exception ex) when (ex is CryptographicException or InvalidDataException)
        {
            return;
        }

        var unsigned = PdfTrustedList.Load(new MemoryStream(bytes));
        FuzzAssert.Equal(list.Territory, unsigned.Territory, "The territory of a list depends on its signature check");
        FuzzAssert.Equal(list.Services.Count, unsigned.Services.Count, "The services of a list depend on its signature check");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetListSeeds()
    {
        foreach (var (name, xml) in GetLists())
        {
            yield return (name, Encoding.UTF8.GetBytes(xml));
        }

        // The levels and the attributes that a list can have, and one more
        foreach (var count in new[] { 255, 257 })
        {
            yield return (string.Create(CultureInfo.InvariantCulture, $"levels-{count}"), Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("<a>", count)) + string.Concat(Enumerable.Repeat("</a>", count))));
        }

        yield return ("repeated-namespace", Encoding.UTF8.GetBytes("<a xmlns:n='" + new string('n', 1000) + "'>" + string.Concat(Enumerable.Repeat("<n:b/><b n:c=''/>", 100)) + "</a>"));

        foreach (var count in new[] { 1000, 1001 })
        {
            yield return (string.Create(CultureInfo.InvariantCulture, $"attributes-{count}"), Encoding.UTF8.GetBytes("<a" + string.Concat(Enumerable.Range(0, count).Select(i => string.Create(CultureInfo.InvariantCulture, $" b{i}=''"))) + "/>"));
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSignedListSeeds()
    {
        var (signer, ecdsaSigner, _, _, _) = Certificates.Value;
        foreach (var (name, xml) in GetLists())
        {
            yield return (name, Sign(xml, signer));
        }

        foreach (var hash in new[] { "sha256", "sha384", "sha512" })
        {
            yield return ("ecdsa-" + hash, Sign(CreateList("FR", []), ecdsaSigner, signatureAlgorithm: "http://www.w3.org/2001/04/xmldsig-more#ecdsa-" + hash));
            yield return ("rsa-pss-" + hash, Sign(CreateList("FR", []), signer, signatureAlgorithm: "http://www.w3.org/2007/05/xmldsig-more#" + hash + "-rsa-MGF1"));
        }

        var list = CreateList("FR", []);
        yield return ("extra-reference", Sign(list, signer, extraReference: "#tsl-FR"));
        using var other = CreateCertificate("Other signer", authority: false);
        yield return ("wrong-signing-certificate", Sign(list, signer, signingCertificateDigestOf: other));
        yield return ("other-signer", Sign(list, other));
        yield return ("repeated-certificates", Sign(list, signer, keyInfoCertificates: [signer, other, signer, other]));
        var document = new XmlDocument { PreserveWhitespace = true };
        document.Load(new MemoryStream(Sign(list, signer)));
        var signature = document.GetElementsByTagName("Signature", "http://www.w3.org/2000/09/xmldsig#")[0]!;
        document.DocumentElement!.AppendChild(signature.CloneNode(deep: true));
        using var twoSignatures = new MemoryStream();
        document.Save(twoSignatures);
        yield return ("two-signatures", twoSignatures.ToArray());
    }

    private static IEnumerable<(string Name, string Xml)> GetLists()
    {
        var (_, _, authority, _, _) = Certificates.Value;
        var start = new DateTimeOffset(2025, 6, 1, 0, 0, 0, TimeSpan.Zero);
        yield return ("empty", CreateList("FR", []));
        yield return ("granted", CreateList("FR", [new Service(authority, Granted, start) { AdditionalInformation = [ForeSignatures] }]));
        yield return ("withdrawn", CreateList("FR", [new Service(authority, Withdrawn, start.AddMonths(6)) { History = [(Granted, start)] }]));
        yield return ("history-certificates", CreateList("FR", [new Service(authority, Withdrawn, start.AddYears(2)) { History = [(Granted, start)], HistoryHasCertificates = true }]));
        yield return ("history-key-identifiers", CreateList("FR", [new Service(authority, Withdrawn, start.AddYears(2)) { History = [(Granted, start)] }]));
        yield return ("service-types", CreateList("FR", [new Service(authority, Granted, start, NonQualifiedCa), new Service(authority, Granted, start, QualifiedTsa), new Service(authority, Granted, start), new Service(authority, Granted, start, OcspQc)]));
        yield return ("status-conflict", CreateList("FR", [new Service(authority, Granted, start), new Service(authority, Withdrawn, start)]));
        yield return ("key-usage", CreateList("FR", [new Service(authority, Granted, start) { Qualifiers = [(QcForESeal, null)], NonRepudiation = false }]));
        yield return ("unknown-criterion", CreateList("FR", [new Service(authority, Granted, start) { Qualifiers = [(QcForESig, null)], HasUnknownCriterion = true }]));
        yield return ("qualifiers", CreateList("FR", [new Service(authority, Granted, start) { Qualifiers = [(QcForESeal, "0.4.0.194112.1.3"), (QcWithQscd, null), (QcForESig, "0.4.0.194112.1.2")] }]));
        yield return ("list-of-lists", CreateList("EU", [], [new Pointer("FR", new Uri("https://lists.example.com/fr.xml"), authority), new Pointer("FR", new Uri("https://lists.example.com/fr.pdf"), authority, "application/pdf")]));
    }
}
