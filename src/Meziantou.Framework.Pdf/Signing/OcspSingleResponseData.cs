using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>A single response of an OCSP response (RFC 6960, 4.2.1).</summary>
internal sealed record OcspSingleResponseData(string HashAlgorithm, byte[] IssuerNameHash, byte[] IssuerKeyHash, byte[] SerialNumber, OcspCertificateStatus Status, DateTimeOffset? RevocationTime, DateTimeOffset ThisUpdate, DateTimeOffset? NextUpdate)
{
    /// <summary>
    /// The status of the certificate at a time: revoked at or before it; good when the response covers the time (it was
    /// issued after it, or its next update is after it) or revokes the certificate later; unknown otherwise.
    /// </summary>
    public PdfRevocationStatus GetStatus(DateTimeOffset time) => Status switch
    {
        OcspCertificateStatus.Revoked => RevocationTime <= time ? PdfRevocationStatus.Revoked : PdfRevocationStatus.Good,
        OcspCertificateStatus.Good when (NextUpdate ?? ThisUpdate) >= time => PdfRevocationStatus.Good,
        _ => PdfRevocationStatus.Unknown,
    };

    /// <summary>Whether the single response is for a certificate of an issuer: the digests of the name and of the key of the issuer (RFC 6960, 4.1.1).</summary>
    public bool IdentifiesIssuer(X509Certificate2 issuer)
    {
        var nameHash = RevocationReader.Hash(HashAlgorithm, issuer.SubjectName.RawData);
        var keyHash = RevocationReader.Hash(HashAlgorithm, issuer.PublicKey.EncodedKeyValue.RawData);
        return nameHash is not null && keyHash is not null && nameHash.AsSpan().SequenceEqual(IssuerNameHash) && keyHash.AsSpan().SequenceEqual(IssuerKeyHash);
    }
}
