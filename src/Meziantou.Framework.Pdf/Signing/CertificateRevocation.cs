using System.Runtime.InteropServices;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>The revocation status of a certificate at the validation time.</summary>
/// <param name="Status">The status.</param>
/// <param name="IsProven">
/// Whether evidence issued at or after the validation time says that the certificate was not revoked at that time: a
/// revocation that is found later is after the validation time. Older evidence only says that the certificate was good when
/// it was issued.
/// </param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct CertificateRevocation(PdfRevocationStatus Status, bool IsProven = false);
