using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// A signature of a document, as <see cref="PdfSignatureVerifier"/> found and checked it: the integrity of the bytes it
/// covers, the cryptographic signature, the time stamp and the information of the signature dictionary.
/// </summary>
/// <remarks>
/// <see cref="IsValid"/> does not decide whether the signer is trusted. Verify the file with
/// <see cref="PdfSignatureVerificationOptions"/> to build the chain of <see cref="Certificate"/> to the trust anchors of
/// the application and to check the revocation of its certificates (<see cref="IsTrusted"/>, <see cref="ChainStatus"/>,
/// <see cref="RevocationStatus"/>), or build it with <see cref="X509Chain"/> and the policy of the application.
/// </remarks>
public sealed class PdfSignatureInfo
{
    internal PdfSignatureInfo()
    {
    }

    /// <summary>Gets the fully qualified name of the signature field in the document. The field can be renamed after the signature, which <see cref="Modifications"/> reports.</summary>
    public string FieldName { get; internal set; } = "";

    /// <summary>Gets the format of the signature (<c>/SubFilter</c>): <c>ETSI.CAdES.detached</c>, <c>adbe.pkcs7.detached</c>, <c>adbe.pkcs7.sha1</c> or <c>ETSI.RFC3161</c>.</summary>
    public string? SubFilter { get; internal set; }

    /// <summary>Gets a value indicating whether the signature is a document time stamp (<c>ETSI.RFC3161</c>), not the signature of a person: it proves that the document existed at <see cref="TimestampTime"/>, not that somebody agrees with it.</summary>
    public bool IsDocumentTimestamp => SubFilter == "ETSI.RFC3161";

    /// <summary>Gets the name of the signer (<c>/Name</c>), as it was signed.</summary>
    public string? SignerName { get; internal set; }

    /// <summary>Gets the reason of the signature (<c>/Reason</c>).</summary>
    public string? Reason { get; internal set; }

    /// <summary>Gets the place of the signature (<c>/Location</c>).</summary>
    public string? Location { get; internal set; }

    /// <summary>Gets the contact information of the signer (<c>/ContactInfo</c>).</summary>
    public string? ContactInfo { get; internal set; }

    /// <summary>Gets the time of the signature the signer claims (<c>/M</c>): it is not proven, unlike <see cref="TimestampTime"/>.</summary>
    public DateTimeOffset? SigningTime { get; internal set; }

    /// <summary>Gets the certificate of the signer, or of the time stamp authority of a document time stamp.</summary>
    public X509Certificate2? Certificate { get; internal set; }

    /// <summary>Gets the certificates the signature embeds.</summary>
    public X509Certificate2Collection Certificates { get; } = [];

    /// <summary>Gets the byte ranges of the file the signature covers: offsets and lengths.</summary>
    public IReadOnlyList<(long Offset, long Length)> ByteRanges { get; internal set; } = [];

    /// <summary>Gets a value indicating whether the signature covers the whole file: no revision was appended after it.</summary>
    public bool CoversWholeDocument { get; internal set; }

    /// <summary>Gets a value indicating whether the bytes the signature covers are those that were signed: their digest matches.</summary>
    public bool IsDocumentIntact { get; internal set; }

    /// <summary>Gets a value indicating whether the cryptographic signature is valid for the certificate of the signer.</summary>
    public bool IsSignatureValid { get; internal set; }

    /// <summary>Gets the time of the time stamp of the signature (PAdES B-T), the earliest valid one when it has several, or of a document time stamp.</summary>
    public DateTimeOffset? TimestampTime { get; internal set; }

    /// <summary>Gets a value indicating whether the time stamps are valid, all of them: <see langword="null"/> for a signature without time stamp.</summary>
    public bool? IsTimestampValid { get; internal set; }

    /// <summary>
    /// Gets a value indicating whether the ESS signing certificate attribute (RFC 5035) identifies <see cref="Certificate"/>:
    /// <see langword="null"/> when the signature has no such attribute and its format does not require it. A PAdES
    /// signature (<c>ETSI.CAdES.detached</c>) requires it.
    /// </summary>
    public bool? IsSigningCertificateValid { get; internal set; }

    /// <summary>Gets the changes the signature allows after it when it is a certification signature (DocMDP), or <see langword="null"/>.</summary>
    public PdfCertificationLevel? CertificationLevel { get; internal set; }

    /// <summary>Gets the fields the signature locks (FieldMDP), or <see langword="null"/>.</summary>
    public PdfFieldLock? FieldLock { get; internal set; }

    /// <summary>
    /// Gets the objects the revisions appended after the signature added or changed; empty when the signature covers the
    /// whole document, or is not intact or not cryptographically valid: the changes are not compared then. It is a summary
    /// of the changes for the application to review, built from the structure of the document, not a proof that the
    /// document shows the same content.
    /// </summary>
    public IReadOnlyList<PdfModification> Modifications { get; internal set; } = [];

    /// <summary>
    /// Gets a value indicating whether the <see cref="Modifications"/> are allowed by the certification level and the
    /// field lock of the signature. Without certification and lock, every change is allowed: check <see cref="CoversWholeDocument"/>.
    /// The changes made after a signature that is not intact or not cryptographically valid are not permitted.
    /// </summary>
    public bool AreModificationsPermitted { get; internal set; } = true;

    /// <summary>Gets the reason the signature could not be checked, or <see langword="null"/>.</summary>
    public string? Error { get; internal set; }

    /// <summary>
    /// Gets a value indicating whether the signature is valid: intact, cryptographically valid, with a valid time stamp
    /// when it has one, an ESS signing certificate that identifies the certificate of the signer when it has one, and no
    /// change after it that its certification or its field lock forbids.
    /// </summary>
    public bool IsValid => Error is null && IsDocumentIntact && IsSignatureValid && IsTimestampValid is null or true && IsSigningCertificateValid is null or true && AreModificationsPermitted;

    /// <summary>
    /// Gets a value indicating whether the certificate of the signer is trusted: its chain is built to a trusted root
    /// without error at <see cref="ValidationTime"/>, no certificate of the chain is revoked, and its usages allow the
    /// signature of a document.
    /// <see langword="null"/> when the file was verified without <see cref="PdfSignatureVerificationOptions"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The usages of the certificate do not allow it when it has a key usage without <c>digitalSignature</c> and
    /// <c>nonRepudiation</c>, or an extended key usage with no other purpose than the servers, the time stamps or the OCSP
    /// responses, with or without the clients: <see cref="ChainStatus"/> has <see cref="X509ChainStatusFlags.NotValidForUsage"/>.
    /// A certificate that has only the purpose of the clients is accepted. The certificate of a document time stamp must have
    /// the time stamping purpose: <see cref="IsSignatureValid"/> is <see langword="false"/> otherwise.
    /// </para>
    /// <para>
    /// It says nothing about the signature itself: a trusted signer of a signature that is not valid is not a valid
    /// signature. Check <see cref="IsValid"/> too, <see cref="IsDocumentTimestamp"/> to tell the signature of a person from a
    /// time stamp, and <see cref="RevocationStatus"/> to require revocation evidence.
    /// </para>
    /// </remarks>
    public bool? IsTrusted { get; internal set; }

    /// <summary>
    /// Gets the status of the chain of the certificate of the signer, as <see cref="X509Chain"/> built it at
    /// <see cref="ValidationTime"/>, with <see cref="X509ChainStatusFlags.NotValidForUsage"/> when the usages of the
    /// certificate do not allow the signature of a document: <see cref="X509ChainStatusFlags.NoError"/> for a trusted chain. <see langword="null"/>
    /// when the file was verified without <see cref="PdfSignatureVerificationOptions"/>, or the signature has no certificate.
    /// </summary>
    public X509ChainStatusFlags? ChainStatus { get; internal set; }

    /// <summary>Gets the revocation status of the certificates of the chain of the signer at <see cref="ValidationTime"/>.</summary>
    public PdfRevocationStatus RevocationStatus { get; internal set; }

    /// <summary>
    /// Gets a value indicating whether the time stamp authority of the time stamp of the signature is trusted at the time
    /// of the time stamp: <see langword="null"/> when the signature has no time stamp, or the file was verified without
    /// <see cref="PdfSignatureVerificationOptions"/>. For a document time stamp, see <see cref="IsTrusted"/>.
    /// </summary>
    public bool? IsTimestampTrusted { get; internal set; }

    /// <summary>
    /// Gets the time the chain of the signer was checked at: the time of the time stamp of the signature when the time
    /// stamp is valid and its authority is trusted (the time of a document time stamp), <see cref="PdfSignatureVerificationOptions.VerificationTime"/>
    /// or the current time otherwise. <see langword="null"/> when the file was verified without <see cref="PdfSignatureVerificationOptions"/>.
    /// </summary>
    public DateTimeOffset? ValidationTime { get; internal set; }

    /// <summary>
    /// Gets the trust service that issued the certificate of the signer (the time stamp authority of a document time
    /// stamp), as the first of <see cref="PdfSignatureVerificationOptions.TrustServiceProviders"/> that knows it gave it,
    /// with its status at <see cref="ValidationTime"/>. <see langword="null"/> when no provider knows it, or the file was
    /// verified without providers.
    /// </summary>
    public PdfTrustServiceStatus? TrustService { get; internal set; }

    /// <summary>Gets the PAdES baseline level the signature reaches; <see cref="PdfSignatureLevel.None"/> for the other formats and for document time stamps.</summary>
    public PdfSignatureLevel Level { get; internal set; }

    /// <summary>
    /// Gets the weak algorithms of the signature and of its time stamps: the MD5 and SHA-1 digests, the RSA keys of
    /// fewer than 2048 bits and the elliptic curve keys of fewer than 256 bits. Empty when it uses none.
    /// </summary>
    public IReadOnlyList<string> WeakAlgorithms => _weakAlgorithms;

    /// <summary>Gets a value indicating whether the signature or its time stamps use a weak algorithm (<see cref="WeakAlgorithms"/>).</summary>
    public bool HasWeakAlgorithms => _weakAlgorithms.Count > 0;

    private readonly List<string> _weakAlgorithms = [];

    /// <summary>The length of the revision the signature covers.</summary>
    internal long RevisionLength { get; set; }

    /// <summary>The CMS signed data of the signature, or the time stamp token of a document time stamp.</summary>
    internal byte[]? Contents { get; set; }

    /// <summary>The certificate of the authority of the time stamp of the signature, and the certificates its token embeds.</summary>
    internal X509Certificate2? TimestampCertificate { get; set; }

    internal X509Certificate2Collection TimestampCertificates { get; } = [];

    /// <summary>The revocation lists and the OCSP responses of the <c>adbe-revocationInfoArchival</c> attribute of the signature.</summary>
    internal List<byte[]> EmbeddedCertificateRevocationLists { get; } = [];

    internal List<byte[]> EmbeddedOcspResponses { get; } = [];

    internal void AddWeakAlgorithm(string description)
    {
        if (!_weakAlgorithms.Contains(description, StringComparer.Ordinal))
        {
            _weakAlgorithms.Add(description);
        }
    }
}
