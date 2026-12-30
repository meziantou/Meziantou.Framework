using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// Finds the certificate of the responder that signed an OCSP response, when it is the issuer of the certificate or a
/// responder the issuer delegated: a certificate of the issuer with the <c>id-kp-OCSPSigning</c> extended key usage,
/// valid when the response was produced (RFC 6960, 4.2.2.2). The certificates are found by the name or the key the
/// response gives, and those the issuer did not delegate are discarded once for all the responses.
/// </summary>
/// <param name="checker">Checks the signatures.</param>
/// <param name="includeIssuer">Whether the issuer is tried after the certificates.</param>
internal sealed class OcspResponderFinder(EvidenceSignatureChecker checker, bool includeIssuer)
{
    private const string OcspSigningOid = "1.3.6.1.5.5.7.3.9";

    private readonly List<X509Certificate2> _certificates = [];
    private readonly Dictionary<byte[], List<X509Certificate2>> _certificatesByName = new(ByteArrayComparer.Instance);
    private readonly Dictionary<byte[], List<X509Certificate2>> _certificatesByKeyHash = new(ByteArrayComparer.Instance);
    private readonly Dictionary<(string Issuer, List<X509Certificate2> Certificates), CandidateGroup> _groups = [];

    // The answer does not depend on the single response: it is kept for the others
    private readonly Dictionary<(OcspResponseData Ocsp, string Issuer), Search> _searches = [];
    private int _keyHashCount;

    /// <summary>Gets the number of certificates that were added.</summary>
    public int Count => _certificates.Count;

    /// <summary>Adds a certificate, which is tried after the others.</summary>
    public void Add(X509Certificate2 certificate)
    {
        _certificates.Add(certificate);
        GetCertificates(_certificatesByName, certificate.SubjectName.RawData).Add(certificate);
    }

    /// <summary>The certificate of the responder of a response whose signature is valid; <see langword="null"/> when there is none.</summary>
    /// <param name="ocsp">The response.</param>
    /// <param name="issuer">The issuer of the certificates the response is about.</param>
    /// <param name="issuerDigest">The digest of the issuer.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    public X509Certificate2? Find(OcspResponseData ocsp, X509Certificate2 issuer, string issuerDigest, CancellationToken cancellationToken)
    {
        IndexKeyHashes(ocsp);
        if (!_searches.TryGetValue((ocsp, issuerDigest), out var search))
        {
            var certificates = ocsp.ResponderName is { } name ? GetCertificates(_certificatesByName, name) : GetCertificates(_certificatesByKeyHash, ocsp.ResponderKeyHash!);
            if (!_groups.TryGetValue((issuerDigest, certificates), out var group))
            {
                group = new CandidateGroup(certificates);
                _groups.Add((issuerDigest, certificates), group);
            }

            search = new Search(group);
            _searches.Add((ocsp, issuerDigest), search);
        }

        if (search.Responder is not null)
            return search.Responder;

        // The certificates that were added since the last search are the only ones to try
        search.Group.Update(issuer);
        while (search.Next < search.Group.Candidates.Count)
        {
            var candidate = search.Group.Candidates[search.Next++];
            if (IsResponder(ocsp, candidate, issuer, cancellationToken))
                return search.Responder = candidate.Certificate;
        }

        if (includeIssuer && !search.IsIssuerTried)
        {
            search.IsIssuerTried = true;
            if (IdentifiesResponder(ocsp, issuer) && checker.IsSignedBy(ocsp, issuer, cancellationToken))
                return search.Responder = issuer;
        }

        return null;
    }

    private bool IsResponder(OcspResponseData ocsp, Candidate candidate, X509Certificate2 issuer, CancellationToken cancellationToken)
    {
        if (candidate.IsIssuer)
            return checker.IsSignedBy(ocsp, candidate.Certificate, cancellationToken);

        var producedAt = ocsp.ProducedAt.UtcDateTime;
        if (candidate.IsIssued == false || candidate.NotBefore > producedAt || producedAt > candidate.NotAfter || !checker.IsSignedBy(ocsp, candidate.Certificate, cancellationToken))
            return false;

        return candidate.IsIssued ??= checker.IsSignedBy(candidate.Certificate, issuer, cancellationToken);
    }

    private static bool IdentifiesResponder(OcspResponseData ocsp, X509Certificate2 certificate)
        => ocsp.ResponderName is { } name ? name.AsSpan().SequenceEqual(certificate.SubjectName.RawData) : ocsp.ResponderKeyHash.AsSpan().SequenceEqual(RevocationReader.GetKeyHash(certificate));

    /// <summary>Most responders are identified by their name: the digests of the keys are computed for the other ones only.</summary>
    private void IndexKeyHashes(OcspResponseData ocsp)
    {
        if (ocsp.ResponderName is not null)
            return;

        for (; _keyHashCount < _certificates.Count; _keyHashCount++)
        {
            var certificate = _certificates[_keyHashCount];
            GetCertificates(_certificatesByKeyHash, RevocationReader.GetKeyHash(certificate)).Add(certificate);
        }
    }

    private static List<X509Certificate2> GetCertificates(Dictionary<byte[], List<X509Certificate2>> index, byte[] key)
    {
        if (!index.TryGetValue(key, out var result))
        {
            result = [];
            index.Add(key, result);
        }

        return result;
    }

    private static bool HasOcspSigningUsage(X509Certificate2 certificate)
    {
        try
        {
            foreach (var extension in X509CertificateReader.GetExtensions(certificate))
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

    /// <summary>The certificates with the name or the key of a responder that can answer for an issuer.</summary>
    private sealed class CandidateGroup(List<X509Certificate2> certificates)
    {
        private int _count;

        public List<Candidate> Candidates { get; } = [];

        public void Update(X509Certificate2 issuer)
        {
            for (; _count < certificates.Count; _count++)
            {
                var certificate = certificates[_count];
                var isIssuer = SignatureTrustEvaluator.IsSameAuthority(certificate, issuer);
                if (isIssuer || (certificate.IssuerName.RawData.AsSpan().SequenceEqual(issuer.SubjectName.RawData) && HasOcspSigningUsage(certificate)))
                {
                    Candidates.Add(new Candidate(certificate, isIssuer, certificate.NotBefore.ToUniversalTime(), certificate.NotAfter.ToUniversalTime()));
                }
            }
        }
    }

    private sealed class Candidate(X509Certificate2 certificate, bool isIssuer, DateTime notBefore, DateTime notAfter)
    {
        public X509Certificate2 Certificate { get; } = certificate;

        public bool IsIssuer { get; } = isIssuer;

        public DateTime NotBefore { get; } = notBefore;

        public DateTime NotAfter { get; } = notAfter;

        /// <summary>Gets or sets whether the key of the issuer signed the certificate; <see langword="null"/> when it was not checked.</summary>
        public bool? IsIssued { get; set; }
    }

    private sealed class Search(CandidateGroup group)
    {
        public CandidateGroup Group { get; } = group;

        /// <summary>Gets or sets the index of the next candidate to try.</summary>
        public int Next { get; set; }

        public bool IsIssuerTried { get; set; }

        public X509Certificate2? Responder { get; set; }
    }
}
