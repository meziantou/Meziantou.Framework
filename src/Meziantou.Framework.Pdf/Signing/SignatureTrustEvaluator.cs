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
    private const string OcspSigningOid = "1.3.6.1.5.5.7.3.9";

    private readonly PdfSignatureVerificationOptions _options;
    private readonly List<X509Certificate2> _certificates = [];
    private readonly List<X509Certificate2> _ownedCertificates = [];
    private readonly List<CertificateRevocationListData> _crls = [];
    private readonly List<OcspResponseData> _ocsps = [];

    public SignatureTrustEvaluator(PdfSignatureVerificationOptions options, PdfValidationData storeData)
    {
        _options = options;
        _certificates.AddRange(options.ExtraCertificates);
        _certificates.AddRange(storeData.Certificates);
        _ownedCertificates.AddRange(storeData.Certificates);
        AddRevocationData(storeData.CertificateRevocationLists, storeData.OcspResponses, _crls, _ocsps);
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
        foreach (var ocsp in ocsps)
        {
            foreach (var data in ocsp.Certificates)
            {
                if (LoadCertificate(data) is { } certificate)
                {
                    certificates.Add(certificate);
                }
            }
        }

        var evidence = new Evidence(certificates, crls, ocsps);
        if (info.TimestampCertificate is { } timestampCertificate && info.TimestampTime is { } timestampTime && !info.IsDocumentTimestamp)
        {
            var (_, isTrusted, _, _) = Check(timestampCertificate, timestampTime, evidence);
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

        var (status, trusted, revocation, trustService) = Check(signer, validationTime, evidence);
        info.TrustService = trustService;
        info.ChainStatus = status;
        info.RevocationStatus = revocation;
        info.IsTrusted = trusted;
    }

    /// <summary>The status of the chain of a certificate, whether it is trusted, the revocation status of its certificates, and the trust service that issued it.</summary>
    private (X509ChainStatusFlags Status, bool IsTrusted, PdfRevocationStatus Revocation, PdfTrustServiceStatus? TrustService) Check(X509Certificate2 certificate, DateTimeOffset time, Evidence evidence)
    {
        var trustService = GetTrustService(certificate, time, evidence);
        var anchors = trustService is { IsGranted: true } ? trustService.TrustAnchors : [];
        using var chain = CreateChain(time, evidence.Certificates, anchors, X509RevocationMode.NoCheck);
        var built = chain.Build(certificate);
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

    /// <summary>The revocation status of the certificates the evidence of the document does not cover, as the online checks of the system give it.</summary>
    private void CheckOnline(X509Certificate2 certificate, DateTimeOffset time, Evidence evidence, IReadOnlyList<X509Certificate2> anchors, PdfRevocationStatus[] statuses)
    {
        using var chain = CreateChain(time, evidence.Certificates, anchors, X509RevocationMode.Online);
        chain.Build(certificate);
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
    /// certificate to an anchor of the service. A provider finds the service by names and signatures only.
    /// </summary>
    private PdfTrustServiceStatus? GetTrustService(X509Certificate2 certificate, DateTimeOffset time, Evidence evidence)
    {
        foreach (var provider in _options.TrustServiceProviders)
        {
            if (provider.GetTrustService(certificate, evidence.Certificates, time) is { } status && IsIssuedThrough(certificate, time, evidence, status.TrustAnchors))
                return status;
        }

        return null;
    }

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
        if (!chain.Build(certificate))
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
    private static PdfRevocationStatus GetRevocationStatus(X509Certificate2 certificate, X509Certificate2 issuer, DateTimeOffset time, Evidence evidence)
    {
        var isGood = false;
        var serialNumber = certificate.SerialNumberBytes.ToArray();
        foreach (var ocsp in evidence.OcspResponses)
        {
            foreach (var response in ocsp.Responses)
            {
                if (!response.SerialNumber.AsSpan().SequenceEqual(serialNumber) || !IdentifiesIssuer(response, issuer) || !IsAuthorized(ocsp, issuer, evidence))
                    continue;

                switch (response.Status)
                {
                    case OcspCertificateStatus.Revoked when response.RevocationTime <= time:
                        return PdfRevocationStatus.Revoked;
                    case OcspCertificateStatus.Revoked:
                    case OcspCertificateStatus.Good when (response.NextUpdate ?? response.ThisUpdate) >= time:
                        isGood = true;
                        break;
                }
            }
        }

        foreach (var crl in evidence.CertificateRevocationLists)
        {
            if (!crl.Issuer.AsSpan().SequenceEqual(certificate.IssuerName.RawData) || !CmsSignature.VerifySignature(crl.SignatureAlgorithm, crl.SignatureParameters, issuer, crl.SignedData.Span, crl.Signature))
                continue;

            var entry = crl.RevokedCertificates.Find(item => item.SerialNumber.AsSpan().SequenceEqual(serialNumber));
            if (entry.SerialNumber is not null)
            {
                if (entry.RevocationDate <= time)
                    return PdfRevocationStatus.Revoked;

                isGood = true;
            }
            else if ((crl.NextUpdate ?? crl.ThisUpdate) >= time)
            {
                isGood = true;
            }
        }

        return isGood ? PdfRevocationStatus.Good : PdfRevocationStatus.Unknown;
    }

    /// <summary>The digests of the name and of the key of the issuer of the certificate of a single response (RFC 6960, 4.1.1).</summary>
    private static bool IdentifiesIssuer(OcspSingleResponseData response, X509Certificate2 issuer)
    {
        var nameHash = RevocationReader.Hash(response.HashAlgorithm, issuer.SubjectName.RawData);
        var keyHash = RevocationReader.Hash(response.HashAlgorithm, issuer.PublicKey.EncodedKeyValue.RawData);
        return nameHash is not null && keyHash is not null && nameHash.AsSpan().SequenceEqual(response.IssuerNameHash) && keyHash.AsSpan().SequenceEqual(response.IssuerKeyHash);
    }

    /// <summary>
    /// Whether the signature of an OCSP response is valid, and its responder is the issuer of the certificate or a
    /// responder the issuer delegated: a certificate of the issuer with the <c>id-kp-OCSPSigning</c> extended key usage,
    /// valid when the response was produced (RFC 6960, 4.2.2.2).
    /// </summary>
    private static bool IsAuthorized(OcspResponseData ocsp, X509Certificate2 issuer, Evidence evidence)
    {
        foreach (var candidate in evidence.Certificates.Append(issuer))
        {
            var identifiesResponder = ocsp.ResponderName is { } name
                ? name.AsSpan().SequenceEqual(candidate.SubjectName.RawData)
                : ocsp.ResponderKeyHash.AsSpan().SequenceEqual(RevocationReader.GetKeyHash(candidate));
            if (!identifiesResponder || !CmsSignature.VerifySignature(ocsp.SignatureAlgorithm, ocsp.SignatureParameters, candidate, ocsp.SignedData.Span, ocsp.Signature))
                continue;

            if (candidate.SubjectName.RawData.AsSpan().SequenceEqual(issuer.SubjectName.RawData) && candidate.PublicKey.EncodedKeyValue.RawData.AsSpan().SequenceEqual(issuer.PublicKey.EncodedKeyValue.RawData))
                return true;

            if (candidate.IssuerName.RawData.AsSpan().SequenceEqual(issuer.SubjectName.RawData)
                && HasOcspSigningUsage(candidate)
                && candidate.NotBefore.ToUniversalTime() <= ocsp.ProducedAt.UtcDateTime && ocsp.ProducedAt.UtcDateTime <= candidate.NotAfter.ToUniversalTime()
                && IsSignedBy(candidate, issuer))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasOcspSigningUsage(X509Certificate2 certificate)
    {
        foreach (var extension in certificate.Extensions)
        {
            if (extension is X509EnhancedKeyUsageExtension usage)
            {
                foreach (var oid in usage.EnhancedKeyUsages)
                {
                    if (oid.Value == OcspSigningOid)
                        return true;
                }
            }
        }

        return false;
    }

    /// <summary>Whether the signature of a certificate is valid for the key of another (RFC 5280, 4.1).</summary>
    private static bool IsSignedBy(X509Certificate2 certificate, X509Certificate2 issuer)
    {
        try
        {
            var reader = new AsnReader(certificate.RawData, AsnEncodingRules.DER).ReadSequence();
            var signed = reader.ReadEncodedValue();
            var (algorithm, parameters) = RevocationReader.ReadAlgorithm(reader);
            var signature = RevocationReader.ReadSignature(reader);
            return CmsSignature.VerifySignature(algorithm, parameters, issuer, signed.Span, signature);
        }
        catch (AsnContentException)
        {
            return false;
        }
    }

    private static bool IsSelfIssued(X509Certificate2 certificate) => certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData);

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

    private sealed record Evidence(List<X509Certificate2> Certificates, List<CertificateRevocationListData> CertificateRevocationLists, List<OcspResponseData> OcspResponses);
}
