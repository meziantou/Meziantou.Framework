using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// The data a signature value is computed on, for a key outside the process (<see cref="PdfExternalSigner"/>,
/// <see cref="PdfPreparedSignature"/>): the DER encoding of the signed attributes of the CMS signature (RFC 5652, 5.4),
/// its digest, and the algorithms to sign it with.
/// </summary>
/// <remarks>
/// Sign either <see cref="Data"/> (a service that hashes the data itself) or <see cref="Hash"/> (a service that signs a
/// digest): the signature is the same. <see cref="Hash"/> is the bare digest, not a PKCS #1 <c>DigestInfo</c>.
/// </remarks>
public sealed class PdfSignatureRequest
{
    internal PdfSignatureRequest(X509Certificate2 certificate, byte[] data, HashAlgorithmName hashAlgorithm, PdfSignatureAlgorithm signatureAlgorithm)
    {
        Certificate = certificate;
        Data = data;
        HashAlgorithm = hashAlgorithm;
        SignatureAlgorithm = signatureAlgorithm;
        Hash = CmsSignature.Hash(hashAlgorithm, data, []);
    }

    /// <summary>Gets the certificate of the signer: the signature value must be computed with its private key.</summary>
    public X509Certificate2 Certificate { get; }

    /// <summary>Gets the data to sign: the DER encoding of the signed attributes of the CMS signature.</summary>
    public ReadOnlyMemory<byte> Data { get; }

    /// <summary>Gets the digest of <see cref="Data"/> with <see cref="HashAlgorithm"/>, for the services that sign a digest.</summary>
    public ReadOnlyMemory<byte> Hash { get; }

    /// <summary>Gets the digest algorithm: SHA-256, SHA-384 or SHA-512.</summary>
    public HashAlgorithmName HashAlgorithm { get; }

    /// <summary>Gets the algorithm of the signature value.</summary>
    public PdfSignatureAlgorithm SignatureAlgorithm { get; }

    /// <summary>Gets the padding of an RSA signature, or <see langword="null"/> for an ECDSA signature.</summary>
    public RSASignaturePadding? RsaSignaturePadding => SignatureAlgorithm switch
    {
        PdfSignatureAlgorithm.RsaPkcs1 => RSASignaturePadding.Pkcs1,
        PdfSignatureAlgorithm.RsaPss => RSASignaturePadding.Pss,
        _ => null,
    };
}
