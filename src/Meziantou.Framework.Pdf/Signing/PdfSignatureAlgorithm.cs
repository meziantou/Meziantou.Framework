namespace Meziantou.Framework.Pdf.Signing;

/// <summary>The algorithm of the signature value of a signature, given by the key of the certificate of the signer and <see cref="PdfSignatureOptions.RsaSignaturePadding"/>.</summary>
public enum PdfSignatureAlgorithm
{
    /// <summary>RSA with the PKCS #1 v1.5 padding (RSASSA-PKCS1-v1_5, RFC 8017, 8.2).</summary>
    RsaPkcs1,

    /// <summary>RSA with the PSS padding (RSASSA-PSS, RFC 8017, 8.1): MGF1 with the digest algorithm, and a salt of the length of the digest (RFC 4055, 3.1).</summary>
    RsaPss,

    /// <summary>ECDSA (FIPS 186-5).</summary>
    Ecdsa,
}
