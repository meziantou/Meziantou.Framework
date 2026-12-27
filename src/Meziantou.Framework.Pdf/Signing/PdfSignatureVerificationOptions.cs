using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// The options of the trust checks of <see cref="PdfSignatureVerifier.Verify(byte[], PdfReadOptions?, PdfSignatureVerificationOptions)"/>:
/// the trust anchors the certificate chains of the signers and of the time stamp authorities are built to, and the
/// revocation checks of their certificates.
/// </summary>
/// <remarks>
/// The chain of a signer is checked at the time of the time stamp of its signature when the time stamp is valid and
/// its authority is trusted, and at <see cref="VerificationTime"/> otherwise. The revocation of each certificate of the
/// chain is checked with the OCSP responses and the revocation lists the document embeds: those of the document
/// security store (ISO 32000-2, 12.8.4.3), and those of the <c>adbe-revocationInfoArchival</c> attribute of the signature.
/// Nothing is downloaded unless <see cref="CheckRevocationOnline"/> is set.
/// </remarks>
public sealed class PdfSignatureVerificationOptions
{
    /// <summary>
    /// Gets the trusted root certificates, for <see cref="X509ChainTrustMode.CustomRootTrust"/>. The list is the one of the
    /// signers and of the time stamp authorities: a root added for the time stamps is trusted for the signers too.
    /// </summary>
    public X509Certificate2Collection TrustedRoots { get; } = [];

    /// <summary>Gets the other certificates the chains can be built with, such as intermediate certificate authorities the document does not embed.</summary>
    public X509Certificate2Collection ExtraCertificates { get; } = [];

    /// <summary>
    /// Gets the providers of the trust services that issued the certificates, such as the trusted lists of
    /// <c>Meziantou.Framework.Pdf.TrustedLists</c>. The first provider that knows the issuer of a certificate gives its
    /// service: its trust anchors are trusted with <see cref="X509ChainTrustMode.CustomRootTrust"/> when its status is
    /// granted at the time of the check, and the service is reported in <see cref="PdfSignatureInfo.TrustService"/>.
    /// </summary>
    public IList<IPdfTrustServiceProvider> TrustServiceProviders { get; } = [];

    /// <summary>
    /// Gets how the root of a chain is trusted: <see cref="X509ChainTrustMode.CustomRootTrust"/> (the default) trusts
    /// <see cref="TrustedRoots"/> only, <see cref="X509ChainTrustMode.System"/> trusts the roots of the system.
    /// </summary>
    public X509ChainTrustMode TrustMode { get; init; } = X509ChainTrustMode.CustomRootTrust;

    /// <summary>
    /// Gets a value indicating whether the revocation of the certificates that the data of the document does not cover is
    /// checked online by the system, and the missing certificates downloaded. The default is <see langword="false"/>:
    /// the verification is offline.
    /// </summary>
    public bool CheckRevocationOnline { get; init; }

    /// <summary>Gets the time the signatures without a trusted time stamp are checked at; <see langword="null"/> (the default) for the current time.</summary>
    public DateTimeOffset? VerificationTime { get; init; }
}
