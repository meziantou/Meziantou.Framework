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

    // The signer of the lists, the authority of their services and a certificate it issued, the same for every input of a process
    private static readonly Lazy<(X509Certificate2 Signer, X509Certificate2 Authority, X509Certificate2 Certificate)> Certificates = new(() =>
    {
        var signer = CreateCertificate("Fuzz list signer", authority: false);
        var authority = CreateCertificate("Fuzz CA", authority: true);
        return (signer, authority, CreateSigner(authority, "Fuzz signer", "0.4.0.194112.1.2"));
    });

    private static readonly string[] Tokens =
    [
        "<", ">", "</", "/>", "=\"", "\"", "xmlns=\"http://uri.etsi.org/02231/v2#\"", "xmlns:ecc=\"http://uri.etsi.org/TrstSvc/SvcInfoExt/eSigDir-1999-93-EC-TrustedList/#\"",
        "xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"", "xmlns:xades=\"http://uri.etsi.org/01903/v1.3.2#\"", "TrustServiceStatusList", "SchemeInformation", "SchemeTerritory",
        "TSLSequenceNumber", "PointersToOtherTSL", "OtherTSLPointer", "TSLLocation", "AdditionalInformation", "OtherInformation", "MimeType", "TrustServiceProviderList",
        "TrustServiceProvider", "TSPServices", "TSPService", "ServiceInformation", "ServiceTypeIdentifier", "ServiceStatus", "StatusStartingTime", "ServiceDigitalIdentity",
        "DigitalId", "X509Certificate", "ServiceHistory", "ServiceHistoryInstance", "ServiceInformationExtensions", "Extension", "ecc:Qualifications", "ecc:QualificationElement",
        "ecc:Qualifiers", "ecc:Qualifier", "ecc:CriteriaList", "assert=\"all\"", "assert=\"atLeastOne\"", "assert=\"none\"", "ecc:KeyUsage", "ecc:KeyUsageBit", "ecc:PolicySet",
        "ecc:PolicyIdentifier", "xades:Identifier", "ds:Signature", "ds:SignedInfo", "ds:Reference", "URI=\"\"", "URI=\"#signed-properties\"", "Id=\"signed-properties\"",
        "ds:Transform", "ds:DigestValue", "ds:SignatureValue", "ds:KeyInfo", "ds:Object", "xades:SignedProperties", "xades:SigningCertificateV2", "xades:CertDigest",
        "http://uri.etsi.org/TrstSvc/Svctype/CA/QC", "http://uri.etsi.org/TrstSvc/TrustedList/Svcstatus/granted", "http://uri.etsi.org/TrstSvc/TrustedList/Svcstatus/withdrawn",
        "http://uri.etsi.org/TrstSvc/TrustedList/SvcInfoExt/QCForESig", "http://uri.etsi.org/TrstSvc/TrustedList/SvcInfoExt/NotQualified", "2026-01-01T00:00:00Z",
        "http://www.w3.org/2000/09/xmldsig#enveloped-signature", "http://www.w3.org/2001/10/xml-exc-c14n#", "<!DOCTYPE", "&#x0;",
    ];

    /// <summary>
    /// The input is a trusted list, read without its signature: the reader throws <see cref="InvalidDataException"/> only,
    /// the list saves to its bytes and reads back to the same services, and the services of a certificate have the
    /// anchors they were found with.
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

        using var saved = new MemoryStream();
        list.Save(saved);
        FuzzAssert.True(saved.ToArray().AsSpan().SequenceEqual(data), "A saved list is not the list that was read");
        saved.Position = 0;
        var again = PdfTrustedList.Load(saved);
        FuzzAssert.Equal(list.Services.Count, again.Services.Count, "A saved list has other services");
        FuzzAssert.Equal(list.Pointers.Count, again.Pointers.Count, "A saved list has other pointers");

        var (_, _, certificate) = Certificates.Value;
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

    /// <summary>
    /// The input is a signed trusted list: its XAdES signature is checked with the certificate of the signer of the seeds,
    /// the checks throw <see cref="CryptographicException"/> or <see cref="InvalidDataException"/> only, a list that passes
    /// passes again, and the reader without signature reads the same list.
    /// </summary>
    [FuzzTarget("pdf-trusted-list-signature", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetSignedListSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void TrustedListSignature(ReadOnlySpan<byte> data)
    {
        var (signer, _, _) = Certificates.Value;
        var bytes = data.ToArray();
        PdfTrustedList list;
        try
        {
#pragma warning disable IL2026, IL3050 // The fuzz targets are not trimmed
            list = PdfTrustedLists.OpenSigned(new MemoryStream(bytes), [signer]);
            var again = PdfTrustedLists.OpenSigned(new MemoryStream(bytes), [signer]);
#pragma warning restore IL2026, IL3050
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
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSignedListSeeds()
    {
        var (signer, _, _) = Certificates.Value;
        foreach (var (name, xml) in GetLists())
        {
            yield return (name, Sign(xml, signer));
        }

        var list = CreateList("FR", []);
        yield return ("extra-reference", Sign(list, signer, extraReference: "#tsl-FR"));
        using var other = CreateCertificate("Other signer", authority: false);
        yield return ("wrong-signing-certificate", Sign(list, signer, signingCertificateDigestOf: other));
        yield return ("other-signer", Sign(list, other));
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
        var (_, authority, _) = Certificates.Value;
        var start = new DateTimeOffset(2025, 6, 1, 0, 0, 0, TimeSpan.Zero);
        yield return ("empty", CreateList("FR", []));
        yield return ("granted", CreateList("FR", [new Service(authority, Granted, start) { AdditionalInformation = [ForeSignatures] }]));
        yield return ("withdrawn", CreateList("FR", [new Service(authority, Withdrawn, start.AddMonths(6)) { History = [(Granted, start)] }]));
        yield return ("unknown-criterion", CreateList("FR", [new Service(authority, Granted, start) { Qualifiers = [(QcForESig, null)], HasUnknownCriterion = true }]));
        yield return ("qualifiers", CreateList("FR", [new Service(authority, Granted, start) { Qualifiers = [(QcForESeal, "0.4.0.194112.1.3"), (QcWithQscd, null), (QcForESig, "0.4.0.194112.1.2")] }]));
        yield return ("list-of-lists", CreateList("EU", [], [new Pointer("FR", new Uri("https://lists.example.com/fr.xml"), authority), new Pointer("FR", new Uri("https://lists.example.com/fr.pdf"), authority, "application/pdf")]));
    }
}
