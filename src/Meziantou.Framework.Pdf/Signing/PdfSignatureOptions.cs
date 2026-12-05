using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>The options of a signature: the certificate, the information of the signature dictionary and the time stamp of PAdES B-T.</summary>
public sealed class PdfSignatureOptions
{
    /// <summary>Initializes a new instance of the <see cref="PdfSignatureOptions"/> class.</summary>
    /// <param name="certificate">The certificate of the signer (RSA or ECDSA), with its private key to sign with <see cref="PdfSigner.Sign"/> and <see cref="PdfSigner.SignAsync"/>.</param>
    /// <remarks>
    /// Without private key, the certificate signs with <see cref="PdfSigner.PrepareSignature"/> and
    /// <see cref="PdfSigner.CompleteSignatureAsync"/>, which give the data to sign to the application and take the signature value back.
    /// </remarks>
    public PdfSignatureOptions(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        Certificate = certificate;
    }

    /// <summary>Initializes a new instance of the <see cref="PdfSignatureOptions"/> class for a key the process does not hold.</summary>
    /// <param name="certificate">The certificate of the signer (RSA or ECDSA): its public key checks the signature values of the external signer.</param>
    /// <param name="externalSigner">The signer that computes the signature values with the private key of the certificate, such as a cloud key management service or a hardware security module.</param>
    public PdfSignatureOptions(X509Certificate2 certificate, PdfExternalSigner externalSigner)
        : this(certificate)
    {
        ArgumentNullException.ThrowIfNull(externalSigner);
        ExternalSigner = externalSigner;
    }

    /// <summary>Gets the certificate of the signer.</summary>
    public X509Certificate2 Certificate { get; }

    /// <summary>Gets the signer that computes the signature value, or <see langword="null"/> when the private key of <see cref="Certificate"/> computes it.</summary>
    public PdfExternalSigner? ExternalSigner { get; }

    /// <summary>Gets the other certificates of the chain of the signer, which the signature embeds so that it can be validated.</summary>
    public X509Certificate2Collection Certificates { get; } = [];

    /// <summary>Gets the digest algorithm. The default is SHA-256.</summary>
    public HashAlgorithmName HashAlgorithm { get; init; } = HashAlgorithmName.SHA256;

    /// <summary>
    /// Gets the padding of an RSA signature: <see cref="RSASignaturePadding.Pkcs1"/> or <see cref="RSASignaturePadding.Pss"/>
    /// (RSASSA-PSS with MGF1 and a salt of the length of the digest, RFC 4055). <see langword="null"/> (the default) is
    /// PKCS #1 v1.5; it must be <see langword="null"/> for an ECDSA key.
    /// </summary>
    public RSASignaturePadding? RsaSignaturePadding { get; init; }

    /// <summary>
    /// Gets the name of the signature field. The default is <c>Signature</c> followed by the first number not used. An
    /// existing signature field that is not signed yet is signed; the name of any other field cannot be used.
    /// </summary>
    public string? FieldName { get; init; }

    /// <summary>
    /// Gets the changes the signature allows after it, for a certification signature (ISO 32000-2, 12.8.2.2, DocMDP);
    /// <see langword="null"/> (the default) for an approval signature. A certification signature is the first signature
    /// of a document.
    /// </summary>
    public PdfCertificationLevel? Certification { get; init; }

    /// <summary>
    /// Gets the fields the signature locks (ISO 32000-2, 12.8.2.4, FieldMDP); <see langword="null"/> (the default) for
    /// the lock of the signature field when it has one, or no lock.
    /// </summary>
    public PdfFieldLock? FieldLock { get; init; }

    /// <summary>Gets the widget of a visible signature; <see langword="null"/> (the default) for an invisible signature on the first page.</summary>
    public PdfSignatureAppearance? Appearance { get; init; }

    /// <summary>Gets the name of the signer (<c>/Name</c>), when it is not the name of the certificate.</summary>
    public string? SignerName { get; init; }

    /// <summary>Gets the reason of the signature (<c>/Reason</c>), such as "I approve this document".</summary>
    public string? Reason { get; init; }

    /// <summary>Gets the place of the signature (<c>/Location</c>).</summary>
    public string? Location { get; init; }

    /// <summary>Gets the contact information of the signer (<c>/ContactInfo</c>).</summary>
    public string? ContactInfo { get; init; }

    /// <summary>Gets the time of the signature the signer claims (<c>/M</c>). The default is the current time.</summary>
    public DateTimeOffset? SigningTime { get; init; }

    /// <summary>
    /// Gets the URL of the RFC 3161 time stamp authority that stamps the signature, for PAdES B-T; <see langword="null"/>
    /// (the default) for PAdES B-B, a signature without time stamp.
    /// </summary>
    public Uri? TimestampAuthority { get; init; }

    /// <summary>
    /// Gets the time stamp authorities asked in order when <see cref="TimestampAuthority"/> does not give a time stamp:
    /// it cannot be reached, it answers with an error, or its response is not valid.
    /// </summary>
    public IList<Uri> FallbackTimestampAuthorities { get; } = [];

    /// <summary>
    /// Gets a value indicating whether the signature is made without time stamp (PAdES B-B) when no time stamp authority
    /// gives one, instead of throwing; <see cref="PdfSignatureResult.TimestampFailures"/> reports the failures. The
    /// default is <see langword="false"/>.
    /// </summary>
    public bool ContinueWithoutTimestamp { get; init; }

    /// <summary>Gets the client the time stamp requests are sent with; <see langword="null"/> for a client of the library.</summary>
    public HttpClient? HttpClient { get; init; }

    /// <summary>The time stamp authorities, in the order they are asked.</summary>
    internal List<Uri> GetTimestampAuthorities() => TimestampAuthority is null ? [.. FallbackTimestampAuthorities] : [TimestampAuthority, .. FallbackTimestampAuthorities];

    /// <summary>Gets the bytes reserved for the signature in the file; 0 (the default) for a size computed from the certificates and the time stamp.</summary>
    public int ReservedSize
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    }
}
