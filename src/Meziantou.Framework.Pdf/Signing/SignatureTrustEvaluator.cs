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
    private const string AuthorityInformationAccessOid = "1.3.6.1.5.5.7.1.1";
    private const string CrlDistributionPointsOid = "2.5.29.31";
    private const string TimestampAuthorityServiceType = "http://uri.etsi.org/TrstSvc/Svctype/TSA";

    private readonly PdfSignatureVerificationOptions _options;
    private readonly List<X509Certificate2> _certificates = [];
    private readonly List<X509Certificate2> _ownedCertificates = [];
    private readonly List<CertificateRevocationListData> _crls = [];
    private readonly List<OcspResponseData> _ocsps = [];

    // The data that is already in the lists: a document can have the same one many times
    private readonly HashSet<byte[]> _certificateData = new(ByteArrayComparer.Instance);
    private readonly HashSet<byte[]> _crlData = new(ByteArrayComparer.Instance);
    private readonly HashSet<byte[]> _ocspData = new(ByteArrayComparer.Instance);
    private readonly EvidenceSignatureChecker _signatureChecker;
    private readonly OcspResponderFinder _responders;
    private readonly OnlineTimeBudget _onlineTime;
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;

    public SignatureTrustEvaluator(PdfSignatureVerificationOptions options, PdfValidationData storeData, int maxSignatureChecks = EvidenceSignatureChecker.DefaultMaxChecks)
    {
        _options = options;
        _signatureChecker = new EvidenceSignatureChecker(maxSignatureChecks);
        _responders = new OcspResponderFinder(_signatureChecker, includeIssuer: true);
        _onlineTime = new OnlineTimeBudget(options.OnlineTimeout, TimeProvider.System);
        _ownedCertificates.AddRange(storeData.Certificates);
        AddCertificates(options.ExtraCertificates, _certificates, _certificateData, known: null);
        AddCertificates(storeData.Certificates, _certificates, _certificateData, known: null);
        AddRevocationData(storeData.CertificateRevocationLists, _crls, _crlData, known: null, data => CertificateRevocationListData.TryRead(data));
        AddRevocationData(storeData.OcspResponses, _ocsps, _ocspData, known: null, data => OcspResponseData.TryRead(data));
        AddResponderCertificates(_ocsps, _certificates, _certificateData, known: null);
        foreach (var certificate in _certificates)
        {
            _responders.Add(certificate);
        }
    }

    /// <summary>Gets the number of signatures of revocation data that were checked.</summary>
    internal int SignatureCheckCount => _signatureChecker.Count;

    public void Dispose()
    {
        foreach (var certificate in _ownedCertificates)
        {
            certificate.Dispose();
        }
    }

    public void Evaluate(PdfSignatureInfo info, CancellationToken cancellationToken)
    {
        // The evidence of the signature: its certificates, and the revocation data of its adbe-revocationInfoArchival attribute
        var crls = new List<CertificateRevocationListData>(_crls);
        var ocsps = new List<OcspResponseData>(_ocsps);
        AddRevocationData(info.EmbeddedCertificateRevocationLists, crls, new(ByteArrayComparer.Instance), _crlData, data => CertificateRevocationListData.TryRead(data));
        AddRevocationData(info.EmbeddedOcspResponses, ocsps, new(ByteArrayComparer.Instance), _ocspData, data => OcspResponseData.TryRead(data));
        var certificates = new List<X509Certificate2>(_certificates);
        var certificateData = new HashSet<byte[]>(ByteArrayComparer.Instance);
        AddCertificates(info.Certificates, certificates, certificateData, _certificateData);
        AddCertificates(info.TimestampCertificates, certificates, certificateData, _certificateData);
        AddResponderCertificates(ocsps.Skip(_ocsps.Count), certificates, certificateData, _certificateData);

        var evidence = new Evidence(certificates, crls, ocsps);
        if (info.TimestampCertificate is { } timestampCertificate && info.TimestampTime is { } timestampTime && !info.IsDocumentTimestamp)
        {
            var (_, isTrusted, _, _) = Check(timestampCertificate, timestampTime, evidence, isTimestampAuthority: true, cancellationToken);
            info.IsTimestampTrusted = isTrusted;
        }

        // A time proven by a valid time stamp of a trusted authority; the time of a document time stamp is the time of its own token
        DateTimeOffset? provenTime = info.IsDocumentTimestamp
            ? (info.IsSignatureValid ? info.TimestampTime : null)
            : (info.IsTimestampValid == true && info.IsTimestampTrusted == true ? info.TimestampTime : null);
        var validationTime = provenTime ?? _options.VerificationTime ?? _now;
        info.ValidationTime = validationTime;
        if (info.Certificate is not { } signer)
        {
            info.IsTrusted = false;
            return;
        }

        var (status, trusted, revocation, trustService) = Check(signer, validationTime, evidence, isTimestampAuthority: info.IsDocumentTimestamp, cancellationToken);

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
    private (X509ChainStatusFlags Status, bool IsTrusted, PdfRevocationStatus Revocation, PdfTrustServiceStatus? TrustService) Check(X509Certificate2 certificate, DateTimeOffset time, Evidence evidence, bool isTimestampAuthority, CancellationToken cancellationToken)
    {
        var trustService = GetTrustService(certificate, time, evidence, isTimestampAuthority);
        var anchors = trustService is { IsGranted: true } ? trustService.TrustAnchors : [];
        using var offlineChain = CreateChain(time, evidence.Certificates, anchors);
        if (!TryBuild(offlineChain, certificate, out var built))
            return (X509ChainStatusFlags.PartialChain, false, PdfRevocationStatus.Unknown, trustService);

        // The certificates that are missing are downloaded: the issuer of the last certificate of the chain, then its own
        using var onlineChain = _options.CheckRevocationOnline && Array.Exists(offlineChain.ChainStatus, item => item.Status.HasFlag(X509ChainStatusFlags.PartialChain)) ? CreateChain(time, evidence.Certificates, anchors) : null;
        var isBuiltOnline = false;
        var hasOnlineChain = onlineChain is not null && TryBuildOnline(onlineChain, certificate, [offlineChain.ChainElements[^1].Certificate], X509RevocationMode.NoCheck, out isBuiltOnline, cancellationToken);
        var chain = hasOnlineChain ? onlineChain! : offlineChain;
        built = hasOnlineChain ? isBuiltOnline : built;

        var status = X509ChainStatusFlags.NoError;
        foreach (var item in chain.ChainStatus)
        {
            status |= item.Status;
        }

        var elements = chain.ChainElements.Select(element => element.Certificate).ToList();
        var statuses = new CertificateRevocation[elements.Count];
        var needsOnlineCheck = false;
        for (var i = 0; i < elements.Count; i++)
        {
            // A root, or a trust anchor of a trust service: its trust is not checked with revocation data. Only the last
            // certificate can be one: an authority that renews its key also issues certificates with its own name, which are
            // signed by its other key (RFC 5280, 3.2)
            var issuer = i + 1 < elements.Count ? elements[i + 1] : FindIssuerOfUntrustedRoot(elements[i], status, evidence, anchors);
            if (i == elements.Count - 1 && issuer is null && ((IsSelfIssued(elements[i]) && !status.HasFlag(X509ChainStatusFlags.PartialChain)) || anchors.Any(anchor => anchor.RawData.AsSpan().SequenceEqual(elements[i].RawData))))
            {
                statuses[i] = new(PdfRevocationStatus.Good);
                continue;
            }

            statuses[i] = issuer is not null ? GetRevocationStatus(elements[i], issuer, time, evidence, cancellationToken) : new(PdfRevocationStatus.Unknown);
            needsOnlineCheck |= statuses[i].Status == PdfRevocationStatus.Unknown;
        }

        var isChainRevoked = needsOnlineCheck && _options.CheckRevocationOnline && CheckOnline(certificate, time, evidence, anchors, elements, statuses, cancellationToken);
        var revocation = isChainRevoked || Array.Exists(statuses, item => item.Status == PdfRevocationStatus.Revoked) ? PdfRevocationStatus.Revoked
            : statuses.Length > 0 && Array.TrueForAll(statuses, item => item.Status == PdfRevocationStatus.Good) ? PdfRevocationStatus.Good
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

    /// <summary>Builds a chain with the downloads of the system, in the time that is left for the document; <see langword="false"/> when there is none left, or when the system cannot build the chain.</summary>
    /// <param name="chain">The chain.</param>
    /// <param name="certificate">The first certificate of the chain.</param>
    /// <param name="contacted">The certificates whose addresses can be contacted.</param>
    /// <param name="revocationMode">Whether the revocation is checked.</param>
    /// <param name="isValid">Whether the chain is valid.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    private bool TryBuildOnline(X509Chain chain, X509Certificate2 certificate, IReadOnlyList<X509Certificate2> contacted, X509RevocationMode revocationMode, out bool isValid, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        isValid = false;
        if (_onlineTime.GetRetrievalTimeout(contacted.Sum(CountAddresses)) is not { } timeout)
            return false;

        chain.ChainPolicy.RevocationMode = revocationMode;
        chain.ChainPolicy.DisableCertificateDownloads = false;
        chain.ChainPolicy.UrlRetrievalTimeout = timeout;
        var (isBuilt, result) = _onlineTime.Run(() => (TryBuild(chain, certificate, out var isChainValid), isChainValid));
        isValid = result;
        return isBuilt;
    }

    /// <summary>
    /// The maximum number of addresses in the authority information access and in the distribution points of a certificate,
    /// whatever their schemes: an address is a value with the tag <c>uniformResourceIdentifier [6]</c> (RFC 5280, 4.2.1.6).
    /// </summary>
    internal static int CountAddresses(X509Certificate2 certificate)
    {
        X509ExtensionCollection extensions;
        try
        {
            extensions = X509CertificateReader.GetExtensions(certificate);
        }
        catch (CryptographicException)
        {
            // The system can read the addresses of extensions that .NET cannot: the certificate has at most this number
            return certificate.RawDataMemory.Span.Count((byte)0x86);
        }

        var result = 0;
        foreach (var extension in extensions)
        {
            if (extension.Oid?.Value is AuthorityInformationAccessOid or CrlDistributionPointsOid)
            {
                result += extension.RawData.AsSpan().Count((byte)0x86);
            }
        }

        return result;
    }

    /// <summary>
    /// Adds the revocation status that the online checks of the system give to the one of the evidence of the document. The
    /// system checks the whole chain, and not only the certificates that the evidence does not cover.
    /// </summary>
    /// <returns>Whether the chain is revoked, without a certificate of <paramref name="elements"/> that is reported as revoked.</returns>
    private bool CheckOnline(X509Certificate2 certificate, DateTimeOffset time, Evidence evidence, IReadOnlyList<X509Certificate2> anchors, List<X509Certificate2> elements, CertificateRevocation[] statuses, CancellationToken cancellationToken)
    {
        using var chain = CreateChain(time, evidence.Certificates, anchors);
        if (!TryBuildOnline(chain, certificate, elements, X509RevocationMode.Online, out _, cancellationToken))
            return false;

        // The system can build another chain: the status of a certificate is only for this certificate
        var online = new X509ChainStatusFlags?[elements.Count];
        foreach (var element in chain.ChainElements)
        {
            var index = elements.FindIndex(item => item.RawDataMemory.Span.SequenceEqual(element.Certificate.RawDataMemory.Span));
            if (index >= 0)
            {
                online[index] = GetFlags(element.ChainElementStatus);
            }
        }

        return AddOnlineStatuses(statuses, online, GetFlags(chain.ChainStatus));

        static X509ChainStatusFlags GetFlags(X509ChainStatus[] items) => items.Aggregate(X509ChainStatusFlags.NoError, (flags, item) => flags | item.Status);
    }

    /// <summary>Adds the statuses of an online check to the ones that the evidence of the document gives.</summary>
    /// <param name="statuses">The status of each certificate of the chain.</param>
    /// <param name="online">What the online check reports for each certificate; <see langword="null"/> for a certificate it did not check.</param>
    /// <param name="chain">What the online check reports for the whole chain.</param>
    /// <returns>Whether the check reports a revocation without the certificate that is revoked: nothing says that this certificate was good at the validation time.</returns>
    internal static bool AddOnlineStatuses(Span<CertificateRevocation> statuses, ReadOnlySpan<X509ChainStatusFlags?> online, X509ChainStatusFlags chain)
    {
        var isRevocationFound = false;
        for (var i = 0; i < statuses.Length; i++)
        {
            if (online[i] is { } flags)
            {
                statuses[i] = AddOnlineStatus(statuses[i], flags);
                isRevocationFound |= flags.HasFlag(X509ChainStatusFlags.Revoked);
            }
        }

        return chain.HasFlag(X509ChainStatusFlags.Revoked) && !isRevocationFound;
    }

    /// <summary>
    /// The revocation status of a certificate, from the one the evidence of the document gives and the one of the online
    /// check. A certificate that the check reports as revoked is revoked, unless the evidence proves that it was not at the
    /// validation time: depending on the system, a later revocation is reported too.
    /// </summary>
    internal static CertificateRevocation AddOnlineStatus(CertificateRevocation revocation, X509ChainStatusFlags online)
    {
        if (online.HasFlag(X509ChainStatusFlags.Revoked))
            return revocation is { Status: PdfRevocationStatus.Good, IsProven: true } ? revocation : new(PdfRevocationStatus.Revoked);

        if (revocation.Status != PdfRevocationStatus.Unknown)
            return revocation;

        return new((online & (X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.OfflineRevocation)) != X509ChainStatusFlags.NoError ? PdfRevocationStatus.Unknown : PdfRevocationStatus.Good);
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

    /// <summary>Creates a chain that is built offline, without checking the revocation.</summary>
    private X509Chain CreateChain(DateTimeOffset time, List<X509Certificate2> certificates, IReadOnlyList<X509Certificate2> anchors)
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

        policy.RevocationMode = X509RevocationMode.NoCheck;
        policy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
        policy.DisableCertificateDownloads = true;
        policy.VerificationTime = time.UtcDateTime;
        policy.VerificationTimeIgnored = false;
        return chain;
    }

    /// <summary>
    /// The revocation status of a certificate at a time from the evidence: revoked when an OCSP response of an authorized
    /// responder or a revocation list of its issuer revokes it at or before the time, good when one covers the time
    /// without revoking it (a response or a list issued after the time, or whose next update is after it). Nothing is good
    /// when the evidence has more signatures than the ones that are checked.
    /// </summary>
    internal CertificateRevocation GetRevocationStatus(X509Certificate2 certificate, X509Certificate2 issuer, DateTimeOffset time, Evidence evidence, CancellationToken cancellationToken)
    {
        var isGood = false;
        var isProven = false;
        var serialNumber = certificate.SerialNumberBytes;
        var issuerDigest = Convert.ToHexString(SHA256.HashData(issuer.RawDataMemory.Span));
        var issuerDigests = IssuerDigests.Create(issuer);
        foreach (var ocsp in evidence.OcspResponses)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool? isResponderRevoked = null;
            foreach (var response in ocsp.Responses)
            {
                if (!response.SerialNumber.AsSpan().SequenceEqual(serialNumber.Span) || response.GetStatus(certificate, time, _now) is var status && status == PdfRevocationStatus.Unknown || !response.IdentifiesIssuer(issuerDigests) || GetResponder(ocsp, issuer, issuerDigest, evidence, cancellationToken) is not { } responder)
                    continue;

                if (status == PdfRevocationStatus.Revoked)
                    return new(PdfRevocationStatus.Revoked);

                var isProof = response.ThisUpdate >= time;
                if (isGood && (isProven || !isProof))
                    continue;

                isResponderRevoked ??= IsRevokedResponder(ocsp, responder, issuer, time, _now, evidence.CertificateRevocationLists, crl => _signatureChecker.IsSignedBy(crl, issuer, issuerDigest, cancellationToken));
                if (isResponderRevoked.Value)
                    continue;

                isGood = true;
                isProven |= isProof;
            }
        }

        foreach (var crl in evidence.CertificateRevocationLists)
        {
            if (!crl.Issuer.AsSpan().SequenceEqual(certificate.IssuerName.RawData) || crl.GetStatus(certificate, time, _now) is var status && status == PdfRevocationStatus.Unknown || !_signatureChecker.IsSignedBy(crl, issuer, issuerDigest, cancellationToken))
                continue;

            if (status == PdfRevocationStatus.Revoked)
                return new(PdfRevocationStatus.Revoked);

            isGood = true;
            isProven |= crl.ThisUpdate >= time;
        }

        return new(isGood && !_signatureChecker.IsLimitReached ? PdfRevocationStatus.Good : PdfRevocationStatus.Unknown, isProven && !_signatureChecker.IsLimitReached);
    }

    /// <summary>
    /// The certificate of the responder of an OCSP response whose signature is valid (<see cref="OcspResponderFinder"/>): a
    /// certificate of the document, whose answer is kept for the other signatures, the issuer, or a certificate of the signature.
    /// </summary>
    private X509Certificate2? GetResponder(OcspResponseData ocsp, X509Certificate2 issuer, string issuerDigest, Evidence evidence, CancellationToken cancellationToken)
    {
        if (_responders.Find(ocsp, issuer, issuerDigest, cancellationToken) is { } result)
            return result;

        if (evidence.Responders is not { } responders)
        {
            responders = new OcspResponderFinder(_signatureChecker, includeIssuer: false);
            foreach (var certificate in evidence.Certificates.Skip(_certificates.Count))
            {
                responders.Add(certificate);
            }

            evidence.Responders = responders;
        }

        return responders.Find(ocsp, issuer, issuerDigest, cancellationToken);
    }

    /// <summary>
    /// Whether a revocation list of the issuer revokes the responder it delegated, at the time of the check or when the
    /// response was produced: the response does not say that a certificate is good. Without such a list, the responder is
    /// not checked.
    /// </summary>
    internal static bool IsRevokedResponder(OcspResponseData ocsp, X509Certificate2 responder, X509Certificate2 issuer, DateTimeOffset time, DateTimeOffset now, IEnumerable<CertificateRevocationListData> crls, Func<CertificateRevocationListData, bool> isSignedByIssuer)
    {
        if (IsSameAuthority(responder, issuer))
            return false;

        var responderTime = time > ocsp.ProducedAt ? time : ocsp.ProducedAt;
        foreach (var crl in crls)
        {
            if (crl.Issuer.AsSpan().SequenceEqual(responder.IssuerName.RawData) && crl.GetStatus(responder, responderTime, now) == PdfRevocationStatus.Revoked && isSignedByIssuer(crl))
                return true;
        }

        return false;
    }

    /// <summary>Whether two certificates have the same name and the same key.</summary>
    internal static bool IsSameAuthority(X509Certificate2 left, X509Certificate2 right)
        => left.SubjectName.RawData.AsSpan().SequenceEqual(right.SubjectName.RawData) && left.PublicKey.EncodedKeyValue.RawData.AsSpan().SequenceEqual(right.PublicKey.EncodedKeyValue.RawData);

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
            foreach (var extension in X509CertificateReader.GetExtensions(certificate))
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

    private static bool IsSelfIssued(X509Certificate2 certificate) => certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData);

    /// <summary>
    /// The certificate whose key signed the self-issued certificate that ends an untrusted chain; <see langword="null"/>
    /// when it is a root, or when its issuer is not known. Windows and OpenSSL end the chain at a self-issued certificate
    /// that has no authority key identifier, even when another key signed it.
    /// </summary>
    private X509Certificate2? FindIssuerOfUntrustedRoot(X509Certificate2 certificate, X509ChainStatusFlags status, Evidence evidence, IReadOnlyList<X509Certificate2> anchors)
    {
        if (!status.HasFlag(X509ChainStatusFlags.UntrustedRoot) || !IsSelfIssued(certificate) || X509Signature.IsSignedBy(certificate, certificate))
            return null;

        return evidence.Certificates.Concat(_options.TrustedRoots).Concat(anchors).FirstOrDefault(item => X509Signature.IsIssuedBy(certificate, item));
    }

    /// <summary>Adds the certificates that are not in the list yet, nor in the data that is <paramref name="known"/>.</summary>
    private static void AddCertificates(X509Certificate2Collection source, List<X509Certificate2> certificates, HashSet<byte[]> added, HashSet<byte[]>? known)
    {
        foreach (var certificate in source)
        {
            byte[] data;
            try
            {
                X509CertificateReader.EnsureReadable(certificate);
                data = certificate.RawData;
            }
            catch (CryptographicException)
            {
                // A certificate that cannot be read identifies nothing
                continue;
            }

            if (known?.Contains(data) is not true && added.Add(data))
            {
                certificates.Add(certificate);
            }
        }
    }

    private void AddResponderCertificates(IEnumerable<OcspResponseData> ocsps, List<X509Certificate2> certificates, HashSet<byte[]> added, HashSet<byte[]>? known)
    {
        foreach (var data in ocsps.SelectMany(ocsp => ocsp.Certificates))
        {
            if (known?.Contains(data) is not true && added.Add(data) && LoadCertificate(data) is { } certificate)
            {
                certificates.Add(certificate);
            }
        }
    }

    private X509Certificate2? LoadCertificate(byte[] data)
    {
        try
        {
            var certificate = X509CertificateReader.Load(data);
            _ownedCertificates.Add(certificate);
            return certificate;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>Reads the revocation data that is not in the list yet, nor in the data that is <paramref name="known"/>.</summary>
    private static void AddRevocationData<T>(IEnumerable<byte[]> source, List<T> items, HashSet<byte[]> added, HashSet<byte[]>? known, Func<byte[], T?> read)
        where T : class
    {
        foreach (var data in source)
        {
            if (known?.Contains(data) is not true && added.Add(data) && read(data) is { } item)
            {
                items.Add(item);
            }
        }
    }

    internal sealed record Evidence(List<X509Certificate2> Certificates, List<CertificateRevocationListData> CertificateRevocationLists, List<OcspResponseData> OcspResponses)
    {
        /// <summary>Gets or sets what finds the responders that are a certificate of the signature only; <see langword="null"/> before the first search.</summary>
        public OcspResponderFinder? Responders { get; set; }
    }
}
