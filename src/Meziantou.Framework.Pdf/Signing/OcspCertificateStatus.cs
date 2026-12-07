namespace Meziantou.Framework.Pdf.Signing;

/// <summary>The status of a certificate in an OCSP response (RFC 6960, 4.2.1).</summary>
internal enum OcspCertificateStatus
{
    Good,
    Revoked,
    Unknown,
}
