using System.Formats.Asn1;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// Gathers the validation data of the signatures of a document (PAdES B-LT, ETSI EN 319 142-1, 5.4): the chains of the
/// signers and of the time stamp authorities, and the revocation evidence of each certificate of the chains, from the
/// data given and the document security store, or downloaded.
/// </summary>
internal sealed class ValidationDataCollector : IDisposable
{
    private const int MaxChainLength = 16;

    // The addresses are in the certificates of the document, which its author chooses: their number and the size of
    // their responses are bounded
    private const int MaxAddresses = 10;
    private const int MaxResponseSize = 1024 * 1024;

    private const string AuthorityInformationAccessOid = "1.3.6.1.5.5.7.1.1";
    private const string CrlDistributionPointsOid = "2.5.29.31";
    private const string AuthorityKeyIdentifierOid = "2.5.29.35";
    private const string SubjectKeyIdentifierOid = "2.5.29.14";
    private const string OcspBasicOid = "1.3.6.1.5.5.7.48.1.1";
    private const string Sha1Oid = "1.3.14.3.2.26";

    private static readonly Asn1Tag ContextTag0 = new(TagClass.ContextSpecific, 0, isConstructed: true);
    private static readonly Asn1Tag UriTag = new(TagClass.ContextSpecific, 6);

    private readonly List<X509Certificate2> _certificates = [];
    private readonly Dictionary<string, X509Certificate2> _certificatesByDigest = new(StringComparer.Ordinal);
    private readonly List<X509Certificate2> _ownedCertificates = [];
    private readonly List<CrlEntry> _crls = [];
    private readonly List<OcspEntry> _ocsps = [];

    // The data that is already in the lists: a document can have the same one many times
    private readonly HashSet<byte[]> _crlData = new(ByteArrayComparer.Instance);
    private readonly HashSet<byte[]> _ocspData = new(ByteArrayComparer.Instance);
    private readonly EvidenceSignatureChecker _signatureChecker = new();
    private readonly OcspResponderFinder _responders;
    private readonly bool _download;
    private readonly HttpClient? _client;
    private readonly int _maxCrlSize;
    private readonly HashSet<Uri> _issuerAddresses = [];
    private readonly HashSet<string> _downloadedCertificates = new(StringComparer.Ordinal);
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;
    private HttpClient? _ownedClient;

    /// <summary>Initializes a collector that downloads nothing.</summary>
    public ValidationDataCollector() => _responders = new OcspResponderFinder(_signatureChecker, includeIssuer: true);

    public ValidationDataCollector(PdfValidationDataOptions options)
        : this()
    {
        _download = options.DownloadMissingData;
        _client = options.HttpClient;
        _maxCrlSize = options.MaxCertificateRevocationListSize;
    }

    /// <summary>Gets the certificates to store: those given, those of the store, those the signatures embed and those downloaded.</summary>
    public IEnumerable<byte[]> Certificates => _certificates.Select(certificate => certificate.RawData);

    public IEnumerable<byte[]> CertificateRevocationLists => _crls.Select(crl => crl.Data);

    public IEnumerable<byte[]> OcspResponses => _ocsps.Select(ocsp => ocsp.Data);

    public void Dispose()
    {
        foreach (var certificate in _ownedCertificates)
        {
            certificate.Dispose();
        }

        _ownedClient?.Dispose();
    }

    public void AddCertificate(X509Certificate2 certificate)
    {
        if (_certificatesByDigest.TryAdd(GetDigest(certificate), certificate))
        {
            _certificates.Add(certificate);
        }
    }

    public X509Certificate2? AddCertificate(ReadOnlySpan<byte> data)
    {
        if (_certificatesByDigest.TryGetValue(GetDigest(data), out var existing))
            return existing;

        try
        {
            var certificate = X509CertificateReader.Load(data);

            // The data can be another encoding of the certificate (PEM)
            if (!_certificatesByDigest.TryAdd(GetDigest(certificate), certificate))
            {
                using (certificate)
                {
                    return _certificatesByDigest[GetDigest(certificate)];
                }
            }

            _ownedCertificates.Add(certificate);
            _certificates.Add(certificate);
            return certificate;
        }
        catch (CryptographicException)
        {
            // A certificate that cannot be read does not complete any chain
            return null;
        }
    }

    private static string GetDigest(X509Certificate2 certificate) => GetDigest(certificate.RawDataMemory.Span);

    private static string GetDigest(ReadOnlySpan<byte> certificate) => Convert.ToHexString(SHA256.HashData(certificate));

    /// <summary>Adds a revocation list; one that cannot be read is stored, and covers no certificate.</summary>
    public void AddCertificateRevocationList(byte[] data)
    {
        if (!_crlData.Contains(data))
        {
            Add(new CrlEntry(data, TryReadCrlIssuer(data)));
        }
    }

    private void Add(CrlEntry entry)
    {
        if (_crlData.Add(entry.Data))
        {
            _crls.Add(entry);
        }
    }

    /// <summary>Adds an OCSP response and the certificates of its responder; one that cannot be read is stored, and covers no certificate.</summary>
    public void AddOcspResponse(byte[] data)
    {
        if (!_ocspData.Contains(data))
        {
            Add(ReadOcspResponse(data));
        }
    }

    private void Add(OcspEntry entry)
    {
        if (!_ocspData.Add(entry.Data))
            return;

        _ocsps.Add(entry);
        foreach (var certificate in entry.Certificates)
        {
            AddCertificate(certificate);
        }
    }

    /// <summary>The signers of a CMS signed data (a signature, or a time stamp token) and of its time stamps; their certificates go to the pool.</summary>
    public List<SignerCertificate> AddSignature(ReadOnlySpan<byte> contents)
    {
        var signers = new List<SignerCertificate>();
        AddSignature(contents, signers, depth: 0);
        return signers;
    }

    private void AddSignature(ReadOnlySpan<byte> contents, List<SignerCertificate> signers, int depth)
    {
        if (depth > 2)
            return;

        try
        {
            // The /Contents of a signature is padded with zeros after the DER value
            AsnDecoder.ReadEncodedValue(contents, AsnEncodingRules.BER, out _, out _, out var length);
            var encoded = contents[..length].ToArray();
            var cms = new SignedCms();
            cms.Decode(encoded);
            foreach (var certificate in cms.Certificates)
            {
                AddCertificate(certificate.RawData);
            }

            // The chain of a time stamp authority is checked at the time of its token
            DateTimeOffset? tokenTime = cms.ContentInfo.ContentType.Value == CmsSignature.TimestampTokenInfoOid && Rfc3161TimestampToken.TryDecode(encoded, out var token, out _) ? token.TokenInfo.Timestamp : null;
            foreach (var signer in cms.SignerInfos)
            {
                if (signer.Certificate is { } certificate && AddCertificate(certificate.RawData) is { } pooled)
                {
                    var entry = new SignerCertificate(pooled, tokenTime ?? (_download ? GetTimestampTime(signer) : null));
                    if (!signers.Contains(entry))
                    {
                        signers.Add(entry);
                    }
                }

                foreach (var attribute in signer.UnsignedAttributes)
                {
                    if (attribute.Oid.Value != CmsSignature.SignatureTimeStampTokenOid)
                        continue;

                    foreach (var value in attribute.Values)
                    {
                        AddSignature(value.RawData, signers, depth + 1);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is CryptographicException or AsnContentException)
        {
            // A signature that cannot be decoded has no chains to validate
        }
    }

    /// <summary>The time of the earliest valid time stamp of a signature, as the verification uses it.</summary>
    private static DateTimeOffset? GetTimestampTime(SignerInfo signer)
    {
        DateTimeOffset? result = null;
        foreach (var attribute in signer.UnsignedAttributes)
        {
            if (attribute.Oid.Value != CmsSignature.SignatureTimeStampTokenOid)
                continue;

            foreach (var value in attribute.Values)
            {
                if (Rfc3161TimestampToken.TryDecode(value.RawData, out var token, out _) && IsValid(token) && (result is null || token.TokenInfo.Timestamp < result))
                {
                    result = token.TokenInfo.Timestamp;
                }
            }
        }

        return result;

        bool IsValid(Rfc3161TimestampToken token)
        {
            try
            {
                if (!token.VerifySignatureForSignerInfo(signer, out var certificate))
                    return false;

                certificate.Dispose();
                return true;
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException)
            {
                // .NET reports some malformed public keys as an invalid argument on macOS
                return false;
            }
        }
    }

    /// <summary>The chains of the signers, and the revocation evidence of each certificate of the chains that is not self-issued.</summary>
    /// <param name="signers">The signers.</param>
    /// <param name="defaultTime">The time of the signers that have no time of their own; <see langword="null"/> for the current time.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    public async Task<ValidationDataSet> CollectAsync(List<SignerCertificate> signers, DateTimeOffset? defaultTime, CancellationToken cancellationToken)
    {
        var result = new ValidationDataSet();
        foreach (var signer in signers)
        {
            var time = signer.Time ?? defaultTime ?? _now;
            var chain = await BuildChainAsync(signer.Certificate, cancellationToken).ConfigureAwait(false);
            for (var i = 0; i < chain.Count; i++)
            {
                result.AddCertificate(chain[i].RawData);
                if (!IsRoot(chain[i]))
                {
                    await AddRevocationEvidenceAsync(chain[i], i + 1 < chain.Count ? chain[i + 1] : null, time, result, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Whether the pool and the certificates a signature embeds have the chain of each signer of the signature up to a
    /// root, and a revocation list of the issuer or an OCSP response for each certificate of the chains that is not a root
    /// (PAdES B-LT, ETSI EN 319 142-1, 5.4). The pool does not change.
    /// </summary>
    public bool HasValidationData(ReadOnlySpan<byte> contents)
    {
        var count = _certificates.Count;
        var ownedCount = _ownedCertificates.Count;
        try
        {
            return HasValidationData(AddSignature(contents));
        }
        finally
        {
            for (var i = count; i < _certificates.Count; i++)
            {
                _certificatesByDigest.Remove(GetDigest(_certificates[i]));
            }

            _certificates.RemoveRange(count, _certificates.Count - count);
            for (var i = ownedCount; i < _ownedCertificates.Count; i++)
            {
                _ownedCertificates[i].Dispose();
            }

            _ownedCertificates.RemoveRange(ownedCount, _ownedCertificates.Count - ownedCount);
        }
    }

    private bool HasValidationData(List<SignerCertificate> signers)
    {
        if (signers.Count == 0)
            return false;

        foreach (var (signer, _) in signers)
        {
            var chain = new List<X509Certificate2> { signer };
            var current = signer;
            while (!IsRoot(current))
            {
                var certificate = current;
                var issuerDigests = new IssuerDigests(certificate.IssuerName.RawData, key: []);
                if (!_ocsps.Exists(ocsp => Covers(ocsp, certificate, issuerDigests)) && !_crls.Exists(crl => Covers(crl, certificate)))
                    return false;

                var issuer = FindIssuer(current);
                if (issuer is null || chain.Contains(issuer) || chain.Count >= MaxChainLength)
                    return false;

                chain.Add(issuer);
                current = issuer;
            }
        }

        return true;
    }

    private async Task<List<X509Certificate2>> BuildChainAsync(X509Certificate2 certificate, CancellationToken cancellationToken)
    {
        var chain = new List<X509Certificate2> { certificate };
        var current = certificate;
        while (!IsRoot(current) && chain.Count < MaxChainLength)
        {
            var issuer = FindIssuer(current);
            if (issuer is null && _download)
            {
                await DownloadIssuersAsync(current, cancellationToken).ConfigureAwait(false);
                issuer = FindIssuer(current);
            }

            if (issuer is null || chain.Contains(issuer))
                break;

            chain.Add(issuer);
            current = issuer;
        }

        return chain;
    }

    /// <summary>The certificate whose subject is the issuer of the certificate, and whose key identifier is its authority key identifier when both have one (RFC 5280, 4.2.1.1).</summary>
    private X509Certificate2? FindIssuer(X509Certificate2 certificate)
    {
        var authorityKeyIdentifier = GetAuthorityKeyIdentifier(certificate);
        X509Certificate2? candidate = null;
        foreach (var item in _certificates)
        {
            if (item == certificate || !item.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData))
                continue;

            if (authorityKeyIdentifier is null)
                return item;

            var subjectKeyIdentifier = GetSubjectKeyIdentifier(item);
            if (subjectKeyIdentifier is null)
            {
                candidate ??= item;
            }
            else if (subjectKeyIdentifier.AsSpan().SequenceEqual(authorityKeyIdentifier))
            {
                return item;
            }
        }

        return candidate;
    }

    /// <summary>The certificates of the <c>caIssuers</c> addresses of the certificate (RFC 5280, 4.2.2.1): a DER certificate, or a CMS "certs-only" message.</summary>
    private async Task DownloadIssuersAsync(X509Certificate2 certificate, CancellationToken cancellationToken)
    {
        foreach (var uri in GetAuthorityInformationAccess(certificate, ocsp: false))
        {
            // The certificates of an address that was already read are in the pool
            if (!_issuerAddresses.Add(uri))
                continue;

            byte[] data;
            try
            {
                data = await GetAsync(uri, MaxResponseSize, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                // Another address may have the issuer; the chain stops where no issuer is found
                continue;
            }

            if (AddCertificate(data) is null)
            {
                try
                {
                    var cms = new SignedCms();
                    cms.Decode(data);
                    foreach (var item in cms.Certificates)
                    {
                        AddCertificate(item.RawData);
                    }
                }
                catch (CryptographicException)
                {
                    // The address has no certificate
                }
            }

            if (FindIssuer(certificate) is not null)
                return;
        }
    }

    /// <summary>
    /// The revocation evidence of a certificate: the OCSP responses and the revocation lists of the pool that cover it. When
    /// none of them gives its status at the time, an OCSP response of its responder is downloaded, or else the revocation
    /// list of one of its distribution points.
    /// </summary>
    private async Task AddRevocationEvidenceAsync(X509Certificate2 certificate, X509Certificate2? issuer, DateTimeOffset time, ValidationDataSet result, CancellationToken cancellationToken)
    {
        // An authority does not have to give the status of a certificate that expired: the evidence there is counts
        var isExpired = certificate.NotAfter.ToUniversalTime() < time.UtcDateTime;
        var isComplete = !_download;
        var issuerDigests = new IssuerDigests(certificate.IssuerName.RawData, issuer?.PublicKey.EncodedKeyValue.RawData ?? []);
        foreach (var ocsp in _ocsps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Covers(ocsp, certificate, issuerDigests))
            {
                AddOcspToSet(ocsp, result);
                isComplete = isComplete || isExpired || GivesStatus(ocsp, certificate, issuer, issuerDigests, time, cancellationToken);
            }
        }

        foreach (var crl in _crls)
        {
            if (Covers(crl, certificate))
            {
                result.AddCertificateRevocationList(crl.Data);
                isComplete = isComplete || (isExpired && crl.Content?.IsAbout(certificate) == true) || GivesStatus(crl, certificate, issuer, time, cancellationToken);
            }
        }

        // The servers have nothing newer for another signature of the same certificate
        if (isComplete || !_downloadedCertificates.Add(GetDigest(certificate)))
            return;

        // The data of a server that covers the certificate without giving its status at the time is kept, and the other
        // addresses are tried
        Exception? error = null;
        var attempted = false;
        var found = false;
        if (issuer is not null)
        {
            foreach (var uri in GetAuthorityInformationAccess(certificate, ocsp: true))
            {
                attempted = true;
                try
                {
                    var entry = ReadOcspResponse(await PostOcspRequestAsync(uri, CreateOcspRequest(certificate, issuer), cancellationToken).ConfigureAwait(false));
                    if (Covers(entry, certificate, issuerDigests))
                    {
                        found = true;
                        Add(entry);
                        AddOcspToSet(entry, result);
                        if (GivesStatus(entry, certificate, issuer, issuerDigests, time, cancellationToken))
                            return;
                    }
                    else
                    {
                        error = new CryptographicException($"The OCSP response of '{uri}' is not a successful response for the certificate");
                    }
                }
                catch (HttpRequestException ex)
                {
                    error = ex;
                }
            }
        }

        foreach (var uri in GetCrlDistributionPoints(certificate))
        {
            attempted = true;
            try
            {
                var data = await GetAsync(uri, _maxCrlSize, cancellationToken).ConfigureAwait(false);
                var entry = new CrlEntry(data, TryReadCrlIssuer(data));
                if (Covers(entry, certificate))
                {
                    found = true;
                    Add(entry);
                    result.AddCertificateRevocationList(entry.Data);
                    if (GivesStatus(entry, certificate, issuer, time, cancellationToken))
                        return;
                }
                else
                {
                    error = new CryptographicException($"The data of '{uri}' is not a revocation list of the issuer of the certificate");
                }
            }
            catch (HttpRequestException ex)
            {
                error = ex;
            }
        }

        if (attempted && !found)
            throw new HttpRequestException($"The revocation evidence of the certificate '{certificate.Subject}' could not be downloaded", error);
    }

    private static void AddOcspToSet(OcspEntry ocsp, ValidationDataSet result)
    {
        result.AddOcspResponse(ocsp.Data);
        foreach (var certificate in ocsp.Certificates)
        {
            result.AddCertificate(certificate);
        }
    }

    /// <summary>Whether the verification can find the status of a certificate at a time in an OCSP response that covers it (<see cref="SignatureTrustEvaluator"/>).</summary>
    private bool GivesStatus(OcspEntry ocsp, X509Certificate2 certificate, X509Certificate2? issuer, IssuerDigests issuerDigests, DateTimeOffset time, CancellationToken cancellationToken)
    {
        var serialNumber = certificate.SerialNumberBytes;
        if (ocsp.Content is not { } data)
            return false;

        string? issuerDigest = null;
        bool? isResponderRevoked = null;
        foreach (var response in data.Responses)
        {
            if (!response.SerialNumber.AsSpan().SequenceEqual(serialNumber.Span) || response.GetStatus(certificate, time, _now) is var status && status == PdfRevocationStatus.Unknown || (issuer is not null && !response.IdentifiesIssuer(issuerDigests)))
                continue;

            if (issuer is null)
                return true;

            // The certificates of the responder are in the pool, which can have more of them since the last search
            issuerDigest ??= GetDigest(issuer);
            while (_responders.Count < _certificates.Count)
            {
                _responders.Add(_certificates[_responders.Count]);
            }

            if (_responders.Find(data, issuer, issuerDigest, cancellationToken) is not { } responder)
                return false;

            if (status == PdfRevocationStatus.Revoked)
                return true;

            isResponderRevoked ??= SignatureTrustEvaluator.IsRevokedResponder(data, responder, issuer, time, _now, _crls.Select(crl => crl.Content).OfType<CertificateRevocationListData>(), crl => _signatureChecker.IsSignedBy(crl, issuer, issuerDigest, cancellationToken));
            if (!isResponderRevoked.Value)
                return true;
        }

        return false;
    }

    /// <summary>Whether the verification can find the status of a certificate at a time in a revocation list of its issuer (<see cref="SignatureTrustEvaluator"/>).</summary>
    private bool GivesStatus(CrlEntry crl, X509Certificate2 certificate, X509Certificate2? issuer, DateTimeOffset time, CancellationToken cancellationToken)
        => crl.Content is { } data && data.GetStatus(certificate, time, _now) != PdfRevocationStatus.Unknown && (issuer is null || _signatureChecker.IsSignedBy(data, issuer, GetDigest(issuer), cancellationToken));

    /// <summary>Whether a revocation list is one of the issuer of the certificate.</summary>
    private static bool Covers(CrlEntry crl, X509Certificate2 certificate) => crl.Issuer is not null && crl.Issuer.AsSpan().SequenceEqual(certificate.IssuerName.RawData);

    /// <summary>Whether a successful OCSP response has a single response for the certificate: its serial number, and the digest of the name of its issuer (RFC 6960, 4.1.1).</summary>
    private static bool Covers(OcspEntry ocsp, X509Certificate2 certificate, IssuerDigests issuerDigests)
    {
        if (!ocsp.Successful)
            return false;

        foreach (var id in ocsp.CertificateIds)
        {
            if (!id.SerialNumber.AsSpan().SequenceEqual(certificate.SerialNumberBytes.Span))
                continue;

            if (issuerDigests.IsName(id.HashAlgorithm, id.IssuerNameHash))
                return true;
        }

        return false;
    }

    /// <summary>
    /// An OCSP request of one certificate, without extension nor signature (RFC 6960, 4.1.1): its <c>CertID</c> uses
    /// SHA-1, the algorithm every responder supports (RFC 5019, 2.1.1).
    /// </summary>
    internal static byte[] CreateOcspRequest(X509Certificate2 certificate, X509Certificate2 issuer)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence())
        using (writer.PushSequence())
        using (writer.PushSequence())
        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(Sha1Oid);
                writer.WriteNull();
            }

            writer.WriteOctetString(RevocationReader.Hash(Sha1Oid, certificate.IssuerName.RawData));
            writer.WriteOctetString(RevocationReader.Hash(Sha1Oid, issuer.PublicKey.EncodedKeyValue.RawData));
            writer.WriteInteger(certificate.SerialNumberBytes.Span);
        }

        return writer.Encode();
    }

    /// <summary>The issuer of a revocation list (RFC 5280, 5.1); <see langword="null"/> when the data is not one.</summary>
    private static byte[]? TryReadCrlIssuer(byte[] data)
    {
        try
        {
            var list = new AsnReader(data, AsnEncodingRules.BER).ReadSequence().ReadSequence();
            if (list.PeekTag().HasSameClassAndValue(Asn1Tag.Integer))
            {
                list.ReadEncodedValue();
            }

            list.ReadEncodedValue();
            return list.ReadEncodedValue().ToArray();
        }
        catch (AsnContentException)
        {
            return null;
        }
    }

    /// <summary>Reads an OCSP response; one that cannot be read covers no certificate.</summary>
    private static OcspEntry ReadOcspResponse(byte[] data) => TryReadOcspResponse(data) ?? new OcspEntry(data, Successful: false, [], []);

    /// <summary>The status of an OCSP response, the identifiers of the certificates of its single responses and the certificates of its responder (RFC 6960, 4.2.1); <see langword="null"/> when the data is not one.</summary>
    private static OcspEntry? TryReadOcspResponse(byte[] data)
    {
        try
        {
            var response = new AsnReader(data, AsnEncodingRules.BER).ReadSequence();
            var status = response.ReadEnumeratedBytes().Span;
            if (status is not [0] || !response.HasData)
                return new OcspEntry(data, Successful: false, [], []);

            var responseBytes = response.ReadSequence(ContextTag0).ReadSequence();
            if (responseBytes.ReadObjectIdentifier() != OcspBasicOid)
                return new OcspEntry(data, Successful: false, [], []);

            var basic = new AsnReader(responseBytes.ReadOctetString(), AsnEncodingRules.BER).ReadSequence();
            var responseData = basic.ReadSequence();
            if (responseData.PeekTag().HasSameClassAndValue(ContextTag0))
            {
                responseData.ReadEncodedValue(); // version
            }

            responseData.ReadEncodedValue(); // responderID
            responseData.ReadEncodedValue(); // producedAt
            var ids = new List<OcspCertificateId>();
            var responses = responseData.ReadSequence();
            while (responses.HasData)
            {
                var certificateId = responses.ReadSequence().ReadSequence();
                var algorithm = certificateId.ReadSequence().ReadObjectIdentifier();
                var nameHash = certificateId.ReadOctetString();
                certificateId.ReadOctetString(); // issuerKeyHash
                ids.Add(new OcspCertificateId(algorithm, nameHash, certificateId.ReadIntegerBytes().ToArray()));
            }

            basic.ReadEncodedValue(); // signatureAlgorithm
            basic.ReadEncodedValue(); // signature
            var certificates = new List<byte[]>();
            if (basic.HasData && basic.PeekTag().HasSameClassAndValue(ContextTag0))
            {
                var sequence = basic.ReadSequence(ContextTag0).ReadSequence();
                while (sequence.HasData)
                {
                    certificates.Add(sequence.ReadEncodedValue().ToArray());
                }
            }

            return new OcspEntry(data, Successful: true, ids, certificates);
        }
        catch (AsnContentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether a certificate ends a chain: it is self-issued, and nothing says that another key signed it. An authority that
    /// renews its key also issues certificates with its own name, signed by its other key: they have an issuer
    /// (RFC 5280, 3.2). The signature alone does not tell them apart: it can use an algorithm that is not supported.
    /// </summary>
    private bool IsRoot(X509Certificate2 certificate)
    {
        if (!certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData))
            return false;

        if (X509Signature.IsSignedBy(certificate, certificate))
            return true;

        if (GetAuthorityKeyIdentifier(certificate) is { } authorityKeyIdentifier && GetSubjectKeyIdentifier(certificate) is { } subjectKeyIdentifier)
            return authorityKeyIdentifier.AsSpan().SequenceEqual(subjectKeyIdentifier);

        return FindIssuer(certificate) is not { } issuer || !X509Signature.IsSignedBy(certificate, issuer);
    }

    private static byte[]? GetAuthorityKeyIdentifier(X509Certificate2 certificate)
    {
        try
        {
            if (X509CertificateReader.GetExtensions(certificate)[AuthorityKeyIdentifierOid] is not { } extension)
                return null;

            return new X509AuthorityKeyIdentifierExtension(extension.RawData).KeyIdentifier?.ToArray();
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static byte[]? GetSubjectKeyIdentifier(X509Certificate2 certificate)
    {
        try
        {
            if (X509CertificateReader.GetExtensions(certificate)[SubjectKeyIdentifierOid] is not { } extension)
                return null;

            return new X509SubjectKeyIdentifierExtension(extension, extension.Critical).SubjectKeyIdentifierBytes.ToArray();
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>The HTTP addresses of the OCSP responders or of the issuers of a certificate (RFC 5280, 4.2.2.1).</summary>
    private static List<Uri> GetAuthorityInformationAccess(X509Certificate2 certificate, bool ocsp)
    {
        var result = new List<Uri>();
        try
        {
            if (X509CertificateReader.GetExtensions(certificate)[AuthorityInformationAccessOid] is not { } extension)
                return result;

            var access = new X509AuthorityInformationAccessExtension(extension.RawData, extension.Critical);
            AddHttpUris(result, ocsp ? access.EnumerateOcspUris() : access.EnumerateCAIssuersUris());
        }
        catch (CryptographicException)
        {
            // An extension that cannot be read has no address
        }

        return result;
    }

    /// <summary>The HTTP addresses of the full names of the distribution points of a certificate (RFC 5280, 4.2.1.13).</summary>
    internal static List<Uri> GetCrlDistributionPoints(X509Certificate2 certificate)
    {
        var result = new List<Uri>();
        try
        {
            if (X509CertificateReader.GetExtensions(certificate)[CrlDistributionPointsOid] is not { } extension)
                return result;

            var values = new List<string>();
            var points = new AsnReader(extension.RawData, AsnEncodingRules.BER).ReadSequence();
            while (points.HasData)
            {
                var point = points.ReadSequence();
                if (!point.HasData || !point.PeekTag().HasSameClassAndValue(ContextTag0))
                    continue;

                // distributionPoint [0] is a CHOICE, explicitly tagged; its fullName [0] is GeneralNames, implicitly tagged
                var name = point.ReadSequence(ContextTag0);
                if (!name.HasData || !name.PeekTag().HasSameClassAndValue(ContextTag0))
                    continue;

                var fullName = name.ReadSequence(ContextTag0);
                while (fullName.HasData)
                {
                    if (fullName.PeekTag().HasSameClassAndValue(UriTag))
                    {
                        values.Add(fullName.ReadCharacterString(UniversalTagNumber.IA5String, UriTag));
                    }
                    else
                    {
                        fullName.ReadEncodedValue();
                    }
                }
            }

            AddHttpUris(result, values);
        }
        catch (Exception ex) when (ex is AsnContentException or CryptographicException)
        {
            // An extension that cannot be read has no address
        }

        return result;
    }

    private static void AddHttpUris(List<Uri> result, IEnumerable<string> values)
    {
        foreach (var value in values)
        {
            if (result.Count >= MaxAddresses)
                return;

            if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && !result.Contains(uri))
            {
                result.Add(uri);
            }
        }
    }

    private HttpClient Client => _client ?? (_ownedClient ??= new HttpClient());

    private async Task<byte[]> GetAsync(Uri uri, int maxSize, CancellationToken cancellationToken)
    {
        using var request = BoundedHttpClient.CreateRequest(Client, HttpMethod.Get, uri);
        var (_, response) = await BoundedHttpClient.SendAsync(Client, request, maxSize, requireSuccess: true, cancellationToken).ConfigureAwait(false);
        return response;
    }

    private async Task<byte[]> PostOcspRequestAsync(Uri uri, byte[] ocspRequest, CancellationToken cancellationToken)
    {
        using var request = BoundedHttpClient.CreateRequest(Client, HttpMethod.Post, uri, new ByteArrayContent(ocspRequest));
        request.Content!.Headers.ContentType = new MediaTypeHeaderValue("application/ocsp-request");
        var (_, response) = await BoundedHttpClient.SendAsync(Client, request, MaxResponseSize, requireSuccess: true, cancellationToken).ConfigureAwait(false);
        return response;
    }

    internal sealed record CrlEntry(byte[] Data, byte[]? Issuer)
    {
        private readonly Lazy<CertificateRevocationListData?> _content = new(() => CertificateRevocationListData.TryRead(Data));

        /// <summary>Gets the revoked certificates and the validity of the list, read when they are needed; <see langword="null"/> when they cannot be read.</summary>
        public CertificateRevocationListData? Content => _content.Value;
    }

    internal sealed record OcspEntry(byte[] Data, bool Successful, List<OcspCertificateId> CertificateIds, List<byte[]> Certificates)
    {
        private readonly Lazy<OcspResponseData?> _content = new(() => OcspResponseData.TryRead(Data));

        /// <summary>Gets the single responses, read when they are needed; <see langword="null"/> when they cannot be read.</summary>
        public OcspResponseData? Content => _content.Value;
    }

    internal sealed record OcspCertificateId(string HashAlgorithm, byte[] IssuerNameHash, byte[] SerialNumber);
}
