namespace Meziantou.Framework.Pdf.Signing;

/// <summary>A single response of an OCSP response (RFC 6960, 4.2.1).</summary>
internal sealed record OcspSingleResponseData(string HashAlgorithm, byte[] IssuerNameHash, byte[] IssuerKeyHash, byte[] SerialNumber, OcspCertificateStatus Status, DateTimeOffset? RevocationTime, DateTimeOffset ThisUpdate, DateTimeOffset? NextUpdate);
