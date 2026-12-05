namespace Meziantou.Framework.Pdf.Signing;

/// <summary>The PAdES baseline level of a signature (ETSI EN 319 142-1, 6).</summary>
public enum PdfSignatureLevel
{
    /// <summary>Not a valid PAdES signature: another format (<c>adbe.pkcs7.detached</c>, <c>adbe.pkcs7.sha1</c>), a document time stamp, or a signature that is not valid.</summary>
    None,

    /// <summary>B-B: a valid <c>ETSI.CAdES.detached</c> signature with the ESS signing certificate attribute.</summary>
    BaselineB,

    /// <summary>B-T: B-B, and a valid time stamp of the signature or a valid document time stamp after it.</summary>
    BaselineT,

    /// <summary>
    /// B-LT: B-T, and the document security store has the certificates of the chains of the signer and of the time stamp
    /// authority of the signature, and a revocation list or an OCSP response of each certificate of the chains but the roots.
    /// </summary>
    BaselineLT,

    /// <summary>B-LTA: B-LT, and a valid document time stamp covers a document security store that has this validation data.</summary>
    BaselineLTA,
}
