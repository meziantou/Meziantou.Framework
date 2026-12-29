using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// Checks the signatures of the revocation data of a document. The number of the checks is limited: each revocation list
/// and each OCSP response can have to be checked with many certificates, which the document gives too.
/// </summary>
internal sealed class EvidenceSignatureChecker(int maxChecks = EvidenceSignatureChecker.DefaultMaxChecks)
{
    /// <summary>The maximum number of signatures that are checked for a document.</summary>
    public const int DefaultMaxChecks = 20_000;

    // By the revocation list and the digest of the issuer
    private readonly Dictionary<(CertificateRevocationListData Crl, string Issuer), bool> _signedCrls = [];

    /// <summary>Gets the number of signatures that were checked.</summary>
    public int Count { get; private set; }

    /// <summary>Gets a value indicating whether a signature was not checked because of the limit: the evidence is then not complete.</summary>
    public bool IsLimitReached { get; private set; }

    /// <summary>Whether the key of a certificate signed an OCSP response.</summary>
    public bool IsSignedBy(OcspResponseData ocsp, X509Certificate2 signer, CancellationToken cancellationToken) => CanCheck(cancellationToken) && ocsp.IsSignedBy(signer);

    /// <summary>Whether the key of an issuer signed a certificate.</summary>
    public bool IsSignedBy(X509Certificate2 certificate, X509Certificate2 issuer, CancellationToken cancellationToken) => CanCheck(cancellationToken) && X509Signature.IsSignedBy(certificate, issuer);

    /// <summary>Whether the key of an issuer signed a revocation list, checked once for all the certificates and the signatures.</summary>
    public bool IsSignedBy(CertificateRevocationListData crl, X509Certificate2 issuer, string issuerDigest, CancellationToken cancellationToken)
    {
        if (!_signedCrls.TryGetValue((crl, issuerDigest), out var result))
        {
            result = CanCheck(cancellationToken) && crl.IsSignedBy(issuer);
            _signedCrls.Add((crl, issuerDigest), result);
        }

        return result;
    }

    private bool CanCheck(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Count >= maxChecks)
        {
            IsLimitReached = true;
            return false;
        }

        Count++;
        return true;
    }
}
