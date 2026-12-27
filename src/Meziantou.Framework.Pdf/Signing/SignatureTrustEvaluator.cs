using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// Builds the certificate chains of the signatures of a document to the trust anchors of the options, and checks the
/// revocation of their certificates with the OCSP responses (RFC 6960) and the revocation lists (RFC 5280) the document
/// embeds, offline unless the options ask for the online checks of the system.
/// </summary>
internal sealed class SignatureTrustEvaluator : IDisposable
{
    private const string ServerAuthenticationOid = "1.3.6.1.5.5.7.3.1";
    private const string ClientAuthenticationOid = "1.3.6.1.5.5.7.3.2";
    private const string TimestampingOid = "1.3.6.1.5.5.7.3.8";
    private const string OcspSigningOid = "1.3.6.1.5.5.7.3.9";
    private const string TimestampAuthorityServiceType = "http://uri.etsi.org/TrstSvc/Svctype/TSA";

    private readonly PdfSignatureVerificationOptions _options;
    private readonly List<X509Certificate2> _certificates = [];
    private readonly List<X509Certificate2> _ownedCertificates = [];
    private readonly List<CertificateRevocationListData> _crls = [];
    private readonly List<OcspResponseData> _ocsps = [];

    // The signatures of the revocation data, checked once: by the revocation data and the digest of the issuer
    private readonly Dictionary<(CertificateRevocationListData Crl, string Issuer), bool> _signedCrls = [];
    private readonly Dictionary<(OcspResponseData Ocsp, string Issuer), bool> _authorizedResponses = [];

    public SignatureTrustEvaluator(PdfSignatureVerificationOptions options, PdfValidationData storeData)
    {
        _options = options;
        _certificates.AddRange(options.ExtraCertificates);
        _certificates.AddRange(storeData.Certificates);
        _ownedCertificates.AddRange(storeData.Certificates);
        AddRevocationData(storeData.CertificateRevocationLists, storeData.OcspResponses, _crls, _ocsps);
        AddResponderCertificates(_ocsps, _certificates);
    }

    public void Dispose()
    {
        foreach (var certificate in _ownedCertificates)
        {
            certificate.Dispose();
        }
    }

    public void Evaluate(PdfSignatureInfo info)
    {
        // The evidence of the signature: its certificates, and the revocation data of its adbe-revocationInfoArchival attribute
        var crls = new List<CertificateRevocationListData>(_crls);
        var ocsps = new List<OcspResponseData>(_ocsps);
        AddRevocationData(info.EmbeddedCertificateRevocationLists, info.EmbeddedOcspResponses, crls, ocsps);
        var certificates = new List<X509Certificate2>(_certificates);
        certificates.AddRange(info.Certificates);
        certificates.AddRange(info.TimestampCertificates);
        AddResponderCertificates(ocsps.Skip(_ocsps.Count), certificates);

        var evidence = new Evidence(certificates, crls, ocsps);
        if (info.TimestampCertificate is { } timestampCertificate && info.TimestampTime is { } timestampTime && !info.IsDocumentTimestamp)
        {
            var (_, isTrusted, _, _) = Check(timestampCertificate, timestampTime, evidence, isTimestampAuthority: true);
            info.IsTimestampTrusted = isTrusted;
        }

        // A time proven by a valid time stamp of a trusted authority; the time of a document time stamp is the time of its own token
        DateTimeOffset? provenTime = info.IsDocumentTimestamp
            ? (info.IsSignatureValid ? info.TimestampTime : null)
            : (info.IsTimestampValid == true && info.IsTimestampTrusted == true ? info.TimestampTime : null);
        var validationTime = provenTime ?? _options.VerificationTime ?? DateTimeOffset.UtcNow;
        info.ValidationTime = validationTime;
        if (info.Certificate is not { } signer)
        {
            info.IsTrusted = false;
            return;
        }

        var (status, trusted, revocation, trustService) = Check(signer, validationTime, evidence, isTimestampAuthority: info.IsDocumentTimestamp);

        // The certificate of a time stamp authority has the time stamping purpose: its tokens are not valid otherwise
        if (!info.IsDocumentTimestamp && !CanSignDocuments(signer))
        {
            status |= X509ChainStatusFlags.NotValidForUsage;
            trusted = false;
        }

        info.TrustService = trustService;
        info.ChainStatus = status;
        info.RevocationStatus = revocation;
        info.IsTrusted = trusted;
    }

    /// <summary>The status of the chain of a certificate, whether it is trusted, the revocation status of its certificates, and the trust service that issued it.</summary>
    private (X509ChainStatusFlags Status, bool IsTrusted, PdfRevocationStatus Revocation, PdfTrustServiceStatus? TrustService) Check(X509Certificate2 certificate, DateTimeOffset time, Evidence evidence, bool isTimestampAuthority)
    {
        var trustService = GetTrustService(certificate, time, evidence, isTimestampAuthority);
        var anchors = trustService is { IsGranted: true } ? trustService.TrustAnchors : [];
        using var chain = CreateChain(time, evidence.Certificates, anchors, X509RevocationMode.NoCheck);
        if (!TryBuild(chain, certificate, out var built))
            return (X509ChainStatusFlags.PartialChain, false, PdfRevocationStatus.Unknown, trustService);

        var status = X509ChainStatusFlags.NoError;
        foreach (var item in chain.ChainStatus)
        {
            status |= item.Status;
        }

        var elements = chain.ChainElements.Select(element => element.Certificate).ToList();
        var statuses = new PdfRevocationStatus[elements.Count];
        var needsOnlineCheck = false;
        for (var i = 0; i < elements.Count; i++)
        {
            // A root, or a trust anchor of a trust service: its trust is not checked with revocation data
            if (IsSelfIssued(elements[i]) || (i == elements.Count - 1 && anchors.Any(anchor => anchor.RawData.AsSpan().SequenceEqual(elements[i].RawData))))
            {
                statuses[i] = PdfRevocationStatus.Good;
                continue;
            }

            statuses[i] = i + 1 < elements.Count ? GetRevocationStatus(elements[i], elements[i + 1], time, evidence) : PdfRevocationStatus.Unknown;
            needsOnlineCheck |= statuses[i] == PdfRevocationStatus.Unknown;
        }

        if (needsOnlineCheck && _options.CheckRevocationOnline)
        {
            CheckOnline(certificate, time, evidence, anchors, statuses);
        }

        var revocation = statuses.Contains(PdfRevocationStatus.Revoked) ? PdfRevocationStatus.Revoked
            : statuses.Length > 0 && statuses.All(item => item == PdfRevocationStatus.Good) ? PdfRevocationStatus.Good
            : PdfRevocationStatus.Unknown;
        return (status, built && status == X509ChainStatusFlags.NoError && revocation != PdfRevocationStatus.Revoked, revocation, trustService);
    }

    /// <summary>
    /// Builds a chain; <see langword="false"/> when the system cannot build one, not even a partial one: the certificate of
    /// a signature can have content that the system does not read, which must not stop the verification of the others.
    /// </summary>
    private static bool TryBuild(X509Chain chain, X509Certificate2 certificate, out bool isValid)
    {
        try
        {
            isValid = chain.Build(certificate);
            return true;
        }
        catch (CryptographicException)
        {
            isValid = false;
            return false;
        }
    }

    /// <summary>The revocation status of the certificates the evidence of the document does not cover, as the online checks of the system give it.</summary>
    private void CheckOnline(X509Certificate2 certificate, DateTimeOffset time, Evidence evidence, IReadOnlyList<X509Certificate2> anchors, PdfRevocationStatus[] statuses)
    {
        using var chain = CreateChain(time, evidence.Certificates, anchors, X509RevocationMode.Online);
        if (!TryBuild(chain, certificate, out _))
            return;

        for (var i = 0; i < Math.Min(chain.ChainElements.Count, statuses.Length); i++)
        {
            if (statuses[i] != PdfRevocationStatus.Unknown)
                continue;

            var flags = X509ChainStatusFlags.NoError;
            foreach (var item in chain.ChainElements[i].ChainElementStatus)
            {
                flags |= item.Status;
            }

            statuses[i] = flags.HasFlag(X509ChainStatusFlags.Revoked) ? PdfRevocationStatus.Revoked
                : (flags.HasFlag(X509ChainStatusFlags.RevocationStatusUnknown) || flags.HasFlag(X509ChainStatusFlags.OfflineRevocation)) ? PdfRevocationStatus.Unknown
                : PdfRevocationStatus.Good;
        }
    }

    /// <summary>
    /// The trust service of a certificate: the one the first provider of the options that knows it gives, when a valid
    /// certification path (signatures, validity at the time, basic constraints of the authorities) leads from the
    /// certificate to an anchor of the service. A provider finds the service by names and signatures only, and does not
    /// know what the certificate signed: a time stamp authority is not a trust service for the signature of a person
    /// (ETSI TS 119 612, 5.5.1.1).
    /// </summary>
    private PdfTrustServiceStatus? GetTrustService(X509Certificate2 certificate, DateTimeOffset time, Evidence evidence, bool isTimestampAuthority)
    {
        foreach (var provider in _options.TrustServiceProviders)
        {
            if (provider.GetTrustService(certificate, evidence.Certificates, time) is { } status && (isTimestampAuthority || !IsTimestampAuthorityService(status.ServiceType)) && IsIssuedThrough(certificate, time, evidence, status.TrustAnchors))
                return status;
        }

        return null;
    }

    private static bool IsTimestampAuthorityService(string type)
        => type == TimestampAuthorityServiceType || type.StartsWith(TimestampAuthorityServiceType + "/", StringComparison.Ordinal);

    /// <summary>Whether the chain of a certificate is built to one of the anchors, without error at the time.</summary>
    private static bool IsIssuedThrough(X509Certificate2 certificate, DateTimeOffset time, Evidence evidence, IReadOnlyList<X509Certificate2> anchors)
    {
        if (anchors.Count == 0)
            return false;

        using var chain = new X509Chain();
        var policy = chain.ChainPolicy;
        policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        foreach (var anchor in anchors)
        {
            policy.CustomTrustStore.Add(anchor);
        }

        foreach (var item in evidence.Certificates)
        {
            policy.ExtraStore.Add(item);
        }

        policy.RevocationMode = X509RevocationMode.NoCheck;
        policy.DisableCertificateDownloads = true;
        policy.VerificationTime = time.UtcDateTime;
        policy.VerificationTimeIgnored = false;
        if (!TryBuild(chain, certificate, out var isValid) || !isValid)
            return false;

        var last = chain.ChainElements[^1].Certificate;
        return anchors.Any(anchor => anchor.RawData.AsSpan().SequenceEqual(last.RawData));
    }

    private X509Chain CreateChain(DateTimeOffset time, List<X509Certificate2> certificates, IReadOnlyList<X509Certificate2> anchors, X509RevocationMode revocationMode)
    {
        var chain = new X509Chain();
        var policy = chain.ChainPolicy;
        policy.TrustMode = _options.TrustMode;
        if (_options.TrustMode == X509ChainTrustMode.CustomRootTrust)
        {
            policy.CustomTrustStore.AddRange(_options.TrustedRoots);
            foreach (var anchor in anchors)
            {
                policy.CustomTrustStore.Add(anchor);
            }
        }
        else
        {
            foreach (var anchor in anchors)
            {
                policy.ExtraStore.Add(anchor);
            }
        }

        foreach (var certificate in certificates)
        {
            policy.ExtraStore.Add(certificate);
        }

        policy.RevocationMode = revocationMode;
        policy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
        policy.DisableCertificateDownloads = !_options.CheckRevocationOnline;
        policy.VerificationTime = time.UtcDateTime;
        policy.VerificationTimeIgnored = false;
        return chain;
    }

    /// <summary>
    /// The revocation status of a certificate at a time from the evidence: revoked when an OCSP response of an authorized
    /// responder or a revocation list of its issuer revokes it at or before the time, good when one covers the time
    /// without revoking it (a response or a list issued after the time, or whose next update is after it).
    /// </summary>
    private PdfRevocationStatus GetRevocationStatus(X509Certificate2 certificate, X509Certificate2 issuer, DateTimeOffset time, Evidence evidence)
    {
        var isGood = false;
        var serialNumber = certificate.SerialNumberBytes;
        var issuerDigest = Convert.ToHexString(SHA256.HashData(issuer.RawDataMemory.Span));
        foreach (var ocsp in evidence.OcspResponses)
        {
            foreach (var response in ocsp.Responses)
            {
                if (!response.SerialNumber.AsSpan().SequenceEqual(serialNumber.Span) || response.GetStatus(time) is var status && status == PdfRevocationStatus.Unknown || !response.IdentifiesIssuer(issuer) || !IsAuthorized(ocsp, issuer, issuerDigest, evidence))
                    continue;

                if (status == PdfRevocationStatus.Revoked)
                    return PdfRevocationStatus.Revoked;

                isGood = true;
            }
        }

        foreach (var crl in evidence.CertificateRevocationLists)
        {
            if (!crl.Issuer.AsSpan().SequenceEqual(certificate.IssuerName.RawData) || crl.GetStatus(serialNumber.Span, time) is var status && status == PdfRevocationStatus.Unknown || !IsSignedBy(crl, issuer, issuerDigest))
                continue;

            if (status == PdfRevocationStatus.Revoked)
                return PdfRevocationStatus.Revoked;

            isGood = true;
        }

        return isGood ? PdfRevocationStatus.Good : PdfRevocationStatus.Unknown;
    }

    /// <summary>Whether the key of the issuer signed a revocation list, checked once for all the certificates and the signatures.</summary>
    private bool IsSignedBy(CertificateRevocationListData crl, X509Certificate2 issuer, string issuerDigest)
    {
        if (!_signedCrls.TryGetValue((crl, issuerDigest), out var result))
        {
            result = crl.IsSignedBy(issuer);
            _signedCrls.Add((crl, issuerDigest), result);
        }

        return result;
    }

    /// <summary>
    /// Whether the signature of an OCSP response is valid, and its responder is the issuer of the certificate or a
    /// responder the issuer delegated: a certificate of the issuer with the <c>id-kp-OCSPSigning</c> extended key usage,
    /// valid when the response was produced (RFC 6960, 4.2.2.2). The answer does not depend on the single response: it is
    /// kept for the others, and the one of the certificates of the document for the other signatures.
    /// </summary>
    private bool IsAuthorized(OcspResponseData ocsp, X509Certificate2 issuer, string issuerDigest, Evidence evidence)
    {
        if (!_authorizedResponses.TryGetValue((ocsp, issuerDigest), out var result))
        {
            result = _certificates.Append(issuer).Any(candidate => IsAuthorized(ocsp, issuer, candidate));
            _authorizedResponses.Add((ocsp, issuerDigest), result);
        }

        if (result)
            return true;

        if (!evidence.AuthorizedResponses.TryGetValue((ocsp, issuerDigest), out result))
        {
            result = evidence.Certificates.Skip(_certificates.Count).Any(candidate => IsAuthorized(ocsp, issuer, candidate));
            evidence.AuthorizedResponses.Add((ocsp, issuerDigest), result);
        }

        return result;
    }

    private static bool IsAuthorized(OcspResponseData ocsp, X509Certificate2 issuer, X509Certificate2 candidate)
    {
        // The names, the usage and the validity first: checking a signature costs much more
        var identifiesResponder = ocsp.ResponderName is { } name
            ? name.AsSpan().SequenceEqual(candidate.SubjectName.RawData)
            : ocsp.ResponderKeyHash.AsSpan().SequenceEqual(RevocationReader.GetKeyHash(candidate));
        if (!identifiesResponder)
            return false;

        var isIssuer = candidate.SubjectName.RawData.AsSpan().SequenceEqual(issuer.SubjectName.RawData) && candidate.PublicKey.EncodedKeyValue.RawData.AsSpan().SequenceEqual(issuer.PublicKey.EncodedKeyValue.RawData);
        if (!isIssuer)
        {
            var isDelegated = candidate.IssuerName.RawData.AsSpan().SequenceEqual(issuer.SubjectName.RawData)
                && candidate.NotBefore.ToUniversalTime() <= ocsp.ProducedAt.UtcDateTime && ocsp.ProducedAt.UtcDateTime <= candidate.NotAfter.ToUniversalTime()
                && HasOcspSigningUsage(candidate);
            if (!isDelegated)
                return false;
        }

        return X509Signature.Verify(ocsp.SignatureAlgorithm, ocsp.SignatureParameters, candidate, ocsp.SignedData.Span, ocsp.Signature)
            && (isIssuer || X509Signature.IsSignedBy(candidate, issuer));
    }

    /// <summary>
    /// Whether the usages of a certificate allow the signature of a document (RFC 5280, 4.2.1.3 and 4.2.1.12): its key usage
    /// has digitalSignature or nonRepudiation, and its extended key usage has a purpose that is not only for the servers, the
    /// time stamps or the OCSP responses. No purpose is reserved to the documents: most authorities give the one of the emails,
    /// of the clients or one of their own. Without these extensions, a certificate has every usage.
    /// </summary>
    private static bool CanSignDocuments(X509Certificate2 certificate)
    {
        try
        {
            foreach (var extension in certificate.Extensions)
            {
                // .NET decodes the extensions when their usages are read
                switch (extension)
                {
                    case X509KeyUsageExtension keyUsage when (keyUsage.KeyUsages & (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation)) == X509KeyUsageFlags.None:
                    case X509EnhancedKeyUsageExtension enhancedKeyUsage when !HasSigningPurpose(enhancedKeyUsage.EnhancedKeyUsages):
                        return false;
                }
            }
        }
        catch (CryptographicException)
        {
            // An extension that cannot be read does not give the usage
            return false;
        }

        return true;

        static bool HasSigningPurpose(OidCollection purposes)
        {
            // The certificates of some identity cards have the purpose of the clients only
            var isOnlyForClients = purposes.Count > 0;
            foreach (var purpose in purposes)
            {
                if (purpose.Value is not (ServerAuthenticationOid or ClientAuthenticationOid or TimestampingOid or OcspSigningOid))
                    return true;

                isOnlyForClients &= purpose.Value == ClientAuthenticationOid;
            }

            return isOnlyForClients;
        }
    }

    private static bool HasOcspSigningUsage(X509Certificate2 certificate)
    {
        try
        {
            foreach (var extension in certificate.Extensions)
            {
                // .NET decodes the extension when its usages are read
                if (extension is X509EnhancedKeyUsageExtension usage && usage.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == OcspSigningOid))
                    return true;
            }
        }
        catch (CryptographicException)
        {
            // An extension that cannot be read does not give the usage
        }

        return false;
    }

    private static bool IsSelfIssued(X509Certificate2 certificate) => certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData);

    private void AddResponderCertificates(IEnumerable<OcspResponseData> ocsps, List<X509Certificate2> certificates)
    {
        foreach (var data in ocsps.SelectMany(ocsp => ocsp.Certificates))
        {
            if (LoadCertificate(data) is { } certificate)
            {
                certificates.Add(certificate);
            }
        }
    }

    private X509Certificate2? LoadCertificate(byte[] data)
    {
        try
        {
            var certificate = X509CertificateLoader.LoadCertificate(data);
            _ownedCertificates.Add(certificate);
            return certificate;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static void AddRevocationData(IEnumerable<byte[]> crlData, IEnumerable<byte[]> ocspData, List<CertificateRevocationListData> crls, List<OcspResponseData> ocsps)
    {
        foreach (var data in crlData)
        {
            if (CertificateRevocationListData.TryRead(data) is { } crl)
            {
                crls.Add(crl);
            }
        }

        foreach (var data in ocspData)
        {
            if (OcspResponseData.TryRead(data) is { } ocsp)
            {
                ocsps.Add(ocsp);
            }
        }
    }

    private sealed record Evidence(List<X509Certificate2> Certificates, List<CertificateRevocationListData> CertificateRevocationLists, List<OcspResponseData> OcspResponses)
    {
        /// <summary>Gets whether the responses are authorized by a certificate of the signature only.</summary>
        public Dictionary<(OcspResponseData Ocsp, string Issuer), bool> AuthorizedResponses { get; } = [];
    }
}
