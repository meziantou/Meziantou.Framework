using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;
using System.Xml.Linq;

#pragma warning disable IL2026, IL3050 // SignedXml: the tests and the fuzz targets are not trimmed

namespace Meziantou.Framework.Pdf.TrustedLists;

/// <summary>Builds trusted lists (ETSI TS 119 612) signed with XAdES, for the tests and the fuzz targets.</summary>
internal static class TestTrustedListBuilder
{
    public const string Granted = "http://uri.etsi.org/TrstSvc/TrustedList/Svcstatus/granted";
    public const string Withdrawn = "http://uri.etsi.org/TrstSvc/TrustedList/Svcstatus/withdrawn";
    public const string QualifiedCa = "http://uri.etsi.org/TrstSvc/Svctype/CA/QC";
    public const string NonQualifiedCa = "http://uri.etsi.org/TrstSvc/Svctype/CA/PKC";
    public const string QualifiedTsa = "http://uri.etsi.org/TrstSvc/Svctype/TSA/QTST";
    public const string OcspQc = "http://uri.etsi.org/TrstSvc/Svctype/Certstatus/OCSP/QC";
    public const string QcForESig = "http://uri.etsi.org/TrstSvc/TrustedList/SvcInfoExt/QCForESig";
    public const string QcForESeal = "http://uri.etsi.org/TrstSvc/TrustedList/SvcInfoExt/QCForESeal";
    public const string QcWithQscd = "http://uri.etsi.org/TrstSvc/TrustedList/SvcInfoExt/QCWithQSCD";
    public const string ForeSignatures = "http://uri.etsi.org/TrstSvc/TrustedList/SvcInfoExt/ForeSignatures";
    public const string TslMimeType = "application/vnd.etsi.tsl+xml";

    private static readonly XNamespace Tsl = "http://uri.etsi.org/02231/v2#";
    private static readonly XNamespace AdditionalTypes = "http://uri.etsi.org/02231/v2/additionaltypes#";
    private static readonly XNamespace Ecc = "http://uri.etsi.org/TrstSvc/SvcInfoExt/eSigDir-1999-93-EC-TrustedList/#";
    private static readonly XNamespace Xades = "http://uri.etsi.org/01903/v1.3.2#";

    /// <summary>Creates a certificate authority or a list signer, self-signed, with its private key.</summary>
    public static X509Certificate2 CreateCertificate(string name, bool authority, DateTimeOffset? notBefore = null, byte[]? keyIdentifier = null)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=" + name + ", C=FR", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (authority)
        {
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, 0, critical: true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, critical: true));
        }

        if (keyIdentifier is not null)
        {
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(keyIdentifier, critical: false));
        }

        var start = notBefore ?? DateTimeOffset.UtcNow.AddDays(-30);
        return request.CreateSelfSigned(start, start.AddYears(3));
    }

    /// <summary>Creates the certificate of a list signer with an elliptic curve key.</summary>
    public static X509Certificate2 CreateEcdsaCertificate(string name, ECCurve curve)
    {
        using var key = ECDsa.Create(curve);
        var request = new CertificateRequest("CN=" + name + ", C=FR", key, HashAlgorithmName.SHA256);
        var start = DateTimeOffset.UtcNow.AddDays(-30);
        return request.CreateSelfSigned(start, start.AddYears(3));
    }

    /// <summary>Creates a signer certificate issued by an authority, with its private key and the policies given.</summary>
    public static X509Certificate2 CreateSigner(X509Certificate2 authority, string name, params string[] policies) => CreateSigner(authority, name, new SignerOptions(), policies);

    /// <summary>The content of the certificate of a signer.</summary>
    public sealed record SignerOptions
    {
        /// <summary>Gets the key usages; <see langword="null"/> for a certificate without the extension.</summary>
        public X509KeyUsageFlags? KeyUsages { get; init; } = X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation;

        /// <summary>Gets a value indicating whether the certificate is the one of a time stamp authority.</summary>
        public bool IsTimestampAuthority { get; init; }

        /// <summary>Gets the time the certificate was issued; yesterday by default.</summary>
        public DateTimeOffset? NotBefore { get; init; }
    }

    /// <summary>Creates a certificate issued by an authority, with its private key and the policies given.</summary>
    public static X509Certificate2 CreateSigner(X509Certificate2 authority, string name, SignerOptions options, params string[] policies)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=" + name + ", C=FR", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (options.KeyUsages is { } usages)
        {
            request.CertificateExtensions.Add(new X509KeyUsageExtension(usages, critical: true));
        }

        if (options.IsTimestampAuthority)
        {
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.8")], critical: true));
        }

        if (policies.Length > 0)
        {
            var writer = new System.Formats.Asn1.AsnWriter(System.Formats.Asn1.AsnEncodingRules.DER);
            using (writer.PushSequence())
            {
                foreach (var policy in policies)
                {
                    using (writer.PushSequence())
                    {
                        writer.WriteObjectIdentifier(policy);
                    }
                }
            }

            request.CertificateExtensions.Add(new X509Extension("2.5.29.32", writer.Encode(), critical: false));
        }

        var now = DateTimeOffset.UtcNow;
        var issuedAt = options.NotBefore ?? now.AddDays(-1);
        var notBefore = issuedAt < new DateTimeOffset(authority.NotBefore) ? new DateTimeOffset(authority.NotBefore) : issuedAt;
        var notAfter = now.AddYears(1) > new DateTimeOffset(authority.NotAfter) ? new DateTimeOffset(authority.NotAfter) : now.AddYears(1);
        using var certificate = request.Create(authority, notBefore, notAfter, [5, 6, 7]);
        return certificate.CopyWithPrivateKey(key);
    }

    /// <summary>A service of a list: its authority, its current status and the previous ones.</summary>
    public sealed record Service(X509Certificate2 Certificate, string Status, DateTimeOffset StatusStartingTime, string Type = QualifiedCa)
    {
        public IReadOnlyList<(string Status, DateTimeOffset StatusStartingTime)> History { get; init; } = [];

        /// <summary>Gets the certificate that identified the service in its history; <see cref="Certificate"/> by default.</summary>
        public X509Certificate2? HistoryCertificate { get; init; }

        /// <summary>
        /// Gets a value indicating whether the history has certificates. By default, it has the identifier of the key and the
        /// name of the service, as ETSI TS 119 612 (5.6.3) requires; some lists have the certificate.
        /// </summary>
        public bool HistoryHasCertificates { get; init; }

        /// <summary>Gets the value of the <c>nonRepudiation</c> bit the qualifiers without policy apply to.</summary>
        public bool NonRepudiation { get; init; } = true;

        /// <summary>Gets a criterion the library does not evaluate, added to the criteria of the qualifiers.</summary>
        public bool HasUnknownCriterion { get; init; }

        public IReadOnlyList<string> AdditionalInformation { get; init; } = [];

        /// <summary>Gets the qualifiers of the service, and the policy of the certificates they apply to (<see langword="null"/> for all).</summary>
        public IReadOnlyList<(string Qualifier, string? Policy)> Qualifiers { get; init; } = [];
    }

    /// <summary>A pointer of the list of trusted lists to the list of a territory.</summary>
    public sealed record Pointer(string Territory, Uri Location, X509Certificate2 Certificate, string MimeType = TslMimeType);

    /// <summary>Creates the XML of a list.</summary>
    /// <param name="territory">The territory of the list.</param>
    /// <param name="services">The services of the list.</param>
    /// <param name="pointers">The pointers to other lists.</param>
    /// <param name="sequenceNumber">The sequence number of the list.</param>
    /// <param name="nextUpdate">The next update of the list; in six months by default.</param>
    public static string CreateList(string territory, IEnumerable<Service> services, IEnumerable<Pointer>? pointers = null, int sequenceNumber = 1, DateTimeOffset? nextUpdate = null)
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var scheme = new XElement(Tsl + "SchemeInformation",
            new XElement(Tsl + "TSLVersionIdentifier", 5),
            new XElement(Tsl + "TSLSequenceNumber", sequenceNumber),
            new XElement(Tsl + "TSLType", territory == "EU" ? "http://uri.etsi.org/TrstSvc/TrustedList/TSLType/EUlistofthelists" : "http://uri.etsi.org/TrstSvc/TrustedList/TSLType/EUgeneric"),
            new XElement(Tsl + "SchemeOperatorName", new XElement(Tsl + "Name", new XAttribute(XNamespace.Xml + "lang", "en"), "Test supervisory body " + territory)),
            new XElement(Tsl + "SchemeTerritory", territory),
            new XElement(Tsl + "ListIssueDateTime", XmlConvert.ToString(now)));
        if (pointers is not null)
        {
            scheme.Add(new XElement(Tsl + "PointersToOtherTSL", pointers.Select(pointer => new XElement(Tsl + "OtherTSLPointer",
                new XElement(Tsl + "ServiceDigitalIdentities", new XElement(Tsl + "ServiceDigitalIdentity", Identity(pointer.Certificate))),
                new XElement(Tsl + "TSLLocation", pointer.Location.AbsoluteUri),
                new XElement(Tsl + "AdditionalInformation",
                    new XElement(Tsl + "OtherInformation", new XElement(Tsl + "TSLType", "http://uri.etsi.org/TrstSvc/TrustedList/TSLType/EUgeneric")),
                    new XElement(Tsl + "OtherInformation", new XElement(Tsl + "SchemeTerritory", pointer.Territory)),
                    new XElement(Tsl + "OtherInformation", new XElement(AdditionalTypes + "MimeType", pointer.MimeType)))))));
        }

        scheme.Add(new XElement(Tsl + "NextUpdate", new XElement(Tsl + "dateTime", XmlConvert.ToString(nextUpdate ?? DateTimeOffset.UtcNow.AddMonths(6)))));
        var root = new XElement(Tsl + "TrustServiceStatusList",
            new XAttribute("Id", "tsl-" + territory),
            new XAttribute("TSLTag", "http://uri.etsi.org/19612/TSLTag"),
            new XAttribute(XNamespace.Xmlns + "tsl", Tsl),
            scheme);
        var list = services.ToList();
        if (list.Count > 0)
        {
            root.Add(new XElement(Tsl + "TrustServiceProviderList", new XElement(Tsl + "TrustServiceProvider",
                new XElement(Tsl + "TSPInformation", new XElement(Tsl + "TSPName", new XElement(Tsl + "Name", new XAttribute(XNamespace.Xml + "lang", "en"), "Test provider " + territory))),
                new XElement(Tsl + "TSPServices", list.Select(service => new XElement(Tsl + "TSPService",
                    ServiceInformation(Tsl + "ServiceInformation", service, [Identity(service.Certificate)], service.Status, service.StatusStartingTime),
                    service.History.Count == 0 ? null : new XElement(Tsl + "ServiceHistory", service.History.Select(item => ServiceInformation(Tsl + "ServiceHistoryInstance", service, HistoryIdentity(service), item.Status, item.StatusStartingTime)))))))));
        }

        return new XDocument(new XDeclaration("1.0", "UTF-8", null), root).ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>Signs a list with an enveloped XAdES signature: the document and the signed properties, with the signing certificate property.</summary>
    /// <param name="xml">The list.</param>
    /// <param name="certificate">The certificate of the signer, with its private key.</param>
    /// <param name="signingCertificateDigestOf">The certificate whose digest the signing certificate property has; the signer by default.</param>
    /// <param name="extraReference">The URI of a third reference, or <see langword="null"/>.</param>
    /// <param name="keyInfoCertificates">Other certificates of the key information, before the certificate of the signer.</param>
    /// <param name="signatureAlgorithm">The ECDSA or RSASSA-PSS algorithm of the signature; RSA PKCS #1 v1.5 with SHA-256 by default.</param>
    public static byte[] Sign(string xml, X509Certificate2 certificate, X509Certificate2? signingCertificateDigestOf = null, string? extraReference = null, IEnumerable<X509Certificate2>? keyInfoCertificates = null, string? signatureAlgorithm = null)
    {
        var document = new XmlDocument { PreserveWhitespace = true };
        document.LoadXml(xml);
        // SignedXml does not sign with ECDSA and RSASSA-PSS: another key signs the list, then the value is replaced
        using var key = signatureAlgorithm is null ? certificate.GetRSAPrivateKey()! : RSA.Create(2048);
        var holder = new XmlDocument { PreserveWhitespace = true };
        var signedXml = new XadesSignedXml(document, holder) { SigningKey = key };
        signedXml.Signature.Id = "signature";
        signedXml.SignedInfo!.SignatureMethod = SignedXml.XmlDsigRSASHA256Url;
        signedXml.SignedInfo.CanonicalizationMethod = SignedXml.XmlDsigExcC14NTransformUrl;

        var documentReference = new Reference("") { DigestMethod = SignedXml.XmlDsigSHA256Url };
        documentReference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
        documentReference.AddTransform(new XmlDsigExcC14NTransform());
        signedXml.AddReference(documentReference);

        // XAdES: the signed properties, with the digest of the signing certificate (ETSI EN 319 132-1, 5.2.2)
        var digest = Convert.ToBase64String(SHA256.HashData((signingCertificateDigestOf ?? certificate).RawData));
        holder.LoadXml(
            $"""<xades:QualifyingProperties xmlns:xades="{Xades.NamespaceName}" xmlns:ds="http://www.w3.org/2000/09/xmldsig#" Target="#signature"><xades:SignedProperties Id="signed-properties"><xades:SignedSignatureProperties><xades:SigningTime>2026-01-01T00:00:00Z</xades:SigningTime><xades:SigningCertificateV2><xades:Cert><xades:CertDigest><ds:DigestMethod Algorithm="http://www.w3.org/2001/04/xmlenc#sha256"/><ds:DigestValue>{digest}</ds:DigestValue></xades:CertDigest></xades:Cert></xades:SigningCertificateV2></xades:SignedSignatureProperties></xades:SignedProperties></xades:QualifyingProperties>""");
        signedXml.AddObject(new DataObject { Data = holder.ChildNodes });
        var propertiesReference = new Reference("#signed-properties") { DigestMethod = SignedXml.XmlDsigSHA256Url, Type = "http://uri.etsi.org/01903#SignedProperties" };
        propertiesReference.AddTransform(new XmlDsigExcC14NTransform());
        signedXml.AddReference(propertiesReference);

        if (extraReference is not null)
        {
            var reference = new Reference(extraReference) { DigestMethod = SignedXml.XmlDsigSHA256Url };
            reference.AddTransform(new XmlDsigExcC14NTransform());
            signedXml.AddReference(reference);
        }

        var keyInfo = new KeyInfo();
        var data = new KeyInfoX509Data();
        foreach (var other in keyInfoCertificates ?? [])
        {
            data.AddCertificate(other);
        }

        data.AddCertificate(certificate);
        keyInfo.AddClause(data);
        signedXml.KeyInfo = keyInfo;
        signedXml.ComputeSignature();
        document.DocumentElement!.AppendChild(document.ImportNode(signedXml.GetXml(), deep: true));
        if (signatureAlgorithm is not null)
        {
            ReplaceSignature(document, certificate, signatureAlgorithm);
        }

        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false) }))
        {
            document.Save(writer);
        }

        return stream.ToArray();
    }

    private static void ReplaceSignature(XmlDocument document, X509Certificate2 certificate, string signatureAlgorithm)
    {
        var namespaces = new XmlNamespaceManager(document.NameTable);
        namespaces.AddNamespace("ds", "http://www.w3.org/2000/09/xmldsig#");
        var signature = document.DocumentElement!.SelectSingleNode("ds:Signature", namespaces)!;
        ((XmlElement)signature.SelectSingleNode("ds:SignedInfo/ds:SignatureMethod", namespaces)!).SetAttribute("Algorithm", signatureAlgorithm);

        // The exclusive canonicalization does not depend on the document that holds the signed information
        var signedInfo = new XmlDocument { PreserveWhitespace = true };
        signedInfo.AppendChild(signedInfo.ImportNode(signature.SelectSingleNode("ds:SignedInfo", namespaces)!, deep: true));
        var transform = new XmlDsigExcC14NTransform();
        transform.LoadInput(signedInfo);
        using var canonical = (Stream)transform.GetOutput(typeof(Stream));
        var hash = signatureAlgorithm.Contains("sha512", StringComparison.Ordinal) ? HashAlgorithmName.SHA512 : signatureAlgorithm.Contains("sha384", StringComparison.Ordinal) ? HashAlgorithmName.SHA384 : HashAlgorithmName.SHA256;
        using var ecdsa = certificate.GetECDsaPrivateKey();
        using var rsa = certificate.GetRSAPrivateKey();
        var value = ecdsa?.SignData(canonical, hash) ?? rsa!.SignData(canonical, hash, RSASignaturePadding.Pss);
        signature.SelectSingleNode("ds:SignatureValue", namespaces)!.InnerText = Convert.ToBase64String(value);
    }

    /// <summary>Finds the signed properties in the object of the signature, which is not in the document before the signature is computed.</summary>
    private sealed class XadesSignedXml(XmlDocument document, XmlDocument properties) : SignedXml(document)
    {
        public override XmlElement? GetIdElement(XmlDocument? document, string idValue)
        {
            if (properties.SelectSingleNode("//*[@Id='" + idValue + "']") is XmlElement element)
                return element;

            return base.GetIdElement(document, idValue);
        }
    }

    private static XElement Identity(X509Certificate2 certificate) => new(Tsl + "DigitalId", new XElement(Tsl + "X509Certificate", Convert.ToBase64String(certificate.RawData)));

    private static IEnumerable<XElement> HistoryIdentity(Service service)
    {
        var certificate = service.HistoryCertificate ?? service.Certificate;
        if (service.HistoryHasCertificates)
            return [Identity(certificate)];

        var keyIdentifier = certificate.Extensions.OfType<X509SubjectKeyIdentifierExtension>().FirstOrDefault() ?? new X509SubjectKeyIdentifierExtension(certificate.PublicKey, critical: false);
        return
        [
            new(Tsl + "DigitalId", new XElement(Tsl + "X509SKI", Convert.ToBase64String(keyIdentifier.SubjectKeyIdentifierBytes.Span))),
            new(Tsl + "DigitalId", new XElement(Tsl + "X509SubjectName", certificate.Subject)),
        ];
    }

    private static XElement ServiceInformation(XName name, Service service, IEnumerable<XElement> identity, string status, DateTimeOffset start)
    {
        var extensions = new XElement(Tsl + "ServiceInformationExtensions");
        foreach (var information in service.AdditionalInformation)
        {
            extensions.Add(new XElement(Tsl + "Extension", new XAttribute("Critical", "false"), new XElement(Tsl + "AdditionalServiceInformation", new XElement(Tsl + "URI", information))));
        }

        if (service.Qualifiers.Count > 0)
        {
            extensions.Add(new XElement(Tsl + "Extension", new XAttribute("Critical", "true"), new XElement(Ecc + "Qualifications",
                service.Qualifiers.Select(item => new XElement(Ecc + "QualificationElement",
                    new XElement(Ecc + "Qualifiers", new XElement(Ecc + "Qualifier", new XAttribute("uri", item.Qualifier))),
                    new XElement(Ecc + "CriteriaList", new XAttribute("assert", "all"),
                        item.Policy is null
                            ? new XElement(Ecc + "KeyUsage", new XElement(Ecc + "KeyUsageBit", new XAttribute("name", "nonRepudiation"), service.NonRepudiation ? "true" : "false"))
                            : new XElement(Ecc + "PolicySet", new XElement(Ecc + "PolicyIdentifier", new XElement(Xades + "Identifier", item.Policy))),
                        service.HasUnknownCriterion ? new XElement(Ecc + "CertSubjectDNAttribute", new XElement(Ecc + "AttributeOID", "2.5.4.10")) : null))))));
        }

        return new XElement(name,
            new XElement(Tsl + "ServiceTypeIdentifier", service.Type),
            new XElement(Tsl + "ServiceName", new XElement(Tsl + "Name", new XAttribute(XNamespace.Xml + "lang", "en"), "Test service " + service.Certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false))),
            new XElement(Tsl + "ServiceDigitalIdentity", identity),
            new XElement(Tsl + "ServiceStatus", status),
            new XElement(Tsl + "StatusStartingTime", XmlConvert.ToString(start)),
            extensions.HasElements ? extensions : null);
    }
}
