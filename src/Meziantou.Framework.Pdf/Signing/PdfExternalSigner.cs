namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// Computes the signature value of a signature with a key the process does not hold: a key of a cloud key management
/// service, of a hardware security module or of a remote signing service. Set it with
/// <see cref="PdfSignatureOptions(System.Security.Cryptography.X509Certificates.X509Certificate2, PdfExternalSigner)"/>.
/// </summary>
/// <remarks>
/// The library checks the signature value with the public key of the certificate before it embeds it, so that a wrong
/// key, algorithm or encoding gives a <see cref="System.Security.Cryptography.CryptographicException"/> instead of an
/// invalid signature. An ECDSA signature value can be in the IEEE P1363 format (r and s concatenated, as
/// <see cref="System.Security.Cryptography.ECDsa.SignHash(byte[])"/> gives it) or DER encoded (RFC 3279): CMS needs DER,
/// and the library converts it.
/// </remarks>
public abstract class PdfExternalSigner
{
    /// <summary>Computes the signature value of the data of a request with the private key of its certificate.</summary>
    /// <param name="request">The data to sign, its digest and the algorithms.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The signature value: the RSA signature, or the ECDSA signature in the IEEE P1363 format or DER encoded.</returns>
    public abstract ValueTask<byte[]> SignAsync(PdfSignatureRequest request, CancellationToken cancellationToken);

    /// <summary>Creates an external signer from a function that computes the signature value.</summary>
    /// <param name="sign">The function that computes the signature value of a request.</param>
    /// <returns>The external signer.</returns>
    public static PdfExternalSigner Create(Func<PdfSignatureRequest, CancellationToken, ValueTask<byte[]>> sign)
    {
        ArgumentNullException.ThrowIfNull(sign);
        return new DelegateSigner(sign);
    }

    private sealed class DelegateSigner(Func<PdfSignatureRequest, CancellationToken, ValueTask<byte[]>> sign) : PdfExternalSigner
    {
        public override ValueTask<byte[]> SignAsync(PdfSignatureRequest request, CancellationToken cancellationToken) => sign(request, cancellationToken);
    }
}
