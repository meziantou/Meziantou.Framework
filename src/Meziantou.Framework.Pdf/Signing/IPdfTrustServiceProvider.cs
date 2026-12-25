using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// Gives the trust service that issued a certificate, such as a qualified certificate authority of a trusted list
/// (ETSI TS 119 612), and its status at a time. <see cref="PdfSignatureVerifier"/> asks the providers of
/// <see cref="PdfSignatureVerificationOptions.TrustServiceProviders"/> for the certificates of the signers and of the time
/// stamp authorities, trusts the anchors they return, and reports the service in <see cref="PdfSignatureInfo.TrustService"/>.
/// </summary>
/// <remarks><c>Meziantou.Framework.Pdf.TrustedLists</c> implements it with the trusted lists of the European Union.</remarks>
public interface IPdfTrustServiceProvider
{
    /// <summary>Gets the trust service that issued a certificate, or the service whose certificate it is, and its status at a time.</summary>
    /// <param name="certificate">The certificate: the certificate of a signer or of a time stamp authority.</param>
    /// <param name="otherCertificates">The other certificates the chain of the certificate can be built with: those of the signature and of the document.</param>
    /// <param name="time">The time the certificate is checked at: the time of the time stamp of the signature, or the verification time.</param>
    /// <returns>The trust service and its status, or <see langword="null"/> when no service of the provider issued the certificate.</returns>
    /// <remarks>
    /// The provider gives a service that fits the certificate, such as a time stamp authority for a certificate with the
    /// <c>id-kp-timeStamping</c> extended key usage only. The verifier ignores a time stamp authority (<c>TSA</c>) for the
    /// certificate of a signer.
    /// </remarks>
    PdfTrustServiceStatus? GetTrustService(X509Certificate2 certificate, IReadOnlyCollection<X509Certificate2> otherCertificates, DateTimeOffset time);
}
