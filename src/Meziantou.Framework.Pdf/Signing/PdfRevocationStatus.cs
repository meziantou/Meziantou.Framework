namespace Meziantou.Framework.Pdf.Signing;

/// <summary>The revocation status of the certificates of the chain of a signer, at the time the signature is checked at.</summary>
public enum PdfRevocationStatus
{
    /// <summary>The revocation was not checked: the signature was verified without <see cref="PdfSignatureVerificationOptions"/>, or its chain could not be built.</summary>
    NotChecked,

    /// <summary>Every certificate of the chain but the root has a valid OCSP response or revocation list that does not revoke it.</summary>
    Good,

    /// <summary>A certificate of the chain is revoked.</summary>
    Revoked,

    /// <summary>A certificate of the chain has no valid OCSP response or revocation list that covers the time.</summary>
    Unknown,
}
